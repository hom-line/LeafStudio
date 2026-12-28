using DuplexScanPDF.Collection;
using DuplexScanPDF.Imaging;
using SkiaSharp;

namespace DuplexScanPDF.Shell.UI.Workspace;

internal sealed partial class OcrPageImage
{
    private PagePatchRows? _patchRows;
    private byte[]? _compositeRow;
    internal long SourceWorkBytes { get; private set; }

    internal void AttachPatches(IReadOnlyList<PageObject> patches, CancellationToken cancel)
    {
        _patchRows = new PagePatchRows(patches, Width, Height,
            bytes => Budget.Record(SourceWorkBytes + PngCapacity + Width * 4L + bytes, PngCapacity), cancel);
        _compositeRow = new byte[Width * 4];
    }

    private unsafe int Premultiplied(byte* pixel, int channel)
    {
        if (_channels == 3) return channel == 3 ? 255 : pixel[channel];
        int value = pixel[channel];
        return channel != 3 && _straightAlpha ? (value * pixel[3] + 127) / 255 : value;
    }

    private void CopyPatchedRgbRow(int row, byte[] output)
    {
        CopySourceRow(row, output, premultiplied: false);
        if (!_patchRows!.CoversRow(row)) return;
        var composite = _compositeRow!;
        CopySourceRow(row, composite, premultiplied: true);
        _patchRows.Composite(row, composite);
        for (int x = 0; x < Width; x++)
        {
            if (!_patchRows.Covers(x, row)) continue;
            int i = x * 4, alpha = composite[i + 3];
            for (int channel = 0; channel < 3; channel++)
            {
                int value = composite[i + 2 - channel];
                output[1 + x * 3 + channel] = (byte)(_white ? value + 255 - alpha : Unpremultiply(value, alpha));
            }
        }
    }

    internal RgbaImage ReadRepairImage(PagePatchRows patches, CancellationToken cancel)
    {
        var source = new RgbaImage(Width, Height);
        for (int y = 0; y < Height; y++)
        {
            cancel.ThrowIfCancellationRequested();
            int start = y * Width * 4;
            CopySourceRow(y, source.Data, premultiplied: true, offset: start);
            var row = source.Data.AsSpan(start, Width * 4);
            patches.Composite(y, row);
            BgraToStraightRgba(row);
        }
        return source;
    }

    internal static void BgraToStraightRgba(Span<byte> row)
    {
        for (int i = 0; i < row.Length; i += 4)
        {
            int alpha = row[i + 3];
            byte blue = row[i];
            row[i] = Unpremultiply(row[i + 2], alpha);
            row[i + 1] = Unpremultiply(row[i + 1], alpha);
            row[i + 2] = Unpremultiply(blue, alpha);
        }
    }

    private static byte Unpremultiply(int value, int alpha) =>
        alpha == 0 ? (byte)0 : (byte)Math.Min(255, (value * 255 + alpha / 2) / alpha);
}

/// <summary>Projects immutable patch PNGs to pixel edges of one displayed page, in document order.</summary>
internal sealed class PagePatchRows : IDisposable
{
    private sealed record Layer(SKBitmap Bitmap, RepairRect Rect, double CX, double CY, double Width, double Height,
        double Cos, double Sin, int Opacity);
    private readonly List<Layer> _layers = [];

    internal PagePatchRows(IReadOnlyList<PageObject> patches, int width, int height, Action<long> reserve, CancellationToken cancel)
    {
        try
        {
            long bytes = 0;
            foreach (var patch in patches)
            {
                cancel.ThrowIfCancellationRequested();
                double rad = patch.Angle % 360 * Math.PI / 180, cos = Math.Cos(rad), sin = Math.Sin(rad);
                double bw = patch.W * width, bh = patch.H * height;
                double extentX = (Math.Abs(cos) * bw + Math.Abs(sin) * bh) / width / 2;
                double extentY = (Math.Abs(sin) * bw + Math.Abs(cos) * bh) / height / 2;
                var rect = Project(patch.X - extentX, patch.Y - extentY, patch.X + extentX, patch.Y + extentY, width, height);
                if (rect.Width == 0 || rect.Height == 0 || patch.Opacity == 0) continue;
                double cx = patch.X * width, cy = patch.Y * height;
                if (rad == 0 && patch.X >= extentX && patch.X + extentX <= 1 && patch.Y >= extentY && patch.Y + extentY <= 1)
                {
                    (bw, bh) = (rect.Width, rect.Height);
                    (cx, cy) = (rect.X + bw / 2, rect.Y + bh / 2);
                }
                using var input = File.OpenRead(patch.Path);
                using var codec = SKCodec.Create(input) ?? throw new CollectionException("PAGE_IMAGE_UNAVAILABLE");
                var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                bytes += (long)info.RowBytes * info.Height;
                reserve(bytes);
                var bitmap = new SKBitmap(info);
                _layers.Add(new(bitmap, rect, cx, cy, bw, bh, cos, sin, patch.Opacity));
                if (codec.GetPixels(info, bitmap.GetPixels()) != SKCodecResult.Success)
                    throw new CollectionException("PAGE_IMAGE_UNAVAILABLE");
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal static RepairRect Project(double left, double top, double right, double bottom, int width, int height)
    {
        static int Edge(double f, int size) => (int)Math.Round(Math.Clamp(f, 0, 1) * size);
        int x = Edge(left, width), y = Edge(top, height);
        return new(x, y, Edge(right, width) - x, Edge(bottom, height) - y);
    }

    private static bool ContainsRow(RepairRect rect, int y) => y >= rect.Y && y < rect.Y + rect.Height;

    internal bool CoversRow(int y) => _layers.Exists(layer => ContainsRow(layer.Rect, y));

    internal unsafe bool Covers(int x, int y)
    {
        foreach (var layer in _layers)
        {
            var rect = layer.Rect;
            if (ContainsRow(rect, y) && x >= rect.X && x < rect.X + rect.Width &&
                Pixel(layer, x, y) is var pixel && pixel != null && pixel[3] != 0) return true;
        }
        return false;
    }

    private static unsafe byte* Pixel(Layer layer, int x, int y)
    {
        var bmp = layer.Bitmap;
        double dx = x + .5 - layer.CX, dy = y + .5 - layer.CY;
        double u = (dx * layer.Cos + dy * layer.Sin) / layer.Width + .5;
        double v = (-dx * layer.Sin + dy * layer.Cos) / layer.Height + .5;
        if (u is < 0 or >= 1 || v is < 0 or >= 1) return null;
        int sx = (int)(u * bmp.Width), sy = (int)(v * bmp.Height);
        return (byte*)bmp.GetPixels() + sy * bmp.RowBytes + sx * 4;
    }

    internal unsafe void Composite(int y, Span<byte> row)
    {
        foreach (var layer in _layers)
        {
            var rect = layer.Rect;
            if (!ContainsRow(rect, y)) continue;
            for (int x = rect.X; x < rect.X + rect.Width; x++)
            {
                byte* pixel = Pixel(layer, x, y);
                if (pixel == null) continue;
                int alpha = (pixel[3] * layer.Opacity + 50) / 100;
                if (alpha == 0) continue;
                int offset = x * 4;
                for (int c = 0; c < 4; c++)
                    row[offset + c] = (byte)((pixel[c] * layer.Opacity + 50) / 100 + (row[offset + c] * (255 - alpha) + 127) / 255);
            }
        }
    }

    public void Dispose()
    {
        foreach (var layer in _layers) layer.Bitmap.Dispose();
        _layers.Clear();
    }
}

internal static class RepairPatchPicture
{
    // A source-over image cannot recolor a translucent source pixel without increasing its alpha.
    internal static RawPixels Make(RepairPatch patch, RepairRect rect)
    {
        var bgra = new byte[rect.Width * rect.Height * 4];
        for (int y = 0; y < patch.Height; y++)
        for (int x = 0; x < patch.Width; x++)
        {
            int p = y * patch.Width + x, i = p * 4;
            if (patch.Mask[p] == 0 || patch.Rgba[i + 3] != 255) continue;
            int dest = ((y + patch.Y - rect.Y) * rect.Width + x + patch.X - rect.X) * 4;
            bgra[dest] = patch.Rgba[i + 2];
            bgra[dest + 1] = patch.Rgba[i + 1];
            bgra[dest + 2] = patch.Rgba[i];
            bgra[dest + 3] = 255;
        }
        return new(bgra, rect.Width, rect.Height);
    }

    internal static bool HasInk(RawPixels picture)
    {
        for (int i = 3; i < picture.Pixels.Length; i += 4)
            if (picture.Pixels[i] != 0) return true;
        return false;
    }

    internal static unsafe byte[] Encode(RawPixels picture)
    {
        fixed (byte* pixels = picture.Pixels)
        {
            var info = new SKImageInfo(picture.Width, picture.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var pixmap = new SKPixmap(info, (IntPtr)pixels, info.RowBytes);
            using var png = pixmap.Encode(SKEncodedImageFormat.Png, 100);
            return png?.ToArray() ?? throw new CollectionException("PAGE_IMAGE_UNAVAILABLE");
        }
    }
}
