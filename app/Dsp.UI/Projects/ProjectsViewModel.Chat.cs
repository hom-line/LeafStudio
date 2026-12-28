extern alias leafcore;

using System.Globalization;
using Avalonia.Media.Imaging;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Chat;
using leafcore::Leaf.Artifacts;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>S6.36 (K3, K4 A): an artifact Leaf Chat made is first shown here as plain text, with 採用 and 不採用. Every artifact the page
/// opens goes through <see cref="OpenOrView"/>.</summary>
public sealed partial class ProjectsViewModel
{
    private int _viewedTab;

    /// <summary>The artifact of Leaf Chat being looked at.</summary>
    public ArtifactInfo? Viewed { get; private set; }
    /// <summary>Its text in parts: the list builds only those it shows.</summary>
    public IReadOnlyList<string> ViewedText { get; private set; } = [];
    /// <summary>S6.38 (U4 A): a picture of Leaf Chat, made smaller; null for text, a PDF, or a picture that cannot be shown.</summary>
    public Bitmap? ViewedPicture { get; private set; }
    /// <summary>The line above it: what the view is (text, a picture, a PDF).</summary>
    public string ViewedAbout { get; private set; } = "";
    /// <summary>用系統程式開啟 asks.</summary>
    public bool AskingLaunch { get; private set; }
    public bool ShowsViewed => Viewed is not null && Tab == _viewedTab;
    public bool CanDecideViewed => Viewed is { State: ArtifactState.ReviewRequired } && !ProjectArchived;

    /// <summary>The database is open and the local worker runs, also while the page was never shown; null: it cannot be opened.</summary>
    internal async Task<WorkspaceService?> EnsureOpen()
    {
        await (_opening ??= OpenAsync());
        return _disposed ? null : _service;
    }

    private async Task OpenOrView(ArtifactId id)
    {
        if (_service is not { } s || await Call(() => s.ChatArtifacts.Get(id)) is not { } artifact) return;
        if (ChatArtifacts.IsChats(artifact)) await ViewNow(artifact);
        else if (await Call(() => s.OpenArtifact(id)) is { } path) Launch(path);
    }

    private async Task ViewNow(ArtifactInfo artifact)
    {
        if (_service is not { } s) return;
        var (project, tab) = (Project?.Id, Tab);
        int turn = ++_viewArtifactTurn;           // after agy's review: a slower one that was asked first does not win
        if (ChatArtifacts.IsPicture(artifact) || ChatArtifacts.IsPdf(artifact))
        {
            // S6.38 (U4 A): a PDF is not opened; a picture is decoded away from the window
            Bitmap? picture = null;
            if (ChatArtifacts.IsPicture(artifact) && await Call(() => s.ChatArtifacts.Picture(artifact.Id)) is { } bytes)
            {
                ChangeBusy(+1);
                try { picture = await Task.Run(() => ChatPictures.Preview(bytes)); }
                catch (Exception e) { Diagnostics.Record(e); }
                finally { ChangeBusy(-1); }
            }
            if (Project?.Id != project || Tab != tab || turn != _viewArtifactTurn)
            {
                picture?.Dispose();
                return;
            }
            string kind = ChatArtifacts.IsPdf(artifact) ? "PDF" : artifact.MediaType == "image/png" ? "PNG" : "JPEG";
            string about = ChatArtifacts.IsPdf(artifact) ? "projects.chat.about.pdf" : picture is null ? "projects.chat.about.unshown" : "projects.chat.about.picture";
            ClearViewed();
            (Viewed, ViewedPicture, ViewedAbout, AskingLaunch, _viewedTab) = (artifact, picture, _t(about), false, tab);
            ViewedText = [string.Format(CultureInfo.InvariantCulture, _t("projects.chat.info"), kind, FileSize(artifact.Length), artifact.Sha256)];
            Notify();
            return;
        }
        var parts = await Call(() => s.ChatArtifacts.Text(artifact.Id) is { Ok: true } r ? Result<List<string>>.Success(ProposalCompare.Parts(r.Value))
            : Result<List<string>>.Fail(s.ChatArtifacts.Text(artifact.Id).Failure ?? new Failure(LeafErrors.SourceUnstable, "cannot_read")));
        if (parts is null || Project?.Id != project || Tab != tab || turn != _viewArtifactTurn) return;
        ClearViewed();
        (Viewed, ViewedText, ViewedAbout, AskingLaunch, _viewedTab) = (artifact, parts, _t("projects.chat.about"), false, tab);
        Notify();
    }

    private int _viewArtifactTurn;

    public void CloseViewed()
    {
        ClearViewed();
        Notify();
    }

    /// <summary>The picture is given back by the page once it no longer shows it (<see cref="ChatArtifactView.Sync"/>): given back here, a
    /// frame drawn before the page follows would draw a picture that is gone.</summary>
    internal void ClearViewed()
    {
        (Viewed, ViewedText, ViewedPicture, AskingLaunch) = (null, [], null, false);
    }

    /// <summary>採用 or 不採用.</summary>
    public Task DecideViewed(bool keep) => Working(async () =>
    {
        if (_service is not { } s || !CanDecideViewed || Viewed is not { } artifact) return;
        if (await Call(() => s.ChatArtifacts.Decide(artifact.Id, keep)) is null) return;
        if (Viewed?.Id == artifact.Id) ClearViewed();
        SetMessage(_t(keep ? "projects.chat.kept" : "projects.chat.refused"));
        Decided?.Invoke();
        await ChatWrote();
    });

    /// <summary>用系統程式開啟. A page, a picture or a table asks first, every time.</summary>
    public Task LaunchViewed(bool sure) => Working(async () =>
    {
        if (_service is not { } s || Viewed is not { } artifact) return;
        if (ChatArtifacts.AsksToOpen(artifact) && !(sure && AskingLaunch))
        {
            AskingLaunch = true;
            return;
        }
        AskingLaunch = false;
        if (await Call(() => s.OpenArtifact(artifact.Id)) is { } path) Launch(path);
    });

    public void CancelLaunch()
    {
        AskingLaunch = false;
        Notify();
    }

    /// <summary>An extraction of Leaf Chat with results to review.</summary>
    private async Task ShowRun(RunId id)
    {
        if (_service is { } s && await Call(() => s.Workflows.Detail(id)) is { } run) await OpenRunNow(run.Run);
    }
}
