using System.Text.Json.Nodes;
using DuplexScanPDF.Notes.Engine;

namespace DuplexScanPDF.Collection;

/// <summary>What <see cref="WmPlan.AnnotationChanges"/> makes of one page's objects: review-apply changes
/// ([{Action: Upsert, Spec}]), the FreeText pictures by spec id (D50), and the refused objects (id, wm_plan.REFUSED key).</summary>
public sealed record WmChanges(JsonArray Changes, IReadOnlyDictionary<string, WmPicture> Pictures, IReadOnlyList<(string Id, string Why)> Refused);

/// <summary>S4.3b (S4_3B_PDF_TOOLS_SPEC 3.1): dsp_core.wm_plan, DSP objects -> the engine's review-apply changes.
/// Pure computation. Text: printable ASCII that fits -> FreeText written by the engine in Helvetica; other text -> a
/// FreeText with a picture drawn here (<see cref="TextOps.Stamp"/>, as the export draws it) and the text in /Contents.
/// Rect / roundrect / ellipse / circle (not turned) -> Square / Circle; other shapes, turned shapes and ink -> Ink.
/// Mosaic, opaque fills, text with a background, pictures and empty text are refused: a PDF annotation can be deleted,
/// so it can never hide what is under it. app/Collection.Tests W2-W4 compare with tools/s43b_reference.py.</summary>
public static class WmPlan
{
    public const int MaxContent = 2048, MaxInkNumbers = 8192, MaxChanges = 1000, ReviewReadCap = 2000;
    public const double FontMin = 6.0, FontMax = 100.0, BorderMin = 0.25;
    /// <summary>D52: a filled shape at least this opaque hides what is under it.</summary>
    public const int CoverOpacity = 95;
    private static readonly string[] OutlineFillable = ["rect", "roundrect", "ellipse", "circle"];
    private static readonly string[] KnownShapes = ["rect", "roundrect", "ellipse", "circle", "triangle", "diamond", "arrow", "line"];

    /// <summary>wm_plan._hex: "#rgb" / "#rrggbb" -> "RRGGBB", else <paramref name="fallback"/>.</summary>
    internal static string Hex(string? color, string fallback = "000000")
    {
        string c = (color ?? "").Trim().TrimStart('#');
        if (c.Length == 3) c = string.Concat(c.Select(ch => new string(ch, 2)));
        if (c.Length != 6 || !c.All(Uri.IsHexDigit)) return fallback;
        return c.ToUpperInvariant();
    }

    private static bool HasFill(PageObject a) => a.Shape != "line" && a.Fill.Length > 0 && Hex(a.Fill, "").Length > 0;
    private static bool IsCover(PageObject a) => a.Kind == "shape" && HasFill(a) && a.Opacity >= CoverOpacity;

    /// <summary>wm_plan.refusal: the wm_plan.REFUSED key when <paramref name="a"/> must not become a PDF annotation, else null.</summary>
    public static string? Refusal(PageObject a)
    {
        if (a.Kind == "mosaic" || a.Brush == "mosaic") return "mosaic";
        if (a.Kind == "image") return "image";
        if (IsCover(a)) return "cover";
        if (a.Kind == "shape" && HasFill(a) && (!OutlineFillable.Contains(a.Shape) || a.Angle != 0)) return "filled-shape";
        if (a.Kind == "text")
        {
            if (a.Background.Length > 0) return "background";
            if (PyStrip(a.Text).Length == 0) return "empty";
        }
        if (a.Kind == "shape" && !KnownShapes.Contains(a.Shape)) return "shape";
        if (a.Kind is not ("shape" or "ink" or "text")) return "shape";
        return null;
    }

    /// <summary>wm_plan.page_supported: no page rotation (the display frame is the annotation view frame).</summary>
    public static bool PageSupported(PdfPageSize size) => size.Rotation % 360 == 0;

    private static double R3(double v) => Math.Round(v, 3, MidpointRounding.ToEven);

    /// <summary>wm_plan._clip_rect -> [x, y, w, h] in points, inside the page and at least 2 points wide and high.</summary>
    internal static double[] ClipRect(double x0, double y0, double x1, double y1, double W, double H)
    {
        x0 = Math.Max(0, x0); y0 = Math.Max(0, y0);
        x1 = Math.Min(W, x1); y1 = Math.Min(H, y1);
        if (x1 - x0 < 2) { x1 = Math.Min(W, x0 + 2); x0 = x1 - 2; }
        if (y1 - y0 < 2) { y1 = Math.Min(H, y0 + 2); y0 = y1 - 2; }
        return [R3(x0), R3(y0), R3(x1 - x0), R3(y1 - y0)];
    }

    private static bool IsHexId(string s) => s.Length == 32 && s.All(Uri.IsHexDigit);

    private static JsonObject Base(PageObject a, int page, string subtype, double[] rect, string author, string content) => new()
    {
        ["Id"] = IsHexId(a.Id) ? a.Id.ToLowerInvariant() : Guid.NewGuid().ToString("N"),
        ["Subtype"] = subtype,
        ["Page"] = page,
        ["Rect"] = new JsonObject { ["X"] = rect[0], ["Y"] = rect[1], ["Width"] = rect[2], ["Height"] = rect[3] },
        ["Content"] = Cut(content, MaxContent),
        ["Author"] = Cut(author ?? "", 128),
        ["Color"] = Hex(a.Stroke),
        ["Opacity"] = Math.Max(.01, Math.Min(1.0, a.Opacity / 100.0)),
        ["Border"] = 2.0,
        ["FontSize"] = 12.0,
        ["Align"] = 0,
    };

    /// <summary>Python's s[:n]: the first <paramref name="n"/> code points.</summary>
    internal static string Cut(string s, int n)
    {
        if (s.Length <= n) return s;
        int points = 0, i = 0;
        while (i < s.Length && points < n) { i += char.IsSurrogatePair(s, i) ? 2 : 1; points++; }
        return s[..i];
    }

    /// <summary>str.strip() (Python whitespace).</summary>
    internal static string PyStrip(string s) => s.Trim().Trim('\x1c', '\x1d', '\x1e', '\x1f').Trim();

    private static (double X, double Y) Xy(double cx, double cy, double x, double y, int angle) => TextOps.TransformXy(cx, cy, x, y, angle);

    /// <summary>wm_plan._outline: the closed outline of a shape in display points (angle applied).</summary>
    private static List<(double X, double Y)> Outline(PageObject a, double W, double H)
    {
        double cx = a.X * W, cy = a.Y * H, w = a.W * W, h = a.H * H;
        var local = new List<(double X, double Y)>();
        switch (a.Shape)
        {
            case "ellipse" or "circle":
                if (a.Shape == "circle") w = h = Math.Min(w, h);
                for (int t = 0; t < 37; t++) local.Add((w / 2 * Math.Cos(t * Math.PI / 18), h / 2 * Math.Sin(t * Math.PI / 18)));
                break;
            case "triangle":
                local.AddRange([(0, -h / 2), (w / 2, h / 2), (-w / 2, h / 2), (0, -h / 2)]);
                break;
            case "diamond":
                local.AddRange([(0, -h / 2), (w / 2, 0), (0, h / 2), (-w / 2, 0), (0, -h / 2)]);
                break;
            case "line" or "arrow":
                var pts = a.Points is { Count: >= 2 } p ? p.Take(2).Select(q => (q.X, q.Y)).ToList() : [(0.0, .5), (1.0, .5)];
                foreach (var (px, py) in pts) local.Add((-w / 2 + px * w, -h / 2 + py * h));
                if (a.Shape == "arrow")
                {
                    var (x0, y0) = local[0];
                    var (x1, y1) = local[1];
                    double ang = Math.Atan2(y1 - y0, x1 - x0);
                    double head = Math.Max(6.0, Math.Min(Math.Min(w, h), Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0))) * .25);
                    foreach (double d in new[] { Math.PI * .85, -Math.PI * .85 })
                    {
                        local.Add((x1 + head * Math.Cos(ang + d), y1 + head * Math.Sin(ang + d)));
                        local.Add((x1, y1));
                    }
                }
                break;
            default:   // rect / roundrect
                local.AddRange([(-w / 2, -h / 2), (w / 2, -h / 2), (w / 2, h / 2), (-w / 2, h / 2), (-w / 2, -h / 2)]);
                break;
        }
        return local.Select(q => Xy(cx, cy, q.X, q.Y, a.Angle)).ToList();
    }

    /// <summary>wm_plan._ink_spec: an Ink annotation of <paramref name="strokes"/> (thinned to at most 8,192 numbers,
    /// at most 32 strokes), or null when no stroke has two points.</summary>
    private static JsonObject? InkSpec(PageObject a, int page, double W, double H, string author, List<List<(double X, double Y)>> strokes, double border)
    {
        int numbers = strokes.Sum(s => s.Count * 2);
        if (numbers > MaxInkNumbers)
        {
            int step = (int)Math.Ceiling(numbers / (double)MaxInkNumbers);
            strokes = strokes.Select(s =>
            {
                var t = s.Where((_, i) => i % step == 0).ToList();
                if ((s.Count - 1) % step != 0) t.Add(s[^1]);
                return t;
            }).ToList();
        }
        strokes = strokes.Where(s => s.Count >= 2).ToList();
        if (strokes.Count == 0) return null;
        double m = border / 2 + .5;
        var all = strokes.SelectMany(s => s).ToList();
        var rect = ClipRect(all.Min(p => p.X) - m, all.Min(p => p.Y) - m, all.Max(p => p.X) + m, all.Max(p => p.Y) + m, W, H);
        double loX = rect[0] + border / 2 + .01, loY = rect[1] + border / 2 + .01;
        double hiX = rect[0] + rect[2] - border / 2 - .01, hiY = rect[1] + rect[3] - border / 2 - .01;
        var ink = new JsonArray();
        foreach (var s in strokes.Take(32))
        {
            var row = new JsonArray();
            foreach (var (x, y) in s)
            {
                row.Add(R3(Math.Min(Math.Max(x, loX), hiX)));
                row.Add(R3(Math.Min(Math.Max(y, loY), hiY)));
            }
            ink.Add(row);
        }
        var spec = Base(a, page, "Ink", rect, author, PyStrip(a.Text));
        spec["Border"] = R3(border);
        spec["Ink"] = ink;
        return spec;
    }

    private static List<string>? WrapHelvetica(string text, double size, double width)
    {
        var lines = new List<string>();
        foreach (string line in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string part = "";
            double advance = 0;
            foreach (char c in line)
            {
                double adv = TextOps.HelveticaWidth(c.ToString(), size);
                if (adv > width - 10) return null;
                if (advance + adv > width - 10) { lines.Add(part); part = ""; advance = 0; }
                part += c;
                advance += adv;
            }
            lines.Add(part);
        }
        return lines;
    }

    /// <summary>wm_plan.helvetica_fit: the largest font size &lt;= <paramref name="size"/> (&gt;= 6, steps of 0.5) at which the
    /// engine's FreeText layout fits in <paramref name="width"/> x <paramref name="height"/> points, else null.</summary>
    public static double? HelveticaFit(string text, double size, double width, double height)
    {
        double s = Math.Max(FontMin, Math.Min(FontMax, size));
        while (s >= FontMin)
        {
            var lines = WrapHelvetica(text, s, width);
            if (lines is not null && lines.Count <= 40 && lines.Count * s * 1.5 + 8 <= height) return Math.Round(s, 2, MidpointRounding.ToEven);
            s -= .5;
        }
        return null;
    }

    /// <summary>wm_plan.annotation_changes for one page of <paramref name="pageWidth"/> x <paramref name="pageHeight"/> points.</summary>
    public static WmChanges AnnotationChanges(IReadOnlyList<PageObject> objects, int page, double pageWidth, double pageHeight, string author = "DuplexScanPDF")
    {
        double W = pageWidth, H = pageHeight;
        var changes = new JsonArray();
        var pictures = new Dictionary<string, WmPicture>(StringComparer.Ordinal);
        var refused = new List<(string, string)>();
        foreach (var a in objects)
        {
            if (Refusal(a) is { } why) { refused.Add((a.Id, why)); continue; }
            double width = Math.Max(.25, a.StrokeWidth * Math.Min(W, H) / 650);
            double border = Math.Max(BorderMin, Math.Min(20.0, width));
            JsonObject? spec;
            double cx = a.X * W, cy = a.Y * H, w = a.W * W, h = a.H * H;
            if (a.Kind == "text")
            {
                string text = Cut(a.Text.Trim('\n'), MaxContent);
                double size = TextOps.Size(a, W, H);
                double? fit = null;
                double[]? rect = null;
                if (text.Replace('\n', ' ') is { Length: > 0 } flat && flat.All(c => c is >= ' ' and <= '~') && a.Angle == 0)
                {
                    rect = ClipRect(cx - w / 2, cy - h / 2, cx + w / 2, cy + h / 2, W, H);
                    fit = HelveticaFit(text, size, rect[2], rect[3]);
                }
                if (fit is { } f)
                {
                    spec = Base(a, page, "FreeText", rect!, author, text);
                    spec["Color"] = Hex(a.TextColor);
                    spec["FontSize"] = f;
                    spec["Border"] = BorderMin;
                }
                else
                {
                    var stamp = TextOps.Stamp(a, W, H);
                    if (stamp is null) { refused.Add((a.Id, "too-small")); continue; }
                    rect = ClipRect(stamp.X0, stamp.Y0, stamp.X1, stamp.Y1, W, H);
                    spec = Base(a, page, "FreeText", rect, author, text);
                    spec["Color"] = Hex(a.TextColor);
                    spec["FontSize"] = Math.Max(FontMin, Math.Min(FontMax, Math.Round(size, 2, MidpointRounding.ToEven)));
                    spec["Border"] = BorderMin;
                    pictures[(string)spec["Id"]!] = new WmPicture(stamp.Bgra, stamp.PixelWidth, stamp.PixelHeight);
                }
            }
            else if (a.Kind == "shape" && OutlineFillable.Contains(a.Shape) && a.Angle == 0)
            {
                if (a.Shape == "circle") w = h = Math.Min(w, h);
                var rect = ClipRect(cx - w / 2, cy - h / 2, cx + w / 2, cy + h / 2, W, H);
                spec = Base(a, page, a.Shape is "rect" or "roundrect" ? "Square" : "Circle", rect, author, "");
                spec["Border"] = Math.Min(rect[2], rect[3]) > 2 * BorderMin ? R3(Math.Min(border, Math.Min(rect[2] / 2, rect[3] / 2))) : BorderMin;
                if (a.Fill.Length > 0) spec["Fill"] = Hex(a.Fill);
            }
            else if (a.Kind == "shape")
            {
                spec = InkSpec(a, page, W, H, author, [Outline(a, W, H)], border);
            }
            else
            {
                var pts = (a.Points ?? []).Select(p => (cx - w / 2 + p.X * w, cy - h / 2 + p.Y * h)).ToList();
                if (pts.Count == 1) pts = [pts[0], (pts[0].Item1 + .1, pts[0].Item2)];
                if (a.Brush == "highlighter") border = Math.Max(border, 6.0);
                spec = InkSpec(a, page, W, H, author, [pts], border);
            }
            if (spec is null) { refused.Add((a.Id, "shape")); continue; }
            changes.Add(new JsonObject { ["Action"] = "Upsert", ["Spec"] = spec });
        }
        if (changes.Count > MaxChanges) throw new WmException("REVIEW_BATCH_1000_LIMIT");
        return new WmChanges(changes, pictures, refused);
    }
}
