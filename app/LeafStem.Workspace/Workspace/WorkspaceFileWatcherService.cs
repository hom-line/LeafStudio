// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Collections.Concurrent;

namespace LeafStem.Orchestrator.Workspace;

public sealed record RenamedPathPair(string OldPath, string NewPath);

public sealed record WorkspaceFileBatchEvent(
    IReadOnlyList<string> ChangedPaths,
    IReadOnlyList<string> CreatedPaths,
    IReadOnlyList<string> DeletedPaths,
    IReadOnlyList<RenamedPathPair> RenamedPairs,
    bool HasGitStateChanged);

/// <summary>
/// Real-time workspace FileSystemWatcher with 400ms debouncing, noise directory filtering
/// (bin/obj/node_modules/.vs/.idea/.quarantine), targeted .git state detection (.git/HEAD, .git/index, .git/refs/),
/// and 1.5s self-save suppression for HumanWorkspaceFileService writes.
/// </summary>
public sealed class WorkspaceFileWatcherService : IDisposable
{
    public static readonly TimeSpan DefaultDebounceInterval = TimeSpan.FromMilliseconds(400);
    public static readonly TimeSpan DefaultSelfSaveWindow = TimeSpan.FromMilliseconds(1500);

    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "node_modules", ".vs", ".idea", ".quarantine"
    };

    private readonly object _gate = new();
    private readonly TimeSpan _debounceInterval;
    private readonly TimeSpan _selfSaveWindow;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _suppressedUntil = new(StringComparer.OrdinalIgnoreCase);

    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;
    private string? _watchedRoot;
    private bool _isPaused;
    private bool _disposed;

    private readonly HashSet<string> _pendingChanged = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pendingCreated = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pendingDeleted = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<RenamedPathPair> _pendingRenamed = new();
    private bool _pendingGitStateChanged;

    public WorkspaceFileWatcherService(TimeSpan? debounceInterval = null, TimeSpan? selfSaveWindow = null)
    {
        _debounceInterval = debounceInterval ?? DefaultDebounceInterval;
        _selfSaveWindow = selfSaveWindow ?? DefaultSelfSaveWindow;
    }

    public string? WatchedRoot => _watchedRoot;
    public bool IsPaused => _isPaused;
    public bool IsWatching => !_isPaused && _watcher is { EnableRaisingEvents: true };

    public event EventHandler<WorkspaceFileBatchEvent>? ChangesDetected;

    /// <summary>S6.61: Windows could not tell everything (too much at once, or the folder went away): look again at all.</summary>
    public event EventHandler? NoticesLost;

    public void SetPaused(bool paused)
    {
        lock (_gate)
        {
            if (_disposed || _isPaused == paused) return;
            _isPaused = paused;
            if (_watcher is not null)
            {
                _watcher.EnableRaisingEvents = !paused;
            }

            if (paused)
            {
                ClearPendingLocked();
            }
        }
    }

    public void WatchDirectory(string? folderPath)
    {
        // S6.61: asking a drive that does not answer can take long, so it is done outside the lock; Dispose does not wait for it
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            DisposeWatcherLocked();
            ClearPendingLocked();
            _watchedRoot = null;
        }
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath)) return;

        string root = Path.GetFullPath(folderPath);
        var watcher = new FileSystemWatcher(root)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
        };
        watcher.Changed += OnWatcherChanged;
        watcher.Created += OnWatcherCreated;
        watcher.Deleted += OnWatcherDeleted;
        watcher.Renamed += OnWatcherRenamed;
        watcher.Error += OnWatcherError;
        bool kept = false;
        try
        {
            lock (_gate)
            {
                if (_disposed) return;
                _watchedRoot = root;
            }
            watcher.EnableRaisingEvents = !_isPaused;
            lock (_gate)
            {
                if (_disposed) return;
                DisposeWatcherLocked();
                _watchedRoot = root;
                _watcher = watcher;
                kept = true;
                if (watcher.EnableRaisingEvents == _isPaused) watcher.EnableRaisingEvents = !_isPaused;
            }
        }
        finally
        {
            if (!kept) watcher.Dispose();
        }
    }

    /// <summary>
    /// Marks <paramref name="filePath"/> as just saved by the human user so the resulting OS file event
    /// within the next ~1.5s is suppressed and not misreported as an external modification.
    /// </summary>
    public void NotifyInternalHumanSave(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        string normalized = Path.GetFullPath(filePath);
        _suppressedUntil[normalized] = DateTimeOffset.UtcNow + _selfSaveWindow;
    }

    /// <summary>
    /// Classifies a workspace path: returns (ShouldIgnore, IsTrackedGitStateFile).
    /// </summary>
    public static (bool ShouldIgnore, bool IsGitStateFile) ClassifyPath(string rootPath, string fullPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath) || string.IsNullOrWhiteSpace(fullPath))
        {
            return (true, false);
        }

        string relative;
        try
        {
            relative = Path.GetRelativePath(rootPath, fullPath).Replace('\\', '/');
        }
        catch
        {
            return (true, false);
        }

        if (relative.StartsWith("..", StringComparison.Ordinal))
        {
            return (true, false);
        }

        string[] segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return (true, false);
        }

        foreach (string seg in segments)
        {
            if (IgnoredDirectories.Contains(seg))
            {
                return (true, false);
            }
        }

        if (string.Equals(segments[0], ".git", StringComparison.OrdinalIgnoreCase))
        {
            bool isTrackedGitState =
                (segments.Length == 2 && (string.Equals(segments[1], "HEAD", StringComparison.OrdinalIgnoreCase) ||
                                          string.Equals(segments[1], "index", StringComparison.OrdinalIgnoreCase))) ||
                (segments.Length >= 2 && string.Equals(segments[1], "refs", StringComparison.OrdinalIgnoreCase));

            return (!isTrackedGitState, isTrackedGitState);
        }

        return (false, false);
    }

    private bool IsSuppressedSelfSave(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return false;
        string normalized = Path.GetFullPath(fullPath);
        if (_suppressedUntil.TryGetValue(normalized, out var until))
        {
            if (DateTimeOffset.UtcNow <= until)
            {
                return true;
            }

            _suppressedUntil.TryRemove(normalized, out _);
        }

        return false;
    }

    private void OnWatcherChanged(object sender, FileSystemEventArgs e) => RecordEvent(e.FullPath, kind: 0);
    private void OnWatcherCreated(object sender, FileSystemEventArgs e) => RecordEvent(e.FullPath, kind: 1);
    private void OnWatcherDeleted(object sender, FileSystemEventArgs e) => RecordEvent(e.FullPath, kind: 2);

    private void OnWatcherError(object sender, ErrorEventArgs e) => NoticesLost?.Invoke(this, EventArgs.Empty);

    private void OnWatcherRenamed(object sender, RenamedEventArgs e)
    {
        if (_disposed || string.IsNullOrWhiteSpace(_watchedRoot)) return;
        var (ignoreNew, isGitNew) = ClassifyPath(_watchedRoot, e.FullPath);
        var (ignoreOld, isGitOld) = ClassifyPath(_watchedRoot, e.OldFullPath);

        if (ignoreNew && ignoreOld && !isGitNew && !isGitOld) return;

        lock (_gate)
        {
            if (_disposed) return;
            if (isGitNew || isGitOld)
            {
                _pendingGitStateChanged = true;
            }
            else if (!IsSuppressedSelfSave(e.FullPath))
            {
                _pendingRenamed.Add(new RenamedPathPair(Path.GetFullPath(e.OldFullPath), Path.GetFullPath(e.FullPath)));
            }

            ScheduleDebounceLocked();
        }
    }

    private void RecordEvent(string fullPath, int kind)
    {
        if (_disposed || string.IsNullOrWhiteSpace(_watchedRoot)) return;
        var (shouldIgnore, isGitState) = ClassifyPath(_watchedRoot, fullPath);
        if (shouldIgnore) return;

        if (!isGitState && IsSuppressedSelfSave(fullPath))
        {
            return;
        }

        string normalized = Path.GetFullPath(fullPath);
        lock (_gate)
        {
            if (_disposed) return;
            if (isGitState)
            {
                _pendingGitStateChanged = true;
            }
            else
            {
                switch (kind)
                {
                    case 0: _pendingChanged.Add(normalized); break;
                    case 1: _pendingCreated.Add(normalized); break;
                    case 2: _pendingDeleted.Add(normalized); break;
                }
            }

            ScheduleDebounceLocked();
        }
    }

    /// <summary>S6.61: changes that never stop are told after this time too.</summary>
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(2);
    private long _waitingSince;

    private void ScheduleDebounceLocked()
    {
        long now = Environment.TickCount64;
        if (_waitingSince == 0) _waitingSince = now;
        else if (_debounceTimer is not null && now - _waitingSince > (LongestWait > _debounceInterval ? LongestWait : _debounceInterval).TotalMilliseconds) return;
        if (_debounceTimer is null)
        {
            _debounceTimer = new Timer(OnDebounceElapsed, null, _debounceInterval, Timeout.InfiniteTimeSpan);
        }
        else
        {
            _debounceTimer.Change(_debounceInterval, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnDebounceElapsed(object? state)
    {
        WorkspaceFileBatchEvent? batch = null;
        lock (_gate)
        {
            if (_disposed) return;

            if (_pendingChanged.Count == 0 &&
                _pendingCreated.Count == 0 &&
                _pendingDeleted.Count == 0 &&
                _pendingRenamed.Count == 0 &&
                !_pendingGitStateChanged)
            {
                return;
            }

            batch = new WorkspaceFileBatchEvent(
                ChangedPaths: _pendingChanged.ToList(),
                CreatedPaths: _pendingCreated.ToList(),
                DeletedPaths: _pendingDeleted.ToList(),
                RenamedPairs: _pendingRenamed.ToList(),
                HasGitStateChanged: _pendingGitStateChanged);

            ClearPendingLocked();
        }

        if (batch is not null)
        {
            ChangesDetected?.Invoke(this, batch);
        }
    }

    private void ClearPendingLocked()
    {
        _pendingChanged.Clear();
        _pendingCreated.Clear();
        _pendingDeleted.Clear();
        _pendingRenamed.Clear();
        _pendingGitStateChanged = false;
        _waitingSince = 0;
    }

    private void DisposeWatcherLocked()
    {
        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Changed -= OnWatcherChanged;
            _watcher.Created -= OnWatcherCreated;
            _watcher.Deleted -= OnWatcherDeleted;
            _watcher.Renamed -= OnWatcherRenamed;
            _watcher.Error -= OnWatcherError;
            _watcher.Dispose();
            _watcher = null;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _debounceTimer?.Dispose();
            _debounceTimer = null;
            DisposeWatcherLocked();
            ClearPendingLocked();
        }
    }
}
