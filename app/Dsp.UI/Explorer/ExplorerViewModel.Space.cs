namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>V1.0.0 X4 (spec _handoff/V100_X3X4_SPEC_zh_TW.md, the user 2026-12-29 「全部 A」): how full each drive of 本機 is.
/// Read away from the screen (X4-4 A): a CD drive or an empty card reader can take long to answer, and the screen never waits
/// for one. A drive that does not answer has no bar. Only sizes are read; nothing is written.</summary>
public sealed partial class ExplorerViewModel
{
    /// <summary>Below this share free, the bar has the warning colour (X4-3 A).</summary>
    public const double SpaceLowShare = 0.10;

    /// <summary>How long a drive may take to answer before it is shown with no bar.</summary>
    internal TimeSpan SpaceWait { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>A drive is read again at most this often.</summary>
    internal static readonly TimeSpan SpaceAgain = TimeSpan.FromSeconds(15);

    /// <summary>Total and free bytes of a drive (null: it did not answer). Tests put their own here.</summary>
    internal Func<string, (long Total, long Free)?> ReadSpace { get; set; } = ReadDriveSpace;

    private readonly object _spaceLock = new();
    private readonly Dictionary<string, (long Total, long Free)?> _space = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _spaceRead = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<(long Total, long Free)?>> _spaceReading = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What is known of the drive now (null: nothing yet, or it did not answer).</summary>
    public (long Total, long Free)? SpaceOf(string root)
    {
        lock (_spaceLock) return _space.TryGetValue(root, out var s) ? s : null;
    }

    /// <summary>The drive's sizes, read on a worker thread; what was read less than <see cref="SpaceAgain"/> ago is used as it
    /// is. Called on the screen's thread.</summary>
    public Task<(long Total, long Free)?> SpaceRead(string root)
    {
        lock (_spaceLock)
        {
            if (_spaceReading.TryGetValue(root, out var reading)) return reading;
            if (_spaceRead.TryGetValue(root, out var at) && DateTime.UtcNow - at < SpaceAgain)
                return Task.FromResult(_space.TryGetValue(root, out var known) ? known : null);
            var reader = ReadSpace;
            var task = Wait(root, Task.Run(() => reader(root)));
            if (!task.IsCompleted) _spaceReading[root] = task;
            return task;
        }
    }

    private async Task<(long Total, long Free)?> Wait(string root, Task<(long Total, long Free)?> read)
    {
        (long Total, long Free)? got;
        try { got = await read.WaitAsync(SpaceWait); }
        catch (TimeoutException) { got = null; }
        catch (IOException) { got = null; }
        catch (UnauthorizedAccessException) { got = null; }
        lock (_spaceLock)
        {
            _space[root] = got;
            _spaceRead[root] = DateTime.UtcNow;
            _spaceReading.Remove(root);
        }
        return got;
    }

    /// <summary>Tests: every read that has started is over.</summary>
    internal Task SpaceReadsForTest
    {
        get { lock (_spaceLock) return Task.WhenAll(_spaceReading.Values.ToList()); }
    }

    private static (long Total, long Free)? ReadDriveSpace(string root)
    {
        try
        {
            var d = new DriveInfo(root);
            return d.IsReady && d.TotalSize > 0 ? (d.TotalSize, d.TotalFreeSpace) : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (ArgumentException) { return null; }
    }
}
