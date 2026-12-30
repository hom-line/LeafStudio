using System.Text.Json;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>A saved conversation. <see cref="Turns"/>: what was said, oldest first.</summary>
/// <see cref="Folder"/>: S6.43, "" = 未分類. <see cref="Named"/>: the person gave the title (it no longer follows the first words).
/// <see cref="From"/>: S6.47 (P4 A), the conversation and the number of its turns this one was branched from. <see cref="Summary"/>: S6.47 (P5 A),
/// the first turns written short by the model (the turns stay; the model is sent the summary instead).
public sealed record ChatConversation(Guid Id, string Title, DateTimeOffset Updated, IReadOnlyList<ChatTurn> Turns, string Folder = "", bool Named = false,
    ChatBranch? From = null, ChatSummary? Summary = null, ChatCloud? Cloud = null)
{
    /// <summary>S6.LH4 (M8 A): the memory given at the first question, the same afterwards; null: not asked yet (or no memory then).</summary>
    public ChatMemoryUsed? Memory { get; init; }
    /// <summary>S6.LH4 (M10 A): 這個對話不用記憶.</summary>
    public bool NoMemory { get; init; }
}

/// <summary>S6.48 (N6 A): this conversation was sent to a cloud service (its name and host; never the key). The person agreed to it.</summary>
public sealed record ChatCloud(string Name, string Host);

/// <summary>S6.47 (P4 A): branched from <see cref="Parent"/> after its first <see cref="Turn"/> turns.</summary>
public sealed record ChatBranch(Guid Parent, int Turn);

/// <summary>S6.47 (P5 A): <see cref="Text"/> stands for the first <see cref="Turns"/> turns when the model is asked.</summary>
public sealed record ChatSummary(string Text, int Turns)
{
    public const int MaxText = 1500;

    /// <summary>S6.LH2 (C10 A): written by Leaf Chat itself because the conversation was long (not by 壓縮).</summary>
    public bool Auto { get; init; }
}

/// <summary>S6.42 (Z6 A): conversations, one file each (schema leaf.chat-conversation/1), in this Windows user's own folder
/// (%LOCALAPPDATA%\Leaf Studio\chat, or the test kit's). Never in a project. Written whole, through a temporary file.</summary>
public sealed class ChatHistory(string folder)
{
    public const string Schema = "leaf.chat-conversation/1";
    internal const int MaxListed = 200;
    internal const long MaxFileBytes = 4 << 20;
    internal const int MaxTurns = 400;

    public string Folder { get; } = folder;

    // readable: Chinese as it is, not escaped
    private static readonly JsonSerializerOptions Written = new()
    {
        WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All),
    };

    /// <summary>CHAT_RISKS R3: the file of a conversation.</summary>
    internal string FileOf(Guid id) => PathOf(id);

    private string PathOf(Guid id) => System.IO.Path.Combine(Folder, id.ToString("D") + ".json");

    /// <summary>The newest first (by the files' times; only the newest <see cref="MaxListed"/> are read). Files that cannot be
    /// read are left out (and left as they are); a folder that cannot be read gives none.</summary>
    public IReadOnlyList<ChatConversation> List()
    {
        try
        {
            if (!Directory.Exists(Folder) || !Plain(new DirectoryInfo(Folder))) return [];
            var newest = new DirectoryInfo(Folder).EnumerateFiles("*.json")
                .Where(f => Guid.TryParseExact(System.IO.Path.GetFileNameWithoutExtension(f.Name), "D", out _))
                .OrderByDescending(f => f.LastWriteTimeUtc).Take(MaxListed).ToList();
            var found = new List<ChatConversation>();
            foreach (var f in newest)
                if (Load(Guid.ParseExact(System.IO.Path.GetFileNameWithoutExtension(f.Name), "D")) is { } c) found.Add(c);
            return [.. found.OrderByDescending(c => c.Updated)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return []; }
    }

    public ChatConversation? Load(Guid id)
    {
        try
        {
            var info = new FileInfo(PathOf(id));
            if (!info.Exists || info.Length > MaxFileBytes || !Plain(info)) return null;
            // agy S6.43 #6: read once, at most MaxFileBytes (a file growing after the check is not read whole)
            byte[] bytes = new byte[MaxFileBytes + 1];
            int read = 0;
            // S6.44: FileShare.Delete lets a save replace the file while it is being read (it used to fail then, and the turn was lost)
            using (var file = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                for (int n; read < bytes.Length && (n = file.Read(bytes, read, bytes.Length - read)) > 0;) read += n;
            if (read > MaxFileBytes) return null;
            return JsonNode.Parse(new System.Text.UTF8Encoding(false).GetString(bytes, 0, read)) is JsonObject o ? FromJson(id, o) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or FormatException or InvalidCastException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>A conversation from its JSON (the file's, or 備份's); null when it is not one (S6.47: never throws).</summary>
    internal static ChatConversation? FromJson(Guid id, JsonObject o)
    {
        try
        {
            if ((string?)o["schema"] != Schema) return null;
            var turns = ((JsonArray?)o["turns"] ?? []).OfType<JsonObject>().Take(MaxTurns)
                .Select(t => new ChatTurn((string?)t["role"] == "user" ? "user" : "assistant", (string?)t["text"] ?? "", t["stopped"]?.GetValueKind() == JsonValueKind.True,
                    t["attachments"] is JsonArray files
                        ? [.. files.OfType<JsonObject>().Take(20).Select(a => new ChatAttachment((string?)a["name"] ?? "", (string?)a["kind"] ?? "", (string?)a["text"] ?? ""))]
                        : null, ChatKnowledge.FromJson(t["citations"]), SideOf(t["side"]),
                    // S6.52 (Y2 A): what the tools really did, as Leaf Studio wrote it
                    Str(t["done"]) is { Length: > 0 } done ? ChatToolResults.Head(done, MaxDone) : null, t["broke"]?.GetValueKind() == JsonValueKind.True,
                    // S6.LH3 (D3, D10 A)
                    ChatTodos.FromJson(t["todos"]), (string?)t["role"] == "user" && t["steer"]?.GetValueKind() == JsonValueKind.True,
                    // CHAT_VERSIONS (V9 A): an answer's versions
                    (string?)t["role"] == "user" ? null : VersionsOf(t["versions"]), t["shown"] is JsonValue sh && sh.TryGetValue(out int shown) ? shown : 0,
                    // S6.LH5 (G12 A): the files the answer proposed to change
                    (string?)t["role"] == "user" ? null : ChatChange.FromJson(t["changes"])))
                .Select(t => t.Versions is { } v && v.Count >= 2 ? t with { Shown = Math.Clamp(t.Shown, 0, v.Count - 1) } : t with { Versions = null, Shown = 0 }).ToList();
            // S6.47: not understood, left out
            ChatBranch? from = o["branch"] is JsonObject br && Guid.TryParse(Str(br["parent"]), out var parent) && parent != id
                && br["turn"] is JsonValue tv && tv.TryGetValue(out int turn) && turn is >= 1 and <= MaxTurns ? new ChatBranch(parent, turn) : null;
            ChatSummary? summary = o["summary"] is JsonObject su && Str(su["text"]) is { Length: > 0 } st && su["turns"] is JsonValue sv && sv.TryGetValue(out int count)
                && count >= 1 && count < turns.Count ? new ChatSummary(st.Length > ChatSummary.MaxText ? st[..ChatSummary.MaxText] : st, count) { Auto = su["auto"]?.GetValueKind() == JsonValueKind.True } : null;
            return new ChatConversation(id, (string?)o["title"] ?? "", DateTimeOffset.Parse((string)o["updated"]!, System.Globalization.CultureInfo.InvariantCulture), turns,
                FolderName((string?)o["folder"]), o["named"]?.GetValueKind() == JsonValueKind.True, from, summary,
                o["cloud"] is JsonObject cl && Str(cl["host"]) is { Length: > 0 and <= 255 } host && Uri.CheckHostName(host) != UriHostNameType.Unknown
                    ? new ChatCloud(Str(cl["name"]) is { Length: > 0 } cn ? (cn.Length > 60 ? cn[..60] : cn) : host, host) : null)
            {
                // S6.LH4 (M8, M10 A): an older version leaves these out
                Memory = ChatMemory.UsedFromJson(o["memory"]), NoMemory = o["noMemory"]?.GetValueKind() == JsonValueKind.True,
            };
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidCastException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    private static bool Plain(FileSystemInfo info) =>
        info.LinkTarget is null && (info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0;

    private static string? Str(JsonNode? node) => node is JsonValue v && v.GetValueKind() == JsonValueKind.String ? (string?)v : null;

    /// <summary>S6.47 (P6 A): every conversation that can be read, for 備份 (not only the newest <see cref="MaxListed"/>).</summary>
    public IReadOnlyList<ChatConversation> All()
    {
        try
        {
            if (!Directory.Exists(Folder) || !Plain(new DirectoryInfo(Folder))) return [];
            var found = new List<ChatConversation>();
            foreach (var f in new DirectoryInfo(Folder).EnumerateFiles("*.json"))
                if (Guid.TryParseExact(System.IO.Path.GetFileNameWithoutExtension(f.Name), "D", out var id) && Load(id) is { } c) found.Add(c);
            return [.. found.OrderByDescending(c => c.Updated)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return []; }
    }

    /// <summary>S6.52: the line of what was done is at most this long.</summary>
    internal const int MaxDone = 1000;

    private readonly object _writing = new();

    /// <summary>False when it could not be written (the conversation goes on in memory). One at a time; a conversation too
    /// long for <see cref="MaxFileBytes"/> keeps its newest turns. Written whole: a new temporary file, flushed, then moved.</summary>
    /// <summary>S6.49: replacing a file someone holds open for a moment is tried again: 30 times, 20 ms longer each time up to 150 ms (about 4 s).</summary>
    internal const int MoveTries = 30;

    internal static int MoveWait(int attempt) => Math.Min(20 * (attempt + 1), 150);

    public bool Save(ChatConversation c) => Save(c, trim: true);

    /// <summary><paramref name="trim"/> false (S6.67, codex667 2nd #2): a new name or folder never costs old turns; too big, nothing is written.</summary>
    private bool Save(ChatConversation c, bool trim)
    {
        lock (_writing)
        {
            string target = PathOf(c.Id), temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Folder);
                var folder = new DirectoryInfo(Folder);
                var existing = new FileInfo(target);
                if (!Plain(folder) || existing.Exists && !Plain(existing)) return false;
                var turns = c.Turns.TakeLast(MaxTurns).ToList();
                byte[] bytes;
                while (true)
                {
                    var o = ToJson(c, turns);
                    bytes = System.Text.Encoding.UTF8.GetBytes(o.ToJsonString(Written));
                    if (bytes.Length <= MaxFileBytes || turns.Count <= 1 || !trim) break;
                    turns.RemoveRange(0, Math.Max(1, turns.Count / 4));
                }
                if (bytes.Length > MaxFileBytes) return false;
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(bytes);
                    file.Flush(flushToDisk: true);
                }
                // S6.44: someone else may have it open for a moment (the side bar's list, a search, another program): tried again a few times
                for (int attempt = 0; ; attempt++)
                {
                    try { File.Move(temp, target, overwrite: true); return true; }
                    // S6.51: Windows says "access denied" (not an IOException) when the old file is open: that was never tried again
                    // (agy S6.51b #5: a file made read-only, or a folder in its place, will not change by waiting)
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < MoveTries && !Directory.Exists(target)
                        && !(new FileInfo(target) is { Exists: true, IsReadOnly: true })) { Thread.Sleep(MoveWait(attempt)); }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
            finally
            {
                try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    /// <summary>S6.77 (Q1 A #1): where a conversation goes when it cannot be saved: <c>recovery\</c> beside the conversations' folder.</summary>
    public string RecoveryFolder => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Folder)) ?? Folder, "recovery");

    /// <summary>S6.77 (Q1 A #1): a conversation that could not be saved is written whole (no turn left out) to <see cref="RecoveryFolder"/>,
    /// so that it is not gone when Leaf Studio closes. codex677 #1, #2: a new file each time (<c>&lt;id&gt;.json</c>, then
    /// <c>&lt;id&gt;-&lt;time&gt;.json</c>), made new (never written through a file or link already there), so no copy replaces another.
    /// The file's path, or null when that failed too.</summary>
    public string? Recover(ChatConversation c)
    {
        try
        {
            string folder = RecoveryFolder;
            Directory.CreateDirectory(folder);
            if (!Plain(new DirectoryInfo(folder))) return null;
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(ToJson(c, [.. c.Turns]).ToJsonString(Written));
            string id = c.Id.ToString("D"), stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture);
            for (int n = 0; n < 100; n++)
            {
                string target = System.IO.Path.Combine(folder, n == 0 ? id + ".json" : n == 1 ? $"{id}-{stamp}.json" : $"{id}-{stamp}-{n}.json");
                FileStream file;
                try { file = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
                catch (IOException) when (File.Exists(target) || Directory.Exists(target)) { continue; }
                try
                {
                    using (file) file.Write(bytes);
                    return target;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    try { File.Delete(target); } catch (Exception f) when (f is IOException or UnauthorizedAccessException) { }
                    return null;
                }
            }
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    /// <summary>A conversation's JSON with <paramref name="turns"/> (its newest turns when it was too long).</summary>
    internal static JsonObject ToJson(ChatConversation c, List<ChatTurn>? turns = null)
    {
        turns ??= [.. c.Turns.TakeLast(MaxTurns)];
        var o = new JsonObject
        {
            ["schema"] = Schema, ["id"] = c.Id.ToString("D"), ["title"] = c.Title,
            ["updated"] = c.Updated.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            ["turns"] = new JsonArray([.. turns.Select(Turn)]),
        };
        if (c.Folder.Length > 0) o["folder"] = c.Folder;
        if (c.Named) o["named"] = true;
        // S6.47: the turns cut off the front move the summary's count with them
        int cut = c.Turns.Count - turns.Count;
        if (c.From is { } from) o["branch"] = new JsonObject { ["parent"] = from.Parent.ToString("D"), ["turn"] = from.Turn };
        if (c.Cloud is { } cloud) o["cloud"] = new JsonObject { ["name"] = cloud.Name, ["host"] = cloud.Host };
        if (c.Memory is { } memory) o["memory"] = ChatMemory.ToJson(memory);          // S6.LH4 (M8 A)
        if (c.NoMemory) o["noMemory"] = true;          // S6.LH4 (M10 A)
        if (c.Summary is { } s && s.Turns - cut >= 1 && s.Turns - cut < turns.Count)
        {
            o["summary"] = new JsonObject { ["text"] = s.Text, ["turns"] = s.Turns - cut };
            if (s.Auto) o["summary"]!["auto"] = true;    // S6.LH2 (C10 A): only when it is
        }
        return o;
    }

    private static JsonNode Turn(ChatTurn t)
    {
        var o = new JsonObject { ["role"] = t.Role, ["text"] = t.Text };
        if (t.Stopped) o["stopped"] = true;
        if (t.Broke) o["broke"] = true;          // codex677 #12
        if (t.Steer) o["steer"] = true;          // S6.LH3 (D10 A)
        if (t.Todos is { Count: > 0 } todos) o["todos"] = ChatTodos.ToJson(todos);          // S6.LH3 (D3 A)
        if (ChatChange.ToJson(t.Changes) is { } changes) o["changes"] = changes;          // S6.LH5 (G12 A)
        if (t.Done is { Length: > 0 } done) o["done"] = done;
        // CHAT_VERSIONS (V9 A): only when there are 2 or more; the turn's own text is the one shown
        if (t.Versions is { Count: >= 2 } versions)
        {
            o["versions"] = new JsonArray([.. versions.Select(Version)]);
            o["shown"] = Math.Clamp(t.Shown, 0, versions.Count - 1);
        }
        if (t.Attachments is { Count: > 0 } files)
            o["attachments"] = new JsonArray([.. files.Select(a => (JsonNode)new JsonObject { ["name"] = a.Name, ["kind"] = a.Kind, ["text"] = a.Text })]);
        // S6.46 (K5 A): the cards, with the words they showed
        if (t.Citations is { Count: > 0 } cards) o["citations"] = ChatKnowledge.ToJson(cards);
        // S6.49: a side-by-side answer, with the ones not chosen
        if (t.Side is { } side)
            o["side"] = new JsonObject
            {
                ["name"] = side.Name, ["model"] = side.Model,
                ["others"] = new JsonArray([.. side.Others.Select(x => Other(x))]),
            };
        return o;
    }

    /// <summary>CHAT_VERSIONS (V3, V14 A): one version of an answer; what it does not have is left out.</summary>
    private static JsonNode Version(ChatVersion v)
    {
        var o = new JsonObject { ["text"] = v.Text };
        if (v.Stopped) o["stopped"] = true;
        if (v.Broke) o["broke"] = true;
        if (v.Done is { Length: > 0 } done) o["done"] = done;
        if (v.Citations is { Count: > 0 } cards) o["citations"] = ChatKnowledge.ToJson(cards);
        if (v.Model.Length > 0) o["model"] = v.Model;
        if (v.At is { } at) o["at"] = at.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        if (v.Todos is { Count: > 0 } todos) o["todos"] = ChatTodos.ToJson(todos);
        if (ChatChange.ToJson(v.Changes) is { } changes) o["changes"] = changes;          // S6.LH5 (G12 A)
        return o;
    }

    /// <summary>CHAT_VERSIONS: the versions as read (the last <see cref="ChatVersion.Max"/>); null when fewer than 2 (or not understood).</summary>
    private static List<ChatVersion>? VersionsOf(JsonNode? node)
    {
        if (node is not JsonArray a) return null;
        static string Cut(string? s, int max) => s is null ? "" : s.Length > max ? s[..max] : s;
        var all = a.OfType<JsonObject>().Select(v => new ChatVersion(Cut(Str(v["text"]), ChatModelClient.MaxAnswerChars), v["stopped"]?.GetValueKind() == JsonValueKind.True,
            v["broke"]?.GetValueKind() == JsonValueKind.True, Str(v["done"]) is { Length: > 0 } done ? ChatToolResults.Head(done, MaxDone) : null, ChatKnowledge.FromJson(v["citations"]),
            Cut(Str(v["model"]), 120), DateTimeOffset.TryParse(Str(v["at"]), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var at) ? at : null,
            ChatTodos.FromJson(v["todos"]), ChatChange.FromJson(v["changes"]))).ToList();
        return all.Count >= 2 ? all.Count > ChatVersion.Max ? all[^ChatVersion.Max..] : all : null;
    }

    /// <summary>CHAT_RISKS R1b A: a side not chosen; "stopped" only when it was.</summary>
    private static JsonNode Other(ChatOther x)
    {
        var o = new JsonObject { ["name"] = x.Name, ["model"] = x.Model, ["text"] = x.Text };
        if (x.Stopped) o["stopped"] = true;
        return o;
    }

    private static readonly string[] SideNames = ["A", "B", "beam"];

    /// <summary>S6.49: a side-by-side answer as read; null when it is not one (or not understood).</summary>
    private static ChatSide? SideOf(JsonNode? node)
    {
        if (node is not JsonObject o || Str(o["name"]) is not { } name || !SideNames.Contains(name)) return null;
        static string Cut(string? s, int max) => s is null ? "" : s.Length > max ? s[..max] : s;
        var others = (o["others"] as JsonArray ?? []).OfType<JsonObject>().Take(2)
            .Where(x => Str(x["name"]) is { } n && SideNames.Contains(n) && n != name)
            .Select(x => new ChatOther(Str(x["name"])!, Cut(Str(x["model"]), 120), Cut(Str(x["text"]), ChatModelClient.MaxAnswerChars), x["stopped"] is JsonValue v && v.TryGetValue(out bool s) && s)).ToList();
        return new ChatSide(name, Cut(Str(o["model"]), 120), others);
    }

    /// <summary>S6.43: a folder's name as kept: trimmed, at most 40 characters, no line breaks; "" = 未分類.</summary>
    public static string FolderName(string? name)
    {
        string n = (name ?? "").ReplaceLineEndings(" ").Trim();
        return n.Length <= 40 ? n : n[..40];
    }

    /// <summary>S6.43 (LC7 A): the file goes to _to_delete in the chat folder (the person empties it). False when it could not.</summary>
    public bool Delete(Guid id)
    {
        lock (_writing)
        {
            try
            {
                var info = new FileInfo(PathOf(id));
                if (!info.Exists || !Plain(info) || !Plain(new DirectoryInfo(Folder))) return false;
                string bin = System.IO.Path.Combine(Folder, ToDelete);
                Directory.CreateDirectory(bin);
                // agy S6.43 #6: _to_delete must be a plain folder (not a link to somewhere else)
                if (!Plain(new DirectoryInfo(bin))) return false;
                string target = System.IO.Path.Combine(bin, info.Name);
                for (int n = 2; File.Exists(target); n++)
                    target = System.IO.Path.Combine(bin, System.IO.Path.GetFileNameWithoutExtension(info.Name) + "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".json");
                info.MoveTo(target);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    public const string ToDelete = "_to_delete";

    /// <summary>agy S6.43 #3: changes the conversation as it is on the disk now (not an older copy); false when it is not there
    /// (deleted: it does not come back) or could not be written.</summary>
    public bool Update(Guid id, Func<ChatConversation, ChatConversation> change, bool trim = true)
    {
        lock (_writing)
        {
            if (Load(id) is not { } now) return false;
            var changed = change(now);
            return changed.Id == id && Save(changed, trim);
        }
    }

    /// <summary>The first words the person said, as the title.</summary>
    public static string TitleOf(IReadOnlyList<ChatTurn> turns)
    {
        string first = turns.FirstOrDefault(t => t.Role == "user")?.Text.ReplaceLineEndings(" ").Trim() ?? "";
        return first.Length <= 40 ? first : first[..40] + "…";
    }
}
