using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Dsp.Handwriting;
using P = (double X, double Y);

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S5.3a: the single-character recogniser Python unit tests (test_glyphsense_v79 / refinement_v791 /
/// topology_v792 / v793 / geometry_v794 / v797 / v798) on Leaf's GlyphRecognizer. Python's GlyphRecognizer() with
/// the author bank present is engine gs01, which is what Leaf uses.</summary>
internal static partial class Program
{
    private static readonly (int W, int H) S53aCanvas = (760, 245);

    // tests/test_glyphsense_refinement_v791.SAMPLES: hand-composed H, A, 2, +, minus, equals (board pixels)
    private static readonly (string Label, P[][] Paths)[] S53aSamples =
    [
        ("2", [[(196, 197), (201, 185), (215, 173), (232, 169), (252, 174), (265, 186), (272, 200),
            (269, 214), (260, 228), (241, 242), (218, 256), (187, 276), (222, 276), (260, 278), (297, 280)]]),
        ("+", [[(168, 239), (312, 250)], [(236, 183), (240, 304)]]),
        ("H", [[(222, 299), (223, 223), (223, 179)], [(291, 179), (291, 292)], [(223, 226), (290, 221)]]),
        ("A", [[(196, 286), (218, 248), (244, 163), (266, 222), (305, 296)], [(217, 254), (276, 254)]]),
        ("−", [[(166, 231), (367, 232)]]),
        ("=", [[(220, 219), (397, 222)], [(214, 261), (397, 255)]]),
    ];

    private static P[][] S53aSample(string label) => S53aSamples.Single(s => s.Label == label).Paths;

    private static P[][] S53aToBoard(P[][] paths) =>
        paths.Select(p => p.Select(q => ((q.X - 18) / S53aCanvas.W, (q.Y - 110) / S53aCanvas.H)).ToArray()).ToArray();

    private static P[][] S53aGlyph(string label) => GlyphTemplates.Get.GlyphOf[label];

    /// <summary>glyphsense_v79.GlyphFactory.make (a test input generator; Leaf has no factory): seeded shuffle,
    /// reverse, slant and jitter of the authored paths, with Python's random sequence.</summary>
    private static P[][] S53aMake(string symbol, int seed = 0, double slant = 0, double jitter = 0, bool reverse = true, bool shuffle = true)
    {
        if (!GlyphTemplates.Get.GlyphOf.TryGetValue(symbol, out var glyph)) throw new KeyNotFoundException(symbol);
        if (!(-.30 <= slant && slant <= .30) || !(0 <= jitter && jitter <= .08)) throw new ArgumentException("超出允許的字形變化範圍");
        var rnd = new PythonRandom(seed);
        var strokes = glyph.Select(s => s.ToList()).ToList();
        if (shuffle) rnd.Shuffle(strokes);
        if (reverse) strokes = strokes.Select(s => rnd.NextDouble() < .5 ? Enumerable.Reverse(s).ToList() : s).ToList();
        var modified = new List<P[]>();
        foreach (var s in strokes)
            modified.Add(s.Select(q =>
            {
                double x = Py.Max(0.0, Py.Min(1.0, q.X + slant * (q.Y - .5) + rnd.Uniform(-jitter, jitter)));
                double y = Py.Max(0.0, Py.Min(1.0, q.Y + rnd.Uniform(-jitter, jitter)));
                return (x, y);
            }).ToArray());
        return [.. modified];
    }

    private static GlyphRecognizer S53aRecognizer(HandwritingMemoryStore? memory = null) => new(memory, "gs01", null, null);

    private static List<GlyphCandidate> S53aRec(GlyphRecognizer rec, IReadOnlyList<IReadOnlyList<P>> strokes, string mode = "auto",
        int limit = 5, (int W, int H)? canvas = null) =>
        rec.Recognize(strokes.Select(s => (IReadOnlyList<P>)s.ToArray()).ToArray(), mode, limit, useMemory: true, canvas: canvas, placement: null);

    private static string S53aTop(List<GlyphCandidate> result) => result.Count > 0 ? result[0].Text : "(none)";

    private static string S53aList(List<GlyphCandidate> result) => string.Join(" ", result.Select(c => $"{c.Text}:{c.Score}"));

    private static void S53aThrows<TException>(Action action, string what) where TException : Exception
    {
        try { action(); }
        catch (TException) { return; }
        throw new InvalidOperationException(what + ": expected " + typeof(TException).Name);
    }

    private static (double X, double Y) S53aSpan(IEnumerable<IEnumerable<P>> strokes)
    {
        var (x0, y0, x1, y1) = S53aInkBox(strokes);
        return (x1 - x0, y1 - y0);
    }

    /// <summary>T292 (test_glyphsense_v79): stroke order free, known templates, ambiguity kept, local memory on confirmation.</summary>
    private static void T292GlyphSenseV79()
    {
        var rec = S53aRecognizer();
        // test_reordered_or_reversed_strokes_are_equivalent
        var original = S53aMake("H", 1, reverse: false, shuffle: false);
        var altered = original.Reverse().Select(s => s.Reverse().ToArray()).ToArray();
        True(Glyph.Similarity(Glyph.Raster(original), Glyph.Raster(altered)) > .98, "reversed ink rasters the same");
        Eq("H", S53aTop(S53aRec(rec, altered)), "reversed H");
        // test_experimental_known_templates_not_fake_ocr
        foreach (string symbol in new[] { "H", "A", "Z", "=", "√", "十", "中" })
        {
            var result = S53aRec(rec, S53aMake(symbol, 12, .02, .002));
            True(result.Any(c => c.Text == symbol), symbol + " among " + S53aList(result));
            True(result.All(c => 0 <= c.Score && c.Score <= 1), symbol + " scores in 0..1");
        }
        True(S53aRec(rec, []).Count == 0, "no ink: no candidates");
        // test_ambiguous_same_shape_remains_multiple_candidates
        var one = S53aRec(rec, S53aGlyph("一"), limit: 8);
        True(one.Any(c => c.Text == "一") && one.Any(c => c.Text == "−"), "一 and − both kept: " + S53aList(one));
        // test_generation_reproducible_and_bounded (the factory is the test's own input generator)
        var t = S53aMake("T", 17, .04, .02);
        True(S53aSameInk(t, S53aMake("T", 17, .04, .02)) && !S53aSameInk(t, S53aMake("T", 18, .04, .02)), "factory seed decides");
        S53aThrows<ArgumentException>(() => S53aMake("T", slant: .55), "slant out of range");
        // test_local_memory_only_after_confirmation_and_opt_out
        var store = new HandwritingMemoryStore(NewDir("s53a-v79-memory"));
        var sample = S53aMake("H");
        Eq(0, store.GlyphCount(), "empty memory");
        True(store.RememberGlyph(sample, "H"), "remember after confirmation");
        Eq(1, store.GlyphCount(), "one remembered");
        Eq("H", store.Examples()[0].Label, "example label");
        store.SetEnabled(false);
        True(!store.RememberGlyph(sample, "H"), "switched off: not remembered");
        True(store.Examples().Count == 0, "switched off: no examples");
        Eq(1, store.GlyphCount(), "switched off: kept");
        store.SetEnabled(true);
        Eq(1, store.ClearGlyphs(), "clear");
        Eq(0, store.GlyphCount(), "cleared");
        // test_memory_accepts_custom_confirmed_symbol_without_model_training
        var memory = new HandwritingMemoryStore(NewDir("s53a-v79-custom"));
        P[][] novel = [[(.10, .2), (.20, .35), (.75, .8)], [(.75, .8), (.8, .1)]];
        memory.RememberGlyph(novel, "好");
        var custom = S53aRec(S53aRecognizer(memory), novel, limit: 10);
        Eq(GlyphRanking.Personal, custom.First(c => c.Text == "好").Source, "confirmed symbol comes from personal memory");
    }

    /// <summary>T293 (test_glyphsense_refinement_v791): board aspect, six hard glyphs, −/一 tie, memory does not override.</summary>
    private static void T293GlyphSenseV791()
    {
        var rec = S53aRecognizer();
        // test_physical_aspect_ratio_is_restored
        var h = S53aToBoard(S53aSample("H"));
        var (xs, ys) = S53aSpan(Glyph.RestoreBoardAspect(h, S53aCanvas));
        Near(69 / 120.0, xs / ys, 2, "physical aspect");
        var (wx, wy) = S53aSpan(Glyph.RestoreBoardAspect(h, null));
        True(wx / wy < .22, "old V7.9 distortion without the board size");
        // test_six_challenging_glyphs_rank_correctly
        foreach (var (label, paths) in S53aSamples)
        {
            var result = S53aRec(rec, S53aToBoard(paths), canvas: S53aCanvas);
            Eq(label, S53aTop(result), "sample " + label + ": " + S53aList(result));
            True(result.All(c => 0 <= c.Score && c.Score <= 1), "sample " + label + " scores");
        }
        // test_minus_and_chinese_one_remain_ambiguous
        var minus = S53aRec(rec, S53aToBoard(S53aSample("−")), limit: 8, canvas: S53aCanvas).ToDictionary(c => c.Text, c => c.Score);
        True(minus.ContainsKey("一") && minus.ContainsKey("−"), "一 and − present");
        Eq(minus["−"], minus["一"], "一 and − tie");
        // test_reversed_pen_order_preserves_recognition
        foreach (string ch in new[] { "A", "2", "H", "+" })
            Eq(ch, S53aTop(S53aRec(rec, S53aMake(ch, 12, .025, .003))), "reordered " + ch);
        // test_local_memory_does_not_override_independent_shape_evidence
        var mem = new HandwritingMemoryStore(NewDir("s53a-v791-memory"));
        mem.RememberGlyph(S53aToBoard(S53aSample("H")), "H");
        var output = S53aRec(S53aRecognizer(mem), S53aToBoard(S53aSample("H")), canvas: S53aCanvas);
        Eq("H", S53aTop(output), "memory H");
        Eq(GlyphRanking.Personal, output[0].Source, "memory H source");
        // test_invalid_board_dimensions_are_rejected
        S53aThrows<ArgumentException>(() => S53aRec(rec, S53aToBoard(S53aSample("A")), canvas: (760, 0)), "board height 0");
    }

    /// <summary>T294 (test_glyphsense_topology_v792): the crossbar decides A against 人, reordering, memory reopen and clear.</summary>
    private static void T294GlyphSenseV792()
    {
        var rec = S53aRecognizer();
        // test_crossbar_is_discriminative_in_the_same_script_independent_bank
        var a = Topology792.Describe(S53aGlyph("A"), null); var han = Topology792.Describe(S53aGlyph("人"), null);
        True(a.Horizontal[1] > .40, "A has a middle crossbar");
        True(han.Horizontal[1] < .05, "人 has none");
        True(Topology792.Similarity(a, a) > Topology792.Similarity(a, han) + .15, "topology separates A and 人");
        // test_a_retains_first_place_with_off_center_crossbar
        P[][][] variants =
        [
            [[(.13, .96), (.42, .11), (.51, .08), (.90, .96)], [(.27, .66), (.72, .64)]],
            [[(.12, .92), (.49, .04), (.91, .95)], [(.20, .57), (.81, .60)]],
            [[(.14, .92), (.48, .10), (.52, .06), (.87, .91)], [(.26, .60), (.72, .62)]],
        ];
        foreach (var paths in variants)
        {
            var result = S53aRec(rec, paths);
            Eq("A", S53aTop(result), "off-centre crossbar: " + S53aList(result));
        }
        // test_simple_v_strokes_do_not_get_a_automatic_boost
        var noBar = S53aRec(rec, [[(.15, .93), (.50, .09), (.88, .95)]], limit: 20).ToDictionary(c => c.Text, c => c.Score);
        True(noBar.ContainsKey("人"), "人 among the candidates");
        True(noBar["人"] > noBar.GetValueOrDefault("A", 0), "no crossbar: 人 above A");
        // test_six_reference_shapes_keep_correct_top_choice
        foreach (var (label, paths) in S53aSamples)
            Eq(label, S53aTop(S53aRec(rec, S53aToBoard(paths), canvas: S53aCanvas)), "reference " + label);
        // test_a_geometry_survives_pen_reordering
        foreach (int seed in new[] { 1, 6, 19 })
            Eq("A", S53aTop(S53aRec(rec, S53aMake("A", seed, .035, .006))), "reordered A seed " + seed);
        // test_minus_remains_ambiguous_when_no_language_context
        var res = S53aRec(rec, S53aGlyph("−"), limit: 12).ToDictionary(c => c.Text, c => c.Score);
        Eq(res["−"], res["一"], "一 and − tie");
        // test_knowledge_survives_store_reopen_and_can_be_cleared
        string root = NewDir("s53a-v792-memory");
        var boardA = S53aToBoard(S53aSample("A"));
        var before = S53aRec(rec, boardA, canvas: S53aCanvas);
        var db = new HandwritingMemoryStore(root);
        Eq(0, db.GlyphCount(), "empty memory");
        True(db.RememberGlyph(boardA, "A"), "remembered");
        var reopened = new HandwritingMemoryStore(root);
        Eq(1, reopened.GlyphCount(), "reopened count");
        var after = S53aRec(S53aRecognizer(reopened), boardA, canvas: S53aCanvas);
        Eq("A", S53aTop(after), "after memory");
        Eq(GlyphRanking.Personal, after[0].Source, "after memory source");
        Eq("A", S53aTop(before), "before memory");
        reopened.SetEnabled(false);
        True(reopened.Examples().Count == 0, "switched off: no examples");
        Eq(1, reopened.GlyphCount(), "switched off: kept");
        reopened.SetEnabled(true);
        Eq(1, reopened.ClearGlyphs(), "clear");
        Eq(0, new HandwritingMemoryStore(root).GlyphCount(), "cleared after reopen");
        // test_absent_strokes_return_no_candidate
        True(S53aRec(rec, []).Count == 0, "no ink: no candidates");
    }

    /// <summary>T295 (test_glyphsense_v793): the bridge between sloped supports, and the portable ink capture file.</summary>
    private static void T295GlyphSenseV793()
    {
        var rec = S53aRecognizer();
        // test_bridge_separates_a_from_hanzi_and_triangle
        True(Relation793.BridgeBetweenSlopedSupports(S53aGlyph("A")) > .85, "A has a bridge");
        foreach (string other in new[] { "人", "△", "4", "H", "+", "−" })
            True(Relation793.BridgeBetweenSlopedSupports(S53aGlyph(other)) < .15, other + " has no bridge");
        // test_measured_reference_strokes_rank_a_and_five_other_symbols
        foreach (var (label, paths) in S53aSamples)
        {
            var result = S53aRec(rec, S53aToBoard(paths), limit: 7, canvas: S53aCanvas);
            Eq(label, S53aTop(result), "measured " + label + ": " + S53aList(result));
        }
        True(Relation793.BridgeBetweenSlopedSupports(Glyph.RestoreBoardAspect(S53aToBoard(S53aSample("A")), S53aCanvas)) > .40, "board A bridge");
        // test_a_stroke_order_independent
        foreach (int seed in new[] { 0, 3, 8, 15, 30 })
            Eq("A", S53aTop(S53aRec(rec, S53aMake("A", seed, .025, .004))), "A seed " + seed);
        // test_missing_bar_is_not_a
        True(S53aTop(S53aRec(rec, [[(.13, .90), (.48, .10), (.84, .94)]], limit: 4)) != "A", "no bar: not A");

        // CaptureTests / test_export_import_roundtrip_and_no_automatic_upload (glyphsense_capture_v793 is Leaf's HandwritingCaptureStore)
        var strokes = S53aToBoard(S53aSample("A"));
        var payload = JsonNode.Parse(HandwritingCaptureStore.Export(strokes, S53aCanvas.W, S53aCanvas.H, "A", true))!;
        Eq("duplexscanpdf.glyphsense.ink-sample.v1", (string)payload["schema"]!, "capture schema");
        True((bool)payload["label_confirmed"]! && !(bool)payload["uploaded"]! && !(bool)payload["pdf_contents_included"]!, "capture flags");
        Eq("not_recorded", (string)payload["pressure_source"]!, "no pressure recorded");
        string dir = NewDir("s53a-v793-capture"), path = Path.Combine(dir, "ink.json");
        File.WriteAllBytes(path, HandwritingCaptureStore.Export(strokes, S53aCanvas.W, S53aCanvas.H, "A", true));
        var record = HandwritingCaptureStore.Import(path, S53aCanvas.W, S53aCanvas.H);
        Eq("A", record.Label, "imported label");
        True(record.CanvasWidth == S53aCanvas.W && record.CanvasHeight == S53aCanvas.H, "imported canvas size");
        Eq(2, record.Strokes.Count, "imported strokes");
        Eq("A", S53aTop(S53aRec(rec, record.Strokes, canvas: S53aCanvas)), "imported ink still reads A");
        // test_unconfirmed_text_never_becomes_verified_label
        var ink = JsonNode.Parse(HandwritingCaptureStore.Export(S53aToBoard(S53aSample("H")), S53aCanvas.W, S53aCanvas.H, "H", false))!;
        Eq("", (string)ink["label"]!, "unconfirmed: no label");
        True(!(bool)ink["label_confirmed"]!, "unconfirmed flag");
        // test_canvas_rebase_preserves_physical_aspect (rebase_strokes is done by Import onto the target board)
        P[][] line = [[(.2, .2), (.8, .8)]];
        File.WriteAllBytes(path, HandwritingCaptureStore.Export(line, 760, 245, "", false));
        var moved = HandwritingCaptureStore.Import(path, 380, 245).Strokes;
        double dx = (moved[0][1].X - moved[0][0].X) * 380, dy = (moved[0][1].Y - moved[0][0].Y) * 245;
        Near(760 / 245.0, dx / dy, 4, "rebase keeps the physical aspect");
        Near(.8, HandwritingCaptureStore.Import(path, 760, 245).Strokes[0][1].X, 7, "same board: unchanged");
        // test_invalid_geometry_rejected (Python's [True, .2] case cannot be written as C# double points)
        foreach (var bad in new P[][][] { [[(double.NaN, .4)]], [[(1.1, .2)]], [] })
            S53aThrows<AlgoException>(() => HandwritingCaptureStore.Export(bad, S53aCanvas.W, S53aCanvas.H, "", false), "invalid geometry");
        // test_reject_arbitrary_json
        string x = Path.Combine(dir, "x.json");
        File.WriteAllText(x, "{\"__type__\": \"code\", \"source\": \"malicious\"}");
        S53aThrows<AlgoException>(() => HandwritingCaptureStore.Import(x, 760, 245), "arbitrary JSON");
    }

    private static P[] S53aDense(P[] points, int n = 50, double noise = 0)
    {
        var result = new List<P> { points[0] };
        foreach (var (a, b) in points.Zip(points.Skip(1)))
            for (int i = 1; i <= n; i++)
            {
                double t = (double)i / n;
                double offset = noise * Math.Sin(Math.PI * t) * Math.Sin(11 * Math.PI * t);
                result.Add((a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t + offset));
            }
        return [.. result];
    }

    /// <summary>T296 (test_glyphsense_geometry_v794): path simplification, crossbar under dense sampling, pure preparation.</summary>
    private static void T296GlyphSenseV794()
    {
        var rec = S53aRecognizer();
        // test_dense_centerline_is_one_long_segment
        var line = S53aDense([(.2, .48), (.8, .48)], 150, .002);
        var original = line.ToArray();
        True(Geometry794.SimplifyPath(line, .012).Length <= 3, "dense line: few vertices");
        True(line.SequenceEqual(original), "input must remain unchanged");
        True(Geometry794.HorizontalCrossbarStrength([line]) > .58, "dense line is a crossbar");
        // test_sparse_dense_and_reverse_all_detect_crossbar
        var baseline = S53aGlyph("A").Select(p => p.ToArray()).ToArray();
        var rich = baseline.Select(p => S53aDense(p, 44, .002)).ToArray();
        var reverse = rich.Reverse().Select(s => s.Reverse().ToArray()).ToArray();
        foreach (var samples in new[] { baseline, rich, reverse })
        {
            string what = "points " + string.Join(",", samples.Select(s => s.Length));
            True(Glyph.CenterLineHints(samples) > .40, what + ": centre line");
            True(Relation793.BridgeBetweenSlopedSupports(samples) > .70, what + ": bridge");
            Eq("A", S53aTop(S53aRec(rec, samples)), what + ": A");
        }
        // test_same_label_under_high_frequency_sampling
        foreach (var (label, paths) in S53aSamples)
        {
            var dense = S53aToBoard(paths).Select(s => S53aDense(s, 28, .00004)).ToArray();
            Eq(label, S53aTop(S53aRec(rec, dense, canvas: S53aCanvas)), "dense " + label);
        }
        // test_corner_is_preserved
        var vertices = Geometry794.SimplifyPath(S53aDense([(.1, .2), (.5, .2), (.5, .8)], 70, .001));
        True(vertices.Any(v => Math.Sqrt((v.X - .5) * (v.X - .5) + (v.Y - .2) * (v.Y - .2)) < .02), "corner kept");
        True(vertices.Length >= 3, "corner: three vertices");
        // test_one_dash_does_not_gain_interior_bridge
        foreach (string name in new[] { "−", "人", "△" })
            True(Relation793.BridgeBetweenSlopedSupports(S53aGlyph(name)) < .15, name + " has no bridge");
        // test_missing_crossbar_is_not_a
        True(S53aTop(S53aRec(rec, [S53aDense([(.14, .9), (.48, .1), (.87, .92)], 60, .001)])) != "A", "no crossbar: not A");
        // test_invalid_geometry_is_rejected
        S53aThrows<ArgumentException>(() => Geometry794.SimplifyPath([(.2, .3), (double.NaN, .4)]), "NaN point");
        S53aThrows<ArgumentException>(() => Geometry794.SimplifyPath([(.1, .2), (.8, .9)], -.1), "negative tolerance");
        // test_pure_preparation_agrees_with_scoring: preparing the input features once gives the same scores
        var bank = new GeometryBank<string>(GlyphTemplates.Get.Glyphs);
        var h = S53aMake("H", 3);
        var mask = Glyph.Raster(h);
        var inputBase = Glyph.Distance(mask); var inputAffine = Glyph.Distance(Glyph.AffineMask(mask));
        var observed = GeometryBank<string>.PrepareInput(h, mask);
        foreach (string label in new[] { "H", "A", "人", "4" })
            Eq(bank.Score(inputBase, inputAffine, true, label, GeometryBank<string>.PrepareInput(h, mask)),
                bank.Score(inputBase, inputAffine, true, label, observed), "prepared once: " + label);
    }

    /// <summary>T297 (test_glyphsense_v797): Traditional Chinese templates and modes, and confirmed-phrase prediction.</summary>
    private static void T297GlyphSenseV797()
    {
        var rec = S53aRecognizer();
        var t = GlyphTemplates.Get;
        // test_zh_core_templates_author_owned
        foreach (string c in Py.Chars("你好我是學生文字天地日月山水火林明"))
            True(t.GlyphOf.ContainsKey(c) && t.LanguageOf[c] == "zh-TW", "zh-TW template " + c);
        Eq("女,子,left-right", string.Join(",", t.ComponentRelations["好"]), "好 relation");
        // Python's recognize adds the author bank's languages to LANGUAGE_OF (setdefault); Leaf looks in both the same way.
        var bankLanguage = (AuthorBank.Shared() ?? throw new InvalidOperationException("author bank missing")).LanguageOf;
        string? Language(string ch) => t.LanguageOf.TryGetValue(ch, out var l) ? l : bankLanguage.GetValueOrDefault(ch);
        // test_zh_only_restricts_results
        var zh = S53aRec(rec, t.GlyphOf["好"], "zh-TW", 12);
        True(zh.Count > 0 && zh.All(c => Language(c.Text) == "zh-TW"), "zh-TW only: " + S53aList(zh));
        // test_bilingual_has_both_languages
        var both = S53aRec(rec, t.GlyphOf["A"], "bilingual", 18);
        True(both.Count > 0 && both.All(c => Language(c.Text) is "en" or "zh-TW"), "bilingual: " + S53aList(both));
        // test_digit_mode_not_regressed
        Eq("2", S53aTop(S53aRec(rec, t.GlyphOf["2"], "digits")), "digit mode");
        // test_ai_untrained_disabled: Leaf has no AI adapter at all (glyphsense_ai_adapter_v797 was not ported)
        True(!typeof(GlyphRecognizer).Assembly.GetTypes().Any(x => x.Name.Contains("ModelCandidate") || x.Name.Contains("AiAdapter")), "no AI model in Leaf");

        // TestPhrase / test_confirmed_prefix_predictions_persist (PhraseMemory is HandwritingMemoryStore's phrase part; the memory switch is the enabled lambda)
        var db = new HandwritingMemoryStore(NewDir("s53a-v797-phrases"));
        True(db.RememberPhrase("我是研究生"), "remember a phrase");
        db.RememberPhrase("我是工程師"); db.RememberPhrase("我是研究生");
        Eq("我是研究生", db.Predict("我是")[0], "most used first");
        var reloaded = new HandwritingMemoryStore(db.Root);
        Eq("我是工程師,我是研究生", string.Join(",", reloaded.Predict("我是").Order(StringComparer.Ordinal)), "kept after reload");
        Eq(2, reloaded.PhraseCount(), "phrase count");
        // test_opt_out_disables_read_write
        var off = new HandwritingMemoryStore(NewDir("s53a-v797-optout"));
        off.RememberPhrase("你好世界");
        off.SetEnabled(false);
        True(off.Predict("你好").Count == 0, "switched off: no predictions");
        True(!off.RememberPhrase("你好研究"), "switched off: not remembered");
        off.SetEnabled(true);
        Eq("你好世界", string.Join(",", off.Predict("你好")), "switched on again");
        // test_phrases_listing_respects_switch (test_glyphsense_gs02)
        var listing = new HandwritingMemoryStore(NewDir("s53a-gs02-phrases"));
        listing.RememberPhrase("我的專題"); listing.RememberPhrase("我的專題"); listing.RememberPhrase("apple pie");
        Eq("我的專題", listing.Phrases()[0], "most used phrase first");
        listing.SetEnabled(false);
        True(listing.Phrases().Count == 0, "switched off: no phrases listed");
        // test_untrusted_wildcards_literal
        var wild = new HandwritingMemoryStore(NewDir("s53a-v797-wildcards"));
        wild.RememberPhrase("AB_123"); wild.RememberPhrase("ABz123");
        Eq("AB_123", string.Join(",", wild.Predict("AB_")), "_ is literal");
        // test_single_char_not_word_and_clear
        var single = new HandwritingMemoryStore(NewDir("s53a-v797-single"));
        S53aThrows<AlgoException>(() => single.RememberPhrase("你"), "one character is not a phrase");
        single.RememberPhrase("你好");
        Eq(1, single.ClearPhrases(), "clear");
        Eq(0, single.PhraseCount(), "cleared");
    }

    /// <summary>T298 (test_glyphsense_v798): reviewed Hanzi parts, zh-TW top choices, bounded spatial corroboration.</summary>
    private static void T298GlyphSenseV798()
    {
        var rec = S53aRecognizer();
        var t = GlyphTemplates.Get;
        // test_formally_reviewed_parts_are_present (validate_templates ran on the Python source; Leaf reads the frozen
        // template data, so the check is the reviewed relations and parts themselves)
        Eq("白,勺", string.Join(",", t.ComponentRelations["的"].Take(2)), "的 relation");
        Eq("top-middle-bottom", t.ComponentRelations["學"][^1], "學 relation");
        True(t.Parts.Any(p => p.Key == "臼") && t.Parts.Any(p => p.Key == "白"), "parts 臼 and 白");
        // test_obsolete_misleading_school_component_is_gone
        True(t.ComponentRelations["學"][0] != "艹", "學 is not 艹");
        // test_every_corrected_hanzi_in_zh_scope
        foreach (string label in Py.Chars("我的是學你字好"))
            Eq(label, S53aTop(S53aRec(rec, t.GlyphOf[label], "zh-TW")), "zh-TW " + label);
        // test_mixed_latin_digit_baselines
        foreach (char label in "ABHa2")
            Eq(label.ToString(), S53aTop(S53aRec(rec, t.GlyphOf[label.ToString()])), "auto " + label);
        // test_spatial_signature_normalization
        var a = GlyphRanking.SpatialSignature(Glyph.Raster(t.GlyphOf["A"]));
        Near(1, a.Sum(), 7, "signature sums to 1");
        Near(1, Py.Max(0.0, 1.0 - .5 * Glyph.AbsSum(a, a)), 7, "self agreement");
        // test_weak_corrob_is_bounded_not_hard_script_bias
        const string structure = "GlyphSense 結構比對（實驗）";
        List<GlyphCandidate> fake = [new("A", .75, structure), new("人", .74, structure)];
        var output = GlyphRanking.RerankChinese(fake, Glyph.Raster(t.GlyphOf["A"]), "auto");
        Eq("A,人", string.Join(",", output.Select(x => x.Text).Order(StringComparer.Ordinal)), "both kept");
        True(fake.Zip(output).All(p => Math.Abs(p.First.Score - p.Second.Score) <= .02801), "adjustment bounded");
        // test_personal_record_unmodified_by_corrob
        List<GlyphCandidate> personal = [new("我", .88, GlyphRanking.Personal)];
        Eq(personal[0], GlyphRanking.RerankChinese(personal, Glyph.Raster(t.GlyphOf["好"]), "auto")[0], "personal record untouched");
        // test_stroke_order_and_jitter_zh
        foreach (string label in Py.Chars("好我字"))
        {
            var matches = S53aRec(rec, S53aMake(label, 4, .01, .002), "zh-TW");
            True(matches.Take(3).Any(v => v.Text == label), label + " in the top 3: " + S53aList(matches));
        }
        // test_no_auto_model_or_upload: Leaf's recogniser has no AI backend field
        True(!typeof(GlyphRecognizer).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Public).Any(f => f.Name.Contains("ai", StringComparison.OrdinalIgnoreCase) ||
            f.Name.Contains("backend", StringComparison.OrdinalIgnoreCase)), "no AI backend");
    }
}
