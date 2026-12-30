using Avalonia.Threading;
using LeafStem.Orchestrator.Workspace;

namespace LeafStem.UI.Workbench;

/// <summary>S6.83b (spec _handoff/S6_83b_WORKBENCH_PROPOSALS_SPEC_zh_TW.md 5, 6; I4, I5, I7 A): the changes AI programs proposed for files
/// of this folder. Only 同意 writes one, the way 存檔 does: the file must be what the change was made for, it is put into Local History
/// first, and one save at a time for the whole program. A file that is open and not saved cannot be changed (I5 A).</summary>
public sealed partial class WorkbenchViewModel
{
    /// <summary>The waiting changes under <see cref="Root"/>, oldest first.</summary>
    public IReadOnlyList<AiProposal> Proposals { get; private set; } = [];

    /// <summary>The AI 提案 panel is open.</summary>
    public bool ShowingProposals { get; private set; }

    private int _proposalsPosted;

    private void OnProposals()
    {
        if (Interlocked.Exchange(ref _proposalsPosted, 1) == 1) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _proposalsPosted, 0);
            if (!_ending.IsCancellationRequested) LookAtProposals();
        });
    }

    /// <summary>On the window's thread: the list again (a program added one, or one was decided in another window).</summary>
    public void LookAtProposals()
    {
        var now = Root is { } root && _services.AiProposals is { } ai ? ai.Waiting(root) : [];
        if (now.Select(p => p.Id).SequenceEqual(Proposals.Select(p => p.Id))) return;
        Proposals = now;
        if (now.Count == 0) ShowingProposals = false;
        foreach (var row in Rows) row.Redraw?.Invoke();
        Raise(WorkbenchChange.Proposals);
    }

    /// <summary>A change waits for this file, or (a folder) for a file inside it.</summary>
    public bool ProposalFor(string path, bool folder) => Proposals.Any(p => string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase) || folder && WorkbenchFile.In(p.Path, path));

    public void ShowProposals(bool show)
    {
        if (show && Proposals.Count == 0) show = false;
        if (ShowingProposals == show) return;
        ShowingProposals = show;
        if (show && Comparing is not null) Compare(null);
        Raise(WorkbenchChange.Proposals);
    }

    /// <summary>What the file is now (null: it is not there) and what the change makes of it (null: the change is gone). Not shown as a
    /// difference when the file is not what the change was made for.</summary>
    public async Task<(string? Now, string? After, bool Outdated)> ProposalText(AiProposal p)
    {
        var ai = _services.AiProposals;
        return await Task.Run(() =>
        {
            string? after = ai?.Text(p.Id);
            byte[]? bytes = null;
            try { bytes = File.Exists(p.Path) ? File.ReadAllBytes(p.Path) : null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            string? stamp = bytes is null ? null : HumanWorkspaceFileService.StampOf(bytes);
            string? now = bytes is null ? null : new System.Text.UTF8Encoding(false).GetString(bytes.AsSpan(bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? 3 : 0));
            return (now, after, !string.Equals(stamp, p.BaseStamp, StringComparison.OrdinalIgnoreCase));
        });
    }

    /// <summary>Why it cannot be accepted now (the key of a text), or null.</summary>
    public string? AcceptProblem(AiProposal p)
    {
        if (_person is null) return "workbench.edit.nodata";
        if (Root is not { } root || !WorkbenchFile.In(p.Path, root)) return "workbench.ai.outside";
        if (Tabs.FirstOrDefault(t => string.Equals(t.FullPath, p.Path, StringComparison.OrdinalIgnoreCase)) is { } tab && (tab.Dirty || tab.Saving)) return "workbench.ai.unsaved";
        return null;
    }

    /// <summary>同意: written, or void when the file is not what it was made for any more. True: written.</summary>
    public async Task<bool> Accept(AiProposal p)
    {
        bool written = false;
        string? stampWritten = null;
        await Work(async () =>
        {
            if (AcceptProblem(p) is { } problem)
            {
                Say(T(problem));
                return;
            }
            var ai = _services.AiProposals!;
            await _writing.WaitAsync(_ending.Token);
            DocumentTab? tab = null;
            try
            {
                // once more, now that nothing else writes in this window
                if (AcceptProblem(p) is { } problem2)
                {
                    Say(T(problem2));
                    return;
                }
                tab = Tabs.FirstOrDefault(t => string.Equals(t.FullPath, p.Path, StringComparison.OrdinalIgnoreCase));
                if (tab is not null) tab.Saving = true;
                string? text = await Task.Run(() => ai.Text(p.Id));
                if (text is null)
                {
                    Say(T("workbench.ai.gone"));
                    return;
                }
                var (root, person) = (Root!, _person!);
                string label = "AI 提案之前（" + p.Program + "）";
                try
                {
                    string now = await Task.Run(() => person.SaveFileAsync(root, p.Path, text, p.BaseStamp, _ending.Token, label));
                    written = true;
                    stampWritten = now;
                }
                catch (Exception e) when (e is FileChangedOutsideException or NotUtf8Exception)
                {
                    ai.Void(p.Id, "the file changed before the person accepted it");
                    Say(T("workbench.ai.changed"));
                    return;
                }
                if (!ai.Accepted(p.Id)) Say(T("workbench.ai.gone"));          // decided in another Leaf Studio meanwhile; it is written all the same
                else Say(Say("workbench.ai.written", Path.GetFileName(p.Path)));
                if (stampWritten is not null) ai.Written(p.Id, stampWritten);          // S6.LH5 (G6 A)
            }
            catch (Exception e) when (Expected(e)) { Say(Wrong(e)); }
            finally
            {
                if (tab is not null) tab.Saving = false;
                _writing.Release();
            }
            if (tab is not null && Tabs.Contains(tab)) await Read(tab);
            if (written && p.BaseStamp is null) _ = RefreshTree();          // a new file: in the tree
        });
        LookAtProposals();
        return written;
    }

    /// <summary>不同意: nothing is written.</summary>
    public void Refuse(AiProposal p)
    {
        if (_services.AiProposals is { } ai && ai.Refused(p.Id)) Say(Say("workbench.ai.refused", Path.GetFileName(p.Path)));
        LookAtProposals();
    }
}
