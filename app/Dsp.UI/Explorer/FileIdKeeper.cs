extern alias leafcore;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Workspace;
using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>VW0a (W1-W5 A): keeps the projects' file IDs in step with what the project watcher sees, for the whole program.
/// It follows a project only after its IDs were built (W1 A: the first time its 專案畫布 opens; until VW1, the hidden
/// 建立檔案 ID command of test and acceptance kits). What was found again outside Leaf is told by <see cref="Found"/>
/// (W2 A: the page says so, with 不是這個). References are checked when asked and every 5 minutes while asked (W4 A).
/// Everything runs off the UI thread; the events come from there too.</summary>
public sealed class FileIdKeeper : IDisposable
{
    public static readonly TimeSpan ReferenceEvery = TimeSpan.FromMinutes(5);

    private readonly ExplorerProjects _projects;
    private readonly ProjectWatchers? _watchers;
    private readonly TimeProvider _clock;
    private readonly Func<string, string?> _whyNot;
    private readonly object _gate = new();
    private Task _last = Task.CompletedTask;
    private bool _disposed;

    public FileIdKeeper(ExplorerProjects projects, ProjectWatchers? watchers, Func<string, string?>? whyNot = null, TimeProvider? clock = null)
    {
        _projects = projects;
        _watchers = watchers;
        _clock = clock ?? TimeProvider.System;
        _whyNot = whyNot ?? WhyNot;
        if (_watchers is not null) _watchers.Changed += OnChanged;
    }

    /// <summary>W2 A: files of <c>project</c> changed outside Leaf and found again (old path, new path).</summary>
    public event Action<Guid, IReadOnlyList<AssetFound>>? Found;

    /// <summary>W4 A: the references of <c>project</c> that are changed or missing now, after a check.</summary>
    public event Action<Guid, IReadOnlyList<FileAssetInfo>>? ReferencesChecked;

    /// <summary>The watcher's changes are followed one batch after another (tests wait for it).</summary>
    public Task Idle { get { lock (_gate) return _last; } }

    private FileOps? Files => _projects.Service()?.FileOps;

    /// <summary>W1 A: builds the project's IDs (at most <see cref="FileOps.MaxAssets"/>).</summary>
    public Task<Result<AssetBuild>?> Build(Guid project, CancellationToken cancel = default) =>
        Task.Run(() => Files?.BuildAssets(ProjectId.FromGuid(project), cancel), cancel);

    /// <summary>不是這個 (W2 A).</summary>
    public Task<Result<FileAssetInfo>?> NotThis(Guid asset) => Task.Run(() => Files?.NotThis(asset));

    /// <summary>W5 A: a reference to a file or folder outside the project folders; Leaf Studio's own folders, %APPDATA%,
    /// %LOCALAPPDATA%, Windows' folder, a whole drive and the user folder are refused (S6.83d's rule, and Windows').</summary>
    public Task<Result<FileAssetInfo>?> AddReference(Guid project, string fullPath) =>
        Task.Run(() => Files?.AddReference(ProjectId.FromGuid(project), fullPath, _whyNot));

    /// <summary>W4 A: checks the project's references now.</summary>
    public async Task<IReadOnlyList<FileAssetInfo>> CheckReferences(Guid project)
    {
        var r = await Task.Run(() => Files?.CheckReferences(ProjectId.FromGuid(project)));
        IReadOnlyList<FileAssetInfo> now = r is { Ok: true } ok ? ok.Value : [];
        if (!_disposed) ReferencesChecked?.Invoke(project, now);
        return now;
    }

    /// <summary>W4 A: checks the project's references now and every <see cref="ReferenceEvery"/> until disposed (the canvas
    /// while it is open, from VW1).</summary>
    public IDisposable CheckReferencesWhileOpen(Guid project)
    {
        _ = CheckReferences(project);
        return _clock.CreateTimer(_ => { if (!_disposed) _ = CheckReferences(project); }, null, ReferenceEvery, ReferenceEvery);
    }

    private void OnChanged(Guid project, IReadOnlyList<ProjectChange> changes)
    {
        var list = changes.Select(c => new AssetChange(c.Kind, c.Path, c.Folder, c.From)).ToList();
        lock (_gate)
            _last = _last.ContinueWith(_ =>
            {
                if (_disposed) return;
                var r = Files?.FollowWatcher(ProjectId.FromGuid(project), list);
                if (r is { Ok: true, Value.Count: > 0 } found && !_disposed) Found?.Invoke(project, found.Value);
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    /// <summary>W5 A: S6.83d's rule (Leaf Studio's folders, %APPDATA%, %LOCALAPPDATA%, a whole drive, the user folder) and
    /// Windows' own folder. A text key, or null.</summary>
    internal static string? WhyNot(string path)
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return AiPrograms.AiPrograms.WhyNot(path,
            [.. AiPrograms.AiPrograms.Forbidden(DataFolders.Kit()), DataFolders.AppData(), DataFolders.KnownAppData(), DataFolders.LocalAppData(),
                DataFolders.KnownLocalAppData(), windows],
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    }

    public void Dispose()
    {
        _disposed = true;
        if (_watchers is not null) _watchers.Changed -= OnChanged;
    }
}
