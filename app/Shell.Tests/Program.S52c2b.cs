using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Dsp.Handwriting;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Groups = DuplexScanPDF.Collection.InkGroups;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    // Exact synthetic inputs from the Rev1/2/4/5/6/7 Tk smart ink tests.
    private static void T265SmartInkGeometry()
    {
        static List<(double X, double Y)> Polygon((double X, double Y)[] vertices, int steps)
        {
            var points = new List<(double, double)>();
            for (int edge = 0; edge < vertices.Length; edge++)
            {
                var a = vertices[edge]; var b = vertices[(edge + 1) % vertices.Length];
                for (int i = 0; i < steps; i++)
                {
                    double t = (double)i / steps;
                    points.Add((a.X * (1 - t) + b.X * t, a.Y * (1 - t) + b.Y * t));
                }
            }
            points.Add(vertices[0]);
            return points;
        }

        var triangle = Polygon([(.15, .55), (.35, .19), (.6, .55)], 18);
        var diamond = Polygon([(.35, .15), (.55, .4), (.35, .65), (.15, .4)], 18);
        Eq("triangle", SmartInk.RecognizeHold(triangle, 1000, 1000)?.Shape, "Rev4 triangle");
        Eq("diamond", SmartInk.RecognizeHold(diamond, 1000, 1000)?.Shape, "Rev4 diamond");
        Eq("triangle", SmartInk.RecognizeHold(Polygon([(.15,.55),(.35,.19),(.6,.55)], 20), 1000, 1000)?.Shape,
            "Rev6 triangle with 20 steps");
        Eq("diamond", SmartInk.RecognizeHold(Polygon([(.35,.15),(.55,.4),(.35,.65),(.15,.4)], 20), 1000, 1000)?.Shape,
            "Rev6 diamond with 20 steps");
        var rectangle = new List<(double, double)>();
        for (int k = 0; k <= 20; k++) rectangle.Add((.2 + k * .02, .2));
        for (int k = 1; k <= 20; k++) rectangle.Add((.6, .2 + k * .015));
        for (int k = 1; k <= 20; k++) rectangle.Add((.6 - k * .02, .5));
        for (int k = 1; k <= 20; k++) rectangle.Add((.2, .5 - k * .015));
        var ellipse = Enumerable.Range(0, 73).Select(k => (.5 + .2 * Math.Cos(k * 2 * Math.PI / 72),
            .5 + .17 * Math.Sin(k * 2 * Math.PI / 72))).ToList();
        Eq("rect", SmartInk.RecognizeHold(rectangle, 1000, 1000)?.Shape, "closed rectangle");
        Eq("ellipse", SmartInk.RecognizeHold(ellipse, 1000, 1000)?.Shape, "closed ellipse");
        True(SmartInk.RecognizeHold(diamond.Take(diamond.Count - 25).ToList(), 1000, 1000) is null, "open diamond is not forced");
        var open = new List<(double, double)> { (.10,.15),(.11,.25),(.12,.31),(.31,.32),(.37,.45),(.35,.55) };
        True(SmartInk.RecognizeHold(open, 1000, 1000) is null, "open character is not a shape");
        var textLike = new List<(double, double)> { (.08,.11),(.09,.18),(.12,.24),(.20,.25),(.23,.21),(.26,.30),(.23,.38) };
        True(SmartInk.RecognizeHold(textLike, 1000, 1200) is null, "text-like stroke is not a shape");
        var line = Enumerable.Range(0, 80).Select(i => (.10 + i * .008, .2 + i * .003 + Math.Sin(i * .3) * .0008)).ToList();
        Eq("line", SmartInk.RecognizeHold(line, 1000, 1000)?.Shape, "held line");
        True(SmartInk.RecognizeHold([(.1,.1),(.105,.11),(.11,.11)], 800, 1100) is null, "short mark ignored");
        var bounds = (.1, .2, .6, .7);
        Eq(4, SmartInk.PreviewGeometry("triangle", bounds).Count, "triangle preview points");
        Eq(5, SmartInk.PreviewGeometry("diamond", bounds).Count, "diamond preview points");
        Eq(5, SmartInk.PreviewGeometry("arrow", bounds).Count, "arrow preview points");
        Eq(0, SmartInk.PreviewGeometry("rect", bounds).Count, "rectangle has no special preview points");

        var start = (.1, .2);
        var first = SmartInk.AdjustHeldLine(start, (.65, .23), 1000, 1000, true);
        Eq("horizontal", first.Axis, "axis engages");
        Eq(start.Item2, first.End.Y, "horizontal y restored");
        var sticky = SmartInk.AdjustHeldLine(start, (.65, .276), 1000, 1000, true, first.Axis);
        Eq("horizontal", sticky.Axis, "axis hysteresis holds");
        var detached = SmartInk.AdjustHeldLine(start, (.65, .38), 1000, 1000, true, sticky.Axis);
        True(detached.Axis is null && Math.Abs(detached.End.Y - .38) < 1e-9, "axis releases");
        var vertical = SmartInk.AdjustHeldLine((.2,.2), (.23,.7), 1000, 1000, true);
        Eq("vertical", vertical.Axis, "vertical snap");
        Eq(.2, vertical.End.X, "vertical x restored");
        True(SmartInk.AdjustHeldLine((.2,.2), (.4,.5), 1000, 1000, true).Axis is null, "oblique line remains free");
        Eq("vertical", SmartInk.AdjustHeldLine((.2,.2), (.4,.5), 1000, 1000, false, shift: true).Axis, "Shift forces axis");
        Eq("horizontal", SmartInk.AdjustHeldLine((.15,.2), (.35,.21), 1000, 2000, true).Axis, "page pixels set angle");
        True(SmartInk.AdjustHeldLine((.15,.2), (.35,.225), 1000, 2000, true).Axis is null, "larger page pixel angle stays free");
        var clamped = SmartInk.AdjustHeldLine((.9,.9), (1.22,-.1), 1000, 1000, false);
        True(clamped.End.X is >= 0 and <= 1 && clamped.End.Y is >= 0 and <= 1, "cursor clamped to page");
        var angled = SmartInk.AdjustHeldLine((.2,.2), (.7,.55), 900, 1200, true);
        True(angled.Axis is null, "Rev5 free-angle line");
        var far = SmartInk.AdjustHeldLine((.2,.2), (.85,.70), 900, 1200, true);
        var near = SmartInk.AdjustHeldLine((.2,.2), (.33,.29), 900, 1200, true);
        True(far.Axis is null && Math.Sqrt(Math.Pow(near.End.X-.2,2)+Math.Pow(near.End.Y-.2,2)) <
            Math.Sqrt(Math.Pow(far.End.X-.2,2)+Math.Pow(far.End.Y-.2,2)), "line rotates and shortens");
        True(SmartInk.AdjustHeldLine((.2,.2), (.05,.10), 900, 1200, true).End.X < .2, "reverse direction kept");

        var referenceStart = (.20, .25); var referenceEnd = (.55, .48);
        AdjustedLine Snap((double, double) end, string? previous = null, bool shift = false, bool enabled = true) =>
            SmartInk.AdjustHeldLine(referenceStart, end, 1000, 1000, true, previous, shift, referenceEnd, enabled);
        var exact = Snap((.555,.487));
        Eq("reference_endpoint", exact.Axis, "reference endpoint snaps");
        Eq(referenceEnd, exact.End, "reference endpoint restored exactly");
        Eq("reference_endpoint", Snap((.566,.494), "reference_endpoint").Axis, "endpoint hysteresis holds");
        True(Snap((.61,.52), "reference_endpoint").Axis != "reference_endpoint", "endpoint hysteresis releases");
        var longer = Snap((.78,.65)); var shorter = Snap((.38,.36));
        Eq("reference", longer.Axis, "reference direction magnet for long line");
        Eq("reference", shorter.Axis, "reference direction magnet for short line");
        foreach (var x in new[] { longer, shorter })
        {
            double cross = (referenceEnd.Item1-referenceStart.Item1)*(x.End.Y-referenceStart.Item2) -
                (referenceEnd.Item2-referenceStart.Item2)*(x.End.X-referenceStart.Item1);
            True(Math.Abs(cross * 1_000_000) <= .00001, "reference collinearity");
        }
        double Distance((double X, double Y) p) => Math.Sqrt(Math.Pow(p.X-referenceStart.Item1,2)+Math.Pow(p.Y-referenceStart.Item2,2));
        True(Distance(longer.End) > Distance(referenceEnd) && Distance(shorter.End) < Distance(referenceEnd), "reference length remains adjustable");
        True(Snap((.75,.16), "reference").Axis is not ("reference" or "reference_endpoint"), "reference direction escapes");
        var backward = Snap((.07,.16));
        True(backward.Axis is not ("reference" or "reference_endpoint") && backward.End.X < referenceStart.Item1, "reverse direction escapes");
        var disabled = Snap(referenceEnd, enabled: false);
        True(disabled.Axis is null && disabled.End == referenceEnd, "disabled reference unchanged");
        var shifted = Snap(referenceEnd, shift: true);
        True(shifted.Axis is "horizontal" or "vertical" && shifted.End != referenceEnd, "Shift has priority over reference");
        Eq("horizontal", Snap((.8,.254)).Axis, "ordinary axis still available");
        var outside = Snap((3,3));
        True(outside.End.X is >= 0 and <= 1 && outside.End.Y is >= 0 and <= 1, "reference cursor clamped");
    }

    private static void T266SmartInkGroups()
    {
        static StrokeEnvelope Env(string uid = "A", (double,double,double,double)? box = null,
            long start = 0, long finish = 100, string brush = "pen") =>
            new(uid, box ?? (.15,.20,.20,.27), start, finish, brush, "");
        var a = Env(box: (.20,.3,.22,.37), start: 200, finish: 310);
        var b = Env(box: (.235,.30,.275,.375), start: 560, finish: 630);
        True(Groups.ShouldJoin(a, b, Groups.ReferencePageSize(850, 1100)), "near Chinese strokes join");
        Eq(Groups.ShouldJoin(a,b,Groups.ReferencePageSize(850,1100)),
            Groups.ShouldJoin(a,b,Groups.ReferencePageSize(3400,4400)), "grouping is DPI invariant");
        Eq(Groups.ReferencePageSize(850,1100), Groups.ReferencePageSize(3400,4400), "reference page size is DPI invariant");
        Eq((850.0,1100.0), Groups.ReferencePageSize(0,0), "invalid page size fallback");
        a = Env(start: 100, finish: 250);
        True(!Groups.ShouldJoin(a, Env(box: (.75,.8,.82,.87), start: 400, finish: 600), (850,1100)), "distant strokes stay separate");
        True(!Groups.ShouldJoin(a, Env(start: 3000, finish: 3100), (850,1100)), "late strokes stay separate");
        True(!Groups.ShouldJoin(a, Env(uid: "B", start: 300), (850,1100)), "different pages stay separate");
        True(!Groups.ShouldJoin(a, Env(brush: "highlighter", start: 300), (850,1100)), "different brushes stay separate");
        True(!Groups.ShouldJoin(Env(box: (.01,.1,.70,.15), finish: 200), Env(start: 250), (850,1100)), "large diagram is not swallowed");
        Eq((.25,.35000000000000003,.35,.45), Groups.GroupBox([Env(box: (.25,.35000000000000003,.35,.45))])!.Value,
            "group box preserves old geometry");
        var source = new[] { 1, 2, 3, 4 };
        var split = Groups.Split(source, 2)!.Value;
        Eq("1,2", string.Join(',', split.First), "split first half");
        Eq("3,4", string.Join(',', split.Second), "split second half");
        Eq("1,2,3,4", string.Join(',', source), "split does not change source");
        True(Groups.Split(source,0) is null && Groups.Split(source,4) is null, "invalid split rejected");
        PageObject Obj(string id, string page, string group, string kind = "ink", string brush = "pen") =>
            new(id, page, kind, Brush: brush, InkGroupId: group,
                Points: [new ObjectPoint(0,0), new ObjectPoint(1,1)]);
        var p1a = Obj("a", "p1", "a"); var p1b = Obj("b", "p1", "b");
        var p1c = Obj("c", "p1", "a"); var p2a = Obj("d", "p2", "a");
        var text = Obj("t", "p1", "a", kind: "text");
        var groups = Groups.PageGroups([p1a,p1b,p1c,p2a,text], "p1");
        Eq("a,c|b", string.Join('|', groups.Select(g => string.Join(',', g.Select(o => o.Id)))), "page groups preserve first-stroke order and continuity");
        Eq(2, Groups.PageGroups([p1a,p2a], null).Count, "same id on different pages remains separate");
        Eq(2, Groups.PageGroups([Obj("u1","p",""), Obj("u2","p","")], "p").Count, "old ungrouped strokes do not merge");
        var pen = Obj("pen", "p", "a"); var marker = Obj("marker", "p", "a", brush: "highlighter");
        var shape = Obj("shape", "p", "a", kind: "shape");
        Eq("pen", string.Join(',', Groups.PageGroups([marker,pen,shape], "p").Single().Select(o => o.Id)), "shape and highlighter ignored");
        PageObject[] grouped = [Obj("g1","p","z"),Obj("g2","p","z"),Obj("g3","p","z"),Obj("g4","p","z")];
        var proposal = Groups.Split(grouped, 2)!.Value;
        Eq("g1,g2", string.Join(',', proposal.First.Select(o => o.Id)), "group split left proposal");
        Eq("g3,g4", string.Join(',', proposal.Second.Select(o => o.Id)), "group split right proposal");
        True(grouped.All(o => o.InkGroupId == "z"), "group split leaves source ids unchanged");
        True(Groups.Split(grouped,0) is null && Groups.Split(grouped,4) is null, "invalid group split rejected");
        var old = Obj("old", "A", "", brush: "pen") with { X = .3, Y = .4, W = .1, H = .1 };
        Eq("", old.InkGroupId, "old ink has empty group id");
        Eq(0L, Groups.Envelope(old).StartedMs, "old ink has zero start time");
        Eq((.25,.35000000000000003,.35,.45), Groups.GroupBox([Groups.Envelope(old)])!.Value, "old ink box");
        Eq("line", Groups.Preview([old])[0].Op, "old ink preview draws a line");
    }

    private static void T267FormulaReview()
    {
        Eq(("1", "\\mathcal{P}"), FormulaOps.EditParts(@"\frac{1}{\mathcal{P}}"), "nested TeX group");
        Eq(("x+1", "y^{2}"), FormulaOps.EditParts(@"\dfrac{x+1}{y^{2}}"), "dfrac group");
        Eq(("3", "4"), FormulaOps.EditParts("3 / 4"), "plain fraction");
        True(FormulaOps.EditParts(@"\frac{1}{2} + x") is null, "fraction plus term is not parsed as one fraction");
        True(FormulaOps.EditParts(@"\frac{1}{2") is null, "incomplete TeX fraction rejected");
        Eq(@"\frac{1}{2}", FormulaOps.BuildFraction("1", "2").Value, "user correction builds fraction");
        True(FormulaOps.BuildFraction("1", "").Error is not null, "missing denominator rejected");
        True(FormulaOps.BuildFraction("1", @"\input{x}").Error is not null, "unsafe input rejected");
        Eq("", FormulaOps.Review("1", true).Value, "incomplete fraction proposal refused");
        Eq(@"\frac{1}{\mathcal{P}}", FormulaOps.Review(@"\frac{1}{\mathcal{P}}", true).Value, "nested proposal retained");
        Eq("1/2", FormulaOps.Review("1/2", true).Value, "slash proposal retained");
        Eq("x+1=0", FormulaOps.Review("x+1=0").Value, "safe equation retained");
        Eq("", FormulaOps.Review("<script>").Value, "unsafe markup refused");
    }

    private static void T268GlyphRollbackRankings()
    {
        var psi = new ProcessStartInfo(Python())
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-B");
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("import PIL; print(PIL.__version__.split('.')[0])");
        using var pillow = Process.Start(psi) ?? throw new InvalidOperationException("Pillow version probe did not start");
        string majorText = pillow.StandardOutput.ReadToEnd().Trim();
        string errorText = pillow.StandardError.ReadToEnd();
        True(pillow.WaitForExit(10000) && pillow.ExitCode == 0 && int.TryParse(majorText, out _),
            "Pillow version probe: " + errorText);
        int major = int.Parse(majorText);
        string frozen = major >= 13 ? "v799_frozen_rankings_pillow13.json" : "v799_frozen_rankings.json";
        string fixture = Path.Combine(_repo, "tests", "fixtures", frozen);
        var cases = JsonNode.Parse(File.ReadAllText(fixture))!["cases"]!.AsArray();
        True(cases.Count > 0, "frozen V7.9.9 ranking cases exist");
        var engines = new Dictionary<string, GlyphRecognizer>
        {
            ["v798"] = new(null, "v798", null, null),
            ["v799"] = new(null, "v799", null, null),
        };
        foreach (var item in cases)
        {
            var c = item!;
            var paths = c["strokes"]!.AsArray().Select(stroke =>
                (IReadOnlyList<(double X, double Y)>)stroke!.AsArray().Select(point =>
                    (point![0]!.GetValue<double>(), point[1]!.GetValue<double>())).ToArray()).ToArray();
            (int W, int H)? canvas = c["canvas_size"] is JsonArray size
                ? ((int)size[0]!, (int)size[1]!) : null;
            string mode = (string)c["mode"]!;
            foreach (var (engine, recognizer) in engines)
            {
                var result = recognizer.Recognize(paths, mode, 5, false, canvas, null);
                var expected = c[engine]!.AsArray();
                Eq(expected.Count, result.Count, $"{c["id"]} {engine} candidate count");
                for (int i = 0; i < expected.Count; i++)
                {
                    Eq((string)expected[i]![0]!, result[i].Text, $"{c["id"]} {engine} rank {i} label");
                    double want = expected[i]![1]!.GetValue<double>();
                    True(Math.Abs(want - result[i].Score) <= 5e-10,
                        $"{c["id"]} {engine} rank {i} score: expected {want:R}, got {result[i].Score:R}");
                }
            }
        }
    }

    // GS-0.4 uses the same bundled files and the same C# bank loader as the board.
    private static void T269ImitatedBank()
    {
        string folder = Path.Combine(_repo, "glyphsense_data");
        string path = Path.Combine(folder, "imitated_glyphs_gs04.json");
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = doc.RootElement;
        Eq("duplexscanpdf.glyphsense.imitated.gs04", root.GetProperty("schema").GetString(), "imitated schema");
        True(root.GetProperty("font_license").GetString()!.Contains("Open Font License", StringComparison.Ordinal), "font license");
        var imitated = AuthorBank.LoadImitated();
        True(imitated.Count > 10000, "imitated item count");
        True(imitated.All(it => it.Provenance == AuthorBank.Imitated), "imitated provenance");
        var written = AuthorBank.Shared(synthetic: 0) ?? throw new InvalidOperationException("author bank missing");
        var writtenChars = written.Items.Select(it => it.Char).ToHashSet(StringComparer.Ordinal);
        True(!imitated.Any(it => writtenChars.Contains(it.Char)), "written characters take priority");
        var imitatedChars = imitated.Select(it => it.Char).ToHashSet(StringComparer.Ordinal);
        True(new[] { "牛", "河", "玩" }.All(imitatedChars.Contains), "required imitated characters");
        True(imitated.Select(it => it.Variant).ToHashSet(StringComparer.Ordinal).SetEquals(["standard", "natural", "fast"]), "three imitated styles");

        string bad = Path.Combine(NewDir("t269-bad-imitated"), "bad.json");
        File.WriteAllText(bad, "{\"schema\":\"something else\",\"items\":[]}");
        Eq(0, AuthorBank.LoadImitated(bad).Count, "wrong schema ignored");
        Eq(0, AuthorBank.LoadImitated(Path.Combine(Path.GetDirectoryName(bad)!, "missing.json")).Count, "missing file ignored");

        var some = AuthorBank.Shared(synthetic: 0, imitated: ["牛", "河", "學"])!;
        True(!written.CategoryOf.ContainsKey("牛"), "unrequested imitation absent");
        True(some.CategoryOf.ContainsKey("牛") && some.CategoryOf.ContainsKey("河"), "requested imitation present");
        True(some.Items.Where(it => it.Provenance == AuthorBank.Imitated).Select(it => it.Char)
            .ToHashSet(StringComparer.Ordinal).SetEquals(["牛", "河"]), "written character not imitated");
        True(some.Vertical.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(written.Vertical.Keys), "vertical metrics unchanged");
        var river = imitated.First(it => it.Char == "河" && it.Variant == "standard");
        var result = new GlyphRecognizer(null, "gs01", null, AuthorBank.Shared(imitated: ["河"]))
            .Recognize(river.Strokes, "auto", 5, false, (400, 400), null);
        True(result.Take(3).Any(c => c.Text == "河"), "imitated river in first three candidates");
    }

    private static void T270V799Topology()
    {
        Eq("zh-TW", GlyphRanking.Category("好"), "Hanzi branch");
        Eq("uppercase", GlyphRanking.Category("A"), "upper branch");
        Eq("lowercase", GlyphRanking.Category("a"), "lower branch");
        Eq("digits", GlyphRanking.Category("7"), "digit branch");
        Eq("math", GlyphRanking.Category("="), "math branch");
        var glyphs = GlyphTemplates.Get.GlyphOf;
        var h = GlyphRanking.TopologySignature(Glyph.Raster(glyphs["H"]));
        var reversed = glyphs["H"].Reverse().ToArray();
        True(h.SequenceEqual(GlyphRanking.TopologySignature(Glyph.Raster(reversed))), "stroke order invariant topology");
        var a = GlyphRanking.TopologySignature(Glyph.Raster(glyphs["A"]));
        True(GlyphRanking.Agreement(a, a) > GlyphRanking.Agreement(a,
            GlyphRanking.TopologySignature(Glyph.Raster(glyphs["B"]))), "same topology closer than B");
        var initial = new List<GlyphCandidate> { new("A", .74, "geometry"), new("大", .73, "geometry") };
        var fused = GlyphRanking.Fuse799(initial, Glyph.Raster(glyphs["A"]), "auto");
        foreach (var c in fused)
            True(Math.Abs(c.Score - initial.Single(v => v.Text == c.Text).Score) <= .026001, "V799 bounded delta " + c.Text);
        var personal = new GlyphCandidate("A", .91, GlyphRanking.Personal);
        Eq(personal, GlyphRanking.Fuse799([personal], Glyph.Raster(glyphs["A"]), "auto")[0], "personal score untouched");
        var legacy = new GlyphRecognizer(null, "v798", null, null).Recognize(glyphs["A"], "auto", 5, false, null, null);
        True(legacy.Count > 0, "v798 fallback ranks candidates");
        var rec = new GlyphRecognizer(null, "v799", null, null);
        foreach (var (mode, label) in new[] { ("zh-TW", "好"), ("digits", "2"), ("uppercase", "H"), ("lowercase", "a") })
            Eq(label, rec.Recognize(glyphs[label], mode, 5, false, null, null)[0].Text, "explicit mode " + mode);
        foreach (string label in new[] { "A", "2", "H", "好", "文" })
            Eq(label, rec.Recognize(glyphs[label], "auto", 3, false, null, null)[0].Text, "known strokes " + label);
    }

    // The developer-authored styles remain in the Leaf repository. Generate the exact Tk inputs locally.
    private static Dictionary<string, (double X, double Y)[][]> S52c2bSynthetic(params string[] labels)
    {
        var psi = new ProcessStartInfo(Python()) { WorkingDirectory = _repo, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        psi.ArgumentList.Add("-B"); psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("import json,sys; sys.path.insert(0,'tests'); from synthetic_handstyles_v7910 import STYLES,render; " +
            "labels=json.loads(sys.argv[1]); print(json.dumps({x:render(STYLES[x]['dev'][0],ord(x)) for x in labels}))");
        psi.ArgumentList.Add(JsonSerializer.Serialize(labels));
        psi.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        psi.Environment["PYTHONPATH"] = @"C:\Users\USER\AppData\Roaming\Python\Python312\site-packages";
        string sandbox = NewDir("t271-synthetic-env");
        foreach (string name in new[] { "APPDATA", "LOCALAPPDATA", "TEMP", "TMP" }) psi.Environment[name] = sandbox;
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("synthetic input process did not start");
        string output = proc.StandardOutput.ReadToEnd(), error = proc.StandardError.ReadToEnd();
        True(proc.WaitForExit(30000) && proc.ExitCode == 0, "synthetic inputs: " + error);
        using var doc = JsonDocument.Parse(output);
        return doc.RootElement.EnumerateObject().ToDictionary(p => p.Name,
            p => p.Value.EnumerateArray().Select(s => s.EnumerateArray()
                .Select(q => (q[0].GetDouble(), q[1].GetDouble())).ToArray()).ToArray(), StringComparer.Ordinal);
    }

    private static void T271StructureFeatures()
    {
        var g = GlyphTemplates.Get.GlyphOf;
        foreach (string label in new[] { "B", "H", "字", "5" })
        {
            var ink = g[label];
            var flip = ink.Reverse().Select(s => s.Reverse().ToArray()).ToArray();
            var a = Structure7910.Extract(ink); var b = Structure7910.Extract(flip);
            True(Structure7910.FeatureDistance(a, b) < 1e-6, "structure order and direction " + label);
            Eq(a.Values["holes"], b.Values["holes"], "holes invariant " + label);
            Eq(a.Values["free_ends"], b.Values["free_ends"], "free ends invariant " + label);
        }
        var h = g["H"];
        var dense = h.Select(s => s.Zip(s.Skip(1), (a, b) => Enumerable.Range(0, 250)
            .Select(i => (a.X + (b.X-a.X)*i/250, a.Y + (b.Y-a.Y)*i/250)))
            .SelectMany(x => x).Append(s[^1]).ToArray()).ToArray();
        True(Structure7910.FeatureDistance(Structure7910.Extract(h), Structure7910.Extract(dense)) < .06,
            "sampling density tolerated");
        (double X, double Y)[][] whole = [[(.12,.10),(.88,.10),(.40,.94)],[(.28,.52),(.72,.52)]];
        (double X, double Y)[][] broken = [[(.12,.10),(.88,.10),(.40,.94)],[(.28,.52),(.49,.52)],[(.51,.52),(.72,.52)]];
        Eq(1.0, Structure7910.Extract(whole).Values["bar_mid"], "whole bar");
        Eq(1.0, Structure7910.Extract(broken).Values["bar_mid"], "broken bar");
        True(Structure7910.PairMargin(Structure7910.Extract(h), "H", "Q") is null, "unmodelled pair");
        try { Structure7910.Extract([]); throw new InvalidOperationException("empty structure accepted"); }
        catch (ArgumentException) { }
    }

    private static void T272FusionAndCalibration()
    {
        var g = GlyphTemplates.Get.GlyphOf;
        var personal = new GlyphCandidate("A", .91, GlyphRanking.Personal);
        var candidates = new List<GlyphCandidate> { personal, new("大", .80, "template") };
        var out1 = Fusion7910.Fuse(candidates, g["A"], "auto", null, "evidence", []);
        True(out1.Contains(personal), "V7910 personal candidate untouched");
        var two = new List<GlyphCandidate> { new("H", .80, "t"), new("h", .81, "t") };
        True(Fusion7910.Fuse(two, g["H"], "auto", null, "evidence", [])
            .Select(c => c.Text).ToHashSet(StringComparer.Ordinal).SetEquals(["H", "h"]), "fusion adds no labels");
        var ranked = new[] { ("a",.90), ("o",.89), ("c",.88), ("e",.87), ("u",.86), ("0",.85), ("口",.845) }
            .Select(v => new GlyphCandidate(v.Item1, v.Item2, "t")).ToList();
        var recalled = Fusion7910.WithBranchRecall(ranked, 5);
        Eq("a", recalled[0].Text, "branch recall top one");
        True(recalled.Any(c => c.Text == "0") && recalled.Any(c => c.Text == "口"), "branch recall other scripts");
        Eq(5, recalled.Count, "branch recall limit");
        string sandbox = NewDir("t272-calibration");
        True(GlyphRecognizer.LoadCalibration(sandbox) is null, "absent calibration ignored");
        string folder = Path.Combine(sandbox, DataFolders.Name); Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "glyphsense_calibration_v7910.json");
        foreach (string bad in new[] {
            "{\"schema\":\"x\"}",
            "{\"schema\":\"duplexscanpdf.glyphsense.calibration.v7910\",\"validated_on_holdout\":false,\"groups\":{\"zh-TW\":{\"count\":99,\"scale\":1,\"offset\":0.01}}}",
            "{\"schema\":\"duplexscanpdf.glyphsense.calibration.v7910\",\"validated_on_holdout\":true,\"groups\":{\"zh-TW\":{\"count\":5,\"scale\":1,\"offset\":0.01}}}",
            "{\"schema\":\"duplexscanpdf.glyphsense.calibration.v7910\",\"validated_on_holdout\":true,\"groups\":{\"zh-TW\":{\"count\":50,\"scale\":1,\"offset\":0.5}}}",
        }) { File.WriteAllText(path, bad); True(GlyphRecognizer.LoadCalibration(sandbox) is null, "invalid calibration ignored"); }
        File.WriteAllText(path, "{\"schema\":\"duplexscanpdf.glyphsense.calibration.v7910\",\"validated_on_holdout\":true,\"groups\":{\"zh-TW\":{\"count\":50,\"scale\":1,\"offset\":0.01},\"uppercase\":{\"count\":40,\"scale\":1,\"offset\":0}}}");
        Eq((1.0,.01), GlyphRecognizer.LoadCalibration(sandbox)!["zh-TW"], "validated calibration accepted");
        // test_strict_policy_preserves_script_slots: same syn(label) inputs, canvas 400x400, limit 20, first five slots.
        // Leaf's recognizer always fuses with "evidence", so strict runs the same Fuse/WithBranchRecall steps on the V7.9.9 list.
        var ink = S52c2bSynthetic("B", "5", "A", "字");
        var v799 = new GlyphRecognizer(null, "v799", null, null);
        foreach (string label in new[] { "B", "5", "A", "字" })
        {
            var strokes = ink[label].Select(s => (IReadOnlyList<(double X, double Y)>)s).ToList();
            var a = v799.Recognize(strokes, "auto", 20, false, (400, 400), null);
            var b = Fusion7910.WithBranchRecall(
                Fusion7910.Fuse(a, Glyph.RestoreBoardAspect(strokes, (400, 400)), "auto", null, "strict", []), 20);
            Eq(string.Join(',', a.Take(5).Select(c => GlyphRanking.Category(c.Text))),
                string.Join(',', b.Take(5).Select(c => GlyphRanking.Category(c.Text))), "strict script slots " + label);
        }
    }

    private static Dictionary<string, (double X, double Y)[][]> S52c2bHoldout(params string[] labels)
    {
        var psi = new ProcessStartInfo(Python()) { WorkingDirectory = _repo, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        psi.ArgumentList.Add("-B"); psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("import json,sys; sys.path.insert(0,'tests'); from synthetic_handstyles_v7910 import STYLES,render; " +
            "labels=[chr(i) for i in json.loads(sys.argv[1])]; print(json.dumps({x:render(STYLES[x]['holdout'][0],ord(x)) for x in labels}))");
        psi.ArgumentList.Add(JsonSerializer.Serialize(labels.Select(x => char.ConvertToUtf32(x, 0)).ToArray()));
        psi.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        psi.Environment["PYTHONPATH"] = @"C:\Users\USER\AppData\Roaming\Python\Python312\site-packages";
        string sandbox = NewDir("t274-synthetic-env");
        foreach (string name in new[] { "APPDATA", "LOCALAPPDATA", "TEMP", "TMP" }) psi.Environment[name] = sandbox;
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("holdout input process did not start");
        string output = proc.StandardOutput.ReadToEnd(), error = proc.StandardError.ReadToEnd();
        True(proc.WaitForExit(30000) && proc.ExitCode == 0, "holdout inputs: " + error);
        using var doc = JsonDocument.Parse(output);
        return doc.RootElement.EnumerateObject().ToDictionary(p => p.Name,
            p => p.Value.EnumerateArray().Select(s => s.EnumerateArray()
                .Select(q => (q[0].GetDouble(), q[1].GetDouble())).ToArray()).ToArray(), StringComparer.Ordinal);
    }

    private static void T273StructurePairs()
    {
        var ink = S52c2bSynthetic("H", "h", "B", "日", "b", "S", "a", "m", "5", "3", "J", "O", "字");
        var f = ink.ToDictionary(p => p.Key, p => Structure7910.Extract(p.Value), StringComparer.Ordinal);
        True(f["H"].Values["right_stem_top"] < .25, "H right stem top");
        True(f["h"].Values["right_stem_top"] > .35, "h right stem top");
        True(f["B"].Values["right_bumps"] > f["日"].Values["right_bumps"] + .05, "B right bumps");
        True(f["b"].Values["left_stem"] > f["S"].Values["left_stem"], "b left stem");
        foreach (var (truth, other) in new[] { ("H","h"), ("h","H"), ("B","日"), ("a","m"), ("b","S"),
            ("5","S"), ("S","5"), ("3","J"), ("O","a"), ("字","手") })
            True(Structure7910.PairMargin(f[truth], truth, other) is > 0, "positive pair margin " + truth + other);
        True(Structure7910.PairMargin(f["H"], "H", "Q") is null, "unmodelled synthetic pair");
        var h = GlyphTemplates.Get.GlyphOf["H"];
        var dense = h.Select(path => path.Zip(path.Skip(1), (a, b) =>
        {
            int n = Math.Max(1, (int)(Math.Sqrt(Math.Pow(b.X - a.X, 2) + Math.Pow(b.Y - a.Y, 2)) / .004));
            return Enumerable.Range(1, n).Select(i => (a.X + (b.X - a.X) * i / n, a.Y + (b.Y - a.Y) * i / n));
        }).SelectMany(p => p).Prepend(path[0]).ToArray()).ToArray();
        True(Structure7910.FeatureDistance(Structure7910.Extract(h), Structure7910.Extract(dense)) < .06,
            "sampling density with Tk 0.004 step");
    }

    private static void T274HanziParts()
    {
        var dev = S52c2bSynthetic("字", "你", "好");
        var holdout = S52c2bHoldout("字", "你", "好");
        var zi = HanziParts7910.LayoutVector(dev["字"]);
        var ni = HanziParts7910.LayoutVector(dev["你"]);
        True(zi.Tb.Clarity >= .9 && zi.Lr.Clarity < .6, "top-bottom character layout");
        True(ni.Lr.Clarity >= .9, "left-right character layout");
        foreach (var (truth, rival) in new[] { ("字","手"), ("你","好"), ("好","你") })
        {
            var layout = HanziParts7910.LayoutVector(holdout[truth]);
            double? a = HanziParts7910.ComponentScore(truth, layout);
            double? b = HanziParts7910.ComponentScore(rival, layout);
            True(a is not null && b is not null && a > b, "component score " + truth + ">" + rival);
        }
    }

    private static void T275GlyphModesPrivacy()
    {
        var ink = S52c2bSynthetic("5", "字", "H");
        var rec = new GlyphRecognizer(null, "v7910", null, null);
        foreach (string mode in new[] { "digits", "uppercase", "lowercase" })
        {
            var output = rec.Recognize(ink["5"], mode, 5, false, (400, 400), null);
            True(output.Count > 0 && output.All(c => c.Text.Length == 1 && c.Text[0] < 128 && mode switch
                { "digits" => char.IsAsciiDigit(c.Text[0]), "uppercase" => char.IsAsciiLetterUpper(c.Text[0]),
                  _ => char.IsAsciiLetterLower(c.Text[0]) }), "explicit script mode " + mode);
        }
        var hanzi = rec.Recognize(ink["字"], "zh-TW", 5, false, (400, 400), null);
        True(hanzi.All(c => string.CompareOrdinal(c.Text, "㐀") >= 0 && string.CompareOrdinal(c.Text, "鿿") <= 0),
            "explicit Hanzi mode");
        string root = NewDir("t275-memory");
        var memory = new HandwritingMemoryStore(root);
        var withMemory = new GlyphRecognizer(memory, "v7910", null, null);
        withMemory.Recognize(ink["H"], "auto", 5, false, (400, 400), null);
        Eq(0, Directory.GetFiles(root).Length, "memory disabled call is read only");
        withMemory.Recognize(ink["H"], "auto", 5, true, (400, 400), null);
        Eq(0, Directory.GetFiles(root).Length, "recognizer never creates memory files");
    }

    private static void T276SyntheticRegression()
    {
        var psi = new ProcessStartInfo(Python()) { WorkingDirectory = _repo, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        psi.ArgumentList.Add("-B"); psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("import json,sys; sys.path.insert(0,'tests'); from synthetic_handstyles_v7910 import samples,PROTECTED; " +
            "print(json.dumps({'protected':PROTECTED,'items':[(label,index,seed,ink) for split,seeds in " +
            "(('dev',range(3)),('holdout',range(100,103))) for label,index,seed,ink in samples(split,seeds)]}))");
        psi.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        psi.Environment["PYTHONPATH"] = @"C:\Users\USER\AppData\Roaming\Python\Python312\site-packages";
        string sandbox = NewDir("t276-synthetic-env");
        foreach (string name in new[] { "APPDATA", "LOCALAPPDATA", "TEMP", "TMP" }) psi.Environment[name] = sandbox;
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("synthetic sample process did not start");
        string output = proc.StandardOutput.ReadToEnd(), error = proc.StandardError.ReadToEnd();
        True(proc.WaitForExit(30000) && proc.ExitCode == 0, "synthetic samples: " + error);
        using var doc = JsonDocument.Parse(output);
        var root = doc.RootElement;
        var protectedLabels = root.GetProperty("protected").EnumerateArray().Select(v => v.GetString()!)
            .ToHashSet(StringComparer.Ordinal);
        var old = new GlyphRecognizer(null, "v799", null, null);
        var newer = new GlyphRecognizer(null, "v7910", null, null);
        int lost = 0, won = 0, protectedLost = 0;
        foreach (var item in root.GetProperty("items").EnumerateArray())
        {
            string label = item[0].GetString()!;
            var ink = item[3].EnumerateArray().Select(s => (IReadOnlyList<(double X, double Y)>)s.EnumerateArray()
                .Select(p => (p[0].GetDouble(), p[1].GetDouble())).ToArray()).ToArray();
            bool a = old.Recognize(ink, "auto", 5, false, (400, 400), null)[0].Text == label;
            bool b = newer.Recognize(ink, "auto", 5, false, (400, 400), null)[0].Text == label;
            if (a && !b) { lost++; if (protectedLabels.Contains(label)) protectedLost++; }
            if (b && !a) won++;
        }
        True(won > lost * 5, $"synthetic wins {won} exceed five times losses {lost}");
        True(protectedLost <= 1, "protected synthetic losses " + protectedLost);
    }

    private static void T277MyCharacters()
    {
        string root = NewDir("t277-my-characters");
        Eq("", MyCharsStore.Load(root), "initial characters empty");
        Eq("水牛過河", MyCharsStore.Add("水牛過河 abc 牛", root), "new Hanzi only");
        Eq("玩", MyCharsStore.Add("河玩", root), "only newly added Hanzi");
        Eq("水牛過河玩", MyCharsStore.Load(root), "characters persist");
        using (var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, MyCharsStore.FileName))))
            True(!doc.RootElement.GetProperty("uploaded").GetBoolean(), "character list stays local");
        var memory = new HandwritingMemoryStore(root);
        Eq(0, memory.ClearGlyphs(), "no glyph rows to clear");
        Eq("", MyCharsStore.Load(root), "clearing removes character list");
        Eq(0, memory.ClearGlyphs(), "clearing twice succeeds");
    }

    private static void T278RealLine()
    {
        string path = Path.Combine(_repo, "tests", "data", "line_real_v087_candidates.json");
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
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
            var candidates = v.GetProperty("candidates").EnumerateArray()
                .Select(c => (c[0].GetString()!, c[1].GetDouble())).ToList();
            var second = v.GetProperty("second").EnumerateObject()
                .Select(c => (c.Name, c.Value.GetDouble())).ToList();
            return ((i, j), new LineGs02.Span { Start = i, End = j,
                Box = (box[0].GetDouble(), box[1].GetDouble(), box[2].GetDouble(), box[3].GetDouble()),
                Candidates = candidates, Second = second });
        }).ToList();
        var analysis = new LineGs02.Analysis(groups, spans, data.GetProperty("line_h").GetDouble());
        string text = new LineGs02(null, LineGs02.LoadLexicon()).Decode(analysis).Texts[0].Text;
        True(text.Contains("過河玩", StringComparison.Ordinal), "real line reads imitated characters");
        True(text.StartsWith("水", StringComparison.Ordinal), "real line starts with water");
    }

    private static void T279ImitatedVerticalMetrics()
    {
        var plain = AuthorBank.Shared(synthetic: 0) ?? throw new InvalidOperationException("author bank missing");
        var some = AuthorBank.Shared(synthetic: 0, imitated: ["牛", "河", "學"])
            ?? throw new InvalidOperationException("imitated author bank missing");
        Eq(plain.Vertical.Count, some.Vertical.Count, "vertical metric character count");
        foreach (var (ch, values) in plain.Vertical)
        {
            True(some.Vertical.TryGetValue(ch, out var other), "vertical metric character " + ch);
            True(values.SequenceEqual(other!), "vertical metric values " + ch);
        }
    }

    // test_rev4_strokes.py and test_formula_ai_rev6.py check at import time (unittest loads 0 tests from them).
    // Same inputs as their module-level asserts, for the parts Leaf has: InkOps.PathPoints and FormulaOps.Clean.
    private static void T280ImportTimeChecks()
    {
        (double X, double Y) s = (.2, .3), m = (.5, .83), e = (.75, .62);
        True(InkOps.PathPoints([s, m, e], "free").SequenceEqual([s, m, e]), "free path keeps every point");
        True(InkOps.PathPoints([s, m, e], "straight").SequenceEqual([s, e]), "straight path keeps both ends");
        True(InkOps.PathPoints([s], "straight").SequenceEqual([s]), "straight path of one point");
        Eq(0, InkOps.PathPoints([], "straight").Count, "straight path of no points");
        bool refused = false;
        try { InkOps.PathPoints([s, e], "unknown"); } catch (CollectionException) { refused = true; }
        True(refused, "invalid mode rejected");
        // end_point_for_straight: StrokeRecorder keeps the straight end; with Shift it locks the nearer axis in page pixels.
        static (double X, double Y) StraightEnd((double X, double Y) a, (double X, double Y) b, bool shift)
        {
            var rec = new DuplexScanPDF.Shell.UI.Edit.StrokeRecorder(a.X, a.Y, 0, 600, 1000, straight: true);
            rec.Move(b.X, b.Y, 10, shift: shift);
            return (rec.Samples[^1].X, rec.Samples[^1].Y);
        }
        Eq(e, StraightEnd(s, e, false), "straight end without Shift");
        Eq((.8, .3), StraightEnd(s, (.8, .32), true), "Shift locks horizontal by page pixels");
        Eq((.2, .8), StraightEnd(s, (.21, .8), true), "Shift locks vertical by page pixels");
        foreach (string f in new[] { "1/2", @"\frac{1}{2}", @"\sqrt{x^2+1}" })
        {
            var (value, error) = FormulaOps.Clean(f);
            True(error is null && value == f, "clean_formula keeps " + f);
        }
        var (bad, badError) = FormulaOps.Clean(@"\input{secret}");
        True(bad is null && badError is not null, "file-loading TeX directive refused");
    }

    // test_dialog_layout_v093.py test_status_is_short_and_marked: same long and short status, same limits.
    private static void T281BoardShortStatus()
    {
        const int max = DuplexScanPDF.Shell.UI.Edit.HandwritingBoardViewModel.StatusMaxChars;
        Eq(118, max, "STATUS_MAX_CHARS");
        string longStatus = "逐字候選：" + string.Concat(Enumerable.Repeat("字（甲、乙）｜", 50));
        string shortStatus = DuplexScanPDF.Shell.UI.Edit.HandwritingBoardViewModel.ShortStatus(longStatus);
        True(shortStatus.Length <= max + 6, "short status length " + shortStatus.Length);
        True(shortStatus.EndsWith("（詳細）", StringComparison.Ordinal), "short status is marked");
        Eq("短訊息", DuplexScanPDF.Shell.UI.Edit.HandwritingBoardViewModel.ShortStatus("短訊息"), "short message unchanged");
    }

    // test_memory_not_touched_when_disabled: Tk asserts memory.examples()/remember() are not called with use_memory=False.
    // Leaf has no mock seam, so a real store in a sandbox holds one example (H's ink labelled Z): with memory off the
    // recognizer must not read it (no personal candidate) and must leave every file byte-identical; with memory on the
    // same store does give the personal candidate (control) and is still not written to.
    private static void T282MemoryNotTouchedWhenDisabled()
    {
        var ink = S52c2bSynthetic("H")["H"].Select(s => (IReadOnlyList<(double X, double Y)>)s).ToList();
        string root = NewDir("t282-memory");
        var memory = new HandwritingMemoryStore(root);
        True(memory.SetEnabled(true), "memory enabled for seeding");
        True(memory.RememberGlyph(ink, "Z"), "seed example");
        Eq(1, memory.GlyphCount(), "one seeded example");
        Dictionary<string, string> Snapshot() => Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f), f => Convert.ToHexString(File.ReadAllBytes(f)), StringComparer.Ordinal);
        var before = Snapshot();
        var off = new GlyphRecognizer(memory, "v7910", null, null).Recognize(ink, "auto", 20, false, (400, 400), null);
        True(off.All(c => c.Source != GlyphRanking.Personal), "memory off: no personal candidate");
        var after = Snapshot();
        True(before.Count == after.Count && before.All(kv => after.TryGetValue(kv.Key, out var v) && v == kv.Value),
            "memory off: store files unchanged");
        var on = new GlyphRecognizer(memory, "v7910", null, null).Recognize(ink, "auto", 20, true, (400, 400), null);
        True(on.Any(c => c.Source == GlyphRanking.Personal && c.Text == "Z"), "memory on: seeded example is used (control)");
        Eq(1, memory.GlyphCount(), "memory on: recognizer does not remember");
    }
}
