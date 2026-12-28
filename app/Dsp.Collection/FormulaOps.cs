using System.Text.RegularExpressions;
using SkiaSharp;
using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Collection;

// S4.14a (S4_14_SMART_INK_SPEC 2.1, D185 A): formula objects (kind "formula"), the Tk version's formula_tools.py
// (clean_formula, formula_likely, fraction_parts_from_strokes, fraction_edit_parts, build_fraction_formula,
// review_formula_proposal), the formula dialog of annotation_editor.py (_annot_formula_dialog: the stroke cluster,
// the new object's box) and annotation_utils.render_object for kind 'formula' WITHOUT matplotlib (this PC has none,
// D185 A): a standalone "a/b" is stacked, anything else is drawn as plain text (also "\frac{1}{2}": Tk's behaviour
// without matplotlib, kept). Automatic recognition (Tesseract) is S4.14b.
// Contract by Claude; bodies by the implementing branch. T119 compares with tools/s414a_reference.py.

/// <summary>Why a formula text was refused: the ShellText key "edit.formula.error." + Code. Codes: "invalid" (empty, not
/// the allowed characters, HTML, or a dangerous command), "too_long" (over 512), "fraction_missing" (a fraction part
/// is empty), "fraction_long" (a part over 96), "fraction_line" (a line feed in a part), "unsafe" and
/// "fraction_incomplete" (review_formula_proposal's two reasons).</summary>
public sealed record FormulaError(string Code);

/// <summary>render_object 'formula' layout in pixels for a box of <c>W x H</c> pixels on a page picture of
/// <c>PW x PH</c> pixels. <paramref name="Kind"/>: "fraction" (Numerator over Denominator: FontSize, Spacing, BarY,
/// BarThickness, BarExtra) or "plain" / "rich" (the text at FontSize from (X, Y)); "rich" means the text has one of
/// \ ^ _ { } and would go to matplotlib, which is absent: it is drawn as "plain".</summary>
public sealed record FormulaLayout(string Kind, double FontSize, string Numerator = "", string Denominator = "", int Spacing = 0,
    double BarY = 0, int BarThickness = 0, int BarExtra = 0, double X = 0, double Y = 0);

public static partial class FormulaOps
{
    public const int MaxLength = 512;
    /// <summary>A new formula object's font size and colour (_annot_formula_dialog apply).</summary>
    public const int FontSize = 18;
    public const string Color = "#000000";

    /// <summary>formula_tools.clean_formula: (the cleaned text, null) or (null, the error).</summary>
    public static (string? Value, FormulaError? Error) Clean(string? value)
    {
        string v = (value ?? "").Trim();
        v = v.Replace('−', '-').Replace('／', '/').Replace('＝', '=').Replace('\n', ' ').Replace('\t', ' ');
        v = Spaces().Replace(v, " ");
        if (InkGroups.PyLength(v) > MaxLength) return (null, new FormulaError("too_long"));
        if (v.Length == 0 || !Valid().IsMatch(v) || Dangerous().IsMatch(v) || HtmlTag().IsMatch(v)) return (null, new FormulaError("invalid"));
        return (v, null);
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
    [GeneratedRegex(@"\A[0-9a-zA-Z+\-*/=()^.,% π√∞×÷≤≥≠²³\\{}_&\[\]\s:;|<>!]+\z")]
    private static partial Regex Valid();
    [GeneratedRegex(@"\\(?:input|include|write|openout|read|catcode|def|newcommand|href|url|html|begin|end|usepackage)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Dangerous();
    [GeneratedRegex(@"</?[A-Za-z][A-Za-z0-9]*(?:\s[^<>]*)?/?>")]
    private static partial Regex HtmlTag();
    [GeneratedRegex(@"\A\\(?:dfrac|tfrac|frac)\s*")]
    private static partial Regex FracHead();
    [GeneratedRegex(@"\A\s*([A-Za-z0-9]+)\s*/\s*([A-Za-z0-9]+)\s*\z")]
    private static partial Regex SimpleFraction();

    /// <summary>formula_tools.formula_likely.</summary>
    public static bool Likely(string? text)
    {
        var (s, error) = Clean(text);
        if (error is not null || s is null) return false;
        return (s.Any(ch => ch is (>= '0' and <= '9') or '²' or '³') || s.Any(ch => "=+*/^".Contains(ch))) && InkGroups.PyLength(s) <= 100;
    }

    /// <summary>formula_tools.fraction_edit_parts: (numerator, denominator) of "a/b" or \frac{a}{b} (\dfrac, \tfrac), or null.</summary>
    public static (string Top, string Bottom)? EditParts(string? value)
    {
        string v = (value ?? "").Trim();
        if (v.Contains('/') && !v.Contains("\\frac", StringComparison.Ordinal) && v.Count(c => c == '/') == 1)
        {
            int k = v.IndexOf('/');
            string a = v[..k].Trim(), b = v[(k + 1)..].Trim();
            if (a.Length > 0 && b.Length > 0) return (a, b);
        }
        var m = FracHead().Match(v);
        if (!m.Success) return null;
        var top = Braced(v, m.Length);
        if (top is null) return null;
        int startBottom = top.Value.End;
        while (startBottom < v.Length && char.IsWhiteSpace(v[startBottom])) startBottom++;
        var bottom = Braced(v, startBottom);
        if (bottom is null || v[bottom.Value.End..].Trim().Length > 0 || top.Value.Text.Trim().Length == 0 || bottom.Value.Text.Trim().Length == 0)
            return null;
        return (top.Value.Text.Trim(), bottom.Value.Text.Trim());
    }

    /// <summary>formula_tools._read_braced_component.</summary>
    private static (string Text, int End)? Braced(string text, int pos)
    {
        if (pos >= text.Length || text[pos] != '{') return null;
        int depth = 0;
        for (int i = pos; i < text.Length; i++)
        {
            bool escaped = i > 0 && text[i - 1] == '\\';
            if (text[i] == '{' && !escaped) depth++;
            else if (text[i] == '}' && !escaped)
            {
                depth--;
                if (depth == 0) return (text[(pos + 1)..i], i + 1);
            }
        }
        return null;
    }

    /// <summary>formula_tools.build_fraction_formula: (\frac{top}{bottom} cleaned, null) or (null, the error).</summary>
    public static (string? Value, FormulaError? Error) BuildFraction(string? top, string? bottom)
    {
        string t = (top ?? "").Trim(), b = (bottom ?? "").Trim();
        if (t.Length == 0 || b.Length == 0) return (null, new FormulaError("fraction_missing"));
        if (InkGroups.PyLength(t) > 96 || InkGroups.PyLength(b) > 96) return (null, new FormulaError("fraction_long"));
        if ((t + b).Contains('\n') || (t + b).Contains('\r')) return (null, new FormulaError("fraction_line"));
        return Clean("\\frac{" + t + "}{" + b + "}");
    }

    /// <summary>formula_tools.review_formula_proposal: (candidate, null) or ("", the reason).</summary>
    public static (string Value, FormulaError? Reason) Review(string? value, bool fractionExpected = false)
    {
        string candidate = (value ?? "").Trim().Trim('$').Trim();
        if (candidate.StartsWith("\\(", StringComparison.Ordinal) && candidate.EndsWith("\\)", StringComparison.Ordinal))
            candidate = candidate.Length >= 4 ? candidate[2..^2].Trim() : "";
        var (clean, error) = Clean(candidate);
        if (error is not null || clean is null) return ("", new FormulaError("unsafe"));
        if (fractionExpected && EditParts(clean) is null && !clean.Contains("\\frac", StringComparison.Ordinal)
            && !clean.Contains("\\dfrac", StringComparison.Ordinal) && !clean.Contains("\\tfrac", StringComparison.Ordinal))
            return ("", new FormulaError("fraction_incomplete"));
        return (clean, null);
    }

    /// <summary>formula_tools.fraction_parts_from_strokes(strokes, page_size): (strokes above, the bar, strokes below)
    /// or null. Default page size (900, 1200) as Tk.</summary>
    public static (IReadOnlyList<PageObject> Above, PageObject Bar, IReadOnlyList<PageObject> Below)? FractionParts(
        IReadOnlyList<PageObject> strokes, double pageWidth = 900, double pageHeight = 1200)
    {
        var input = strokes.Select(a => new FormulaGeometryStroke(a.Kind == "ink", a.X, a.Y, a.W, a.H,
            a.Points?.Select(p => (p.X, p.Y)).ToArray() ?? [])).ToArray();
        var result = FormulaFractionGeometry.FractionParts(input, pageWidth, pageHeight);
        return result is { } parts
            ? (parts.Above.Select(i => strokes[i]).ToArray(), strokes[parts.Bar], parts.Below.Select(i => strokes[i]).ToArray())
            : null;
    }

    /// <summary>_annot_formula_dialog for one right-clicked stroke: the seed and every ink object reached through
    /// neighbours (each at most .22 wide and high, gaps at most .035 across and .040 down), in the order found.</summary>
    public static IReadOnlyList<PageObject> Cluster(IReadOnlyList<PageObject> objects, string seedId)
    {
        var strokes = objects.Where(a => a.Id == seedId).ToList();
        if (strokes.Count == 0) return [];
        var ungrouped = objects.Where(a => a.Kind == "ink" && a.Id != seedId).ToList();
        var queue = new Queue<PageObject>();
        queue.Enqueue(strokes[0]);
        while (queue.Count > 0)
        {
            var seed = queue.Dequeue();
            foreach (var other in ungrouped.ToList())
            {
                if (other.W > .22 || other.H > .22) continue;
                double xGap = Math.Max(0, Math.Abs(other.X - seed.X) - (other.W + seed.W) / 2);
                double yGap = Math.Max(0, Math.Abs(other.Y - seed.Y) - (other.H + seed.H) / 2);
                if (xGap <= .035 && yGap <= .040)
                {
                    strokes.Add(other);
                    queue.Enqueue(other);
                    ungrouped.Remove(other);
                }
            }
        }
        return strokes;
    }

    /// <summary>_annot_formula_dialog apply(): the new formula object's centre and size (page fractions) over the strokes.</summary>
    public static (double X, double Y, double W, double H) Placement(IReadOnlyList<PageObject> strokes, string expression)
    {
        double left = Math.Max(0, strokes.Min(a => a.X - a.W / 2)), top = Math.Max(0, strokes.Min(a => a.Y - a.H / 2));
        double right = Math.Min(1, strokes.Max(a => a.X + a.W / 2)), bottom = Math.Min(1, strokes.Max(a => a.Y + a.H / 2));
        double w0 = Math.Max(.035, right - left), h0 = Math.Max(.055, bottom - top);
        int length = InkGroups.PyLength(expression);
        if (expression.Contains('/') && length < 9)
        {
            w0 = Math.Max(.055, Math.Min(.16, w0 + .012));
            h0 = Math.Max(.075, Math.Min(.18, h0 + .014));
        }
        if (!expression.Contains('/') && length > 3) w0 = Math.Max(w0, Math.Min(.65, .016 * length));
        return ((left + right) / 2, (top + bottom) / 2, w0, h0);
    }

    /// <summary>render_object 'formula' numbers for <paramref name="text"/> at <paramref name="fontSize"/> in a box of
    /// <paramref name="w"/> x <paramref name="h"/> pixels on a page picture of <paramref name="pw"/> x <paramref name="ph"/>.</summary>
    public static FormulaLayout Layout(string text, int fontSize, int w, int h, int pw, int ph)
    {
        text ??= "";
        var frac = SimpleFraction().Match(text);
        bool rich = text.IndexOfAny(['\\', '^', '_', '{', '}']) >= 0;
        double plainSize = Math.Max(8, fontSize * (double)Math.Min(pw, ph) / 650);
        if (rich) return new FormulaLayout("rich", plainSize, X: Math.Max(1, w * .018), Y: Math.Max(1, h * .06));
        if (frac.Success)
        {
            string num = frac.Groups[1].Value, den = frac.Groups[2].Value;
            double requested = Math.Max(9, fontSize * (double)Math.Min(pw, ph) / 650);
            int size = Math.Max(7, PyMath.Int(Math.Min(Math.Min(requested, h * .31), w / Math.Max(1.4, .72 * Math.Max(num.Length, den.Length)))));
            return new FormulaLayout("fraction", size, num, den, Math.Max(2, PyMath.Int(size * .18)), h * .50,
                (int)Math.Max(1, PyMath.Round(size * .085)), Math.Max(7, PyMath.Int(size * .35)));
        }
        return new FormulaLayout("plain", plainSize, X: Math.Max(1, w * .018), Y: Math.Max(1, h * .06));
    }

    /// <summary>The formula as it goes into the PDF: a picture like TextOps.Stamp (box W x H x OverlayScale pixels,
    /// transparent, drawn per <see cref="Layout"/> in the text colour with TextOps.Typeface, the opacity applied, cropped
    /// to the visible pixels); no invisible text (Tk's export puts none for a formula). Null when nothing is visible.</summary>
    public static TextStamp? Stamp(PageObject a, double pageWidth, double pageHeight)
    {
        if (a.Kind != "formula" || string.IsNullOrWhiteSpace(a.Text)) return null;
        return TextOps.StampWith(a, pageWidth, pageHeight, Draw);
    }

    /// <summary>render_object 'formula' on <paramref name="canvas"/> (the box's top left at 0, 0), without matplotlib.</summary>
    public static void Draw(SKCanvas canvas, PageObject a, int w, int h, int pw, int ph, byte alpha)
    {
        var layout = Layout(a.Text, a.FontSize, w, h, pw, ph);
        double[] tc = ShapeOps.ParseRgb(a.TextColor) ?? [0.0, 0.0, 0.0];
        var color = new SKColor((byte)Math.Round(tc[0] * 255), (byte)Math.Round(tc[1] * 255), (byte)Math.Round(tc[2] * 255), alpha);
        using var paint = new SKPaint { IsAntialias = true, Color = color };
        using var typeface = TextOps.Typeface(a.FontFamily, a.Text);
        using var font = new SKFont(typeface, (float)layout.FontSize) { Edging = SKFontEdging.Antialias };
        if (layout.Kind == "fraction")
        {
            font.MeasureText(layout.Numerator, out var nb);
            font.MeasureText(layout.Denominator, out var db);
            double barWidth = Math.Min(w - 4, Math.Max(nb.Width, db.Width) + layout.BarExtra);
            double barY = layout.BarY;
            canvas.DrawText(layout.Numerator, (float)((w - nb.Width) / 2 - nb.Left), (float)(barY - layout.Spacing - nb.Bottom), SKTextAlign.Left, font, paint);
            canvas.DrawRect((float)((w - barWidth) / 2), (float)(barY - layout.BarThickness / 2.0), (float)barWidth, layout.BarThickness, paint);
            canvas.DrawText(layout.Denominator, (float)((w - db.Width) / 2 - db.Left), (float)(barY + layout.Spacing - db.Top), SKTextAlign.Left, font, paint);
            return;
        }
        canvas.DrawText(a.Text, (float)layout.X, (float)(layout.Y - font.Metrics.Ascent), SKTextAlign.Left, font, paint);
    }
}
