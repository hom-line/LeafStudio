using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SkiaSharp;

namespace DuplexScanPDF.Collection;

/// <summary>S4.3c1: header, footer and page numbers as an export option (dsp_core.header_footer, A5c / D50).
/// <paramref name="Texts"/>: position (<see cref="HeaderFooter.Positions"/>) -> template; <paramref name="Size"/> and
/// <paramref name="Margin"/> in points; <paramref name="Pages"/> all | odd | even; <paramref name="Color"/> r, g, b in 0..1.
/// Use <see cref="Normalized"/> (or <see cref="HeaderFooter.FromJson"/>) before trusting the values.</summary>
public sealed record HeaderFooterConfig(bool Enabled, IReadOnlyDictionary<string, string> Texts, double Size = 10.0,
    double Margin = 28.0, bool SkipFirst = false, string Pages = "all", IReadOnlyList<double>? Color = null)
{
    public static HeaderFooterConfig Off { get; } = new(false, new Dictionary<string, string>());

    /// <summary>HeaderFooter.normalized: known positions with a non-blank template (at most 200 characters each),
    /// size 6-36 pt, margin 6-144 pt, pages all / odd / even, colour channels clamped to 0..1.</summary>
    public HeaderFooterConfig Normalized()
    {
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string p in HeaderFooter.Positions)
        {
            string t = Texts is not null && Texts.TryGetValue(p, out var v) ? v ?? "" : "";
            if (HeaderFooter.PyStrip(t).Length > 0) texts[p] = HeaderFooter.Head(t, HeaderFooter.MaxTemplate);
        }
        double size = double.IsFinite(Size) ? Math.Min(HeaderFooter.MaxSize, Math.Max(HeaderFooter.MinSize, Size)) : 10.0;
        double margin = double.IsFinite(Margin) ? Math.Min(HeaderFooter.MaxMargin, Math.Max(HeaderFooter.MinMargin, Margin)) : 28.0;
        var c = (Color ?? []).Concat([0.0, 0.0, 0.0]).Take(3).Select(v => double.IsFinite(v) ? Math.Min(1.0, Math.Max(0.0, v)) : 0.0).ToArray();
        return new HeaderFooterConfig(Enabled, texts, size, margin, SkipFirst, HeaderFooter.PageSets.Contains(Pages) ? Pages : "all", c);
    }

    /// <summary>Switched on and with at least one text.</summary>
    public bool Active
    {
        get { var n = Normalized(); return n.Enabled && n.Texts.Count > 0; }
    }
}

/// <summary>dsp_core.header_footer: six places (top / bottom x left / centre / right), each a template with
/// {page}, {totalPages}, {fileName}, {date}. Printable ASCII is Helvetica <c>text</c>; anything else is a picture of
/// the line drawn with the Windows system font Microsoft JhengHei (msjh.ttc) plus <c>invisible</c> text on the same
/// baseline (searchable, copyable), as the Tk version's translated text (D44, D50). Pure planning: the only I/O is
/// reading that system font.</summary>
public static partial class HeaderFooter
{
    public static readonly IReadOnlyList<string> Positions = ["top-left", "top-center", "top-right", "bottom-left", "bottom-center", "bottom-right"];
    public static readonly IReadOnlyList<string> PageSets = ["all", "odd", "even"];
    public static readonly IReadOnlyDictionary<string, string> PositionLabels = new Dictionary<string, string>
    {
        ["top-left"] = "頁首左", ["top-center"] = "頁首中", ["top-right"] = "頁首右",
        ["bottom-left"] = "頁尾左", ["bottom-center"] = "頁尾中", ["bottom-right"] = "頁尾右",
    };
    public static readonly IReadOnlyDictionary<string, string> PageSetLabels = new Dictionary<string, string>
    {
        ["all"] = "每一頁", ["odd"] = "只有奇數頁", ["even"] = "只有偶數頁",
    };
    public const double MinSize = 6.0, MaxSize = 36.0, MinMargin = 6.0, MaxMargin = 144.0;
    public const int MaxTemplate = 200;
    public const string PageNumberTemplate = "{page} / {totalPages}";
    private const double Ascent = 0.9, Descent = 0.22;
    private const double StampDpi = 300.0, MaxStampPixels = 6_000_000.0, MeasurePx = 200.0;

    /// <summary>The English texts of i18n_en for the labels above and the summary.</summary>
    public static readonly IReadOnlyDictionary<string, string> English = new Dictionary<string, string>
    {
        ["頁首頁尾／頁碼：未啟用"] = "Header / footer / page numbers: off",
        ["、"] = ", ",
        ["頁首左"] = "Header left", ["頁首中"] = "Header centre", ["頁首右"] = "Header right",
        ["頁尾左"] = "Footer left", ["頁尾中"] = "Footer centre", ["頁尾右"] = "Footer right",
        ["每一頁"] = "Every page", ["只有奇數頁"] = "Odd pages only", ["只有偶數頁"] = "Even pages only",
        ["第一頁不加"] = "not on the first page",
        ["頁首頁尾／頁碼：%s（%g pt，%s）"] = "Header / footer / page numbers: %s (%g pt, %s)",
    };

    /// <summary>S6.59 (M3 A): the (Chinese, English) texts above, for the language files.</summary>
    public static IEnumerable<(string Zh, string En)> Phrases() => English.Select(p => (p.Key, p.Value));

    [GeneratedRegex(@"\{(page|totalPages|fileName|date)\}")]
    private static partial Regex Placeholder();

    /// <summary>Today as the Tk version writes {date} (ISO, local time).</summary>
    public static string Today() => DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>expand: the placeholders filled in one pass; anything else stays as typed.</summary>
    public static string Expand(string template, int page, int total, string fileName = "", string date = "") =>
        Placeholder().Replace(template ?? "", m => m.Groups[1].Value switch
        {
            "page" => page.ToString(CultureInfo.InvariantCulture),
            "totalPages" => total.ToString(CultureInfo.InvariantCulture),
            "fileName" => fileName ?? "",
            _ => date ?? "",
        });

    /// <summary>applies: <paramref name="page"/> is the 1-based page number in the exported file.</summary>
    public static bool Applies(HeaderFooterConfig config, int page)
    {
        var n = config.Normalized();
        if (!(n.Enabled && n.Texts.Count > 0) || (n.SkipFirst && page == 1)) return false;
        return n.Pages == "all" || (n.Pages == "odd") == (page % 2 == 1);
    }

    /// <summary>HeaderFooter.summary; <paramref name="english"/> uses the i18n_en texts.</summary>
    public static string Summary(HeaderFooterConfig config, bool english = false)
    {
        string T(string s) => english && English.TryGetValue(s, out var e) ? DuplexScanPDF.Dsp.ShellText.Pick(true, s, e) : s;
        var n = config.Normalized();
        if (!(n.Enabled && n.Texts.Count > 0)) return T("頁首頁尾／頁碼：未啟用");
        string sep = T("、");
        string where = string.Join(sep, Positions.Where(n.Texts.ContainsKey).Select(p => T(PositionLabels[p])));
        var extra = new List<string> { T(PageSetLabels[n.Pages]) };
        if (n.SkipFirst) extra.Add(T("第一頁不加"));
        string format = T("頁首頁尾／頁碼：%s（%g pt，%s）");
        int a = format.IndexOf("%s", StringComparison.Ordinal);
        int g = format.IndexOf("%g", a + 2, StringComparison.Ordinal);
        int b = format.IndexOf("%s", g + 2, StringComparison.Ordinal);
        return format[..a] + where + format[(a + 2)..g] + PyG(n.Size) + format[(g + 2)..b] + string.Join(sep, extra) + format[(b + 2)..];
    }

    /// <summary>Python's '%g' for the sizes used here (six significant digits, no trailing zeros).</summary>
    internal static string PyG(double v) => v.ToString("G6", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ settings
    /// <summary>HeaderFooter.data(): the normalized settings as stored (settings_v0_6.json "header_footer").</summary>
    public static JsonObject ToJson(HeaderFooterConfig config)
    {
        var n = config.Normalized();
        var texts = new JsonObject();
        foreach (var kv in n.Texts) texts[kv.Key] = kv.Value;
        return new JsonObject
        {
            ["enabled"] = n.Enabled,
            ["texts"] = texts,
            ["size"] = n.Size,
            ["margin"] = n.Margin,
            ["skip_first"] = n.SkipFirst,
            ["pages"] = n.Pages,
            ["color"] = new JsonArray(n.Color!.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray()),
        };
    }

    /// <summary>HeaderFooter.from_dict: anything that is not an object gives the defaults; values are read the way
    /// Python's bool(), str() and float() read them, then normalized.</summary>
    public static HeaderFooterConfig FromJson(JsonNode? node)
    {
        var d = node as JsonObject ?? [];
        bool enabled = d.TryGetPropertyValue("enabled", out var en) && PyBool(en);
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        if (d["texts"] is JsonObject t)
            foreach (var kv in t) texts[kv.Key] = PyStr(kv.Value);
        double size = d.TryGetPropertyValue("size", out var sz) ? PyFloat(sz, 10.0) : 10.0;
        double margin = d.TryGetPropertyValue("margin", out var mg) ? PyFloat(mg, 28.0) : 28.0;
        bool skip = d.TryGetPropertyValue("skip_first", out var sk) && PyBool(sk);
        string pages = d.TryGetPropertyValue("pages", out var pg) ? PyStr(pg) : "all";
        var color = new List<double>();
        if (d["color"] is JsonArray ca && ca.Count > 0)
            foreach (var c in ca) color.Add(PyFloat(c, 0.0));
        return new HeaderFooterConfig(enabled, texts, size, margin, skip, pages, color.Count > 0 ? color : null).Normalized();
    }

    private static bool PyBool(JsonNode? v) => v switch
    {
        null => false,
        JsonArray a => a.Count > 0,
        JsonObject o => o.Count > 0,
        _ => v.GetValueKind() switch
        {
            System.Text.Json.JsonValueKind.True => true,
            System.Text.Json.JsonValueKind.False => false,
            System.Text.Json.JsonValueKind.String => ((string)v!).Length > 0,
            System.Text.Json.JsonValueKind.Number => Num(v) != 0,
            _ => false,
        },
    };

    private static string PyStr(JsonNode? v) => v switch
    {
        null => "None",
        JsonValue when v.GetValueKind() == System.Text.Json.JsonValueKind.String => (string)v!,
        JsonValue when v.GetValueKind() == System.Text.Json.JsonValueKind.True => "True",
        JsonValue when v.GetValueKind() == System.Text.Json.JsonValueKind.False => "False",
        _ => v.ToJsonString(),
    };

    /// <summary>float(): numbers, booleans (1.0 / 0.0) and numeric strings; anything else is the fallback.</summary>
    private static double PyFloat(JsonNode? v, double fallback)
    {
        if (v is not JsonValue) return fallback;
        switch (v.GetValueKind())
        {
            case System.Text.Json.JsonValueKind.Number: return Num(v);
            case System.Text.Json.JsonValueKind.True: return 1.0;
            case System.Text.Json.JsonValueKind.False: return 0.0;
            case System.Text.Json.JsonValueKind.String:
                return double.TryParse(PyStrip((string)v!), NumberStyles.Float, CultureInfo.InvariantCulture, out double r) && double.IsFinite(r) ? r : fallback;
            default: return fallback;
        }
    }

    private static double Num(JsonNode v) => double.Parse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>str.strip(): Python's whitespace.</summary>
    internal static string PyStrip(string s) => s.Trim().Trim('\x1c', '\x1d', '\x1e', '\x1f').Trim();

    /// <summary>s[:n] counted in code points, as Python slices.</summary>
    internal static string Head(string s, int n)
    {
        var sb = new StringBuilder();
        int i = 0;
        foreach (var r in s.EnumerateRunes())
        {
            if (i++ == n) break;
            sb.Append(r.ToString());
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------------ page operations
    /// <summary>page_ops: the engine operations for one page of <paramref name="pageWidth"/> x
    /// <paramref name="pageHeight"/> points as displayed. A picture line calls <paramref name="addImage"/> with its
    /// pixels (BGRA, straight alpha), size and rect [x0, y0, x1, y1] in points, and puts the operation it returns.</summary>
    public static JsonArray PageOps(HeaderFooterConfig config, int page, int total, double pageWidth, double pageHeight,
        Func<byte[], int, int, double[], JsonObject> addImage, string fileName = "", string date = "")
    {
        if (!(double.IsFinite(pageWidth) && double.IsFinite(pageHeight) && pageWidth > 0 && pageHeight > 0))
            throw new CollectionException("BAD_ARGUMENT", "page size");
        var ops = new JsonArray();
        var n = config.Normalized();
        if (!Applies(n, page)) return ops;
        double W = pageWidth, H = pageHeight, size = n.Size, margin = n.Margin;
        double marginX = Math.Min(margin, W * .25), marginY = Math.Min(margin, H * .25);
        var lines = new List<(string Place, string Text)>();
        foreach (string place in Positions)
        {
            if (!n.Texts.TryGetValue(place, out var tpl)) continue;
            string text = PyStrip(Expand(tpl, page, total, fileName, date).Replace('\r', ' ').Replace('\n', ' '));
            if (text.Length > 0) lines.Add((place, text));
        }
        double gap = size * .5;
        foreach (var (place, text) in lines)
        {
            string vertical = place[..place.IndexOf('-')], horizontal = place[(place.IndexOf('-') + 1)..];
            double room = W - 2 * marginX;
            if (lines.Count(l => l.Place.StartsWith(vertical + "-", StringComparison.Ordinal)) > 1) room = (room - 2 * gap) / 3;
            bool ascii = TextOps.IsAscii(text);
            double width = ascii ? TextOps.HelveticaWidth(text, size) : Measure(text, size);
            double fit = size;
            if (width > room && room > 0) fit = size * room / width;
            if (!ascii)
            {
                fit = PictureFit(text, fit, room);
                width = Measure(text, fit);
            }
            else
            {
                width = TextOps.HelveticaWidth(text, fit);
            }
            double x = horizontal switch { "left" => marginX, "center" => (W - width) / 2, _ => W - marginX - width };
            double y = vertical == "top" ? marginY + fit * Ascent : H - marginY - fit * Descent;
            if (ascii)
            {
                ops.Add(new JsonObject
                {
                    ["Kind"] = "text", ["Text"] = text, ["X"] = x, ["Y"] = y, ["Size"] = fit,
                    ["Color"] = new JsonArray(n.Color![0], n.Color[1], n.Color[2], 1.0),
                });
            }
            else
            {
                foreach (var op in StampOps(text, y, x, fit, n.Color!, addImage)) ops.Add(op);
            }
        }
        return ops;
    }

    // ------------------------------------------------------------------ the system font (translate_pdf.TextStyle)
    private static readonly Lock FontLock = new();
    private static SKTypeface? _face;
    private static bool _faceLoaded;
    private static readonly Dictionary<int, ushort> Units = [];

    /// <summary>msjh.ttc from the Windows Fonts folder (translate_pdf.FONT_FILES['zh-TW']), else Microsoft JhengHei by
    /// name.</summary>
    internal static SKTypeface Face()
    {
        lock (FontLock)
        {
            if (!_faceLoaded)
            {
                string file = Path.Combine(Environment.GetEnvironmentVariable("WINDIR") ?? @"C:\Windows", "Fonts", "msjh.ttc");
                _face = File.Exists(file) ? SKTypeface.FromFile(file, 0) : null;
                _faceLoaded = true;
            }
            return _face ?? TextOps.Typeface("Microsoft JhengHei", "");
        }
    }

    /// <summary>The advance of each code point in font units (the font's own, unhinted).</summary>
    private static int[] AdvanceUnits(string text, out int unitsPerEm)
    {
        var face = Face();
        unitsPerEm = Math.Max(1, face.UnitsPerEm);
        using var font = new SKFont(face, unitsPerEm) { LinearMetrics = true, Subpixel = true, Hinting = SKFontHinting.None };
        var runes = text.EnumerateRunes().Select(r => r.Value).ToArray();
        var result = new int[runes.Length];
        lock (FontLock)
        {
            for (int i = 0; i < runes.Length; i++)
            {
                if (!Units.TryGetValue(runes[i], out ushort u))
                {
                    ushort glyph = font.GetGlyph(runes[i]);
                    float[] widths = font.GetGlyphWidths([glyph]);
                    u = (ushort)Math.Max(0, Math.Round(widths[0]));
                    if (Units.Count > 20000) Units.Clear();
                    Units[runes[i]] = u;
                }
                result[i] = u;
            }
        }
        return result;
    }

    /// <summary>Pillow's getlength at a whole pixel size: each advance rounded to whole pixels (FreeType's hinted
    /// advances), in pixels.</summary>
    internal static double LengthPx(string text, int px)
    {
        var units = AdvanceUnits(text, out int upem);
        double total = 0;
        foreach (int u in units) total += Math.Floor(u * (double)px / upem + 0.5);
        return total;
    }

    /// <summary>TextStyle.measure: the width in points at <paramref name="size"/>, measured at 200 px.</summary>
    internal static double Measure(string text, double size) => LengthPx(text, (int)MeasurePx) * size / MeasurePx;

    /// <summary>_picture_fit: the size whose glyphs, drawn at a whole pixel size, are no wider than the room.</summary>
    private static double PictureFit(string text, double fit, double room)
    {
        double k = StampDpi / 72.0;
        int px = Math.Max(1, (int)(fit * k));
        while (px > 1 && LengthPx(text, px) > room * k) px--;
        return Math.Min(fit, px / k);
    }

    /// <summary>translate_pdf.stamp_ops for one line: the picture (cropped to its pixels) and the invisible text.</summary>
    private static List<JsonObject> StampOps(string text, double y, double x0, double size, IReadOnlyList<double> colour,
        Func<byte[], int, int, double[], JsonObject> addImage)
    {
        var ops = new List<JsonObject>();
        double width = Measure(text, size);
        double top = y - size * 1.2, bottom = y + size * 0.45;
        double left = x0 - size * 0.15, right = x0 + width + size * 0.3;
        double k = StampDpi / 72.0;
        double area = (right - left) * (bottom - top) * k * k;
        if (area > MaxStampPixels) k *= Math.Sqrt(MaxStampPixels / area);
        int iw = Math.Max(1, (int)Math.Ceiling((right - left) * k)), ih = Math.Max(1, (int)Math.Ceiling((bottom - top) * k));
        int px = Math.Max(1, (int)Math.Round(size * k, MidpointRounding.ToEven));
        byte[] pixels = DrawLine(text, iw, ih, (float)((x0 - left) * k), (float)((y - top) * k), px, colour);
        int bx0 = iw, by0 = ih, bx1 = -1, by1 = -1;
        for (int py = 0; py < ih; py++)
            for (int pxl = 0; pxl < iw; pxl++)
                if (pixels[(py * iw + pxl) * 4 + 3] != 0)
                {
                    if (pxl < bx0) bx0 = pxl;
                    if (pxl > bx1) bx1 = pxl;
                    if (py < by0) by0 = py;
                    if (py > by1) by1 = py;
                }
        if (bx1 >= 0)
        {
            int cw = bx1 - bx0 + 1, ch = by1 - by0 + 1;
            var crop = new byte[cw * ch * 4];
            for (int py = 0; py < ch; py++) Buffer.BlockCopy(pixels, ((by0 + py) * iw + bx0) * 4, crop, py * cw * 4, cw * 4);
            ops.Add(addImage(crop, cw, ch, [left + bx0 / k, top + by0 / k, left + (bx1 + 1) / k, top + (by1 + 1) / k]));
        }
        if (PyStrip(text).Length > 0 && width > 0)
            ops.Add(new JsonObject { ["Kind"] = "invisible", ["Text"] = text, ["X"] = x0, ["Y"] = y, ["Size"] = size, ["Width"] = width });
        return ops;
    }

    /// <summary>The line drawn on a transparent picture, baseline at (<paramref name="x"/>, <paramref name="y"/>)
    /// (Pillow's anchor "ls"), glyph by glyph at whole-pixel advances; BGRA, straight alpha.</summary>
    private static byte[] DrawLine(string text, int w, int h, float x, float y, int px, IReadOnlyList<double> colour)
    {
        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info) ?? throw new CollectionException("BUILD_LIMIT", "header / footer picture");
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        var face = Face();
        using var font = new SKFont(face, px) { Edging = SKFontEdging.Antialias, Hinting = SKFontHinting.Normal, Subpixel = false };
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Color = new SKColor((byte)Math.Round(colour[0] * 255, MidpointRounding.ToEven), (byte)Math.Round(colour[1] * 255, MidpointRounding.ToEven),
                (byte)Math.Round(colour[2] * 255, MidpointRounding.ToEven), 255),
        };
        var units = AdvanceUnits(text, out int upem);
        var runes = text.EnumerateRunes().ToArray();
        float pen = x;
        for (int i = 0; i < runes.Length; i++)
        {
            canvas.DrawText(runes[i].ToString(), pen, y, SKTextAlign.Left, font, paint);
            pen += (float)Math.Floor(units[i] * (double)px / upem + 0.5);
        }
        canvas.Flush();
        using var image = surface.Snapshot();
        var plain = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        var pixels = new byte[w * h * 4];
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try { image.ReadPixels(plain, handle.AddrOfPinnedObject(), w * 4, 0, 0); }
        finally { handle.Free(); }
        return pixels;
    }
}
