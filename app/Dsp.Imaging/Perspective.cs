using System.Numerics;

namespace DuplexScanPDF.Imaging;

/// <summary>Perspective correction (S4_8A_RESTORE_SPEC 4.2): from a document's four corners to an upright rectangle.</summary>
public static class Perspective
{
    /// <summary>Width / height of the real rectangle seen as <paramref name="q"/> in an image whose principal point is
    /// <paramref name="centre"/> (the image centre for an uncropped photo). Uses the rectangle's vanishing geometry
    /// (Zhang and He, "Whiteboard scanning and image enhancement", 2007): it estimates the focal length from the
    /// quadrilateral and undoes the foreshortening that averaging side lengths would keep. When the quadrilateral is
    /// (nearly) a parallelogram the focal length is unreliable and a typical camera focal length is used instead.</summary>
    public static double AspectRatio(Quad q, Pt centre)
    {
        // Zhang's numbering: m1 top-left, m2 top-right, m3 bottom-left, m4 bottom-right; homogeneous, centred.
        double[] M(Pt p) => [p.X - centre.X, p.Y - centre.Y, 1];
        double[] m1 = M(q.TopLeft), m2 = M(q.TopRight), m3 = M(q.BottomLeft), m4 = M(q.BottomRight);
        double k2 = Dot(Cross(m1, m4), m3) / Dot(Cross(m2, m4), m3);
        double k3 = Dot(Cross(m1, m4), m2) / Dot(Cross(m3, m4), m2);
        double[] n2 = [k2 * m2[0] - m1[0], k2 * m2[1] - m1[1], k2 * m2[2] - m1[2]];
        double[] n3 = [k3 * m3[0] - m1[0], k3 * m3[1] - m1[1], k3 * m3[2] - m1[2]];
        double fallback = SideRatio(q);
        double longSide = 2 * Math.Max(Math.Abs(centre.X), Math.Abs(centre.Y)) + 1;
        double denom = n2[2] * n3[2];
        double f2 = Math.Abs(denom) < 1e-12 ? double.NaN : -(n2[0] * n3[0] + n2[1] * n3[1]) / denom;
        // The focal length found from four corners is very sensitive to small corner errors when the perspective is
        // weak (it can even come out imaginary). Cameras' focal lengths lie in a known range (phones about 0.7-1.0
        // times the long side, longer lenses more), so an estimate outside 0.5-3 times the long side is clamped to it
        // and an impossible one is replaced by a typical value; the aspect ratio barely depends on f in exactly those
        // weak-perspective cases.
        double f = f2 > 0 ? Math.Clamp(Math.Sqrt(f2), 0.5 * longSide, 3 * longSide) : longSide;
        f2 = f * f;
        double a = (n2[0] * n2[0] + n2[1] * n2[1]) / f2 + n2[2] * n2[2];
        double b = (n3[0] * n3[0] + n3[1] * n3[1]) / f2 + n3[2] * n3[2];
        double r = Math.Sqrt(a / b);
        return double.IsFinite(r) && r > 0 ? r : fallback;
    }

    /// <summary>The focal length the quadrilateral implies (pixels), NaN when it cannot be found.</summary>
    internal static double Focal(Quad q, Pt centre)
    {
        double[] M(Pt p) => [p.X - centre.X, p.Y - centre.Y, 1];
        double[] m1 = M(q.TopLeft), m2 = M(q.TopRight), m3 = M(q.BottomLeft), m4 = M(q.BottomRight);
        double k2 = Dot(Cross(m1, m4), m3) / Dot(Cross(m2, m4), m3);
        double k3 = Dot(Cross(m1, m4), m2) / Dot(Cross(m3, m4), m2);
        double[] n2 = [k2 * m2[0] - m1[0], k2 * m2[1] - m1[1], k2 * m2[2] - m1[2]];
        double[] n3 = [k3 * m3[0] - m1[0], k3 * m3[1] - m1[1], k3 * m3[2] - m1[2]];
        double f2 = -(n2[0] * n3[0] + n2[1] * n3[1]) / (n2[2] * n3[2]);
        return f2 > 0 ? Math.Sqrt(f2) : double.NaN;
    }

    /// <summary>Average top/bottom length over average left/right length.</summary>
    public static double SideRatio(Quad q)
    {
        double w = (Pt.Distance(q.TopLeft, q.TopRight) + Pt.Distance(q.BottomLeft, q.BottomRight)) / 2;
        double h = (Pt.Distance(q.TopLeft, q.BottomLeft) + Pt.Distance(q.TopRight, q.BottomRight)) / 2;
        return w / h;
    }

    /// <summary>Output size for <paramref name="q"/>: the longer measured side keeps its pixel length, the other follows
    /// <see cref="AspectRatio"/>.</summary>
    public static (int Width, int Height) OutputSize(Quad q, Pt centre)
    {
        var (iw, ih) = MeasuredSize(q, centre);
        const long limit = 60_000_000;
        if ((long)iw * ih > limit)
        {
            double k = Math.Sqrt((double)limit / ((long)iw * ih));
            iw = (int)(iw * k); ih = (int)(ih * k);
        }
        return (Math.Max(1, iw), Math.Max(1, ih));
    }

    private static (int Width, int Height) MeasuredSize(Quad q, Pt centre)
    {
        double ratio = Math.Clamp(AspectRatio(q, centre), 0.05, 20);
        double w = Math.Max(Pt.Distance(q.TopLeft, q.TopRight), Pt.Distance(q.BottomLeft, q.BottomRight));
        double h = Math.Max(Pt.Distance(q.TopLeft, q.BottomLeft), Pt.Distance(q.TopRight, q.BottomRight));
        if (w / ratio >= h) h = w / ratio;
        else w = h * ratio;
        return (Math.Max(1, (int)Math.Round(w)), Math.Max(1, (int)Math.Round(h)));
    }

    /// <summary>The transform from output pixel centres (0..width, 0..height) to source image coordinates.</summary>
    public static Homography OutputToSource(Quad q, int width, int height) =>
        Homography.Map([new(0, 0), new(width, 0), new(width, height), new(0, height)], q.Corners);

    /// <summary>Rectifies for restoration, with a narrow inset to keep the surrounding surface out of the result.</summary>
    public static RgbaImage Straighten(RgbaImage src, Quad corners, CancellationToken cancel = default) =>
        Straighten(src, corners, out _, cancel);

    internal static RgbaImage Straighten(RgbaImage src, Quad corners,
        out (double Left, double Top, double Right, double Bottom) retained, CancellationToken cancel = default)
    {
        if (!corners.IsConvex) throw new ArgumentException("QUAD_NOT_CONVEX", nameof(corners));
        var (w, h) = MeasuredSize(corners, new(src.Width / 2.0, src.Height / 2.0));
        var map = OutputToSource(corners, w, h);
        const double inset = 0.015;
        double bottom = 1 - inset;
        // A dark strip that clears farther in can be the surface showing through an uneven lower edge.
        // Sample across the page; allow only a small extra inset and require two cleaner rows.
        double outerDark = DarkShare(bottom);
        if (outerDark >= 0.06)
        {
            for (int i = 1; i <= 6; i++)
            {
                double inner = 1 - inset - i * 0.005;
                if (DarkShare(inner) <= outerDark * 0.5 && DarkShare(inner - 0.005) <= outerDark * 0.5)
                {
                    bottom = inner;
                    break;
                }
            }
        }
        retained = (inset, inset, 1 - inset, bottom);
        var crop = new Quad(map.Apply(new(w * retained.Left, h * retained.Top)), map.Apply(new(w * retained.Right, h * retained.Top)),
            map.Apply(new(w * retained.Right, h * retained.Bottom)), map.Apply(new(w * retained.Left, h * retained.Bottom)));
        double croppedW = w * (retained.Right - retained.Left), croppedH = h * (retained.Bottom - retained.Top);
        double longSide = Math.Max(croppedW, croppedH);
        double shortSide = Math.Min(croppedW, croppedH);
        int measuredLongSide = Math.Max(w, h);
        double targetLongSide = Math.Clamp(2.0 * measuredLongSide, measuredLongSide, Math.Max(measuredLongSide, 4000));
        int longPixels = (int)Math.Min(targetLongSide, Math.Sqrt(RgbaImage.MaxPixels * longSide / shortSide));
        int shortPixels = Math.Max(1, (int)(longPixels * shortSide / longSide));
        var (width, height) = croppedW >= croppedH ? (longPixels, shortPixels) : (shortPixels, longPixels);
        return Sharpen(WarpCubic(src, crop, width, height, cancel), cancel);

        double DarkShare(double v)
        {
            int dark = 0;
            const int samples = 100;
            for (int i = 0; i < samples; i++)
            {
                var p = map.Apply(new(w * (0.04 + 0.92 * (i + 0.5) / samples), h * v));
                int x = (int)p.X, y = (int)p.Y;
                double luma = 0.299 * Sample(src.Data, src.Width, src.Height, x, y, 0)
                    + 0.587 * Sample(src.Data, src.Width, src.Height, x, y, 1)
                    + 0.114 * Sample(src.Data, src.Width, src.Height, x, y, 2);
                if (luma < 128) dark++;
            }
            return (double)dark / samples;
        }
    }

    private static RgbaImage WarpCubic(RgbaImage src, Quad q, int width, int height, CancellationToken cancel)
    {
        var dst = new RgbaImage(width, height);
        var map = OutputToSource(q, width, height).Values;
        Parallel.For(0, height, new ParallelOptions { CancellationToken = cancel }, y =>
        {
            double py = y + 0.5;
            for (int x = 0; x < width; x++)
            {
                double px = x + 0.5;
                double divisor = map[6] * px + map[7] * py + map[8];
                double sx = (map[0] * px + map[1] * py + map[2]) / divisor - 0.5;
                double sy = (map[3] * px + map[4] * py + map[5]) / divisor - 0.5;
                int ix = (int)Math.Floor(sx), iy = (int)Math.Floor(sy);
                var wx = CubicWeights((float)(sx - ix));
                var wy = CubicWeights((float)(sy - iy));
                var pixel = Vector4.Clamp(wy.X * Row(iy - 1) + wy.Y * Row(iy) +
                    wy.Z * Row(iy + 1) + wy.W * Row(iy + 2) + new Vector4(0.5f), Vector4.Zero, new Vector4(255));
                int offset = (y * width + x) * 4;
                dst.Data[offset] = (byte)pixel.X;
                dst.Data[offset + 1] = (byte)pixel.Y;
                dst.Data[offset + 2] = (byte)pixel.Z;
                dst.Data[offset + 3] = (byte)pixel.W;

                Vector4 Row(int row) => wx.X * Pixel(src, ix - 1, row) + wx.Y * Pixel(src, ix, row)
                    + wx.Z * Pixel(src, ix + 1, row) + wx.W * Pixel(src, ix + 2, row);
            }
        });
        return dst;
    }

    private static Vector4 Pixel(RgbaImage src, int x, int y)
    {
        if ((uint)x >= src.Width || (uint)y >= src.Height) return new(255);
        int i = (y * src.Width + x) * 4;
        return new(src.Data[i], src.Data[i + 1], src.Data[i + 2], src.Data[i + 3]);
    }

    private static Vector4 CubicWeights(float t)
    {
        // Catmull-Rom interpolation over the nearest four samples on each axis.
        float t2 = t * t, t3 = t2 * t;
        return new((-t + 2 * t2 - t3) / 2, 1 + (-5 * t2 + 3 * t3) / 2,
            (t + 4 * t2 - 3 * t3) / 2, (-t2 + t3) / 2);
    }

    private static RgbaImage Sharpen(RgbaImage src, CancellationToken cancel)
    {
        var result = src.Clone();
        int stride = src.Width * 4;
        var d = src.Data;
        Parallel.For(1, Math.Max(1, src.Height - 1), new ParallelOptions { CancellationToken = cancel }, y =>
        {
            for (int x = 1; x < src.Width - 1; x++)
            for (int c = 0; c < 3; c++)
            {
                int i = y * stride + x * 4 + c;
                int detail = 4 * d[i] - d[i - 4] - d[i + 4] - d[i - stride] - d[i + stride];
                if (Math.Abs(detail) >= 8)
                    result.Data[i] = (byte)Math.Clamp(d[i] + detail / 10, 0, 255);
            }
        });
        return result;
    }

    /// <summary>Resamples the document inside <paramref name="q"/> into an upright <paramref name="width"/> x
    /// <paramref name="height"/> image (bilinear; outside the source counts as white).</summary>
    public static RgbaImage Warp(RgbaImage src, Quad q, int width, int height, CancellationToken cancel = default)
    {
        if (!q.IsConvex) throw new ArgumentException("QUAD_NOT_CONVEX", nameof(q));
        var map = OutputToSource(q, width, height);
        var outImg = new RgbaImage(width, height);
        var dst = outImg.Data;
        var s = src.Data;
        int sw = src.Width, sh = src.Height;
        var h = map.Values;
        Parallel.For(0, height, new ParallelOptions { CancellationToken = cancel }, y =>
        {
            double py = y + 0.5;
            for (int x = 0; x < width; x++)
            {
                double px = x + 0.5;
                double w = h[6] * px + h[7] * py + h[8];
                double sx = (h[0] * px + h[1] * py + h[2]) / w - 0.5, sy = (h[3] * px + h[4] * py + h[5]) / w - 0.5;
                int o = (y * width + x) * 4;
                int x0 = (int)Math.Floor(sx), y0 = (int)Math.Floor(sy);
                double fx = sx - x0, fy = sy - y0;
                for (int c = 0; c < 4; c++)
                {
                    double v00 = Sample(s, sw, sh, x0, y0, c), v10 = Sample(s, sw, sh, x0 + 1, y0, c);
                    double v01 = Sample(s, sw, sh, x0, y0 + 1, c), v11 = Sample(s, sw, sh, x0 + 1, y0 + 1, c);
                    double v = (v00 * (1 - fx) + v10 * fx) * (1 - fy) + (v01 * (1 - fx) + v11 * fx) * fy;
                    dst[o + c] = (byte)Math.Clamp((int)Math.Round(v), 0, 255);
                }
            }
        });
        return outImg;
    }

    private static double Sample(byte[] s, int w, int h, int x, int y, int c)
    {
        if (x < 0 || y < 0 || x >= w || y >= h) return 255;
        return s[(y * w + x) * 4 + c];
    }

    private static double[] Cross(double[] a, double[] b) =>
        [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];

    private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
}
