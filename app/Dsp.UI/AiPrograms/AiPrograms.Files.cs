extern alias leafcore;

using Avalonia.Threading;
using DuplexScanPDF.Dsp;
using leafcore::Leaf.Bridge;

namespace DuplexScanPDF.Shell.UI.AiPrograms;

/// <summary>S6.83b (spec _handoff/S6_83b_WORKBENCH_PROPOSALS_SPEC_zh_TW.md, I1-I7 A): 可以提修改 in a program's folders, the changes of
/// files it proposed, and the small window when it asks.</summary>
public sealed partial class AiPrograms
{
    /// <summary>The changes of files the programs proposed (null: AI access cannot be used here).</summary>
    public AiFileProposalStore? Files { get; }

    /// <summary>S6.83b: the small window for a folder: the program's name and the folder. The answer, and whether 可以提修改 was chosen. The view
    /// sets it; tests give their own.</summary>
    public Func<string, string, CancellationToken, Task<(AiAllowAnswer Answer, bool Edit)>>? AskFolderAllow { get; set; }

    /// <summary>The AI task manager's 看提案: the 工作台 at that folder, with its AI 提案 shown. The view sets it.</summary>
    public Func<string, Task>? ShowProposals { get; set; }

    /// <summary>可以提修改 in its folder <paramref name="folder"/> for 30 days from now (延長 too), or 唯讀 again. False: it could not.</summary>
    public bool SetEdit(Guid id, string folder, bool edit)
    {
        try
        {
            if (OperatingSystem.IsWindows() && _host is { } host) return host.SetEdit(id, folder, edit);
            if (_folder is null) return false;
            var store = new AiLinkStore(_folder);
            bool found = false;
            var now = Clock.GetUtcNow();
            store.Save([.. store.Load().Select(p =>
            {
                if (p.Id != id || p.Scope.Folders.FirstOrDefault(f => string.Equals(f, folder, StringComparison.OrdinalIgnoreCase)) is not { } f) return p;
                found = true;
                var e = new Dictionary<string, DateTimeOffset>(p.Scope.Edit, StringComparer.OrdinalIgnoreCase);
                if (edit) e[f] = now + BridgeStore.GrantLife;
                else e.Remove(f);
                return p with { Scope = p.Scope with { Edit = e } };
            })]);
            if (found && !edit) Files?.Void(x => x.Pairing == id && string.Equals(x.Folder, folder, StringComparison.OrdinalIgnoreCase), "the person made the folder read-only", now);
            return found;
        }
        finally { Raise(); }
    }

    /// <summary>What the person decided goes into the record (a line of the person's, not a call of the program).</summary>
    public bool DecideFile(Guid id, AiProposalState to, string? note)
    {
        if (Files is not { } files) return false;
        var p = files.All().FirstOrDefault(x => x.Id == id);
        if (p is null || !files.Decide(id, to, note, Clock.GetUtcNow())) return false;
        if (_folder is not null)
            (_store ??= new AiLinkStore(_folder)).Record(Clock.GetUtcNow(), p.Program, AiLinkStore.PersonTool + to.ToString().ToLowerInvariant(), p.Path, "ok");
        return true;
    }

    // ------------------------------------------------------------------ a program asks to propose changes in a folder (I1 A)

    /// <summary>leaf_request_folder_edit (not on the window's thread): answers at once, as <see cref="AskProject"/>, with the same rules.</summary>
    internal (string Text, bool Error) AskFolder(Guid pairing, string name, string folder)
    {
        string quiet = name + "\nfolder\n" + folder.ToUpperInvariant();
        lock (_ringing)
        {
            var now = Clock.GetUtcNow();
            foreach (string gone in _quiet.Where(q => q.Value <= now).Select(q => q.Key).ToList()) _quiet.Remove(gone);
            if (NeverAsk.Contains(name, StringComparer.OrdinalIgnoreCase)) return ("The person asked Leaf Studio not to ask them for you again.", true);
            if (_quiet.ContainsKey(quiet)) return ("The person said no a little while ago. Do not ask again for now.", true);
            if (_disposed || _ringer is not null || _asking || AskFolderAllow is null) return ("The person is being asked something else. Try again in a minute.", true);
            _askedAt.RemoveAll(t => now - t >= QuietTime);
            if (_askedAt.Count >= MostAsked) return ("Leaf Studio has asked the person too often. Try again later.", true);
            _askedAt.Add(now);
            _ringer = name;
        }
        Dispatcher.UIThread.Post(() => _ = AskFolderFor(pairing, name, folder, quiet));
        return ("Leaf Studio asked the person to let you propose changes in " + folder + ". Only they can allow it. Call leaf_scope in a minute to see.", false);
    }

    private async Task AskFolderFor(Guid pairing, string name, string folder, string quiet)
    {
        Raise();
        var answer = AiAllowAnswer.No;
        try
        {
            if (_asking || _disposed || AskFolderAllow is not { } ask) return;
            _asking = true;
            bool edit;
            try
            {
                using var late = CancellationTokenSource.CreateLinkedTokenSource(_ending.Token);
                late.CancelAfter(AllowTime);
                try { (answer, edit) = await ask(name, folder, late.Token); }
                catch (OperationCanceledException) { (answer, edit) = (AiAllowAnswer.No, false); }
            }
            finally { _asking = false; }
            if (_disposed) return;
            // 唯讀 chosen: it stays as it was
            if (answer == AiAllowAnswer.Yes && edit && Pairings.Any(x => x.Id == pairing)) SetEdit(pairing, folder, true);
            if (answer == AiAllowAnswer.Never) Saved(() => _settings.SaveAiNeverAsk([.. NeverAsk, name]));
        }
        finally
        {
            lock (_ringing)
            {
                if (answer is AiAllowAnswer.No or AiAllowAnswer.Never) _quiet[quiet] = Clock.GetUtcNow() + QuietTime;
                _ringer = null;
            }
            Raise();
        }
    }
}

/// <summary>S6.83d (spec _handoff/S6_83d_PAIR_FOLDER_SPEC_zh_TW.md, J1-J5 A): a folder the person chose themselves for a program.</summary>
public sealed partial class AiPrograms
{
    /// <summary>J5 A: the pairing card's two minutes stand still while the person chooses a folder.</summary>
    public void HoldPairing(bool hold)
    {
        if (OperatingSystem.IsWindows()) _host?.HoldAsk(hold);
    }

    /// <summary>J2 A: why <paramref name="folder"/> may not be given (a text key), or null. Leaf Studio's own folders and those of
    /// %APPDATA% and %LOCALAPPDATA% (or inside them); a whole drive; the person's whole user folder, or one above it.</summary>
    public string? WhyNot(string folder) => WhyNot(folder,
        [.. _forbidden, DataFolders.AppData(), DataFolders.KnownAppData(), DataFolders.LocalAppData(), DataFolders.KnownLocalAppData()],
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    internal static string? WhyNot(string folder, IReadOnlyList<string> forbidden, string profile)
    {
        if (folder.Length == 0 || !Path.IsPathFullyQualified(folder)) return "ai.pick.bad";
        string f = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        static bool Within(string inner, string outer) => string.Equals(inner, outer, StringComparison.OrdinalIgnoreCase)
            || inner.StartsWith(outer + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        foreach (string no in forbidden)
            if (no.Length > 0 && Within(f, Path.TrimEndingDirectorySeparator(Path.GetFullPath(no)))) return "ai.pick.leaf";
        if (Path.GetPathRoot(f) is { } root && string.Equals(Path.TrimEndingDirectorySeparator(root), f, StringComparison.OrdinalIgnoreCase)) return "ai.pick.big";
        if (profile.Length > 0 && Within(Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile)), f)) return "ai.pick.big";
        return null;
    }
}
