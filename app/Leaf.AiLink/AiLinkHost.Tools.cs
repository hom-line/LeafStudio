using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Bridge;

/// <summary>S6.82 (K4 A): the tools. Every path is checked against the program's own folders; every answer is masked and limited.</summary>
public sealed partial class AiLinkHost
{
    private sealed class No(string why) : Exception(why);

    /// <summary>One tool call; the settings page's record is told afterwards.</summary>
    internal async Task<(string Text, bool Error)> Call(Guid id, string tool, JsonObject args, CancellationToken cancel)
    {
        Interlocked.Increment(ref _running);
        _lastCall[id] = _clock.GetUtcNow();
        Changed?.Invoke();
        try { return await CallOnce(id, tool, args, cancel).ConfigureAwait(false); }
        finally
        {
            Interlocked.Decrement(ref _running);
            _lastCall[id] = _clock.GetUtcNow();
            Changed?.Invoke();
        }
    }

    private async Task<(string Text, bool Error)> CallOnce(Guid id, string tool, JsonObject args, CancellationToken cancel)
    {
        var pairing = Find(id);
        if (pairing is null) return ("This program's pairing was revoked in Leaf Studio.", true);
        string target = (string?)(args["path"] as JsonValue) ?? (string?)(args["folder"] as JsonValue) ?? (string?)(args["projectId"] as JsonValue) ?? (string?)(args["project"] as JsonValue) ?? "";
        if (pairing.Paused)
        {
            _store.Record(_clock.GetUtcNow(), pairing.Name, tool, target, "refused: paused");
            return ("The person paused you in Leaf Studio. Nothing can be read or added until they press 繼續 (Resume) in its AI task manager.", true);
        }
        if (!Rate(id))
        {
            _store.Record(_clock.GetUtcNow(), pairing.Name, tool, target, "refused: too many");
            return ("Too many calls: at most " + AiLinkContract.PerMinute + " a minute. Wait a little.", true);
        }
        try
        {
            string text = await Run(pairing, tool, args, cancel).ConfigureAwait(false);
            // Codex review: what it may read can change while a slow call runs; the answer goes only under what holds now
            var now = Find(id) ?? throw new No("This program's pairing was revoked in Leaf Studio.");
            // Copilot review: paused while a slow call ran: the answer is not given
            if (now.Paused) throw new No("The person paused you in Leaf Studio. Nothing can be read or added until they press 繼續 (Resume) in its AI task manager.");
            if (!now.Scope.Folders.SequenceEqual(pairing.Scope.Folders, StringComparer.OrdinalIgnoreCase))
                throw new No("What you may read was changed in Leaf Studio meanwhile: ask leaf_scope and try again.");
            cancel.ThrowIfCancellationRequested();
            _store.Record(_clock.GetUtcNow(), pairing.Name, tool, target, "ok");
            return (AiLinkContract.Mask(text), false);
        }
        catch (No no)
        {
            _store.Record(_clock.GetUtcNow(), pairing.Name, tool, target, "refused: " + no.Message);
            return (no.Message, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or InvalidOperationException)
        {
            _store.Record(_clock.GetUtcNow(), pairing.Name, tool, target, "failed: " + e.GetType().Name);
            return ("Leaf Studio could not read it.", true);
        }
    }

    private async Task<string> Run(AiPairing p, string tool, JsonObject args, CancellationToken cancel)
    {
        var scope = p.Scope;
        switch (tool)
        {
            case AiLinkContract.RequestTool: return "This program is already allowed. Ask leaf_scope for the folders it may read, leaf_projects for the Leaf projects.";
            case AiLinkContract.ProjectRequestTool:
            {
                string name = Must(args, "project");
                if (name.Trim().Length is 0 or > 200) throw new No("Give the project's name.");
                var (said, error) = await _port.AskProject(p.Id, p.Name, name.Trim(), (string?)(args["access"] as JsonValue) == "edit", cancel).ConfigureAwait(false);
                return error ? throw new No(said) : said;
            }
            case var _ when AiProjectDesk.Actions.ContainsKey(tool):
            {
                var desk = Projects?.Invoke() ?? throw new No("The person has no Leaf projects yet.");
                var (said, error) = await desk.Call(p.Id, p.Name, tool, args, () => Find(p.Id) is { Paused: false }, cancel).ConfigureAwait(false);
                return error ? throw new No(said) : said;
            }
            case AiLinkContract.FolderRequestTool:
            {
                string folder = Must(args, "folder");
                string given = scope.Folders.FirstOrDefault(f => string.Equals(Path.TrimEndingDirectorySeparator(folder), f, StringComparison.OrdinalIgnoreCase))
                    ?? throw new No("Not one of your folders: give a folder as leaf_scope gives it.");
                if (scope.EditUntil(given, _clock.GetUtcNow()) is { } until)
                    return "You may propose changes in " + given + " already, until " + until.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".";
                var (said, error) = await _port.AskFolderEdit(p.Id, p.Name, given, cancel).ConfigureAwait(false);
                return error ? throw new No(said) : said;
            }
            case "leaf_file_propose": return Propose(p, args);
            case "leaf_file_proposals": return Proposals(p);
            case "leaf_scope":
            {
                var sb = new StringBuilder("You may read these folders:\n");
                var at = _clock.GetUtcNow();
                foreach (string f in scope.Folders)
                    sb.Append("  ").Append(f).AppendLine(scope.EditUntil(f, at) is { } until
                        ? "  (you may propose changes, until " + until.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ": leaf_file_propose)" : "  (read only; leaf_request_folder_edit asks for more)");
                if (scope.Folders.Count == 0) sb.AppendLine("  (none)");
                sb.AppendLine("The Leaf projects the person gave you: call leaf_projects.");
                return sb.ToString();
            }
            case "leaf_list_files":
            {
                if ((string?)args["path"] is not { Length: > 0 } path) return string.Join("\n", scope.Folders.DefaultIfEmpty("(no folder was given to you)"));
                string folder = Inside(path, scope);
                if (!Directory.Exists(folder)) throw new No("Not a folder: " + path);
                var sb = new StringBuilder(folder).AppendLine();
                int n = 0;
                foreach (var e in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 }).OrderBy(e => e is FileInfo).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
                {
                    if (Bad(e.Name) || e.Attributes.HasFlag(FileAttributes.ReparsePoint) || _forbidden.Any(f => Under(e.FullName, f))) continue;
                    if (++n > AiLinkContract.MostListed)
                    {
                        sb.AppendLine("(more not listed)");
                        break;
                    }
                    sb.Append(e is DirectoryInfo ? "  [folder] " : "  ").Append(e.Name);
                    if (e is FileInfo fi) sb.Append("  ").Append(fi.Length.ToString(CultureInfo.InvariantCulture)).Append(" bytes");
                    sb.AppendLine();
                }
                Same(folder);          // the folder was not swapped for a link while it was listed
                return sb.ToString();
            }
            case "leaf_read_file": return ReadText(Inside(Must(args, "path"), scope, file: true), (int?)args["startLine"] ?? 1, (int?)args["lines"]);
            case "leaf_file_summary":
            {
                string file = Inside(Must(args, "path"), scope, file: true);
                string text = await _port.Summary(file, cancel).ConfigureAwait(false) ?? throw new No("Leaf Studio has no viewer for this file.");
                Same(file);
                return Cut(text, AiLinkContract.MaxSummary);
            }
            case "leaf_code_outline":
            {
                string file = Inside(Must(args, "path"), scope, file: true);
                string text = await _port.Outline(file, cancel).ConfigureAwait(false) ?? throw new No("Leaf Studio does not know this file's language.");
                Same(file);
                return Cut(text, AiLinkContract.MaxSummary);
            }
            case "leaf_git":
            {
                string folder = Inside(Must(args, "folder"), scope);
                if (!Directory.Exists(folder)) throw new No("Not a folder.");
                // Codex, Copilot review: only the changes inside what it may read, never a secret's name or its lines
                return Cut(await _port.Git(folder, (bool?)args["diff"] == true, f => Listed(f, scope), cancel).ConfigureAwait(false), AiLinkContract.MaxRead);
            }
            case "leaf_now":
            {
                var shown = await _port.Now(cancel).ConfigureAwait(false);
                var sb = new StringBuilder();
                foreach (var w in shown)
                {
                    string? folder = w.Folder is { } f && Allowed(f, scope) ? f : null;
                    string? file = w.File is { } x && Allowed(x, scope) ? x : null;
                    if (folder is null && file is null) continue;          // another program's project: not even its name
                    sb.Append(w.Window).Append(": ");
                    if (folder is not null) sb.Append("folder ").Append(folder).Append("; ");
                    if (file is not null) sb.Append("file ").Append(file);
                    if (file is not null && w.FirstLine is { } a) sb.Append(", lines ").Append(a).Append('–').Append(w.LastLine ?? a);
                    sb.AppendLine();
                }
                return sb.Length > 0 ? sb.ToString() : "Leaf Studio shows nothing you may read now.";
            }
            case "leaf_show":
            {
                string file = Inside(Must(args, "path"), scope, file: true);
                return await _port.Show(file, cancel).ConfigureAwait(false) ? "Shown in Leaf Studio: " + file : throw new No("Leaf Studio could not show it now.");
            }
            default: throw new No("Leaf Studio has no tool " + tool + ".");
        }
    }

    private static string Must(JsonObject args, string name) => (string?)args[name] is { Length: > 0 } s ? s : throw new No(name + " is missing.");

    /// <summary>What a piece of text costs in the answer: its UTF-8 bytes, and more for what JSON writes as an escape (Codex review:
    /// the limits are bytes, and the answer must stay under the pipe's line limit).</summary>
    internal static int Cost(char c) => c < 0x80 ? (c is '"' or '\\' || c < 0x20 ? 6 : 1) : c is >= '\ud800' and <= '\udfff' ? 2 : c < 0x800 ? 2 : 3;

    internal static int Cost(string s)
    {
        int n = 0;
        foreach (char c in s) n += Cost(c);
        return n;
    }

    internal static string Cut(string text, int most)
    {
        int n = 0;
        for (int i = 0; i < text.Length; i++)
            if ((n += Cost(text[i])) > most)
            {
                if (i > 0 && char.IsHighSurrogate(text[i - 1])) i--;
                return text[..i] + "\n(cut: more than " + most + " bytes)";
            }
        return text;
    }

    // ------------------------------------------------------------------ paths

    private bool Allowed(string path, AiScope scope)
    {
        try
        {
            Inside(path, scope);
            return true;
        }
        catch (No) { return false; }
    }

    /// <summary>A name never given: a secret's (keys, .env, .git), or one Windows would read without its trailing dot or space.</summary>
    private static bool Bad(string part) => AiLinkContract.Secret(part) || part.EndsWith(' ') || part.EndsWith('.') && part is not ("." or "..");

    private static IEnumerable<string> Parts(string full) => full.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Skip(1);

    /// <summary>A path git names (it may be gone already): inside one of the program's folders, no secret's name in it, not forbidden.
    /// </summary>
    private bool Listed(string path, AiScope scope)
    {
        if (!Path.IsPathFullyQualified(path)) return false;
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return scope.Folders.Any(f => Under(full, f)) && !_forbidden.Any(f => Under(full, f)) && !Parts(full).Any(Bad);
    }

    /// <summary>The path as the disk names it, when it is inside one of the program's folders, through no link, no secret's name and
    /// no forbidden folder. Codex, Copilot review: checked on the name as given and again on the disk's own name (8.3 names such as
    /// ENV~1, trailing dots, the real case), every part from the drive down.</summary>
    internal string Inside(string path, AiScope scope, bool file = false)
    {
        if (path.Length > 1024 || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || path.IndexOf(':', 2) >= 0)
            throw new No("Give a full path inside a folder you may read (leaf_scope).");
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string? root = scope.Folders.FirstOrDefault(f => Under(full, f));
        if (root is null) throw new No("Not yours to read: " + path + ". Ask leaf_scope what you may read.");
        if (_forbidden.Any(f => Under(full, f)))
            throw new No("Leaf Studio never gives this folder.");
        if (path.Split('\\', '/').Any(p => p is ".." or ".") || Parts(full).Any(Bad)) throw new No(Secret);
        // no link from the given folder down (a link could lead anywhere)
        string rest = Path.GetRelativePath(root, full), at = root;
        if (new DirectoryInfo(root) is { Exists: true } top && top.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new No("The folder is a link: Leaf Studio does not follow links.");
        if (rest != ".")
            foreach (string part in rest.Split(Path.DirectorySeparatorChar))
            {
                at = Path.Combine(at, part);
                if ((File.Exists(at) || Directory.Exists(at)) && File.GetAttributes(at).HasFlag(FileAttributes.ReparsePoint)) throw new No("A link: Leaf Studio does not follow links.");
            }
        if (file && !File.Exists(full)) throw new No("No such file: " + path);
        if (!File.Exists(full) && !Directory.Exists(full)) throw new No("No such file or folder: " + path);
        // the disk's own names, compared with case: a folder may be set to tell "Work" from "work"
        string real = AiRealPath.Of(full) ?? throw new No("Leaf Studio could not open it.");
        string realRoot = AiRealPath.Of(root) ?? throw new No("Leaf Studio could not open the folder you were given.");
        if (!Under(real, realRoot, StringComparison.Ordinal)) throw new No("Not yours to read: " + path + ". Ask leaf_scope what you may read.");
        if (_forbiddenReal.Any(f => Under(real, f)) || Parts(real).Any(Bad)) throw new No(Secret);
        return real;
    }

    private const string Secret = "Leaf Studio never gives this file (keys, passwords, .env, .git, its own folders).";

    /// <summary>The checked path still leads where it led (not swapped for a link while it was read).</summary>
    private static void Same(string real)
    {
        if (!string.Equals(AiRealPath.Of(real), real, StringComparison.Ordinal)) throw new No("It changed while Leaf Studio read it: try again.");
    }

    private static bool Under(string path, string folder, StringComparison how = StringComparison.OrdinalIgnoreCase)
    {
        string f = Path.TrimEndingDirectorySeparator(folder);
        if (string.Equals(path, f, how)) return true;
        return path.StartsWith(f.EndsWith(Path.DirectorySeparatorChar) ? f : f + Path.DirectorySeparatorChar, how);          // D:\ as a folder too
    }

    /// <summary>Lines of a text file. Private keys are hidden over the whole file (a block that started before the first line asked
    /// stays hidden); a line longer than the limit is cut, not skipped for ever.</summary>
    private static string ReadText(string file, int start, int? lines)
    {
        var info = new FileInfo(file);
        if (info.Length > AiLinkContract.MaxFileToRead) throw new No("Too large to read as text (" + info.Length + " bytes): use leaf_file_summary.");
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (!string.Equals(AiRealPath.Of(stream.SafeFileHandle), file, StringComparison.Ordinal)) throw new No("It changed while Leaf Studio read it: try again.");
        byte[] head = new byte[(int)Math.Min(info.Length, 8192)];
        int got = stream.Read(head, 0, head.Length);
        if (!AiLinkContract.Utf16(head.AsSpan(0, got)) && Array.IndexOf(head, (byte)0, 0, got) >= 0) throw new No("Not a text file: use leaf_file_summary.");
        stream.Position = 0;
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var sb = new StringBuilder();
        int n = 0, shown = 0, cost = 0, from = Math.Max(1, start), most = Math.Clamp(lines ?? int.MaxValue, 1, 20000);
        bool cut = false, inKey = false;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            bool begins = AiLinkContract.KeyBegins(line), ends = AiLinkContract.KeyEnds(line);
            string said = inKey || begins || ends ? AiLinkContract.Hidden : line;
            if (begins) inKey = true;
            if (ends) inKey = false;
            if (++n < from) continue;
            if (shown >= most) { cut = true; break; }
            int c = Cost(said) + 1;
            if (cost + c > AiLinkContract.MaxRead)
            {
                cut = true;
                if (shown == 0)
                {
                    sb.Append(Cut(said, AiLinkContract.MaxRead - 200)).Append(" (this line is longer than " + AiLinkContract.MaxRead + " bytes: only its start)\n");
                    shown = 1;
                }
                break;
            }
            sb.Append(said).Append('\n');
            cost += c;
            shown++;
        }
        // S6.83b: what leaf_file_propose needs to know which version was read
        stream.Position = 0;
        string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
        string head2 = file + " (lines " + from + "–" + (from + shown - 1) + (cut ? "; more: use startLine " + (from + shown) : "; the end") + "; sha256 " + sha + ")\n";
        return head2 + sb;
    }
}
