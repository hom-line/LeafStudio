using System.Security.Cryptography;
using System.Text.Json.Nodes;
using DuplexScanPDF.Notes.Engine;

namespace DuplexScanPDF.Collection.Tests;

/// <summary>S4.3a E1-E12 (S4_3A_EDIT_SPEC 6.1): page turning, brush strokes, text, mosaic, layers and the export
/// with them, against what tools/s43_reference.py recorded from the Tk version's own code (--reference43 &lt;folder&gt;).
/// Written by Claude before the implementation was checked; the thresholds are the spec's and fixed.</summary>
internal static partial class Program
{
    private const double ExactLimit = 1e-9;          // E2, E3: coordinates, pressure
    private const double StampCentreLimit = 0.01;    // E6: centre of a text picture, as a share of the page width
    private const double StampOverlapLimit = 0.80;   // E6: shared area of the text pictures' inked boxes
    private const double MosaicMeanLimit = 8.0;      // E7: mean difference per channel inside a mosaic's box

    private static string _ref43 = "", _src43 = "";
    private static JsonObject _json43 = [];

    private static (string Name, Action Body)[] EditTests() =>
    [
        ("E1-page-turn-states", E1),
        ("E2-objects-follow-the-page", E2),
        ("E3-brush-stroke-processing", E3),
        ("E4-ink-operations", E4),
        ("E5-ascii-text-operations", E5),
        ("E6-text-pictures-and-invisible-text", E6),
        ("E7-mosaic", E7),
        ("E8-layer-order", E8),
        ("E9-turned-pages-with-objects", E9),
        ("E10-ink-and-text-keep-page-text", E10),
        ("E11-mosaic-is-only-visual", E11),
        ("E12-sources-untouched", E12),
    ];

    private static void Close(double expected, double actual, double limit, string what)
    {
        if (!(Math.Abs(expected - actual) <= limit)) throw new InvalidOperationException($"{what}: expected {expected:R}, got {actual:R}");
    }

    private static string? MirrorOf(JsonNode? node) => node is null ? null : (string)node!;

    // ------------------------------------------------------------------ E1, E2
    /// <summary>E1: every state x every operation, and every state x every pair of operations.</summary>
    private static void E1()
    {
        int n = 0;
        foreach (var c in _json43["e1"]!.AsArray())
        {
            var st = c!["state"]!.AsArray();
            (int R, bool H, bool V) s = ((int)st[0]!, (bool)st[1]!, (bool)st[2]!);
            string what;
            if (c["sequence"] is JsonArray seq)
            {
                foreach (var op in seq) s = PageTransform.Next(s.R, s.H, s.V, (int)op![0]!, MirrorOf(op[1]));
                what = $"{st.ToJsonString()} then {seq.ToJsonString()}";
            }
            else
            {
                s = PageTransform.Next(s.R, s.H, s.V, (int)c["rotate"]!, MirrorOf(c["mirror"]));
                what = $"{st.ToJsonString()} with {(int)c["rotate"]!}/{c["mirror"]?.ToJsonString()}";
            }
            var r = c["result"]!.AsArray();
            Eq(((int)r[0]!, (bool)r[1]!, (bool)r[2]!), s, what);
            n++;
        }
        Measurements["e1_cases"] = n;
    }

    private static void SameObject(JsonNode want, PageObject got, string what, bool pressure = true)
    {
        Close(Num(want["x"]!), got.X, ExactLimit, what + " x");
        Close(Num(want["y"]!), got.Y, ExactLimit, what + " y");
        Close(Num(want["w"]!), got.W, ExactLimit, what + " w");
        Close(Num(want["h"]!), got.H, ExactLimit, what + " h");
        Eq((int)Num(want["angle"]!), got.Angle, what + " angle");
        if (want["points"] is not JsonArray wp) { True(got.Points is null, what + ": no points expected"); return; }
        True(got.Points is not null, what + ": points expected");
        Eq(wp.Count, got.Points!.Count, what + " point count");
        for (int i = 0; i < wp.Count; i++)
        {
            Close(Num(wp[i]![0]!), got.Points[i].X, ExactLimit, $"{what} point {i} x");
            Close(Num(wp[i]![1]!), got.Points[i].Y, ExactLimit, $"{what} point {i} y");
            if (!pressure) continue;
            if (wp[i]!.AsArray().Count >= 4)
            {
                Close(Num(wp[i]![2]!), got.Points[i].Pressure ?? double.NaN, ExactLimit, $"{what} point {i} pressure");
                Eq((long)Num(wp[i]![3]!), got.Points[i].Time ?? -1, $"{what} point {i} time");
            }
            else
            {
                True(got.Points[i].Pressure is null, $"{what} point {i}: no pressure expected");
            }
        }
    }

    /// <summary>E2: each kind of object after each operation and each pair of operations. The Tk version drops a
    /// stroke's pressure when its page turns; ours keeps it (PageTransform.Object), so pressure is compared with the
    /// object's own.</summary>
    private static void E2()
    {
        int n = 0;
        foreach (var c in _json43["e2"]!.AsArray())
        {
            var o = NewObject("p", c!["object"]!);
            foreach (var op in c["sequence"]!.AsArray()) o = PageTransform.Object(o, (int)op![0]!, MirrorOf(op[1]));
            string what = $"{(string)c["object"]!["kind"]!} {c["sequence"]!.ToJsonString()}";
            SameObject(c["result"]!, o, what, pressure: false);
            var before = c["object"]!["points"];
            if (before is JsonArray bp)
                for (int i = 0; i < bp.Count; i++)
                    if (bp[i]!.AsArray().Count >= 4) Close(Num(bp[i]![2]!), o.Points![i].Pressure ?? double.NaN, ExactLimit, $"{what} point {i} keeps its pressure");
            n++;
        }
        Measurements["e2_cases"] = n;
    }

    // ------------------------------------------------------------------ E3
    private static double SmoothingOf(string name) => name switch
    {
        "關閉" => InkOps.SmoothOff,
        "一般" => InkOps.SmoothNormal,
        "強" => InkOps.SmoothStrong,
        _ => throw new InvalidOperationException("unknown smoothing " + name),
    };

    /// <summary>E3: 50 strokes through the whole pipeline (samples with simulated pressure, path mode, smoothing,
    /// box), smooth_stroke alone at three strengths, and mouse_pressure.</summary>
    private static void E3()
    {
        var e3 = _json43["e3"]!;
        int n = 0;
        foreach (var c in e3["save"]!.AsArray())
        {
            var pts = c!["points"]!.AsArray().Select(p => (X: Num(p![0]!), Y: Num(p[1]!))).ToList();
            var dts = c["dts"]!.AsArray().Select(v => Num(v!)).ToList();
            var screen = c["screen"]!.AsArray();
            double sw = Num(screen[0]!), sh = Num(screen[1]!);
            // the samples the canvas collects: the first at .75, then mouse_pressure for each move
            var samples = new List<ObjectPoint> { new(pts[0].X, pts[0].Y, .75, 0) };
            double t = 0;
            for (int k = 1; k < pts.Count; k++)
            {
                double dt = Math.Max(1.0, dts[k]);
                t += dt;
                double pr = InkOps.MousePressure((pts[k - 1].X * sw, pts[k - 1].Y * sh), (pts[k].X * sw, pts[k].Y * sh), dt, samples[^1].Pressure!.Value);
                samples.Add(new ObjectPoint(pts[k].X, pts[k].Y, pr, (long)t));
            }
            string what = $"stroke {n} ({(string)c["kind"]!}, {(string)c["mode"]!})";
            var want = c["samples"]!.AsArray();
            for (int k = 0; k < want.Count; k++)
                Close(Num(want[k]![2]!), samples[k].Pressure!.Value, ExactLimit, $"{what} sample {k} pressure");

            var path = InkOps.PathPoints(pts, (string)c["mode"]!);
            var wantPath = c["path_points"]!.AsArray();
            Eq(wantPath.Count, path.Count, what + " path points");
            for (int k = 0; k < path.Count; k++)
            {
                Close(Num(wantPath[k]![0]!), path[k].X, ExactLimit, $"{what} path point {k} x");
                Close(Num(wantPath[k]![1]!), path[k].Y, ExactLimit, $"{what} path point {k} y");
            }

            var brush = new BrushSettings((string)c["kind"]!, (string)c["mode"]!, (string)c["color"]!, Num(c["width"]!), (int)Num(c["opacity"]!),
                (int)Num(c["strength"]!), (bool)c["pressure"]!, SmoothingOf((string)c["smoothing"]!));
            var dims = c["dims"] as JsonArray;
            var made = InkOps.Stroke("id", "page", brush, samples, dims is null ? InkOps.DefaultRenderWidth : Num(dims[0]!),
                dims is null ? InkOps.DefaultRenderHeight : Num(dims[1]!)) ?? throw new InvalidOperationException(what + ": no object");
            var wo = c["object"]!;
            SameObject(wo, made, what);
            Eq((string)wo["kind"]!, made.Kind, what + " kind");
            Eq((string)wo["brush"]!, made.Brush, what + " brush");
            Eq((string)wo["stroke"]!, made.Stroke, what + " colour");
            Close(Num(wo["stroke_width"]!), made.StrokeWidth, ExactLimit, what + " width");
            Eq((int)Num(wo["opacity"]!), made.Opacity, what + " opacity");
            Eq((int)Num(wo["mosaic_strength"]!), made.MosaicStrength, what + " mosaic strength");
            n++;
        }
        int s = 0;
        foreach (var c in e3["smooth"]!.AsArray())
        {
            var pts = c!["points"]!.AsArray().Select(p => (X: Num(p![0]!), Y: Num(p[1]!))).ToList();
            var size = c["size"]!.AsArray();
            var got = InkOps.Smooth(pts, Num(size[0]!), Num(size[1]!), Num(c["strength"]!));
            var want = c["result"]!.AsArray();
            string what = $"smooth {s} at {Num(c["strength"]!)}";
            Eq(want.Count, got.Count, what + " points");
            for (int k = 0; k < want.Count; k++)
            {
                Close(Num(want[k]![0]!), got[k].X, ExactLimit, $"{what} point {k} x");
                Close(Num(want[k]![1]!), got[k].Y, ExactLimit, $"{what} point {k} y");
            }
            s++;
        }
        foreach (var c in e3["pressure"]!.AsArray())
        {
            var prev = c!["prev"]!.AsArray();
            var cur = c["cur"]!.AsArray();
            double got = InkOps.MousePressure((Num(prev[0]!), Num(prev[1]!)), (Num(cur[0]!), Num(cur[1]!)), Num(c["dt"]!), Num(c["prev_pressure"]!));
            Close(Num(c["result"]!), got, ExactLimit, "mouse_pressure " + c.ToJsonString());
        }
        Measurements["e3_strokes"] = n;
        Measurements["e3_smooth_cases"] = s;
    }

    // ------------------------------------------------------------------ E4, E5, E6
    /// <summary>E4: _ink_ops for three brushes x with / without pressure x 1, 2, 7, 30 points x two page shapes.</summary>
    private static void E4()
    {
        int n = 0;
        foreach (var c in _json43["e4"]!.AsArray())
        {
            var o = NewObject("p", c!["object"]!);
            SameJson(c["ops"], InkOps.For(o, Num(c["W"]!), Num(c["H"]!)), $"ink {n} ({(string)c["object"]!["brush"]!})");
            n++;
        }
        Measurements["e4_cases"] = n;
    }

    /// <summary>E5: _text_ops for ASCII texts at three sizes on two page shapes.</summary>
    private static void E5()
    {
        int n = 0;
        foreach (var c in _json43["e5"]!.AsArray())
        {
            var o = NewObject("p", c!["object"]!);
            True(TextOps.IsNative(o), $"text {n} is native");
            SameJson(c["ops"], TextOps.For(o, Num(c["W"]!), Num(c["H"]!)), $"text {n} ({(string)c["object"]!["text"]!})");
            n++;
        }
        Measurements["e5_cases"] = n;
    }

    /// <summary>E6: Chinese, multi-line, background and turned texts: the invisible text is the Tk version's; the text
    /// picture's centre is within 1% of the page width of the Tk version's and their inked boxes share at least 80%.</summary>
    private static void E6()
    {
        int n = 0;
        double worstCentre = 0, worstOverlap = 1;
        foreach (var c in _json43["e6"]!.AsArray())
        {
            var o = NewObject("p", c!["object"]!);
            double W = Num(c["W"]!), H = Num(c["H"]!);
            string what = $"text {n} ({c["object"]!["text"]!.ToJsonString()}, angle {o.Angle}, background '{o.Background}')";
            True(!TextOps.IsNative(o), what + " is not native");
            Eq<JsonArray?>(null, TextOps.For(o, W, H), what + " has no text operation");
            SameJson(c["invisible"], TextOps.Invisible(o, W, H), what + " invisible text");
            var stamp = TextOps.Stamp(o, W, H);
            if (c["stamp_rect"] is not JsonArray r) { True(stamp is null, what + ": nothing visible expected"); n++; continue; }
            True(stamp is not null, what + ": a picture expected");
            double[] want = [Num(r[0]!), Num(r[1]!), Num(r[2]!), Num(r[3]!)];
            double[] got = [stamp!.X0, stamp.Y0, stamp.X1, stamp.Y1];
            double centre = Math.Max(Math.Abs((want[0] + want[2]) / 2 - (got[0] + got[2]) / 2), Math.Abs((want[1] + want[3]) / 2 - (got[1] + got[3]) / 2)) / W;
            double ix = Math.Max(0, Math.Min(want[2], got[2]) - Math.Max(want[0], got[0]));
            double iy = Math.Max(0, Math.Min(want[3], got[3]) - Math.Max(want[1], got[1]));
            double overlap = ix * iy / Math.Max((want[2] - want[0]) * (want[3] - want[1]), (got[2] - got[0]) * (got[3] - got[1]));
            worstCentre = Math.Max(worstCentre, centre);
            worstOverlap = Math.Min(worstOverlap, overlap);
            True(centre <= StampCentreLimit, $"{what}: centre off by {centre:P2} of the page width; want [{string.Join(", ", want.Select(v => v.ToString("0.0")))}], got [{string.Join(", ", got.Select(v => v.ToString("0.0")))}]");
            True(overlap >= StampOverlapLimit, $"{what}: boxes share {overlap:P1}; want [{string.Join(", ", want.Select(v => v.ToString("0.0")))}], got [{string.Join(", ", got.Select(v => v.ToString("0.0")))}]");
            Eq(stamp.PixelWidth * stamp.PixelHeight * 4, stamp.Bgra.Length, what + " pixel bytes");
            n++;
        }
        Measurements["e6_cases"] = n;
        Measurements["e6_worst_centre_share"] = Math.Round(worstCentre, 5);
        Measurements["e6_worst_overlap"] = Math.Round(worstOverlap, 4);
    }

    // ------------------------------------------------------------------ exports
    private sealed record Done43(JsonObject Ref, string Pdf, IReadOnlyList<PageItem> Items, IReadOnlyList<PageObject> Objects);
    private static readonly Dictionary<string, Done43> Exports43 = [];

    private static JsonObject Scenario43(string name) =>
        _json43["scenarios"]!.AsArray().Select(s => s!.AsObject()).Single(s => (string)s["name"]! == name);

    /// <summary>The pages of a scenario, each from its own listing (own uid), in the recorded state.</summary>
    private static List<PageItem> Pages43(JsonObject sc, bool turned = true) =>
        sc["pages"]!.AsArray().Select(p =>
        {
            var item = SourceList.ExpandSources([Path.Combine(_src43, (string)p!["file"]!)], _engine).Single(i => i.PdfPage == (int)p["page"]!);
            return turned ? item with { PageRotation = (int)p["rotation"]!, MirrorH = (bool)p["mirror_h"]!, MirrorV = (bool)p["mirror_v"]! } : item;
        }).ToList();

    private static PageObject Object43(string pageUid, JsonNode fields)
    {
        var o = NewObject(pageUid, fields);
        return o.Path.Length > 0 ? o with { Path = Path.Combine(_src43, o.Path) } : o;
    }

    private static Done43 Export43Of(string name, IReadOnlyList<PageItem> items, IReadOnlyList<PageObject> objects)
    {
        if (Exports43.TryGetValue(name, out var done)) return done;
        var sc = Scenario43(name);
        string pdf = Path.Combine(NewDir("out43-" + name), name + ".pdf");
        var result = new CollectionExporter(_engine, _algo).Export(items, objects, new ExportOptions(), pdf);
        var facts = _engine.Inspect(pdf);
        Eq((int)sc["pdf"]!["pages"]!, facts.Pages, name + " pages");
        Eq(facts.Pages, result.Pages, name + " reported pages");
        for (int i = 0; i < facts.Pages; i++)
        {
            Near((double)sc["pdf"]!["sizes"]![i]![0]!, facts.PageSizes[i].Width, $"{name} page {i} width");
            Near((double)sc["pdf"]!["sizes"]![i]![1]!, facts.PageSizes[i].Height, $"{name} page {i} height");
        }
        return Exports43[name] = new Done43(sc, pdf, items, objects);
    }

    /// <summary>A scenario exported as recorded (pages already turned, objects as they were after turning).</summary>
    private static Done43 Export43(string name)
    {
        if (Exports43.TryGetValue(name, out var done)) return done;
        var sc = Scenario43(name);
        var items = Pages43(sc);
        var objects = sc["objects"]!.AsArray().Select(o => Object43(items[(int)o!["page"]!].Uid, o["object"]!)).ToList();
        return Export43Of(name, items, objects);
    }

    private static (RenderedPage Reference, RenderedPage Ours) Rendered43(Done43 e, int page)
    {
        string reference = Path.Combine(_ref43, ((string)e.Ref["pdf"]!["file"]!).Replace('/', Path.DirectorySeparatorChar));
        var size = _engine.Inspect(reference).PageSizes[page];
        int w = Math.Max(1, (int)Math.Ceiling(size.Width - 0.001)), h = Math.Max(1, (int)Math.Ceiling(size.Height - 0.001));
        return (_engine.Render(reference, page, w, h), _engine.Render(e.Pdf, page, w, h));
    }

    private static double WorstMean43(Done43 e, string name)
    {
        double worst = 0;
        for (int i = 0; i < (int)e.Ref["pdf"]!["pages"]!; i++)
        {
            var (reference, ours) = Rendered43(e, i);
            double mean = MeanDiff(reference.Bgra, ours.Bgra);
            worst = Math.Max(worst, mean);
            True(mean <= RenderMeanLimit, $"{name} page {i} mean difference {mean:0.000} > {RenderMeanLimit}");
        }
        return worst;
    }

    // ------------------------------------------------------------------ E7, E8
    /// <summary>E7: the block size and line width for three strengths on four page pictures; mosaics of three
    /// strengths on a picture page and over the text of a PDF page, exported: inside each mosaic's box the rendered
    /// page is within 8 per channel (mean) of the Tk version's.</summary>
    private static void E7()
    {
        foreach (var c in _json43["e7_blocks"]!.AsArray())
        {
            var b = c!["base"]!.AsArray();
            int bw = (int)b[0]!, bh = (int)b[1]!, strength = (int)c["strength"]!;
            Eq((int)c["pixel"]!, MosaicOps.PixelSize(bw, bh, strength), $"block size {bw}x{bh} strength {strength}");
            Eq((int)c["thick_10pt"]!, MosaicOps.Thickness(10.0, bw, bh), $"line width {bw}x{bh}");
        }
        var e = Export43("mosaic");
        double worst = 0;
        foreach (var o in e.Ref["objects"]!.AsArray())
        {
            int page = (int)o!["page"]!;
            var (reference, ours) = Rendered43(e, page);
            var f = o["object"]!;
            int x0 = (int)((Num(f["x"]!) - Num(f["w"]!) / 2) * reference.Width), x1 = (int)((Num(f["x"]!) + Num(f["w"]!) / 2) * reference.Width);
            int y0 = (int)((Num(f["y"]!) - Num(f["h"]!) / 2) * reference.Height), y1 = (int)((Num(f["y"]!) + Num(f["h"]!) / 2) * reference.Height);
            x0 = Math.Max(0, x0); y0 = Math.Max(0, y0); x1 = Math.Min(reference.Width, x1); y1 = Math.Min(reference.Height, y1);
            double sum = 0;
            long count = 0;
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                    for (int ch = 0; ch < 3; ch++)
                    {
                        int i = y * reference.Stride + x * 4 + ch;
                        sum += Math.Abs(reference.Bgra[i] - ours.Bgra[i]);
                        count++;
                    }
            double mean = sum / Math.Max(1, count);
            worst = Math.Max(worst, mean);
            True(mean <= MosaicMeanLimit, $"mosaic strength {(int)f["mosaic_strength"]!} on page {page}: mean difference {mean:0.00} in its box > {MosaicMeanLimit}");
        }
        Measurements["e7_worst_box_mean"] = Math.Round(worst, 3);
    }

    /// <summary>E8: _layer_reorder for every selection of up to five objects of a page (with another page's objects
    /// in between, and sometimes one of them selected) and the four operations.</summary>
    private static void E8()
    {
        var objs = Enumerable.Range(0, 7).Select(i => new PageObject("o" + i, i is 2 or 5 ? "B" : "A")).ToList();
        int n = 0;
        foreach (var c in _json43["e8"]!.AsArray())
        {
            var ids = c!["select"]!.AsArray().Select(v => "o" + (int)v!).ToList();
            var got = DocumentModel.Reordered(objs, "A", ids, (string)c["op"]!).Select(o => int.Parse(o.Id[1..])).ToList();
            Eq(string.Join(",", c["result"]!.AsArray().Select(v => (int)v!)), string.Join(",", got), $"{c["op"]} {c["select"]!.ToJsonString()}");
            n++;
        }
        // through the document: one undo step, nothing when nothing moves
        var m = new DocumentModel();
        m.Load([new PageItem("A", "image", "a.png"), new PageItem("B", "image", "b.png")], []);
        foreach (var o in objs) m.AddObject(o);
        True(m.Reorder("A", ["o0"], "front"), "front moves");
        Eq("o1,o3,o2,o4,o6,o5,o0", string.Join(",", m.Objects.Select(o => o.Id)), "front through the document (page B keeps its places)");
        True(!m.Reorder("A", ["o0"], "front"), "already in front: no step");
        True(m.Undo(), "undo");
        Eq("o0,o1,o2,o3,o4,o5,o6", string.Join(",", m.Objects.Select(o => o.Id)), "undone in one step");
        Eq("BAD_ARGUMENT", Code(() => m.Reorder("A", ["o0"], "sideways")), "unknown operation");
        Measurements["e8_cases"] = n;
    }

    // ------------------------------------------------------------------ E9-E12
    /// <summary>E9: a picture page and a PDF page in eight states, each with a shape, a pen stroke and a picture,
    /// turned through DocumentModel.Transform (one undo step per operation): pages and objects as the Tk version's,
    /// and the export rendered within the limit of the Tk version's.</summary>
    private static void E9()
    {
        var sc = Scenario43("turned");
        var recorded = Pages43(sc);
        var plain = Pages43(sc, turned: false);
        var before = sc["objects_before"]!.AsArray();
        var m = new DocumentModel();
        m.Load(plain, []);
        foreach (var page in plain)
            foreach (var f in before) m.AddObject(Object43(page.Uid, f!));
        var sequences = sc["sequences"]!.AsArray();
        for (int i = 0; i < plain.Count; i++)
            foreach (var op in sequences[i]!.AsArray())
                Eq(1, m.Transform([plain[i].Uid], (int)op![0]!, MirrorOf(op[1])), $"page {i} turned");
        var want = sc["objects"]!.AsArray();
        for (int i = 0; i < plain.Count; i++)
        {
            var page = m.Pages[i];
            Eq((recorded[i].PageRotation, recorded[i].MirrorH, recorded[i].MirrorV), (page.PageRotation, page.MirrorH, page.MirrorV), $"page {i} state");
            var mine = m.Objects.Where(o => o.PageUid == page.Uid).ToList();
            var theirs = want.Where(o => (int)o!["page"]! == i).Select(o => o!["object"]!).ToList();
            Eq(theirs.Count, mine.Count, $"page {i} objects");
            for (int k = 0; k < mine.Count; k++) SameObject(theirs[k], mine[k], $"page {i} object {k}");
        }
        // one undo step per operation: undoing every step gives the pages back unturned
        int steps = sequences.Sum(s => s!.AsArray().Count);
        for (int k = 0; k < steps; k++) True(m.Undo(), "undo turn " + k);
        True(m.Pages.All(p => p.PageRotation == 0 && !p.MirrorH && !p.MirrorV), "all turns undone");
        for (int k = 0; k < steps; k++) True(m.Redo(), "redo turn " + k);
        Eq(0, m.Transform(["no such page"], 90), "an unknown page is not turned");
        Eq("BAD_ARGUMENT", Code(() => m.Transform([plain[0].Uid], 45)), "45 degrees refused");
        Eq("BAD_ARGUMENT", Code(() => m.Transform([plain[0].Uid], 0, "x")), "unknown mirror refused");

        var e = Export43Of("turned", m.Pages, m.Objects);
        Measurements["e9_worst_mean"] = Math.Round(WorstMean43(e, "turned"), 4);
        Measurements["e9_pages"] = m.Pages.Count;
    }

    /// <summary>E10: pen and highlighter strokes, an ASCII and a Chinese text on a PDF page: the page's own text is
    /// still there and both texts can be found, as in the Tk version's export; the strokes are vectors.</summary>
    private static void E10()
    {
        var e = Export43("ink_text");
        string want = Words((string)e.Ref["pdf"]!["text"]![0]!), got = Words(_engine.PageText(e.Pdf, 0));
        Eq(want, got, "page text");
        foreach (string s in new[] { "Collection text page", "Checked 2026", "已核對" })
            True(got.Contains(s, StringComparison.Ordinal), "text found: " + s);
        Measurements["e10_worst_mean"] = Math.Round(WorstMean43(e, "ink_text"), 4);
    }

    /// <summary>E11: a mosaic over the text of a PDF page covers it on screen only: the text can still be taken out
    /// (as in the Tk version, and as the screen tells the user).</summary>
    private static void E11()
    {
        var e = Export43("mosaic");
        var texts = e.Ref["pdf"]!["text"]!.AsArray();
        for (int i = 0; i < texts.Count; i++)
            Eq(Words((string)texts[i]!), Words(_engine.PageText(e.Pdf, i)), $"mosaic page {i} text");
        True(Words(_engine.PageText(e.Pdf, 1)).Contains("Collection text page", StringComparison.Ordinal), "the text under the mosaic is still in the PDF");
    }

    /// <summary>E12: no source file changed.</summary>
    private static void E12()
    {
        foreach (var (name, hash) in _json43["sources"]!.AsObject())
            Eq((string)hash!, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(_src43, name)))), name + " unchanged");
    }
}
