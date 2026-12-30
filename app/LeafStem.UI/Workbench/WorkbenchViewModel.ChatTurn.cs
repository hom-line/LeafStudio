using LeafStem.Core.Models;
using LeafStem.Engine.History;
using LeafStem.Orchestrator.Workspace;

namespace LeafStem.UI.Workbench;

/// <summary>S6.LH5 (spec _handoff/S6_LH5_CHAT_TURN_CHANGES_SPEC_zh_TW.md, G5-G8 A): what Leaf Chat's turn card asks of the 工作台. Its
/// changes are proposals as the AI programs' are (同意 writes them the same way); here: one of them shown, a written one put back, and the
/// tests of the files a turn changed.</summary>
public sealed partial class WorkbenchViewModel
{
    /// <summary>Leaf Chat's name on its proposals.</summary>
    public const string ChatProgram = "Leaf Chat";

    /// <summary>The label of the file as it was, in Local History, when 同意 wrote Leaf Chat's change (as <see cref="Accept"/> writes it).</summary>
    public const string ChatBefore = "AI 提案之前（" + ChatProgram + "）";

    /// <summary>The label of what was there when a turn was undone.</summary>
    public const string ChatUndone = "Leaf Chat 還原之前";

    /// <summary>What 還原 of one file came to.</summary>
    public enum UndoResult { Done, Outside, Unsaved, Changed, NoHistory, Failed, NoData }

    /// <summary>The proposal the panel should choose next time it shows (then forgotten).</summary>
    internal Guid? WantedProposal { get; set; }

    /// <summary>A pane the page should show (Leaf Chat's 跑測試).</summary>
    public event Action<WorkbenchPane>? PaneAsked;

    /// <summary>On the window's thread: the AI 提案 panel, with this change chosen. False: it does not wait under this folder.</summary>
    public bool ShowProposal(Guid id)
    {
        LookAtProposals();
        if (!Proposals.Any(p => p.Id == id)) return false;
        WantedProposal = id;
        if (ShowingProposals) Raise(WorkbenchChange.Proposals);
        else ShowProposals(true);
        return true;
    }

    /// <summary>On the window's thread: puts back a file Leaf Chat's change wrote. <paramref name="before"/>: the file's SHA-256 before (null:
    /// the change made it, and it goes to _to_delete); <paramref name="written"/>: what 同意 wrote, which the file must still be. What is
    /// there goes to Local History first.</summary>
    public async Task<UndoResult> UndoChatChange(string path, string? before, string written) => await UndoChatChange(path, before, written, anyCopy: false);

    /// <param name="anyCopy">S6.LH7: a copy of any label (a command's change: kept as 命令之前, or already there).</param>
    private async Task<UndoResult> UndoChatChange(string path, string? before, string written, bool anyCopy)
    {
        if (_person is null || _history is null) return UndoResult.NoData;
        if (Root is not { } root || !WorkbenchFile.In(path, root)) return UndoResult.Outside;
        DocumentTab? Tab() => Tabs.FirstOrDefault(t => string.Equals(t.FullPath, path, StringComparison.OrdinalIgnoreCase));
        if (Tab() is { } open && (open.Dirty || open.Saving)) return UndoResult.Unsaved;
        var result = UndoResult.Failed;
        DocumentTab? tab = null;
        bool gone = false;
        await _writing.WaitAsync(_ending.Token);
        try
        {
            tab = Tab();
            if (tab is { } t && (t.Dirty || t.Saving)) return UndoResult.Unsaved;
            if (tab is not null) tab.Saving = true;
            var (history, person) = (_history, _person);
            result = await Task.Run(async () =>
            {
                byte[]? now = File.Exists(path) ? await File.ReadAllBytesAsync(path).ConfigureAwait(false) : null;
                if (now is null || !string.Equals(HumanWorkspaceFileService.StampOf(now), written, StringComparison.OrdinalIgnoreCase)) return UndoResult.Changed;
                if (before is null)
                {
                    // G7 A: a file the change made is moved to the folder's _to_delete, never deleted
                    history.RecordSnapshot(path, now, ChatUndone);
                    string away = Path.Combine(root, "_to_delete");
                    Directory.CreateDirectory(away);
                    string name = Path.GetFileNameWithoutExtension(path), ext = Path.GetExtension(path), target = Path.Combine(away, Path.GetFileName(path));
                    for (int n = 2; File.Exists(target) || Directory.Exists(target); n++) target = Path.Combine(away, name + " (" + n + ")" + ext);
                    File.Move(path, target);
                    gone = true;
                    return UndoResult.Done;
                }
                LocalHistoryEntry? entry = anyCopy ? Copy(history, path, before) : null;
                foreach (var e in anyCopy ? Enumerable.Empty<LocalHistoryEntry>() : history.GetSnapshots(path).Where(e => e.Label == ChatBefore).OrderByDescending(e => e.TimestampUtc))
                {
                    byte[] bytes;
                    try { bytes = history.ReadSnapshotBytes(path, e.SnapshotId); }
                    catch (Exception x) when (Expected(x)) { continue; }
                    if (string.Equals(HumanWorkspaceFileService.StampOf(bytes), before, StringComparison.OrdinalIgnoreCase)) { entry = e; break; }
                }
                if (entry is null) return UndoResult.NoHistory;
                await person.RestoreSnapshotAsync(root, path, entry.SnapshotId, humanConfirmed: true, written, _ending.Token).ConfigureAwait(false);
                return UndoResult.Done;
            });
        }
        catch (FileChangedOutsideException) { result = UndoResult.Changed; }
        catch (Exception e) when (Expected(e)) { result = UndoResult.Failed; }
        finally
        {
            if (tab is not null) tab.Saving = false;
            _writing.Release();
        }
        if (tab is not null && Tabs.Contains(tab) && !gone) await Read(tab);
        if (gone) _ = RefreshTree();
        return result;
    }

    /// <summary>S6.LH7 (X11 A): the label of a file as it was before a command Leaf Chat ran.</summary>
    public const string CommandBefore = "命令之前（" + ChatProgram + "）";

    /// <summary>On the window's thread (X11 A): before a command runs, each of these files in the open folder (a UTF-8 text, at most 2 MB) kept
    /// in Local History, unless the newest copy there is the same. How many could be kept.</summary>
    public async Task<int> KeepBeforeCommand(IReadOnlyList<string> paths)
    {
        if (_history is null || Root is not { } root) return 0;
        var history = _history;
        var inside = paths.Where(p => WorkbenchFile.In(p, root)).ToList();
        return await Task.Run(() =>
        {
            int kept = 0;
            foreach (string path in inside)
            {
                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists || info.Length > 2 * 1024 * 1024) continue;
                    byte[] bytes = File.ReadAllBytes(path);
                    if (!Utf8(bytes)) continue;
                    history.RecordSnapshot(path, bytes, CommandBefore, prune: false);
                    history.Prune(path);
                    kept++;
                }
                catch (Exception e) when (Expected(e)) { }
            }
            return kept;
        });
    }

    private static bool Utf8(byte[] bytes)
    {
        if (bytes.AsSpan().IndexOf((byte)0) >= 0) return false;
        try
        {
            _ = new System.Text.UTF8Encoding(false, true).GetString(bytes);
            return true;
        }
        catch (System.Text.DecoderFallbackException) { return false; }
    }

    /// <summary>On the window's thread (X11 A): puts back a file a command changed. <paramref name="before"/>: its SHA-256 before (null: the
    /// command made it: it goes to _to_delete); <paramref name="after"/>: after (null: the command deleted it: it comes back from Local
    /// History). It must still be as the command left it; what is there goes to Local History first.</summary>
    public async Task<UndoResult> UndoCommandChange(string path, string? before, string? after)
    {
        if (after is not null) return await UndoChatChange(path, before, after, anyCopy: true);
        if (_person is null || _history is null || before is null) return UndoResult.NoData;
        if (Root is not { } root || !WorkbenchFile.In(path, root)) return UndoResult.Outside;
        DocumentTab? Tab() => Tabs.FirstOrDefault(t => string.Equals(t.FullPath, path, StringComparison.OrdinalIgnoreCase));
        if (Tab() is { } open && (open.Dirty || open.Saving)) return UndoResult.Unsaved;
        var result = UndoResult.Failed;
        await _writing.WaitAsync(_ending.Token);
        try
        {
            var (history, person) = (_history, _person);
            result = await Task.Run(async () =>
            {
                if (File.Exists(path) || Directory.Exists(path)) return UndoResult.Changed;
                if (Copy(history, path, before) is not { } entry) return UndoResult.NoHistory;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await person.RestoreSnapshotAsync(root, path, entry.SnapshotId, humanConfirmed: true, null, _ending.Token).ConfigureAwait(false);
                return UndoResult.Done;
            });
        }
        catch (FileChangedOutsideException) { result = UndoResult.Changed; }
        catch (Exception e) when (Expected(e)) { result = UndoResult.Failed; }
        finally { _writing.Release(); }
        if (result == UndoResult.Done)
        {
            _ = RefreshTree();
            if (Tab() is { } tab) await Read(tab);
        }
        return result;
    }

    /// <summary>The newest copy in Local History that is this SHA-256 (of any label).</summary>
    private static LocalHistoryEntry? Copy(LocalHistoryService history, string path, string stamp)
    {
        foreach (var e in history.GetSnapshots(path).OrderByDescending(e => e.TimestampUtc))
        {
            byte[] bytes;
            try { bytes = history.ReadSnapshotBytes(path, e.SnapshotId); }
            catch (Exception x) when (Expected(x)) { continue; }
            if (string.Equals(HumanWorkspaceFileService.StampOf(bytes), stamp, StringComparison.OrdinalIgnoreCase)) return e;
        }
        return null;
    }

    /// <summary>What a run of the tests for some files came to: <see cref="Problem"/> the key of a text when it did not run.</summary>
    public sealed record ChatTests(string? Problem, int Found, int Passed, int Failed, IReadOnlyList<DiscoveredTestCase> Failures);

    /// <summary>On the window's thread (G8 A): the tests in these files and in the test files named after them (a.py: test_a.py, A.cs:
    /// ATests.cs), run as 測試 runs them (the person pressed it; the first time it asks). None found: none run.</summary>
    public async Task<ChatTests> RunTestsFor(IReadOnlyList<string> paths)
    {
        if (Root is null) return new("workbench.run.nofolder", 0, 0, 0, []);
        PaneAsked?.Invoke(WorkbenchPane.Tests);
        await FindTests();
        var names = paths.Select(p => Path.GetFileNameWithoutExtension(p)).Where(n => n.Length >= 2).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Related(DiscoveredTestCase t)
        {
            if (paths.Any(p => string.Equals(p, t.FilePath, StringComparison.OrdinalIgnoreCase))) return true;
            string file = Path.GetFileNameWithoutExtension(t.FilePath);
            return names.Any(n => file.Equals("test_" + n, StringComparison.OrdinalIgnoreCase) || file.Equals(n + "_test", StringComparison.OrdinalIgnoreCase)
                || file.Equals(n + "Tests", StringComparison.OrdinalIgnoreCase) || file.Equals(n + "Test", StringComparison.OrdinalIgnoreCase));
        }
        var which = _tests.Where(Related).ToList();
        if (which.Count == 0) return new(null, 0, 0, 0, []);
        if (await RunTests(which) is { } problem) return new(problem, which.Count, 0, 0, []);
        var now = which.Select(t => TestOf(t.Id) ?? t).ToList();
        return new(null, which.Count, now.Count(t => t.Status == TestRunStatus.Passed), now.Count(t => t.Status == TestRunStatus.Failed),
            [.. now.Where(t => t.Status == TestRunStatus.Failed)]);
    }
}
