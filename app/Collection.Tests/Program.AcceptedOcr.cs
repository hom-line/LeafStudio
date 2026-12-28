using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Collection.Tests;

internal static partial class Program
{
    /// <summary>Records what the fake recogniser answered, in call order.</summary>
    private sealed class RecordingOcr(IOcrEngine inner) : IOcrEngine
    {
        public List<OcrResult> Results { get; } = [];
        public OcrResult Recognize(byte[] png, string languages)
        {
            var r = inner.Recognize(png, languages);
            Results.Add(r);
            return r;
        }
    }

    /// <summary>C17 (S4.8b2 contract, D247 A): lines the user checked in ③ (ExportOptions.AcceptedOcr) give the same
    /// hidden text operations as recognising at export time, with no recogniser and SearchableOcr off; a page that
    /// already has text gets nothing and is listed in PlanMetrics.SkippedOcrPages; without AcceptedOcr nothing changes.
    /// Also RegionOcrReply.Parse: crop-pixel boxes become page fractions, bad or missing boxes become null.</summary>
    private static void C17()
    {
        int pages = 0, skipped = 0;
        foreach (var sc in Scenarios())
        {
            if ((string)sc["ocr"]! != "fake") continue;
            string name = (string)sc["name"]!;
            var run = Do(sc, export: false);
            var items = run.Items;
            var recorder = new RecordingOcr(new FakeOcr());
            var options = new ExportOptions((string)sc["quality"]!, (bool)sc["raster_scans"]!, true);
            var live = new PlanBuilder(_engine, _algo, recorder).Build(items, options).Plan.Pages;
            Eq(items.Count, live.Count, name + " one plan page per item");

            var accepted = new Dictionary<string, OcrResult>();
            var withText = new List<string>();
            int next = 0;
            for (int i = 0; i < live.Count; i++)
            {
                var ops = live[i]!["Ops"] as JsonArray ?? [];
                if (ops.Count > 0) accepted[items[i].Uid] = recorder.Results[next++];
                else
                {
                    // export-time OCR skipped this page because it has text: a checked layer must be skipped too
                    accepted[items[i].Uid] = new OcrResult(100, 100, [new OcrLine("SHOULD NOT APPEAR", [10, 90, 90, 10], [10, 10, 30, 30], 0.9)]);
                    withText.Add(items[i].Uid);
                }
            }
            Eq(recorder.Results.Count, next, name + " every recognition used");

            var checkedOptions = options with { SearchableOcr = false, AcceptedOcr = accepted };
            var built = new PlanBuilder(_engine, _algo, null).Build(items, checkedOptions);
            var got = built.Plan.Pages;
            for (int i = 0; i < live.Count; i++)
                Eq((live[i]!["Ops"] as JsonArray ?? []).ToJsonString(), (got[i]!["Ops"] as JsonArray ?? []).ToJsonString(), $"{name} page {i} checked-layer operations");
            Eq(string.Join("|", withText), string.Join("|", built.Metrics.SkippedOcrPages), name + " skipped pages");
            pages += live.Count;
            skipped += withText.Count;

            var plain = new PlanBuilder(_engine, _algo, null).Build(items, options with { SearchableOcr = false });
            True(plain.Metrics.SkippedOcrPages.Count == 0 && plain.Plan.Pages.All(p => (p!["Ops"] as JsonArray ?? []).Count == 0), name + " no AcceptedOcr: no layer, nothing skipped");
        }
        True(pages >= 3, "pages checked: " + pages);
        Measurements["c17_pages"] = pages;
        Measurements["c17_skipped"] = skipped;

        var reply = RegionOcrReply.Parse(JsonNode.Parse("""
            {"text": "a b", "languages": "chi_tra+eng", "crop": [100, 200, 300, 100], "image": [1000, 2000],
             "lines": [{"text": "a", "confidence": 0.5, "box": [[0, 0], [300, 0], [300, 50], [0, 50]]},
                       {"text": "b", "confidence": 0.7, "box": [[5, 5], [5, 5], [5, 5], [5, 5]]},
                       {"text": "c", "confidence": 0.7, "box": [[0, 0], [1, 1]]}]}
            """)!.AsObject());
        Eq("a b", reply.Text, "region reply text");
        Eq(3, reply.Lines.Count, "region reply lines");
        var c = reply.Lines[0].Corners!;
        Near(0.1, c[0].X, "corner 0 x"); Near(0.1, c[0].Y, "corner 0 y");
        Near(0.4, c[2].X, "corner 2 x"); Near(0.125, c[2].Y, "corner 2 y");
        True(reply.Lines[1].Corners is null && reply.Lines[2].Corners is null, "empty or short box: no corners");
        var old = RegionOcrReply.Parse(JsonNode.Parse("""{"text": "a", "languages": "eng", "lines": [{"text": "a", "confidence": 1, "box": [[0,0],[9,0],[9,9],[0,9]]}]}""")!.AsObject());
        True(old.Lines.Count == 1 && old.Lines[0].Corners is null, "older service without crop/image: no corners");
    }

    /// <summary>C18 (S4.8b2 contract): DocumentModel.OcrLayers. Setting and removing are undo steps; the same layer
    /// again is no step; Apply changes objects and layers in ONE step; rotating or deleting a page drops its layer in
    /// that step and undo brings it back; a duplicated page has none; bad layers are BAD_ARGUMENT with nothing changed.</summary>
    private static void C18()
    {
        var m = new DocumentModel();
        m.Load([new PageItem("A", "image", "a.png"), new PageItem("B", "image", "b.png")], []);
        var result = new OcrResult(200, 100, [new OcrLine("LINE", [10, 90, 90, 10], [10, 10, 30, 30], 0.9)]);
        var layer = new PageOcrLayer("A", "v1", "chi_tra+eng", result);
        True(m.SetOcrLayer(layer) && m.CanUndo && m.OcrLayers["A"] == layer, "set is a step");
        True(!m.SetOcrLayer(layer), "the same layer again: no step");
        True(m.Undo() && m.OcrLayers.Count == 0 && m.Redo() && m.OcrLayers["A"] == layer, "undo / redo the layer");

        Eq("BAD_ARGUMENT", Code(() => m.SetOcrLayer(layer with { PageUid = "Z" })), "unknown page");
        Eq("BAD_ARGUMENT", Code(() => m.SetOcrLayer(layer with { Result = result with { Width = 0 } })), "empty picture");
        Eq("BAD_ARGUMENT", Code(() => m.SetOcrLayer(layer with { Result = new OcrResult(9, 9, [new OcrLine("x", [1, 2, 3], [1, 2, 3, 4], 1)]) })), "three corners");
        Eq("BAD_ARGUMENT", Code(() => m.SetOcrLayer(layer with { Result = new OcrResult(9, 9, [new OcrLine("x", [1, 2, double.NaN, 4], [1, 2, 3, 4], 1)]) })), "NaN corner");
        Eq("BAD_ARGUMENT", Code(() => m.Apply([], [], [], [layer with { PageUid = "B" }], ["B"])), "a page twice across the lists");
        Eq("BAD_ARGUMENT", Code(() => m.Apply([], [], [], [], ["B"])), "removing a layer that is not there");
        True(m.OcrLayers.Count == 1, "refusals change nothing");

        var text = new PageObject("t1", "A", Kind: "text");
        var layer2 = layer with { ContentVersion = "v2" };
        int before = UndoDepth(m);
        True(m.Apply([], [], [text], [layer2], []), "objects and layer together");
        Eq(before + 1, UndoDepth(m), "one step");
        True(m.Undo() && m.OcrLayers["A"] == layer && m.Objects.Count == 0, "one undo restores both");
        m.Redo();

        True(!m.RemoveOcrLayer("B") && m.RemoveOcrLayer("A") && m.OcrLayers.Count == 0, "remove");
        m.Undo();
        var copies = m.Duplicate(["A"]);
        True(copies.Count == 1 && !m.OcrLayers.ContainsKey(copies[0]) && m.OcrLayers.ContainsKey("A"), "a copy has no layer");
        m.Transform(["A"], 90);
        True(!m.OcrLayers.ContainsKey("A"), "rotating drops the layer");
        m.Undo();
        True(m.OcrLayers["A"] == layer2, "undo of the rotation brings it back");
        m.Delete(["A"]);
        True(!m.OcrLayers.ContainsKey("A"), "deleting drops the layer");
        m.Undo();
        True(m.OcrLayers.ContainsKey("A"), "undo of the delete brings it back");
        m.Load([new PageItem("C", "image", "c.png")], []);
        True(m.OcrLayers.Count == 0, "a new document has no layers");
    }

    private static int UndoDepth(DocumentModel m)
    {
        int n = 0;
        while (m.Undo()) n++;
        for (int i = 0; i < n; i++) m.Redo();
        return n;
    }
}
