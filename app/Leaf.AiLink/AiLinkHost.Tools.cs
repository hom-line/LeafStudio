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
            case AiLinkContract.RulesTool: return AiLinkContract.Rules;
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
                return Do(() => AiFolderFiles.List(folder, _forbidden));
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
    internal static int Cost(char c) => AiFolderFiles.Cost(c);

    internal static int Cost(string s) => AiFolderFiles.Cost(s);

    internal static string Cut(string text, int most) => AiFolderFiles.Cut(text, most);

    /// <summary>S6.LH5: what AiFolderFiles refuses, as this host's own refusal (the same message).</summary>
    private static T Do<T>(Func<T> work)
    {
        try { return work(); }
        catch (AiFolderFiles.Refused r) { throw new No(r.Message); }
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
    private static bool Bad(string part) => AiFolderFiles.Bad(part);

    /// <summary>A path git names (it may be gone already): inside one of the program's folders, no secret's name in it, not forbidden.
    /// </summary>
    private bool Listed(string path, AiScope scope) => AiFolderFiles.Listed(path, scope.Folders, _forbidden);

    /// <summary>The path as the disk names it, when it is inside one of the program's folders (S6.LH5: <see cref="AiFolderFiles.Inside"/>).</summary>
    internal string Inside(string path, AiScope scope, bool file = false) => Do(() => AiFolderFiles.Inside(path, scope.Folders, _forbidden, _forbiddenReal, file));

    private const string Secret = AiFolderFiles.Secret;

    /// <summary>The checked path still leads where it led (not swapped for a link while it was read).</summary>
    private static void Same(string real) => Do(() => { AiFolderFiles.Same(real); return 0; });

    private static bool Under(string path, string folder, StringComparison how = StringComparison.OrdinalIgnoreCase) => AiFolderFiles.Under(path, folder, how);

    /// <summary>Lines of a text file (S6.LH5: <see cref="AiFolderFiles.ReadText"/>).</summary>
    private static string ReadText(string file, int start, int? lines) => Do(() => AiFolderFiles.ReadText(file, start, lines));
}
