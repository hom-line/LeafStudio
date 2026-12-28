using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using DuplexScanPDF.Imaging;

namespace DuplexScanPDF.Shell.UI.Restore;

public sealed class RestoreRetouchBudget
{
    public const long ResidentLimit = 32L * 1024 * 1024;
    public const long WorkLimit = 64L * 1024 * 1024;
    public const long OcrLimit = 48L * 1024 * 1024;
    public const long OcrPngLimit = 16L * 1024 * 1024;
    private readonly object _gate = new();
    private long _resident, _work, _peakResident, _peakWork;
    private long _ocr, _ocrPng, _peakOcr, _peakOcrPng;

    public (long Resident, long Work, long PeakResident, long PeakWork) Usage
    {
        get { lock (_gate) return (_resident, _work, _peakResident, _peakWork); }
    }

    public (long Work, long Png, long PeakWork, long PeakPng) OcrUsage
    {
        get { lock (_gate) return (_ocr, _ocrPng, _peakOcr, _peakOcrPng); }
    }

    internal bool ReplaceResident(long oldBytes, long newBytes)
    {
        lock (_gate)
        {
            long next = _resident - oldBytes + newBytes;
            if (next > ResidentLimit) return false;
            _peakResident = Math.Max(_peakResident, _resident = next);
            return true;
        }
    }

    internal IDisposable Reserve(long bytes)
    {
        lock (_gate)
        {
            if (bytes > WorkLimit - _work) throw new RestoreBudgetException();
            _peakWork = Math.Max(_peakWork, _work += bytes);
            return new Lease(this, bytes);
        }
    }

    internal IDisposable ReserveOcr(long bytes, bool png = false)
    {
        lock (_gate)
        {
            if (bytes > OcrLimit - _ocr) throw new RestoreBudgetException();
            if (png && bytes > OcrPngLimit - _ocrPng) throw new RestoreOcrPngLimitException();
            _peakOcr = Math.Max(_peakOcr, _ocr += bytes);
            if (png) _peakOcrPng = Math.Max(_peakOcrPng, _ocrPng += bytes);
            return new Lease(this, bytes, ocr: true, png: png);
        }
    }

    private sealed class Lease(RestoreRetouchBudget owner, long bytes, bool ocr = false, bool png = false) : IDisposable
    {
        private long _bytes = bytes;
        public void Dispose()
        {
            lock (owner._gate)
            {
                if (ocr) owner._ocr -= _bytes;
                else owner._work -= _bytes;
                if (png) owner._ocrPng -= _bytes;
                _bytes = 0;
            }
        }
    }
}

internal sealed class RestoreBudgetException : IOException
{
    public RestoreBudgetException() : base("RESTORE_MEMORY_LIMIT") { }
}

internal sealed class RestoreOcrPngLimitException : IOException { }

internal sealed record RetouchBatch(RepairRect[] Regions, IReadOnlyList<RepairPatch> Patches)
{
    public long Bytes => 96L + 16L * Regions.Length + Patches.Sum(p => 128L + p.Rgba.Length + p.Mask.Length);
}

internal sealed record RetouchHistory(RetouchBatch[] Batches, int Cursor, int Base)
{
    public static RetouchHistory Empty { get; } = new([], 0, 0);
    public long Bytes => Batches.Length == 0 ? 0 : 64L + 8L * Batches.Length + Batches.Sum(b => b.Bytes);
    public bool CanUndo => Cursor > Base;
    public bool CanRedo => Cursor < Batches.Length;
    public RetouchHistory Append(RetouchBatch batch)
    {
        int end = Cursor + 1;
        return new([.. Batches.Take(Cursor), batch], end, Math.Max(Base, end - RestoreRetouchState.UndoLimit));
    }
}

public sealed class RestoreRetouchState
{
    public const int UndoLimit = 16, BatchLimit = 64;
    // A document can hold at most eight pending coordinate entries.
    internal const long PendingBytes = 192;
    internal List<RepairRect> Draft { get; } = [];
    internal RetouchHistory History { get; set; } = RetouchHistory.Empty;
    public IReadOnlyList<RepairRect> Pending => Draft;
    public bool HasHistory => History.Batches.Length != 0;
    public bool CanUndo => History.CanUndo;
    public bool CanRedo => History.CanRedo;
    public long Version { get; internal set; }
}

/// <summary>An immutable view of a base image and the applied patch references at one result version.</summary>
internal sealed class RestoreComposite(RgbaImage image, RetouchHistory history)
{
    public RgbaImage Image { get; } = image;
    public int Width => Image.Width;
    public int Height => Image.Height;
    public bool IsPatched => history.Cursor != 0;

    public bool Contains(int x, int y)
    {
        for (int i = history.Cursor - 1; i >= 0; i--)
        foreach (var p in history.Batches[i].Patches)
        {
            if ((uint)(x - p.X) >= p.Width || (uint)(y - p.Y) >= p.Height) continue;
            if (p.Mask[(y - p.Y) * p.Width + x - p.X] != 0) return true;
        }
        return false;
    }

    public bool Differs(RepairPatch candidate, Span<byte> buffer, CancellationToken cancel)
    {
        var row = buffer[..(candidate.Width * 4)];
        for (int y = 0; y < candidate.Height; y++)
        {
            cancel.ThrowIfCancellationRequested();
            CopyRow(candidate.Y + y, candidate.X, row);
            int from = y * candidate.Width;
            for (int x = 0; x < candidate.Width; x++)
                if (candidate.Mask[from + x] != 0 &&
                    !candidate.Rgba.AsSpan((from + x) * 4, 4).SequenceEqual(row.Slice(x * 4, 4))) return true;
        }
        return false;
    }

    public void CopyRow(int y, int x, Span<byte> row)
    {
        Image.Data.AsSpan((y * Width + x) * 4, row.Length).CopyTo(row);
        for (int i = 0; i < history.Cursor; i++)
        foreach (var p in history.Batches[i].Patches)
        {
            int from = Math.Max(x, p.X), to = Math.Min(x + row.Length / 4, p.X + p.Width);
            if (from >= to || (uint)(y - p.Y) >= p.Height) continue;
            int first = (y - p.Y) * p.Width + from - p.X;
            var mask = p.Mask.AsSpan(first, to - from);
            if (mask.IndexOf((byte)0) < 0)
            {
                p.Rgba.AsSpan(first * 4, mask.Length * 4).CopyTo(row.Slice((from - x) * 4, mask.Length * 4));
                continue;
            }
            for (int j = 0; j < mask.Length; j++)
                if (mask[j] != 0) p.Rgba.AsSpan((first + j) * 4, 4).CopyTo(row.Slice((from - x + j) * 4, 4));
        }
    }

    public static long UnionArea(RetouchHistory history, RepairRect[] more, RgbaImage? image = null, CancellationToken cancel = default)
    {
        var boxes = history.Batches.Take(history.Cursor).SelectMany(b => b.Regions).Concat(more).ToArray();
        var edges = boxes.SelectMany(b => new[] { b.Y, b.Y + b.Height }).Distinct().Order().ToArray();
        long area = 0;
        for (int y = 0; y + 1 < edges.Length; y++)
        {
            cancel.ThrowIfCancellationRequested();
            int left = 0, right = 0;
            foreach (var b in boxes.Where(b => b.Y <= edges[y] && b.Y + b.Height > edges[y]).OrderBy(b => b.X))
            {
                if (b.X > right)
                {
                    area += Area(left, right, edges[y], edges[y + 1]);
                    left = b.X;
                }
                right = Math.Max(right, b.X + b.Width);
            }
            area += Area(left, right, edges[y], edges[y + 1]);
        }
        return area;

        long Area(int left, int right, int top, int bottom)
        {
            if (image is null) return (long)(right - left) * (bottom - top);
            long count = 0;
            for (int y = top; y < bottom; y++)
            {
                cancel.ThrowIfCancellationRequested();
                for (int x = left; x < right; x++)
                    if (image.Data[(y * image.Width + x) * 4 + 3] != 0) count++;
            }
            return count;
        }
    }

    public static (int Width, int Height) ScaledSize(int width, int height, int maxSide)
    {
        double scale = Math.Min(1, (double)maxSide / Math.Max(width, height));
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    public long PreviewBytes(int side)
    {
        var (w, h) = ScaledSize(Width, Height, side);
        // The framebuffer and the platform bitmap may coexist.
        return 8L * w * h + 256;
    }

    public Bitmap Preview(CancellationToken cancel, int side = RestoreViewModel.PreviewSide)
    {
        var (w, h) = ScaledSize(Width, Height, side);
        var bitmap = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Unpremul);
        try
        {
            using var fb = bitmap.Lock();
            unsafe
            {
                for (int y = 0; y < h; y++)
                {
                    cancel.ThrowIfCancellationRequested();
                    var row = new Span<byte>((void*)(fb.Address + fb.RowBytes * y), w * 4);
                    CopyScaledRow(y, w, h, row);
                }
            }
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }

    // Sample the base and overlay the same sample points from the local patches, in history order.
    // No full-resolution composite or full-resolution row is needed when reducing a large image.
    internal void CopyScaledRow(int y, int width, int height, Span<byte> row)
    {
        int sy = Sample(y, height, Height);
        var sourceRow = Image.Data.AsSpan(sy * Width * 4, Width * 4);
        if (width == Width) sourceRow.CopyTo(row);
        else
            for (int x = 0; x < width; x++)
                sourceRow.Slice(Sample(x, width, Width) * 4, 4).CopyTo(row.Slice(x * 4, 4));
        for (int i = 0; i < history.Cursor; i++)
        foreach (var p in history.Batches[i].Patches)
        {
            if ((uint)(sy - p.Y) >= p.Height) continue;
            int start = FirstSampleAt(p.X, width, Width), end = FirstSampleAt(p.X + p.Width, width, Width);
            int offset = (sy - p.Y) * p.Width - p.X;
            for (int x = start; x < end; x++)
            {
                int pixel = offset + Sample(x, width, Width);
                if (p.Mask[pixel] != 0) p.Rgba.AsSpan(pixel * 4, 4).CopyTo(row.Slice(x * 4, 4));
            }
        }
    }

    private static int Sample(int x, int small, int large) => (int)((2L * x + 1) * large / (2L * small));

    private static int FirstSampleAt(int edge, int small, int large)
    {
        int low = 0, high = small;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (Sample(mid, small, large) < edge) low = mid + 1;
            else high = mid;
        }
        return low;
    }
}
