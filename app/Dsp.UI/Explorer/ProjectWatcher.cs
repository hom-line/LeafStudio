namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>One change in a project folder: "created", "deleted", "changed" (a file's size or time) or "renamed"
/// (<see cref="From"/>: the old path). A folder that comes or goes brings what is in it: one change each.</summary>
public sealed record ProjectChange(string Kind, string Path, bool Folder, string? From = null);

/// <summary>How a <see cref="ProjectWatcher"/> waits (tests make it quicker).</summary>
public sealed record ProjectWatchOptions
{
    /// <summary>Changes that come close together are told at once, this long after the last one (W3 A: 0.3 s).</summary>
    public TimeSpan Quiet { get; init; } = TimeSpan.FromMilliseconds(300);
    /// <summary>A folder that cannot be watched is looked at again this often (W3 A: 60 s).</summary>
    public TimeSpan Poll { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>False: never Windows' watching, only looking again (tests: a network drive).</summary>
    public bool Live { get; init; } = true;
}

/// <summary>VW0a (W3 A): watches every folder of a project, the subfolders too, so that what is changed outside Leaf
/// Studio can be followed. Windows tells what changed; when it says it lost track (too much at once), or a folder
/// cannot be watched (some network drives), the folder is looked through again and compared. Everything runs off the
/// UI thread; <see cref="Changed"/> comes on a pool thread. It only reads: nothing is written in the folders. Links are
/// not followed. A file that is only online (OneDrive) is known by its name: its size and time are not read, so that
/// looking does not make Windows download it.</summary>
public sealed class ProjectWatcher : IDisposable
{
    private sealed record Entry(long Length, long WriteTicks, bool Folder);

    private sealed class Root(string path)
    {
        public readonly string Path = path;
        public readonly Dictionary<string, Entry> Known = new(StringComparer.OrdinalIgnoreCase);
        public FileSystemWatcher? Watcher;
        public bool Lost;
    }

    private const FileAttributes OnlineOnly = FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;          // RECALL_ON_OPEN, RECALL_ON_DATA_ACCESS

    private readonly ProjectWatchOptions _o;
    private readonly List<Root> _roots;
    private readonly List<(WatcherChangeTypes Kind, string Path, string? From, Root Root)> _waiting = [];
    private readonly object _gate = new();
    private readonly Timer _quiet, _poll;
    private bool _telling, _disposed;

    public ProjectWatcher(IEnumerable<string> roots, ProjectWatchOptions? options = null)
    {
        _o = options ?? new ProjectWatchOptions();
        _roots = roots.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => Path.GetFullPath(r).TrimEnd('\\'))
            .Distinct(StringComparer.OrdinalIgnoreCase).Select(r => new Root(r)).ToList();
        _quiet = new Timer(_ => Tell(), null, Timeout.Infinite, Timeout.Infinite);
        _poll = new Timer(_ => LookAgain(), null, Timeout.Infinite, Timeout.Infinite);
        Ready = Task.Run(Start);
    }

    /// <summary>What changed, a few at a time (pool thread).</summary>
    public event Action<IReadOnlyList<ProjectChange>>? Changed;

    /// <summary>Done when every folder was looked through once and is watched (or looked at again from time to time).</summary>
    public Task Ready { get; }

    public IReadOnlyList<string> Roots => _roots.Select(r => r.Path).ToList();

    /// <summary>The folders Windows watches; the others are looked at again every <see cref="ProjectWatchOptions.Poll"/>.</summary>
    public IReadOnlyList<string> LiveRoots { get { lock (_gate) return _roots.Where(r => r.Watcher is not null).Select(r => r.Path).ToList(); } }
    public IReadOnlyList<string> PolledRoots { get { lock (_gate) return _roots.Where(r => r.Watcher is null).Select(r => r.Path).ToList(); } }

    /// <summary>How many files and folders are known (tests).</summary>
    public int KnownCount { get { lock (_gate) return _roots.Sum(r => r.Known.Count); } }

    /// <summary>How many times a folder was looked through again after Windows lost track, or because it is not watched.</summary>
    public int LookedAgain { get; private set; }

    private void Start()
    {
        foreach (var root in _roots)
        {
            var known = Scan(root.Path);
            FileSystemWatcher? w = _o.Live ? Watch(root) : null;
            lock (_gate)
            {
                if (_disposed)
                {
                    w?.Dispose();
                    return;
                }
                foreach (var (k, v) in known) root.Known[k] = v;
                root.Watcher = w;
            }
        }
        lock (_gate)
            if (!_disposed && _roots.Any(r => r.Watcher is null)) _poll.Change(_o.Poll, _o.Poll);
    }

    private FileSystemWatcher? Watch(Root root)
    {
        try
        {
            var w = new FileSystemWatcher(root.Path)
            {
                IncludeSubdirectories = true,
                InternalBufferSize = 64 * 1024,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite,
            };
            w.Created += (_, e) => Heard(WatcherChangeTypes.Created, e.FullPath, null, root);
            w.Deleted += (_, e) => Heard(WatcherChangeTypes.Deleted, e.FullPath, null, root);
            w.Changed += (_, e) => Heard(WatcherChangeTypes.Changed, e.FullPath, null, root);
            w.Renamed += (_, e) => Heard(WatcherChangeTypes.Renamed, e.FullPath, e.OldFullPath, root);
            w.Error += (_, _) => Lose(root);
            w.EnableRaisingEvents = true;
            return w;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException or FileNotFoundException)
        {
            return null;
        }
    }

    private void Heard(WatcherChangeTypes kind, string path, string? from, Root root)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _waiting.Add((kind, path, from, root));
            _quiet.Change(_o.Quiet, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Windows lost track (its buffer was full): the folder is looked through again at the next quiet moment.</summary>
    private void Lose(Root root)
    {
        lock (_gate)
        {
            if (_disposed) return;
            root.Lost = true;
            _quiet.Change(_o.Quiet, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Tests: as if Windows had lost track of <paramref name="root"/>.</summary>
    internal void LoseForTest(string root) => Lose(_roots.First(r => string.Equals(r.Path, Path.GetFullPath(root).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)));

    /// <summary>Tests: looks at the folders that are not watched now, instead of waiting for the timer.</summary>
    internal void PollForTest() => LookAgain();

    private void LookAgain()
    {
        List<Root> polled;
        lock (_gate)
        {
            if (_disposed) return;
            polled = _roots.Where(r => r.Watcher is null).ToList();
            foreach (var r in polled) r.Lost = true;
        }
        if (polled.Count > 0) Tell();
    }

    /// <summary>On a pool thread: what was heard, put together and told at once.</summary>
    private void Tell()
    {
        List<(WatcherChangeTypes Kind, string Path, string? From, Root Root)> heard;
        List<Root> lost;
        lock (_gate)
        {
            if (_disposed) return;
            if (_telling)
            {
                _quiet.Change(_o.Quiet, Timeout.InfiniteTimeSpan);          // still telling the last ones: a little later
                return;
            }
            _telling = true;
            heard = [.. _waiting];
            _waiting.Clear();
            lost = _roots.Where(r => r.Lost).ToList();
            foreach (var r in lost) r.Lost = false;
        }
        try
        {
            var changes = new List<ProjectChange>();
            foreach (var root in lost)
            {
                changes.AddRange(Compare(root, Scan(root.Path)));
                LookedAgain++;
            }
            foreach (var h in heard)
                if (!lost.Contains(h.Root)) changes.AddRange(Follow(h.Root, h.Kind, h.Path, h.From));
            if (changes.Count > 0 && !_disposed) Changed?.Invoke(changes);
        }
        finally
        {
            lock (_gate) _telling = false;
        }
    }

    private List<ProjectChange> Follow(Root root, WatcherChangeTypes kind, string path, string? from)
    {
        var changes = new List<ProjectChange>();
        path = path.TrimEnd('\\');
        switch (kind)
        {
            case WatcherChangeTypes.Created:
            case WatcherChangeTypes.Changed:
                if (Look(path) is not { } now) break;          // gone again: its Deleted follows, or it was never known
                Entry? before;
                lock (_gate) root.Known.TryGetValue(path, out before);
                if (before is null)
                {
                    lock (_gate) root.Known[path] = now;
                    changes.Add(new ProjectChange("created", path, now.Folder));
                    if (now.Folder)          // a folder brought in: Windows tells only the folder
                        foreach (var (k, v) in Scan(path))
                        {
                            bool added;
                            lock (_gate) added = root.Known.TryAdd(k, v);
                            if (added) changes.Add(new ProjectChange("created", k, v.Folder));
                        }
                }
                else if (!now.Folder && !before.Folder && (now.Length != before.Length || now.WriteTicks != before.WriteTicks))
                {
                    lock (_gate) root.Known[path] = now;
                    changes.Add(new ProjectChange("changed", path, false));
                }
                break;
            case WatcherChangeTypes.Deleted:
                lock (_gate)
                    foreach (var (k, v) in Under(root, path).ToList())
                    {
                        root.Known.Remove(k);
                        changes.Add(new ProjectChange("deleted", k, v.Folder));
                    }
                break;
            case WatcherChangeTypes.Renamed:
                string old = from!.TrimEnd('\\');
                lock (_gate)
                {
                    var moved = Under(root, old).ToList();
                    foreach (var (k, _) in moved) root.Known.Remove(k);
                    foreach (var (k, v) in moved)
                    {
                        string to = path + k[old.Length..];
                        root.Known[to] = v;
                        changes.Add(new ProjectChange("renamed", to, v.Folder, k));
                    }
                    if (moved.Count > 0) break;
                }
                // not known under the old name (made and renamed at once): as made
                changes.AddRange(Follow(root, WatcherChangeTypes.Created, path, null));
                break;
        }
        return changes;
    }

    /// <summary>The item at <paramref name="path"/> and everything in it, as known. Under the lock.</summary>
    private static IEnumerable<KeyValuePair<string, Entry>> Under(Root root, string path)
    {
        string inside = path + "\\";
        return root.Known.Where(p => string.Equals(p.Key, path, StringComparison.OrdinalIgnoreCase) || p.Key.StartsWith(inside, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.Key.Length);
    }

    /// <summary>What changed since the folder was last known; it is known as it is now afterwards.</summary>
    private List<ProjectChange> Compare(Root root, Dictionary<string, Entry> now)
    {
        var changes = new List<ProjectChange>();
        lock (_gate)
        {
            foreach (var (k, v) in root.Known)
                if (!now.ContainsKey(k)) changes.Add(new ProjectChange("deleted", k, v.Folder));
            foreach (var (k, v) in now)
                if (!root.Known.TryGetValue(k, out var before)) changes.Add(new ProjectChange("created", k, v.Folder));
                else if (!v.Folder && !before.Folder && (v.Length != before.Length || v.WriteTicks != before.WriteTicks)) changes.Add(new ProjectChange("changed", k, false));
            root.Known.Clear();
            foreach (var (k, v) in now) root.Known[k] = v;
        }
        return changes;
    }

    private static Entry? Look(string path)
    {
        try
        {
            FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            if (!info.Exists) return null;
            return Of(info);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    private static Entry Of(FileSystemInfo info)
    {
        bool folder = (info.Attributes & FileAttributes.Directory) != 0;
        if (folder || (info.Attributes & OnlineOnly) != 0) return new Entry(0, 0, folder);
        return new Entry(((FileInfo)info).Length, info.LastWriteTimeUtc.Ticks, false);
    }

    /// <summary>Everything in <paramref name="folder"/> (not the folder itself). Links are listed, not followed; what cannot be read is left out.</summary>
    private static Dictionary<string, Entry> Scan(string folder)
    {
        var known = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        var todo = new Stack<string>();
        todo.Push(folder);
        var options = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = false, AttributesToSkip = 0 };
        while (todo.Count > 0)
        {
            string at = todo.Pop();
            try
            {
                foreach (var info in new DirectoryInfo(at).EnumerateFileSystemInfos("*", options))
                {
                    var entry = Of(info);
                    string path = info.FullName.TrimEnd('\\');
                    known[path] = entry;
                    if (entry.Folder && (info.Attributes & FileAttributes.ReparsePoint) == 0) todo.Push(path);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return known;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _waiting.Clear();
        }
        _quiet.Dispose();
        _poll.Dispose();
        foreach (var r in _roots)
        {
            FileSystemWatcher? w;
            lock (_gate)
            {
                w = r.Watcher;
                r.Watcher = null;
            }
            if (w is null) continue;
            w.EnableRaisingEvents = false;
            w.Dispose();
        }
    }
}

/// <summary>VW0a (W3 A): one <see cref="ProjectWatcher"/> per project, for as long as one of its views (its 檔案 tab, from VW1
/// its 畫布) is open: the second view shares it, and it stops when the last one closes.</summary>
public sealed class ProjectWatchers : IDisposable
{
    private sealed class Held(ProjectWatcher watcher, IReadOnlyList<string> roots)
    {
        public readonly ProjectWatcher Watcher = watcher;
        public readonly IReadOnlyList<string> Roots = roots;
        public int Views;
    }

    private readonly ProjectWatchOptions? _o;
    private readonly Dictionary<Guid, Held> _held = [];
    private readonly object _gate = new();

    public ProjectWatchers(ProjectWatchOptions? options = null) => _o = options;

    /// <summary>What changed in a project's folders (pool thread).</summary>
    public event Action<Guid, IReadOnlyList<ProjectChange>>? Changed;

    /// <summary>A view of <paramref name="project"/> opened; dispose the result when it closes. Other folders than the
    /// watcher has: it starts again with these.</summary>
    public IDisposable Open(Guid project, IReadOnlyList<string> roots)
    {
        var list = roots.Select(r => Path.GetFullPath(r).TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(r => r, StringComparer.OrdinalIgnoreCase).ToList();
        ProjectWatcher? old = null;
        lock (_gate)
        {
            if (_held.TryGetValue(project, out var h) && !h.Roots.SequenceEqual(list, StringComparer.OrdinalIgnoreCase))
            {
                old = h.Watcher;
                _held[project] = h = new Held(Make(project, list), list) { Views = h.Views };
            }
            else if (h is null) _held[project] = h = new Held(Make(project, list), list);
            h.Views++;
        }
        old?.Dispose();
        return new Closer(this, project);
    }

    private ProjectWatcher Make(Guid project, IReadOnlyList<string> roots)
    {
        var w = new ProjectWatcher(roots, _o);
        w.Changed += c => Changed?.Invoke(project, c);
        return w;
    }

    /// <summary>The watcher of <paramref name="project"/> while one of its views is open (null: none).</summary>
    public ProjectWatcher? Of(Guid project)
    {
        lock (_gate) return _held.TryGetValue(project, out var h) ? h.Watcher : null;
    }

    public int Count { get { lock (_gate) return _held.Count; } }

    private void Close(Guid project)
    {
        ProjectWatcher? done = null;
        lock (_gate)
        {
            if (!_held.TryGetValue(project, out var h)) return;
            if (--h.Views > 0) return;
            _held.Remove(project);
            done = h.Watcher;
        }
        done.Dispose();
    }

    private sealed class Closer(ProjectWatchers owner, Guid project) : IDisposable
    {
        private int _closed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 0) owner.Close(project);
        }
    }

    public void Dispose()
    {
        List<ProjectWatcher> all;
        lock (_gate)
        {
            all = _held.Values.Select(h => h.Watcher).ToList();
            _held.Clear();
        }
        foreach (var w in all) w.Dispose();
    }
}
