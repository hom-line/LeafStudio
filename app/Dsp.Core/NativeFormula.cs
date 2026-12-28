using System.Diagnostics;
using System.Text.RegularExpressions;
using DuplexScanPDF.Imaging.Enhance;

namespace DuplexScanPDF.Dsp;

/// <summary>The native formula proposal path; every Tesseract call stays inside AlgoHost.Exclusive.</summary>
internal sealed class NativeFormula(string executable, Action<FormulaTesseractCall>? observer = null)
{
    private readonly TesseractRunner _runner = new(executable);
    private static readonly Regex Valid = new(@"\A[0-9a-zA-Z+\-*/=()^.,% π√∞×÷≤≥≠²³\\{}_&\[\]\s:;|<>!]+\z",
        RegexOptions.CultureInvariant);
    private static readonly Regex Dangerous = new(@"\\(?:input|include|write|openout|read|catcode|def|newcommand|href|url|html|begin|end|usepackage)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex HtmlTag = new(@"</?[A-Za-z][A-Za-z0-9]*(?:\s[^<>]*)?/?>",
        RegexOptions.CultureInvariant);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.CultureInvariant);
    private static readonly Regex Digits = new(@"\A[0-9]{1,3}\z", RegexOptions.CultureInvariant);

    internal (string Guess, bool Detected) Propose(IReadOnlyList<FormulaInk> strokes, TimeSpan? timeout)
    {
        var clock = Stopwatch.StartNew();
        TimeSpan limit = timeout is { } requested && requested < TimeSpan.FromSeconds(120)
            ? requested : TimeSpan.FromSeconds(120);
        var imageStrokes = strokes.Select(ToRaster).ToArray();
        var preview = PillowFormulaRaster.Render(imageStrokes);
        var geometry = strokes.Select(s => new FormulaGeometryStroke(true, s.X, s.Y, s.W, s.H,
            s.Points.Select(p => (p.X, p.Y)).ToArray())).ToArray();
        var parts = FormulaFractionGeometry.FractionParts(geometry);
        string structured = "";
        bool detected = parts is not null;
        if (parts is { } group)
        {
            string top = DigitGuess(group.Above.Select(i => imageStrokes[i]).ToArray(), clock, limit);
            string bottom = DigitGuess(group.Below.Select(i => imageStrokes[i]).ToArray(), clock, limit);
            if (top.Length > 0 && bottom.Length > 0) structured = top + "/" + bottom;
        }
        if (structured.Length > 0) return (structured, true);
        string raw = Guess(preview, clock, limit);
        string result = raw.Contains('/') || (!detected && (strokes.Count == 1 || !raw.All(char.IsDigit))) ? raw : "";
        return (result, detected);
    }

    private string DigitGuess(IReadOnlyList<FormulaRasterInk> strokes, Stopwatch clock, TimeSpan limit)
    {
        try
        {
            string answer = Guess(PillowFormulaRaster.Render(strokes, margin: 26), clock, limit);
            return Digits.IsMatch(answer) ? answer : "";
        }
        catch (AlgoException ex) when (ex.Code != "OCR_FAILED") { return ""; }
    }

    private string Guess(FormulaRgbImage image, Stopwatch clock, TimeSpan limit)
    {
        var prepared = PillowFormulaPrep.Prepare(image);
        foreach (int psm in new[] { 6, 7 })
        {
            TimeSpan remaining = limit - clock.Elapsed;
            if (remaining <= TimeSpan.Zero) throw new AlgoException("OCR_FAILED");
            TimeSpan callLimit = remaining < TimeSpan.FromSeconds(8) ? remaining : TimeSpan.FromSeconds(8);
            string raw;
            try { raw = _runner.RecognizeFormula(prepared.Png, psm, callLimit, observer); }
            catch (Exception) { continue; } // Tk treats each failed or timed-out invocation as no result.
            string candidate = raw.Trim().Replace('\\', '/').Replace('|', '1');
            if (Likely(candidate)) return Clean(candidate);
        }
        if (clock.Elapsed >= limit) throw new AlgoException("OCR_FAILED");
        return "";
    }

    private static bool Likely(string value)
    {
        if (!TryClean(value, out string? cleaned)) return false;
        return cleaned.Length <= 100 && cleaned.Any(c => char.IsDigit(c) || "=+*/^".Contains(c));
    }

    private static string Clean(string value) => TryClean(value, out string? cleaned) ? cleaned : "";

    private static bool TryClean(string value, out string cleaned)
    {
        cleaned = Spaces.Replace(value.Trim().Replace('−', '-').Replace('／', '/').Replace('＝', '=')
            .Replace('\n', ' ').Replace('\t', ' '), " ");
        return cleaned.Length is > 0 and <= 512 && Valid.IsMatch(cleaned)
            && !Dangerous.IsMatch(cleaned) && !HtmlTag.IsMatch(cleaned);
    }

    private static FormulaRasterInk ToRaster(FormulaInk stroke) => new(stroke.X, stroke.Y, stroke.W, stroke.H,
        stroke.Angle, stroke.StrokeWidth, stroke.Brush,
        stroke.Points.Select(p => new FormulaRasterPoint(p.X, p.Y, p.Pressure)).ToArray());
}
