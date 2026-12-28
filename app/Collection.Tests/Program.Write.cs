using System.Text.Json.Nodes;
using DuplexScanPDF.Notes.Engine;

namespace DuplexScanPDF.Collection.Tests;

/// <summary>2026-11-17 S4.1 follow-up (user: "S4.1 請幫我修復"): the large raw export (SAVE_FAILED) and a cancel
/// that arrives while the engine writes. See CollectionExporter.Write.cs.</summary>
internal static partial class Program
{
    private static IEnumerable<(string Name, Action Body)> WriteTests() =>
    [
        ("C15-large-raw-export-in-parts", C15),
        ("C16-cancel-while-writing", C16),
    ];

    /// <summary>A scan-like 1000×1400 PNG (white page, noisy dark lines) at <paramref name="path"/>.</summary>
    private static void ScanPng(string path, int seed)
    {
        const int w = 1000, h = 1400;
        var rnd = new Random(seed);
        var rgb = new byte[w * h * 3];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w * 3; x++)
                rgb[y * w * 3 + x] = y % 40 < 6 ? (byte)rnd.Next(40, 90) : (byte)240;
        File.WriteAllBytes(path, ImageDecoder.EncodeRgbPng(rgb, w, h));
    }

    /// <summary>C15: 60 PNG pages of 1000×1400 (252 MB of raw pixels; one pdf-build fails with SAVE_FAILED) export in
    /// parts; parts give the same pages as one build; the split keeps every page's items (page, image operations,
    /// blank pages) and renumbers them.</summary>
    private static void C15()
    {
        // the split itself
        static PdfPlanItem Raw(int mb) => new("bgr", Data: new byte[mb * 1024 * 1024]);
        var plan = new PdfPlan(
            [Raw(5), Raw(5), new PdfPlanItem("jpeg", Path: "x.jpg"), Raw(5)],
            [
                new JsonObject { ["Item"] = 0, ["Ops"] = new JsonArray(new JsonObject { ["Kind"] = "image", ["Item"] = 3 }) },
                new JsonObject { ["Item"] = -1 },
                new JsonObject { ["Item"] = 1 },
                new JsonObject { ["Item"] = 2, ["Ops"] = new JsonArray(new JsonObject { ["Kind"] = "image", ["Item"] = 3 }) },
            ]);
        long budget = CollectionExporter.RawBudget;
        try
        {
            CollectionExporter.RawBudget = 8L * 1024 * 1024;
            var parts = CollectionExporter.Split(plan);
            string Show(PdfPlan p) => string.Join(",", p.Items.Select(i => plan.Items.ToList().IndexOf(i))) + "|" + string.Join(";", p.Pages.Select(n => n!.ToJsonString()));
            Eq("0,3|{\"Item\":0,\"Ops\":[{\"Kind\":\"image\",\"Item\":1}]};{\"Item\":-1}", Show(parts[0]), "part 1: page with its picture, then the blank page");
            Eq("1|{\"Item\":0}", Show(parts[1]), "part 2");
            Eq("2,3|{\"Item\":0,\"Ops\":[{\"Kind\":\"image\",\"Item\":1}]}", Show(parts[2]), "part 3: the picture again, renumbered");
            Eq(3, parts.Count, "three parts");
            CollectionExporter.RawBudget = 64L * 1024 * 1024;
            Eq(1, CollectionExporter.Split(plan).Count, "under the budget: the plan as it is");

            // parts give the same pages as one build
            string small = NewDir("c15-small");
            for (int i = 0; i < 6; i++) ScanPng(Path.Combine(small, $"s{i:00}.png"), i);
            var items = SourceList.ExpandSources(Directory.GetFiles(small).Order().ToList(), _engine);
            string one = Path.Combine(NewDir("c15-one"), "one.pdf"), split = Path.Combine(NewDir("c15-split"), "split.pdf");
            new CollectionExporter(_engine, _algo).Export(items, new ExportOptions(), one);
            CollectionExporter.RawBudget = 9L * 1024 * 1024;   // two 4.2 MB pages per part
            Eq(3, CollectionExporter.Split(new PlanBuilder(_engine, _algo).Build(items, new ExportOptions()).Plan).Count, "6 pages in 3 parts");
            Eq(6, new CollectionExporter(_engine, _algo).Export(items, new ExportOptions(), split).Pages, "split export pages");
            for (int p = 0; p < 6; p++)
            {
                var a = _engine.Render(one, p, 250, 350);
                var b = _engine.Render(split, p, 250, 350);
                Eq(Sha(a.Bgra), Sha(b.Bgra), $"page {p + 1} renders the same");
            }
            Eq(0, Directory.GetFiles(Path.GetDirectoryName(split)!).Count(f => f != split), "nothing else left next to the output");
        }
        finally { CollectionExporter.RawBudget = budget; }

        // the real case
        string big = NewDir("c15-big");
        for (int i = 0; i < 60; i++) ScanPng(Path.Combine(big, $"p{i:00}.png"), 100 + i);
        var bigItems = SourceList.ExpandSources(Directory.GetFiles(big).Order().ToList(), _engine);
        string output = Path.Combine(NewDir("c15-out"), "sixty.pdf");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = new CollectionExporter(_engine, _algo).Export(bigItems, new ExportOptions(), output);
        Measurements["C15_export_60_png_s"] = Math.Round(sw.Elapsed.TotalSeconds, 2);
        Eq(60, result.Pages, "60 PNG pages exported");
        Eq(60, _engine.Inspect(output).Pages, "the PDF has 60 pages");
        Eq(1, Directory.GetFiles(Path.GetDirectoryName(output)!).Length, "only the output in its folder");
    }

    /// <summary>C16: a cancel that arrives while the engine writes leaves no file (and no temporary file) behind.</summary>
    private static void C16()
    {
        string src = NewDir("c16-src");
        for (int i = 0; i < 3; i++) ScanPng(Path.Combine(src, $"c{i}.png"), 200 + i);
        var items = SourceList.ExpandSources(Directory.GetFiles(src).Order().ToList(), _engine);
        foreach (long budget in new[] { CollectionExporter.RawBudget, 5L * 1024 * 1024 })   // one build, and parts
        {
            long keep = CollectionExporter.RawBudget;
            try
            {
                CollectionExporter.RawBudget = budget;
                using var cts = new CancellationTokenSource();
                var engine = new CancelAfterBuild(_engine, cts);
                string dir = NewDir("c16-out-" + budget);
                string output = Path.Combine(dir, "cancelled.pdf");
                bool cancelled = false;
                try { new CollectionExporter(engine, _algo).Export(items, new ExportOptions(), output, cancel: cts.Token); }
                catch (OperationCanceledException) { cancelled = true; }
                True(cancelled, "the export reports the cancel");
                True(engine.Builds >= 1, "the engine had written");
                Eq(0, Directory.GetFiles(dir).Length, "nothing left in the output folder");
            }
            finally { CollectionExporter.RawBudget = keep; }
        }
    }

    /// <summary>The real engine; the cancel is pressed right after its first pdf-build returns.</summary>
    private sealed class CancelAfterBuild(IPdfEngine inner, CancellationTokenSource cts) : IPdfEngine
    {
        public int Builds { get; private set; }
        public PdfFacts Inspect(string pdfPath) => inner.Inspect(pdfPath);
        public RenderedPage Render(string pdfPath, int page, int width, int height) => inner.Render(pdfPath, page, width, height);
        public string PageText(string pdfPath, int page) => inner.PageText(pdfPath, page);
        public PdfPageObjects PageObjects(string pdfPath, int page) => inner.PageObjects(pdfPath, page);
        public PdfBuildResult BuildPlan(PdfPlan plan, string output)
        {
            var r = inner.BuildPlan(plan, output);
            Builds++;
            cts.Cancel();
            return r;
        }
    }
}
