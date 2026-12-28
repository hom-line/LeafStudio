using System.Reflection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Dsp.Handwriting;
using P = (double X, double Y);

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S5.3a: the line recogniser's Python unit tests (test_glyphsense_gs02 / gs025 / gs026 / gs027) on Leaf's port.</summary>
internal static partial class Program
{
    /// <summary>tests/test_glyphsense_gs02.FakeRecognizer: answers by the x-range of the ink, rounded to 2 places.</summary>
    private sealed class S53aFake(Dictionary<(double, double), (string, double)[]> table)
    {
        public readonly List<((double, double) Key, (double, double)? Placement, string Mode, int Limit)> Calls = [];

        public List<(string, double)> Recognize(IReadOnlyList<IReadOnlyList<P>> strokes, string mode, int limit, (double, double)? placement)
        {
            var xs = strokes.SelectMany(s => s.Select(p => p.X)).ToList();
            var key = (Py.Round(xs.Min(), 2), Py.Round(xs.Max(), 2));
            Calls.Add((key, placement, mode, limit));
            return (table.TryGetValue(key, out var answer) ? answer : [("?", .5)]).Take(limit).ToList();
        }
    }

    private static P[] S53aBox(double x0, double x1, double y0 = .42, double y1 = .74) => [(x0, y0), (x1, y1)];

    private static T S53aConst<T>(string name) =>
        (T)typeof(LineGs02).GetField(name, BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

    /// <summary>LineGs02.Analyze, step for step, with the fake reader in place of GlyphRecognizer (the port takes a
    /// GlyphRecognizer only, so a fake cannot be passed in).</summary>
    private static LineGs02.Analysis S53aAnalyze(S53aFake fake, IReadOnlyList<IReadOnlyList<P>> strokes, string mode = "auto", bool guides = true)
    {
        (int W, int H) canvas = (100, 100);
        double aspect = (double)canvas.W / Math.Max(1, canvas.H);
        var groups = LineGs02.StrokeGroups(strokes, aspect);
        double top = groups[0].Y0, bottom = groups[0].Y1;
        foreach (var g in groups) { bottom = Py.Max(bottom, g.Y1); top = Py.Min(top, g.Y0); }
        double lineH = Py.Max(.2, bottom - top);
        var metrics = guides ? ((double, double)?)S53aCall(typeof(LineGs02), "GuideMetrics", groups) : null;
        if (metrics is { } mm && (bool)S53aCall(typeof(LineGs02), "FollowsGuides", mm)!) metrics = null;
        string? second = mode is "auto" or "bilingual" ? "en" : null;
        int topK = S53aConst<int>("TopK"), secondK = S53aConst<int>("SecondPassK");
        var spans = new List<((int, int), LineGs02.Span)>();
        foreach (var (i, j) in (List<(int, int)>)S53aCall(typeof(LineGs02), "Spans", groups)!)
        {
            var idx = new List<int>();
            for (int k = i; k < j; k++) idx.AddRange(groups[k].Strokes);
            var part = idx.Order().Select(k => strokes[k]).ToList();
            double x0 = groups[i].X0, x1 = groups[i].X1, y0 = groups[i].Y0, y1 = groups[i].Y1;
            for (int k = i; k < j; k++)
            {
                x0 = Py.Min(x0, groups[k].X0); x1 = Py.Max(x1, groups[k].X1);
                y0 = Py.Min(y0, groups[k].Y0); y1 = Py.Max(y1, groups[k].Y1);
            }
            (double, double)? placement = null;
            if (guides) placement = metrics is { } m ? ((double, double))S53aCall(typeof(LineGs02), "RemapPlacement", y0, y1, m)! : (y0, y1);
            var cands = fake.Recognize(part, mode, topK, placement);
            var sec = second is null ? [] : fake.Recognize(part, second, secondK, placement);
            var secDict = new List<(string, double)>();
            foreach (var (t, s) in sec)
            {
                int at = secDict.FindIndex(e => e.Item1 == t);
                if (at >= 0) secDict[at] = (t, s); else secDict.Add((t, s));
            }
            spans.Add(((i, j), new LineGs02.Span { Start = i, End = j, Box = (x0, y0, x1, y1), Candidates = cands, Second = secDict }));
        }
        return new LineGs02.Analysis(groups, spans, lineH);
    }

    private static LineGs02.LineResult S53aRead(Dictionary<(double, double), (string, double)[]> table, IReadOnlyList<IReadOnlyList<P>> strokes,
        IEnumerable<string> words, S53aFake? fake = null, bool guides = true) =>
        new LineGs02(null, new LineGs02.Lexicon(words)).Decode(S53aAnalyze(fake ?? new S53aFake(table), strokes, guides: guides));

    private static double S53aCoverage(LineGs02 line, string text, IReadOnlyList<int>? cuts = null) =>
        (double)S53aCallOn(line, "Coverage", text, false, cuts)!;

    private static List<LineGs02.Group> S53aGroups(params (double X0, double Y0, double X1, double Y1)[] boxes) =>
        boxes.Select((b, i) => new LineGs02.Group { X0 = b.X0, Y0 = b.Y0, X1 = b.X1, Y1 = b.Y1, Strokes = [i] }).ToList();

    private static void Near(double expected, double actual, int places, string what) =>
        True(Math.Abs(Math.Round(expected - actual, places)) == 0, $"{what}: expected {expected:R}, got {actual:R}");

    /// <summary>T286 (test_glyphsense_gs02, the line part): stroke groups, scripts, the word list and the decoder.</summary>
    private static void T286LineWordMode()
    {
        // test_dot_and_bar_join_their_letter_but_letters_stay_apart
        P[] iStem = [(.10, .45), (.10, .74)], iDot = [(.10, .35)], tStem = [(.30, .25), (.30, .74)], tBar = [(.25, .42), (.35, .42)];
        var groups = LineGs02.StrokeGroups([iStem, iDot, tStem, tBar], 1.0);
        Eq("0,1|2,3", string.Join("|", groups.Select(g => string.Join(",", g.Strokes.Order()))), "i and t keep their dot and bar");
        // test_scripts
        Eq("latin,digit,hanzi,symbol", string.Join(",", Py.Chars("a7好○").Select(LineGs02.ScriptOf)), "scripts");
        // test_casing_rules
        var lex = new LineGs02.Lexicon(["apple", "PDF", "學生"]);
        foreach (string ok in new[] { "apple", "Apple", "APPLE", "pdf", "學生" }) True(lex.Match(ok), "matches " + ok);
        foreach (string bad in new[] { "aPple", "appLe", "學", "appl" }) True(!lex.Match(bad), "does not match " + bad);
        True(lex.IsPrefix("app") && !lex.IsPrefix("xq"), "prefixes");
        // test_seed_lexicon_and_user_phrases
        var seed = LineGs02.LoadLexicon(["我的專題"]);
        int size = ((HashSet<string>)typeof(LineGs02.Lexicon).GetField("_words", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(seed)!).Count;
        True(size > 500, "seed lexicon size " + size);
        True(seed.Match("apple") && seed.Match("學生") && seed.Match("我的專題"), "seed words and a user phrase");
        string header = File.ReadLines(Path.Combine(AuthorBank.DataFolder()!, "lexicon_gs02.txt")).First();
        True(header.Contains("self-compiled", StringComparison.Ordinal), "lexicon header: " + header);
        // test_word_list_picks_alternative_letter (its lexicon_bonus=0 half is not a Leaf setting)
        (double, double)[] xs = [(.1, .2), (.3, .4), (.5, .6), (.7, .75), (.85, .95)];
        (string, double)[][] reads = [[("a", .9)], [("p", .9)], [("p", .9)], [("l", .9)], [("c", .86), ("e", .84)]];
        var table = xs.Zip(reads).ToDictionary(z => z.First, z => z.Second);
        var r = S53aRead(table, xs.Select(x => S53aBox(x.Item1, x.Item2)).ToList(), ["apple"]);
        Eq("apple", r.Texts[0].Text, "the word list picks e");
        True(r.Texts[0].InLexicon, "apple is in the word list");
        Eq("e", r.Segments[^1].Text, "last segment e");
        True(r.Segments[^1].Alternatives.Contains("c"), "c is an alternative");
        // test_word_list_does_not_override_clear_evidence
        xs = [(.1, .2), (.3, .4)];
        table = new() { [xs[0]] = [("x", .95), ("a", .60)], [xs[1]] = [("q", .95), ("n", .60)] };
        Eq("xq", S53aRead(table, xs.Select(x => S53aBox(x.Item1, x.Item2)).ToList(), ["an"]).Texts[0].Text, "clear evidence wins");
        // test_script_switch_prefers_latin_twin_inside_word
        xs = [(.1, .2), (.3, .4), (.5, .6)];
        table = new() { [xs[0]] = [("d", .9)], [xs[1]] = [("○", .9), ("o", .89)], [xs[2]] = [("g", .9)] };
        Eq("dog", S53aRead(table, xs.Select(x => S53aBox(x.Item1, x.Item2)).ToList(), []).Texts[0].Text, "dog");
        // test_wide_span_is_not_read_as_one_hanzi (the wide_penalty=.2 half; .2 is Leaf's constant)
        (double, double) a = (.10, .50), b = (.55, .95), both = (.10, .95);
        table = new() { [a] = [("中", .88)], [b] = [("國", .88)], [both] = [("國", .90)] };
        Eq(.2, S53aConst<double>("WidePenalty"), "wide penalty .2");
        Eq("中國", S53aRead(table, [S53aBox(a.Item1, a.Item2, .3, .9), S53aBox(b.Item1, b.Item2, .3, .9)], []).Texts[0].Text, "two wide hanzi");
        // test_guides_pass_placement_and_spans_are_bounded (primary calls counted, as second_pass=False did)
        xs = [(.1, .2), (.3, .4), (.5, .6), (.7, .8)];
        var fake = new S53aFake([]);
        S53aRead([], xs.Select(x => S53aBox(x.Item1, x.Item2, .42, .74)).ToList(), [], fake);
        var primary = fake.Calls.Where(c => c.Mode == "auto").ToList();
        True(primary.All(c => c.Placement == (.42, .74)), "guides: placement passed");
        True(primary.Count <= 4 + 3 + 2, "spans of 1..3 groups: " + primary.Count);
        fake = new S53aFake([]);
        S53aRead([], xs.Select(x => S53aBox(x.Item1, x.Item2)).ToList(), [], fake, guides: false);
        True(fake.Calls.All(c => c.Placement is null), "no guides: no placement");
    }

    /// <summary>T287 (test_glyphsense_gs025): text runs, per-run word credit and mixed-line decoding.</summary>
    private static void T287LineRuns()
    {
        // test_runs
        string Runs(string t) => string.Join("|", (List<string>)S53aCall(typeof(LineGs02), "TextRuns", t)!);
        Eq("apple|學生", Runs("apple學生"), "runs apple學生");
        Eq("a|1|b", Runs("a1b"), "runs a1b");
        Eq("中國| |PDF", Runs("中國 PDF"), "runs 中國 PDF");
        // test_mixed_line_gets_credit_per_run (the run_lexicon=False half is the V0.8.4 setting, not in Leaf)
        var line = new LineGs02(null, new LineGs02.Lexicon(["apple", "學生"]));
        Eq(1.0, S53aCoverage(line, "apple學生"), "apple學生 covered");
        Near(2 / 7.0, S53aCoverage(line, "appIe學生"), 7, "appIe學生 coverage");
        Eq(0.0, S53aCoverage(line, "xq"), "xq not covered");
        // test_mixed_line_decoding (the 'old' half turns off run_lexicon and latin_word_fix: not Leaf settings)
        (double, double)[] xs = [(.1, .2), (.3, .4), (.5, .6), (.7, .75), (.85, .95), (1.1, 1.5), (1.6, 2.0)];
        (string, double)[][] reads = [[("a", .9)], [("p", .9)], [("p", .9)], [("1", .87), ("l", .86)], [("E", .86), ("e", .85)],
            [("學", .9)], [("生", .9)]];
        var table = xs.Zip(reads).ToDictionary(z => z.First, z => z.Second);
        Eq("apple學生", S53aRead(table, xs.Select(x => S53aBox(x.Item1, x.Item2)).ToList(), ["apple", "學生"]).Texts[0].Text, "mixed line");
    }

    /// <summary>T288 (test_glyphsense_gs026): small letters are not merged into one character; dots and dashes.</summary>
    private static void T288LineAspectAndMarks()
    {
        // test_small_latin_letters_are_never_merged_into_one_character
        (double, double)[] xs = [(.10, .18), (.20, .28), (.30, .38)];
        var table = new Dictionary<(double, double), (string, double)[]>
        {
            [xs[0]] = [("r", .80)], [xs[1]] = [("u", .80)], [xs[2]] = [("n", .80)],
            [(.10, .28)] = [("服", .95)], [(.10, .38)] = [("服", .95)], [(.20, .38)] = [("服", .95)],
        };
        var fake = new S53aFake(table);
        var output = S53aRead(table, xs.Select(x => S53aBox(x.Item1, x.Item2, .46, .54)).ToList(), [], fake);
        Eq("run", output.Texts[0].Text, "run, not 服");
        Eq(3, fake.Calls.Count(c => c.Mode == "auto"), "merged spans not even recognised");
        // test_square_components_may_still_merge
        (double, double) left = (.10, .38), right = (.42, .70), whole = (.10, .70);
        table = new() { [left] = [("女", .80)], [right] = [("子", .80)], [whole] = [("好", .90)] };
        Eq("好", S53aRead(table, [S53aBox(left.Item1, left.Item2, .2, .8), S53aBox(right.Item1, right.Item2, .2, .8)], []).Texts[0].Text, "好");
        // test_dot_reads_as_dot (the tiny_penalty=0 half is not a Leaf setting)
        xs = [(.10, .20), (.25, .27), (.30, .40), (.45, .55)];
        (double, double)[] boxes = [(.40, .60), (.58, .60), (.40, .60), (.40, .60)];
        table = new() { [xs[0]] = [("a", .9)], [xs[1]] = [("l", .9), (".", .85)], [xs[2]] = [("b", .9)], [xs[3]] = [("c", .9)] };
        Eq("a.bc", S53aRead(table, xs.Zip(boxes).Select(z => new P[] { (z.First.Item1, z.Second.Item1), (z.First.Item2, z.Second.Item2) }).ToList(), []).Texts[0].Text, "dot");
        // test_flat_piece_reads_as_dash
        xs = [(.10, .20), (.25, .40), (.45, .55), (.60, .70)];
        boxes = [(.40, .60), (.59, .60), (.40, .60), (.40, .60)];
        table = new() { [xs[0]] = [("a", .9)], [xs[1]] = [("r", .9), ("_", .86)], [xs[2]] = [("b", .9)], [xs[3]] = [("c", .9)] };
        Eq("a_bc", S53aRead(table, xs.Zip(boxes).Select(z => new P[] { (z.First.Item1, z.Second.Item1), (z.First.Item2, z.Second.Item2) }).ToList(), []).Texts[0].Text, "dash");
    }

    /// <summary>T289 (test_glyphsense_gs027, the line part): relative guides, word gaps, coverage, the second reading,
    /// the second-pass calls and the recorded real line.</summary>
    private static void T289LineGuidesAndGaps()
    {
        (double, double)? Metrics(List<LineGs02.Group> g) => ((double, double)?)S53aCall(typeof(LineGs02), "GuideMetrics", g);
        // test_dots_and_dashes_ignored
        var m = Metrics(S53aGroups((0, .60, .1, .70), (.2, .63, .3, .70), (.4, .63, .5, .70), (.6, .699, .61, .70), (.7, .70, .9, .702), (1.0, .63, 1.1, .70)));
        True(m is not null, "metrics found");
        Near(.70, m!.Value.Item1, 3, "baseline"); Near(.07, m.Value.Item2, 3, "x-height");
        // test_no_evidence
        True(Metrics(S53aGroups((0, .6, .1, .7), (.2, .6, .3, .7), (.4, .6, .5, .7))) is null, "same heights: none");
        True(Metrics(S53aGroups((0, .6, .1, .7))) is null, "one group: none");
        // test_remap
        var (topR, bottomR) = ((double, double))S53aCall(typeof(LineGs02), "RemapPlacement", .63, .70, (.70, .07))!;
        Near(.42, topR, 7, "remap top"); Near(.74, bottomR, 7, "remap bottom");
        var (tall, _) = ((double, double))S53aCall(typeof(LineGs02), "RemapPlacement", .60, .70, (.70, .07))!;
        True(tall < .42 - .1, "a tall letter maps above");
        // test_only_lines_off_the_guides_are_remapped
        bool Follows(double b, double x) => (bool)S53aCall(typeof(LineGs02), "FollowsGuides", (b, x))!;
        True(Follows(.72, .22), "written on the guides"); True(!Follows(.694, .073), "the real small line"); True(!Follows(.56, .25), "floating");
        // test_word_gaps
        var wg = S53aGroups((0, .6, .1, .7), (.13, .6, .2, .7), (.23, .6, .3, .7), (.6, .6, .7, .7), (.73, .6, .8, .7));
        Eq("3", string.Join(",", ((HashSet<int>)S53aCall(typeof(LineGs02), "WordGaps", wg, (double?).1)!).Order()), "a gap before group 3");
        Eq("", string.Join(",", (HashSet<int>)S53aCall(typeof(LineGs02), "WordGaps", wg.Take(3).ToList(), (double?).1)!), "no gap in three");
        // test_word_gap_blocks_cross_word
        var lr = new LineGs02(null, new LineGs02.Lexicon(["beta", "bat", "apple", "學生", "run", "tests"]));
        Near(1.0, S53aCoverage(lr, "beta學生"), 7, "beta學生");
        Near(2 / 6.0, S53aCoverage(lr, "beta學生", [3]), 7, "beta學生 cut at 3");
        Eq(1.0, S53aCoverage(lr, "batapple", [3]), "bat|apple");
        // test_hanzi_segments_optional_and_off_by_default (off is Leaf's only setting)
        Eq(0.0, S53aCoverage(lr, "聯經學生"), "hanzi segments off");
        // test_patterns (the patterns=False half is not a Leaf setting)
        Near(1.0, S53aCoverage(lr, "V0.8.6"), 7, "version pattern");
        True(S53aCoverage(lr, "Vo.B.6") < .2, "not a version");
        Eq(1.0, S53aCoverage(lr, "run_tests_V1.2.3.bat", []), "file name pattern");
        // test_second_reading_merged_with_discount_and_width_limit (the second_pass=False half is not a Leaf setting)
        var plain = new LineGs02(null, new LineGs02.Lexicon([]));
        typeof(LineGs02).GetField("_typicalH", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(plain, (double?).1);
        var narrow = new LineGs02.Span { Start = 0, End = 1, Box = (0, 0, .05, .1), Candidates = [("關", .786), ("步", .768)], Second = [("p", .797), ("P", .773)] };
        var cands = ((List<(string Text, double Score)>)S53aCallOn(plain, "Candidates", narrow)!).ToDictionary(c => c.Text, c => c.Score);
        Near(.797 - S53aConst<double>("SecondDiscount"), cands["p"], 7, "second reading discounted");
        Eq(.786, cands["關"], "first reading kept");
        var wide = new LineGs02.Span { Start = 0, End = 1, Box = (0, 0, .5, .1), Candidates = [("學", .85)], Second = [("B", .9)] };
        True(!((List<(string Text, double Score)>)S53aCallOn(plain, "Candidates", wide)!).Any(c => c.Text == "B"), "too wide for a second reading");
        // test_one_latin_reading_per_span_only_in_mixed_modes
        P[][] two = [[(.1, .3), (.2, .9)], [(.5, .3), (.6, .9)]];
        var rec = new S53aFake([]);
        S53aAnalyze(rec, two);
        Eq(rec.Calls.Count(c => (c.Mode, c.Limit) == ("auto", S53aConst<int>("TopK"))), rec.Calls.Count(c => (c.Mode, c.Limit) == ("en", S53aConst<int>("SecondPassK"))),
            "one English reading per span in auto mode");
        rec = new S53aFake([]);
        S53aAnalyze(rec, two, mode: "zh-TW");
        True(rec.Calls.All(c => c.Mode == "zh-TW"), "zh-TW: no second reading");
        // test_real_line (candidates recorded from the author's board line; the v086 data file)
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Path.Combine(_repo, "tests", "data", "line_real_v086_candidates.json")));
        var data = doc.RootElement;
        var groups = data.GetProperty("groups").EnumerateArray().Select(v => new LineGs02.Group
        {
            X0 = v[0].GetDouble(), Y0 = v[1].GetDouble(), X1 = v[2].GetDouble(), Y1 = v[3].GetDouble(),
            Strokes = v[4].EnumerateArray().Select(i => i.GetInt32()).ToList(),
        }).ToList();
        var spans = data.GetProperty("spans").EnumerateArray().Select(v =>
        {
            int i = v.GetProperty("i").GetInt32(), j = v.GetProperty("j").GetInt32();
            var box = v.GetProperty("box");
            return ((i, j), new LineGs02.Span
            {
                Start = i, End = j, Box = (box[0].GetDouble(), box[1].GetDouble(), box[2].GetDouble(), box[3].GetDouble()),
                Candidates = v.GetProperty("candidates").EnumerateArray().Select(c => (c[0].GetString()!, c[1].GetDouble())).ToList(),
                Second = v.GetProperty("second").EnumerateObject().Select(c => (c.Name, c.Value.GetDouble())).ToList(),
            });
        }).ToList();
        var analysis = new LineGs02.Analysis(groups, spans, data.GetProperty("line_h").GetDouble());
        Eq(data.GetProperty("expected").GetString(), new LineGs02(null, LineGs02.LoadLexicon()).Decode(analysis).Texts[0].Text, "the real v086 line");
    }
}
