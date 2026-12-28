using System.Text.Json;
using System.Text.Json.Nodes;
using DuplexScanPDF.Notes;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Notes.Ink;
using DuplexScanPDF.Notes.Pdf;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.6c (spec _handoff/S4_6C_NOTES_PDF_SPEC_zh_TW.md, D217-D221 A): PDF 文字註記, PDF 螢光筆 and 匯出 PDF. The
/// accept / refuse rules are test_notes' own plans (vendored byte for byte); the files are written by the engine.</summary>
internal static partial class Program
{
    private static string? Worker46c()
    {
        string worker = Path.Combine(_repo, "engine", "bin", EngineLock.WorkerExe);
        return File.Exists(worker) ? worker : null;
    }

    private static DspEngineWorker Engine46c(string tag) =>
        new(Path.Combine(_repo, "engine", "bin", EngineLock.WorkerExe), Path.Combine(_repo, "engine", "engine.lock.json"), NewDir(tag + "-engine-ws"));

    /// <summary>A new PDF made by the engine: one page per entry, <c>Text</c> in Helvetica at 72, 100 (display points),
    /// the page turned by <c>Rotation</c>.</summary>
    private static string TextPdf46c(DspEngineWorker engine, string dir, string name, params (double W, double H, string Text, int Rotation)[] pages)
    {
        var plan = new JsonArray();
        foreach (var p in pages)
            plan.Add(new JsonObject
            {
                ["Item"] = -1, ["Width"] = p.W, ["Height"] = p.H, ["Rotation"] = p.Rotation,
                ["Ops"] = new JsonArray(new JsonObject
                {
                    ["Kind"] = "text", ["Text"] = p.Text, ["X"] = 72.0, ["Y"] = 100.0, ["Size"] = 24.0, ["Color"] = new JsonArray(0.0, 0.0, 0.0, 1.0),
                }),
            });
        string path = Path.Combine(dir, name);
        // the engine wants at least one item: a small white JPEG no page uses
        byte[] jpeg;
        using (var bmp = new SkiaSharp.SKBitmap(8, 8))
        {
            bmp.Erase(new SkiaSharp.SKColor(255, 255, 255));
            using var img = SkiaSharp.SKImage.FromBitmap(bmp);
            using var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90);
            jpeg = data.ToArray();
        }
        engine.BuildPlan(new PdfPlan([new PdfPlanItem("jpeg", Data: jpeg)], plan), path);
        return path;
    }

    /// <summary>A note made from a PDF as 匯入 PDF makes it (PdfNoteBuilder), then opened for editing.</summary>
    private static (string Note, InkEditSession Session) PdfNote46c(IPdfEngine engine, string pdf, string folder)
    {
        var made = PdfNoteBuilder.Create(pdf, folder, engine);
        True(made.Ok && made.NotePath is not null, "note made from " + Path.GetFileName(pdf) + ": " + made.Code + " " + made.Message);
        var session = InkEditSession.Open(Entry46(made.NotePath!), out string? why) ?? throw new InvalidOperationException("editor refused: " + why);
        return (made.NotePath!, session);
    }

    private static StrokeInput Samples46c(IEnumerable<(double X, double Y)> points, string style = "ballpoint", string color = "#1976d2", double thickness = 2.8, double opacity = 1) =>
        new(points.Select(p => new InkSample { X = p.X, Y = p.Y, Pressure = .5 }).ToList(), style, color, thickness, opacity, DateTimeOffset.UtcNow, 300);

    private static void Throws46c<T>(Action action, Func<T, bool> ok, string what) where T : Exception
    {
        try { action(); }
        catch (T ex) when (ok(ex)) { Console.WriteLine("  " + what + ": " + ex.GetType().Name + " " + ex.Message); return; }
        catch (Exception ex) { True(false, what + ": wrong refusal " + ex.GetType().Name + ": " + ex.Message); return; }
        True(false, what + ": not refused");
    }

    /// <summary>All Ink annotations of one page of <paramref name="pdf"/> (ann-inspect, batches of 100).</summary>
    private static List<JsonObject> Inks46c(IPdfWmEngine engine, string pdf, int page)
    {
        var rows = new List<JsonObject>();
        int offset = 0;
        while (true)
        {
            var ins = engine.AnnotationPage(pdf, page, offset);
            var entries = ins["Entries"] as JsonArray ?? [];
            rows.AddRange(entries.OfType<JsonObject>().Where(e => (string?)e["Subtype"] == "Ink"));
            offset += entries.Count;
            if (entries.Count == 0 || offset >= ((int?)ins["Total"] ?? 0)) break;
        }
        return rows;
    }

    /// <summary>T145 (core): the three exports written by the real engine and read back — pages alone (reordered,
    /// repeated, two PDFs), pages with ink (a 5,000-point stroke split, 40 strokes grouped, highlighter, 990 annotations;
    /// 1020 refused: the engine keeps at most 1000), refusals (a text box, a rotated page, a PDF the engine's annotation writer refuses,
    /// a target that exists), and the note and its PDFs unchanged throughout.</summary>
    private static void T145PdfExportCore()
    {
        if (Worker46c() is null) { Console.WriteLine("WARN T145 not run: no engine/bin in " + _repo); return; }
        string dir = NewDir("s46c-export"), src = Path.Combine(dir, "src"), notes = Path.Combine(dir, "notes"), outDir = Path.Combine(dir, "out"), work = Path.Combine(dir, "work");
        foreach (var d in new[] { src, notes, outDir, work }) Directory.CreateDirectory(d);
        using var engine = Engine46c("s46c-export");
        string pdfA = TextPdf46c(engine, src, "a.pdf", (595, 842, "Leaf page one", 0), (595, 842, "Leaf page two", 0));
        string pdfB = TextPdf46c(engine, src, "b.pdf", (400, 300, "Second source", 0));
        string shaA = Sha46(pdfA), shaB = Sha46(pdfB);

        // 1. pages alone: A2, A1, A1, B1
        var (noteA, sa) = PdfNote46c(engine, pdfA, notes);
        var (_, sb) = PdfNote46c(engine, pdfB, notes);
        var (docA, assetsA) = sa.ExportCopy();
        var (docB, assetsB) = sb.ExportCopy();
        var mixed = JsonSerializer.Deserialize<NoteDocument>(JsonSerializer.Serialize(docA))!;
        var clone = (NotePage p) => { var c = JsonSerializer.Deserialize<NotePage>(JsonSerializer.Serialize(p))!; c.Id = Guid.NewGuid(); foreach (var l in c.Layers) l.Id = Guid.NewGuid(); return c; };
        mixed.Pages = [clone(docA.Pages[1]), clone(docA.Pages[0]), clone(docA.Pages[0]), clone(docB.Pages[0])];
        var mixedAssets = new Dictionary<string, byte[]>(assetsA, StringComparer.Ordinal);
        foreach (var (k, v) in assetsB) mixedAssets[k] = v;
        string noteSha = Sha46(noteA);
        string outPages = Path.Combine(outDir, "pages.pdf");
        var r1 = NotePdfExport.ExportNative(mixed, mixedAssets, engine, outPages, work);
        True(r1.Kind == NotePdfExportKind.NativePages && r1.Pages == 4 && File.Exists(outPages) && Sha46(outPages) == r1.Sha256.ToUpperInvariant(), "pages alone: 4 pages written " + Json46(r1));
        var f1 = engine.Inspect(outPages);
        True(f1.Pages == 4 && Math.Abs(f1.PageSizes[3].Width - 400) < .01 && Math.Abs(f1.PageSizes[0].Height - 842) < .01, "page sizes follow the plan");
        True(engine.PageText(outPages, 0).Contains("Leaf page two") && engine.PageText(outPages, 1).Contains("Leaf page one") && engine.PageText(outPages, 2).Contains("Leaf page one")
             && engine.PageText(outPages, 3).Contains("Second source"), "the text is the original text, in the plan's order (selectable)");
        True(Directory.GetFileSystemEntries(work).Length == 0, "the work folder is empty afterwards");

        // 2. pages with ink
        sa.AddStroke(0, Stroke46(100, 100, 300, 100));
        sa.AddStroke(0, Stroke46(100, 200, 400, 260, "highlighter", "#FBC02D", 14, .5));
        sa.AddStroke(1, Samples46c(Enumerable.Range(0, 5000).Select(i => (60 + i * .14, 300 + 40 * Math.Sin(i / 50.0)))));
        for (int i = 0; i < 40; i++) sa.AddStroke(1, Stroke46(80 + i * 15, 700, 90 + i * 15, 760));
        var (inkDoc, inkAssets) = sa.ExportCopy();
        True(inkDoc.Pages.SelectMany(p => p.Layers[0].Elements).OfType<InkElement>().All(e => e.PdfAnnotation is { Anchor: not null }), "every stroke on the PDF pages carries its PDF mark");
        string outInk = Path.Combine(outDir, "ink.pdf");
        var r2 = NotePdfExport.ExportNative(inkDoc, inkAssets, engine, outInk, work);
        Console.WriteLine("  native+ink: " + Json46(r2));
        True(r2.Kind == NotePdfExportKind.NativeInk && r2.Pages == 2 && r2.Applies == 1, "pages with ink: one apply");
        var p0 = Inks46c(engine, outInk, 0);
        var p1 = Inks46c(engine, outInk, 1);
        // page 1: one ballpoint, one highlighter (different look → two annotations, highlighter first)
        True(p0.Count == 2 && Math.Abs(((double?)p0[0]["Definition"]?["Opacity"] ?? 0) - 128 / 255.0) < .002 && ((double?)p0[1]["Definition"]?["Opacity"] ?? 0) == 1,
            "page 1: highlighter (alpha 128) and pen as two annotations, highlighter first");
        True(p0.Concat(p1).All(e => (string?)e["Definition"]?["Content"] == ""), "no comment text on the ink annotations (a reader would show it)");
        // page 2: the 5000-point stroke in 2 pieces (4096 + 905 points, sharing one) + 40 strokes = 42 pieces of the same
        // look: the first piece fills an annotation's 8192 numbers alone, then 32 strokes, then 9
        var perAnnotation = p1.Select(e => (e["Definition"]?["Ink"] as JsonArray)?.Count ?? 0).ToList();
        True(perAnnotation.SequenceEqual([1, 32, 9]), "page 2: 42 stroke pieces as 1 + 32 + 9: " + string.Join(" + ", perAnnotation));
        True(((JsonArray)p1[0]["Definition"]!["Ink"]![0]!).Count == 8192 && ((JsonArray)p1[1]["Definition"]!["Ink"]![0]!).Count == 905 * 2, "the long stroke: 4096 and 905 points");
        True(engine.PageText(outInk, 0).Contains("Leaf page one") && engine.PageText(outInk, 1).Contains("Leaf page two"), "the text stays selectable under the ink");
        var hl = p0[0]["Definition"]!;
        True((string?)hl["Color"] == "FBC02D" && Math.Abs((double)hl["Opacity"]! - 128 / 255.0) < .001 && Math.Abs((double)hl["Border"]! - 14 * .75) < .001,
            "the highlighter: colour, test_notes alpha round(255 x 0.5) = 128, 14 units = 10.5 points " + hl.ToJsonString());

        // 2b. the engine keeps at most 1000 annotations in a document: 990 are written, 1020 are refused before writing
        string pdfC = TextPdf46c(engine, src, "c.pdf", Enumerable.Range(0, 6).Select(i => (595.0, 842.0, "Many " + i, 0)).ToArray());
        var (_, sc) = PdfNote46c(engine, pdfC, notes);
        for (int page = 0; page < 6; page++)
            for (int i = 0; i < 165; i++)
                sc.AddStroke(page, Stroke46(40 + i % 15 * 34, 120 + i / 15 * 60, 60 + i % 15 * 34, 140 + i / 15 * 60, color: i % 2 == 0 ? "#1976d2" : "#e53935"));
        var (manyDoc, manyAssets) = sc.ExportCopy();
        string outMany = Path.Combine(outDir, "many.pdf");
        var r3 = NotePdfExport.ExportNative(manyDoc, manyAssets, engine, outMany, work);
        True(r3.Annotations == 990 && r3.Applies == 1, "990 annotations (colours alternate, so none share) in one apply " + Json46(r3));
        True(Enumerable.Range(0, 6).All(p => Inks46c(engine, outMany, p).Count == 165), "each page reads back its 165 annotations");
        for (int page = 0; page < 6; page++)
            for (int i = 0; i < 5; i++) sc.AddStroke(page, Stroke46(40 + i * 34, 780, 60 + i * 34, 800, color: i % 2 == 0 ? "#e53935" : "#1976d2"));
        var (tooMany, tooManyAssets) = sc.ExportCopy();
        string outTooMany = Path.Combine(outDir, "too-many.pdf");
        Throws46c<NotePdfExportException>(() => NotePdfExport.ExportNative(tooMany, tooManyAssets, engine, outTooMany, work),
            ex => ex.Code == "EXPORT_ANNOTATION_LIMIT" && ex.Detail == "1020", "1020 annotations: over the engine's 1000");
        True(!File.Exists(outTooMany), "nothing written over the limit");

        // 3. refusals: nothing written
        var withBox = JsonSerializer.Deserialize<NoteDocument>(JsonSerializer.Serialize(inkDoc))!;
        withBox.Pages[0].Layers[0].Elements.Add(new TextElement { X = 50, Y = 50, Width = 100, Height = 40, Text = "box" });
        string refused = Path.Combine(outDir, "refused.pdf");
        Throws46c<NotSupportedException>(() => NotePdfExport.ExportNative(withBox, inkAssets, engine, refused, work),
            ex => ex.Message.StartsWith("Native overlay exports only InkElement", StringComparison.Ordinal), "a text box: test_notes' refusal");
        True(!File.Exists(refused), "nothing written for a refused note");

        string pdfR = TextPdf46c(engine, src, "r.pdf", (595, 842, "Turned", 90));
        var (_, sr) = PdfNote46c(engine, pdfR, notes);
        sr.AddStroke(0, Stroke46(100, 100, 300, 100));
        var (rotDoc, rotAssets) = sr.ExportCopy();
        Throws46c<NotePdfExportException>(() => NotePdfExport.ExportNative(rotDoc, rotAssets, engine, refused, work), ex => ex.Code == "EXPORT_ROTATED_PAGE", "a rotated page with ink");
        True(!File.Exists(refused), "nothing written for a rotated page");
        var rotPages = NotePdfExport.ExportNative(sr.Document, rotAssets, engine, Path.Combine(outDir, "rotated-pages.pdf"), work);
        True(rotPages.Kind == NotePdfExportKind.NativePages && engine.Inspect(rotPages.Path).PageSizes[0].Rotation == 90, "a rotated page without ink: exported as it is");

        string pdfBig = TextPdf46c(engine, src, "big.pdf", Enumerable.Range(0, 33).Select(i => (300.0, 300.0, "P" + i, 0)).ToArray());
        var (_, sbig) = PdfNote46c(engine, pdfBig, notes);
        sbig.AddStroke(0, Stroke46(50, 50, 200, 50));
        var (bigDoc, bigAssets) = sbig.ExportCopy();
        NotePdfExportException? bigProblem = null;
        try { NotePdfExport.ExportNative(bigDoc, bigAssets, engine, refused, work); }
        catch (NotePdfExportException ex) { bigProblem = ex; }
        True(bigProblem is not null && !File.Exists(refused), "33 pages with ink: the engine's annotation writer refuses, nothing written: " + bigProblem?.Message);

        File.WriteAllText(Path.Combine(outDir, "exists.pdf"), "keep");
        Throws46c<NotePdfExportException>(() => NotePdfExport.ExportNative(mixed, mixedAssets, engine, Path.Combine(outDir, "exists.pdf"), work), ex => ex.Code == "DESTINATION_EXISTS", "an existing target");
        True(File.ReadAllText(Path.Combine(outDir, "exists.pdf")) == "keep", "the existing file is untouched");

        True(Sha46(noteA) == noteSha && Sha46(pdfA) == shaA && Sha46(pdfB) == shaB, "the note and the source PDFs are unchanged");
        True(Directory.GetFileSystemEntries(work).Length == 0, "the work folder is empty at the end");
    }
}
