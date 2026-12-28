using System.Buffers.Binary;
using System.Text.RegularExpressions;

namespace DuplexScanPDF.Notes.Index;

/// <summary>Card and PDF-list thumbnails, named by the content SHA-256 (+ page and size), so an unchanged file is
/// never drawn twice. Stored as raw BGRA with a small header ("DSPT", width, height): no image library is added
/// (as D35). Total size is capped (NC-D8; recommendation 200 MB); the oldest files are removed first.</summary>
public sealed class ThumbnailCache
{
    public const long DefaultCapBytes = 200L * 1024 * 1024;
    public const int MaxSide = 1024;
    private static readonly Regex Key = new("^[0-9A-F]{64}-p[0-9]{1,6}-[0-9]{1,4}x[0-9]{1,4}$", RegexOptions.CultureInvariant);
    private readonly string _dir;
    private readonly long _cap;

    public ThumbnailCache(string directory, long capBytes = DefaultCapBytes)
    {
        _dir = Path.GetFullPath(directory);
        _cap = capBytes;
    }

    public static string DefaultDirectory => Path.Combine(NotesIndexStore.DefaultDirectory, "thumbs");

    public static string MakeKey(string sha256, int page, int width, int height)
    {
        string k = $"{sha256.ToUpperInvariant()}-p{page}-{width}x{height}";
        if (page is < 0 or > 999999 || !Key.IsMatch(k) || width is < 1 or > MaxSide || height is < 1 or > MaxSide)
            throw new ArgumentException("Invalid thumbnail key.");
        return k;
    }

    public Engine.RenderedPage? TryGet(string key)
    {
        if (!Key.IsMatch(key)) return null;
        string path = Path.Combine(_dir, key + ".bgra");
        try
        {
            if (!File.Exists(path)) return null;
            byte[] data = SafeFiles.ReadBounded(path, 12 + (long)MaxSide * MaxSide * 4);
            if (data.Length < 12 || data[0] != 'D' || data[1] != 'S' || data[2] != 'P' || data[3] != 'T') return null;
            int w = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4)), h = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8));
            if (w is < 1 or > MaxSide || h is < 1 or > MaxSide || data.Length != 12 + w * h * 4) return null;
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            return new Engine.RenderedPage(w, h, w * 4, data[12..]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    public void Put(string key, Engine.RenderedPage page)
    {
        if (!Key.IsMatch(key)) throw new ArgumentException("Invalid thumbnail key.", nameof(key));
        if (page.Width is < 1 or > MaxSide || page.Height is < 1 or > MaxSide) throw new ArgumentException("Thumbnail too large.");
        byte[] data = new byte[12 + page.Width * page.Height * 4];
        "DSPT"u8.CopyTo(data);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), page.Width);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), page.Height);
        for (int row = 0; row < page.Height; row++)
            Buffer.BlockCopy(page.Bgra, row * page.Stride, data, 12 + row * page.Width * 4, page.Width * 4);
        SafeFiles.WriteAtomic(Path.Combine(_dir, key + ".bgra"), s => s.Write(data));
        Trim();
    }

    /// <summary>Remove the least recently used thumbnails until the folder is under the cap.</summary>
    public void Trim()
    {
        if (!Directory.Exists(_dir)) return;
        var files = new DirectoryInfo(_dir).EnumerateFiles("*.bgra").OrderBy(f => f.LastWriteTimeUtc).ToList();
        long total = files.Sum(f => f.Length);
        foreach (var f in files)
        {
            if (total <= _cap) break;
            try { total -= f.Length; f.Delete(); } catch (IOException) { }
        }
    }

    /// <summary>Thumbnail size that fits in <paramref name="box"/> keeping the page's aspect ratio.</summary>
    public static (int W, int H) Fit(double pageWidth, double pageHeight, int box)
    {
        if (!(pageWidth > 0) || !(pageHeight > 0) || box is < 1 or > MaxSide) throw new ArgumentException("Invalid page size.");
        double s = box / Math.Max(pageWidth, pageHeight);
        return (Math.Max(1, (int)Math.Round(pageWidth * s)), Math.Max(1, (int)Math.Round(pageHeight * s)));
    }
}
