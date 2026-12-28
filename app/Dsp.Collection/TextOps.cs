using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using SkiaSharp;

namespace DuplexScanPDF.Collection;

/// <summary>A text object drawn as a picture (E-D3 A): <see cref="Bgra"/> is <see cref="PixelWidth"/> x
/// <see cref="PixelHeight"/> unpremultiplied BGRA, cropped to the pixels that have ink (or background), and
/// (<see cref="X0"/>, <see cref="Y0"/>)-(<see cref="X1"/>, <see cref="Y1"/>) is where it goes on the page, in points.</summary>
public sealed record TextStamp(int PixelWidth, int PixelHeight, byte[] Bgra, double X0, double Y0, double X1, double Y1);

/// <summary>S4.3a: text objects, the Tk version's export_plan (_text_ops, is_native_supported, _invisible_text_ops,
/// _text_size, helvetica_width) and annotation_utils.render_object for text. Printable ASCII text without a background
/// or an angle is the engine's Helvetica text; any other text is a picture (drawn here with Skia and a system font,
/// E-D3 A) plus invisible text so that it can be searched and copied (D38, D42).
/// app/Collection.Tests E5, E6 compare them with tools/s43_reference.py.</summary>
public static class TextOps
{
    // Helvetica advance widths (Adobe AFM, 1/1000 em) of printable ASCII 32..126: export_plan._HELV.
    private static readonly int[] Helv =
    [
        278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278,
        556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556,
        1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778,
        667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556,
        333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556,
        556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584,
    ];

    /// <summary>is_ascii_text: not empty and only printable ASCII (space to ~).</summary>
    public static bool IsAscii(string? text) => !string.IsNullOrEmpty(text) && text.All(c => c is >= ' ' and <= '~');

    /// <summary>helvetica_width: points that printable ASCII <paramref name="text"/> takes in Helvetica at <paramref name="size"/>.</summary>
    public static double HelveticaWidth(string text, double size) => text.Sum(c => Helv[c - 32]) * size / 1000.0;

    /// <summary>is_native_supported for a text: the engine writes it as text (ASCII, no background, no angle).</summary>
    public static bool IsNative(PageObject a) => a.Kind == "text" && IsAscii(a.Text) && a.Background.Length == 0 && a.Angle == 0;

    /// <summary>_text_size: the font size in points on a page of <paramref name="pageWidth"/> x <paramref name="pageHeight"/>.</summary>
    public static double Size(PageObject a, double pageWidth, double pageHeight) =>
        Math.Max(6, Math.Min(a.FontSize * Math.Min(pageWidth, pageHeight) / 650, a.H * pageHeight * .72));

    /// <summary>_text_ops: one Helvetica "text" operation, made smaller to fit 98% of the box width; null when the
    /// text is not <see cref="IsNative"/> or would be smaller than 4 points.</summary>
    public static JsonArray? For(PageObject a, double pageWidth, double pageHeight)
    {
        if (!IsNative(a)) return null;
        double W = pageWidth, H = pageHeight;
        double cx = a.X * W, cy = a.Y * H, w = a.W * W, h = a.H * H;
        double size = Size(a, W, H);
        double natural = HelveticaWidth(a.Text, size);
        if (natural > w * .98) size *= w * .98 / Math.Max(natural, 1);
        if (size < 4) return null;
        double[] color = ShapeOps.ParseRgb(a.TextColor) ?? [0.0, 0.0, 0.0];
        return
        [
            new JsonObject
            {
                ["Kind"] = "text",
                ["Text"] = a.Text,
                ["X"] = cx - w / 2 + w * .018,
                ["Y"] = cy - h / 2 + Math.Max(size * .98, h * .07),
                ["Size"] = size,
                ["Color"] = new JsonArray { color[0], color[1], color[2], a.Opacity / 100.0 },
            },
        ];
    }

    /// <summary>_invisible_text_ops: one invisible line of text per non-empty line, where the picture shows it.</summary>
    public static JsonArray Invisible(PageObject a, double pageWidth, double pageHeight)
    {
        var ops = new JsonArray();
        if (a.Kind != "text" || string.IsNullOrWhiteSpace(a.Text)) return ops;
        double W = pageWidth, H = pageHeight;
        double cx = a.X * W, cy = a.Y * H, w = a.W * W, h = a.H * H;
        var lines = a.Text.Split('\n');
        double size = Math.Max(4.0, Math.Min(Size(a, W, H), h / Math.Max(1, lines.Length)));
        for (int i = 0; i < lines.Length; i++)
        {
            string line = PyStrip(lines[i]);
            if (line.Length == 0) continue;
            var (x, y) = TransformXy(cx, cy, -w / 2 + w * .018, -h / 2 + size * (i + .98), a.Angle);
            ops.Add(new JsonObject
            {
                ["Kind"] = "invisible",
                ["Text"] = line,
                ["X"] = x,
                ["Y"] = y,
                ["Size"] = size,
                ["Width"] = Math.Max(1.0, w * .964),
                ["Angle"] = -(double)a.Angle,
            });
        }
        return ops;
    }

    /// <summary>str.strip(): Python's whitespace, which is char.IsWhiteSpace plus the four separators below 0x20.</summary>
    private static string PyStrip(string s) => s.Trim().Trim('\x1c', '\x1d', '\x1e', '\x1f').Trim();

    /// <summary>export_plan._transform_xy.</summary>
    internal static (double X, double Y) TransformXy(double cx, double cy, double x, double y, int angle)
    {
        if (angle == 0) return (cx + x, cy + y);
        double t = angle * Math.PI / 180.0, cs = Math.Cos(t), sn = Math.Sin(t);
        return (cx + x * cs - y * sn, cy + x * sn + y * cs);
    }

    /// <summary>The pixels per point of a page picture of objects (annotation_overlay: at most 2, longest side 1800).</summary>
    public static double OverlayScale(double pageWidth, double pageHeight) =>
        double.IsFinite(pageWidth) && double.IsFinite(pageHeight) && pageWidth > 0 && pageHeight > 0
            ? Math.Min(2.0, 1800 / Math.Max(pageWidth, pageHeight))
            : throw new CollectionException("BAD_ARGUMENT", "page size");

    /// <summary>The Tk version's _font_for: the families it knows, else Microsoft JhengHei (which also has Latin
    /// letters); system fonts only (S4_3A_EDIT_SPEC 5).</summary>
    internal static SKTypeface Typeface(string family, string text)
    {
        string name = family is "Microsoft JhengHei" or "Microsoft YaHei" or "Arial" or "Consolas" or "SimSun" ? family : "Microsoft JhengHei";
        var face = SKTypeface.FromFamilyName(name);
        if (face is not null && text.All(ch => char.IsWhiteSpace(ch) || char.IsSurrogate(ch) || face.ContainsGlyph(ch))) return face;
        foreach (string fallback in new[] { "Microsoft JhengHei", "Arial" })
        {
            var f = SKTypeface.FromFamilyName(fallback);
            if (f is not null && string.Equals(f.FamilyName, fallback, StringComparison.OrdinalIgnoreCase)) return f;
        }
        return face ?? SKTypeface.Default;
    }

    /// <summary>render_object for a text, then cropped to its visible pixels (_text_stamp_ops): the box is
    /// <c>W x H x OverlayScale</c> pixels filled with the background, the text drawn from 1.8% of the width and 1% of
    /// the height with the font size scaled as on the page (size x short side / 650) and 2 pixels between lines,
    /// the opacity applied, turned by the angle about its centre. Null when nothing is visible.</summary>
    public static TextStamp? Stamp(PageObject a, double pageWidth, double pageHeight) =>
        StampWith(a, pageWidth, pageHeight, (canvas, o, w, h, pw, ph, alpha) =>
        {
            if (ShapeOps.ParseRgb(o.Background) is { } bg)
            {
                using var fill = new SKPaint { Color = new SKColor((byte)Math.Round(bg[0] * 255), (byte)Math.Round(bg[1] * 255), (byte)Math.Round(bg[2] * 255), alpha) };
                canvas.DrawRect(0, 0, w, h, fill);
            }
            double[] tc = ShapeOps.ParseRgb(o.TextColor) ?? [0.0, 0.0, 0.0];
            using var typeface = Typeface(o.FontFamily, o.Text);
            using var font = new SKFont(typeface, Math.Max(6, (int)(o.FontSize * Math.Min(pw, ph) / 650.0))) { Edging = SKFontEdging.Antialias };
            using var paint = new SKPaint
            {
                IsAntialias = true,
                Color = new SKColor((byte)Math.Round(tc[0] * 255), (byte)Math.Round(tc[1] * 255), (byte)Math.Round(tc[2] * 255), alpha),
            };
            var metrics = font.Metrics;
            float lineHeight = -metrics.Ascent + metrics.Descent + 2;
            float x = (float)Math.Max(1, w * .018), y = (float)Math.Max(1, h * .01) - metrics.Ascent;
            foreach (string line in o.Text.Split('\n'))
            {
                canvas.DrawText(line, x, y, SKTextAlign.Left, font, paint);
                y += lineHeight;
            }
        });

    /// <summary>The picture of an object drawn by <paramref name="draw"/> (canvas at the box's top left, the clamped
    /// object, box width and height, page picture width and height in pixels, the opacity as alpha), turned by the
    /// angle about its centre, placed with its centre on the object's centre and cropped to the visible pixels on
    /// the page (render_object / annotation_overlay). S4.14a: shared by text and formula objects.</summary>
    internal static TextStamp? StampWith(PageObject a, double pageWidth, double pageHeight, Action<SKCanvas, PageObject, int, int, int, int, byte> draw)
    {
        a = a.Clamped();
        double scale = OverlayScale(pageWidth, pageHeight);
        int pw = Math.Max(1, (int)(pageWidth * scale)), ph = Math.Max(1, (int)(pageHeight * scale));
        int w = Math.Max(6, (int)(a.W * pw)), h = Math.Max(6, (int)(a.H * ph));
        if (Math.Max(w, h) > 3000)
        {
            double t = 3000.0 / Math.Max(w, h);
            w = Math.Max(6, (int)(w * t));
            h = Math.Max(6, (int)(h * t));
        }
        int angle = (a.Angle % 360 + 360) % 360;
        double rad = angle * Math.PI / 180, cos = Math.Abs(Math.Cos(rad)), sin = Math.Abs(Math.Sin(rad));
        int lw = angle == 0 ? w : (int)Math.Ceiling(w * cos + h * sin - 1e-9);
        int lh = angle == 0 ? h : (int)Math.Ceiling(w * sin + h * cos - 1e-9);

        var info = new SKImageInfo(lw, lh, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        if (surface is null) return null;
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        canvas.Translate(lw / 2f, lh / 2f);
        canvas.RotateDegrees(angle);
        canvas.Translate(-w / 2f, -h / 2f);
        byte alpha = (byte)Math.Round(255 * a.Opacity / 100.0);
        draw(canvas, a, w, h, pw, ph, alpha);
        canvas.Flush();

        using var image = surface.Snapshot();
        var plainInfo = new SKImageInfo(lw, lh, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        var pixels = new byte[lw * lh * 4];
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try { image.ReadPixels(plainInfo, handle.AddrOfPinnedObject(), lw * 4, 0, 0); }
        finally { handle.Free(); }

        // the layer is placed with its centre on the object's centre (render_object / annotation_overlay) and
        // what falls outside the page is cut off
        double lx = PyRoundHalfEven(a.X * pw - lw / 2.0), ly = PyRoundHalfEven(a.Y * ph - lh / 2.0);
        int x0 = lw, y0 = lh, x1 = -1, y1 = -1;
        for (int py = Math.Max(0, (int)-ly); py < Math.Min(lh, ph - (int)ly); py++)
            for (int px = Math.Max(0, (int)-lx); px < Math.Min(lw, pw - (int)lx); px++)
                if (pixels[(py * lw + px) * 4 + 3] != 0)
                {
                    if (px < x0) x0 = px;
                    if (px > x1) x1 = px;
                    if (py < y0) y0 = py;
                    if (py > y1) y1 = py;
                }
        if (x1 < 0) return null;
        int cw = x1 - x0 + 1, ch = y1 - y0 + 1;
        var crop = new byte[cw * ch * 4];
        for (int py = 0; py < ch; py++)
            Buffer.BlockCopy(pixels, ((y0 + py) * lw + x0) * 4, crop, py * cw * 4, cw * 4);
        double sx = pw / pageWidth, sy = ph / pageHeight;
        return new TextStamp(cw, ch, crop, (lx + x0) / sx, (ly + y0) / sy, (lx + x1 + 1) / sx, (ly + y1 + 1) / sy);
    }

    private static double PyRoundHalfEven(double v) => Math.Round(v, MidpointRounding.ToEven);
}
