using System.Runtime.InteropServices;
using SkiaSharp;

namespace DuplexScanPDF.Collection;

/// <summary>S4.3c1: the export watermark (watermark_utils.WatermarkConfig). <paramref name="ImagePath"/> is a full
/// path (the shell puts its built-in picture there when the user has not chosen one); <paramref name="ColorMode"/>
/// color | gray; <paramref name="Opacity"/> 0-100; <paramref name="Angle"/> degrees counterclockwise, -180..180;
/// <paramref name="SizePercent"/> the picture's width as a share of the page width, 10-85.</summary>
public sealed record WatermarkConfig(bool Enabled = false, string ImagePath = "", string ColorMode = "color",
    int Opacity = WatermarkConfig.DefaultOpacity, int Angle = 0, int SizePercent = WatermarkConfig.DefaultSize)
{
    public const int DefaultOpacity = 18, DefaultSize = 39;

    public WatermarkConfig Normalized() => new(Enabled, ImagePath ?? "", ColorMode == "gray" ? "gray" : "color",
        Math.Max(0, Math.Min(100, Opacity)), Math.Max(-180, Math.Min(180, Angle)), Math.Max(10, Math.Min(85, SizePercent)));

    /// <summary>Drawn at all: switched on and not fully transparent.</summary>
    public bool Active => Enabled && Normalized().Opacity > 0;
}

/// <summary>The watermark of one page: <paramref name="Bgra"/> straight alpha, placed at (X0, Y0)-(X1, Y1) points.</summary>
public sealed record WatermarkStamp(byte[] Bgra, int PixelWidth, int PixelHeight, double X0, double Y0, double X1, double Y1)
{
    /// <summary>Every pixel fully opaque (the Tk version's plan then stores it without alpha, pixels_item).</summary>
    public bool Opaque
    {
        get
        {
            for (int i = 3; i < Bgra.Length; i += 4) if (Bgra[i] != 255) return false;
            return true;
        }
    }
}

/// <summary>watermark_utils: the picture is never placed over the page as a page picture; it is its own transparent
/// image, centred on each page. The arithmetic follows Pillow (thumbnail, grayscale, LANCZOS resize and BICUBIC
/// rotate on premultiplied pixels) so that the result matches the Tk version's.</summary>
public static class Watermark
{
    private const int SourceMax = 1400;

    /// <summary>watermark_png: the stamp for a page of <paramref name="pageWidth"/> x <paramref name="pageHeight"/>
    /// points as displayed, or null when nothing would show (opacity 0, or a fully transparent picture).
    /// A missing or unreadable picture is CollectionException WATERMARK_IMAGE_MISSING / IMAGE_DATA_INVALID with its
    /// file name.</summary>
    public static WatermarkStamp? ForPage(WatermarkConfig config, double pageWidth, double pageHeight)
    {
        if (!(double.IsFinite(pageWidth) && double.IsFinite(pageHeight) && pageWidth > 0 && pageHeight > 0))
            throw new CollectionException("BAD_ARGUMENT", "page size");
        int pw = Math.Min(1100, Math.Max(320, (int)Math.Round(pageWidth * 1.6, MidpointRounding.ToEven)));
        int ph = Math.Min(1500, Math.Max(320, (int)Math.Round(pageHeight * 1.6, MidpointRounding.ToEven)));
        var mark = Stamp(config, pw, ph);
        bool visible = false;
        for (int i = 3; i < mark.Pixels.Length; i += 4) if (mark.Pixels[i] > 0) { visible = true; break; }
        if (!visible) return null;
        double xs = pageWidth / pw, ys = pageHeight / ph;
        double w = mark.Width * xs, h = mark.Height * ys;
        double x0 = (pageWidth - w) / 2, y0 = (pageHeight - h) / 2;
        return new WatermarkStamp(ToBgra(mark), mark.Width, mark.Height, x0, y0, x0 + w, y0 + h);
    }

    /// <summary>The same stamp placed for a page of <paramref name="pageWidth"/> x <paramref name="pageHeight"/>
    /// points (pages whose sizes round to the same hundredth share one picture, as in the Tk version's plan).</summary>
    public static WatermarkStamp ForPageRect(WatermarkStamp stamp, double pageWidth, double pageHeight)
    {
        if (!(double.IsFinite(pageWidth) && double.IsFinite(pageHeight) && pageWidth > 0 && pageHeight > 0))
            throw new CollectionException("BAD_ARGUMENT", "page size");
        int pw = Math.Min(1100, Math.Max(320, (int)Math.Round(pageWidth * 1.6, MidpointRounding.ToEven)));
        int ph = Math.Min(1500, Math.Max(320, (int)Math.Round(pageHeight * 1.6, MidpointRounding.ToEven)));
        double w = stamp.PixelWidth * (pageWidth / pw), h = stamp.PixelHeight * (pageHeight / ph);
        double x0 = (pageWidth - w) / 2, y0 = (pageHeight - h) / 2;
        return stamp with { X0 = x0, Y0 = y0, X1 = x0 + w, Y1 = y0 + h };
    }

    /// <summary>build_plan's under(): the stamp resized (LANCZOS) to its box at <paramref name="scale"/> pixels per
    /// point and alpha-composited onto <paramref name="page"/> (an opaque BGRA page picture, changed in place).</summary>
    internal static void DrawOnto(SKBitmap page, WatermarkStamp stamp, double scale)
    {
        int bx0 = PyRound(stamp.X0 * scale), by0 = PyRound(stamp.Y0 * scale), bx1 = PyRound(stamp.X1 * scale), by1 = PyRound(stamp.Y1 * scale);
        int sw = Math.Max(1, bx1 - bx0), sh = Math.Max(1, by1 - by0);
        var rgba = new byte[stamp.Bgra.Length];
        for (int i = 0; i < rgba.Length; i += 4)
        {
            rgba[i] = stamp.Bgra[i + 2];
            rgba[i + 1] = stamp.Bgra[i + 1];
            rgba[i + 2] = stamp.Bgra[i];
            rgba[i + 3] = stamp.Bgra[i + 3];
        }
        var mark = Resize(new Rgba(rgba, stamp.PixelWidth, stamp.PixelHeight), sw, sh);
        if (page.ColorType != SKColorType.Bgra8888) throw new CollectionException("BAD_ARGUMENT", "page picture");
        int pw = page.Width, ph = page.Height;
        var px = new byte[pw * ph * 4];
        Marshal.Copy(page.GetPixels(), px, 0, px.Length);
        for (int y = 0; y < sh; y++)
        {
            int ty = by0 + y;
            if (ty < 0 || ty >= ph) continue;
            for (int x = 0; x < sw; x++)
            {
                int tx = bx0 + x;
                if (tx < 0 || tx >= pw) continue;
                int s = (y * sw + x) * 4, d = (ty * pw + tx) * 4;
                int a = mark.Pixels[s + 3];
                if (a == 0) continue;
                // Pillow's alpha_composite over an opaque picture
                px[d] = (byte)((mark.Pixels[s + 2] * a + px[d] * (255 - a) + 127) / 255);
                px[d + 1] = (byte)((mark.Pixels[s + 1] * a + px[d + 1] * (255 - a) + 127) / 255);
                px[d + 2] = (byte)((mark.Pixels[s] * a + px[d + 2] * (255 - a) + 127) / 255);
            }
        }
        Marshal.Copy(px, 0, page.GetPixels(), px.Length);
    }

    /// <summary>watermark_on_image: the preview of a page picture with the watermark in its centre (a new bitmap;
    /// <paramref name="page"/> is not changed). Without an active watermark, a copy of the page.</summary>
    public static SKBitmap OnImage(SKBitmap page, WatermarkConfig config)
    {
        var copy = page.Copy(SKColorType.Bgra8888) ?? throw new CollectionException("BAD_ARGUMENT", "page picture");
        if (!config.Active) return copy;
        var mark = Stamp(config, page.Width, page.Height);
        using var image = SKImage.FromPixelCopy(new SKImageInfo(mark.Width, mark.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul), mark.Pixels);
        using var canvas = new SKCanvas(copy);
        canvas.DrawImage(image, (page.Width - mark.Width) / 2, (page.Height - mark.Height) / 2);
        canvas.Flush();
        return copy;
    }

    // ------------------------------------------------------------------ _rotated_stamp
    /// <summary>RGBA (straight) pixels, row by row.</summary>
    internal sealed record Rgba(byte[] Pixels, int Width, int Height);

    /// <summary>_rotated_stamp for a canvas of <paramref name="targetWidth"/> x <paramref name="targetHeight"/> pixels.</summary>
    internal static Rgba Stamp(WatermarkConfig config, int targetWidth, int targetHeight)
    {
        var c = config.Normalized();
        var image = Thumbnail(Load(c.ImagePath), SourceMax);
        if (c.ColorMode == "gray") image = Gray(image);
        int width = Math.Max(1, PyRound(targetWidth * c.SizePercent / 100.0));
        int height = Math.Max(1, PyRound(image.Height * (double)width / Math.Max(1, image.Width)));
        int limit = Math.Max(1, PyRound(targetHeight * .68));
        if (height > limit)
        {
            width = Math.Max(1, PyRound(width * (double)limit / height));
            height = limit;
        }
        image = Resize(image, width, height);
        if (c.Angle != 0) image = Rotate(image, c.Angle);
        double factor = Math.Min(1.0, Math.Min(.88 * targetWidth / Math.Max(1, image.Width), .88 * targetHeight / Math.Max(1, image.Height)));
        if (factor < 1)
            image = Resize(image, Math.Max(1, (int)(image.Width * factor)), Math.Max(1, (int)(image.Height * factor)));
        if (c.Opacity < 100)
        {
            var p = (byte[])image.Pixels.Clone();
            for (int i = 3; i < p.Length; i += 4) p[i] = (byte)(int)(p[i] * c.Opacity / 100.0);
            image = image with { Pixels = p };
        }
        return image;
    }

    private static int PyRound(double v) => (int)Math.Round(v, MidpointRounding.ToEven);

    /// <summary>The first frame with its EXIF orientation applied, as RGBA.</summary>
    private static Rgba Load(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            throw new CollectionException("WATERMARK_IMAGE_MISSING", Path.GetFileName(path ?? ""));
        var d = ImageDecoder.Decode(path, null);
        int n = d.Width * d.Height;
        var rgba = new byte[n * 4];
        if (d.Kind == "bgra")
        {
            for (int i = 0; i < n; i++)
            {
                rgba[i * 4] = d.Pixels[i * 4 + 2];
                rgba[i * 4 + 1] = d.Pixels[i * 4 + 1];
                rgba[i * 4 + 2] = d.Pixels[i * 4];
                rgba[i * 4 + 3] = d.Pixels[i * 4 + 3];
            }
        }
        else
        {
            for (int i = 0; i < n; i++)
            {
                rgba[i * 4] = d.Pixels[i * 3 + 2];
                rgba[i * 4 + 1] = d.Pixels[i * 3 + 1];
                rgba[i * 4 + 2] = d.Pixels[i * 3];
                rgba[i * 4 + 3] = 255;
            }
        }
        return new Rgba(rgba, d.Width, d.Height);
    }

    /// <summary>Image.thumbnail((max, max), LANCZOS) without the JPEG draft step.</summary>
    private static Rgba Thumbnail(Rgba im, int max)
    {
        if (max >= im.Width && max >= im.Height) return im;
        double aspect = im.Width / (double)im.Height;
        int x = max, y = max;
        if (x / (double)y >= aspect)
        {
            double v = y * aspect;
            x = Math.Max(1, new[] { (int)Math.Floor(v), (int)Math.Ceiling(v) }.OrderBy(n => Math.Abs(aspect - n / (double)y)).First());
        }
        else
        {
            double v = x / aspect;
            y = Math.Max(1, new[] { (int)Math.Floor(v), (int)Math.Ceiling(v) }.OrderBy(n => n == 0 ? 0 : Math.Abs(aspect - x / (double)n)).First());
        }
        return Resize(im, x, y);
    }

    /// <summary>ImageOps.grayscale (Pillow's L = 0.299 R + 0.587 G + 0.114 B in fixed point), alpha kept.</summary>
    private static Rgba Gray(Rgba im)
    {
        var p = (byte[])im.Pixels.Clone();
        for (int i = 0; i < p.Length; i += 4)
        {
            byte l = (byte)((p[i] * 19595 + p[i + 1] * 38470 + p[i + 2] * 7471 + 0x8000) >> 16);
            p[i] = p[i + 1] = p[i + 2] = l;
        }
        return im with { Pixels = p };
    }

    // ------------------------------------------------------------------ Pillow's premultiplied conversions
    private static byte[] Premultiply(byte[] rgba)
    {
        var p = new byte[rgba.Length];
        for (int i = 0; i < rgba.Length; i += 4)
        {
            int a = rgba[i + 3];
            for (int k = 0; k < 3; k++)
            {
                int t = rgba[i + k] * a + 128;
                p[i + k] = (byte)(((t >> 8) + t) >> 8);
            }
            p[i + 3] = (byte)a;
        }
        return p;
    }

    private static byte[] Unpremultiply(byte[] rgba)
    {
        var p = new byte[rgba.Length];
        for (int i = 0; i < rgba.Length; i += 4)
        {
            int a = rgba[i + 3];
            for (int k = 0; k < 3; k++)
                p[i + k] = a is 255 or 0 ? rgba[i + k] : (byte)Math.Min(255, 255 * rgba[i + k] / a);
            p[i + 3] = (byte)a;
        }
        return p;
    }

    // ------------------------------------------------------------------ Image.resize(LANCZOS)
    private const int PrecisionBits = 32 - 8 - 2;

    private static double Lanczos(double x)
    {
        static double Sinc(double v) => v == 0 ? 1.0 : Math.Sin(Math.PI * v) / (Math.PI * v);
        return x is > -3.0 and < 3.0 ? Sinc(x) * Sinc(x / 3.0) : 0.0;
    }

    /// <summary>Pillow's precompute_coeffs + normalize_coeffs_8bpc for one axis.</summary>
    private static (int[] Bounds, int[] Coeffs, int Size) Coefficients(int inSize, int outSize)
    {
        double scale = inSize / (double)outSize;
        double filterscale = Math.Max(scale, 1.0);
        double support = 3.0 * filterscale;
        int ksize = (int)Math.Ceiling(support) * 2 + 1;
        var bounds = new int[outSize * 2];
        var coeffs = new int[outSize * ksize];
        var k = new double[ksize];
        for (int xx = 0; xx < outSize; xx++)
        {
            double center = (xx + 0.5) * scale;
            double ss = 1.0 / filterscale;
            int xmin = (int)(center - support + 0.5);
            if (xmin < 0) xmin = 0;
            int xmax = (int)(center + support + 0.5);
            if (xmax > inSize) xmax = inSize;
            xmax -= xmin;
            double ww = 0;
            for (int x = 0; x < xmax; x++)
            {
                double w = Lanczos((x + xmin - center + 0.5) * ss);
                k[x] = w;
                ww += w;
            }
            for (int x = 0; x < xmax; x++)
            {
                double v = ww != 0 ? k[x] / ww : k[x];
                coeffs[xx * ksize + x] = v < 0 ? (int)(-0.5 + v * (1 << PrecisionBits)) : (int)(0.5 + v * (1 << PrecisionBits));
            }
            bounds[xx * 2] = xmin;
            bounds[xx * 2 + 1] = xmax;
        }
        return (bounds, coeffs, ksize);
    }

    private static byte Clip8(long v)
    {
        long r = v >> PrecisionBits;
        return r < 0 ? (byte)0 : r > 255 ? (byte)255 : (byte)r;
    }

    /// <summary>Image.resize(size, LANCZOS) of an RGBA picture: premultiplied, horizontal pass then vertical, 8-bit
    /// between the passes (Pillow's ImagingResample).</summary>
    private static Rgba Resize(Rgba im, int nw, int nh)
    {
        if (nw == im.Width && nh == im.Height) return im;
        byte[] src = Premultiply(im.Pixels);
        int w = im.Width, h = im.Height;
        if (nw != w)
        {
            var (b, c, ks) = Coefficients(w, nw);
            var dst = new byte[nw * h * 4];
            for (int y = 0; y < h; y++)
                for (int xx = 0; xx < nw; xx++)
                {
                    int xmin = b[xx * 2], xmax = b[xx * 2 + 1];
                    for (int ch = 0; ch < 4; ch++)
                    {
                        long ss = 1L << (PrecisionBits - 1);
                        for (int x = 0; x < xmax; x++) ss += (long)src[(y * w + x + xmin) * 4 + ch] * c[xx * ks + x];
                        dst[(y * nw + xx) * 4 + ch] = Clip8(ss);
                    }
                }
            src = dst;
            w = nw;
        }
        if (nh != h)
        {
            var (b, c, ks) = Coefficients(h, nh);
            var dst = new byte[w * nh * 4];
            for (int yy = 0; yy < nh; yy++)
            {
                int ymin = b[yy * 2], ymax = b[yy * 2 + 1];
                for (int x = 0; x < w; x++)
                    for (int ch = 0; ch < 4; ch++)
                    {
                        long ss = 1L << (PrecisionBits - 1);
                        for (int y = 0; y < ymax; y++) ss += (long)src[((y + ymin) * w + x) * 4 + ch] * c[yy * ks + y];
                        dst[(yy * w + x) * 4 + ch] = Clip8(ss);
                    }
            }
            src = dst;
            h = nh;
        }
        return new Rgba(Unpremultiply(src), w, h);
    }

    // ------------------------------------------------------------------ Image.rotate(angle, expand=True, BICUBIC)
    /// <summary>Counterclockwise by <paramref name="degrees"/>; 90 / 180 / 270 are exact transposes, other angles an
    /// affine transform with Pillow's bicubic filter (premultiplied, edges as Pillow treats them).</summary>
    private static Rgba Rotate(Rgba im, int degrees)
    {
        double angle = ((degrees % 360) + 360) % 360;
        int w = im.Width, h = im.Height;
        if (angle == 0) return im;
        if (angle is 90 or 180 or 270) return Transpose(im, (int)angle);
        double rad = -angle * Math.PI / 180.0;
        double[] m = [Math.Round(Math.Cos(rad), 15), Math.Round(Math.Sin(rad), 15), 0.0, Math.Round(-Math.Sin(rad), 15), Math.Round(Math.Cos(rad), 15), 0.0];
        (double, double) T(double x, double y) => (m[0] * x + m[1] * y + m[2], m[3] * x + m[4] * y + m[5]);
        double cx = w / 2.0, cy = h / 2.0;
        (m[2], m[5]) = T(-cx, -cy);
        m[2] += cx;
        m[5] += cy;
        var xs = new List<double>();
        var ys = new List<double>();
        foreach (var (x, y) in new[] { (0.0, 0.0), (w, 0.0), (w, h), (0.0, h) })
        {
            var (tx, ty) = T(x, y);
            xs.Add(tx);
            ys.Add(ty);
        }
        int nw = (int)(Math.Ceiling(xs.Max()) - Math.Floor(xs.Min()));
        int nh = (int)(Math.Ceiling(ys.Max()) - Math.Floor(ys.Min()));
        (m[2], m[5]) = T(-(nw - w) / 2.0, -(nh - h) / 2.0);

        byte[] src = Premultiply(im.Pixels);
        var dst = new byte[nw * nh * 4];
        var v = new double[4];
        for (int oy = 0; oy < nh; oy++)
            for (int ox = 0; ox < nw; ox++)
            {
                double xin = m[0] * (ox + 0.5) + m[1] * (oy + 0.5) + m[2];
                double yin = m[3] * (ox + 0.5) + m[4] * (oy + 0.5) + m[5];
                if (xin < 0.0 || xin >= w || yin < 0.0 || yin >= h) continue;
                xin -= 0.5;
                yin -= 0.5;
                int x = (int)Math.Floor(xin), y = (int)Math.Floor(yin);
                double dx = xin - x, dy = yin - y;
                x--;
                y--;
                int x0 = Math.Clamp(x, 0, w - 1), x1 = Math.Clamp(x + 1, 0, w - 1), x2 = Math.Clamp(x + 2, 0, w - 1), x3 = Math.Clamp(x + 3, 0, w - 1);
                for (int ch = 0; ch < 4; ch++)
                {
                    for (int r = 0; r < 4; r++)
                    {
                        int row = y + r;
                        if (r == 0) row = Math.Clamp(row, 0, h - 1);
                        else if (row < 0 || row >= h) { v[r] = 0; continue; }
                        int o = row * w;
                        v[r] = Cubic(src[(o + x0) * 4 + ch], src[(o + x1) * 4 + ch], src[(o + x2) * 4 + ch], src[(o + x3) * 4 + ch], dx);
                    }
                    double val = Cubic(v[0], v[1], v[2], v[3], dy);
                    dst[(oy * nw + ox) * 4 + ch] = val <= 0.0 ? (byte)0 : val >= 255.0 ? (byte)255 : (byte)val;
                }
            }
        return new Rgba(Unpremultiply(dst), nw, nh);
    }

    private static double Cubic(double v1, double v2, double v3, double v4, double d)
    {
        double p1 = v2, p2 = -v1 + v3, p3 = 2 * (v1 - v2) + v3 - v4, p4 = -v1 + v2 - v3 + v4;
        return p1 + d * (p2 + d * (p3 + d * p4));
    }

    /// <summary>Counterclockwise by 90, 180 or 270 degrees (Image.transpose).</summary>
    private static Rgba Transpose(Rgba im, int angle)
    {
        int w = im.Width, h = im.Height;
        int nw = angle == 180 ? w : h, nh = angle == 180 ? h : w;
        var dst = new byte[im.Pixels.Length];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                (int tx, int ty) = angle switch
                {
                    90 => (y, w - 1 - x),
                    180 => (w - 1 - x, h - 1 - y),
                    _ => (h - 1 - y, x),
                };
                Buffer.BlockCopy(im.Pixels, (y * w + x) * 4, dst, (ty * nw + tx) * 4, 4);
            }
        return new Rgba(dst, nw, nh);
    }

    private static byte[] ToBgra(Rgba im)
    {
        var p = new byte[im.Pixels.Length];
        for (int i = 0; i < p.Length; i += 4)
        {
            p[i] = im.Pixels[i + 2];
            p[i + 1] = im.Pixels[i + 1];
            p[i + 2] = im.Pixels[i];
            p[i + 3] = im.Pixels[i + 3];
        }
        return p;
    }
}
