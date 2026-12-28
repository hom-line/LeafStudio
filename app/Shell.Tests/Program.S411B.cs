using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Translate;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.11 T101, part B (layout and PDF): translate_pdf.py in C# against tools/s411_reference.py "layout", and
/// the translated PDF / preview / note package written through a fake engine (only new files, sources unchanged,
/// temporary files removed, nothing overwritten, encrypted sources refused). Tolerances are the spec's D158 A: boxes
/// and outcomes equal, font size within 3 %, line count within 1. Written by Claude; the implementing branch does
/// not change it.</summary>
internal static partial class Program
{
    private static readonly double[] Colour411 = [0.95, 0.94, 0.9];
    private static readonly byte[] RasterRgb411 = [250, 245, 230];

    /// <summary>FakeSources of the reference, keyed by file name (the export test uses real temporary files).</summary>
    private sealed class FakeSources411 : ITranslateSources
    {
        internal static readonly Dictionary<(string, int), (double, double, int)> Pages = new()
        {
            [("paper.pdf", 0)] = (595.0, 842.0, 0), [("paper.pdf", 1)] = (595.0, 842.0, 90), [("mirrored.pdf", 0)] = (612.0, 792.0, 0),
        };
        public (double Width, double Height, int Rotation) Page(string path, int pdfPage) => Pages[(Path.GetFileName(path), pdfPage)];
        public double[] Colour(string path, int pdfPage, double[] bbox) => (double[])Colour411.Clone();
    }

    /// <summary>fake_render of the reference.</summary>
    private static RgbaImage FakeRender411(PageWork pw)
    {
        int w = 1240, h = 1754;
        if (pw.Kind == "pdf")
        {
            var (pwd, pht, _) = FakeSources411.Pages[(Path.GetFileName(pw.Path), pw.PdfPage)];
            w = (int)Math.Round(pwd * 150 / 72, MidpointRounding.ToEven);
            h = (int)Math.Round(pht * 150 / 72, MidpointRounding.ToEven);
        }
        return RgbaImage.Filled(w, h, RasterRgb411[0], RasterRgb411[1], RasterRgb411[2]);
    }

    private static double[] Doubles411(JsonNode? n) => n!.AsArray().Select(x => Number411(x!)).ToArray();
    private static JsonArray JDoubles411(IEnumerable<double> v) => new(v.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
    private static JsonArray JStrings411(IEnumerable<string> v) => new(v.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
    private static string NoSpace411(string s) => Regex.Replace(s, @"\s+", "");

    private static void Within411(double want, double got, double relative, string what) =>
        True(Math.Abs(want - got) <= Math.Max(1e-9, Math.Abs(want) * relative), $"{what}: expected {want} (within {relative:P0}), got {got}");

    private static void Lines411(int want, int got, string what) => True(Math.Abs(want - got) <= 1, $"{what}: expected {want} lines (within 1), got {got}");

    private static JsonObject CalJson411(Calibration c) => new()
    {
        ["lines"] = JStrings411(c.Lines), ["size"] = c.Size, ["baselines"] = JDoubles411(c.Baselines), ["scale"] = c.Scale, ["status"] = c.Status,
    };

    /// <summary>The D158 comparison of one calibrate answer: status equal, size and scale within 3 %, lines within 1.</summary>
    private static void CalNear411(JsonNode want, Calibration got, string what)
    {
        Eq((string)want["status"]!, got.Status, what + " status");
        Within411(Number411(want["size"]!), got.Size, 0.03, what + " size");
        Within411(Number411(want["scale"]!), got.Scale, 0.03, what + " scale");
        Lines411(want["lines"]!.AsArray().Count, got.Lines.Count, what);
        Eq(got.Lines.Count, got.Baselines.Count, what + " one baseline per line");
        Eq(NoSpace411(string.Concat(want["lines"]!.AsArray().Select(x => (string)x!))), NoSpace411(string.Concat(got.Lines)), what + " same text");
    }

    private static void T101Layout411()
    {
        var lay = Ref411()["layout"]!.AsObject();

        // ---- the layout functions with rough_measure: exactly the Tk answers
        foreach (var c in lay["rough"]!.AsArray())
            Same411(c!["out"], JsonValue.Create(PageLayout.RoughMeasure((string)c["text"]!, Number411(c["size"]!))), "rough " + c["text"]);
        foreach (var c in lay["wrap"]!.AsArray())
            Same411(c!["out"], JStrings411(PageLayout.Wrap((string)c["text"]!, Number411(c["width"]!), Number411(c["size"]!))), "wrap " + c["text"]);
        foreach (var c in lay["fit"]!.AsArray())
        {
            var (size, lines) = PageLayout.FitText((string)c!["text"]!, Number411(c["width"]!), Number411(c["height"]!), Number411(c["start"]!));
            Same411(c["out"], new JsonArray(size, JStrings411(lines)), "fit " + c["text"]);
        }
        foreach (var c in lay["expand"]!.AsArray())
        {
            var obstacles = c!["obstacles"]!.AsArray().Select(Doubles411).ToList();
            Same411(c["out"], JDoubles411(PageLayout.ExpandDown(Doubles411(c["box"]), obstacles, Number411(c["page_height"]!))), "expand " + c["box"]!.ToJsonString());
        }
        foreach (var c in lay["plan"]!.AsArray())
        {
            var obstacles = c!["obstacles"]!.AsArray().Select(Doubles411).ToList();
            var p = PageLayout.PlanBox((string)c["text"]!, Doubles411(c["box"]), obstacles, Number411(c["page_height"]!), Number411(c["start"]!));
            Same411(c["out"], new JsonObject { ["box"] = JDoubles411(p.Box), ["size"] = p.Size, ["lines"] = JStrings411(p.Lines), ["moved"] = p.Moved },
                "plan " + c["box"]!.ToJsonString());
        }
        foreach (var c in lay["calibrate"]!.AsArray())
        {
            var cal = PageLayout.Calibrate((string)c!["text"]!, Doubles411(c["box"]), Number411(c["size"]!), Doubles411(c["baselines"]));
            Same411(c["out"], CalJson411(cal), "calibrate " + c["box"]!.ToJsonString());
        }
        foreach (var c in lay["dominant"]!.AsArray())
        {
            byte[] samples = c!["samples"]!.AsArray().Select(x => (byte)(int)x!).ToArray();
            Same411(c["out"], JDoubles411(PageLayout.DominantColor(samples, (int)c["channels"]!)), "dominant " + c["channels"]);
        }
        foreach (var c in lay["text_color"]!.AsArray())
            Same411(c!["out"], JDoubles411(PageLayout.TextColor((int)c["colour"]!, Doubles411(c["background"]))), "text_color " + c["colour"]);
        foreach (var c in lay["summarize"]!.AsArray())
        {
            var results = c!["results"]!.AsArray().Select(x => x?.DeepClone().AsObject()).ToList();
            Same411(c["out"], PageLayout.Summarize(results), "summarize");
            Eq(string.Join(",", c["out"]!.AsObject().Select(kv => kv.Key)), string.Join(",", PageLayout.Summarize(results).Select(kv => kv.Key)), "summarize key order");
        }
        var workZh = Work411(lay["build"]![0]!["work"]!);
        foreach (var c in lay["frames"]!.AsArray())
        {
            var boxes = PageLayout.FrameBoxes(workZh.Pages[(int)c!["page"]!], (string)c["layout"]!, Number411(c["page_width"]!));
            Same411(c["out"], new JsonArray(boxes.Select(b => (JsonNode?)JDoubles411(b)).ToArray()), "frames " + c["layout"] + " page " + c["page"]);
        }

        // ---- real fonts: the same font file, widths and layout within D158
        foreach (var f in lay["fonts"]!.AsArray())
        {
            string lang = (string)f!["lang"]!;
            var style = new TextStyle(lang);
            Eq((string?)f["font"], style.FontPath is null ? null : Path.GetFileName(style.FontPath), "font file " + lang);
            Eq(style.FontPath, TextStyle.FontFile(lang), "FontFile " + lang);
            foreach (var m in f["measure"]!.AsArray())
                Within411(Number411(m!["out"]!), style.Measure((string)m["text"]!, Number411(m["size"]!)), 0.03, $"measure {lang} {m["text"]}");
            foreach (var c in f["calibrate"]!.AsArray())
                CalNear411(c!["out"]!, PageLayout.Calibrate((string)c["text"]!, Doubles411(c["box"]), Number411(c["size"]!), Doubles411(c["baselines"]), style.Measure),
                    $"font calibrate {lang} {c["box"]!.ToJsonString()}");
        }
        string empty = Path.Combine(Path.GetTempPath(), "LeafStudio-test-pdf-s411-nofont-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(empty);
        try
        {
            var noFont = new TextStyle("zh-TW", empty);
            True(noFont.FontPath is null, "no font file in an empty folder");
            Eq(PageLayout.RoughMeasure("中文 abc", 10), noFont.Measure("中文 abc", 10), "no font = rough_measure");
            var lp = TranslatedPdf.Build(workZh, [0], PageLayout.Translated, FakeRender411, false, new FakeSources411(), noFont);
            True(lp.Report["notes"]!.AsArray().Any(n => (string)n! == "找不到 Microsoft JhengHei 字型：字寬用估計值，譯文圖片可能缺字"), "the no-font note");
        }
        finally { Directory.Delete(empty, true); }

        // ---- _build: pages, boxes, log, info and report against the reference
        foreach (var c in lay["build"]!.AsArray())
        {
            var work = Work411(c!["work"]!);
            string layout = (string)c["layout"]!;
            bool grow = (bool)c["grow"]!;
            var lp = TranslatedPdf.Build(work, Enumerable.Range(0, work.Pages.Count).ToList(), layout, FakeRender411, grow, new FakeSources411());
            BuildSame411(c["out"]!.AsObject(), lp, $"build {work.TargetLang} {layout} grow={grow}");
        }
        var e = Throws<TranslatePdfException>(() => TranslatedPdf.Build(workZh, [1], PageLayout.Translated, null, false, new FakeSources411()), "page 2 without a renderer");
        Eq("NEEDS_RENDERER", e.Code, "needs renderer code");
        True(e.Message.Contains((string)lay["needs_renderer"]!, StringComparison.Ordinal), "needs renderer message: " + e.Message);
        Eq("BAD_LAYOUT", Throws<TranslatePdfException>(() => TranslatedPdf.Build(workZh, [0], "sideways", FakeRender411, false, new FakeSources411()), "bad layout").Code, "bad layout code");
        Eq("BAD_PAGE", Throws<TranslatePdfException>(() => TranslatedPdf.Build(workZh, [9], PageLayout.Translated, FakeRender411, false, new FakeSources411()), "bad page").Code, "bad page code");

        // ---- the export_new gate
        foreach (var g in lay["export_gate"]!.AsArray())
        {
            var sources = g!["sources"]!.AsArray().Select(s => new TextCopyGate.Source((string)s!["path"]!, (string)s["kind"]!, (bool)s["encrypted"]!,
                (bool)s["needs_password"]!, (int)s["signatures"]!, (int)s["form_type"]!, (string)s["error"]!)).ToList();
            var d = ExportGate.Check(sources);
            string what = "export gate " + g["sources"]!.ToJsonString();
            Eq((bool)g["allow"]!, d.Allow, what + " allow");
            Eq((string)g["code"]!, d.Code, what + " code");
            Same411(g["reasons"], Strings411(d.Reasons), what + " reasons");
            Same411(g["warnings"], Strings411(d.Warnings), what + " warnings");
        }

        T101NotePackage411(lay["note_package"]!.AsObject());
        T101Export411(lay["build"]![0]!["work"]!);
        T101RealEngine411(lay["build"]![0]!["work"]!);
    }

    /// <summary>The translated PDF through the real engine (engine/bin): a one-page source PDF made by the engine, the
    /// layout work's text-layer page and scan page on it, exported in both layouts with EngineSources; the result read
    /// back (pages, sizes, the invisible text layer is searchable). Needs the installed engine: the suite runs in the
    /// main checkout, where it is; a worktree without engine/bin prints a warning instead.</summary>
    private static void T101RealEngine411(JsonNode layoutDoc)
    {
        string worker = Path.Combine(_repo, "engine", "bin", EngineLock.WorkerExe);
        if (!File.Exists(worker))
        {
            Console.WriteLine("WARN T101 real-engine export not run: no engine/bin in " + _repo);
            return;
        }
        string dir = NewDir("s411-real"), src = Path.Combine(dir, "src"), outDir = Path.Combine(dir, "out");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(outDir);
        using var engine = new DspEngineWorker(worker, Path.Combine(_repo, "engine", "engine.lock.json"), NewDir("s411-engine-ws"));
        // the source: one blank A4 page (595 x 842 pt) and a scan picture file
        byte[] jpeg;
        using (var bmp = new SkiaSharp.SKBitmap(1240, 1754))
        {
            bmp.Erase(new SkiaSharp.SKColor(255, 255, 255));
            using var img = SkiaSharp.SKImage.FromBitmap(bmp);
            using var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90);
            jpeg = data.ToArray();
        }
        string paper = Path.Combine(src, "paper.pdf"), scan = Path.Combine(src, "scan.png");
        engine.Build([new PdfBuildImage(jpeg, 595.0, 842.0)], paper);
        File.WriteAllBytes(scan, jpeg);
        var doc = layoutDoc.DeepClone().AsObject();
        var pages = doc["pages"]!.AsArray();
        var keep = new JsonArray(pages[0]!.DeepClone(), pages[2]!.DeepClone());
        keep[0]!["path"] = paper;
        keep[1]!["path"] = scan;
        doc["pages"] = keep;
        doc["sources"] = new JsonObject { [paper] = Translator.Sha256File(paper), [scan] = Translator.Sha256File(scan) };
        var work = Work411(doc);
        string paperSha = Translator.Sha256File(paper), scanSha = Translator.Sha256File(scan);

        string translated = Path.Combine(outDir, "paper_translated.pdf"), mirror = Path.Combine(outDir, "paper_mirror.pdf");
        var report = TranslatedPdf.Export(work, translated, engine, PageLayout.Translated, FakeRender411);
        Eq(2, (int)report["pages"]!, "real engine: pages written");
        var facts = engine.Inspect(translated);
        Eq(2, facts.Pages, "real engine: pages read back");
        NearValue(595.0, facts.PageSizes[0].Width, 0.01, "real engine: text-layer page width");
        NearValue(842.0, facts.PageSizes[0].Height, 0.01, "real engine: text-layer page height");
        NearValue(1240 * 72.0 / 150, facts.PageSizes[1].Width, 0.01, "real engine: scan page width");
        True(!facts.Encrypted && !facts.NeedsPassword, "real engine: the output is not encrypted");
        string text = NoSpace411(engine.PageText(translated, 0));
        foreach (var b in work.Pages[0].Translatable().Where(b => b.Translation.Trim().Length > 0 && b.Id != "p1b3"))
            True(text.Contains(NoSpace411(b.Translation), StringComparison.Ordinal), "real engine: invisible text of " + b.Id + " is searchable: " + text);
        True(NoSpace411(engine.PageText(translated, 1)).Contains(NoSpace411(work.Pages[1].Blocks[1].Translation), StringComparison.Ordinal), "real engine: scan page text searchable");
        TranslatedPdf.Export(work, mirror, engine, PageLayout.Mirror, FakeRender411, true);
        NearValue(1190.0, engine.Inspect(mirror).PageSizes[0].Width, 0.01, "real engine: mirror page width");
        var (preview, _) = TranslatedPdf.Preview(work, 0, engine, PageLayout.Translated, FakeRender411, 1.0, false, true);
        Eq(595, preview.Width, "real engine: preview at zoom 1");
        Eq("paper_mirror.pdf,paper_translated.pdf", string.Join(",", Directory.GetFiles(outDir).Select(Path.GetFileName).Order()), "real engine: only the two new files");
        Eq(paperSha, Translator.Sha256File(paper), "real engine: source PDF unchanged");
        Eq(scanSha, Translator.Sha256File(scan), "real engine: scan unchanged");
    }

    /// <summary>pdf_backend.pixmap_size: the pixel size of a page side at a scale.</summary>
    private static int Pixmap411(double points, double scale) => Math.Max(1, (int)Math.Ceiling(points * scale - 0.001));

    private static TranslationWork Work411(JsonNode doc) => TranslationWork.FromJson(doc.ToJsonString());

    /// <summary>Pages, boxes and outcomes equal; sizes within 3 %; lines within 1; the same text in the invisible
    /// layer and in the Helvetica lines (spaces aside: lines break in different places within the tolerance).</summary>
    private static void BuildSame411(JsonObject want, TranslatedLayout lp, string what)
    {
        var wp = want["pages"]!.AsArray();
        Eq(wp.Count, lp.Pages.Count, what + " page count");
        var wantBlocks = want["report"]!["blocks"]!.AsArray();
        int coverIndex = 0;
        for (int i = 0; i < wp.Count; i++)
        {
            var w = wp[i]!.AsObject();
            var page = lp.Pages[i]!.AsObject();
            string at = $"{what} page {i + 1}";
            NearValue(Number411(w["width"]!), Number411(page["Width"]!), 1e-6, at + " width");
            NearValue(Number411(w["height"]!), Number411(page["Height"]!), 1e-6, at + " height");
            Eq((int)w["item"]!, (int)page["Item"]!, at + " item");
            var ops = page["Ops"]!.AsArray().Select(o => o!.AsObject()).ToList();
            bool Picture(JsonObject o) => (string)o["Kind"]! == "image" && o.ContainsKey("PixelWidth");
            // the page / raster image / path operations (not the line pictures, invisible or Helvetica lines)
            var wantKinds = w["kinds"]!.AsArray().Select(k => (string)k!).ToList();
            var gotKinds = ops.Select(o => (string)o["Kind"]!).ToList();
            static List<string> Frame(List<string> kinds) => kinds.Where(k => k is "page" or "path").ToList();
            Eq(string.Join(",", Frame(wantKinds)), string.Join(",", Frame(gotKinds)), at + " page and path operations");
            var rects = ops.Where(o => (string)o["Kind"]! is "page" or "image" && !Picture(o)).Select(o => o["Rect"]!).ToList();
            Eq(w["rects"]!.AsArray().Count, rects.Count, at + " placed pages / images");
            for (int r = 0; r < rects.Count; r++)
            {
                var a = Doubles411(w["rects"]![r]); var b = Doubles411(rects[r]);
                for (int k = 0; k < 4; k++) NearValue(a[k], b[k], 1e-6, $"{at} rect {r}[{k}]");
            }
            foreach (var o in ops.Where(o => (string)o["Kind"]! == "page"))
            {
                True(o.ContainsKey("Item") && o.ContainsKey("Page"), at + " page op has Item and Page");
            }
            var covers = ops.Where(o => (string)o["Kind"]! == "path" && o.ContainsKey("Fill")).ToList();
            Eq(w["covers"]!.AsArray().Count, covers.Count, at + " covers");
            for (int k = 0; k < covers.Count; k++, coverIndex++)
            {
                var wantPts = w["covers"]![k]!.AsArray().Select(Doubles411).ToList();
                var gotPts = covers[k]["Points"]!.AsArray().Select(Doubles411).ToList();
                Eq(4, gotPts.Count, at + " cover corners");
                bool moved = (bool)wantBlocks[coverIndex]!["moved"]!;
                for (int q = 0; q < 4; q++)
                {
                    NearValue(wantPts[q][0], gotPts[q][0], 1e-6, $"{at} cover {k} x{q}");
                    // the bottom of a moved paragraph depends on its line count (within the tolerance)
                    bool bottom = q >= 2;
                    double tol = moved && bottom ? Number411(wantBlocks[coverIndex]!["size"]!) * PageLayout.LineGap * 1.5 + 1 : 1e-6;
                    NearValue(wantPts[q][1], gotPts[q][1], tol, $"{at} cover {k} y{q}");
                }
                Same411(w["fills"]![k], covers[k]["Fill"], $"{at} cover {k} colour");
                Eq(true, (bool)covers[k]["Closed"]!, $"{at} cover {k} closed");
            }
            var dividers = ops.Where(o => (string)o["Kind"]! == "path" && !o.ContainsKey("Fill")).ToList();
            Eq(w["dividers"]!.AsArray().Count, dividers.Count, at + " dividers");
            for (int k = 0; k < dividers.Count; k++) Same411(w["dividers"]![k], dividers[k], $"{at} divider {k}");
            string wantInvisible = NoSpace411(string.Concat(w["invisible"]!.AsArray().Select(x => (string)x!)));
            string gotInvisible = NoSpace411(string.Concat(ops.Where(o => (string)o["Kind"]! == "invisible").Select(o => (string)o["Text"]!)));
            Eq(wantInvisible, gotInvisible, at + " invisible text layer");
            foreach (var o in ops.Where(o => (string)o["Kind"]! == "invisible"))
                True(Number411(o["Width"]!) > 0 && Number411(o["Size"]!) > 0, at + " invisible op has a width and a size");
            var wantText = w["text"]!.AsArray().Select(x => x!.AsObject()).ToList();
            var gotText = ops.Where(o => (string)o["Kind"]! == "text").ToList();
            Lines411(wantText.Count, gotText.Count, at + " Helvetica");
            Eq(NoSpace411(string.Concat(wantText.Select(x => (string)x["text"]!))), NoSpace411(string.Concat(gotText.Select(o => (string)o["Text"]!))), at + " Helvetica text");
            foreach (var t in gotText)
            {
                var match = wantText.FirstOrDefault(x => Number411(x["x"]!) == Number411(t["X"]!));
                True(match is not null, at + " Helvetica line at an original left edge " + t["X"]);
                var colour = Doubles411(t["Color"]);
                True(wantText.Any(x => Number411(x["x"]!) == Number411(t["X"]!) && Doubles411(x["color"]).SequenceEqual(colour)),
                    at + " Helvetica colour " + t["Color"]!.ToJsonString());
            }
            int wantPictures = (int)w["pictures"]!, gotPictures = ops.Count(Picture);
            Eq(wantPictures > 0, gotPictures > 0, at + " has line pictures");
            foreach (var o in ops.Where(Picture))
            {
                int pw = (int)o["PixelWidth"]!, ph = (int)o["PixelHeight"]!;
                var item = lp.Items[(int)o["Item"]!];
                True(item.Kind is "bgra" or "bgr", at + " picture item kind " + item.Kind);
                Eq(pw * ph * (item.Kind == "bgra" ? 4 : 3), item.Data!.Length, at + " picture bytes");
                True((long)pw * ph <= PageLayout.MaxStampPixels, at + " picture within MAX_STAMP_PIXELS");
            }
        }
        // the log: the same show / image / cover / line entries; text entries with the same drawing mode
        var wantLog = want["log"]!.AsArray().Select(x => x!.AsArray()).ToList();
        static bool IsText(JsonArray x) => (string)x[0]! == "text";
        Same411(new JsonArray(wantLog.Where(x => !IsText(x)).Select(x => (JsonNode?)x.DeepClone()).ToArray()),
            new JsonArray(lp.Log.Where(x => !IsText(x)).Select(x => (JsonNode?)x.DeepClone()).ToArray()), what + " log");
        Eq(string.Join(",", wantLog.Where(IsText).Select(x => (string)x[2]!).Distinct().Order()),
            string.Join(",", lp.Log.Where(IsText).Select(x => (string)x[2]!).Distinct().Order()), what + " log drawing modes");
        Same411(want["info"], lp.Info, what + " info");
        // items: the same source files and page pictures in the same order (line pictures are data items too)
        var wantItems = want["items"]!.AsArray().Select(x => x!.AsObject()).Where(x => (string)x["kind"]! is "pdf" or "jpeg").ToList();
        var gotItems = lp.Items.Where(x => x.Kind is "pdf" or "jpeg").ToList();
        Eq(string.Join("|", wantItems.Select(x => (string)x["kind"]! + ":" + Path.GetFileName((string?)x["path"] ?? ""))),
            string.Join("|", gotItems.Select(x => x.Kind + ":" + Path.GetFileName(x.Path ?? ""))), what + " source items");
        foreach (var it in gotItems.Where(x => x.Kind == "jpeg")) True(it.Data is { Length: > 2 } && it.Data[0] == 0xFF && it.Data[1] == 0xD8, what + " page picture is a JPEG");
        // the report
        var wr = want["report"]!.AsObject();
        var gr = lp.Report;
        foreach (string key in new[] { "placed", "exact", "scaled", "overflow", "moved", "pictures" }) Eq((int)wr[key]!, (int)gr[key]!, $"{what} report {key}");
        Eq((string)wr["layout"]!, (string)gr["layout"]!, what + " report layout");
        Within411(Number411(wr["min_scale"]!), Number411(gr["min_scale"]!), 0.03, what + " report min_scale");
        Within411(Number411(wr["mean_scale"]!), Number411(gr["mean_scale"]!), 0.03, what + " report mean_scale");
        static string Numberless(JsonNode? n) => Regex.Replace((string)n!, @"\d+(\.\d+)?", "#");
        Same411(new JsonArray(wr["notes"]!.AsArray().Select(n => (JsonNode?)Numberless(n)).ToArray()),
            new JsonArray(gr["notes"]!.AsArray().Select(n => (JsonNode?)Numberless(n)).ToArray()), what + " report notes");
        var gb = gr["blocks"]!.AsArray();
        Eq(wantBlocks.Count, gb.Count, what + " placed blocks");
        for (int i = 0; i < gb.Count; i++)
        {
            var a = wantBlocks[i]!.AsObject(); var b = gb[i]!.AsObject();
            string at = $"{what} block {a["id"]}";
            foreach (string key in new[] { "id", "status", "moved", "orig_lines", "mode" }) Same411(a[key], b[key], at + " " + key);
            Within411(Number411(a["size"]!), Number411(b["size"]!), 0.03, at + " size");
            Within411(Number411(a["scale"]!), Number411(b["scale"]!), 0.03, at + " scale");
            Lines411((int)a["lines"]!, (int)b["lines"]!, at);
        }
    }

    private static void T101NotePackage411(JsonObject want)
    {
        var work = Work411(want["work"]!);
        string dir = Path.Combine(Path.GetTempPath(), "LeafStudio-test-pdf-s411-note-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "layout.dspnote.zip");
            var rep = TranslatedPdf.ExportNotePackage(work, path, Fixed411, FakeRender411, (int)want["image_side"]!);
            Eq((int)want["report"]!["pages"]!, (int)rep["pages"]!, "note package pages");
            Eq((int)want["report"]!["images"]!, (int)rep["images"]!, "note package images");
            Eq(path, (string)rep["path"]!, "note package path");
            True(!File.Exists(path + ".tmp"), "note package temporary file removed");
            using (var zip = ZipFile.OpenRead(path))
            {
                Same411(want["names"], JStrings411(zip.Entries.Select(x => x.FullName)), "note package entries");
                string Read(string name) { using var s = zip.GetEntry(name)!.Open(); using var r = new StreamReader(s, Encoding.UTF8); return r.ReadToEnd(); }
                Same411(want["manifest"], JsonNode.Parse(Read("manifest.json")), "note package manifest");
                Eq((string)want["notes_md"]!, Read("notes.md"), "note package notes.md");
                foreach (var (name, size) in want["png_sizes"]!.AsObject())
                {
                    using var s = zip.GetEntry(name)!.Open();
                    using var ms = new MemoryStream();
                    s.CopyTo(ms);
                    using var bmp = SkiaSharp.SKBitmap.Decode(ms.ToArray());
                    Same411(size, new JsonArray(bmp.Width, bmp.Height), "note package " + name + " size");
                }
            }
            Eq("DESTINATION_EXISTS", Throws<TranslatePdfException>(() => TranslatedPdf.ExportNotePackage(work, path, Fixed411), "note package exists").Code, "note package never overwrites");
            string plain = Path.Combine(dir, "plain.dspnote.zip");
            var rep2 = TranslatedPdf.ExportNotePackage(work, plain, Fixed411);
            Eq(0, (int)rep2["images"]!, "no renderer = no page pictures");
            using var zip2 = ZipFile.OpenRead(plain);
            Eq("manifest.json,notes.md", string.Join(",", zip2.Entries.Select(x => x.FullName)), "no renderer: manifest and notes only");
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>A pdf-build that writes a stand-in file, as the real engine does through BuildPlan: the output must
    /// not exist. Faults: pages off by one, or a reported SHA-256 that does not match.</summary>
    private sealed class FakePdfEngine411 : IPdfEngine
    {
        internal string Fault = "";
        internal bool Encrypted, NeedsPassword, Signed, InspectFails;
        internal readonly List<(string Output, PdfPlan Plan)> Builds = [];
        internal readonly List<(string Path, int Page, int Width, int Height)> Renders = [];
        internal byte[] RenderRgb = [200, 100, 50];
        public PdfFacts Inspect(string pdfPath)
        {
            if (InspectFails) throw new EngineException("PDF_LOAD_ERROR_3");
            return new PdfFacts("00", NeedsPassword, Encrypted || NeedsPassword, 2,
                [new PdfPageSize(595.0, 842.0, 0), new PdfPageSize(595.0, 842.0, 90)], Signed);
        }
        public RenderedPage Render(string pdfPath, int page, int width, int height)
        {
            Renders.Add((pdfPath, page, width, height));
            var bgra = new byte[width * height * 4];
            for (int i = 0; i < bgra.Length; i += 4) { bgra[i] = RenderRgb[2]; bgra[i + 1] = RenderRgb[1]; bgra[i + 2] = RenderRgb[0]; bgra[i + 3] = 255; }
            return new RenderedPage(width, height, width * 4, bgra);
        }
        public PdfBuildResult BuildPlan(PdfPlan plan, string output)
        {
            if (!string.Equals(Path.GetExtension(output), ".pdf", StringComparison.OrdinalIgnoreCase)) throw new EngineException("FORMAT_UNSUPPORTED");
            if (File.Exists(output)) throw new EngineException("DESTINATION_EXISTS", Path.GetFileName(output));
            Builds.Add((output, plan));
            byte[] data = Encoding.ASCII.GetBytes("%PDF-1.7\n% stand-in " + plan.Pages.Count + " pages\n%%EOF\n");
            using (var f = new FileStream(output, FileMode.CreateNew)) f.Write(data);
            string sha = Convert.ToHexString(SHA256.HashData(data));
            return new PdfBuildResult(Fault == "sha" ? new string('0', 64) : sha, data.Length, plan.Pages.Count + (Fault == "pages" ? 1 : 0));
        }
    }

    private static void T101Export411(JsonNode layoutDoc)
    {
        string dir = Path.Combine(Path.GetTempPath(), "LeafStudio-test-pdf-s411-export-" + Guid.NewGuid().ToString("N"));
        string src = Path.Combine(dir, "src"), outDir = Path.Combine(dir, "out");
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(outDir);
        try
        {
            // the layout work with its sources as real files (fake content; the fake engine never reads them)
            var doc = layoutDoc.DeepClone().AsObject();
            var sources = new JsonObject();
            var map = new Dictionary<string, string>();
            foreach (var (fake, _) in layoutDoc["sources"]!.AsObject())
            {
                string real = Path.Combine(src, Path.GetFileName(fake));
                File.WriteAllText(real, "source " + Path.GetFileName(fake));
                map[fake] = real;
                sources[real] = Translator.Sha256File(real);
            }
            doc["sources"] = sources;
            foreach (var p in doc["pages"]!.AsArray()) p!["path"] = map[(string)p["path"]!];
            var work = Work411(doc);
            var before = map.Values.ToDictionary(p => p, Translator.Sha256File);
            void SourcesUnchanged(string what)
            {
                foreach (var (p, sha) in before) Eq(sha, Translator.Sha256File(p), what + ": source unchanged " + Path.GetFileName(p));
            }
            string[] OutFiles() => Directory.GetFiles(outDir).Select(Path.GetFileName).Order().ToArray()!;

            var engine = new FakePdfEngine411();
            string output = Path.Combine(outDir, "paper_translated.pdf");
            var report = TranslatedPdf.Export(work, output, engine, PageLayout.Translated, FakeRender411, false, new FakeSources411());
            Eq(output, (string)report["path"]!, "export path");
            Eq(work.Pages.Count, (int)report["pages"]!, "export pages");
            Eq("paper_translated.pdf", string.Join(",", OutFiles()), "only the new file, no temporary file left");
            Eq(1, engine.Builds.Count, "one pdf-build");
            Eq("paper_translated.pdf.tmp.pdf", Path.GetFileName(engine.Builds[0].Output), "built to the .tmp.pdf name first");
            Eq("layout paper（翻譯）", (string)engine.Builds[0].Plan.Info!["Title"]!, "the plan carries /Info");
            Eq("DuplexScanPDF 全文翻譯", (string)engine.Builds[0].Plan.Info!["Creator"]!, "/Info Creator");
            Eq(work.Pages.Count, engine.Builds[0].Plan.Pages.Count, "one plan page per work page");
            SourcesUnchanged("export");

            // never overwrite: an existing output, a source
            Eq("DESTINATION_EXISTS", Throws<TranslatePdfException>(() => TranslatedPdf.Export(work, output, engine, PageLayout.Translated, FakeRender411, false, new FakeSources411()), "existing output").Code, "existing output refused");
            string onSource = map["C:/fake/paper.pdf"];
            var e = Throws<TranslatePdfException>(() => TranslatedPdf.Export(work, onSource, engine, PageLayout.Translated, FakeRender411, false, new FakeSources411()), "onto a source");
            True(e.Code is "DESTINATION_EXISTS" or "SOURCE_OVERWRITE", "onto a source refused: " + e.Code);
            Eq(1, engine.Builds.Count, "nothing built for refused outputs");
            SourcesUnchanged("refused outputs");

            // an own leftover temporary file is replaced; the mirror layout doubles the width
            string mirrorOut = Path.Combine(outDir, "paper_mirror.pdf");
            File.WriteAllText(mirrorOut + ".tmp.pdf", "leftover");
            TranslatedPdf.Export(work, mirrorOut, engine, PageLayout.Mirror, FakeRender411, true, new FakeSources411());
            Eq("paper_mirror.pdf,paper_translated.pdf", string.Join(",", OutFiles()), "leftover temporary file removed");
            Eq(1190.0, Number411(engine.Builds[^1].Plan.Pages[0]!["Width"]!), "mirror page width");
            Eq("layout paper（翻譯對照）", (string)engine.Builds[^1].Plan.Info!["Title"]!, "mirror /Info Title");

            // verification failures leave nothing behind
            foreach (string fault in new[] { "pages", "sha" })
            {
                engine.Fault = fault;
                string bad = Path.Combine(outDir, "bad_" + fault + ".pdf");
                Eq("BUILD_VERIFY_FAILED", Throws<TranslatePdfException>(() => TranslatedPdf.Export(work, bad, engine, PageLayout.Translated, FakeRender411, false, new FakeSources411()), "fault " + fault).Code, "fault " + fault);
                Eq("paper_mirror.pdf,paper_translated.pdf", string.Join(",", OutFiles()), "fault " + fault + ": no output, no temporary file");
            }
            engine.Fault = "";

            // the export_new gate through the engine: encrypted, password, signed, unreadable
            foreach (var (setup, code) in new (Action<FakePdfEngine411>, string)[]
                     {
                         (x => x.Encrypted = true, "PERMISSION_RESTRICTED"), (x => x.NeedsPassword = true, "ENCRYPTED_NEEDS_PASSWORD"),
                         (x => x.Signed = true, "SIGNED_DOCUMENT"), (x => x.InspectFails = true, "INSPECTION_FAILED"),
                     })
            {
                var guarded = new FakePdfEngine411();
                setup(guarded);
                string blocked = Path.Combine(outDir, "blocked_" + code + ".pdf");
                var ge = Throws<TranslatePdfException>(() => TranslatedPdf.Export(work, blocked, guarded, PageLayout.Translated, FakeRender411, false, new FakeSources411()), "gate " + code);
                Eq("GATE_DENIED", ge.Code, "gate " + code);
                Eq(0, guarded.Builds.Count, "gate " + code + ": nothing built");
                var inspected = ExportGate.Inspect(guarded, map["C:/fake/paper.pdf"]);
                Eq(code, ExportGate.Check([inspected]).Code, "inspect + check " + code);
            }
            Eq("image", ExportGate.Inspect(new FakePdfEngine411 { InspectFails = true }, map["C:/fake/scan.png"]).Kind, "a picture is not inspected");
            Eq("paper_mirror.pdf,paper_translated.pdf", string.Join(",", OutFiles()), "refused exports wrote nothing");

            // changed sources: the translation can still be edited, but no translated PDF
            File.AppendAllText(map["C:/fake/scan.png"], " changed");
            Eq("SOURCES_CHANGED", Throws<TranslatePdfException>(() => TranslatedPdf.Export(work, Path.Combine(outDir, "late.pdf"), engine, PageLayout.Translated, FakeRender411, false, new FakeSources411()), "changed source").Code, "changed source refused");
            File.WriteAllText(map["C:/fake/scan.png"], "source scan.png");

            // EngineSources: page facts from inspect, colours from a render at 0.5
            var es = new EngineSources(engine);
            Eq((595.0, 842.0, 90), es.Page(map["C:/fake/paper.pdf"], 1), "engine page facts");
            Same411(JDoubles411([0.784, 0.392, 0.196]), JDoubles411(es.Colour(map["C:/fake/paper.pdf"], 0, [72, 100, 300, 160])), "engine background colour");
            True(engine.Renders.Count > 0 && engine.Renders[^1].Width == Pixmap411(595, EngineSources.ColourScale), "colour render at 0.5");
            Same411(JDoubles411([1.0, 1.0, 1.0]), JDoubles411(new EngineSources(new FakePdfEngine411 { InspectFails = true }).Colour("missing.pdf", 0, [0, 0, 10, 10])), "colour failure = white");

            // the preview: built in a temporary folder that is removed, rendered at the zoom, frames in red
            int builds = engine.Builds.Count;
            var (image, previewReport) = TranslatedPdf.Preview(work, 0, engine, PageLayout.Translated, FakeRender411, 1.4, false, true, new FakeSources411());
            Eq(builds + 1, engine.Builds.Count, "preview builds once");
            string previewFile = engine.Builds[^1].Output;
            True(!File.Exists(previewFile) && !Directory.Exists(Path.GetDirectoryName(previewFile)), "preview folder removed");
            True(!previewFile.StartsWith(outDir, StringComparison.OrdinalIgnoreCase) && !previewFile.StartsWith(src, StringComparison.OrdinalIgnoreCase), "preview not written next to the user's files");
            Eq(Pixmap411(595, 1.4), image.Width, "preview width at zoom 1.4");
            Eq(Pixmap411(842, 1.4), image.Height, "preview height at zoom 1.4");
            var frame = PageLayout.FrameBoxes(work.Pages[0], PageLayout.Translated, 595.0)[0];
            int fx = (int)Math.Round(frame[0] * 1.4, MidpointRounding.ToEven), fy = (int)Math.Round((frame[1] + frame[3]) / 2 * 1.4, MidpointRounding.ToEven);
            bool red = false;
            for (int dx = -1; dx <= 1 && !red; dx++)
            {
                int o = (fy * image.Width + fx + dx) * 4;
                red = image.Data[o] == 229 && image.Data[o + 1] == 57 && image.Data[o + 2] == 53;
            }
            True(red, "frame drawn in red at the original paragraph's left edge");
            Eq(1, (int)previewReport["placed"]! > 0 ? 1 : 0, "preview report");
            Eq("paper_mirror.pdf,paper_translated.pdf", string.Join(",", OutFiles()), "the preview wrote nothing the user owns");
            SourcesUnchanged("everything");
        }
        finally { Directory.Delete(dir, true); }
    }
}
