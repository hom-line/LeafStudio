using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;

namespace DuplexScanPDF.Collection.Tests;

/// <summary>S4.3b W1-W10 (S4_3B_PDF_TOOLS_SPEC 6.1): saving annotations into a PDF, review replies, forms and the
/// Courier text edit, against what tools/s43b_reference.py recorded from the Tk version's own code
/// (--reference43b &lt;folder&gt;). W5-W10 use the real engine and the engine's test PDFs (read only; BLOCKED without them).
/// Written by Claude before the implementation was checked; the thresholds are the spec's and fixed.</summary>
internal static partial class Program
{
    private const double PictureCentreLimit = 0.01;   // W4: centre of a FreeText picture, as a share of the page width
    private const double PictureOverlapLimit = 0.80;  // W4: shared area of the pictures' boxes

    private static string _ref43b = "";
    private static JsonObject _json43b = [];

    private static (string Name, Action Body)[] PdfToolTests() =>
    [
        ("W1-document-source", W1),
        ("W2-annotation-changes", W2),
        ("W3-refusals-and-messages", W3),
        ("W4-freetext-pictures", W4),
        ("W5-save-annotations-engine", W5),
        ("W6-review-list-and-replies", W6),
        ("W7-form-fill", W7),
        ("W8-form-refusals", W8),
        ("W9-courier-text-edit", W9),
        ("W10-nothing-left-on-failure", W10),
        ("W11-review-checks-stand-in-engine", W11),
    ];

    /// <summary>An engine that records what PdfTools sends with WmApply (so W5-W9 compare it with the Tk version's
    /// requests) and lets a test break a step.</summary>
    private sealed class RecordingEngine(IPdfWmEngine inner) : IPdfWmEngine
    {
        public List<(string Command, JsonObject Payload, IReadOnlyDictionary<string, WmPicture>? Pictures)> Sent { get; } = [];
        public Func<JsonObject, JsonObject>? BreakAnnotations;
        public Action<string>? AfterApply;
        public PdfFacts Inspect(string pdfPath) => inner.Inspect(pdfPath);
        public RenderedPage Render(string pdfPath, int page, int width, int height) => inner.Render(pdfPath, page, width, height);
        public JsonObject AnnotationPage(string pdfPath, int page, int offset = 0, int limit = 100)
        {
            var r = inner.AnnotationPage(pdfPath, page, offset, limit);
            return BreakAnnotations is null ? r : BreakAnnotations(r);
        }
        public JsonObject PageObjectBatch(string pdfPath, int page, int offset = 0, int limit = 100) => inner.PageObjectBatch(pdfPath, page, offset, limit);
        public IReadOnlyList<JsonObject> FormFields(string pdfPath, int pages) => inner.FormFields(pdfPath, pages);
        public JsonObject ReviewInspect(string pdfPath, JsonObject job) => inner.ReviewInspect(pdfPath, job);
        public JsonObject WmApply(string command, string original, string output, JsonObject payload,
            IReadOnlyDictionary<string, WmPicture>? pictures = null, CancellationToken cancel = default)
        {
            Sent.Add((command, (JsonObject)payload.DeepClone(), pictures));
            var r = inner.WmApply(command, original, output, payload, pictures, cancel);
            AfterApply?.Invoke(original);
            return r;
        }
    }

    // S6.83i2 (the user 2026-12-25): W5-W10 use the test files of tests/fixtures/s83i2 and Leaf's own answers there
    private static string Fixtures43b()
    {
        if (_s83.Length > 0) return Path.Combine(_s83, "src");          // S6.83i2: the new test files
        string dir = Environment.GetEnvironmentVariable("DSP_ENGINE_FIXTURES") is { Length: > 0 } env ? env : (string)_json43b["fixtures"]!;
        if (!Directory.Exists(dir)) throw new OldEnvironment("engine test PDFs: " + dir);
        return dir;
    }

    /// <summary>A copy of an engine test PDF in this run's temp folder (its SHA-256 must be the one the reference recorded).</summary>
    private static string Fixture43b(string name, string? sha = null, string? asName = null)
    {
        string src = Path.Combine(Fixtures43b(), name);
        if (!File.Exists(src)) throw new Blocked("engine test PDF missing: " + name);
        string dst = Path.Combine(NewDir("w-" + Guid.NewGuid().ToString("N")[..8]), asName ?? name);
        File.Copy(src, dst);
        if (sha is not null) Eq(sha, FileSha(dst), name + " is the PDF the reference used");
        return dst;
    }

    private static string FileSha(string path) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));

    private static bool StartsWithFile(string path, string prefix)
    {
        byte[] a = File.ReadAllBytes(prefix), b = File.ReadAllBytes(path);
        return b.Length >= a.Length && b.AsSpan(0, a.Length).SequenceEqual(a);
    }

    private static PageObject Object43b(JsonNode fields)
    {
        var copy = fields.DeepClone().AsObject();
        string id = (string)copy["id"]!;
        copy.Remove("id");
        return Apply(new PageObject(id, "p"), copy);
    }

    private static Dictionary<int, IReadOnlyList<PageObject>> ByPage43b(JsonNode node) =>
        node.AsObject().ToDictionary(kv => int.Parse(kv.Key, System.Globalization.CultureInfo.InvariantCulture),
            kv => (IReadOnlyList<PageObject>)kv.Value!.AsArray().Select(f => Object43b(f!)).ToList());

    /// <summary>Changes compared as JSON (numbers within 0.01 point); a FreeText drawn as a picture is compared without
    /// its Rect (the picture comes from Skia instead of Pillow, E-D3 / D77; W4 checks the Rect); review replies without
    /// their random Id.</summary>
    private static void SameChanges(JsonNode want, JsonNode got, ICollection<string> pictureIds, string what, bool ignoreIds = false)
    {
        var w = want.DeepClone().AsArray();
        var g = got.DeepClone().AsArray();
        Eq(w.Count, g.Count, what + " count");
        for (int i = 0; i < w.Count; i++)
        {
            var ws = w[i]!["Spec"]!.AsObject();
            var gs = g[i]!["Spec"]!.AsObject();
            if (pictureIds.Contains((string)ws["Id"]!)) { ws.Remove("Rect"); gs.Remove("Rect"); }
            if (ignoreIds) { ws.Remove("Id"); gs.Remove("Id"); }
        }
        SameJson(w, g, what);
    }

    private static (double Centre, double Overlap) RectAgreement(JsonNode want, JsonNode got, double pageWidth)
    {
        double[] a = [Num(want["X"]!), Num(want["Y"]!), Num(want["X"]!) + Num(want["Width"]!), Num(want["Y"]!) + Num(want["Height"]!)];
        double[] b = [Num(got["X"]!), Num(got["Y"]!), Num(got["X"]!) + Num(got["Width"]!), Num(got["Y"]!) + Num(got["Height"]!)];
        double centre = Math.Max(Math.Abs((a[0] + a[2]) / 2 - (b[0] + b[2]) / 2), Math.Abs((a[1] + a[3]) / 2 - (b[1] + b[3]) / 2)) / pageWidth;
        double ix = Math.Max(0, Math.Min(a[2], b[2]) - Math.Max(a[0], b[0])), iy = Math.Max(0, Math.Min(a[3], b[3]) - Math.Max(a[1], b[1]));
        double overlap = ix * iy / Math.Max((a[2] - a[0]) * (a[3] - a[1]), (b[2] - b[0]) * (b[3] - b[1]));
        return (centre, overlap);
    }

    private static string WmCode(Action action)
    {
        try { action(); return "OK"; }
        catch (WmException ex) { return ex.Code; }
        catch (WmRefusedException) { return "REFUSED"; }
    }

    private static List<string> Leftovers(string folder) =>
        Directory.EnumerateFiles(folder).Where(f => f.EndsWith(".tmp.pdf", StringComparison.OrdinalIgnoreCase)).ToList();

    // ------------------------------------------------------------------ W1
    /// <summary>W1: wm.document_source on 20 documents. Known difference: a page turned by 180 degrees (the Tk version
    /// lets it through because it tests page_rotation % 4 on degrees; we refuse any rotation).</summary>
    private static void W1()
    {
        int n = 0;
        foreach (var c in _json43b["w1"]!.AsArray())
        {
            var pages = c!["pages"]!.AsArray().Select((p, i) => new PageItem("u" + i, (string)p!["kind"]!, (string)p["path"]!,
                (int)p["pdf_page"]!, PageRotation: (int)p["page_rotation"]!, MirrorH: (bool)p["mirror_h"]!, MirrorV: (bool)p["mirror_v"]!)).ToList();
            string want = (string)c["code"]!, name = (string)c["name"]!;
            if (name == "rotated-180")
            {
                Eq("OK:a.pdf", want, "the Tk version's known gap (page_rotation % 4)");
                want = "WM_PAGES_TRANSFORMED";
            }
            string got;
            try { got = "OK:" + Path.GetFileName(PdfTools.DocumentSource(pages)); }
            catch (WmException ex) { got = ex.Code; }
            Eq(want, got, "document " + name);
            Eq(want.StartsWith("OK:", StringComparison.Ordinal) ? null : want, PdfTools.DocumentProblem(pages), "problem of " + name);
            n++;
        }
        Measurements["w1_cases"] = n;
    }

    // ------------------------------------------------------------------ W2-W4
    /// <summary>W2: annotation_changes for every object x angle x page size: the changes as JSON (numbers within 0.01).</summary>
    private static void W2()
    {
        int n = 0;
        foreach (var c in _json43b["w2"]!.AsArray())
        {
            var o = Object43b(c!["object"]!);
            double W = Num(c["w"]!), H = Num(c["h"]!);
            string what = $"W2 {n} ({o.Kind} {o.Shape} '{o.Text}', angle {o.Angle}, {W}x{H})";
            var made = WmPlan.AnnotationChanges([o], 0, W, H, "Tester");
            var pics = c["pictures"]!.AsObject().Select(kv => kv.Key).ToList();
            Eq(string.Join(",", pics.Order()), string.Join(",", made.Pictures.Keys.Order()), what + " pictures");
            foreach (var id in pics)
                Eq(made.Pictures[id].Width * made.Pictures[id].Height * 4, made.Pictures[id].Bgra.Length, what + " picture bytes");
            SameChanges(c["changes"]!, made.Changes, pics, what);
            Eq(c["refused"]!.ToJsonString(), new JsonArray(made.Refused.Select(r => (JsonNode)new JsonArray(r.Id, r.Why)).ToArray()).ToJsonString(), what + " refused");
            n++;
        }
        Measurements["w2_cases"] = n;
    }

    /// <summary>W3: refusal keys, refused lists, page_supported, and the message tables (Chinese and English).</summary>
    private static void W3()
    {
        var w3 = _json43b["w3"]!;
        foreach (var c in w3["objects"]!.AsArray())
        {
            var o = Object43b(c!["object"]!);
            string what = $"W3 {o.Kind} {o.Shape} '{o.Text}' fill '{o.Fill}' {o.Opacity}%";
            Eq((string?)c["refusal"], WmPlan.Refusal(o), what + " refusal");
            var made = WmPlan.AnnotationChanges([o], 0, 595.28, 841.89, "Tester");
            Eq(c["refused"]!.ToJsonString(), new JsonArray(made.Refused.Select(r => (JsonNode)new JsonArray(r.Id, r.Why)).ToArray()).ToJsonString(), what + " refused");
            Eq((int)c["changes"]!, made.Changes.Count, what + " changes");
        }
        foreach (var p in w3["pages"]!.AsArray())
            Eq((bool)p!["supported"]!, WmPlan.PageSupported(new PdfPageSize(595, 842, (int)p["facts"]!["rotation"]!)), "page_supported " + p["facts"]!.ToJsonString());
        foreach (var (table, lang, field) in new[] { ("messages", ShellText.Zh, "Zh"), ("messagesEn", ShellText.En, "En") })
        {
            var want = _json43b[table]!.AsObject();
            Eq(want.Count, WmMessages.Codes.Count, table + " count");
            foreach (var (code, text) in want) Eq((string)text!, WmMessages.Message(code, lang), $"{table} {code}");
        }
        foreach (var (key, text) in _json43b["refusedNames"]!.AsObject()) Eq((string)text!, WmMessages.RefusedName(key), "refused name " + key);
        foreach (var (key, text) in _json43b["refusedNamesEn"]!.AsObject()) Eq((string)text!, WmMessages.RefusedName(key, ShellText.En), "English refused name " + key);
        Eq("這個 PDF 的審閱資料有問題，不能寫入（REVIEW_WRITE_BLOCKED）", WmMessages.Error("REVIEW_WRITE_BLOCKED"), "WmError text");
        True(WmMessages.Error("REVIEW_WRITE_BLOCKED", "REVIEW_CATALOG_UNSUPPORTED").EndsWith("（REVIEW_WRITE_BLOCKED：REVIEW_CATALOG_UNSUPPORTED）", StringComparison.Ordinal), "WmError names the issue");
        Eq("UNKNOWN_CODE_X（UNKNOWN_CODE_X）", WmMessages.Error("UNKNOWN_CODE_X"), "unknown code shown as it is");
    }

    /// <summary>W4: the FreeText pictures (W2 and W5): centre within 1% of the page width, boxes share at least 80%.</summary>
    private static void W4()
    {
        double worstCentre = 0, worstOverlap = 1;
        int n = 0;
        void Check(JsonNode wantSpec, JsonNode gotSpec, double W, string what)
        {
            var (centre, overlap) = RectAgreement(wantSpec["Rect"]!, gotSpec["Rect"]!, W);
            worstCentre = Math.Max(worstCentre, centre);
            worstOverlap = Math.Min(worstOverlap, overlap);
            True(centre <= PictureCentreLimit, $"{what}: centre off by {centre:P2}; want {wantSpec["Rect"]!.ToJsonString()}, got {gotSpec["Rect"]!.ToJsonString()}");
            True(overlap >= PictureOverlapLimit, $"{what}: boxes share {overlap:P1}; want {wantSpec["Rect"]!.ToJsonString()}, got {gotSpec["Rect"]!.ToJsonString()}");
            n++;
        }
        foreach (var c in _json43b["w2"]!.AsArray())
        {
            if (c!["pictures"]!.AsObject().Count == 0) continue;
            var o = Object43b(c["object"]!);
            double W = Num(c["w"]!), H = Num(c["h"]!);
            var made = WmPlan.AnnotationChanges([o], 0, W, H, "Tester");
            Check(c["changes"]![0]!["Spec"]!, made.Changes[0]!["Spec"]!, W, $"W4 '{o.Text}' angle {o.Angle} {W}x{H}");
        }
        var w5 = _json43b["w5"]!;
        var byPage = ByPage43b(w5["objects"]!);
        var wantChanges = w5["sent"]![0]!["payload"]!["Review"]!["Changes"]!.AsArray();
        var pictureIds = w5["sent"]![0]!["pictures"]!.AsObject().Select(kv => kv.Key).ToHashSet();
        var sizes = _engine.Inspect(Path.Combine(_ref43b, "pdf", (string)w5["output"]!)).PageSizes;
        foreach (var (page, objects) in byPage)
        {
            var made = WmPlan.AnnotationChanges(objects, page, sizes[page].Width, sizes[page].Height, "Tester");
            foreach (var g in made.Changes)
            {
                string id = (string)g!["Spec"]!["Id"]!;
                if (!pictureIds.Contains(id)) continue;
                Check(wantChanges.Single(w => (string)w!["Spec"]!["Id"]! == id)!["Spec"]!, g["Spec"]!, sizes[page].Width, "W5 picture " + id[^4..]);
            }
        }
        Measurements["w4_pictures"] = n;
        Measurements["w4_worst_centre_share"] = Math.Round(worstCentre, 5);
        Measurements["w4_worst_overlap"] = Math.Round(worstOverlap, 4);
        True(n >= 10, "W4 checked at least 10 pictures");
    }

    // ------------------------------------------------------------------ W5
    /// <summary>W5: save_annotations with the real engine on gen-a5-source.pdf: every object read back, the original
    /// unchanged, the new file starts with the original bytes, the request matches the Tk version's, and the pages
    /// render within 6 per channel (mean) of the Tk version's new file.</summary>
    private static void W5()
    {
        var w5 = Ans83("w5");          // S6.83i2: Leaf's own answer on the new test file
        string src = Fixture43b((string)w5["fixture"]!, (string)w5["sha256"]!);
        string output = Path.Combine(Path.GetDirectoryName(src)!, "out.pdf");
        var rec = new RecordingEngine(_engine);
        var tools = new PdfTools(rec);
        var report = PdfTools.WriteNew(src, output, tmp => tools.SaveAnnotations(src, tmp, ByPage43b(w5["objects"]!), "Tester"));
        Eq((int)w5["report"]!["annotations"]!, (int)report["annotations"]!, "annotations written");
        Eq((int)w5["report"]!["pictures"]!, (int)report["pictures"]!, "pictures");
        True(report["readBack"]!.AsArray().All(r => (bool)r!["ok"]!), "every annotation read back");
        Eq((string)w5["sha256"]!, FileSha(src), "original unchanged");
        Eq((string)report["originalSha256Before"]!, (string)report["originalSha256After"]!, "report: original before = after");
        Eq(FileSha(output), (string)report["outputSha256"]!, "report: output SHA-256");
        True(StartsWithFile(output, src), "the new file starts with the original bytes (incremental revision)");
        Eq(0, Leftovers(Path.GetDirectoryName(src)!).Count, "no temporary file left");
        Eq(1, rec.Sent.Count, "one engine write");
        Eq("review-apply", rec.Sent[0].Command, "command");
        var want = w5["sent"]![0]!;
        var pics = want["pictures"]!.AsObject().Select(kv => kv.Key).ToList();
        Eq(string.Join(",", pics.Order()), string.Join(",", (rec.Sent[0].Pictures ?? new Dictionary<string, WmPicture>()).Keys.Order()), "picture ids");
        SameChanges(want["payload"]!["Review"]!["Changes"]!, rec.Sent[0].Payload["Review"]!["Changes"]!, pics, "review-apply changes");
        Eq("Apply", (string)rec.Sent[0].Payload["Review"]!["Action"]!, "review action");
        string tk = AnswerPdf((string)w5["output"]!);
        double worst = 0;
        for (int p = 0; p < (int)w5["pages"]!; p++)
        {
            var size = _engine.Inspect(tk).PageSizes[p];
            int w = (int)Math.Ceiling(size.Width - 0.001), h = (int)Math.Ceiling(size.Height - 0.001);
            double mean = MeanDiff(_engine.Render(tk, p, w, h).Bgra, _engine.Render(output, p, w, h).Bgra);
            worst = Math.Max(worst, mean);
            True(mean <= RenderMeanLimit, $"W5 page {p} mean difference {mean:0.000} > {RenderMeanLimit}");
        }
        Measurements["w5_worst_mean"] = Math.Round(worst, 3);
    }

    // ------------------------------------------------------------------ W6
    /// <summary>W6: the review list of the engine's review fixture (rows, total, author filter) and a reply plus the five
    /// states on the Tk version's W5 output: read back, request as the Tk version's (ids aside).</summary>
    private static void W6()
    {
        var w6 = Ans83("w6");
        string listed = Fixture43b((string)w6["fixture"]!, (string)w6["sha256"]!);
        var tools = new PdfTools(_engine);
        var doc = tools.ReviewAll(listed);
        string[] keys = ["Name", "Page", "Subtype", "Author", "Contents", "Parent", "State", "StateModel"];
        var rows = new JsonArray(doc["Annotations"]!.AsArray().Select(a => (JsonNode)new JsonObject(keys.Select(k =>
            new KeyValuePair<string, JsonNode?>(k, a![k]?.DeepClone())))).ToArray());
        SameJson(w6["rows"], rows, "review rows");
        Eq((int?)w6["total"], (int?)doc["Total"], "review total");
        if ((string?)w6["authorFilter"] is { } author)
            Eq((int?)w6["authorFilterTotal"], (int?)tools.ReviewList(listed, author: author)["Total"], "rows of author " + author);
        string src = Path.Combine(NewDir("w6-" + Guid.NewGuid().ToString("N")[..8]), "thread.pdf");
        File.Copy(AnswerPdf((string)w6["replySource"]!), src);
        string before = FileSha(src);
        int i = 0;
        foreach (var r in w6["replies"]!.AsArray())
        {
            var rec = new RecordingEngine(_engine);
            var t = new PdfTools(rec);
            string output = Path.Combine(Path.GetDirectoryName(src)!, $"reply-{i}.pdf");
            string? state = (string?)r!["state"];
            var report = PdfTools.WriteNew(src, output, tmp => t.ReviewReply(src, tmp, (string)w6["root"]!, (int)w6["rootPage"]!, (string)r["text"]!, "Tester", state));
            Eq((int)r["report"]!["replies"]!, (int)report["replies"]!, $"reply {i} changes");
            Eq(report["readBack"]!.AsArray().Count, (int)report["replies"]!, $"reply {i} read back");
            True(StartsWithFile(output, src), $"reply {i} is an incremental revision");
            SameChanges(r["sent"]![0]!["payload"]!["Review"]!["Changes"]!, rec.Sent[0].Payload["Review"]!["Changes"]!, [], $"reply {i} changes", ignoreIds: true);
            i++;
        }
        Eq(before, FileSha(src), "reply source unchanged");
        Eq("WM_NOTHING_TO_WRITE", WmCode(() => tools.ReviewReply(src, Path.Combine(Path.GetDirectoryName(src)!, "x.pdf"), "n", 0, "  ", "Tester")), "empty reply");
        Eq("REVIEW_AUTHOR_REQUIRED", WmCode(() => tools.ReviewReply(src, Path.Combine(Path.GetDirectoryName(src)!, "x.pdf"), "n", 0, "hi", "")), "no author");
    }

    // ------------------------------------------------------------------ W7, W8
    private static JsonNode FormRowsJson(IReadOnlyList<FormRow> rows) => new JsonArray(rows.Select(r => (JsonNode)new JsonObject
    {
        ["name"] = r.Name, ["kind"] = r.Kind, ["value"] = r.Value, ["page"] = r.Page, ["index"] = r.Index,
        ["options"] = new JsonArray(r.Options.Select(o => (JsonNode)JsonValue.Create(o)!).ToArray()),
        ["widgets"] = new JsonArray(r.Widgets.Select(w => (JsonNode)new JsonObject { ["page"] = w.Page, ["index"] = w.Index, ["export"] = w.Export }).ToArray()),
        ["fillable"] = r.Fillable, ["reason"] = r.Reason,
    }).ToArray());

    /// <summary>W7: form_widgets and form_fill on gen-a5b-form.pdf: rows, changes and request as the Tk version's;
    /// read back: the new values, other fields unchanged; the report has no values (S4_3B 7).</summary>
    private static void W7()
    {
        var w7 = Ans83("w7");
        string src = Fixture43b((string)w7["fixture"]!, (string)w7["sha256"]!, "表單.pdf");
        var rec = new RecordingEngine(_engine);
        var tools = new PdfTools(rec);
        var rows = tools.FormWidgets(src);
        SameJson(w7["rows"], FormRowsJson(rows), "form rows");
        var byName = rows.ToDictionary(r => r.Name);
        var changes = w7["changes"]!.AsArray().Select(c => PdfTools.FormChangeFor(byName[(string)c!["name"]!], (string)c["value"]!)).ToList();
        SameJson(w7["changes"], new JsonArray(changes.Select(c => (JsonNode)new JsonObject
        {
            ["name"] = c.Name, ["page"] = c.Page, ["index"] = c.Index, ["expected"] = c.Expected, ["value"] = c.Value,
        }).ToArray()), "form changes");
        string output = Path.Combine(Path.GetDirectoryName(src)!, "表單_填寫.pdf");
        var report = PdfTools.WriteNew(src, output, tmp => tools.FormFill(src, tmp, changes));
        SameJson(w7["sent"]![0]!["payload"], rec.Sent[0].Payload, "form-apply request");
        var after = new JsonArray(tools.FormWidgets(output).Select(r => (JsonNode)new JsonObject { ["name"] = r.Name, ["value"] = r.Value }).ToArray());
        SameJson(w7["after"], after, "values after filling");
        Eq((string)w7["sha256"]!, FileSha(src), "original unchanged");
        True(StartsWithFile(output, src), "incremental revision");
        Eq((int)w7["report"]!["fields"]!, (int)report["fields"]!, "fields");
        string json = report.ToJsonString();
        True(!json.Contains("Lin Caf", StringComparison.Ordinal) && !json.Contains("Second page", StringComparison.Ordinal) && !json.Contains("\"before\"", StringComparison.Ordinal),
            "the report keeps no typed values");
        Eq("FORM_VALUE_UNCHANGED", WmCode(() => tools.FormFill(src, output + ".x.pdf", [changes[0] with { Value = changes[0].Expected }])), "unchanged value");
        Eq("FORM_VALUE_INVALID", WmCode(() => tools.FormFill(src, output + ".x.pdf", [changes[0] with { Value = "a\u0001b" }])), "control character");
        Eq("FORM_VALUE_TOO_LONG", WmCode(() => tools.FormFill(src, output + ".x.pdf", [changes[0] with { Value = new string('a', 1025) }])), "too long");
        Eq("FORM_FIELD_DUPLICATE", WmCode(() => tools.FormFill(src, output + ".x.pdf", [changes[0], changes[0]])), "duplicate");
        Eq("FORM_NOTHING_CHANGED", WmCode(() => tools.FormFill(src, output + ".x.pdf", [])), "nothing");
        Eq("FORM_OPTION_UNKNOWN", WmCode(() => PdfTools.FormChangeFor(rows.First(r => r.Kind == "RadioButton"), "Z")), "unknown radio option");
    }

    /// <summary>W8: forms the engine refuses (missing glyphs, unsupported font, actions, XFA, signed): same code, nothing left, original unchanged.</summary>
    private static void W8()
    {
        var tools = new PdfTools(_engine);
        int i = 0;
        foreach (var c in Ans83("w8").AsArray())
        {
            string src = Fixture43b((string)c!["fixture"]!, (string)c["sha256"]!, $"w8-{i}.pdf");
            string output = Path.Combine(Path.GetDirectoryName(src)!, $"w8-out-{i}.pdf");
            string code = WmCode(() =>
            {
                var rows = tools.FormWidgets(src).ToDictionary(r => r.Name);
                if (c["rows"] is JsonArray want) SameJson(want, FormRowsJson(rows.Values.ToList()), $"w8 {i} rows");
                var changes = c["values"]!.AsObject().Select(kv => PdfTools.FormChangeFor(rows[kv.Key], (string)kv.Value!)).ToList();
                PdfTools.WriteNew(src, output, tmp => tools.FormFill(src, tmp, changes));
            });
            Eq((string)c["code"]!, code, $"w8 {c["fixture"]} {c["values"]!.ToJsonString()}");
            True(!File.Exists(output), $"w8 {i}: no output left");
            Eq(0, Leftovers(Path.GetDirectoryName(src)!).Count, $"w8 {i}: no temporary file left");
            Eq((string)c["sha256"]!, FileSha(src), $"w8 {i}: original unchanged");
            i++;
        }
    }

    // ------------------------------------------------------------------ W9
    /// <summary>W9: text_objects and text_edit on the Courier fixture; refusals (rotated, Helvetica, annotated, stale,
    /// too long, not ASCII, unchanged) have the Tk version's codes and leave nothing.</summary>
    private static void W9()
    {
        var w9 = Ans83("w9");
        string src = Fixture43b((string)w9["fixture"]!, (string)w9["sha256"]!, "原稿.pdf");
        var rec = new RecordingEngine(_engine);
        var tools = new PdfTools(rec);
        static JsonNode Rows(IReadOnlyList<TextObjectRow> rows) => new JsonArray(rows.Select(r => (JsonNode)new JsonObject
        {
            ["index"] = r.Index, ["text"] = r.Text, ["font"] = r.Font,
            ["bounds"] = new JsonArray(r.Bounds.Select(b => (JsonNode)JsonValue.Create(b)!).ToArray()), ["editable"] = r.Editable,
        }).ToArray());
        SameJson(w9["objects"], Rows(tools.TextObjects(src, 0)), "text objects");
        string output = Path.Combine(Path.GetDirectoryName(src)!, "原稿_修改.pdf");
        var report = PdfTools.WriteNew(src, output, tmp => tools.TextEdit(src, tmp, 0, 0, "HELLO COURIER", "HELLO DSP 2026"));
        SameJson(w9["sent"]![0]!["payload"], rec.Sent[0].Payload, "text-edit request");
        SameJson(w9["after"], Rows(tools.TextObjects(output, 0)), "text objects after the edit");
        Eq((string)w9["sha256"]!, FileSha(src), "original unchanged");
        True(StartsWithFile(output, src), "incremental revision");
        True(!report.ToJsonString().Contains("HELLO", StringComparison.Ordinal), "the report keeps no text");
        int i = 0;
        foreach (var c in w9["refusals"]!.AsArray())
        {
            string s = Fixture43b((string)c!["fixture"]!, (string)c["sha256"]!, $"w9-{i}.pdf");
            string target = Path.Combine(Path.GetDirectoryName(s)!, $"w9-out-{i}.pdf");
            string code = WmCode(() => PdfTools.WriteNew(s, target, tmp => tools.TextEdit(s, tmp, 0, 0, (string)c["expected"]!, (string)c["replacement"]!)));
            Eq((string)c["code"]!, code, $"w9 {c["fixture"]} '{c["expected"]}' -> '{c["replacement"]}'");
            True(!File.Exists(target), $"w9 {i}: no output left");
            Eq(0, Leftovers(Path.GetDirectoryName(s)!).Count, $"w9 {i}: no temporary file left");
            Eq((string)c["sha256"]!, FileSha(s), $"w9 {i}: original unchanged");
            i++;
        }
    }

    // ------------------------------------------------------------------ W10
    /// <summary>W10: refused sources (signed, 33 pages, password, encrypted, unsupported catalog) and every failure the
    /// write can meet (destination exists, output name, cancel, read-back mismatch, original changed meanwhile, output
    /// changed): the output does not exist, no temporary file is left, the original keeps its SHA-256.</summary>
    private static void W10()
    {
        var tools = new PdfTools(_engine);
        PageObject Rect() => new(Guid.NewGuid().ToString("N"), "p", "shape", "rect", X: .5, Y: .5, W: .1, H: .1);
        foreach (var c in Ans83("w10").AsArray())
        {
            string src = Fixture43b((string)c!["fixture"]!, (string)c["sha256"]!);
            string target = Path.Combine(Path.GetDirectoryName(src)!, "out-" + c["fixture"]);
            string code = "OK", detail = "";
            try { PdfTools.WriteNew(src, target, tmp => tools.SaveAnnotations(src, tmp, new Dictionary<int, IReadOnlyList<PageObject>> { [0] = [Rect()] })); }
            catch (WmException ex) { code = ex.Code; detail = ex.Detail; }
            Eq((string)c["code"]!, code, "w10 " + c["fixture"]);
            if (((string?)c["detail"])?.Length > 0) True(detail.Contains((string)c["detail"]!, StringComparison.Ordinal), $"w10 {c["fixture"]} detail '{detail}'");
            True(!File.Exists(target), $"w10 {c["fixture"]}: no output left");
            Eq(0, Leftovers(Path.GetDirectoryName(src)!).Count, $"w10 {c["fixture"]}: no temporary file left");
            Eq((string)c["sha256"]!, FileSha(src), $"w10 {c["fixture"]}: original unchanged");
        }
        string good = Fixture43b((string)Ans83("w5")["fixture"]!, (string)Ans83("w5")["sha256"]!);
        string dir = Path.GetDirectoryName(good)!, sha = FileSha(good);
        var one = new Dictionary<int, IReadOnlyList<PageObject>> { [0] = [Rect()] };
        void NothingLeft(string target, string what)
        {
            True(!File.Exists(target), what + ": no output");
            Eq(0, Leftovers(dir).Count, what + ": no temporary file");
            Eq(sha, FileSha(good), what + ": original unchanged");
        }
        string exists = Path.Combine(dir, "exists.pdf");
        File.WriteAllText(exists, "keep");
        Eq("DESTINATION_EXISTS", WmCode(() => PdfTools.WriteNew(good, exists, tmp => tools.SaveAnnotations(good, tmp, one))), "destination exists");
        Eq("keep", File.ReadAllText(exists), "the existing file is not touched");
        Eq("WM_OUTPUT_NOT_PDF", WmCode(() => PdfTools.WriteNew(good, Path.Combine(dir, "a.txt"), tmp => tools.SaveAnnotations(good, tmp, one))), "not .pdf");
        Eq("WM_OUTPUT_IS_ORIGINAL", WmCode(() => PdfTools.WriteNew(good, good, tmp => tools.SaveAnnotations(good, tmp, one))), "the original");
        Eq("WM_NOTHING_TO_WRITE", WmCode(() => PdfTools.WriteNew(good, Path.Combine(dir, "e.pdf"), tmp => tools.SaveAnnotations(good, tmp, new Dictionary<int, IReadOnlyList<PageObject>>()))), "nothing");
        NothingLeft(Path.Combine(dir, "e.pdf"), "nothing to write");
        Eq("WM_PAGES_CHANGED", WmCode(() => tools.SaveAnnotations(good, Path.Combine(dir, "p.pdf"), one, expectedPages: 99)), "page count differs");
        Eq("ANNOT_PAGE_INDEX", WmCode(() => tools.SaveAnnotations(good, Path.Combine(dir, "p.pdf"), new Dictionary<int, IReadOnlyList<PageObject>> { [40] = [Rect()] })), "page index");
        var mosaic = new PageObject(Guid.NewGuid().ToString("N"), "p", "mosaic", Brush: "mosaic");
        try { tools.SaveAnnotations(good, Path.Combine(dir, "m.pdf"), new Dictionary<int, IReadOnlyList<PageObject>> { [0] = [Rect(), mosaic] }); throw new InvalidOperationException("mosaic not refused"); }
        catch (WmRefusedException ex) { Eq($"0/{mosaic.Id}/mosaic", string.Join(";", ex.Refused.Select(r => $"{r.Page}/{r.ObjectId}/{r.Why}")), "refused list"); }
        NothingLeft(Path.Combine(dir, "m.pdf"), "refused");

        string cancelled = Path.Combine(dir, "cancel.pdf");
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            try { PdfTools.WriteNew(good, cancelled, tmp => tools.SaveAnnotations(good, tmp, one, cancel: cts.Token)); throw new InvalidOperationException("not cancelled"); }
            catch (OperationCanceledException) { }
        }
        NothingLeft(cancelled, "cancel");

        var broken = new RecordingEngine(_engine)
        {
            BreakAnnotations = r =>
            {
                var c = (JsonObject)r.DeepClone();
                foreach (var e in c["Entries"] as JsonArray ?? []) if (e is JsonObject o) o["Content"] = "changed";
                return c;
            },
        };
        string mismatch = Path.Combine(dir, "mismatch.pdf");
        Eq("WM_READBACK_FAILED", WmCode(() => PdfTools.WriteNew(good, mismatch, tmp => new PdfTools(broken).SaveAnnotations(good, tmp,
            new Dictionary<int, IReadOnlyList<PageObject>> { [0] = [new PageObject(Guid.NewGuid().ToString("N"), "p", "text", X: .5, Y: .5, W: .4, H: .08, Text: "Read me")] }))), "read-back mismatch");
        NothingLeft(mismatch, "read-back mismatch");

        string changed = Path.Combine(dir, "changed.pdf");
        string victim = Path.Combine(dir, "victim.pdf");
        File.Copy(good, victim);
        var touching = new RecordingEngine(_engine) { AfterApply = path => File.AppendAllText(path, "\n% changed meanwhile\n") };
        Eq("SOURCE_CHANGED", WmCode(() => PdfTools.WriteNew(victim, changed, tmp => new PdfTools(touching).SaveAnnotations(victim, tmp, one))), "original changed meanwhile");
        True(!File.Exists(changed) && Leftovers(dir).Count == 0, "original changed: nothing left");

        string lied = Path.Combine(dir, "lied.pdf");
        Eq("OUTPUT_CHANGED", WmCode(() => PdfTools.WriteNew(good, lied, tmp =>
        {
            var r = tools.SaveAnnotations(good, tmp, one);
            r["outputSha256"] = new string('0', 64);
            return r;
        })), "output changed");
        NothingLeft(lied, "output changed");
    }
}
