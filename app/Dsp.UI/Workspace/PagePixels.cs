using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using SkiaSharp;

namespace DuplexScanPDF.Shell.UI.Workspace;

/// <summary>Premultiplied BGRA pixels, rows packed (stride = width * 4).</summary>
internal sealed record RawPixels(byte[] Pixels, int Width, int Height);

/// <summary>Pictures of pages and of picture objects for the screen, shared by <see cref="ThumbnailCache"/> and
/// <see cref="PageCanvas"/>. Everything here reads files or calls the engine, so it runs OFF the UI thread, except
/// <see cref="ToBitmap"/>, which runs ON it.</summary>
internal static partial class PagePixels
{
    /// <summary>A page reduced so its longest side is at most <paramref name="maxSide"/>, with the page's rotation
    /// (clockwise) and mirroring applied, as the export does. Null when it cannot be drawn. Never throws.
    /// <paramref name="upscale"/> (S4.12 ⑤): a PDF page is rendered at <paramref name="maxSide"/> even when that is
    /// larger than its size in points (a full-screen page stays sharp).</summary>
    public static RawPixels? FromPage(PageItem page, int maxSide, Func<IPdfEngine?> engine, Func<AlgoHost?> algo, bool upscale = false) =>
        FromPageCore(page, maxSide, engine, algo, upscale, regionOcr: false);

    internal static RawPixels? ForRegionOcr(PageItem page, Func<IPdfEngine?> engine, Func<AlgoHost?> algo) =>
        FromPageCore(page, 2600, engine, algo, upscale: false, regionOcr: true);

    private static RawPixels? FromPageCore(PageItem page, int maxSide, Func<IPdfEngine?> engine, Func<AlgoHost?> algo,
        bool upscale, bool regionOcr)
    {
        try
        {
            int rotation = (page.PageRotation % 360 + 360) % 360;
            if (page.Kind == "pdf")
            {
                var eng = engine();
                if (eng is null) return null;
                var facts = eng.Inspect(page.Path);
                if (page.PdfPage < 0 || page.PdfPage >= facts.Pages) return null;
                var size = facts.PageSizes[page.PdfPage];
                double longest = Math.Max(size.Width, size.Height);
                double scale = regionOcr ? Math.Min(2, maxSide / longest)
                    : upscale || longest > maxSide ? maxSide / longest : 1.0;
                int w = Math.Max(1, (int)Math.Round(size.Width * scale));
                int h = Math.Max(1, (int)Math.Round(size.Height * scale));
                var rendered = eng.Render(page.Path, page.PdfPage, w, h);
                return Transform(rendered.Bgra, rendered.Width, rendered.Height, rendered.Stride, SKAlphaType.Premul,
                    rendered.Width, rendered.Height, rotation, page.MirrorH, page.MirrorV);
            }
            if (!regionOcr) return FromDecoded(Decode(page.Path, algo), maxSide, rotation, page.MirrorH, page.MirrorV);
            var picture = FromPicture(page.Path, maxSide, algo);
            if (picture is null || (rotation == 0 && !page.MirrorH && !page.MirrorV)) return picture;
            return Transform(picture.Pixels, picture.Width, picture.Height, picture.Width * 4, SKAlphaType.Premul,
                picture.Width, picture.Height, rotation, page.MirrorH, page.MirrorV);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>A picture file reduced to at most <paramref name="maxSide"/> (EXIF orientation applied by the
    /// decoder). Null when it is not a usable picture. Never throws.</summary>
    public static RawPixels? FromPicture(string path, int maxSide, Func<AlgoHost?> algo)
    {
        try
        {
            return FromDecoded(Decode(path, algo), maxSide, 0, false, false);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Makes the Avalonia bitmap. UI thread only.</summary>
    public static WriteableBitmap ToBitmap(RawPixels raw)
    {
        var wb = new WriteableBitmap(new PixelSize(raw.Width, raw.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var fb = wb.Lock())
        {
            int row = raw.Width * 4;
            if (fb.RowBytes == row)
            {
                Marshal.Copy(raw.Pixels, 0, fb.Address, raw.Pixels.Length);
            }
            else
            {
                for (int y = 0; y < raw.Height; y++) Marshal.Copy(raw.Pixels, y * row, fb.Address + y * fb.RowBytes, row);
            }
        }
        return wb;
    }

    private static DecodedImage Decode(string path, Func<AlgoHost?> algo)
    {
        var host = algo();
        return ImageDecoder.Decode(path, host is null ? null : new AlgoOps(host));
    }

    private static RawPixels FromDecoded(DecodedImage decoded, int maxSide, int rotation, bool mirrorH, bool mirrorV)
    {
        int srcW = decoded.Width, srcH = decoded.Height;
        byte[] bgra;
        SKAlphaType alpha;
        if (decoded.Kind == "bgr")
        {
            int total = srcW * srcH;
            bgra = new byte[total * 4];
            for (int i = 0; i < total; i++)
            {
                bgra[i * 4] = decoded.Pixels[i * 3];
                bgra[i * 4 + 1] = decoded.Pixels[i * 3 + 1];
                bgra[i * 4 + 2] = decoded.Pixels[i * 3 + 2];
                bgra[i * 4 + 3] = 255;
            }
            alpha = SKAlphaType.Opaque;
        }
        else
        {
            bgra = decoded.Pixels;
            alpha = SKAlphaType.Unpremul;
        }
        double longest = Math.Max(srcW, srcH);
        double scale = longest > maxSide ? maxSide / longest : 1.0;
        int tw = Math.Max(1, (int)Math.Round(srcW * scale));
        int th = Math.Max(1, (int)Math.Round(srcH * scale));
        return Transform(bgra, srcW, srcH, srcW * 4, alpha, tw, th, rotation, mirrorH, mirrorV);
    }

    /// <summary>Scales the source to tw x th, then turns it clockwise by <paramref name="rotation"/> and mirrors it;
    /// the result is premultiplied BGRA.</summary>
    private static RawPixels Transform(byte[] src, int srcW, int srcH, int stride, SKAlphaType alpha, int tw, int th,
        int rotation, bool mirrorH, bool mirrorV)
    {
        bool swap = rotation is 90 or 270;
        int finalW = swap ? th : tw;
        int finalH = swap ? tw : th;
        var srcInfo = new SKImageInfo(srcW, srcH, SKColorType.Bgra8888, alpha);
        var dstInfo = new SKImageInfo(finalW, finalH, SKColorType.Bgra8888, SKAlphaType.Premul);
        byte[] pixels = new byte[finalW * finalH * 4];
        GCHandle srcHandle = GCHandle.Alloc(src, GCHandleType.Pinned);
        GCHandle dstHandle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            using var image = SKImage.FromPixels(new SKPixmap(srcInfo, srcHandle.AddrOfPinnedObject(), stride));
            using var surface = SKSurface.Create(dstInfo, dstHandle.AddrOfPinnedObject(), finalW * 4);
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.Transparent);
            canvas.Translate(finalW / 2f, finalH / 2f);
            if (rotation != 0) canvas.RotateDegrees(rotation);
            if (mirrorH || mirrorV) canvas.Scale(mirrorH ? -1f : 1f, mirrorV ? -1f : 1f);
            using var paint = new SKPaint();
            canvas.DrawImage(image, new SKRect(-tw / 2f, -th / 2f, tw / 2f, th / 2f),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
            canvas.Flush();
        }
        finally
        {
            dstHandle.Free();
            srcHandle.Free();
        }
        return new RawPixels(pixels, finalW, finalH);
    }
}
