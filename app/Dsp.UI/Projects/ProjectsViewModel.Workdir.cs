extern alias leafcore;

using System.Globalization;
using DuplexScanPDF.Shell.UI.Chat;
using leafcore::Leaf.Bridge;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Registry;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>S6.40 (spec _handoff/S6_40_CHAT_WORKDIR_SPEC_zh_TW.md, W1-W4 A): 在終端機開啟 in the 檔案 tab hands the folder shown there to
/// Leaf Chat, after the person reads its full path and agrees. Leaf Studio opens no terminal and runs nothing.</summary>
public sealed partial class ProjectsViewModel
{
    private (ProjectId Project, RootId Root, string Relative)? _workdirAt;
    private int _workdirTurn;

    /// <summary>After agy's review: a check or a send is going on; 在終端機開啟 waits for it.</summary>
    public bool WorkdirBusy { get; private set; }

    /// <summary>The bridge (null: tests without it, or a computer without the pipe).</summary>
    public ChatBridge? Chat { get; init; }

    /// <summary>The full path the question shows; null: nothing is asked.</summary>
    public string? WorkdirAsk { get; private set; }
    private string _workdirNote = "";
    private (ProjectId, RootId, string)? _workdirNoteAt;

    /// <summary>What became of the last 在終端機開啟 here (or why it cannot be done now); "" after going to another folder.</summary>
    public string WorkdirNote => _workdirNoteAt is { } at && WorkdirHere == at ? _workdirNote : "";

    private void NoteWorkdir((ProjectId, RootId, string) at, string text) => (_workdirNote, _workdirNoteAt) = (text, at);

    /// <summary>The folder the 檔案 tab shows, once the list of it has come (after agy's review: not the one before, while it moves).</summary>
    private (ProjectId, RootId, string)? WorkdirHere => Project is { } p && Tab == 0 && Listing is { } l && Root is { } r && l.Root.Id == r.Id
        && Files is { Loading: false, Folder: { } shown } && string.Equals(shown, FullPath(l), StringComparison.OrdinalIgnoreCase)
        ? (p.Id, r.Id, l.RelativePath) : null;

    /// <summary>Another project or tab: the question goes, and a check under way no longer counts.</summary>
    private void ClearWorkdir()
    {
        (WorkdirAsk, _workdirAt) = (null, null);
        _workdirTurn++;
    }

    /// <summary>W2 A: the bridge is on, Leaf Chat is paired, it may read this project, and a folder of it is shown.</summary>
    public bool ShowsWorkdir => WorkdirHere is { } here && Chat?.CanOffer(here.Item1) == true;

    /// <summary>The question is for the folder shown now.</summary>
    public bool WorkdirAsking => WorkdirAsk is not null && _workdirAt is { } at && WorkdirHere == at && ShowsWorkdir;

    /// <summary>在終端機開啟: the folder is checked first (no link, nothing hidden), then the question.</summary>
    public async Task AskWorkdir()
    {
        if (WorkdirBusy || WorkdirHere is not { } here || Chat is not { } chat) return;
        ClearWorkdir();
        int turn = _workdirTurn;
        NoteWorkdir(here, "");
        if (!chat.OfferReachable)
        {
            NoteWorkdir(here, _t("projects.workdir.offline"));
            Notify();
            return;
        }
        WorkdirBusy = true;
        Notify();
        WorkdirOffer checkedNow;
        try { checkedNow = await chat.CheckWorkdir(here.Item1, here.Item2, here.Item3); }
        finally { WorkdirBusy = false; }
        if (turn != _workdirTurn || WorkdirHere != here)
        {
            Notify();
            return;
        }
        if (checkedNow.Result == WorkdirResult.Ready) (WorkdirAsk, _workdirAt) = (checkedNow.Path, here);
        else NoteWorkdir(here, Said(checkedNow));
        Notify();
    }

    /// <summary>交給 Leaf Chat, or 取消.</summary>
    public async Task ConfirmWorkdir(bool yes)
    {
        var at = _workdirAt;
        bool asked = WorkdirAsking;
        ClearWorkdir();
        if (!yes || !asked || WorkdirBusy || at is not { } here || Chat is not { } chat)
        {
            Notify();
            return;
        }
        NoteWorkdir(here, "");
        WorkdirBusy = true;
        Notify();
        WorkdirOffer done;
        try { done = await chat.OfferWorkdir(here.Project, here.Root, here.Relative); }
        finally { WorkdirBusy = false; }
        NoteWorkdir(here, Said(done));
        Notify();
    }

    private string Said(WorkdirOffer r) => r.Result switch
    {
        WorkdirResult.Sent => string.Format(CultureInfo.InvariantCulture, _t("projects.workdir.sent"), r.Path),
        WorkdirResult.NotConnected => _t("projects.workdir.offline"),
        _ => string.Format(CultureInfo.InvariantCulture, _t("projects.workdir.refused"), r.Error),
    };
}
