using System.Security.Cryptography;
using System.Text;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Shell.UI.Workspace;
using SkiaSharp;

namespace DuplexScanPDF.Shell.UI.Preview;

/// <summary>One picture to make. <see cref="Side"/>: <see cref="PreviewService.Thumb"/> or <see cref="PreviewService.Pane"/>.
/// <see cref="Project"/> (B1 A): set only for a file in a project folder or a reference of a project; then the picture is also
/// kept on disk, in that project's folder of the cache. <see cref="Identity"/>: the file's Leaf ID (null: its full path), so a
/// renamed file keeps its picture.</summary>
public sealed record PreviewAsk(string FullPath, long Length, DateTime ModifiedUtc, int Side, string? Project = null, string? Identity = null);

/// <summary>VW0b (spec _handoff/VW0B_PREVIEW_DRAG_SPEC_zh_TW.md 2, W9 A, B1-B3 A): the pictures of the 檔案總管 (and, from
/// VW1, of the 專案畫布), made in the background and kept. Pictures are made small while they are read (<see cref="PreviewDecode"/>);
/// a PDF's first page comes from the engine, one at a time; videos and Office files from the 縮圖幫手 (local disks only, never a
/// file that is only online). At most 2 are made at once, each after the person has stopped for 0.15 s. Kept in memory
/// (256 MB, least recently used out first) and, for project files, on disk (512 MB, the same; 30 days unused: deleted). The key
/// is the file's identity with its size and modified time, so a changed file is made again. The cache holds small pictures
/// only, never a file's content. Text previews are not made here (the 檔案總管 reads them as before).</summary>
public sealed class PreviewService : IDisposable
{
    public const int Thumb = 256, Pane = 512, Parallel = 2;
    public const long MemoryLimit = 256L << 20, DiskLimit = 512L << 20;
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(0.15), Unused = TimeSpan.FromDays(30);

    /// <summary>B5 A: the extensions the 縮圖幫手 is asked about.</summary>
    public static readonly IReadOnlySet<string> WindowsTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".m4v", ".avi", ".mkv", ".wmv", ".webm", ".docx", ".xlsx", ".pptx", ".doc", ".xls", ".ppt",
    };

    public static readonly IReadOnlySet<string> PictureTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".jfif", ".gif", ".bmp", ".webp", ".tif", ".tiff",
    };

    private readonly string? _disk;
    private readonly Func<IPdfEngine?> _engine;
    private readonly Func<AlgoHost?> _algo;
    private readonly IThumbsHelper? _thumbs;
    private readonly TimeProvider _clock;
    private readonly Func<string, bool> _local;
    private readonly SemaphoreSlim _work = new(Parallel, Parallel), _pdf = new(1, 1);
    private readonly object _gate = new();
    private readonly LinkedList<(string Key, RawPixels Picture)> _order = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, RawPixels Picture)>> _memory = new(StringComparer.Ordinal);
    private readonly long _memoryLimit, _diskLimit;
    private long _memoryBytes;
    private long _diskBytes = -1;
    private int _running, _mostAtOnce, _made;
    private bool _disposed;

    /// <param name="disk"><c>%LOCALAPPDATA%\Leaf Studio\cache\preview</c> (the test kit's own folder in tests; null: memory only).</param>
    /// <param name="local">B4 A: whether a file may go to the 縮圖幫手 (null: <see cref="OnLocalDisk"/>).</param>
    /// <param name="memoryLimit">Tests only: a smaller limit.</param>
    public PreviewService(string? disk, Func<IPdfEngine?> engine, Func<AlgoHost?> algo, IThumbsHelper? thumbs = null, TimeProvider? clock = null,
        Func<string, bool>? local = null, long memoryLimit = MemoryLimit, long diskLimit = DiskLimit)
    {
        _disk = disk;
        _memoryLimit = memoryLimit;
        _diskLimit = diskLimit;
        _engine = engine;
        _algo = algo;
        _thumbs = thumbs;
        _clock = clock ?? TimeProvider.System;
        _local = local ?? OnLocalDisk;
        if (_disk is not null) _ = Task.Run(TrimUnused);
    }

    /// <summary>What kind of picture a file can have: "picture", "pdf", "windows" (the 縮圖幫手) or null (its icon only).</summary>
    public static string? KindOf(string path)
    {
        string ext = Path.GetExtension(path);
        return PictureTypes.Contains(ext) ? "picture" : ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase) ? "pdf"
            : WindowsTypes.Contains(ext) ? "windows" : null;
    }

    /// <summary>B4 A: on a local disk (fixed or removable) and not a file that is only online (OneDrive and the like).</summary>
    public static bool OnLocalDisk(string path)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            var drive = new DriveInfo(Path.GetPathRoot(path)!);
            if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable)) return false;
            const FileAttributes RecallOnOpen = (FileAttributes)0x40000, RecallOnDataAccess = (FileAttributes)0x400000;
            var a = File.GetAttributes(path);
            return (a & (FileAttributes.Offline | RecallOnOpen | RecallOnDataAccess)) == 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    /// <summary>The picture when it is in memory now (nothing is started).</summary>
    public RawPixels? TryGet(PreviewAsk ask)
    {
        lock (_gate)
        {
            if (_disposed || !_memory.TryGetValue(Key(ask), out var node)) return null;
            _order.Remove(node);
            _order.AddFirst(node);
            return node.Value.Picture;
        }
    }

    /// <summary>The picture, from memory, from disk or made now; null: the file shows its icon. Waits 0.15 s first, so pictures
    /// asked for while the person scrolls or clicks on are cancelled before they start. Off the UI thread inside.</summary>
    public async Task<RawPixels?> Get(PreviewAsk ask, CancellationToken cancel = default)
    {
        if (TryGet(ask) is { } ready) return ready;
        string? kind = KindOf(ask.FullPath);
        if (kind is null || _disposed) return null;
        await Task.Delay(Settle, _clock, cancel).ConfigureAwait(false);
        await _work.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            lock (_gate)
            {
                _running++;
                _mostAtOnce = Math.Max(_mostAtOnce, _running);
            }
            if (TryGet(ask) is { } again) return again;
            var picture = await Task.Run(() => FromDisk(ask) ?? Make(ask, kind, cancel), cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if (picture is not null) Keep(ask, picture);
            return picture;
        }
        finally
        {
            lock (_gate) _running--;
            _work.Release();
        }
    }

    private RawPixels? Make(PreviewAsk ask, string kind, CancellationToken cancel)
    {
        RawPixels? picture;
        switch (kind)
        {
            case "picture":
                picture = Path.GetExtension(ask.FullPath).ToLowerInvariant() is ".tif" or ".tiff"
                    ? PagePixels.FromPicture(ask.FullPath, ask.Side, _algo)
                    : PreviewDecode.Picture(ask.FullPath, ask.Side, cancel);
                break;
            case "pdf":
                _pdf.Wait(cancel);          // the engine does one thing at a time: one PDF picture at a time
                try { picture = PagePixels.FromPage(new PageItem("preview:" + ask.FullPath, "pdf", ask.FullPath), ask.Side, _engine, _algo); }
                finally { _pdf.Release(); }
                break;
            default:
                if (_thumbs is null || !_local(ask.FullPath)) return null;
                picture = _thumbs.Thumb(ask.FullPath, ask.Side, cancel).GetAwaiter().GetResult();
                break;
        }
        if (picture is not null)
        {
            Interlocked.Increment(ref _made);
            ToDisk(ask, picture);
        }
        return picture;
    }

    private void Keep(PreviewAsk ask, RawPixels picture)
    {
        lock (_gate)
        {
            if (_disposed) return;
            string key = Key(ask);
            if (_memory.TryGetValue(key, out var old))
            {
                _order.Remove(old);
                _memoryBytes -= old.Value.Picture.Pixels.Length;
            }
            _memory[key] = _order.AddFirst((key, picture));
            _memoryBytes += picture.Pixels.Length;
            while (_memoryBytes > _memoryLimit && _order.Last is { } last)
            {
                _order.RemoveLast();
                _memory.Remove(last.Value.Key);
                _memoryBytes -= last.Value.Picture.Pixels.Length;
            }
        }
    }

    // ------------------------------------------------------------------ the disk (B1, B2 A)

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];

    private static string IdentityOf(string? identity, string fullPath) => identity is { Length: > 0 } id ? "id:" + id.ToLowerInvariant()
        : "path:" + Path.GetFullPath(fullPath).ToUpperInvariant();

    private static string Key(PreviewAsk ask) => ask.Side + "|" + IdentityOf(ask.Identity, ask.FullPath) + "|" + ask.Length + "|" + ask.ModifiedUtc.Ticks;

    /// <summary>A project's folder of the cache: its ID made safe for a folder name.</summary>
    private string? ProjectFolder(string? project) => _disk is null || project is not { Length: > 0 } p ? null
        : Path.Combine(_disk, new string(p.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').ToArray()) is { Length: > 0 } safe ? safe : Hash(p));

    private string? DiskPath(PreviewAsk ask) => ProjectFolder(ask.Project) is { } folder
        ? Path.Combine(folder, Hash(IdentityOf(ask.Identity, ask.FullPath)) + "-" + Hash(ask.Side + "|" + ask.Length + "|" + ask.ModifiedUtc.Ticks)[..16] + ".png")
        : null;

    private RawPixels? FromDisk(PreviewAsk ask)
    {
        if (DiskPath(ask) is not { } path || !File.Exists(path)) return null;
        try
        {
            using var codec = SKCodec.Create(path);
            if (codec is null) return null;
            var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            var pixels = new byte[info.BytesSize];
            unsafe
            {
                fixed (byte* p = pixels)
                    if (codec.GetPixels(info, (IntPtr)p) != SKCodecResult.Success) return null;
            }
            File.SetLastWriteTimeUtc(path, _clock.GetUtcNow().UtcDateTime);          // used now: kept longest
            return new RawPixels(pixels, info.Width, info.Height);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private void ToDisk(PreviewAsk ask, RawPixels picture)
    {
        if (DiskPath(ask) is not { } path) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var info = new SKImageInfo(picture.Width, picture.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var image = SKImage.FromPixelCopy(info, picture.Pixels);
            using var data = image?.Encode(SKEncodedImageFormat.Png, 100);
            if (data is null) return;
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write)) data.SaveTo(f);
            File.Move(temp, path, true);
            File.SetLastWriteTimeUtc(path, _clock.GetUtcNow().UtcDateTime);
            long total;
            lock (_gate) total = _diskBytes < 0 ? -1 : _diskBytes += data.Size;
            if (total < 0 || total > _diskLimit) TrimDisk();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private List<FileInfo> DiskFiles() => _disk is not null && Directory.Exists(_disk)
        ? new DirectoryInfo(_disk).EnumerateFiles("*.png", SearchOption.AllDirectories).ToList() : [];

    /// <summary>Over 512 MB: the least recently used out until 90% is left.</summary>
    private void TrimDisk()
    {
        var files = DiskFiles();
        long total = files.Sum(f => f.Length);
        if (total > _diskLimit)
            foreach (var f in files.OrderBy(f => f.LastWriteTimeUtc))
            {
                if (total <= _diskLimit * 9 / 10) break;
                if (Delete(f.FullName)) total -= f.Length;
            }
        lock (_gate) _diskBytes = total;
    }

    /// <summary>B2 A: pictures unused for 30 days are deleted (when the service starts).</summary>
    public void TrimUnused()
    {
        var before = _clock.GetUtcNow().UtcDateTime - Unused;
        foreach (var f in DiskFiles()) if (f.LastWriteTimeUtc < before) Delete(f.FullName);
        TrimDisk();
    }

    /// <summary>B2 A: a file deleted in Leaf takes its pictures with it (every size, every version).</summary>
    public void Forget(string? project, string? identity, string fullPath)
    {
        lock (_gate)
        {
            string id = "|" + IdentityOf(identity, fullPath) + "|", path = "|" + IdentityOf(null, fullPath) + "|";
            foreach (var node in _memory.Values.Where(n => n.Value.Key.Contains(id, StringComparison.Ordinal) || n.Value.Key.Contains(path, StringComparison.Ordinal)).ToList())
            {
                _order.Remove(node);
                _memory.Remove(node.Value.Key);
                _memoryBytes -= node.Value.Picture.Pixels.Length;
            }
        }
        if (ProjectFolder(project) is not { } folder || !Directory.Exists(folder)) return;
        foreach (string name in new[] { IdentityOf(identity, fullPath), IdentityOf(null, fullPath) }.Distinct())
            foreach (string f in Directory.EnumerateFiles(folder, Hash(name) + "-*.png")) Delete(f);
        lock (_gate) _diskBytes = -1;
    }

    /// <summary>B2 A: a project that is removed (not archived) takes its pictures with it.</summary>
    public void ForgetProject(string project)
    {
        if (ProjectFolder(project) is { } folder && Directory.Exists(folder))
            try { Directory.Delete(folder, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        lock (_gate) _diskBytes = -1;
    }

    /// <summary>B2 A: 清除預覽快取 (memory and disk).</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _memory.Clear();
            _order.Clear();
            _memoryBytes = 0;
        }
        foreach (var f in DiskFiles()) Delete(f.FullName);
        if (_disk is not null && Directory.Exists(_disk))
            foreach (string d in Directory.EnumerateDirectories(_disk)) try { Directory.Delete(d, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        lock (_gate) _diskBytes = 0;
    }

    /// <summary>How much the disk cache holds now (reads the folder; off the UI thread).</summary>
    public long DiskBytes()
    {
        long total = DiskFiles().Sum(f => f.Length);
        lock (_gate) _diskBytes = total;
        return total;
    }

    private static bool Delete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    // ------------------------------------------------------------------ for tests

    public long MemoryBytes { get { lock (_gate) return _memoryBytes; } }
    public int MemoryCount { get { lock (_gate) return _memory.Count; } }
    public int MostAtOnce { get { lock (_gate) return _mostAtOnce; } }
    public int Made => Volatile.Read(ref _made);
    public string? DiskFolder => _disk;

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _memory.Clear();
            _order.Clear();
        }
        _thumbs?.Dispose();
    }
}
