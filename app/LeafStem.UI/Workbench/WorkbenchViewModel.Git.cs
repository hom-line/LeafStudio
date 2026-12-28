using Avalonia.Threading;
using AvaloniaEdit.Document;
using LeafStem.Engine.Git;

namespace LeafStem.UI.Workbench;

/// <summary>S6.73 (spec _handoff/S6_73_GIT_SPEC_zh_TW.md, G1-G6 A): 版本控制 of the open folder. Only while 允許執行程式 is on (G1 A): a
/// repository's own settings can start programs as soon as git looks at it. Nothing goes on the network (LocalGitService refuses push, pull,
/// fetch, clone). The marks beside the lines are of the saved file (G3 A); a block is put back in the text, never on the disk (G4 A); a
/// commit is asked first (G5 A).</summary>
public sealed partial class WorkbenchViewModel
{
    private readonly LocalGitService _gitService = new(TimeSpan.FromSeconds(20));
    private CancellationTokenSource? _gitReading;
    private int _gitAsked, _hunksAsked, _soon;
    private bool _gitWanted;
    private string? _hunksText;          // the text the blocks were found in
    private string? _gitRoot;          // the folder that Git was read for
    private CancellationTokenSource _gitScope = new();          // all git of this folder and switch: another folder or off cancels it
    private DateTime _watchedRead;
    private bool _watchedLater;

    private CancellationToken GitToken => _gitScope.Token;

    /// <summary>The last status; null: not looked at (off, no folder, not a repository).</summary>
    public GitStatusSnapshot? Git { get; private set; }

    /// <summary>The folder of the repository (the open folder or one above it); the names in <see cref="Git"/> are from there.</summary>
    public string? GitTop { get; private set; }

    /// <summary>A text key of why there is no status ("" when there is one).</summary>
    public string GitState { get; private set; } = "workbench.git.off";

    /// <summary>The changed blocks of <see cref="HunksOf"/> against what git has (the index, as 「git diff」); of the file as saved.</summary>
    public IReadOnlyList<GitLineDiffHunk> Hunks { get; private set; } = [];
    public DocumentTab? HunksOf { get; private set; }

    /// <summary>The file shown has changes that are not saved: its marks are not shown, they come again when it is saved (G3 A).</summary>
    public bool HunksOld => Git is not null && Active is { Dirty: true } tab && Root is { } root && WorkbenchFile.In(tab.FullPath, root);

    /// <summary>For the tests: git is being asked or is about to be.</summary>
    internal int GitWorking { get; private set; }

    private async Task<T> GitWork<T>(Func<Task<T>> what)
    {
        GitWorking++;
        try { return await what(); }
        finally { GitWorking--; }
    }

    /// <summary>Off, or another folder: what was shown goes at once, and what is still being asked is not shown.</summary>
    private void GitForget(string state)
    {
        _gitAsked++;
        _hunksAsked++;
        _gitReading?.Cancel();
        _gitScope.Cancel();
        _gitScope.Dispose();
        _gitScope = new CancellationTokenSource();
        if (Comparing is { Title: "workbench.git.compare.of" }) Compare(null);
        _hunksText = null;
        SetGit(null, null, state);
    }

    private void GitNotice(WorkbenchChange what)
    {
        switch (what)
        {
            case WorkbenchChange.Folder:
                if (!string.Equals(Root, _gitRoot, StringComparison.OrdinalIgnoreCase))          // another folder: nothing of the old one stays or goes on
                {
                    _gitRoot = Root;
                    GitForget(Root is null ? "workbench.git.nofolder" : "workbench.git.reading");
                }
                GitSoon();
                break;
            case WorkbenchChange.Document or WorkbenchChange.Tabs: GitSoon(status: false); break;
            case WorkbenchChange.Dirty:
                if (Active is { Dirty: false }) GitSoon();          // saved, or taken back to what was saved
                else Changed?.Invoke(WorkbenchChange.Git);
                break;
        }
    }

    /// <summary>The status (or only the marks) again, a moment later: many reasons can come together.</summary>
    /// <summary>The file watcher: at most once in 3 s (a filter of the repository that writes in the folder would else make git read again and again).</summary>
    internal void GitWatched()
    {
        var now = DateTime.UtcNow;
        var wait = TimeSpan.FromSeconds(3) - (now - _watchedRead);
        if (wait > TimeSpan.Zero)
        {
            if (_watchedLater) return;
            _watchedLater = true;          // once more when the time is over, so the last change is read
            _ = GitWork(async () =>
            {
                await Task.Delay(wait);
                _watchedLater = false;
                if (!_ending.IsCancellationRequested) GitWatched();
                return 0;
            });
            return;
        }
        _watchedRead = now;
        GitSoon();
    }

    public void GitSoon(bool status = true)
    {
        _gitWanted |= status;
        int mine = ++_soon;
        _ = GitWork(async () =>
        {
            await Task.Delay(150);
            if (mine != _soon || _ending.IsCancellationRequested) return 0;
            bool read = _gitWanted;
            _gitWanted = false;
            if (read) await ReadGit();
            await ReadHunks();
            return 0;
        });
    }

    /// <summary>Ctrl+R and the pane's 重新整理: the status now. Off, or no folder: nothing is run.</summary>
    public Task RefreshGit() => GitWork(async () => { await ReadGit(); await ReadHunks(); return 0; });

    private async Task ReadGit()
    {
        string? root = Root;
        if (!RunAllowed || root is null)
        {
            _gitAsked++;
            _gitReading?.Cancel();
            SetGit(null, null, root is null ? "workbench.git.nofolder" : "workbench.git.off");
            return;
        }
        int mine = ++_gitAsked;
        if (Git is null) SetGit(null, null, "workbench.git.reading");
        _gitReading?.Cancel();
        _gitReading = CancellationTokenSource.CreateLinkedTokenSource(_ending.Token, GitToken);
        var token = _gitReading.Token;
        (bool Started, string? Top, string Said) top;
        GitStatusSnapshot? status = null;
        try
        {
            top = await Task.Run(() => _gitService.GetTopLevelAsync(root, token), token);
            if (top.Top is { } at) status = await Task.Run(() => _gitService.GetStatusAsync(at, token), token);
        }
        catch (OperationCanceledException) { return; }
        if (mine != _gitAsked || Root != root || _ending.IsCancellationRequested) return;
        if (!RunAllowed) SetGit(null, null, "workbench.git.off");
        else if (!top.Started) SetGit(null, null, "workbench.git.nogit");
        // S6.77 (Q3 A #4): the folder opened is a project's own .git (or inside it): said so, not "not in a Git project"
        else if (top.Top is null && InsideGitFolder(root)) SetGit(null, null, "workbench.git.insidegit");
        else if (top.Top is null || status is not { IsGitRepository: true }) SetGit(null, null, "workbench.git.notrepo");
        else SetGit(status, top.Top, "");
    }

    /// <summary>S6.77 (Q3 A #4): the folder or one above it is named .git.</summary>
    internal static bool InsideGitFolder(string folder)
    {
        for (var d = new DirectoryInfo(folder); d is not null; d = d.Parent)
            if (string.Equals(d.Name, ".git", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private void SetGit(GitStatusSnapshot? status, string? top, string state)
    {
        if (status is null && Git is null && GitState == state && Hunks.Count == 0) return;
        (Git, GitTop, GitState) = (status, top, state);
        if (status is null) (Hunks, HunksOf, _hunksText) = ([], null, null);
        Changed?.Invoke(WorkbenchChange.Git);
    }

    /// <summary>The marks of the file shown, when it is saved and in the open folder.</summary>
    private async Task ReadHunks()
    {
        int mine = ++_hunksAsked;
        var tab = Active;
        string? top = GitTop, root = Root;
        if (Git is null || top is null || root is null || tab is null || tab.Dirty || !WorkbenchFile.In(tab.FullPath, root) || tab.File?.Look != FileLook.Full)          // as the 工作台 shows text only
        {
            if (Hunks.Count > 0 || HunksOf is not null) (Hunks, HunksOf) = ([], null);
            Changed?.Invoke(WorkbenchChange.Git);
            return;
        }
        string path = tab.FullPath;
        string? text = tab.Document?.Text;          // what the blocks are of: the file on the disk has to be this text
        // a rename: against the old name's text in HEAD
        string? from = Git.Changes.FirstOrDefault(c => c.StatusCode == "R" && c.OldPath is not null && c.FullPath.Equals(path, StringComparison.OrdinalIgnoreCase))?.OldPath;
        var token = GitToken;
        string stamp = tab.File!.Stamp;          // the bytes the text was read from
        IReadOnlyList<GitLineDiffHunk> found;
        bool same;
        try
        {
            (found, same) = await Task.Run(async () =>
            {
                var hunks = await _gitService.GetWorkingFileLineDiffAsync(top, path, token, againstHead: true, renamedFrom: from);
                byte[] disk;
                try { disk = await File.ReadAllBytesAsync(path, token); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (hunks, false); }
                // a CR alone ends a line in the editor, not in git: the line numbers would not be the same
                bool lone = text is not null && System.Text.RegularExpressions.Regex.IsMatch(text, "\r(?!\n)");
                return (hunks, text is not null && !lone && stamp.Length > 0 && LeafStem.Orchestrator.Workspace.HumanWorkspaceFileService.StampOf(disk) == stamp);
            });
        }
        catch (OperationCanceledException) { return; }
        if (mine != _hunksAsked || !ReferenceEquals(Active, tab) || tab.Dirty || GitTop != top || !RunAllowed || _ending.IsCancellationRequested) return;
        if (!same)          // another program changed the file meanwhile, or it is not yet read again: these blocks are of another text
        {
            (Hunks, HunksOf, _hunksText) = ([], null, null);
            Changed?.Invoke(WorkbenchChange.Git);
            return;
        }
        (Hunks, HunksOf, _hunksText) = (found, tab, text);
        Changed?.Invoke(WorkbenchChange.Git);
    }

    /// <summary>The changes in the open folder (the repository can be larger), at most <see cref="GitShown"/>.</summary>
    public IReadOnlyList<GitFileChange> GitChanges(bool staged) =>
        Git is null || Root is not { } root ? [] : [.. Git.Changes.Where(c => c.IsStaged == staged && WorkbenchFile.In(c.FullPath, root)).Take(GitShown)];

    /// <summary>How many changes are elsewhere in the repository (outside the open folder).</summary>
    public int GitElsewhere => Git is null || Root is not { } root ? 0 : Git.Changes.Count(c => !WorkbenchFile.In(c.FullPath, root));

    public const int GitShown = 500;

    /// <summary>All of them in the open folder (the pane shows the first <see cref="GitShown"/>).</summary>
    public int GitCount(bool staged) => Git is null || Root is not { } root ? 0 : Git.Changes.Count(c => c.IsStaged == staged && WorkbenchFile.In(c.FullPath, root));

    /// <summary>The change of this file (not staged first), or null: it is as git has it.</summary>
    public GitFileChange? GitChangeOf(DocumentTab tab) => Git?.Changes.Where(c => c.FullPath.Equals(tab.FullPath, StringComparison.OrdinalIgnoreCase)).OrderBy(c => c.IsStaged).FirstOrDefault();

    /// <summary>+ (暫存) or − (取消暫存) of one file.</summary>
    public Task<string?> Stage(GitFileChange change, bool stage) => GitWork(async () =>
    {
        if (GitTop is not { } root || Git is null) return "workbench.git.off";
        if (!RunAllowed) return "workbench.run.off";
        string[] names = change is { StatusCode: "R", OldPath: { } old } && !stage ? [change.RelativePath, old] : [change.RelativePath];          // a rename: both names (a copy: its own)
        if (stage && Directory.Exists(change.FullPath)) return "workbench.git.folder";          // the file is a folder now: 「git add」 would take all in it
        var token = GitToken;          // of this folder, taken here (another folder later has another)
        var (ok, output) = stage
            ? await Task.Run(() => _gitService.StageFileAsync(root, change.RelativePath, token))
            : await Task.Run(() => _gitService.UnstageFileAsync(root, names, token));
        if (GitTop != root) return null;          // another folder meanwhile: not said there
        if (!ok) Say(Git5(output));
        await ReadGit();
        return ok ? null : "workbench.git.failed";
    });

    /// <summary>What git said, short enough for the line under the bar.</summary>
    private static string Git5(string output)
    {
        string text = (output ?? "").Trim().Replace("\r", "", StringComparison.Ordinal);
        return text.Length > 600 ? text[..600] + " …" : text;
    }

    /// <summary>Commit: what is staged and the message are shown first, and only 「Commit」 there commits (G5 A). A text key when it did not.</summary>
    public Task<string?> Commit(string message) => GitWork(async () =>
    {
        if (GitTop is not { } root || Git is null) return "workbench.git.off";
        message = (message ?? "").Trim();
        if (message.Length == 0) return "workbench.git.empty";
        // what is staged now, as git says it (not what was shown some time ago)
        var token = GitToken;
        var now = await Task.Run(() => _gitService.GetStatusAsync(root, token));
        if (!now.IsGitRepository || !RunAllowed) return "workbench.run.off";
        var staged = Staged(now);
        if (staged.Count == 0) return "workbench.git.nothing";
        if (staged.Count > CardFiles) return "workbench.git.many";          // the card names each one: more are committed in the 終端機
        if (now.Changes.Any(c => c.StatusCode == "U")) return "workbench.git.conflict";
        // what is staged, to the byte (the same names can have other contents later)
        string? tree = await Task.Run(() => _gitService.GetIndexTreeAsync(root, token));
        if (tree is null) return "workbench.git.failed";
        string branch = now.BranchName;
        string list = string.Format(System.Globalization.CultureInfo.InvariantCulture, T("workbench.git.ask.count"), staged.Count) + "\n" + string.Join("\n", staged);
        string shown = message;          // all of it (the box takes at most 4000 letters; the card scrolls)
        var (choice, _) = await Ask(() => string.Format(System.Globalization.CultureInfo.InvariantCulture, T("workbench.git.ask"), branch, list, shown),
            ["workbench.git.commit", "workbench.ask.cancel"]);
        if (choice != 0 || _ending.IsCancellationRequested) return "workbench.git.cancelled";
        if (!RunAllowed) return "workbench.run.off";
        // staged otherwise meanwhile (the 終端機, another program): what the card showed is not what would be committed
        var after = await Task.Run(() => _gitService.GetStatusAsync(root, token));
        string? treeAfter = await Task.Run(() => _gitService.GetIndexTreeAsync(root, token));
        if (!after.IsGitRepository || !Staged(after).SequenceEqual(staged) || after.BranchName != branch || treeAfter != tree || GitTop != root)
        {
            await ReadGit();
            return "workbench.git.moved";
        }
        var (ok, output) = await Task.Run(() => _gitService.CommitAsync(root, message, token));
        // what was committed: the confirmed contents, unless something staged in the moment between (a hook may stage, too)
        string? committed = ok ? await Task.Run(() => _gitService.GetHeadTreeAsync(root, token)) : null;
        if (GitTop != root) return ok ? null : "workbench.git.failed";
        Say(!ok ? Git5(output) : committed == tree ? T("workbench.git.done") : T("workbench.git.done.other"));
        await ReadGit();
        await ReadHunks();
        return ok ? null : "workbench.git.failed";
    });

    private static List<string> Staged(GitStatusSnapshot status) => [.. status.Changes.Where(c => c.IsStaged).Select(c => c.StatusCode + "  " + c.RelativePath + (c.OldPath is { } old ? "  ← " + old : ""))];

    /// <summary>How many staged files the card names one by one; it always says how many there are.</summary>
    public const int CardFiles = 200;

    /// <summary>The file beside what HEAD has (in the view of 比較).</summary>
    public Task<string?> CompareHead(GitFileChange change) => GitWork(async () =>
    {
        if (GitTop is not { } root || Git is null) return "workbench.git.off";
        if (!File.Exists(change.FullPath)) return "workbench.git.gone";
        await OpenFile(change.FullPath);
        if (Active is not { Document: not null } tab || !tab.FullPath.Equals(change.FullPath, StringComparison.OrdinalIgnoreCase)) return "workbench.git.gone";
        GitHeadDiffPair pair;
        var token = GitToken;
        try { pair = await Task.Run(() => _gitService.GetFileHeadDiffAsync(root, change.RelativePath, token, change.OldPath)); }          // a rename or copy: what HEAD had under the old name
        catch (OperationCanceledException) { return null; }
        if (!ReferenceEquals(Active, tab) || GitTop != root || !RunAllowed || _ending.IsCancellationRequested) return null;
        if (pair.Problem is not null) return "workbench.git.failed";
        Compare(new WorkbenchCompare(tab, pair.HeadContent, tab.Document!.Text, History: false, Title: "workbench.git.compare.of", Note: "workbench.git.compare.note"));
        return null;
    });

    /// <summary>Why a block cannot be put back now (a text key), or null.</summary>
    public string? RevertProblem(DocumentTab tab)
    {
        if (!ReferenceEquals(tab, HunksOf) || Hunks.Count == 0) return "workbench.git.revert.none";
        if (tab.File?.Encoding is not ("UTF-8" or "UTF-8 BOM")) return "workbench.git.revert.encoding";
        if (!tab.Editing) return "workbench.git.revert.edit";
        if (tab.Dirty) return "workbench.git.revert.save";
        if (tab.Document is not { } document || _hunksText is null || document.TextLength != _hunksText.Length || document.Text != _hunksText) return "workbench.git.revert.none";
        return null;
    }

    /// <summary>單塊還原 (G4 A): the lines of the block become what git has again, in the text only, as one step (Ctrl+Z takes it back); it is
    /// saved as always. False when the text is no longer what the block was found in.</summary>
    public string? RevertHunk(DocumentTab tab, GitLineDiffHunk hunk)
    {
        if (RevertProblem(tab) is { } problem) return problem;
        if (tab.Document is not { } document || !Hunks.Contains(hunk)) return "workbench.git.revert.none";
        // the file on the disk is still the one the blocks are of (another program may have changed it; the watcher tells later)
        try
        {
            var info = new FileInfo(tab.FullPath);
            if (!info.Exists || tab.File is not { } file || info.Length != file.Size || info.LastWriteTimeUtc != file.WrittenUtc) return "workbench.git.revert.none";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "workbench.git.revert.none"; }
        // what HEAD had could not be read as UTF-8 (another encoding then): it would be put back wrong
        if (hunk.OriginalLines.Any(l => l.Contains('\uFFFD'))) return "workbench.git.revert.encoding";
        // its line ends were other than the text's (CRLF and LF): putting back the lines would not put back those
        // git may keep LF and write CRLF (core.autocrlf): old lines without CR go back with the text's line end; old lines with CR only where the text has CRLF
        string ends = GitRevert.EndNear(document, hunk);
        var whole = hunk.OriginalLines.Take(hunk.OriginalLines.Count - (hunk.OldNoNewline ? 1 : 0)).ToList();
        if (whole.Count > 0 && (whole.Any(l => l.EndsWith('\r')) != whole.All(l => l.EndsWith('\r')) || whole[0].EndsWith('\r') && ends != "\r\n")) return "workbench.git.revert.ends";
        return GitRevert.Apply(document, hunk) ? null : "workbench.git.revert.moved";
    }
}

/// <summary>S6.73: one block back to what git has, in the text: line ends of the other lines are kept as they are.</summary>
public static class GitRevert
{
    public static bool Apply(TextDocument document, GitLineDiffHunk hunk)
    {
        int count = hunk.NewCount, start = hunk.NewStartLine;
        // the file's mark at its beginning is not text in the editor
        // one mark at the beginning of the file, one CR before git's LF: not more (they can be text)
        var added = hunk.AddedLines.Select((l, i) => One(l, i == 0 && start == 1)).ToList();
        var old = hunk.OriginalLines.Select((l, i) => One(l, i == 0 && hunk.OldStartLine <= 1)).ToList();
        if (hunk.OriginalLines.Count != hunk.OldCount || hunk.AddedLines.Count != count) return false;
        if (hunk.Kind != GitLineDiffKind.Deleted)
        {
            if (start < 1 || count < 1 || start + count - 1 > document.LineCount) return false;
            for (int i = 0; i < count; i++)          // the lines are still those of the block
                if (document.GetText(document.GetLineByNumber(start + i)) != added[i]) return false;
            // the new side's end: the last line of the block is the file's last when git said it has no line end
            var lastLine = document.GetLineByNumber(start + count - 1);
            if (hunk.NewNoNewline != (lastLine.DelimiterLength == 0)) return false;
        }
        else if (start < 0 || start > document.LineCount || old.Count == 0) return false;

        string end = EndNear(document, hunk);
        string original = string.Join(end, old);
        document.BeginUpdate();
        try
        {
            if (hunk.Kind == GitLineDiffKind.Deleted)
            {
                string tail = hunk.OldNoNewline ? "" : end;
                if (start == 0) document.Insert(0, original + (document.TextLength == 0 ? tail : end));
                else
                {
                    var line = document.GetLineByNumber(start);
                    if (line.DelimiterLength > 0) document.Insert(line.EndOffset + line.DelimiterLength, original + tail);
                    else document.Insert(line.EndOffset, end + original + tail);
                }
            }
            else
            {
                var first = document.GetLineByNumber(start);
                var last = document.GetLineByNumber(start + count - 1);
                if (hunk.Kind == GitLineDiffKind.Added) document.Remove(first.Offset, last.EndOffset + last.DelimiterLength - first.Offset);
                else
                {
                    // the end of the file: as the old side had it
                    int to = last.EndOffset + (hunk.OldNoNewline && !hunk.NewNoNewline ? last.DelimiterLength : 0);
                    string put = original + (hunk.NewNoNewline && !hunk.OldNoNewline ? end : "");
                    document.Replace(first.Offset, to - first.Offset, put);
                }
            }
        }
        finally { document.EndUpdate(); }
        return true;
    }

    /// <summary>The line end that a block puts back: that of the lines where it is.</summary>
    public static string EndNear(TextDocument document, GitLineDiffHunk hunk) => Newline(document, Math.Max(1, Math.Min(Math.Max(hunk.NewStartLine, 1), document.LineCount)));

    private static string One(string line, bool first) =>
        (first && line.StartsWith('\uFEFF') ? line[1..] : line) is var l && l.EndsWith('\r') ? l[..^1] : l;

    private static string Newline(TextDocument document, int near)
    {
        var line = document.GetLineByNumber(near);
        if (line.DelimiterLength > 0) return document.GetText(line.EndOffset, line.DelimiterLength);
        if (line.PreviousLine is { DelimiterLength: > 0 } before) return document.GetText(before.EndOffset, before.DelimiterLength);
        return "\n";
    }
}
