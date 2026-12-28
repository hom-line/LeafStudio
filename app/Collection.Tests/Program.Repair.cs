using System.Globalization;
using System.Text.Json.Nodes;
using DuplexScanPDF.Notes.Engine;

namespace DuplexScanPDF.Collection.Tests;

/// <summary>S4.2 R1-R11 (S4_2_REPAIR_SPEC 6.1): the document model, the shape operations and the export with objects,
/// against what tools/s42_reference.py recorded from the Tk version's own code (--reference42 &lt;folder&gt;).
/// Written by Claude before the implementation; the thresholds are fixed.</summary>
internal static partial class Program
{
    private const double RedCentreLimit = 0.01;      // R7: centre of a picture object, as a share of the page width
    private const double OrderColourLimit = 30;      // R8: colour where objects overlap, per channel (0..255)

    private static string _ref42 = "", _src42 = "";
    private static JsonObject _json42 = [];

    private static (string Name, Action Body)[] RepairTests() =>
    [
        ("R1-move-pages", R1),
        ("R2-insert-supplement", R2),
        ("R3-delete-and-duplicate", R3),
        ("R4-undo-redo-session", R4),
        ("R5-shape-operations", R5),
        ("R6-pdf-with-shapes", R6),
        ("R7-pdf-with-pictures", R7),
        ("R8-drawing-order", R8),
        ("R9-page-text-kept", R9),
        ("R10-object-refusals", R10),
        ("R11-sources-untouched", R11),
    ];

    // ------------------------------------------------------------------ model helpers
    private static List<PageItem> Items(string prefix, int n, string origin = "main") =>
        Enumerable.Range(0, n).Select(i => new PageItem($"{prefix}{i}", "image", $"{prefix}{i}.png", 0, $"{prefix}{i}.png", origin)).ToList();

    private static DocumentModel Model(int pages, int supplement)
    {
        var m = new DocumentModel();
        m.Load(Items("p", pages), Items("s", supplement, "supplement"));
        return m;
    }

    private static List<string> PageUids(DocumentModel m, JsonNode? positions) => positions!.AsArray().Select(p => m.Pages[(int)p!].Uid).ToList();
    private static List<string> SuppUids(DocumentModel m, JsonNode? positions) => positions!.AsArray().Select(p => m.Supplement[(int)p!].Uid).ToList();

    /// <summary>The same text form as tools/s42_reference.py Stand.state (history flags apart).</summary>
    private static string State(DocumentModel m, bool history = true)
    {
        var index = m.Pages.Select((p, i) => (p.Uid, i)).ToDictionary(t => t.Uid, t => t.i);
        string pages = string.Join(",", m.Pages.Select(p => Path.GetFileName(p.Path) + ":" + p.Origin));
        string supp = string.Join(",", m.Supplement.Select(p => Path.GetFileName(p.Path) + ":" + p.Origin));
        string objects = string.Join(",", m.Objects.Select(o => string.Create(CultureInfo.InvariantCulture, $"{index[o.PageUid]}:{o.Kind}:{o.Shape}:{o.X:0.0000}:{o.W:0.0000}")));
        string s = $"pages[{pages}] supplement[{supp}] objects[{objects}] current {m.CurrentPage}";
        return history ? s + $" undo {m.CanUndo} redo {m.CanRedo}" : s;
    }

    private static string State(JsonNode node, bool history = true)
    {
        string s = $"pages[{string.Join(",", Strings(node["pages"]))}] supplement[{string.Join(",", Strings(node["supplement"]))}] " +
                   $"objects[{string.Join(",", Strings(node["objects"]))}] current {(int)node["current"]!}";
        return history ? s + $" undo {(bool)node["can_undo"]!} redo {(bool)node["can_redo"]!}" : s;
    }

    private static PageObject NewObject(string pageUid, JsonNode fields)
    {
        var o = new PageObject(Guid.NewGuid().ToString("N"), pageUid);
        return Apply(o, fields);
    }

    /// <summary>Annotation fields (snake_case, as the Tk version's) onto a PageObject.</summary>
    private static PageObject Apply(PageObject o, JsonNode fields)
    {
        foreach (var (key, value) in fields.AsObject())
        {
            if (value is null) { if (key == "points") o = o with { Points = null }; continue; }
            o = key switch
            {
                "kind" => o with { Kind = (string)value! },
                "shape" => o with { Shape = (string)value! },
                "path" => o with { Path = (string)value! },
                "x" => o with { X = Num(value) },
                "y" => o with { Y = Num(value) },
                "w" => o with { W = Num(value) },
                "h" => o with { H = Num(value) },
                "angle" => o with { Angle = (int)Num(value) },
                "stroke" => o with { Stroke = (string)value! },
                "fill" => o with { Fill = (string)value! },
                "stroke_width" => o with { StrokeWidth = Num(value) },
                "stroke_style" => o with { StrokeStyle = (string)value! },
                "opacity" => o with { Opacity = (int)Num(value) },
                "points" => o with { Points = value.AsArray().Select(p => p!.AsArray().Count >= 4
                    ? new ObjectPoint(Num(p[0]!), Num(p[1]!), Num(p[2]!), (long)Num(p[3]!))
                    : new ObjectPoint(Num(p[0]!), Num(p[1]!))).ToList() },
                // S4.3a
                "brush" => o with { Brush = (string)value! },
                "text" => o with { Text = (string)value! },
                "font_family" => o with { FontFamily = (string)value! },
                "font_size" => o with { FontSize = (int)Num(value) },
                "text_color" => o with { TextColor = (string)value! },
                "background" => o with { Background = (string)value! },
                "mosaic_strength" => o with { MosaicStrength = (int)Num(value) },
                _ => throw new InvalidOperationException("unknown object field " + key),
            };
        }
        return o;
    }

    // ------------------------------------------------------------------ R1-R4
    /// <summary>R1: every selection of 5 pages moved to every slot: order, current page, whether it counts as a step.</summary>
    private static void R1()
    {
        int n = 0;
        foreach (var c in _json42["r1"]!.AsArray())
        {
            var m = Model(5, 0);
            bool changed = m.Move(PageUids(m, c!["select"]), (int)c["slot"]!);
            string what = $"move {c["select"]!.ToJsonString()} to slot {(int)c["slot"]!}";
            Eq((bool)c["changed"]!, changed, what + " changed");
            Eq(State(c["state"]!), State(m), what);
            n++;
        }
        True(n >= 240, "cases: " + n);
        Measurements["r1_cases"] = n;
    }

    /// <summary>R2: every selection of 4 supplement pages inserted at every slot of a 3-page document.</summary>
    private static void R2()
    {
        int n = 0;
        foreach (var c in _json42["r2"]!.AsArray())
        {
            var m = Model(3, 4);
            m.SetCurrentPage(2);
            bool inserted = m.InsertSupplement(SuppUids(m, c!["select"]), (int)c["slot"]!);
            string what = $"insert {c["select"]!.ToJsonString()} at slot {(int)c["slot"]!}";
            Eq((bool)c["inserted"]!, inserted, what + " inserted");
            Eq(State(c["state"]!), State(m), what);
            n++;
        }
        True(n >= 90, "cases: " + n);
        Measurements["r2_cases"] = n;
    }

    /// <summary>R3: delete and duplicate every selection of 4 pages, two of which carry objects.</summary>
    private static void R3()
    {
        int n = 0;
        foreach (var c in _json42["r3"]!.AsArray())
        {
            var m = Model(4, 0);
            m.AddObject(new PageObject("a", m.Pages[1].Uid, Shape: "rect", X: 0.25));
            m.AddObject(new PageObject("b", m.Pages[3].Uid, Shape: "ellipse", X: 0.75));
            m.AddObject(new PageObject("c", m.Pages[1].Uid, Shape: "line", X: 0.5));
            m.SetCurrentPage(4);
            var uids = PageUids(m, c!["select"]);
            string op = (string)c["op"]!, what = $"{op} {c["select"]!.ToJsonString()}";
            if (op == "delete") Eq((string)c["result"]!, Code(() => m.Delete(uids)), what + " result");
            else
            {
                var copies = m.Duplicate(uids);
                Eq((int)c["result"]!, copies.Count, what + " copies");
                True(copies.Distinct().Count() == copies.Count && copies.All(u => m.Pages.Count(p => p.Uid == u) == 1), what + ": copies have new uids");
                True(m.Objects.Select(o => o.Id).Distinct().Count() == m.Objects.Count, what + ": copied objects have new ids");
            }
            Eq(State(c["state"]!, history: false), State(m, history: false), what);
            n++;
        }
        True(n >= 32, "cases: " + n);
        Measurements["r3_cases"] = n;
    }

    /// <summary>R4: a long random session replayed step by step, then undone to the start of the kept history and
    /// redone to the end; and 35 moves, of which only the last 30 can be undone.</summary>
    private static void R4()
    {
        var r4 = _json42["r4"]!;
        Eq((int)r4["history_limit"]!, DocumentModel.HistoryLimit, "history limit");
        var m = Model((int)r4["pages"]!, (int)r4["supplement"]!);
        int i = 0;
        foreach (var step in r4["steps"]!.AsArray())
        {
            string op = (string)step!["op"]!, what = $"step {i} {op}";
            switch (op)
            {
                case "move": Eq((bool)step["result"]!, m.Move(PageUids(m, step["select"]), (int)step["slot"]!), what + " result"); break;
                case "insert": Eq((bool)step["result"]!, m.InsertSupplement(SuppUids(m, step["select"]), (int)step["slot"]!), what + " result"); break;
                case "delete": { var uids = PageUids(m, step["select"]); Eq((string)step["result"]!, Code(() => m.Delete(uids)), what + " result"); break; }
                case "duplicate": Eq((int)step["result"]!, m.Duplicate(PageUids(m, step["select"])).Count, what + " result"); break;
                case "add": m.AddObject(NewObject(m.Pages[(int)step["page"]!].Uid, step["fields"]!)); break;
                case "update": m.UpdateObject(Apply(m.Objects[(int)step["object"]!], step["fields"]!)); break;
                case "remove": True(m.RemoveObject(m.Objects[(int)step["object"]!].Id), what + " removed"); break;
                case "undo": Eq((bool)step["result"]!, m.Undo(), what + " result"); break;
                case "redo": Eq((bool)step["result"]!, m.Redo(), what + " result"); break;
                case "reset": m.Reset(); break;
                default: throw new InvalidOperationException("unknown step " + op);
            }
            Eq(State(step["state"]!), State(m), what);
            i++;
        }
        int k = 0;
        foreach (var state in r4["undo_all"]!.AsArray())
        {
            True(m.Undo(), $"undo {k}");
            Eq(State(state!), State(m), $"after undo {k}");
            k++;
        }
        True(!m.Undo() && !m.CanUndo, "nothing more to undo");
        k = 0;
        foreach (var state in r4["redo_all"]!.AsArray())
        {
            True(m.Redo(), $"redo {k}");
            Eq(State(state!), State(m), $"after redo {k}");
            k++;
        }
        True(!m.Redo() && !m.CanRedo, "nothing more to redo");
        Measurements["r4_steps"] = i;

        var b = _json42["r4b"]!;
        var many = Model((int)b["pages"]!, 0);
        for (int j = 0; j < (int)b["moves"]!; j++) True(many.Move([many.Pages[0].Uid], many.Pages.Count), $"move {j}");
        Eq(State(b["after_moves"]!), State(many), "after 35 moves");
        int undone = 0;
        while (many.Undo()) undone++;
        Eq((int)b["undo_count"]!, undone, "steps kept");
        Eq(30, undone, "the Tk limit is 30");
        Eq(State(b["after_undo"]!), State(many), "after undoing everything kept");

        int raised = 0;
        var events = Model(3, 1);
        events.Changed += () => raised++;
        events.Move([events.Pages[0].Uid], 3);
        events.SetCurrentPage(2);
        events.Undo();
        True(raised >= 3, "Changed raised for move, current page and undo: " + raised);
    }

    // ------------------------------------------------------------------ R5
    /// <summary>R5: every shape, line style, fill, angle and page size: the same vector operations as the Tk version
    /// (same operations and keys; numbers within 0.01).</summary>
    private static void R5()
    {
        int n = 0, none = 0, empty = 0;
        foreach (var c in _json42["r5"]!.AsArray())
        {
            var o = Apply(new PageObject("s", "page"), c!["object"]!);
            var got = ShapeOps.For(o, Num(c["W"]!), Num(c["H"]!));
            string what = $"shape case {n} ({o.Shape}, {o.StrokeStyle}, angle {o.Angle})";
            if (c["ops"] is null) { True(got is null, what + ": cannot be drawn (null)"); none++; }
            else
            {
                True(got is not null, what + ": drawn");
                if (c["ops"]!.AsArray().Count == 0) empty++;
                SameJson(c["ops"]!, got!, what);
            }
            n++;
        }
        True(n >= 580 && none >= 3 && empty >= 1, $"cases {n}, not drawable {none}, nothing to draw {empty}");
        Measurements["r5_cases"] = n;
    }

    /// <summary>Same structure; numbers within 0.01; a key that is null on one side may be missing on the other.</summary>
    private static void SameJson(JsonNode? want, JsonNode? got, string what)
    {
        if (want is null || got is null) { True(want is null && got is null, what + ": null on one side only"); return; }
        if (want is JsonArray wa)
        {
            True(got is JsonArray, what + ": array expected");
            var ga = (JsonArray)got;
            Eq(wa.Count, ga.Count, what + " length");
            for (int i = 0; i < wa.Count; i++) SameJson(wa[i], ga[i], $"{what}[{i}]");
        }
        else if (want is JsonObject wo)
        {
            True(got is JsonObject, what + ": object expected");
            var go = (JsonObject)got;
            foreach (string key in wo.Select(k => k.Key).Union(go.Select(k => k.Key)))
                SameJson(wo[key], go[key], $"{what}.{key}");
        }
        else
        {
            var kind = want.GetValueKind();
            Eq(kind, got.GetValueKind() is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False && kind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False
                ? kind : got.GetValueKind(), what + " kind");
            if (kind == System.Text.Json.JsonValueKind.Number) Near(Num(want), Num(got), what);
            else Eq(want.ToJsonString(), got.ToJsonString(), what);
        }
    }

    // ------------------------------------------------------------------ R6-R9 exports
    private sealed record Export42(JsonObject Ref, string Pdf, IReadOnlyList<PageItem> Items);
    private static readonly Dictionary<string, Export42> Exports42 = [];

    private static Export42 Export(string name)
    {
        if (Exports42.TryGetValue(name, out var done)) return done;
        var sc = _json42["scenarios"]!.AsArray().Select(s => s!.AsObject()).Single(s => (string)s["name"]! == name);
        var items = SourceList.ExpandSources(Strings(sc["files"]).Select(f => Path.Combine(_src42, f)).ToList(), _engine);
        var objects = new List<PageObject>();
        foreach (var o in sc["objects"]!.AsArray())
        {
            var made = NewObject(items[(int)o!["page"]!].Uid, o["object"]!);
            if (made.Path.Length > 0) made = made with { Path = Path.Combine(_src42, made.Path) };
            objects.Add(made);
        }
        string pdf = Path.Combine(NewDir("out42-" + name), name + ".pdf");
        var result = new CollectionExporter(_engine, _algo).Export(items, objects, new ExportOptions(), pdf);
        var facts = _engine.Inspect(pdf);
        Eq((int)sc["pdf"]!["pages"]!, facts.Pages, name + " pages");
        Eq(facts.Pages, result.Pages, name + " reported pages");
        for (int i = 0; i < facts.Pages; i++)
        {
            Near((double)sc["pdf"]!["sizes"]![i]![0]!, facts.PageSizes[i].Width, $"{name} page {i} width");
            Near((double)sc["pdf"]!["sizes"]![i]![1]!, facts.PageSizes[i].Height, $"{name} page {i} height");
        }
        return Exports42[name] = new Export42(sc, pdf, items);
    }

    private static (RenderedPage Reference, RenderedPage Ours) Rendered(Export42 e, int page)
    {
        string reference = Path.Combine(_ref42, ((string)e.Ref["pdf"]!["file"]!).Replace('/', Path.DirectorySeparatorChar));
        var size = _engine.Inspect(reference).PageSizes[page];
        int w = Math.Max(1, (int)Math.Ceiling(size.Width - 0.001)), h = Math.Max(1, (int)Math.Ceiling(size.Height - 0.001));
        return (_engine.Render(reference, page, w, h), _engine.Render(e.Pdf, page, w, h));
    }

    private static double WorstMean(string name)
    {
        var e = Export(name);
        double worst = 0;
        for (int i = 0; i < (int)e.Ref["pdf"]!["pages"]!; i++)
        {
            var (reference, ours) = Rendered(e, i);
            double mean = MeanDiff(reference.Bgra, ours.Bgra);
            worst = Math.Max(worst, mean);
            True(mean <= RenderMeanLimit, $"{name} page {i} mean difference {mean:0.000} > {RenderMeanLimit}");
        }
        return worst;
    }

    /// <summary>R6: a document with shapes on PDF pages and picture pages, rendered next to the Tk version's export.</summary>
    private static void R6() => Measurements["r6_worst_mean"] = Math.Round(WorstMean("shapes"), 4);

    /// <summary>Centre of the reddish pixels (red well above green and blue), or null.</summary>
    private static (double X, double Y)? RedCentre(RenderedPage p)
    {
        double sx = 0, sy = 0;
        long n = 0;
        for (int y = 0; y < p.Height; y++)
            for (int x = 0; x < p.Width; x++)
            {
                int i = y * p.Stride + x * 4;
                int b = p.Bgra[i], g = p.Bgra[i + 1], r = p.Bgra[i + 2];
                if (r - Math.Max(g, b) > 80) { sx += x; sy += y; n++; }
            }
        return n < 50 ? null : (sx / n, sy / n);
    }

    /// <summary>R7: picture objects (turned, half transparent, with a clear background) on PDF pages and picture
    /// pages: the rendered pages are within the limit of the Tk version's, and each red picture's centre is within
    /// 1% of the page width of where the Tk version put it.</summary>
    private static void R7()
    {
        double worst = WorstMean("pictures");
        var e = Export("pictures");
        double worstCentre = 0;
        foreach (int page in e.Ref["red_pages"]!.AsArray().Select(v => (int)v!))
        {
            var (reference, ours) = Rendered(e, page);
            var want = RedCentre(reference) ?? throw new InvalidOperationException($"reference page {page} has no red picture");
            var got = RedCentre(ours) ?? throw new InvalidOperationException($"pictures page {page}: no red picture found");
            double off = Math.Max(Math.Abs(want.X - got.X), Math.Abs(want.Y - got.Y)) / reference.Width;
            worstCentre = Math.Max(worstCentre, off);
            True(off <= RedCentreLimit, $"pictures page {page}: centre off by {off:P2} of the page width (limit {RedCentreLimit:P0})");
        }
        Measurements["r7_worst_mean"] = Math.Round(worst, 4);
        Measurements["r7_worst_centre_share"] = Math.Round(worstCentre, 5);
    }

    private static (double R, double G, double B) CentreColour(RenderedPage p)
    {
        double r = 0, g = 0, b = 0;
        int n = 0;
        for (int y = p.Height / 2 - 5; y < p.Height / 2 + 5; y++)
            for (int x = p.Width / 2 - 5; x < p.Width / 2 + 5; x++)
            {
                int i = y * p.Stride + x * 4;
                b += p.Bgra[i]; g += p.Bgra[i + 1]; r += p.Bgra[i + 2];
                n++;
            }
        return (r / n, g / n, b / n);
    }

    /// <summary>R8: what is drawn later is on top: a yellow shape over a green picture, and a green picture over a
    /// yellow shape, as in the Tk version's export.</summary>
    private static void R8()
    {
        var e = Export("order");
        for (int page = 0; page < 2; page++)
        {
            var (reference, ours) = Rendered(e, page);
            var want = CentreColour(reference);
            var got = CentreColour(ours);
            double off = Math.Max(Math.Abs(want.R - got.R), Math.Max(Math.Abs(want.G - got.G), Math.Abs(want.B - got.B)));
            True(off <= OrderColourLimit, $"order page {page}: centre colour {got} against {want}");
        }
        var top0 = CentreColour(Rendered(e, 0).Ours);
        var top1 = CentreColour(Rendered(e, 1).Ours);
        True(top0.R > 200 && top0.G > 170 && top0.B < 140, "page 0: the yellow shape is on top of the picture: " + top0);
        True(top1.G > top1.R + 40 && top1.G > top1.B + 40, "page 1: the green picture is on top of the shape: " + top1);
        Measurements["r8_worst_mean"] = Math.Round(WorstMean("order"), 4);
    }

    /// <summary>R9: objects never remove what a PDF page already had: the text of every page is the Tk export's.</summary>
    private static void R9()
    {
        int pages = 0;
        foreach (string name in new[] { "shapes", "pictures" })
        {
            var e = Export(name);
            var texts = e.Ref["pdf"]!["text"]!.AsArray();
            for (int i = 0; i < texts.Count; i++)
            {
                Eq(Words((string)texts[i]!), Words(_engine.PageText(e.Pdf, i)), $"{name} page {i} text");
                if (i < 3) True(Words(_engine.PageText(e.Pdf, i)).Contains("Collection text page", StringComparison.Ordinal), $"{name} page {i} still has its text");
                pages++;
            }
        }
        Measurements["r9_pages"] = pages;
    }

    // ------------------------------------------------------------------ R10, R11
    /// <summary>R10: a picture object whose file is missing, is not a picture or claims an enormous size is refused
    /// with a code and leaves no output; bad objects are refused by the model; clamping as the Tk version.</summary>
    private static void R10()
    {
        var items = SourceList.ExpandSources([Path.Combine(_src42, "photo_b.png")], _engine);
        string dir = NewDir("r10"), bad = NewDir("r10-files");
        string Refused(string picture)
        {
            string pdf = Path.Combine(dir, Guid.NewGuid().ToString("N")[..6] + ".pdf");
            var o = new PageObject("o", items[0].Uid, Kind: "image", Path: picture);
            string code = Code(() => new CollectionExporter(_engine, _algo).Export(items, [o], new ExportOptions(), pdf));
            True(!File.Exists(pdf), "no output after " + code);
            return code;
        }
        Eq("SOURCE_NOT_FOUND", Refused(Path.Combine(bad, "missing.png")), "picture file missing");
        string text = Path.Combine(bad, "text.png");
        File.WriteAllText(text, "not a picture");
        Eq("IMAGE_DATA_INVALID", Refused(text), "not a picture");
        byte[] huge = File.ReadAllBytes(Path.Combine(_src42, "red.png"));
        huge[16] = 0; huge[17] = 1; huge[18] = 0x86; huge[19] = 0xA0;
        huge[20] = 0; huge[21] = 1; huge[22] = 0x86; huge[23] = 0xA0;
        string hugePath = Path.Combine(bad, "huge.png");
        File.WriteAllBytes(hugePath, huge);
        True(Refused(hugePath) is "IMAGE_PIXEL_LIMIT" or "IMAGE_DATA_INVALID", "a picture claiming 10,000 M pixels is refused");
        Eq(0, Directory.GetFileSystemEntries(dir).Length, "nothing left in the output folder");

        // an object on a page that is not exported is ignored
        string ok = Path.Combine(dir, "ok.pdf");
        var stray = new PageObject("x", "no-such-page", Shape: "rect");
        Eq(1, new CollectionExporter(_engine, _algo).Export(items, [stray], new ExportOptions(), ok).Pages, "object on an unknown page ignored");

        var m = Model(2, 0);
        string page = m.Pages[0].Uid;
        Eq("BAD_ARGUMENT", Code(() => m.AddObject(new PageObject("a", "nowhere"))), "unknown page");
        Eq("BAD_ARGUMENT", Code(() => m.AddObject(new PageObject("a", page, Kind: "ink"))), "unknown kind");
        Eq("BAD_ARGUMENT", Code(() => m.AddObject(new PageObject("a", page, Shape: "star"))), "unknown shape");
        Eq("BAD_ARGUMENT", Code(() => m.AddObject(new PageObject("a", page, StrokeStyle: "wavy"))), "unknown stroke style");
        m.AddObject(new PageObject("a", page));
        Eq("BAD_ARGUMENT", Code(() => m.AddObject(new PageObject("a", page))), "id used twice");
        Eq("BAD_ARGUMENT", Code(() => m.UpdateObject(new PageObject("zzz", page))), "update of a missing object");
        True(!m.RemoveObject("zzz"), "remove of a missing object");
        Eq(1, m.Objects.Count, "one object after the refusals");

        // added after the Copilot review of the core (2026-11-17)
        Eq("BAD_ARGUMENT", Code(() => m.AddObject(new PageObject("n1", page, X: double.NaN))), "NaN position");
        Eq("BAD_ARGUMENT", Code(() => m.AddObject(new PageObject("n2", page, W: double.PositiveInfinity))), "infinite size");
        Eq("BAD_ARGUMENT", Code(() => m.AddObject(new PageObject("n3", page, Shape: "line", Points: [new(0, 0), new(double.NaN, 1)]))), "NaN point");
        Eq("BAD_ARGUMENT", Code(() => m.UpdateObject(new PageObject("a", page, StrokeWidth: double.NaN))), "NaN line width on update");
        Eq("BAD_ARGUMENT", Code(() => new PlanBuilder(_engine, _algo).Build(items, [new PageObject("n4", items[0].Uid, Y: double.NaN)], new ExportOptions())), "NaN object given to the plan builder");
        var shared = new List<ObjectPoint> { new(0, 0), new(1, 1) };
        m.AddObject(new PageObject("pts", page, Shape: "line", Points: shared));
        shared[1] = new ObjectPoint(0.5, 0.25);
        Eq(new ObjectPoint(1, 1), m.Objects.Single(o => o.Id == "pts").Points![1], "the document keeps its own copy of the points");
        m.RemoveObject("pts");
        m.Undo();
        Eq(new ObjectPoint(1, 1), m.Objects.Single(o => o.Id == "pts").Points![1], "and so does the undo history");
        m.RemoveObject("pts");

        // the same picture used many times is one plan item; a plan may not carry unlimited picture bytes
        string red = Path.Combine(_src42, "red.png");
        var many = Enumerable.Range(0, 40).Select(i => new PageObject("r" + i, items[0].Uid, Kind: "image", Path: red, X: 0.5, Y: 0.5, W: 0.2, H: 0.14)).ToList();
        var shareds = new PlanBuilder(_engine, _algo).Build(items, many, new ExportOptions()).Plan;
        Eq(2, shareds.Items.Count, "40 uses of one picture: the page and one picture item");
        Eq(40, shareds.Pages[0]!["Ops"]!.AsArray().Count, "40 operations");
        var distinct = Enumerable.Range(0, 60).Select(i => new PageObject("d" + i, items[0].Uid, Kind: "image", Path: red,
            X: 0.5, Y: 0.5, W: 1.5, H: 1.5, Angle: 1 + i)).ToList();
        Eq("BUILD_LIMIT", Code(() => new PlanBuilder(_engine, _algo).Build(items, distinct, new ExportOptions())), "60 large turned pictures exceed the picture budget");
        // a picture much finer than its box is made smaller before it goes into the plan
        string fine = Path.Combine(bad, "fine.png");
        File.WriteAllBytes(fine, File.ReadAllBytes(Path.Combine(_src, "tif_300.tif")).Length > 0 ? File.ReadAllBytes(Path.Combine(_src, "dpi_200.png")) : []);
        var small = new PlanBuilder(_engine, _algo).Build(items, [new PageObject("f", items[0].Uid, Kind: "image", Path: fine, W: 0.02, H: 0.02)], new ExportOptions()).Plan;
        int fineWidth = (int)Num(small.Pages[0]!["Ops"]![0]!["PixelWidth"]!);
        True(fineWidth < 360 && fineWidth >= 1, "a 360-pixel picture in a tiny box is reduced: " + fineWidth);

        var c = new PageObject("c", page, X: -3, Y: 7, W: 0.0001, H: 9, Opacity: 250).Clamped();
        Eq("0|1|0.006|1.5|100", string.Create(CultureInfo.InvariantCulture, $"{c.X}|{c.Y}|{c.W}|{c.H}|{c.Opacity}"), "clamped as the Tk version");
        m.AddObject(new PageObject("d", page, X: 5, W: 20));
        var stored = m.Objects.Single(o => o.Id == "d");
        Eq("1|1.5", string.Create(CultureInfo.InvariantCulture, $"{stored.X}|{stored.W}"), "the model stores clamped objects");
    }

    /// <summary>R11: every source and picture still has the SHA-256 it had when the reference was made.</summary>
    private static void R11()
    {
        foreach (string name in new[] { "shapes", "pictures", "order" }) Export(name);
        foreach (var (name, want) in _json42["sources"]!.AsObject())
            Eq((string)want!, Sha(File.ReadAllBytes(Path.Combine(_src42, name))), "unchanged: " + name);
        Measurements["r11_sources"] = _json42["sources"]!.AsObject().Count;
    }
}
