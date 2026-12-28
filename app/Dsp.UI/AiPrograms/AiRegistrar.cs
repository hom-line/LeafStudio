using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DuplexScanPDF.Shell.UI.AiPrograms;

/// <summary>S6.82b (K6 A, E1 A): how Leaf is written into an AI program's MCP settings. Json: Leaf changes that file itself
/// (only its own item, "leaf-studio"); Command: the program's own "mcp add" / "mcp remove" is run (or copied).</summary>
internal enum AiTargetKind { Json, Command }

/// <summary>One AI program Leaf can be registered in. <see cref="File"/> and <see cref="Folder"/> are relative to the
/// user's folder ("~") or to %APPDATA% ("%"): <see cref="AiRegistrar.Where"/> makes them full.</summary>
internal sealed record AiTarget(string Id, string Name, AiTargetKind Kind, string File, string Folder, string Root = "mcpServers",
    string? Type = null, bool AllTools = false, string? Command = null);

/// <summary>What a program's settings say about Leaf.</summary>
internal enum AiRegState
{
    /// <summary>The program's folder is not there: it is not on this computer (only the text to paste is offered).</summary>
    NotFound,
    NotRegistered,
    Registered,
    /// <summary>Leaf's item is there but names another Leaf Studio.exe or other arguments (Leaf was moved): 更新.</summary>
    Outdated,
    /// <summary>An item called leaf-studio that Leaf did not write: never touched.</summary>
    Foreign,
    /// <summary>Comments, a broken file, two items of one name ...: Leaf does not write it (the text to paste is offered).</summary>
    Unreadable,
}

internal sealed record AiRegStatus(AiTarget Target, AiRegState State, string Path, string Reason = "");

internal enum AiRegAction { Add, Update, Remove }

/// <summary>A change shown to the person before it is made: <see cref="Before"/> and <see cref="After"/> are the whole file
/// (Json), or the command line (Command). <see cref="Hash"/>: the file as it was read (null: there was no file).</summary>
internal sealed record AiRegPlan(AiTarget Target, AiRegAction Action, string Path, string Before, string After, string? Hash,
    string? Program = null, IReadOnlyList<string>? Arguments = null);

internal enum AiRegOutcome { Done, ChangedSince, Refused, Failed }

internal sealed record AiRegResult(AiRegOutcome Outcome, string Detail = "", string? Backup = null);

/// <summary>S6.82b: registers Leaf Studio in other AI programs' MCP settings (K6 A). Every change is shown first and made only
/// when the person agrees; the file is copied twice before (beside it and in Leaf's own folder); only Leaf's own item is
/// added, changed or removed, and the result is checked to be the file with only that change before it is written.</summary>
internal sealed partial class AiRegistrar(string home, string appData, string leafExe, string backups, Func<DateTime>? clock = null)
{
    public const string Key = "leaf-studio";

    public static readonly IReadOnlyList<AiTarget> Targets =
    [
        new("claude-code", "Claude Code", AiTargetKind.Command, @"~\.claude.json", "", Command: "claude"),
        new("codex", "Codex", AiTargetKind.Command, @"~\.codex\config.toml", "", Command: "codex"),
        new("copilot-cli", "Copilot CLI", AiTargetKind.Json, @"~\.copilot\mcp-config.json", @"~\.copilot", Type: "local", AllTools: true),
        new("claude-desktop", "Claude", AiTargetKind.Json, @"%\Claude\claude_desktop_config.json", @"%\Claude"),
        new("cursor-ide", "Cursor", AiTargetKind.Json, @"~\.cursor\mcp.json", @"~\.cursor"),
        new("vscode", "VS Code", AiTargetKind.Json, @"%\Code\User\mcp.json", @"%\Code\User", Root: "servers", Type: "stdio"),
        new("windsurf", "Windsurf", AiTargetKind.Json, @"~\.codeium\windsurf\mcp_config.json", @"~\.codeium\windsurf"),
        new("google-antigravity", "Antigravity", AiTargetKind.Json, @"~\.gemini\antigravity\mcp_config.json", @"~\.gemini\antigravity"),
    ];

    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly UTF8Encoding Utf8 = new(false);
    /// <summary>Copilot review: a file with bytes that are not UTF-8 is never read as text (it would be written back changed).</summary>
    private static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);
    private readonly Func<DateTime> _clock = clock ?? (() => DateTime.Now);

    public string LeafExe => leafExe;

    /// <summary>The home is not the person's own (a test kit's): the programs' commands get it as their home and CODEX_HOME.</summary>
    public bool Isolated { get; init; }

    /// <summary>A target's place made full: "~" the user's folder, "%" %APPDATA%.</summary>
    public string Where(string relative) =>
        relative.Length == 0 ? "" : relative[0] switch
        {
            '~' => System.IO.Path.Combine(home, relative[2..]),
            '%' => System.IO.Path.Combine(appData, relative[2..]),
            _ => relative,
        };

    /// <summary>The arguments Leaf is started with by that program.</summary>
    public static string[] Args(AiTarget target) => ["--mcp-stdio", "--name", target.Name];

    /// <summary>The text of Leaf's item as that program wants it (what is shown to paste, too).</summary>
    public string Snippet(AiTarget target)
    {
        if (target.Kind == AiTargetKind.Command) return CommandLine(target, add: true);
        var item = new JsonObject();
        if (target.Type is { } type) item["type"] = type;
        item["command"] = leafExe;
        item["args"] = new JsonArray([.. Args(target).Select(a => (JsonNode?)a)]);
        if (target.AllTools) item["tools"] = new JsonArray("*");
        var root = new JsonObject { [target.Root] = new JsonObject { [Key] = item } };
        return root.ToJsonString(new JsonSerializerOptions(Relaxed) { WriteIndented = true });
    }

    // ---------------------------------------------------------------- reading

    public AiRegStatus Status(AiTarget target)
    {
        string path = Where(target.File);
        try
        {
            if (target.Kind == AiTargetKind.Command) return CommandStatus(target, path);
            if (!Directory.Exists(Where(target.Folder))) return new(target, AiRegState.NotFound, path);
            if (!System.IO.File.Exists(path)) return new(target, AiRegState.NotRegistered, path);
            var read = Parse(System.IO.File.ReadAllBytes(path), target.Root);
            if (read.Problem is { } problem) return new(target, AiRegState.Unreadable, path, problem);
            return new(target, Judge(target, read.Item), path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(target, AiRegState.Unreadable, path, "read: " + e.Message);
        }
    }

    private AiRegState Judge(AiTarget target, JsonNode? item)
    {
        if (item is null) return AiRegState.NotRegistered;
        if (item is not JsonObject o || o["command"] is not JsonValue c || !c.TryGetValue(out string? command)
            || !string.Equals(System.IO.Path.GetFileName(command), System.IO.Path.GetFileName(leafExe), StringComparison.OrdinalIgnoreCase)
            || o["args"] is not JsonArray args || !args.Any(a => a is JsonValue v && v.TryGetValue(out string? s) && s == "--mcp-stdio"))
            return AiRegState.Foreign;
        return JsonNode.DeepEquals(o, Item(target)) ? AiRegState.Registered : AiRegState.Outdated;
    }

    private JsonObject Item(AiTarget target) => (JsonObject)JsonNode.Parse(Snippet(target))![target.Root]![Key]!.DeepClone();

    private AiRegStatus CommandStatus(AiTarget target, string path)
    {
        if (FindProgram(target) is null && !System.IO.File.Exists(path)) return new(target, AiRegState.NotFound, path);
        if (!System.IO.File.Exists(path)) return new(target, AiRegState.NotRegistered, path);
        if (target.Id == "codex")
        {
            string text = System.IO.File.ReadAllText(path);
            var m = CodexSection().Match(text);
            if (!m.Success) return new(target, AiRegState.NotRegistered, path);
            int end = text.IndexOf("\n[", m.Index + m.Length, StringComparison.Ordinal);
            string body = end < 0 ? text[(m.Index + m.Length)..] : text[(m.Index + m.Length)..end];
            var cmd = CodexCommand().Match(body);
            if (!cmd.Success) return new(target, AiRegState.Foreign, path);
            string named = cmd.Groups[1].Success ? cmd.Groups[1].Value.Replace(@"\\", @"\", StringComparison.Ordinal) : cmd.Groups[2].Value;
            if (!string.Equals(System.IO.Path.GetFileName(named), System.IO.Path.GetFileName(leafExe), StringComparison.OrdinalIgnoreCase))
                return new(target, AiRegState.Foreign, path);
            // Copilot review: the arguments count too (no --mcp-stdio or another --name: 更新)
            var args = CodexArgs().Match(body);
            var words = args.Success ? CodexWord().Matches(args.Groups[1].Value).Select(w => w.Groups[1].Success ? w.Groups[1].Value.Replace("\\\"", "\"", StringComparison.Ordinal) : w.Groups[2].Value).ToList() : [];
            bool same = string.Equals(named, leafExe, StringComparison.OrdinalIgnoreCase) && words.SequenceEqual(Args(target));
            return new(target, same ? AiRegState.Registered : AiRegState.Outdated, path);
        }
        // Claude Code: its user-wide servers are the top "mcpServers" of ~\.claude.json (read only; written by "claude mcp")
        var read = Parse(System.IO.File.ReadAllBytes(path), "mcpServers");
        if (read.Problem is { } problem) return new(target, AiRegState.Unreadable, path, problem);
        if (read.Item is null) return new(target, AiRegState.NotRegistered, path);
        var probe = target with { Kind = AiTargetKind.Json };
        var state = Judge(probe, read.Item);
        // "claude mcp add" writes type "stdio" and an empty env: what decides is the program and its arguments
        if (state == AiRegState.Outdated && read.Item is JsonObject o && Text(o["command"]) is { } c
            && string.Equals(c, leafExe, StringComparison.OrdinalIgnoreCase)
            && o["args"] is JsonArray a && a.Select(Text).SequenceEqual(Args(target)))
            state = AiRegState.Registered;
        return new(target, state, path);
    }

    /// <summary>A JSON string's text; null for anything else (never throws).</summary>
    private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue(out string? text) ? text : null;

    [GeneratedRegex(@"^\s*\[\s*mcp_servers\s*\.\s*(?:""leaf-studio""|'leaf-studio'|leaf-studio)\s*\]\s*$", RegexOptions.Multiline)]
    private static partial Regex CodexSection();

    [GeneratedRegex(@"^\s*args\s*=\s*\[([^\]]*)\]", RegexOptions.Multiline)]
    private static partial Regex CodexArgs();

    [GeneratedRegex(@"""((?:[^""\\]|\\.)*)""|'([^']*)'")]
    private static partial Regex CodexWord();

    [GeneratedRegex(@"^\s*command\s*=\s*(?:""((?:[^""\\]|\\.)*)""|'([^']*)')", RegexOptions.Multiline)]
    private static partial Regex CodexCommand();

    // ---------------------------------------------------------------- planning

    /// <summary>What adding, updating or removing Leaf's item would make of the file; null with a reason when Leaf will not
    /// write it (then the person is shown the text to paste).</summary>
    public (AiRegPlan? Plan, string Reason) Plan(AiTarget target, AiRegAction action)
    {
        var status = Status(target);
        if (target.Kind == AiTargetKind.Command) return CommandPlan(target, action, status);
        switch (status.State)
        {
            case AiRegState.NotFound: return (null, "notfound");
            case AiRegState.Unreadable: return (null, "unreadable: " + status.Reason);
            case AiRegState.Foreign: return (null, "foreign");
            case AiRegState.Registered when action != AiRegAction.Remove: return (null, "already");
            case AiRegState.NotRegistered when action != AiRegAction.Add: return (null, "missing");
        }
        string path = status.Path;
        byte[] bytes;
        try { bytes = System.IO.File.Exists(path) ? System.IO.File.ReadAllBytes(path) : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (null, "read: " + e.Message); }
        string? hash = System.IO.File.Exists(path) ? Hash(bytes) : null;
        bool bom = bytes.AsSpan().StartsWith(Bom);
        string before;
        try { before = Strict.GetString(bom ? bytes[3..] : bytes); }
        catch (DecoderFallbackException) { return (null, "unreadable: encoding"); }
        string? after = action == AiRegAction.Remove ? Remove(before, target.Root) : Put(before, target);
        if (after is null || !Checked(before, after, target, action)) return (null, "unchanged-check");
        return (new AiRegPlan(target, action, path, before, after, hash), "");
    }

    private (AiRegPlan?, string) CommandPlan(AiTarget target, AiRegAction action, AiRegStatus status)
    {
        if (status.State == AiRegState.Unreadable) return (null, "unreadable: " + status.Reason);
        if (status.State == AiRegState.Foreign) return (null, "foreign");
        if (status.State == AiRegState.Registered && action == AiRegAction.Add) return (null, "already");
        if (status.State == AiRegState.NotRegistered && action == AiRegAction.Remove) return (null, "missing");
        string? program = FindProgram(target);
        if (program is null) return (null, "noprogram");
        string? hash = System.IO.File.Exists(status.Path) ? Hash(System.IO.File.ReadAllBytes(status.Path)) : null;
        // an outdated item is removed and added again (Run does both)
        string before = action == AiRegAction.Add ? "" : CommandLine(target, add: false);
        string after = action == AiRegAction.Remove ? CommandLine(target, add: false) : CommandLine(target, add: true);
        return (new AiRegPlan(target, action, status.Path, before, after, hash, program,
            action == AiRegAction.Remove ? Words(target, add: false) : Words(target, add: true)), "");
    }

    /// <summary>The words after the program's name: "mcp add ..." or "mcp remove ...".</summary>
    public IReadOnlyList<string> Words(AiTarget target, bool add)
    {
        var words = new List<string> { "mcp", add ? "add" : "remove" };
        if (target.Id == "claude-code") words.AddRange(["--scope", "user"]);
        words.Add(Key);
        if (add) words.AddRange(["--", leafExe, .. Args(target)]);
        return words;
    }

    /// <summary>The command as a person would type it (shown, and copied when Leaf does not run it).</summary>
    public string CommandLine(AiTarget target, bool add) =>
        string.Join(' ', new[] { target.Command ?? target.Id }.Concat(Words(target, add)).Select(Quote));

    private static string Quote(string word) => word.Length > 0 && word.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':' or '\\' or '/')
        ? word : "\"" + word.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    /// <summary>The program's own command (claude / codex): on PATH or where its installer puts it; null when not found.</summary>
    public string? FindProgram(AiTarget target)
    {
        if (target.Command is not { } name) return null;
        var places = new List<string>();
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (System.IO.Path.IsPathFullyQualified(dir)) places.Add(dir);
        places.Add(System.IO.Path.Combine(home, ".local", "bin"));
        places.Add(System.IO.Path.Combine(appData, "npm"));
        foreach (string dir in places)
            foreach (string ext in new[] { ".exe", ".cmd" })
            {
                string full = System.IO.Path.Combine(dir, name + ext);
                if (System.IO.File.Exists(full)) return full;
            }
        return null;
    }

    // ---------------------------------------------------------------- the JSON text

    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

    private sealed record Read(string? Problem, JsonNode? Item);

    private static Read Parse(byte[] bytes, string rootKey)
    {
        string text;
        try { text = Strict.GetString(bytes.AsSpan().StartsWith(Bom) ? bytes[3..] : bytes); }
        catch (DecoderFallbackException) { return new("encoding", null); }
        if (text.Trim().Length == 0) return new(null, null);
        JsonNode? root;
        try { root = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Disallow }); }
        catch (JsonException)
        {
            try
            {
                JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                return new("comments", null);
            }
            catch (JsonException) { return new("format", null); }
        }
        catch (ArgumentException) { return new("duplicate", null); }
        if (root is not JsonObject o) return new("format", null);
        try
        {
            // two members of one name: JsonObject keeps the last one only when asked for it; a strict look is taken
            Duplicates(text);
        }
        catch (InvalidOperationException) { return new("duplicate", null); }
        if (!o.ContainsKey(rootKey)) return new(null, null);
        if (o[rootKey] is not JsonObject servers) return new("format", null);
        return new(null, servers.ContainsKey(Key) ? servers[Key] ?? JsonValue.Create("null") : null);
    }

    private static void Duplicates(string text)
    {
        var reader = new Utf8JsonReader(Utf8.GetBytes(text));
        var names = new Stack<HashSet<string>>();
        while (reader.Read())
            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject: names.Push(new HashSet<string>(StringComparer.Ordinal)); break;
                case JsonTokenType.EndObject: names.Pop(); break;
                case JsonTokenType.PropertyName:
                    if (!names.Peek().Add(reader.GetString()!)) throw new InvalidOperationException("duplicate");
                    break;
            }
    }

    /// <summary>Where things are in the text (char offsets): the root object, the servers object, Leaf's item.</summary>
    private sealed record Spots(int RootOpen, int RootClose, int ServersName, int ServersOpen, int ServersClose, int ItemName, int ItemEnd,
        int LastRootEnd, int LastServerEnd, int FirstRootName, int FirstServerName, int ItemPrev, int ItemNext);

    private static Spots Find(string text, string rootKey)
    {
        byte[] bytes = Utf8.GetBytes(text);
        var reader = new Utf8JsonReader(bytes);
        int C(long b) => Utf8.GetCharCount(bytes, 0, (int)b);
        int rootOpen = -1, rootClose = -1, sName = -1, sOpen = -1, sClose = -1, iName = -1, iEnd = -1, lastRoot = -1, lastServer = -1,
            firstRoot = -1, firstServer = -1, prevEnd = -1, next = -1;
        bool pending = false, inServers = false, afterItem = false;
        while (reader.Read())
        {
            int d = reader.CurrentDepth;
            var t = reader.TokenType;
            int at = C(reader.TokenStartIndex);
            bool wasPending = pending;
            pending = false;
            if (t == JsonTokenType.StartObject && d == 0) rootOpen = at;
            else if (t == JsonTokenType.EndObject && d == 0) rootClose = at;
            else if (t == JsonTokenType.PropertyName && d == 1)
            {
                if (firstRoot < 0) firstRoot = at;
                if (reader.ValueTextEquals(rootKey)) (sName, pending) = (at, true);
            }
            else if (t == JsonTokenType.StartObject && d == 1 && wasPending) (sOpen, inServers) = (at, true);
            else if (t == JsonTokenType.PropertyName && d == 2 && inServers)
            {
                if (firstServer < 0) firstServer = at;
                if (afterItem && next < 0) next = at;
                if (reader.ValueTextEquals(Key) && iName < 0) (iName, prevEnd) = (at, lastServer);
            }
            bool ends = t is JsonTokenType.EndObject or JsonTokenType.EndArray or JsonTokenType.String or JsonTokenType.Number
                or JsonTokenType.True or JsonTokenType.False or JsonTokenType.Null;
            if (!ends) continue;
            int after = C(reader.BytesConsumed);
            if (d == 1)
            {
                lastRoot = after;
                if (t == JsonTokenType.EndObject && inServers) (sClose, inServers) = (at, false);
            }
            else if (d == 2 && inServers)
            {
                lastServer = after;
                if (iName >= 0 && iEnd < 0) (iEnd, afterItem) = (after, true);
            }
        }
        return new(rootOpen, rootClose, sName, sOpen, sClose, iName, iEnd, lastRoot, lastServer, firstRoot, firstServer, prevEnd, next);
    }

    private static string NewLine(string text) => text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    /// <summary>The spaces before position <paramref name="at"/> on its line, when only spaces are there; else null.</summary>
    private static string? IndentAt(string text, int at)
    {
        int start = at;
        while (start > 0 && text[start - 1] is ' ' or '\t') start--;
        return start == 0 || text[start - 1] == '\n' ? text[start..at] : null;
    }

    private static string IndentOfLine(string text, int at)
    {
        int start = text.LastIndexOf('\n', Math.Max(0, at - 1)) + 1;
        int end = start;
        while (end < text.Length && text[end] is ' ' or '\t') end++;
        return text[start..end];
    }

    /// <summary>Leaf's value written at <paramref name="indent"/> (the member's indent) with <paramref name="unit"/> more inside.</summary>
    private string Value(AiTarget target, string indent, string unit, string nl)
    {
        var item = Item(target);
        var lines = new List<string>();
        foreach (var (name, value) in item)
            lines.Add(indent + unit + Str(name) + ": " + (value is JsonArray a ? "[" + string.Join(", ", a.Select(x => Str(x!.GetValue<string>()))) + "]" : Str(value!.GetValue<string>())));
        return "{" + nl + string.Join("," + nl, lines) + nl + indent + "}";
    }

    private static string Str(string s) => JsonSerializer.Serialize(s, Relaxed);

    private string? Put(string text, AiTarget target)
    {
        string nl = NewLine(text);
        if (text.Trim().Length == 0)
        {
            string unit = "  ";
            return "{" + nl + unit + Str(target.Root) + ": {" + nl + unit + unit + Str(Key) + ": " + Value(target, unit + unit, unit, nl) + nl + unit + "}" + nl + "}" + nl;
        }
        var s = Find(text, target.Root);
        if (s.RootOpen < 0 || s.RootClose < 0) return null;
        string rootIndent = IndentOfLine(text, s.RootOpen);
        if (s.ItemName >= 0)
        {
            // update: only the value after "leaf-studio":
            int colon = text.IndexOf(':', s.ItemName);
            int valueStart = colon + 1;
            while (valueStart < text.Length && char.IsWhiteSpace(text[valueStart])) valueStart++;
            string memberIndent = IndentOfLine(text, s.ItemName);
            string unit = Unit(text, s, memberIndent);
            return text[..valueStart] + Value(target, memberIndent, unit, nl) + text[s.ItemEnd..];
        }
        if (s.ServersOpen >= 0)
        {
            string serversIndent = IndentOfLine(text, s.ServersName);
            if (s.LastServerEnd < 0)
            {
                // an empty servers object: everything between its braces becomes Leaf's item
                string unit = Unit(text, s, serversIndent);
                string member = serversIndent + unit;
                return text[..(s.ServersOpen + 1)] + nl + member + Str(Key) + ": " + Value(target, member, unit, nl) + nl + serversIndent + text[s.ServersClose..];
            }
            string m = s.FirstServerName >= 0 && IndentAt(text, s.FirstServerName) is { } i ? i : serversIndent + "  ";
            string u = m.Length > serversIndent.Length && m.StartsWith(serversIndent, StringComparison.Ordinal) ? m[serversIndent.Length..] : "  ";
            bool ownLine = s.FirstServerName >= 0 && IndentAt(text, s.FirstServerName) is not null;
            string sep = ownLine ? "," + nl + m : ", ";
            return text[..s.LastServerEnd] + sep + Str(Key) + ": " + Value(target, ownLine ? m : serversIndent, u, nl) + text[s.LastServerEnd..];
        }
        // no servers object yet: one more member of the root
        string rm = s.FirstRootName >= 0 && IndentAt(text, s.FirstRootName) is { } ri ? ri : rootIndent + "  ";
        string ru = rm.Length > rootIndent.Length && rm.StartsWith(rootIndent, StringComparison.Ordinal) ? rm[rootIndent.Length..] : "  ";
        string block = Str(target.Root) + ": {" + nl + rm + ru + Str(Key) + ": " + Value(target, rm + ru, ru, nl) + nl + rm + "}";
        if (s.FirstRootName < 0)
            return text[..(s.RootOpen + 1)] + nl + rm + block + nl + rootIndent + text[s.RootClose..];
        return text[..s.LastRootEnd] + "," + nl + rm + block + text[s.LastRootEnd..];
    }

    private static string Unit(string text, Spots s, string indent)
    {
        if (s.FirstRootName >= 0 && IndentAt(text, s.FirstRootName) is { } r)
        {
            string root = IndentOfLine(text, s.RootOpen);
            if (r.Length > root.Length && r.StartsWith(root, StringComparison.Ordinal)) return r[root.Length..];
        }
        return indent.Contains('\t') ? "\t" : "  ";
    }

    private static string? Remove(string text, string rootKey)
    {
        var s = Find(text, rootKey);
        if (s.ItemName < 0 || s.ItemEnd < 0) return null;
        int start = s.ItemName, end = s.ItemEnd;
        if (s.ItemNext >= 0)
        {
            // a member follows: from this one's line (or name) to the next one's line (or name)
            int lineStart = IndentAt(text, start) is { } a ? start - a.Length : start;
            int nextStart = IndentAt(text, s.ItemNext) is { } b ? s.ItemNext - b.Length : s.ItemNext;
            if (IndentAt(text, start) is not null && IndentAt(text, s.ItemNext) is not null) return text[..lineStart] + text[nextStart..];
            return text[..start] + text[s.ItemNext..];
        }
        if (s.ItemPrev >= 0) return text[..s.ItemPrev] + text[end..];          // the last one: the comma before it goes too
        return text[..(s.ServersOpen + 1)] + text[s.ServersClose..];          // the only one: {}
    }

    /// <summary>The new text is the old one with only Leaf's item added, changed or removed (else nothing is written).</summary>
    private bool Checked(string before, string after, AiTarget target, AiRegAction action)
    {
        try
        {
            var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Disallow };
            var expected = before.Trim().Length == 0 ? new JsonObject() : JsonNode.Parse(before, documentOptions: options)!.AsObject();
            var got = JsonNode.Parse(after, documentOptions: options);
            Duplicates(after);
            if (action == AiRegAction.Remove) ((JsonObject)expected[target.Root]!).Remove(Key);
            else
            {
                if (expected[target.Root] is not JsonObject servers) expected[target.Root] = servers = new JsonObject();
                servers[Key] = Item(target);
            }
            return JsonNode.DeepEquals(expected, got);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException or NullReferenceException) { return false; }
    }

    public static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    // ---------------------------------------------------------------- writing

    /// <summary>How many times taking the file's place is tried again (50, 100 ... ms apart: under 1.1 s in all, off the UI thread).</summary>
    private const int SwapTries = 6;

    /// <summary>Puts the new file in the old one's place; tests give one that fails.</summary>
    internal Action<string, string> Swap { get; set; } = (from, to) => System.IO.File.Replace(from, to, null);

    /// <summary>Makes a JSON plan: the file must still be as it was read; it is copied beside itself and into Leaf's folder,
    /// then the new text is written to a file beside it that takes its place.</summary>
    public AiRegResult Write(AiRegPlan plan)
    {
        if (plan.Target.Kind != AiTargetKind.Json) return new(AiRegOutcome.Refused, "not a file");
        string path = plan.Path;
        try
        {
            byte[]? now = System.IO.File.Exists(path) ? System.IO.File.ReadAllBytes(path) : null;
            if ((now is null ? null : Hash(now)) != plan.Hash) return new(AiRegOutcome.ChangedSince);
            if (!Directory.Exists(Where(plan.Target.Folder))) return new(AiRegOutcome.Refused, "notfound");
            string? backup = now is null ? null : Backup(plan.Target, path, now, beside: true);
            bool bom = now is not null && now.AsSpan().StartsWith(Bom);
            byte[] bytes = [.. bom ? Bom : [], .. Utf8.GetBytes(plan.After)];
            string temp = path + ".leaf-" + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            System.IO.File.WriteAllBytes(temp, bytes);
            try
            {
                // another program may have the file open for a moment (seen at the manual check 2026-12-24): tried again a few times
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        // Copilot review: compared once more just before it is replaced, at every try (another program may have written it)
                        byte[]? again = System.IO.File.Exists(path) ? System.IO.File.ReadAllBytes(path) : null;
                        if ((again is null ? null : Hash(again)) != plan.Hash) return new(AiRegOutcome.ChangedSince, "", backup);
                        if (now is null) System.IO.File.Move(temp, path);
                        else Swap(temp, path);
                        break;
                    }
                    // a file made read-only does not change by waiting
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < SwapTries
                        && !(new FileInfo(path) is { Exists: true, IsReadOnly: true })) { Thread.Sleep(50 * (attempt + 1)); }
                }
            }
            finally
            {
                if (System.IO.File.Exists(temp)) System.IO.File.Delete(temp);
            }
            return new(AiRegOutcome.Done, "", backup);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(AiRegOutcome.Failed, e.Message);
        }
    }

    /// <summary>The file copied into Leaf's folder (always) and beside itself (JSON files Leaf writes): new names, nothing replaced.</summary>
    public string Backup(AiTarget target, string path, byte[] bytes, bool beside)
    {
        string stamp = _clock().ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture);
        Directory.CreateDirectory(backups);
        string mine = New(System.IO.Path.Combine(backups, stamp + "_" + target.Id), System.IO.Path.GetExtension(path), bytes);
        if (beside) New(path + ".leaf-" + stamp, ".bak", bytes);
        return mine;
    }

    /// <summary>Writes a file of a name nobody has: "-2", "-3" ... when the name is taken (never over an existing file).</summary>
    private static string New(string stem, string extension, byte[] bytes)
    {
        for (int n = 1; ; n++)
        {
            string name = stem + (n == 1 ? "" : "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture)) + extension;
            try
            {
                using var file = new FileStream(name, FileMode.CreateNew, FileAccess.Write);
                file.Write(bytes);
                return name;
            }
            catch (IOException) when (System.IO.File.Exists(name) && n < 100) { }
        }
    }

    // ---------------------------------------------------------------- the programs' own commands

    /// <summary>How long one command may take.</summary>
    public static TimeSpan CommandTime { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Runs a Command plan (E1 A): the program's settings file is copied into Leaf's folder first; an outdated item is
    /// removed and added again. Output is kept for the person to read. Only "mcp add" / "mcp remove" of that program run.</summary>
    public async Task<AiRegResult> Run(AiRegPlan plan, CancellationToken cancel = default)
    {
        if (plan.Target.Kind != AiTargetKind.Command || plan.Program is not { } program) return new(AiRegOutcome.Refused, "not a command");
        try
        {
            byte[]? now = File.Exists(plan.Path) ? await File.ReadAllBytesAsync(plan.Path, cancel).ConfigureAwait(false) : null;
            if ((now is null ? null : Hash(now)) != plan.Hash) return new(AiRegOutcome.ChangedSince);
            string? backup = now is null ? null : Backup(plan.Target, plan.Path, now, beside: false);
            var output = new StringBuilder();
            var steps = plan.Action == AiRegAction.Update
                ? new[] { Words(plan.Target, add: false), Words(plan.Target, add: true) }
                : [plan.Arguments ?? Words(plan.Target, plan.Action != AiRegAction.Remove)];
            foreach (var words in steps)
            {
                var (code, text) = await Start(program, words, cancel).ConfigureAwait(false);
                output.AppendLine(CommandLine(plan.Target, words.Count > 1 && words[1] == "add")).AppendLine(text.TrimEnd());
                if (code != 0) return new(AiRegOutcome.Failed, output.ToString().TrimEnd(), backup);
            }
            return new(AiRegOutcome.Done, output.ToString().TrimEnd(), backup);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return new(AiRegOutcome.Failed, e.Message);
        }
    }

    /// <summary>For the tests: replaces starting the program (gets the program and the words; gives the exit code and the output).</summary>
    public Func<string, IReadOnlyList<string>, CancellationToken, Task<(int, string)>>? Starter { get; set; }

    private async Task<(int, string)> Start(string program, IReadOnlyList<string> words, CancellationToken cancel)
    {
        if (Starter is { } fake) return await fake(program, words, cancel).ConfigureAwait(false);
        var info = new System.Diagnostics.ProcessStartInfo { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            RedirectStandardError = true, RedirectStandardInput = true, StandardOutputEncoding = Utf8, StandardErrorEncoding = Utf8,
            WorkingDirectory = home };
        if (program.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            // a .cmd goes through cmd.exe: nothing cmd.exe would read as its own is let through
            if (words.Append(program).Any(w => w.IndexOfAny(['&', '|', '<', '>', '^', '%', '!', '"', '\r', '\n']) >= 0))
                throw new InvalidOperationException("characters cmd.exe would read: copy the command instead");
            info.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            info.Arguments = "/d /s /c \"" + string.Join(' ', new[] { program }.Concat(words).Select(w => "\"" + w + "\"")) + "\"";
        }
        else
        {
            info.FileName = program;
            foreach (string w in words) info.ArgumentList.Add(w);
        }
        // the program's home is the one Leaf looked in (a test kit's, when it has one)
        if (Isolated)
        {
            info.Environment["USERPROFILE"] = home;
            info.Environment["HOME"] = home;
            info.Environment["APPDATA"] = appData;
        }
        if (Isolated || !info.Environment.ContainsKey("CODEX_HOME")) info.Environment["CODEX_HOME"] = Path.Combine(home, ".codex");
        using var process = System.Diagnostics.Process.Start(info) ?? throw new InvalidOperationException("did not start");
        process.StandardInput.Close();
        var outText = process.StandardOutput.ReadToEndAsync(cancel);
        var errText = process.StandardError.ReadToEndAsync(cancel);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(CommandTime);
        try { await process.WaitForExitAsync(limit.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            return (-1, "timeout");
        }
        return (process.ExitCode, (await outText.ConfigureAwait(false)) + (await errText.ConfigureAwait(false)));
    }
}
