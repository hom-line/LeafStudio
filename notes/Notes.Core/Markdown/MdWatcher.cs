namespace DuplexScanPDF.Notes.Markdown;

/// <summary>LN1 M7 A: watches the notes folders for notes changed by other programs. Changes are gathered until
/// <see cref="Quiet"/> passes with no new change, then <see cref="Changed"/> runs once on a pool thread (never on the
/// UI thread). When Windows reports that it dropped events (buffer overflow) the call says a full rescan is needed.
/// The index rescan itself is incremental: only files whose size or time changed are read again.</summary>
public sealed class MdWatcher : IDisposable
{
    public static readonly TimeSpan DefaultQuiet = TimeSpan.FromSeconds(1);
    private static readonly HashSet<string> Watched = new([".md", ".tnote", ".tncanvas", ".canvas", ".txt", ".tnpack"], StringComparer.OrdinalIgnoreCase);
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly Action<bool> _changed;
    private readonly Timer _timer;
    private readonly object _gate = new();
    private bool _pending, _overflow, _disposed;

    public TimeSpan Quiet { get; }
    /// <summary>How many change batches were reported (tests).</summary>
    public int Reports { get; private set; }

    /// <param name="changed">Called with true when events were lost and the whole index should be read again.</param>
    public MdWatcher(IEnumerable<string> roots, Action<bool> changed, TimeSpan? quiet = null)
    {
        _changed = changed;
        Quiet = quiet ?? DefaultQuiet;
        _timer = new Timer(_ => Fire(), null, Timeout.Infinite, Timeout.Infinite);
        foreach (string root in roots.Where(r => !string.IsNullOrWhiteSpace(r) && Path.IsPathFullyQualified(r) && Directory.Exists(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var w = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    InternalBufferSize = 64 * 1024,
                };
                w.Changed += OnEvent; w.Created += OnEvent; w.Deleted += OnEvent; w.Renamed += OnEvent;
                w.Error += (_, _) => { lock (_gate) _overflow = true; Kick(); };
                w.EnableRaisingEvents = true;
                _watchers.Add(w);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException) { }
        }
    }

    public int WatchedRoots => _watchers.Count;

    private void OnEvent(object sender, FileSystemEventArgs e)
    {
        string name = e.Name ?? "";
        bool relevant = Watched.Contains(Path.GetExtension(name)) || e is RenamedEventArgs r && Watched.Contains(Path.GetExtension(r.OldName ?? "")) ||
                        e.ChangeType is WatcherChangeTypes.Deleted or WatcherChangeTypes.Renamed && Path.GetExtension(name).Length == 0;
        if (!relevant || Path.GetFileName(name).StartsWith('.')) return;   // our own temp files start with '.'
        Kick();
    }

    private void Kick()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _pending = true;
            _timer.Change(Quiet, Timeout.InfiniteTimeSpan);
        }
    }

    private void Fire()
    {
        bool overflow;
        lock (_gate)
        {
            if (_disposed || !_pending) return;
            _pending = false;
            overflow = _overflow;
            _overflow = false;
            Reports++;
        }
        try { _changed(overflow); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or OperationCanceledException) { }
    }

    /// <summary>Test hook: behave as if Windows reported lost events.</summary>
    internal void SimulateOverflow() { lock (_gate) _overflow = true; Kick(); }

    public void Dispose()
    {
        lock (_gate) { if (_disposed) return; _disposed = true; }
        foreach (var w in _watchers) { w.EnableRaisingEvents = false; w.Dispose(); }
        _timer.Dispose();
    }
}
