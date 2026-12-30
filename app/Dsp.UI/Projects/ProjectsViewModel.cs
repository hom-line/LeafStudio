extern alias leafcore;

using System.Globalization;
using Avalonia.Threading;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Shell.UI.Design;
using leafcore::Leaf.Agents;
using leafcore::Leaf.Artifacts;
using leafcore::Leaf.Blocks;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Registry;
using leafcore::Leaf.Tasks;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>One row of the project tree: a workspace header (Project null) or a project at its depth.</summary>
public sealed record TreeRow(WorkspaceInfo Workspace, ProjectInfo? Project, int Depth, string Text);

/// <summary>A choice of the 移到… menu: a project, or null = the top of the workspace.</summary>
public sealed record MoveChoice(ProjectInfo? Target, string Text);

/// <summary>S6.9 (W1-W8 A): the 專案 page's state. Every call to the Leaf core goes through
/// <see cref="WorkspaceService"/> on a pool thread (W4 A: the UI thread never waits for the database); the answer is
/// put in place back on the UI thread, and <see cref="Changed"/> tells the page to show it. The database is opened the
/// first time the page is shown (W2 A), never before. While the page is shown, the open project's tasks are read again
/// every <see cref="PollInterval"/>; leaving the page stops it (W4 A).</summary>
public sealed partial class ProjectsViewModel : ViewModelBase, IDisposable
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    private readonly Func<string, string> _t;
    private readonly string? _baseFolder;
    private readonly string _tempRoot;
    private readonly Action<string> _openInSystem;
    private readonly Timer _poll;
    private bool _polling;
    private WorkspaceService? _service;
    private Task? _opening;
    private int _busy;
    private bool _disposed;

    /// <summary><paramref name="baseFolder"/> null = no Leaf folder was given (the page says so and opens nothing).</summary>
    public ProjectsViewModel(Func<string, string> text, string? baseFolder, string tempRoot, Action<string> openInSystem)
    {
        _t = text;
        _baseFolder = baseFolder;
        _tempRoot = tempRoot;
        _openInSystem = openInSystem;
        // a pool timer that posts to the UI thread (the headless test platform does not run DispatcherTimer)
        _poll = new Timer(_ => Dispatcher.UIThread.Post(() => { if (_polling) _ = Poll(); }), null, Timeout.Infinite, Timeout.Infinite);
        InitFiles();
    }

    /// <summary>Raised on the UI thread after anything shown has changed.</summary>
    public event Action? Changed;

    public string? BaseFolder => _baseFolder;
    public bool IsOpen => _service is not null;
    /// <summary>Why the page cannot be used (the database could not be opened), or null.</summary>
    public string? Error { get; private set; }
    /// <summary>The result of the last action, shown under the columns (empty = nothing to say).</summary>
    public string Message { get; private set; } = "";
    public bool Busy => _busy > 0;
    public bool Polling => _polling;
    /// <summary>How many times the tasks were read again by the timer (tests).</summary>
    public int PollCount { get; private set; }

    public bool ShowArchived { get; private set; }
    public IReadOnlyList<TreeRow> Rows { get; private set; } = [];
    /// <summary>The tree was read at least once (before that, no rows does not mean an empty database).</summary>
    public bool TreeRead { get; private set; }
    public TreeRow? Selected { get; private set; }
    public IReadOnlyList<MoveChoice> MoveChoices { get; private set; } = [];

    public ProjectContent? Content { get; private set; }
    public ProjectWork? Work { get; private set; }
    /// <summary>0 = 檔案, 1 = 來源和成果, 2 = 筆記, 3 = 工作流程 (S6.12), 4 = 畫布 (<see cref="CanvasTab"/>, VW1).</summary>
    public int Tab { get; private set; }
    public RootInfo? Root { get; private set; }
    public FolderListing? Listing { get; private set; }
    public TaskDetail? Detail { get; private set; }
    public int ReviewEvidence { get; private set; }

    public ProjectInfo? Project => Selected?.Project;

    /// <summary>S6.27 (V2 A): the details sections the user opened or closed by hand (the others follow their content).</summary>
    public SectionStore Sections { get; init; } = new();

    public void SetSection(string section, bool open)
    {
        Sections.Set(section, open);
        Notify();
    }

    // ------------------------------------------------------------------ showing the page

    /// <summary>The page was shown: opens the database the first time, then reads everything again and starts the
    /// task timer.</summary>
    public async Task Activate()
    {
        if (_disposed) return;
        _opening ??= OpenAsync();
        _polling = true;
        _poll.Change(PollInterval, PollInterval);
        Raise(nameof(Polling));
        await _opening;
        await Refresh();
        await (_restoring ??= RestoreSession());          // once, also when the page is shown again meanwhile
        await ShowAsked();
    }

    private (Guid Project, string? Kind, Guid Item, string? Folder, bool FromNotes, Guid? Proposal)? _toShow;

    /// <summary>S6.23 (H1, H2 A): when the page is shown next, it goes to this project: to a note (opened), a source or
    /// an artifact (selected); no kind = its 檔案 tab, in <paramref name="folder"/> when it is one of the project's.</summary>
    public void ShowNext(Guid project, string? kind, Guid item, string? folder = null, bool fromNotes = false, Guid? proposal = null) =>
        _toShow = (project, kind, item, folder, fromNotes, proposal);

    private Guid? _fromNotes;

    /// <summary>S6.30 (G5 A): a "note" or a "project" was opened (project, item), for 最近.</summary>
    public Action<string, Guid, Guid>? Opened { get; init; }

    /// <summary>S6.29 (F4 A): shows 所有筆記.</summary>
    public Action? BackToNotes { get; init; }
    /// <summary>The open note was opened from 所有筆記.</summary>
    public bool CanGoBackToNotes => BackToNotes is not null && _fromNotes is { } id && OpenNote?.Id.Value == id;

    /// <summary>VW1 (C9 A): 在畫布中顯示: the project's 畫布 tab with the card of <paramref name="path"/> (now, or when the page opens).</summary>
    public Task ShowInCanvasOf(Guid project, string path)
    {
        ShowNext(project, "canvas", Guid.Empty, path);
        return ShowAsked();
    }

    /// <summary>The same, when the page is shown already (a hit of the 檔案 tab's search).</summary>
    public Task ShowNow(Guid project, string? kind, Guid item, Guid? proposal = null)
    {
        ShowNext(project, kind, item, proposal: proposal);
        return ShowAsked();
    }

    private async Task ShowAsked()
    {
        if (_toShow is not { } show || _service is null) return;
        _toShow = null;
        // an archived project, pressed in the files view
        if (!ShowArchived && Rows.All(r => r.Project?.Id.Value != show.Project)) await SetShowArchived(true);
        if (Rows.FirstOrDefault(r => r.Project?.Id.Value == show.Project) is not { } row)
        {
            await Say("projects.error.registry_not_found");
            return;
        }
        bool note = show.Kind == "note";
        bool leaves = Project?.Id != row.Project!.Id || note && OpenNote?.Id.Value != show.Item;
        if (leaves && NoteDirty) Tab = 2;          // the 未儲存 question is in the note editor
        async Task Go()
        {
            if (Project?.Id != row.Project.Id) await SelectNow(row);
            else await LoadSelected();             // the item may be newer than the lists shown
            ClearViewed();
            if (show.Kind == "canvas" && show.Folder is { } where)          // VW1 (C9 A)
            {
                await ShowInCanvas(where);
                Notify();
                return;
            }
            if (show.Kind == "run")                // S6.36 (K5 A)
            {
                await ShowRun(new RunId(show.Item));
                Notify();
                return;
            }
            Tab = show.Kind is null ? 0 : note ? 2 : 1;
            if (note && OpenNote?.Id.Value != show.Item) await LoadNote(new NoteId(show.Item));
            _fromNotes = show.FromNotes && OpenNote?.Id.Value == show.Item ? show.Item : null;
            if (show.Kind is not null) Highlight = show.Item;
            if (note && show.Proposal is { } wanted && OpenNote?.Id.Value == show.Item)
            {
                await ShowProposals();
                await ViewProposal(NoteProposals?.FirstOrDefault(p => p.Id == wanted));
            }
            if (show.Kind == "artifact.view") await OpenOrView(new ArtifactId(show.Item));          // S6.36 (K3 A)
            if (!note) Opened?.Invoke("project", show.Project, show.Project);
            if (show.Folder is { } folder && Files.Scope?.RootOf(folder) is not null) await Working(() => Files.Go(folder));
            Notify();
        }
        await (leaves ? Guarded(Go) : Go());
    }

    /// <summary>The page was left: the timer stops (W4 A).</summary>
    public void Deactivate()
    {
        _polling = false;
        _poll.Change(Timeout.Infinite, Timeout.Infinite);
        StopAudio();   // S6.19 (A5 A)
        Raise(nameof(Polling));
    }

    private async Task OpenAsync()
    {
        if (_baseFolder is null)
        {
            Error = _t("projects.error.no_folder");
            Notify();
            return;
        }
        ChangeBusy(+1);
        var more = MoreTools;
        var opened = await Task.Run(() => Explorer.ExplorerProjects.Open(() => WorkspaceService.Open(_baseFolder, _tempRoot, null, more)));
        ChangeBusy(-1);
        if (_disposed)
        {
            if (opened.Ok) opened.Value.Dispose();
            return;
        }
        if (opened.Ok)
        {
            _service = opened.Value;
            StartWorker();
        }
        else Error = string.Format(CultureInfo.InvariantCulture, _t("projects.error.open"), ErrorText(opened.Failure!),
            Path.Combine(_baseFolder, "catalog", "leaf.sqlite"));
        Notify();
    }

    /// <summary>Reads the tree, and the open project's two columns, again.</summary>
    public Task Refresh() => Refresh(stay: false);

    /// <summary><paramref name="stay"/>, or a note that is not saved: the open project stays open when it was archived by
    /// another program, and 顯示封存的 goes on.</summary>
    private async Task Refresh(bool stay)
    {
        if (_service is not { } s) return;
        bool archived = ShowArchived, wasArchived = ProjectArchived;
        var tree = await Call(() => s.Tree(archived));
        if (tree is null) return;
        if (!archived && (stay || NoteDirty) && Project is { } open && tree.SelectMany(w => w.Projects).All(p => p.Project.Id != open.Id)
            && await Call(() => s.Tree(true)) is { } all && all.SelectMany(w => w.Projects).Any(p => p.Project.Id == open.Id))
        {
            tree = all;
            ShowArchived = true;
        }
        var rows = new List<TreeRow>();
        foreach (var w in tree)
        {
            rows.Add(new TreeRow(w.Workspace, null, 0, w.Workspace.Name));
            foreach (var p in w.Projects)
                rows.Add(new TreeRow(w.Workspace, p.Project, p.Depth + 1, p.Project.Name + (p.Project.Archived ? _t("projects.archived.mark") : "")));
        }
        Rows = rows;
        TreeRead = true;
        var keep = Selected;
        Selected = keep is null ? null
            : rows.FirstOrDefault(r => keep.Project is { } kp ? r.Project?.Id == kp.Id : r.Project is null && r.Workspace.Id == keep.Workspace.Id);
        if (keep?.Project is not null && Selected is null) Leave();
        if (ProjectArchived != wasArchived) NoteStructure++;   // the open note can be edited, or no longer
        await LoadSelected();
        Notify();
    }

    public Task SetShowArchived(bool show)
    {
        if (ShowArchived == show) return Task.CompletedTask;
        async Task Go()
        {
            ShowArchived = show;
            await Refresh();
        }
        return show || !ProjectArchived ? Go() : Asked(Go);
    }

    /// <summary><see cref="Guarded"/>, with the tab that has the question.</summary>
    private Task Asked(Func<Task> next)
    {
        if (NoteDirty) Tab = 2;
        return Guarded(next);
    }

    /// <summary>Another row of the tree. With unsaved changes in the open note, asks first (S6.11 E4 A).</summary>
    public Task Select(TreeRow? row)
    {
        bool same = row?.Project?.Id == Selected?.Project?.Id && row?.Workspace.Id == Selected?.Workspace.Id;
        return same ? SelectNow(row) : Guarded(async () =>
        {
            await SelectNow(row);
            // not the project the last session ended in, which the page opens by itself
            if (_sessionRestored && row?.Project is { } p) Opened?.Invoke("project", p.Id.Value, p.Id.Value);
        });
    }

    private async Task SelectNow(TreeRow? row)
    {
        bool same = row?.Project?.Id == Selected?.Project?.Id && row?.Workspace.Id == Selected?.Workspace.Id;
        Selected = row;
        if (!same) Leave();
        await LoadSelected();
        Notify();
    }

    /// <summary>Another project is opened, or none: nothing of the one before stays.</summary>
    private void Leave()
    {
        CloseNote();
        ClearViewed();
        Root = null;
        Listing = null;
        Detail = null;
        SearchResults = null;
        SearchQuery = "";
        ConfirmingWritable = false;
        Operations = [];
        Flow = null;
        FlowTrace = [];
        FlowNode = null;
        FlowHandoff = null;
        MadeHandoff = null;
        ClearAsk();
        AskingWorker = false;
        AskingCancelSource = null;
        AskingArchive = null;
        WorkerTools = [];
        ClearExtractAsk();
        Extract = null;
        ExportRun = null;
        Exported = null;
        ProvenanceText = null;
        ProvenanceSource = null;
        ProvenanceArtifact = null;
        ClearWorkdir();
        ClearCanvas();
    }

    private async Task LoadSelected()
    {
        if (_service is not { } s || Selected?.Project is not { } p)
        {
            Content = null;
            Work = null;
            MoveChoices = [];
            Operations = [];
            WorkerHere = null;
            WorkerNow = _worker?.Status;
            await ShowFiles(null);
            return;
        }
        var id = p.Id;
        // the folder open in the 檔案 tab; another project starts at its first folder
        string? here = Files.Scope?.Project == id.Value ? Files.Folder : null;
        // another project was opened meanwhile: that one is shown, with nothing of this one
        var content = await Call(() => s.Content(id));
        if (Project?.Id != id) return;
        Content = content;
        var work = await Call(() => s.Work(id));
        if (Project?.Id != id) return;
        Work = work;
        var targets = await Call(() => s.MoveTargets(id)) ?? [];
        if (Project?.Id != id) return;
        MoveChoices = [new MoveChoice(null, _t("projects.move.top")), .. targets.Select(t => new MoveChoice(t, t.Name))];
        if (Content is { } c)
        {
            if (here is null || !Locate(here, out var root, out string at))
            {
                root = Root is { } r && c.Roots.FirstOrDefault(x => x.Id == r.Id) is { } kept ? kept : c.Roots.FirstOrDefault();
                at = "";
            }
            Root = root;
            var listing = root is null ? null : await Call(() => s.Files(root.Id, at), quiet: at.Length > 0) ?? (at.Length > 0 ? await Call(() => s.Files(root.Id, "")) : null);
            if (Project?.Id != id) return;
            Listing = listing;
        }
        // went to another folder meanwhile: not back again
        bool moved = here is not null && Files.Scope?.Project == id.Value && Files.Folder != here;
        await ShowFiles(moved ? Files.Folder : Listing is { } l ? FullPath(l) : Root?.Path);
        if (Project?.Id != id) return;
        await LoadOperations();
        if (Detail is { } t) await LoadTask(t.Task.Id);
        if (Tab == FlowsTab) await LoadFlows();
        if (Tab == CanvasTab) await LoadCanvas();
        await LoadWorker();
    }

    private async Task Poll()
    {
        if (_service is not { } s || Busy) return;
        if (Selected?.Project is not { } p)
        {
            var before = WorkerNow;
            WorkerNow = _worker?.Status;
            if (before != WorkerNow) Notify();
            return;
        }
        PollCount++;
        var id = p.Id;
        var work = await Call(() => s.Work(id), quiet: true);
        if (work is null) return;
        await LoadWorker();
        Work = work;
        if (Detail is { } t) await LoadTask(t.Task.Id, quiet: true);
        await PollExtract();
        Notify();
    }

    // ------------------------------------------------------------------ the tree (W5 A)

    public Task CreateWorkspace(string name) => Asked(() => Act(s => s.CreateWorkspace(name.Trim()), "projects.done.workspace"));

    /// <summary>新專案: at the top of the selected workspace (or of the selected project's workspace).
    /// 新子專案: under the selected project.</summary>
    public Task CreateProject(string name, bool sub)
    {
        if (Selected is not { } row) return Say("projects.need.select");
        if (sub && row.Project is null) return Say("projects.need.project");
        ProjectId? parent = sub ? row.Project!.Id : null;
        var ws = row.Workspace.Id;
        return Asked(() => Act(s => s.CreateProject(ws, parent, name.Trim()), "projects.done.project"));          // it is opened
    }

    public Task Rename(string name)
    {
        if (Project is not { } p) return Say("projects.need.project");
        return Act(s => s.Rename(p.Id, name.Trim(), p.Revision), "projects.done.rename");
    }

    public Task MoveTo(MoveChoice? choice)
    {
        if (Project is not { } p) return Say("projects.need.project");
        if (choice is null) return Say("projects.need.target");
        return Act(s => s.Move(p.Id, choice.Target?.Id, p.Revision), "projects.done.move");
    }

    // ------------------------------------------------------------------ files, sources, notes (W6, W8 A)

    public void SetTab(int tab)
    {
        int was = Tab;
        Tab = Math.Clamp(tab, 0, CanvasTab);
        ClearViewed();
        if (Tab != was) ClearWorkdir();
        Notify();
        if (Tab == FlowsTab && was != FlowsTab) _ = Working(LoadFlows);
        if (Tab == CanvasTab && was != CanvasTab) _ = LoadCanvas();          // VW1: the 畫布 tab, worked out from the folders as they are now
        if (was == CanvasTab && Tab != CanvasTab) LeaveCanvasTab();
    }

    public Task AddFolder(string path)
    {
        if (Project is not { } p) return Say("projects.need.project");
        return Act(s => s.AddFolder(p.Id, path), "projects.done.folder");
    }

    /// <summary>S6.83w (P3 A): 連結資料夾…: this computer's folder for a folder from another computer (checked like 加資料夾).</summary>
    public Task LinkFolder(RootId root, string path)
    {
        if (Project is null) return Say("projects.need.project");
        return Act(s => s.Transfer.LinkFolder(root, path), "projects.done.link");
    }

    public async Task ChooseRoot(RootInfo? root)
    {
        if (root is null) return;
        await Working(() => Files.Go(root.Path));
        Notify();
    }

    public async Task OpenSource(SourceRow row)
    {
        if (_service is not { } s) return;
        var path = await Call(() => s.SourcePath(row.Source.Id));
        if (path is not null) Launch(path);
    }

    public async Task OpenArtifact(ArtifactInfo artifact)
    {
        await OpenOrView(artifact.Id);
    }

    // ------------------------------------------------------------------ tasks, runs, handoffs (W7 A)

    public async Task SelectTask(TaskInfo? task)
    {
        if (task is null)
        {
            Detail = null;
            Notify();
            return;
        }
        await LoadTask(task.Id);
        Notify();
    }

    private async Task LoadTask(TaskId id, bool quiet = false)
    {
        if (_service is not { } s) return;
        var detail = await Call(() => s.TaskDetails(id), quiet);
        if (detail is null) return;
        Detail = detail;
        ReviewEvidence = detail.Task.State == TaskState.NeedsReview ? (await Call(() => s.ReviewEvidence(id), quiet))?.Count ?? 0 : 0;
    }

    public bool CanCancel => Detail?.Task.State is TaskState.Created or TaskState.Ready or TaskState.Running or TaskState.Paused
        or TaskState.WaitingPermission or TaskState.WaitingResource or TaskState.Blocked or TaskState.NeedsReview or TaskState.Failed;
    public bool CanRetry => !ProjectArchived && Detail?.Task.State == TaskState.Failed;
    public bool CanReview => !ProjectArchived && Detail?.Task.State == TaskState.NeedsReview;
    public bool CanApprove => CanReview && ReviewEvidence > 0;

    public async Task CancelTask()
    {
        await (Detail is { } t ? Act(s => s.CancelTask(t.Task.Id), "projects.done.cancel") : Say("projects.need.task"));
        Decided?.Invoke();
    }

    public Task RetryTask() => Detail is { } t ? Act(s => s.RetryTask(t.Task.Id), "projects.done.retry") : Say("projects.need.task");
    public Task Review(bool approve) => Detail is { } t ? ReviewNow(t.Task, approve) : Say("projects.need.task");

    private async Task ReviewNow(TaskInfo task, bool approve)
    {
        await Act(s =>
        {
            var done = s.Review(task.Id, approve);
            if (done.Ok && approve) s.Extraction.ContinueAll(task.ProjectId);          // S6.36 (K5 A): at once, the page may be left now
            return done;
        }, approve ? "projects.done.approve" : "projects.done.reject");
        _worker?.Nudge();
        Decided?.Invoke();
    }

    public Task CancelHandoff(HandoffInfo h) => Act(s => s.CancelHandoff(h.Id), "projects.done.handoff");

    // ------------------------------------------------------------------ texts

    /// <summary>A task state as the panel shows it: its own words and mark, never "done" unless the store says so.</summary>
    public string StateText(TaskState state) => _t("projects.state." + StateKey(state));

    public static string StateKey(TaskState state) => state switch
    {
        TaskState.Created => "created", TaskState.Ready => "ready", TaskState.Running => "running", TaskState.Verifying => "verifying",
        TaskState.Completed => "completed", TaskState.WaitingPermission => "waiting_permission", TaskState.WaitingResource => "waiting_resource",
        TaskState.Blocked => "blocked", TaskState.Paused => "paused", TaskState.NeedsReview => "needs_review", TaskState.Failed => "failed",
        TaskState.CancelRequested => "cancel_requested", TaskState.Cancelled => "cancelled", _ => "superseded",
    };

    /// <summary>An error code as a sentence of the page's own (never an exception's text).</summary>
    public string ErrorText(Failure f)
    {
        string key = "projects.error." + f.Error.Code.ToLowerInvariant();
        string text = _t(key);
        return text == key ? string.Format(CultureInfo.InvariantCulture, _t("projects.error.other"), f.Error.Code)
            : f.Error == LeafErrors.SourceBusy ? string.Format(CultureInfo.InvariantCulture, text, f.Detail) : text;
    }

    public string T(string key) => _t(key);

    // ------------------------------------------------------------------ plumbing

    /// <summary>Runs one service call on a pool thread; a failure becomes <see cref="Message"/> (unless quiet) and null.</summary>
    private async Task<T?> Call<T>(Func<Result<T>> call, bool quiet = false) where T : class
    {
        ChangeBusy(+1);
        try
        {
            var r = await Task.Run(call);
            if (r.Ok) return r.Value;
            if (!quiet) SetMessage(ErrorText(r.Failure!));
            return null;
        }
        finally { ChangeBusy(-1); }
    }

    /// <summary>A command: runs it, says how it went, reads everything again.</summary>
    private async Task Act<T>(Func<WorkspaceService, Result<T>> command, string doneKey)
    {
        if (_service is not { } s) return;
        ChangeBusy(+1);
        Result<T> r;
        try { r = await Task.Run(() => command(s)); }
        finally { ChangeBusy(-1); }
        SetMessage(r.Ok ? _t(doneKey) : ErrorText(r.Failure!));
        if (r.Ok && r.Value is ProjectInfo made && Rows.All(x => x.Project?.Id != made.Id))
        {
            Leave();
            Selected = new TreeRow(Selected?.Workspace ?? new WorkspaceInfo(made.WorkspaceId, "", "", 0), made, 0, made.Name);
        }
        else if (r.Ok && r.Value is WorkspaceInfo ws)
        {
            Leave();
            Selected = new TreeRow(ws, null, 0, ws.Name);
        }
        await Refresh();
    }

    private Task Say(string key)
    {
        SetMessage(_t(key));
        Notify();
        return Task.CompletedTask;
    }

    private void SetMessage(string text) => Message = text;

    private void Launch(string path)
    {
        try { _openInSystem(path); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            Diagnostics.Record(e);
            SetMessage(_t("error.operation"));
            Notify();
        }
    }

    private void ChangeBusy(int delta)
    {
        _busy += delta;
        Raise(nameof(Busy));
    }

    public void Dispose()
    {
        _disposed = true;
        _polling = false;
        _poll.Dispose();
        StopAudio();
        DisposeCanvas();
        DisposeFiles();
        StopWorker();
        _service?.Dispose();
        _service = null;
    }
}
