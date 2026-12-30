using DuplexScanPDF.Collection;
using DuplexScanPDF.Shell.UI.Workspace;
using SkiaSharp;

namespace DuplexScanPDF.Shell.UI.Preview;

/// <summary>VW0b (W9 A): a picture file made small while it is decoded, never held whole. In order: the decoder makes it
/// smaller itself (JPEG, WebP); else it is read one row at a time and averaged into the small picture (PNG, BMP, GIF, JPEG);
/// else, when neither works, it is decoded whole (the 20 M pixel limit of every Leaf picture still holds). The format is
/// read from the content, as for every source picture; EXIF orientation is applied. Off the UI thread. Never throws.</summary>
internal static class PreviewDecode
{
    /// <summary>Rows at most this wide are read one at a time (4 bytes a pixel).</summary>
    public static RawPixels? Picture(string path, int side, CancellationToken cancel)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            using var codec = SKCodec.Create(stream);
            if (codec is null) return null;
            int w = codec.Info.Width, h = codec.Info.Height;
            if (w < 1 || h < 1 || (long)w * h > ImageDecoder.MaxPixels) return null;
            var origin = codec.EncodedOrigin;
            bool swap = (int)origin >= 5;
            double scale = Math.Min(1.0, side / (double)Math.Max(w, h));
            int tw = Math.Max(1, (int)Math.Round(w * scale)), th = Math.Max(1, (int)Math.Round(h * scale));
            cancel.ThrowIfCancellationRequested();
            byte[]? bgra = null;
            if (scale < 1)
            {
                var reduced = codec.GetScaledDimensions((float)scale);
                if (reduced.Width < w && reduced.Width >= tw && reduced.Height >= th)
                    bgra = Whole(codec, reduced.Width, reduced.Height) is { } r ? Box(r, reduced.Width, reduced.Height, tw, th) : null;
                if (bgra is null && codec.ScanlineOrder == SKCodecScanlineOrder.TopDown) bgra = Rows(codec, w, h, tw, th, cancel);
            }
            if (bgra is null)
            {
                var whole = Whole(codec, w, h);
                if (whole is null) return null;
                bgra = scale < 1 ? Box(whole, w, h, tw, th) : whole;
                if (scale >= 1) { tw = w; th = h; }
            }
            cancel.ThrowIfCancellationRequested();
            Premultiply(bgra);
            return Orient(new RawPixels(bgra, tw, th), origin, swap);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { return null; }
    }

    private static byte[]? Whole(SKCodec codec, int w, int h)
    {
        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        var pixels = new byte[w * h * 4];
        unsafe
        {
            fixed (byte* p = pixels)
            {
                var r = codec.GetPixels(info, (IntPtr)p);
                return r is SKCodecResult.Success ? pixels : null;
            }
        }
    }

    /// <summary>One source row at a time, each one added into the small picture's row it falls in (an average of the rows and
    /// columns that fall in each small pixel).</summary>
    private static byte[]? Rows(SKCodec codec, int w, int h, int tw, int th, CancellationToken cancel)
    {
        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        if (codec.StartScanlineDecode(info) != SKCodecResult.Success) return null;
        var row = new byte[w * 4];
        var sums = new long[tw * 4];
        var counts = new int[tw];
        var output = new byte[tw * th * 4];
        int[] column = new int[w];
        for (int x = 0; x < w; x++) column[x] = Math.Min(tw - 1, (int)((long)x * tw / w));
        int current = 0;
        unsafe
        {
            fixed (byte* p = row)
            {
                for (int y = 0; y < h; y++)
                {
                    if ((y & 63) == 0) cancel.ThrowIfCancellationRequested();
                    if (codec.GetScanlines((IntPtr)p, 1, row.Length) != 1) return null;
                    int ty = Math.Min(th - 1, (int)((long)y * th / h));
                    if (ty != current)
                    {
                        Emit(output, current, sums, counts, tw);
                        current = ty;
                    }
                    for (int x = 0; x < w; x++)
                    {
                        int c = column[x], at = x * 4;
                        sums[c * 4] += row[at];
                        sums[c * 4 + 1] += row[at + 1];
                        sums[c * 4 + 2] += row[at + 2];
                        sums[c * 4 + 3] += row[at + 3];
                        counts[c]++;
                    }
                }
            }
        }
        Emit(output, current, sums, counts, tw);
        return output;
    }

    private static void Emit(byte[] output, int ty, long[] sums, int[] counts, int tw)
    {
        for (int c = 0; c < tw; c++)
        {
            int n = Math.Max(1, counts[c]), at = (ty * tw + c) * 4;
            for (int k = 0; k < 4; k++) output[at + k] = (byte)(sums[c * 4 + k] / n);
            sums[c * 4] = sums[c * 4 + 1] = sums[c * 4 + 2] = sums[c * 4 + 3] = 0;
            counts[c] = 0;
        }
    }

    /// <summary>An average of the source pixels that fall in each small pixel.</summary>
    internal static byte[] Box(byte[] src, int w, int h, int tw, int th)
    {
        var sums = new long[tw * th * 4];
        var counts = new int[tw * th];
        for (int y = 0; y < h; y++)
        {
            int ty = Math.Min(th - 1, (int)((long)y * th / h));
            for (int x = 0; x < w; x++)
            {
                int t = ty * tw + Math.Min(tw - 1, (int)((long)x * tw / w)), at = (y * w + x) * 4;
                for (int k = 0; k < 4; k++) sums[t * 4 + k] += src[at + k];
                counts[t]++;
            }
        }
        var output = new byte[tw * th * 4];
        for (int t = 0; t < counts.Length; t++)
            for (int k = 0; k < 4; k++) output[t * 4 + k] = (byte)(sums[t * 4 + k] / Math.Max(1, counts[t]));
        return output;
    }

    private static void Premultiply(byte[] bgra)
    {
        for (int i = 0; i < bgra.Length; i += 4)
        {
            int a = bgra[i + 3];
            if (a == 255) continue;
            bgra[i] = (byte)(bgra[i] * a / 255);
            bgra[i + 1] = (byte)(bgra[i + 1] * a / 255);
            bgra[i + 2] = (byte)(bgra[i + 2] * a / 255);
        }
    }

    /// <summary>EXIF orientation 2-8: turned and mirrored so the picture stands as it was taken.</summary>
    private static RawPixels Orient(RawPixels raw, SKEncodedOrigin origin, bool swap)
    {
        int o = (int)origin;
        if (o is < 2 or > 8) return raw;
        int w = raw.Width, h = raw.Height, ow = swap ? h : w, oh = swap ? w : h;
        var output = new byte[raw.Pixels.Length];
        for (int y = 0; y < oh; y++)
            for (int x = 0; x < ow; x++)
            {
                (int sx, int sy) = o switch
                {
                    2 => (w - 1 - x, y),
                    3 => (w - 1 - x, h - 1 - y),
                    4 => (x, h - 1 - y),
                    5 => (y, x),
                    6 => (y, h - 1 - x),
                    7 => (w - 1 - y, h - 1 - x),
                    _ => (w - 1 - y, x),
                };
                Buffer.BlockCopy(raw.Pixels, (sy * w + sx) * 4, output, (y * ow + x) * 4, 4);
            }
        return new RawPixels(output, ow, oh);
    }
}
