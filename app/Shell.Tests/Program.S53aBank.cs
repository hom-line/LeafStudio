using System.Reflection;
using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Dsp.Handwriting;
using P = (double X, double Y);

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S5.3a: the author bank, synthetic samples, confirmed characters and page ink Python unit tests
/// (test_glyphsense_gs02 / gs027 / gs07) on Leaf's port.</summary>
internal static partial class Program
{
    private static readonly P[][] S53aSquare = [[(0.2, 0.2), (0.8, 0.2), (0.8, 0.8)], [(0.2, 0.5), (0.7, 0.5)]];

    private static (double X0, double Y0, double X1, double Y1) S53aInkBox(IEnumerable<IEnumerable<P>> strokes)
    {
        var pts = strokes.SelectMany(s => s).ToList();
        return (pts.Min(p => p.X), pts.Min(p => p.Y), pts.Max(p => p.X), pts.Max(p => p.Y));
    }

    /// <summary>T290 (test_glyphsense_gs027, GS-0.3): synthetic samples are deterministic, bounded, in memory only.</summary>
    private static void T290SyntheticSamples()
    {
        // test_vary_deterministic_and_bounded
        var a = Synth03.Vary(S53aSquare, new PythonRandom(5)); var b = Synth03.Vary(S53aSquare, new PythonRandom(5));
        var c = Synth03.Vary(S53aSquare, new PythonRandom(6));
        True(S53aSameInk(a, b) && !S53aSameInk(a, c), "vary: the seed decides");
        Eq(S53aSquare.Length, a.Length, "vary keeps the strokes");
        for (int seed = 0; seed < 50; seed++)
        {
            var (x0, y0, x1, y1) = S53aInkBox(Synth03.Vary(S53aSquare, new PythonRandom(seed)));
            True(.6 * .6 < x1 - x0 && x1 - x0 < 1.7 * .6, $"seed {seed} width {x1 - x0}");
            True(.6 * .6 < y1 - y0 && y1 - y0 < 1.5 * .6, $"seed {seed} height {y1 - y0}");
            True(Math.Abs((x0 + x1) / 2 - .5) < .12 && Math.Abs((y0 + y1) / 2 - .5) < .12, $"seed {seed} centre");
        }
        // test_blend
        P[][] other = [[(0.25, 0.2), (0.75, 0.25), (0.8, 0.75)], [(0.2, 0.55), (0.7, 0.5)]];
        Eq(2, Synth03.Blend(S53aSquare, other, .5)?.Length ?? -1, "blend of two takes");
        True(Synth03.Blend(S53aSquare, S53aSquare[..1], .5) is null, "stroke count differs: no blend");
        P[][] loop = [[(0.5, 0.2), (0.8, 0.5), (0.5, 0.8), (0.2, 0.5), (0.5, 0.2)]], flat = [[(0.2, 0.5), (0.8, 0.5)]];
        True(Synth03.Blend(loop, flat, .5) is null, "written too differently: no blend");
        // test_resample
        var r = Synth03.Resample([(0.0, 0.0), (1.0, 0.0)], 5);
        Eq(5, r.Length, "resample count"); Near(.5, r[2].X, 7, "resample middle");
        // test_synthesize_provenance
        List<BankItem> Items() =>
        [
            new() { Char = "a", Variant = "standard", Category = "lower", Guide = "latin", Box = [0, 0, 1, 1], Strokes = S53aSquare.Select(s => s.ToArray()).ToArray() },
            new() { Char = "a", Variant = "fast", Category = "lower", Guide = "latin", Box = [0, 0, 1, 1], Strokes = other },
        ];
        var items = Items();
        var output = Synth03.Synthesize(items, 2, 3);
        Eq(2 * 2 + 1, output.Count, "two per template and one blend");
        True(output.All(o => o.Provenance == AuthorBank.Synthetic && o.Variant == "synth" && o.Char == "a"), "provenance, variant, char");
        var again = Synth03.Synthesize(Items(), 2, 3);
        True(output.Zip(again).All(p => S53aSameInk(p.First.Strokes, p.Second.Strokes) && p.First.Box.SequenceEqual(p.Second.Box)), "synthesize is repeatable");
        True(S53aSameInk(items[0].Strokes, S53aSquare), "sources untouched");
        // test_bank_synthetic_in_memory_only
        string bankPath = AuthorBank.BankPath() ?? throw new InvalidOperationException("author bank missing");
        byte[] raw = File.ReadAllBytes(bankPath);
        var plain = AuthorBank.Shared(synthetic: 0) ?? throw new InvalidOperationException("author bank missing");
        var aug = AuthorBank.Shared(synthetic: 1) ?? throw new InvalidOperationException("author bank missing");
        True(aug.Count > plain.Count, "synthetic samples added");
        Eq(aug.Count - plain.Count, aug.Items.Count(i => i.Provenance == AuthorBank.Synthetic), "the added ones are synthetic");
        True(aug.Vertical.Count == plain.Vertical.Count && aug.Vertical.All(kv => plain.Vertical.TryGetValue(kv.Key, out var v) && v.SequenceEqual(kv.Value)),
            "twin placement from real writing only");
        True(File.ReadAllBytes(bankPath).AsSpan().SequenceEqual(raw), "template file never changed");
        Eq(2, aug.MaxPerChar, "max per char with synthetic samples");
        Eq(0, plain.MaxPerChar, "no max per char without (Python None)");
    }

    /// <summary>T291 (test_glyphsense_gs02 placement twins + page ink, test_glyphsense_gs07): case by position,
    /// learning characters from a confirmed line, the shortlist size, the Chinese word list, HandFont page ink.</summary>
    private static void T291AuthorBankAndConfirmed()
    {
        var bank = AuthorBank.Shared(synthetic: 0) ?? throw new InvalidOperationException("author bank missing");
        double? Distance((double, double) placement, string ch) => (double?)S53aCallOn(bank, "PlacementDistance", placement, ch);
        GlyphCandidate C(string t, double s) => new(t, s, "x");
        // test_case_decided_by_position
        var ranked = new List<GlyphCandidate> { C("O", .9), C("Q", .85), C("o", .84) };
        True(Distance((.42, .73), "o") < Distance((.42, .73), "O"), "o sits lower than O");
        var output = bank.OrderTwinsByPlacement(ranked, (.42, .73));
        Eq("o,Q,O", string.Join(",", output.Select(x => x.Text)), "o moves up");
        Eq(1, output.Count(x => x.Source == AuthorBank.PlacementSourceLabel) / 2, "one twin group reordered");
        Eq(.9, output[0].Score, "slot score kept");
        Eq("O,Q,o", string.Join(",", bank.OrderTwinsByPlacement(ranked, (.18, .74)).Select(x => x.Text)), "tall: O stays");
        // test_no_evidence_no_change
        ranked = [C("O", .9), C("o", .84)];
        True(bank.OrderTwinsByPlacement(ranked, (.30, .735), .5).SequenceEqual(ranked), "half-way: unchanged");
        ranked = [C("一", .9), C("−", .89)];
        True(bank.OrderTwinsByPlacement(ranked, (.4, .45)).SequenceEqual(ranked), "Hanzi/math twins untouched");
        // (order_twins_by_placement(ranked, None): Leaf's port takes a placement; the caller skips it without one.)

        // test_confirmed_line_is_cut_into_its_characters / test_impossible_text_is_refused (the v087 real line)
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Path.Combine(_repo, "tests", "data", "line_real_v087_candidates.json")));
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
        var an = new LineGs02.Analysis(groups, spans, data.GetProperty("line_h").GetDouble());
        var line = new LineGs02(null, LineGs02.LoadLexicon());
        var cuts = line.Align(an, "水牛過河玩水 banan.jpg") ?? throw new InvalidOperationException("no alignment");
        Eq("水牛過河玩水banan.jpg", string.Concat(cuts.Select(c => c.Ch)), "aligned characters");
        Eq(0, cuts[0].Cut.I, "starts at the first group");
        Eq(groups.Count, cuts[^1].Cut.J, "ends at the last group");
        for (int k = 0; k + 1 < cuts.Count; k++) Eq(cuts[k].Cut.J, cuts[k + 1].Cut.I, $"cut {k} touches the next");
        True(line.Align(an, new string('水', 200)) is null, "too many characters: refused");
        True(line.Align(an, "   ") is null, "spaces only: refused");

        // test_item_is_a_square_template
        P[][] Ink(double dx = 0) => [[(.1 + dx, .2), (.2 + dx, .2)], [(.15 + dx, .1), (.15 + dx, .5)]];
        double size = (double)typeof(ConfirmedStore).GetField("Size", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        int perChar = (int)typeof(ConfirmedStore).GetField("PerChar", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        var it = ConfirmedStore.ItemFromInk("十", Ink(), (760, 245)) ?? throw new InvalidOperationException("no item");
        Eq(AuthorBank.Confirmed, it.Item.Provenance, "confirmed provenance");
        Near(size, Math.Max(it.Item.Box[2] - it.Item.Box[0], it.Item.Box[3] - it.Item.Box[1]), 4, "square template size");
        True(ConfirmedStore.ItemFromInk("a", Ink(), (760, 245)) is null, "Hanzi only");
        // test_add_load_cap_clear (Leaf's port has no clear(): the board clears the whole memory folder)
        string root = NewDir("s53a-confirmed");
        ConfirmedStore.Forget();
        var empty = ConfirmedStore.Load(root);
        True(empty.Key is null && empty.Items.Count == 0, "no file: nothing");
        for (int k = 0; k < 5; k++) ConfirmedStore.Add([ConfirmedStore.ItemFromInk("十", Ink(k * .01), (760, 245))], root);
        ConfirmedStore.Add([ConfirmedStore.ItemFromInk("土", Ink(), (760, 245))], root);
        var loaded = ConfirmedStore.Load(root).Items;
        Eq(perChar, loaded.Count(e => e.Item.Char == "十"), "kept per character");
        Eq("十土", string.Concat(loaded.Select(e => e.Item.Char).Distinct()), "characters in order");
        True(JsonNode.Parse(File.ReadAllText(Path.Combine(root, ConfirmedStore.FileName)))!["uploaded"]!.GetValue<bool>() == false, "never uploaded");
        // test_bank_always_compares_confirmed_glyphs
        var odd = ConfirmedStore.ItemFromInk("㐀", Ink(), (760, 245))!;
        var shared = AuthorBank.Shared(synthetic: 0, confirmed: ("s53a-test", [odd.Item])) ?? throw new InvalidOperationException("author bank missing");
        Eq(1, ((int[])typeof(AuthorBank).GetField("_always", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(shared)!).Length, "always compared");
        True(shared.CategoryOf.ContainsKey("㐀"), "the confirmed character is an output");
        True(!bank.CategoryOf.ContainsKey("㐀"), "not in the plain bank");
        // test_single_characters_keep_more_templates_than_word_mode
        T AbConst<T>(string name) => (T)typeof(AuthorBank).GetField(name, BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        Eq(AbConst<int>("SingleShortlistK"), AuthorBank.Shared()!.ShortlistOverride, "single characters: the larger shortlist");
        True(bank.ShortlistOverride is null, "no synthetic samples: no override");
        Eq(30, AbConst<int>("ShortlistK"), "SHORTLIST_K");
        // test_common_words
        var lex = LineGs02.LoadLexicon();
        foreach (string w in new[] { "晚餐", "綠色", "吃飯", "讀書", "努力", "green" }) True(lex.Match(w), "word list has " + w);
        int words = ((HashSet<string>)typeof(LineGs02.Lexicon).GetField("_words", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(lex)!).Count;
        True(words > 2000, "word list size " + words);

        // test_page_ink_geometry (gs02; HandFont.Create is Leaf's page_ink). Python HandFont() had no imitated glyphs;
        // Leaf always adds them, so the test points the imitated file at nothing to get the same font.
        string? oldImitated = Environment.GetEnvironmentVariable("LEAF_HANDFONT_IMITATED_PATH");
        Environment.SetEnvironmentVariable("LEAF_HANDFONT_IMITATED_PATH", Path.Combine(NewDir("s53a-no-imitated"), "none.json"));
        HandFont.Forget();
        try
        {
        var ink = HandFont.Create("學生 apple", 14, 850, 1100);
        Eq("", ink.Missing, "nothing missing");
        True(ink.Strokes.Count > 0, "ink drawn");
        foreach (var part in ink.Strokes)
        {
            True(part.W > 0 && part.W < .5 && part.H > 0 && part.H < .2, "part size");
            True(part.Points.All(q => q.X >= -1e-9 && q.X <= 1 + 1e-9 && q.Y >= -1e-9 && q.Y <= 1 + 1e-9), "points inside the part");
        }
        double lefts = ink.Strokes.Min(p => p.X - p.W / 2), rights = ink.Strokes.Max(p => p.X + p.W / 2);
        Near(.5, (lefts + rights) / 2, 2, "centred");
        double tops = ink.Strokes.Min(p => p.Y - p.H / 2), bottoms = ink.Strokes.Max(p => p.Y + p.H / 2);
        True(bottoms - tops < 40 / 842.0, "about two lines of 14 pt");
        Eq("寫", HandFont.Create("我寫", 14, 850, 1100).Missing, "missing character reported");
        }
        finally
        {
            Environment.SetEnvironmentVariable("LEAF_HANDFONT_IMITATED_PATH", oldImitated);
            HandFont.Forget();
        }
    }
}
