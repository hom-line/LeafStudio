extern alias leafcore;

using leafcore::Leaf.Blocks;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Registry;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>One hit of 搜尋專案內容 (S6.6's search, E6 A).</summary>
public sealed record ExplorerHit(string Kind, string Title, string Snippet, Guid ProjectId, Guid ItemId);

/// <summary>A project that is not archived (S6.23, H1 A).</summary>
public sealed record ExplorerProject(Guid Id, string Name);

/// <summary>A row of the project tree in the left pane (S6.28, P2 A); no <see cref="Project"/>: a 專案群組.</summary>
public sealed record ExplorerTreeRow(Guid? Project, string Name, int Depth, bool Archived);

/// <summary>A project folder as the 檔案總管 needs it.</summary>
public sealed record ExplorerProjectFolder(string Project, string Path, bool Writable, Guid ProjectId);

/// <summary>A file that is a source of <see cref="Project"/> now (S6.24, N4 A).</summary>
public sealed record ExplorerRegistered(Guid SourceId, ExplorerProject Project, string Path);

/// <summary>What the 檔案總管 reads from the project catalog: the project folders (E1, E2 A), whether a path is a
/// registered source (SOURCE_IN_USE, E4 A), the file_operations row for a change in a project folder, and 搜尋專案內容
/// (E6 A). The catalog is opened only when it already exists (the 檔案總管 never makes one), on the first call, off the
/// UI thread.</summary>
public sealed class ExplorerProjects : IDisposable
{
    private readonly string? _base;
    private readonly string _temp;
    private readonly object _gate = new();
    private readonly object _reading = new();
    private WorkspaceService? _s;
    private List<ProjectFolder> _folders = [];
    private List<ExplorerProject> _projects = [];
    private List<ExplorerTreeRow> _tree = [];
    private ILookup<string, ExplorerRegistered> _sources = NoSources;
    private static readonly ILookup<string, ExplorerRegistered> NoSources = Enumerable.Empty<ExplorerRegistered>().ToLookup(x => x.Path);
    private bool _disposed;

    public ExplorerProjects(string? leafBase, string tempRoot)
    {
        _base = leafBase;
        _temp = tempRoot;
    }

    public IReadOnlyList<ExplorerProjectFolder> Folders
    {
        get { lock (_gate) return _folders.Select(f => new ExplorerProjectFolder(f.Project, f.Path, f.Writable, f.ProjectId.Value)).ToList(); }
    }

    /// <summary>Every project that is not archived, also those without a folder.</summary>
    public IReadOnlyList<ExplorerProject> Projects
    {
        get { lock (_gate) return _projects; }
    }

    /// <summary>S6.28 (P2 A): the project tree, with the archived ones when <see cref="ShowArchived"/> is on.</summary>
    public IReadOnlyList<ExplorerTreeRow> Tree
    {
        get { lock (_gate) return _tree; }
    }

    public bool ShowArchived { get; set; }

    /// <summary>Reads the project folders again, one at a time: an older list never replaces a newer one. Call off the UI
    /// thread.</summary>
    public void Reload()
    {
        lock (_reading) Read();
    }

    private void Read()
    {
        var s = Service();
        var list = s?.FileOps.AllFolders() is { Ok: true } r ? r.Value.ToList() : [];
        var projects = s?.Tree(false) is { Ok: true } t
            ? t.Value.SelectMany(w => w.Projects).Select(p => new ExplorerProject(p.Project.Id.Value, p.Project.Name)).ToList() : [];
        var rows = new List<ExplorerTreeRow>();
        if (s?.Tree(ShowArchived) is { Ok: true } all)
            foreach (var w in all.Value)
            {
                rows.Add(new ExplorerTreeRow(null, w.Workspace.Name, 0, false));
                rows.AddRange(w.Projects.Select(p => new ExplorerTreeRow(p.Project.Id.Value, p.Project.Name, p.Depth + 1, p.Project.Archived)));
            }
        ReadSources(s);
        lock (_gate)
        {
            _folders = list;
            _projects = projects;
            _tree = rows;
        }
    }

    /// <summary>One at a time, so that an older list never replaces a newer one (agy, S6.24).</summary>
    private void ReadSources(WorkspaceService? s)
    {
        lock (_reading)
        {
            var now = s?.FileOps.AllSources() is { Ok: true } r
                ? r.Value.Where(x => x.Open).Select(x => new ExplorerRegistered(x.Source.Value, new ExplorerProject(x.ProjectId.Value, x.Project), x.Path))
                    .ToLookup(x => x.Path, StringComparer.OrdinalIgnoreCase)
                : NoSources;
            lock (_gate) _sources = now;
        }
    }

    /// <summary>S6.24 (N4 A): the registrations of the file that can be cancelled, as read by the last
    /// <see cref="Reload"/>, <see cref="Register"/> or <see cref="Cancel"/>.</summary>
    public IReadOnlyList<ExplorerRegistered> SourcesAt(string path)
    {
        lock (_gate) return _sources[path].ToList();
    }

    /// <summary>How many artifacts and notes use these sources (null: the catalog cannot be read).</summary>
    public (int Artifacts, int Notes)? UseOf(IReadOnlyList<ExplorerRegistered> sources) =>
        Service()?.FileOps.UseOf(sources.Select(x => new SourceId(x.SourceId)).ToList()) is { Ok: true } r ? (r.Value.Artifacts, r.Value.Notes) : null;

    /// <summary>取消來源登記 (S6.24): no file is touched. For each: the path, the failure's code and detail (null: done)
    /// and the projects it still is a source of.</summary>
    public IReadOnlyList<(string Path, string? Code, string Detail, IReadOnlyList<string> Still)> Cancel(IReadOnlyList<ExplorerRegistered> sources)
    {
        if (Service() is not { } s) return sources.Select(x => (x.Path, (string?)LeafErrors.DbError.Code, "", (IReadOnlyList<string>)[])).ToList();
        var done = sources.Select(x => (x.Path, Result: s.FileOps.CancelSource(new SourceId(x.SourceId)))).ToList();
        var left = s.FileOps.AllSources() is { Ok: true } all ? all.Value.ToLookup(x => x.Path, x => x.Project, StringComparer.OrdinalIgnoreCase) : null;
        ReadSources(s);
        return done.Select(d => (d.Path, d.Result.Ok ? null : d.Result.Failure!.Error.Code, d.Result.Ok ? "" : d.Result.Failure!.Detail,
            (IReadOnlyList<string>)(d.Result.Ok ? left?[d.Path].Distinct().ToList() ?? [] : []))).ToList();
    }

    /// <summary>加成專案來源 (S6.23, H1 A): registers files that are in a folder of the project (S6.3: a file is only
    /// read). One (path, error code or null) for each.</summary>
    public IReadOnlyList<(string Path, string? Code)> Register(Guid project, IReadOnlyList<string> paths)
    {
        List<ProjectFolder> folders;
        lock (_gate) folders = _folders.Where(f => f.ProjectId.Value == project).OrderByDescending(f => f.Path.Length).ToList();
        var added = paths.Select(p =>
        {
            if (Service() is not { } s || folders.FirstOrDefault(f => ExplorerPaths.Within(p, f.Path)) is not { } at)
                return (p, (string?)LeafErrors.SourceOutsideRoot.Code);
            var r = s.RegisterSource(at.ProjectId, at.RootId, Path.GetRelativePath(at.Path, p));
            return (p, r.Ok ? null : r.Failure!.Error.Code);
        }).ToList();
        ReadSources(Service());
        return added;
    }

    /// <summary>S6.83h (H11 A): the project's 文件筆記 that can be written (drafts left out), by title.</summary>
    public IReadOnlyList<(Guid Id, string Title)> NotesOf(Guid project)
    {
        if (Service() is not { } s || s.Notes.AllNotes() is not { Ok: true } all) return [];
        return all.Value.Where(n => n.ProjectId.Value == project && !n.Draft).OrderBy(n => n.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(n => (n.Id.Value, n.Title)).ToList();
    }

    /// <summary>S6.83h (H11 A): 加到筆記: each file becomes a source of the project if it is not one yet (S6.23: it is only read), and a
    /// link block at the end of the note. Null when done; else the error code.</summary>
    public string? AddToNote(Guid project, Guid note, IReadOnlyList<string> paths)
    {
        if (Service() is not { } s) return LeafErrors.DbError.Code;
        var links = new List<NoteBlock>();
        foreach (string p in paths)
        {
            var source = SourcesAt(p).FirstOrDefault(x => x.Project.Id == project);
            if (source is null)
            {
                if (Register(project, [p]).Single().Code is { } code) return code;
                source = SourcesAt(p).FirstOrDefault(x => x.Project.Id == project);
                if (source is null) return LeafErrors.DbError.Code;
            }
            links.Add(NoteEditing.SourceLink(new SourceId(source.SourceId)));
        }
        if (!LeafIds.TryFrom<NoteId>(note, out var id) || s.Notes.Open(id) is not { Ok: true } open) return LeafErrors.DbError.Code;
        var saved = s.Notes.Save(id, open.Value.Revision, open.Value.Document.Blocks.Concat(links).ToList(), "explorer");
        return saved.Ok ? null : saved.Failure!.Error.Code;
    }

    /// <summary>Whether <paramref name="path"/> is or holds a registered source. When there is a catalog but it cannot be
    /// read, everything counts as one: better not moved than a lost source (agy, S6.23).</summary>
    public bool InUse(string path) => Service() is { } s ? s.FileOps.IsSourceInUse(path) : HasCatalog;

    internal bool HasCatalog => !string.IsNullOrWhiteSpace(_base) && File.Exists(Path.Combine(_base, "catalog", "leaf.sqlite"));

    /// <summary><paramref name="by"/>: "explorer" or "canvas" (VW0a, W7 A), the row's detail.</summary>
    public void Record(string action, string path, string? target, string result, string? sha256, string by = "explorer", string? undid = null) =>
        Service()?.FileOps.RecordFromExplorer(action, path, target, result, sha256, by, undid);

    /// <summary>The project whose folder holds <paramref name="folder"/> (null: none).</summary>
    public ExplorerProject? ProjectOf(string folder)
    {
        lock (_gate)
            return _folders.Where(f => ExplorerPaths.Within(folder, f.Path)).OrderByDescending(f => f.Path.Length).FirstOrDefault() is { } at
                ? new ExplorerProject(at.ProjectId.Value, at.Project) : null;
    }

    /// <summary>S6.28 (P4 A): the project as the catalog has it now, read before every change in the project view. When it
    /// cannot be read, or is archived, nothing in it may be changed.</summary>
    public ExplorerScope Now(ExplorerScope shown)
    {
        var id = new ProjectId(shown.Project);
        if (Service() is not { } s || s.Tree(false) is not { Ok: true } open || open.Value.SelectMany(w => w.Projects).All(p => p.Project.Id != id)
            || s.Content(id) is not { Ok: true } content) return shown with { Archived = true };
        return shown with { Archived = false, Roots = content.Value.Roots.Select(Root).ToList() };
    }

    internal static ExplorerScopeRoot Root(RootInfo r) => new(r.Id.Value, r.Path, r.Access == RootAccess.ReadWrite);

    /// <summary>The preview of a file in a project folder, with the limits of S6.10 (X6 A).</summary>
    public FilePreview? Preview(ExplorerScopeRoot root, ExplorerItem item, CancellationToken cancel) =>
        Service()?.FileOps.Preview(new RootId(root.Id), new FileEntry(item.Name, Path.GetRelativePath(root.Path, item.FullPath), false, item.Length,
            new DateTimeOffset(item.ModifiedUtc, TimeSpan.Zero)), cancel) is { Ok: true } r ? r.Value : null;

    /// <summary>VW0b (W9 A): the checks of <see cref="Preview"/> only (permission, inside the folder, not changed since listed);
    /// true: the preview service may read the file.</summary>
    public bool MayPreview(ExplorerScopeRoot root, ExplorerItem item) =>
        Service()?.FileOps.PreviewPath(new RootId(root.Id), new FileEntry(item.Name, Path.GetRelativePath(root.Path, item.FullPath), false, item.Length,
            new DateTimeOffset(item.ModifiedUtc, TimeSpan.Zero))) is { Ok: true };

    /// <summary>VW0b (W12 A): the project and Leaf ID of a file (in a project folder, or a reference); null: neither. Off the UI thread.</summary>
    public FileLocation? Locate(string fullPath) => Service()?.FileOps.IdOf(fullPath);

    /// <summary>VW0b (W12 A): where the file with this Leaf ID is now (null: no such ID). Off the UI thread.</summary>
    public FileLocation? Locate(Guid asset) => Service()?.FileOps.PathOf(asset);

    /// <summary>VW0b (B1 A): whose preview a file's is: its project and Leaf ID (null: not a project's file; kept in memory only).</summary>
    public (string Project, string? Asset)? PreviewOwner(string fullPath) =>
        Locate(fullPath) is { } l ? (LeafIds.Format(l.Project), l.Asset?.ToString("D")) : null;

    /// <summary>搜尋專案內容 in the project of <paramref name="folder"/>: its notes, sources and artifacts (S6.6).</summary>
    public IReadOnlyList<ExplorerHit> Search(string folder, string query)
    {
        ProjectFolder? f;
        lock (_gate) f = _folders.Where(x => ExplorerPaths.Within(folder, x.Path)).OrderByDescending(x => x.Path.Length).FirstOrDefault();
        return f is null ? [] : Search(f.ProjectId.Value, query);
    }

    public IReadOnlyList<ExplorerHit> Search(Guid project, string query)
    {
        if (string.IsNullOrWhiteSpace(query) || Service() is not { } s) return [];
        var page = s.Search.Find(new ProjectId(project), query.Trim());
        return page.Ok ? page.Value.Hits.Select(h => new ExplorerHit(h.Kind.ToString().ToLowerInvariant(), h.Title, h.Snippet, h.ProjectId.Value, h.ItemId)).ToList() : [];
    }

    private static readonly object Opening = new();

    /// <summary>The database is opened by one at a time: while the 專案 page makes it, the 檔案總管 waits and does not find
    /// half of it.</summary>
    internal static Result<T> Open<T>(Func<Result<T>> open)
    {
        lock (Opening) return open();
    }

    internal WorkspaceService? Service()
    {
        lock (_gate)
        {
            if (_disposed) return null;
            if (_s is not null) return _s;
            if (!HasCatalog) return null;
            var opened = Open(() => WorkspaceService.Open(_base!, _temp));
            _s = opened.Ok ? opened.Value : null;
            return _s;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _s?.Dispose();
            _s = null;
        }
    }
}
