using SkiaSharp;

namespace DuplexScanPDF.Collection;

/// <summary>A mosaic as a picture (E-D2 A): <see cref="Bgra"/> is <see cref="PixelWidth"/> x <see cref="PixelHeight"/>
/// unpremultiplied BGRA (the pixelated page where the brush went, transparent elsewhere), placed at
/// (<see cref="X0"/>, <see cref="Y0"/>)-(<see cref="X1"/>, <see cref="Y1"/>) points on the page.</summary>
public sealed record MosaicPatch(int PixelWidth, int PixelHeight, byte[] Bgra, double X0, double Y0, double X1, double Y1);

/// <summary>S4.3a: a mosaic, the Tk version's annotation_utils._mosaic_overlay (S4_3A_EDIT_SPEC 3.3, E-D2 A). Each
/// mosaic is its own picture of the page under it, made coarse (box-averaged blocks of
/// <see cref="PixelSize"/> pixels, shown with nearest-neighbour), only where the brush went (a line
/// <see cref="Thickness"/> pixels wide). It is ONLY a visual cover: the text and pictures under it stay in the PDF.
/// The other objects of the page stay vectors (the Tk version drew the whole page's objects as one picture).
/// app/Collection.Tests E7, E11 compare it with tools/s43_reference.py.</summary>
public static class MosaicOps
{
    private static readonly int[] Blocks = [12, 24, 42];

    /// <summary>The size of a mosaic block, in pixels of a page picture of <paramref name="baseWidth"/> x <paramref name="baseHeight"/>.</summary>
    public static int PixelSize(int baseWidth, int baseHeight, int strength)
    {
        double baseScale = Math.Max(.5, Math.Min(baseWidth, baseHeight) / 900.0);
        return Math.Max(4, (int)(Blocks[Math.Max(1, Math.Min(3, strength)) - 1] * baseScale));
    }

    /// <summary>The width of the brush line, in pixels of that picture.</summary>
    public static int Thickness(double strokeWidth, int baseWidth, int baseHeight) =>
        Math.Max(3, (int)Math.Round(strokeWidth * Math.Min(baseWidth, baseHeight) / 650, MidpointRounding.ToEven));

    /// <summary>The mosaic <paramref name="a"/> over <paramref name="page"/>, the page as displayed
    /// (<paramref name="pageWidth"/> x <paramref name="pageHeight"/> points) drawn at <c>TextOps.OverlayScale</c>
    /// pixels per point (any other size is scaled to that first). Null when nothing is covered. The object's angle
    /// is not used (as a stroke's).</summary>
    public static MosaicPatch? Patch(PageObject a, SKBitmap page, double pageWidth, double pageHeight)
    {
        a = a.Clamped();
        double scale = TextOps.OverlayScale(pageWidth, pageHeight);
        int pw = Math.Max(1, (int)(pageWidth * scale)), ph = Math.Max(1, (int)(pageHeight * scale));
        byte[] basePixels = Pixels(page, pw, ph);
        int w = Math.Max(6, (int)(a.W * pw)), h = Math.Max(6, (int)(a.H * ph));
        if (Math.Max(w, h) > 3000)
        {
            double t = 3000.0 / Math.Max(w, h);
            w = Math.Max(6, (int)(w * t));
            h = Math.Max(6, (int)(h * t));
        }
        int x0 = (int)Math.Round(a.X * pw - w / 2.0, MidpointRounding.ToEven);
        int y0 = (int)Math.Round(a.Y * ph - h / 2.0, MidpointRounding.ToEven);

        // the page under the box, white where the box leaves the page (BGR, 3 bytes a pixel)
        var region = new byte[w * h * 3];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int gx = x0 + x, gy = y0 + y, o = (y * w + x) * 3;
                if (gx >= 0 && gy >= 0 && gx < pw && gy < ph)
                {
                    int s = (gy * pw + gx) * 4;
                    region[o] = basePixels[s]; region[o + 1] = basePixels[s + 1]; region[o + 2] = basePixels[s + 2];
                }
                else
                {
                    region[o] = region[o + 1] = region[o + 2] = 255;
                }
            }
        int size = PixelSize(pw, ph, a.MosaicStrength);
        int sw = Math.Max(1, w / size), sh = Math.Max(1, h / size);
        var small = BoxResize(region, w, h, sw, sh);
        region = null!;

        byte[] mask = Mask(a, w, h, Thickness(a.StrokeWidth, pw, ph));
        var bgra = new byte[w * h * 4];
        bool any = false;
        for (int y = 0; y < h; y++)
        {
            int sy = Math.Min(sh - 1, (int)((y + 0.5) * sh / h));
            for (int x = 0; x < w; x++)
            {
                int sx = Math.Min(sw - 1, (int)((x + 0.5) * sw / w));
                int s = (sy * sw + sx) * 3, o = (y * w + x) * 4;
                byte m = mask[y * w + x];
                if (a.Opacity != 100) m = (byte)(m * a.Opacity / 100);
                bgra[o] = small[s]; bgra[o + 1] = small[s + 1]; bgra[o + 2] = small[s + 2]; bgra[o + 3] = m;
                any |= m != 0;
            }
        }
        if (!any) return null;
        double kx = pw / pageWidth, ky = ph / pageHeight;
        return new MosaicPatch(w, h, bgra, x0 / kx, y0 / ky, (x0 + w) / kx, (y0 + h) / ky);
    }

    /// <summary>The page as <paramref name="width"/> x <paramref name="height"/> BGRA (bilinear when the size differs).</summary>
    private static byte[] Pixels(SKBitmap page, int width, int height)
    {
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var target = new SKBitmap(info);
        if (!page.ScalePixels(target, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None)))
            throw new CollectionException("IMAGE_DATA_INVALID", "mosaic");
        var bytes = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
            System.Runtime.InteropServices.Marshal.Copy(target.GetPixels() + y * target.RowBytes, bytes, y * width * 4, width * 4);
        return bytes;
    }

    /// <summary>Pillow's BOX resampling (ImagingResample with box_filter, support 0.5 x scale), on 3 channels.</summary>
    private static byte[] BoxResize(byte[] src, int w, int h, int ow, int oh)
    {
        var (xb, xw) = Coefficients(w, ow);
        var (yb, yw) = Coefficients(h, oh);
        var tmp = new byte[oh * w * 3];
        for (int y = 0; y < oh; y++)
            for (int x = 0; x < w; x++)
                for (int c = 0; c < 3; c++)
                {
                    double v = 0;
                    for (int k = 0; k < yw[y].Length; k++) v += src[((yb[y] + k) * w + x) * 3 + c] * yw[y][k];
                    tmp[(y * w + x) * 3 + c] = (byte)Math.Clamp(Math.Round(v), 0, 255);
                }
        var dst = new byte[ow * oh * 3];
        for (int y = 0; y < oh; y++)
            for (int x = 0; x < ow; x++)
                for (int c = 0; c < 3; c++)
                {
                    double v = 0;
                    for (int k = 0; k < xw[x].Length; k++) v += tmp[(y * w + xb[x] + k) * 3 + c] * xw[x][k];
                    dst[(y * ow + x) * 3 + c] = (byte)Math.Clamp(Math.Round(v), 0, 255);
                }
        return dst;
    }

    private static (int[] Start, double[][] Weights) Coefficients(int inSize, int outSize)
    {
        double scale = (double)inSize / outSize, filterScale = Math.Max(1.0, scale), support = 0.5 * filterScale;
        var start = new int[outSize];
        var weights = new double[outSize][];
        for (int x = 0; x < outSize; x++)
        {
            double centre = (x + 0.5) * scale;
            int xmin = Math.Max((int)(centre - support + 0.5), 0);
            int xmax = Math.Min((int)(centre + support + 0.5), inSize) - xmin;
            var ws = new double[Math.Max(0, xmax)];
            double total = 0;
            for (int k = 0; k < ws.Length; k++)
            {
                double t = (k + xmin - centre + 0.5) / filterScale;
                ws[k] = t > -0.5 && t <= 0.5 ? 1.0 : 0.0;
                total += ws[k];
            }
            if (total != 0) for (int k = 0; k < ws.Length; k++) ws[k] /= total;
            start[x] = xmin;
            weights[x] = ws;
        }
        return (start, weights);
    }

    /// <summary>Where the brush went: a line through the points (whole pixels, no smoothing, round joins), or a
    /// dot for one point; 255 inside.</summary>
    private static byte[] Mask(PageObject a, int w, int h, int thick)
    {
        var info = new SKImageInfo(w, h, SKColorType.Alpha8, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        var pts = (a.Points ?? []).Select(p => new SKPoint((int)(p.X * (w - 1)), (int)(p.Y * (h - 1)))).ToList();
        using var paint = new SKPaint { IsAntialias = false, Color = SKColors.White };
        if (pts.Count > 1)
        {
            paint.Style = SKPaintStyle.Stroke;
            paint.StrokeWidth = thick;
            paint.StrokeJoin = SKStrokeJoin.Round;
            paint.StrokeCap = SKStrokeCap.Butt;
            using var path = new SKPath();
            path.MoveTo(pts[0]);
            foreach (var p in pts.Skip(1)) path.LineTo(p);
            canvas.DrawPath(path, paint);
        }
        else if (pts.Count == 1)
        {
            canvas.DrawOval(new SKRect(pts[0].X - thick / 2f, pts[0].Y - thick / 2f, pts[0].X + thick / 2f, pts[0].Y + thick / 2f), paint);
        }
        canvas.Flush();
        var mask = new byte[w * h];
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(mask, System.Runtime.InteropServices.GCHandleType.Pinned);
        try { using var snap = surface.Snapshot(); snap.ReadPixels(info, handle.AddrOfPinnedObject(), w, 0, 0); }
        finally { handle.Free(); }
        return mask;
    }
}
