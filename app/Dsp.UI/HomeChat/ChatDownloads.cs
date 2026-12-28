namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>One download: where from (shown without its query string), where to, how far, and how it ended.</summary>
public sealed class ChatDownload
{
    public required int Id { get; init; }
    public required Uri Url { get; init; }
    public required string Path { get; init; }
    public long Done { get; internal set; }
    public long? Total { get; internal set; }
    /// <summary>"running", "done", "failed", "cancelled"; a model of the list (S6.65) also "verifying" and "paused".</summary>
    public string State { get; internal set; } = "running";
    /// <summary>A key of the words of what went wrong (chat.web.*, chat.download.*).</summary>
    public string? Problem { get; internal set; }
    /// <summary>S6.65: what goes into those words (how many GB are missing).</summary>
    public string Detail { get; internal set; } = "";
    /// <summary>S6.65: one of Leaf's models: can be stopped and gone on with; <see cref="Checked"/>: how much of it was read again.</summary>
    public CatalogModel? Model { get; init; }
    public long Checked { get; internal set; }
    public bool Active => State is "running" or "verifying";
    public string? Sha256 { get; internal set; }
    /// <summary>Bytes a second, over the last few seconds.</summary>
    public double Speed { get; internal set; }
    internal CancellationTokenSource Stop { get; } = new();
    public string Name => System.IO.Path.GetFileName(Path);
}

/// <summary>S6.48 (N4 A): the downloader. A file the person chose a place for is written to "name.part" and renamed when it is all there
/// (and, when a SHA-256 is known, it matches); at most <see cref="MaxRunning"/> at a time, each at most <see cref="MaxBytes"/>, never when
/// the disk would be full; marked "from the internet" (Zone.Identifier); Leaf Studio never runs what it downloaded.</summary>
public sealed partial class ChatDownloads(Func<WebAccess> web)
{
    public const int MaxRunning = 3, MaxKept = 50;
    public const long MaxBytes = 20L << 30, Spare = 256L << 20;

    private readonly List<ChatDownload> _all = [];
    private int _next;

    /// <summary>Something changed (from any thread).</summary>
    public event Action? Changed;

    public IReadOnlyList<ChatDownload> All { get { lock (_all) return [.. _all]; } }

    public int Running { get { lock (_all) return _all.Count(d => d.Active); } }

    /// <summary>Starts one; null when it started, else the key of why not. <paramref name="sha256"/>: what it must hash to (Hugging Face).</summary>
    public string? Start(Uri url, string path, string? sha256 = null, Func<Uri, bool>? hostOk = null)
    {
        if (WebAccess.Check(url.AbsoluteUri) is null) return "chat.web.badurl";
        string? problem = Target(path);
        if (problem is null) path = System.IO.Path.GetFullPath(path);
        if (problem is not null) return problem;
        ChatDownload d;
        lock (_all)
        {
            if (_all.Count(x => x.Active) >= MaxRunning) return "chat.download.busy";
            if (_all.Any(x => x.Active && string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase))) return "chat.download.same";
            d = new ChatDownload { Id = ++_next, Url = url, Path = path };
            _all.Insert(0, d);
            while (_all.Count > MaxKept && _all.FindLastIndex(x => !x.Active) is var k and >= 0) _all.RemoveAt(k);
        }
        Changed?.Invoke();
        _ = Task.Run(() => Run(d, sha256, hostOk));
        return null;
    }

    /// <summary>Why a place cannot be written to: a full path in a folder that is there, not a link, not a folder; an older "name.part" of
    /// ours is replaced.</summary>
    public static string? Target(string path)
    {
        try
        {
            // agy648 #1: a drive's own folder only (no network share by either slash, no device path, no stream, no reserved name)
            if (!System.IO.Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)
                || path.StartsWith(@"\/", StringComparison.Ordinal) || path.StartsWith(@"/\", StringComparison.Ordinal)) return "chat.download.place";
            path = System.IO.Path.GetFullPath(path);
            if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' || path.IndexOf(':', 2) >= 0) return "chat.download.place";
            string stem = System.IO.Path.GetFileNameWithoutExtension(path).TrimEnd(' ', '.').ToUpperInvariant();
            if (stem.Length == 0 || stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && char.IsAsciiDigit(stem[3])))
                return "chat.download.place";
            var info = new FileInfo(path);
            if (info.Directory is not { Exists: true }) return "chat.download.place";
            if (Directory.Exists(path)) return "chat.download.place";
            if (info.Exists && (info.LinkTarget is not null || (info.Attributes & FileAttributes.ReparsePoint) != 0)) return "chat.download.place";
            var part = new FileInfo(path + ".part");
            if (part.Exists && (part.LinkTarget is not null || (part.Attributes & FileAttributes.ReparsePoint) != 0)) return "chat.download.place";
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return "chat.download.place"; }
    }

    public void Cancel(int id)
    {
        ChatDownload? d;
        lock (_all) d = _all.FirstOrDefault(x => x.Id == id);
        // agy648 #4: the source of 取消 is never disposed (nothing to free), so a late 取消 cannot throw
        if (d is { Active: true }) d.Stop.Cancel();
    }

    /// <summary>Takes the finished ones off the list (the files stay).</summary>
    public void Clear()
    {
        lock (_all) _all.RemoveAll(d => !d.Active);
        Changed?.Invoke();
    }

    private async Task Run(ChatDownload d, string? sha256, Func<Uri, bool>? hostOk)
    {
        string part = d.Path + ".part";
        var speed = new Queue<(DateTime At, long Done)>();
        DateTime told = DateTime.MinValue;
        long checkedAt = 0;
        bool full = false;
        string state = "failed";
        string? problem = null;
        try
        {
            if (File.Exists(part)) File.Delete(part);
            using var access = web();
            var (bytes, hash) = await access.Download(d.Url, part, MaxBytes, total =>
            {
                d.Total = total;
                // the disk must hold it, with some room to spare
                return Free(d.Path) is { } free && (total ?? 0) + Spare > free ? "chat.download.disk" : null;
            }, new Reporter(p =>
            {
                d.Done = p.Done;
                // agy648 #7: the disk is looked at again every 16 MB (no size given, or other downloads filling it)
                if (p.Done - checkedAt >= 16L << 20)
                {
                    checkedAt = p.Done;
                    if (Free(d.Path) is { } free && free < Spare) { full = true; d.Stop.Cancel(); }
                }
                d.Total = p.Total ?? d.Total;
                var now = DateTime.UtcNow;
                speed.Enqueue((now, p.Done));
                while (speed.Count > 1 && (now - speed.Peek().At).TotalSeconds > 3) speed.Dequeue();
                var first = speed.Peek();
                double secs = (now - first.At).TotalSeconds;
                d.Speed = secs > 0.2 ? (p.Done - first.Done) / secs : d.Speed;
                if ((now - told).TotalMilliseconds < 250) return;
                told = now;
                Changed?.Invoke();
            }), hostOk, d.Stop.Token).ConfigureAwait(false);
            d.Done = bytes;
            if (sha256 is { Length: > 0 } want && !string.Equals(want, hash, StringComparison.OrdinalIgnoreCase)) throw new WebProblem("chat.download.hash");
            if (Target(d.Path) is { } changed) throw new WebProblem(changed);
            File.Move(part, d.Path, overwrite: true);
            d.Sha256 = hash;
            MarkFromInternet(d.Path, d.Url);
            state = "done";
        }
        catch (OperationCanceledException) when (full) { problem = "chat.download.disk"; }
        catch (OperationCanceledException) when (d.Stop.IsCancellationRequested) { state = "cancelled"; }
        catch (WebProblem p) { problem = p.Key; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { problem = "chat.download.write"; }
        // agy648 #4: anything else still ends it (it never stays 下載中)
        catch (Exception e) when (e is not OutOfMemoryException) { problem = "chat.web.failed"; }
        finally
        {
            if (state != "done")
                try { File.Delete(part); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            lock (_all) (d.State, d.Problem) = (state, problem);
            Changed?.Invoke();
        }
    }

    /// <summary>The free space of the disk of <paramref name="path"/>; null when it cannot be read.</summary>
    private static long? Free(string path)
    {
        try { return new DriveInfo(System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(path))!).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Windows' "this came from the internet" mark (Zone.Identifier, zone 3), with where from (no query string).</summary>
    public static void MarkFromInternet(string path, Uri from)
    {
        try { File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=" + WebAccess.Shown(from) + "\r\n"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException) { }
    }

    /// <summary>Progress reported on the thread that reads (Progress&lt;T&gt; would post to the window's thread).</summary>
    private sealed class Reporter(Action<(long Done, long? Total)> report) : IProgress<(long Done, long? Total)>
    {
        public void Report((long Done, long? Total) value) => report(value);
    }
}
