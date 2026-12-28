using Leaf.Agents;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Search;
using Leaf.Tasks;
using Leaf.Tools;

namespace Leaf.Workspace;

/// <summary>S6.9 (W4 A, ADR-0026): everything the 專案 page asks of the Leaf core, as the one local person (W3 A). The
/// page never holds a store or a connection: it calls these methods off the UI thread and shows what comes back. Every
/// call goes through the core's own checks; this layer only finds IDs to ask about and shapes the answers. One lock:
/// the core's stores share one SQLite connection, which is not for two threads at once. Nothing here starts a worker,
/// runs a tool or makes a task (W7 A).</summary>
public sealed class WorkspaceService : IDisposable
{
    /// <summary>W3 A (ADR-0027): the local person. Fixed, so there is nothing to store; it owns the workspaces it makes.</summary>
    public static readonly ActorContext LocalUser = new("local-user", ActorType.User);

    /// <summary>At most this many entries of one folder are listed.</summary>
    public const int MaxEntries = 2000;

    private readonly object _gate = new();
    private readonly string _tempRoot;
    private ProjectRegistry? _reg;
    private ArtifactStore _art = null!;
    private TaskStore _tasks = null!;
    private NoteStore _notes = null!;
    private Orchestrator _orch = null!;
    private ToolBus _bus = null!;
    internal SearchIndex Index = null!;

    private WorkspaceService(string baseFolder, string tempRoot)
    {
        BaseFolder = baseFolder;
        _tempRoot = tempRoot;
        FileOps = new FileOps(this);
        Search = new ProjectSearch(this);
        Notes = new NoteEditing(this);
        Workflows = new Workflows(this);
        Worker = new WorkerSwitch(this);
        Snapshots = new SourceSnapshots(this);
        Extraction = new Extraction(this);
        ChatArtifacts = new ChatArtifacts(this);
        ChatFiles = new ChatFiles(this);
        Transfer = new ProjectTransfer(this);
    }

    /// <summary>Leaf's folder in the local application data: the registry is catalog\leaf.sqlite under it, the artifact blobs and the tool
    /// bus's work folder too (S6.2 Y3, S6.3 Z3).</summary>
    public static string DefaultBaseFolder() => ArtifactStore.DefaultDataRoot();

    public string BaseFolder { get; }

    public string DatabasePath => Path.Combine(BaseFolder, "catalog", "leaf.sqlite");

    /// <summary>W2 A: opens (or makes) the database and the stores under <paramref name="baseFolder"/>. Called when the
    /// 專案 page is first shown, never at start-up. A newer database is SCHEMA_TOO_NEW and is not changed.
    /// <paramref name="tempRoot"/> is where <see cref="OpenArtifact"/> puts its copies.</summary>
    public static Result<WorkspaceService> Open(string baseFolder, string tempRoot, TimeProvider? clock = null) =>
        Open(baseFolder, tempRoot, clock, null);

    /// <summary>As <see cref="Open(string, string, TimeProvider?)"/>, with more tools registered in the page's catalog
    /// (S6.14 J4 A: leaf.ocr, so that a plan with OCR nodes is accepted). The page's bus never runs a tool.</summary>
    public static Result<WorkspaceService> Open(string baseFolder, string tempRoot, TimeProvider? clock, Action<ToolCatalog>? moreTools)
    {
        if (string.IsNullOrWhiteSpace(baseFolder) || !Path.IsPathFullyQualified(baseFolder) || baseFolder.StartsWith(@"\\", StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(tempRoot) || !Path.IsPathFullyQualified(tempRoot))
            return Result<WorkspaceService>.Fail(LeafErrors.RootInvalid, "base_folder");
        var service = new WorkspaceService(Path.GetFullPath(baseFolder).TrimEnd('\\'), Path.GetFullPath(tempRoot));
        var reg = ProjectRegistry.Open(service.DatabasePath, clock);
        if (!reg.Ok) return Result<WorkspaceService>.Fail(reg.Failure!);
        var r = reg.Value;
        var art = ArtifactStore.Create(r, service.BaseFolder);
        var tasks = art.Ok ? TaskStore.Create(r, art.Value) : Result<TaskStore>.Fail(art.Failure!);
        var notes = tasks.Ok ? NoteStore.Create(r, art.Value, tasks.Value) : Result<NoteStore>.Fail(tasks.Failure!);
        var search = notes.Ok ? SearchIndex.Create(r) : Result<SearchIndex>.Fail(notes.Failure!);
        var catalog = StandardTools.Catalog();
        moreTools?.Invoke(catalog);
        var bus = search.Ok ? ToolBus.Create(r, art.Value, tasks.Value, notes.Value, search.Value, catalog, Path.Combine(service.BaseFolder, "work"))
            : Result<ToolBus>.Fail(search.Failure!);
        var orch = bus.Ok ? Orchestrator.Create(r, art.Value, tasks.Value, bus.Value) : Result<Orchestrator>.Fail(bus.Failure!);
        if (!orch.Ok)
        {
            r.Dispose();
            return Result<WorkspaceService>.Fail(orch.Failure!);
        }
        service._reg = r;
        service._art = art.Value;
        service._tasks = tasks.Value;
        service._notes = notes.Value;
        service._orch = orch.Value;
        service._bus = bus.Value;
        service.Index = search.Value;
        return Result<WorkspaceService>.Success(service);
    }

    /// <summary>S6.10 (X2-X6 A): writing in project folders, the preview and the file operation record.</summary>
    public FileOps FileOps { get; }

    /// <summary>S6.10 X7 A: 搜尋 in one project.</summary>
    public ProjectSearch Search { get; }

    /// <summary>S6.83w: the project sync's packages.</summary>
    public ProjectTransfer Transfer { get; }

    /// <summary>S6.11 (E1-E8 A): the block note editor.</summary>
    public NoteEditing Notes { get; }

    /// <summary>S6.12 (G1-G7 A): the 工作流程 tab: runs, 誰做了什麼, handing over and taking over, roles.</summary>
    public Workflows Workflows { get; }

    /// <summary>S6.13 (B3 A): the switch that lets the local worker work in a project.</summary>
    public WorkerSwitch Worker { get; }

    /// <summary>S6.14 (J2 A): source versions copied into the artifact store for the tools.</summary>
    public SourceSnapshots Snapshots { get; }

    /// <summary>S6.14 (J1-J8 A): 擷取文字, 全部核准, 插入筆記, 匯出.</summary>
    public Extraction Extraction { get; }

    /// <summary>S6.36 (K3, K4 A): the artifacts Leaf Chat made.</summary>
    public ChatArtifacts ChatArtifacts { get; }

    /// <summary>S6.37 (Y1-Y5 A): what Leaf Chat asks to do in project folders.</summary>
    public ChatFiles ChatFiles { get; }

    public int SchemaVersion => Locked(() => Result<int>.Success(Reg.SchemaVersion)).Value;

    public void Dispose()
    {
        lock (_gate)
        {
            _reg?.Dispose();
            _reg = null;
        }
    }

    internal ProjectRegistry Reg => _reg ?? throw new ObjectDisposedException(nameof(WorkspaceService));

    internal NoteStore NoteStore => _notes;

    internal ArtifactStore Artifacts => _art;

    internal Orchestrator Orch => _orch;

    internal TaskStore Tasks => _tasks;

    internal ToolBus Bus => _bus;

    private static ActorContext Me => LocalUser;

    // ------------------------------------------------------------------ the tree (W5 A)

    /// <summary>Every workspace the local person can see, by when it was made, each with its project tree.</summary>
    public Result<IReadOnlyList<WorkspaceTree>> Tree(bool includeArchived = false) => Locked(() =>
    {
        var ids = Reg.Reading(() => Result<List<string?[]>>.Success(Reg.Connection.Query("SELECT id FROM workspaces ORDER BY created_at, rowid")));
        if (!ids.Ok) return Result<IReadOnlyList<WorkspaceTree>>.Fail(ids.Failure!);
        var list = new List<WorkspaceTree>();
        foreach (var row in ids.Value)
        {
            if (!LeafIds.TryParse<WorkspaceId>(row[0], out var id)) continue;
            var ws = Reg.GetWorkspace(Me, id);
            if (!ws.Ok) continue;
            var projects = Reg.ListProjectTree(Me, id, includeArchived);
            if (!projects.Ok) continue;
            var depth = new Dictionary<ProjectId, int>();
            var rows = new List<ProjectRow>();
            foreach (var p in projects.Value)
            {
                int d = p.ParentId is { } parent && depth.TryGetValue(parent, out int pd) ? pd + 1 : 0;
                depth[p.Id] = d;
                rows.Add(new ProjectRow(p, d));
            }
            list.Add(new WorkspaceTree(ws.Value, rows));
        }
        return Result<IReadOnlyList<WorkspaceTree>>.Success(list);
    });

    public Result<WorkspaceInfo> CreateWorkspace(string name) => Locked(() => Reg.CreateWorkspace(Me, name));

    public Result<ProjectInfo> CreateProject(WorkspaceId workspace, ProjectId? parent, string name) =>
        Locked(() => Reg.CreateProject(Me, workspace, parent, name));

    public Result<ProjectInfo> Rename(ProjectId project, string name, long revision) => Locked(() => Reg.Rename(Me, project, name, revision));

    public Result<ProjectInfo> Move(ProjectId project, ProjectId? newParent, long revision) => Locked(() => Reg.Move(Me, project, newParent, revision));

    public Result<ProjectInfo> Archive(ProjectId project, long revision) => Locked(() => Reg.Archive(Me, project, revision));

    public Result<ProjectInfo> Unarchive(ProjectId project, long revision) => Locked(() => Reg.Unarchive(Me, project, revision));

    /// <summary>The projects <paramref name="project"/> may be moved under: same workspace, not itself, not one of its
    /// own subprojects (the 移到… menu shows only these; the registry checks again).</summary>
    public Result<IReadOnlyList<ProjectInfo>> MoveTargets(ProjectId project) => Locked(() =>
    {
        var p = Reg.GetProject(Me, project);
        if (!p.Ok) return Result<IReadOnlyList<ProjectInfo>>.Fail(p.Failure!);
        var all = Reg.ListProjectTree(Me, p.Value.WorkspaceId, includeArchived: false);
        if (!all.Ok) return Result<IReadOnlyList<ProjectInfo>>.Fail(all.Failure!);
        var below = new HashSet<ProjectId> { project };
        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach (var q in all.Value)
                if (q.ParentId is { } parent && below.Contains(parent) && below.Add(q.Id)) grew = true;
        }
        return Result<IReadOnlyList<ProjectInfo>>.Success(all.Value.Where(q => !below.Contains(q.Id)).ToList());
    });

    public Result<IReadOnlyList<MemberInfo>> Members(ProjectId project) => Locked(() => Reg.ListMembers(Me, project));

    public Result<IReadOnlyList<GrantInfo>> Grants(ProjectId project) => Locked(() => Reg.ListGrants(Me, project));

    // ------------------------------------------------------------------ the middle column (W6, W8 A)

    public Result<ProjectContent> Content(ProjectId project) => Locked(() =>
    {
        var overview = Reg.GetProjectOverview(Me, project);
        if (!overview.Ok) return Result<ProjectContent>.Fail(overview.Failure!);
        var roots = Reg.ListRoots(Me, project);
        if (!roots.Ok) return Result<ProjectContent>.Fail(roots.Failure!);
        var notes = _notes.ListNotes(Me, project);
        if (!notes.Ok) return Result<ProjectContent>.Fail(notes.Failure!);
        string p = LeafIds.Format(project);
        var sourceIds = Reg.Reading(() => Result<List<string?[]>>.Success(Reg.Connection.Query(
            "SELECT id FROM sources s WHERE project_id = ? AND (version = (SELECT max(version) FROM sources t WHERE t.root_id = s.root_id AND t.relative_path = s.relative_path) " +
            "OR " + Schema.Cancelled("s") + ") " +
            "ORDER BY relative_path, id", p)));
        var artifactIds = Reg.Reading(() => Result<List<string?[]>>.Success(Reg.Connection.Query(
            "SELECT id FROM artifacts a WHERE project_id = ? AND version = (SELECT max(version) FROM artifacts b WHERE b.logical_id = a.logical_id) " +
            "AND id NOT IN " + Schema.Refused + " ORDER BY id", p)));
        if (!sourceIds.Ok) return Result<ProjectContent>.Fail(sourceIds.Failure!);
        if (!artifactIds.Ok) return Result<ProjectContent>.Fail(artifactIds.Failure!);
        var rootPath = roots.Value.ToDictionary(r => r.Id, r => r.Path);
        var sources = new List<SourceRow>();
        var cancelled = new List<SourceInfo>();
        foreach (var row in sourceIds.Value)
            if (LeafIds.TryParse<SourceId>(row[0], out var id) && _art.GetSource(Me, id) is { Ok: true } s)
            {
                if (s.Value.Cancelled) cancelled.Add(s.Value);
                else sources.Add(new SourceRow(s.Value, rootPath.GetValueOrDefault(s.Value.RootId, "")));
            }
        var artifacts = new List<ArtifactInfo>();
        foreach (var row in artifactIds.Value)
            if (LeafIds.TryParse<ArtifactId>(row[0], out var id) && _art.GetArtifact(Me, id) is { Ok: true } a)
                artifacts.Add(a.Value);
        var unlinked = Reg.ListUnlinkedRoots(Me, project);          // S6.83w (P3 A)
        return Result<ProjectContent>.Success(new ProjectContent(overview.Value, roots.Value, sources, artifacts, notes.Value, cancelled)
            { Unlinked = unlinked.Ok ? unlinked.Value : [] });
    });

    /// <summary>加資料夾 (W6 A): read-only unless asked otherwise. The registry checks the folder (S6.2 Roots.Check).</summary>
    public Result<RootInfo> AddFolder(ProjectId project, string path, RootAccess access = RootAccess.Read) =>
        Locked(() => Reg.RegisterRoot(Me, project, path, access));

    /// <summary>One folder of a project folder: its files and subfolders, folders first, by name. The project folder is
    /// checked again first (it may have been replaced by a junction); <paramref name="relativePath"/> must stay inside
    /// it with no link on the way (S6.3's rules); links inside are not listed. Reads names, sizes and dates only.</summary>
    public Result<FolderListing> Files(RootId root, string relativePath = "") => Locked(() =>
    {
        var folder = Reg.ResolveRoot(Me, root);
        if (!folder.Ok) return Result<FolderListing>.Fail(folder.Failure!);
        string rel = "", full = folder.Value.Path;
        if (!string.IsNullOrEmpty(relativePath))
        {
            var r = Names.Relative(relativePath);
            if (!r.Ok) return Result<FolderListing>.Fail(r.Failure!);
            rel = r.Value;
            Result<string> inside;
            try { inside = Names.Inside(folder.Value.Path, rel); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result<FolderListing>.Fail(LeafErrors.SourceUnstable, "cannot_read"); }
            if (!inside.Ok) return Result<FolderListing>.Fail(inside.Failure!);
            full = inside.Value;
        }
        if (!Directory.Exists(full)) return Result<FolderListing>.Fail(LeafErrors.SourceOutsideRoot, "not_a_folder");
        var entries = new List<FileEntry>();
        int links = 0;
        bool truncated = false;
        try
        {
            foreach (var info in new DirectoryInfo(full).EnumerateFileSystemInfos())
            {
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0) { links++; continue; }
                if (info is FileInfo && FileOps.IsTempName(info.Name))
                {
                    // X4 A: Leaf's own half-written copy is never listed; one older than a day is removed (writable folders only)
                    if (folder.Value.Access == RootAccess.ReadWrite && Reg.Clock.GetUtcNow().UtcDateTime - info.LastWriteTimeUtc > FileOps.TempMaxAge)
                        FileOps.RemoveTemp(info.FullName);
                    continue;
                }
                if (entries.Count >= MaxEntries) { truncated = true; break; }
                bool isFolder = info is DirectoryInfo;
                entries.Add(new FileEntry(info.Name, rel.Length == 0 ? info.Name : rel + "\\" + info.Name, isFolder,
                    isFolder ? 0 : ((FileInfo)info).Length, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero)));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Result<FolderListing>.Fail(LeafErrors.SourceUnstable, "cannot_read");
        }
        var ordered = entries.OrderBy(e => e.IsFolder ? 0 : 1).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return Result<FolderListing>.Success(new FolderListing(folder.Value, rel, ordered, links, truncated));
    });

    /// <summary>登記成來源 (W6 A): S6.3 RegisterSource; the file is only read for its SHA-256. The media type comes from
    /// the extension.</summary>
    public Result<SourceInfo> RegisterSource(ProjectId project, RootId root, string relativePath) =>
        Locked(() => _art.RegisterSource(Me, project, root, relativePath, MediaTypeOf(relativePath)));

    /// <summary>用系統程式開啟 an artifact (W8 A): its content, read through the store's checks (hash verified), copied to
    /// a new file under the temporary folder; the stored blob's own path is never handed out. Returns the copy's path.</summary>
    public Result<string> OpenArtifact(ArtifactId artifact) => Locked(() =>
    {
        var info = _art.GetArtifact(Me, artifact);
        if (!info.Ok) return Result<string>.Fail(info.Failure!);
        var stream = _art.OpenRead(Me, artifact);
        if (!stream.Ok) return Result<string>.Fail(stream.Failure!);
        try
        {
            using var s = stream.Value;
            string folder = Path.Combine(_tempRoot, "Leaf-open", LeafIds.Format(artifact));
            Directory.CreateDirectory(folder);
            string name = Names.IsFileName(info.Value.FileName) ? info.Value.FileName : "artifact.bin";
            string path = Path.Combine(folder, name);
            using (var f = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read)) s.CopyTo(f);
            return Result<string>.Success(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Result<string>.Fail(LeafErrors.SourceUnstable, "cannot_copy");
        }
    });

    /// <summary>The source file's full path, for 用系統程式開啟 (it is the user's own file in their folder).</summary>
    public Result<string> SourcePath(SourceId source) => Locked(() =>
    {
        var s = _art.GetSource(Me, source);
        if (!s.Ok) return Result<string>.Fail(s.Failure!);
        var root = Reg.ResolveRoot(Me, s.Value.RootId);
        if (!root.Ok) return Result<string>.Fail(root.Failure!);
        try { return Names.Inside(root.Value.Path, s.Value.RelativePath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result<string>.Fail(LeafErrors.SourceUnstable, "cannot_read"); }
    });

    // ------------------------------------------------------------------ the right column (W7 A)

    public Result<ProjectWork> Work(ProjectId project) => Locked(() =>
    {
        var tasks = _tasks.ListTasks(Me, project);
        if (!tasks.Ok) return Result<ProjectWork>.Fail(tasks.Failure!);
        var runs = _orch.ListRuns(Me, project);
        if (!runs.Ok) return Result<ProjectWork>.Fail(runs.Failure!);
        var handoffs = new List<HandoffInfo>();
        foreach (var run in runs.Value)
            if (_orch.ListHandoffs(Me, run.Id) is { Ok: true } h) handoffs.AddRange(h.Value);
        return Result<ProjectWork>.Success(new ProjectWork(tasks.Value.Reverse().ToList(), runs.Value, handoffs));
    });

    public Result<TaskDetail> TaskDetails(TaskId task) => Locked(() =>
    {
        var info = _tasks.GetTask(Me, task);
        if (!info.Ok) return Result<TaskDetail>.Fail(info.Failure!);
        var steps = _tasks.GetSteps(Me, task);
        var attempts = _tasks.GetAttempts(Me, task);
        var events = _tasks.GetTaskEvents(Me, task);
        if (!steps.Ok) return Result<TaskDetail>.Fail(steps.Failure!);
        if (!attempts.Ok) return Result<TaskDetail>.Fail(attempts.Failure!);
        if (!events.Ok) return Result<TaskDetail>.Fail(events.Failure!);
        var outputs = steps.Value.SelectMany(s => s.Outputs).Distinct().ToList();
        return Result<TaskDetail>.Success(new TaskDetail(info.Value, steps.Value, attempts.Value, events.Value, outputs));
    });

    public Result<TaskInfo> CancelTask(TaskId task) => Locked(() => _tasks.RequestCancel(Me, task));

    public Result<TaskInfo> RetryTask(TaskId task) => Locked(() => _tasks.Retry(Me, task));

    /// <summary>核准 or 退回 a task that waits for review. Approving shows the task's own evidence and its steps'
    /// outputs that are still good (ready or approved, not stale) as the evidence; none is EVIDENCE_REQUIRED, and the
    /// task store checks them again.</summary>
    public Result<TaskInfo> Review(TaskId task, bool approve) => Locked(() =>
    {
        if (!approve) return _tasks.Review(Me, task, ReviewDecision.Reject);
        var evidence = ReviewEvidence(task);
        if (!evidence.Ok) return Result<TaskInfo>.Fail(evidence.Failure!);
        if (evidence.Value.Count == 0) return Result<TaskInfo>.Fail(LeafErrors.EvidenceRequired, "no_good_output");
        return _tasks.Review(Me, task, ReviewDecision.Approve, evidence.Value);
    });

    /// <summary>The artifacts 核准 would give as evidence (the page shows how many).</summary>
    public Result<IReadOnlyList<ArtifactId>> ReviewEvidence(TaskId task) => Locked(() =>
    {
        var info = _tasks.GetTask(Me, task);
        if (!info.Ok) return Result<IReadOnlyList<ArtifactId>>.Fail(info.Failure!);
        var steps = _tasks.GetSteps(Me, task);
        if (!steps.Ok) return Result<IReadOnlyList<ArtifactId>>.Fail(steps.Failure!);
        var good = new List<ArtifactId>();
        foreach (var id in info.Value.Evidence.Concat(steps.Value.SelectMany(s => s.Outputs)).Concat(NodeQa(task)).Distinct())
            if (_art.GetArtifact(Me, id) is { Ok: true } a && a.Value is { Stale: false, State: ArtifactState.Ready or ArtifactState.Approved })
                good.Add(id);
        return Result<IReadOnlyList<ArtifactId>>.Success(good);
    });

    /// <summary>S6.14: a workflow node's task is done only with its QA report among its evidence (S6.8 H6); approving it
    /// on the page without the report left the node qa_missing and the run blocked. The report of the task's current
    /// node, when it is one.</summary>
    private IEnumerable<ArtifactId> NodeQa(TaskId task)
    {
        var rows = Reg.Reading(() => Result<List<string?[]>>.Success(Reg.Connection.Query(
            "SELECT run_id FROM workflow_node_tasks WHERE task_id = ? AND replaced_at IS NULL", LeafIds.Format(task))));
        if (!rows.Ok || rows.Value.Count == 0 || !LeafIds.TryParse<RunId>(rows.Value[0][0], out var run)) yield break;
        if (_orch.GetRun(Me, run) is not { Ok: true } r) yield break;
        foreach (var n in r.Value.Nodes)
            if (n.Task == task && n.Qa is { } qa) yield return qa;
    }

    public Result<RunInfo> Run(RunId run) => Locked(() => _orch.GetRun(Me, run));

    public Result<HandoffInfo> CancelHandoff(HandoffId handoff) => Locked(() => _orch.CancelHandoff(Me, handoff));

    // ------------------------------------------------------------------ helpers

    private static readonly Dictionary<string, string> Media = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf", [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".tif"] = "image/tiff",
        [".tiff"] = "image/tiff", [".bmp"] = "image/bmp", [".webp"] = "image/webp", [".gif"] = "image/gif", [".svg"] = "image/svg+xml",
        [".txt"] = "text/plain", [".md"] = "text/markdown", [".csv"] = "text/csv", [".json"] = "application/json", [".zip"] = "application/zip",
        [".mp3"] = "audio/mpeg", [".wav"] = "audio/wav", [".m4a"] = "audio/mp4", [".flac"] = "audio/flac", [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
    };

    internal static string MediaTypeOf(string path) => Media.GetValueOrDefault(Path.GetExtension(path) ?? "", "application/octet-stream");

    internal Result<T> Locked<T>(Func<Result<T>> body)
    {
        lock (_gate)
        {
            if (_reg is null) return Result<T>.Fail(LeafErrors.DbError, "closed");
            return body();
        }
    }
}
