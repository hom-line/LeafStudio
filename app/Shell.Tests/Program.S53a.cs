using System.Reflection;
using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Dsp.Handwriting;
using P = (double X, double Y);

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S5.3a (user 2026-11-29, A): the handwriting Python unit tests (tests/test_glyphsense_*.py,
/// tests/test_latin_word_fix_v095.py) ported to Leaf's C# port, same inputs and the same checks. The Python modules
/// they tested left the repository; each ported row is in _handoff/S5_3A_PYTHON_MAP.json (leaf_test).</summary>
internal static partial class Program
{
    /// <summary>A private static method of a Dsp.Core type (the port keeps the Python helpers private).</summary>
    private static object? S53aCall(Type type, string name, params object?[] args)
    {
        var method = type.GetMethods(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance)
            .Single(m => m.Name == name && m.GetParameters().Length == args.Length);
        try { return method.Invoke(method.IsStatic ? null : null, args); }
        catch (TargetInvocationException e) when (e.InnerException is not null) { throw e.InnerException; }
    }

    private static object? S53aCallOn(object target, string name, params object?[] args)
    {
        var method = target.GetType().GetMethods(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)
            .Single(m => m.Name == name && m.GetParameters().Length == args.Length);
        try { return method.Invoke(target, args); }
        catch (TargetInvocationException e) when (e.InnerException is not null) { throw e.InnerException; }
    }

    // ------------------------------------------------------------------ test_latin_word_fix_v095.py
    private static string S53aLatinFix(string text, Dictionary<int, string[]>? alts = null)
    {
        var chars = Py.Chars(text).ToList();
        var segments = chars.Select((c, i) => new LineGs02.Segment
        {
            Text = c, Alternatives = alts is not null && alts.TryGetValue(i, out var a) ? [.. a] : [c],
        }).ToList();
        return (string)S53aCall(typeof(LineGs02), "LatinWordFix", segments)!;
    }

    /// <summary>T284 (test_latin_word_fix_v095): shape twins inside English words (b0ok -> book, Good1 -> Good!).</summary>
    private static void T284LatinWordFix()
    {
        // test_real_lines: the recogniser's stored candidates from the author's real lines (tests/data, no ink)
        var data = JsonNode.Parse(File.ReadAllText(Path.Combine(_repo, "tests", "data", "latin_word_fix_v095.json")))!;
        var got = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (truth, segs) in data["lines"]!.AsObject())
            got[truth] = (string)S53aCall(typeof(LineGs02), "LatinWordFix", segs!.AsArray().Select(s => new LineGs02.Segment
            {
                Text = (string)s!["text"]!, Alternatives = s["alternatives"]!.AsArray().Select(a => (string)a!).ToList(),
            }).ToList())!;
        True(got["book賣多少金錢老闆"].StartsWith("book", StringComparison.Ordinal), "real line book: " + got["book賣多少金錢老闆"]);
        True(got["Good!很棒非常強"].StartsWith("Good!", StringComparison.Ordinal), "real line Good!: " + got["Good!很棒非常強"]);
        True(got["GOST羊尾油飯喝湯"].StartsWith("GOST", StringComparison.Ordinal), "real line GOST: " + got["GOST羊尾油飯喝湯"]);
        Eq("run_tests_V0.8.6.batapple學生", got["run_tests_V0.8.6.batapple學生"], "real line run_tests unchanged");
        // test_needs_the_letter_in_candidates
        Eq("b0ok", S53aLatinFix("b0ok"), "no O among the candidates: unchanged");
        Eq("book", S53aLatinFix("b0ok", new() { [1] = ["0", "O"] }), "b0ok -> book");
        // test_leaves_numbers_and_codes
        Eq("2nd", S53aLatinFix("2nd", new() { [0] = ["2", "z"] }), "2nd");
        Eq("H1N1", S53aLatinFix("H1N1", new() { [1] = ["l"], [3] = ["l"] }), "H1N1");
        Eq("V0.8", S53aLatinFix("V0.8", new() { [1] = ["O"] }), "V0.8");
        Eq("2026年", S53aLatinFix("2026年", new() { [0] = ["z"] }), "2026年");
        // test_bang_only_at_word_end
        Eq("Go1d", S53aLatinFix("Go1d", new() { [2] = ["1", "!"] }), "Go1d: 1 inside the word stays");
        Eq("Good!", S53aLatinFix("Good1", new() { [4] = ["1", "!"] }), "Good1 -> Good!");
        // test_switch: the Python LineRecognizer had a latin_word_fix switch (default on). Leaf's port has no switch:
        // Decode always applies it (the setting Leaf used), so the check is that Decode calls it.
        string source = File.ReadAllText(Path.Combine(_repo, "app", "Dsp.Core", "Handwriting", "LineGs02.cs"));
        True(System.Text.RegularExpressions.Regex.Matches(source, @"\bLatinWordFix\(").Count >= 2, "Decode applies LatinWordFix");
    }

    // ------------------------------------------------------------------ test_glyphsense_steady.py
    private static readonly P[][] S53aLine = [[(0.0, 0.0), (1.0, 0.0)], [(.5, -.5), (.5, .5)]];

    private static P[][] S53aShaky(P[][] strokes, double amp, int seed = 1)
    {
        var rng = new PythonRandom(seed);
        var output = new List<P[]>();
        foreach (var s in strokes)
        {
            var (x0, y0) = s[0]; var (x1, y1) = s[^1];
            var pts = new List<P>();
            for (int k = 0; k <= 100; k++)
            {
                double t = k / 100.0;
                double rx = rng.NextDouble();
                double px = x0 + (x1 - x0) * t + amp * Math.Sin(40 * t + rx);
                double ry = rng.NextDouble();
                pts.Add((px, y0 + (y1 - y0) * t + amp * Math.Cos(37 * t + ry)));
            }
            output.Add([.. pts]);
        }
        return [.. output];
    }

    private static bool S53aSameInk(IReadOnlyList<IReadOnlyList<P>> a, IReadOnlyList<IReadOnlyList<P>> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.SequenceEqual(p.Second));

    /// <summary>T285 (test_glyphsense_steady): 防手抖 smooths only ink that wobbles; mouse pixel steps are not wobble.</summary>
    private static void T285SteadyFilter()
    {
        const double threshold = .25;   // TREMOR_THRESHOLD
        Eq(threshold, (double)typeof(InputFilter).GetField("TremorThreshold", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!,
            "the threshold is the Python TREMOR_THRESHOLD");
        // test_clean_ink_is_untouched
        var (clean, cleanApplied) = InputFilter.Steady(S53aLine, null, null);
        True(!cleanApplied, "clean ink: not applied");
        True(InputFilter.Wobble(S53aLine) < threshold, "clean ink: wobble under the threshold");
        True(S53aSameInk(clean, S53aLine), "clean ink: unchanged");
        // test_shaky_ink_is_smoothed
        var ink = S53aShaky(S53aLine, .03);
        double w = InputFilter.Wobble(ink);
        var (smooth, applied) = InputFilter.Steady(ink, null, null);
        True(applied, "shaky ink: applied");
        True(w > threshold, "shaky ink: wobble over the threshold " + w);
        True(InputFilter.Wobble(smooth) < w, "shaky ink: less wobble after");
        Eq(ink[0][0], smooth[0][0], "first point kept");
        Eq(ink[0][^1], smooth[0][^1], "last point kept");
        // test_mouse_staircase_is_not_wobble
        double px = 1 / 245.0, x = 0, y = 0;
        var pts = new List<P> { (0.0, 0.0) };
        for (int i = 0; i < 120; i++)
        {
            if (i % 2 == 1) y += px; else x += px;
            pts.Add((x, y));
        }
        True(!InputFilter.Steady([[.. pts]], null, px).Applied, "a mouse staircase is not smoothed");
        // test_line_mode_size: a long line of small characters is smoothed relative to the line height
        var line = S53aShaky([[(0.0, 0.0), (5.0, 0.0)]], .01);
        True(!S53aSameInk(InputFilter.SmoothStrokes(line, 21), InputFilter.SmoothStrokes(line, 21, size: .3)), "size changes the smoothing");
        // test_drop_pixel_steps: no pixel size, nothing dropped (the port folds drop_pixel_steps into Steady)
        True(S53aSameInk(InputFilter.Steady(S53aLine, null, null).Strokes, S53aLine), "no pixel size: ink unchanged");
    }
}
