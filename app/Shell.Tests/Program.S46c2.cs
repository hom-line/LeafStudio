using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes;
using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Notes.Ink;
using DuplexScanPDF.Notes.Pdf;
using DuplexScanPDF.Notes.UI.Controls;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Notes.UI.Views;
using DuplexScanPDF.Shell.UI;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    /// <summary>A small PDF as bytes (not opened by these tests: the editor's PDF picture is not needed here).</summary>
    private static readonly byte[] MiniPdf46c = System.Text.Encoding.ASCII.GetBytes(
        "%PDF-1.4\n1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj\n2 0 obj<</Type/Pages/Kids[3 0 R]/Count 1>>endobj\n" +
        "3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]>>endobj\ntrailer<</Root 1 0 R>>\n%%EOF\n");

    private static string Sha46c(byte[] b) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(b)).ToLowerInvariant();

    /// <summary>A PDF-backed page of A4 (595 x 842 points = 793.33 x 1122.67 units), as 匯入 PDF makes it.</summary>
    private static NotePage PdfPage46c(byte[] pdf, int index = 0, PdfPageGeometry? geometry = null, bool legacy = false)
    {
        var g = geometry ?? new PdfPageGeometry(0, 0, 595, 842, 0);
        return new NotePage
        {
            Name = "PDF " + (index + 1), Width = g.DisplayWidth * 96 / 72, Height = g.DisplayHeight * 96 / 72,
            PdfBackground = new PdfBackgroundReference { AssetId = Sha46c(pdf), PageIndex = index, Geometry = legacy ? null : g },
            Layers = [new NoteLayer()],
        };
    }

    /// <summary>A note: page 1 paper, page 2 a PDF page.</summary>
    private static string MixedNote46c(string dir, string title)
    {
        var doc = new NoteDocument { Title = title, Pages = [new NotePage { Name = "paper", Layers = [new NoteLayer()] }, PdfPage46c(MiniPdf46c)] };
        string path = Path.Combine(dir, title + ".tnote");
        NoteArchive.Save(doc, path, new Dictionary<string, byte[]> { [Sha46c(MiniPdf46c)] = MiniPdf46c });
        return path;
    }

    /// <summary>The element's PDF mark is test_notes' (ForPage with the right kind, the anchor CaptureCurrentPage takes)
    /// and still matches the element (ValidateAnchor, Validate).</summary>
    private static void SameMark46c(NotePage page, NoteElement e, string kind, string what)
    {
        True(e.PdfAnnotation is { } a && a.Kind == kind && a.AssetId == page.PdfBackground!.AssetId && a.PageIndex == page.PdfBackground.PageIndex && a.Anchor is not null,
            what + ": PdfAnnotation " + kind + " " + Json46(e.PdfAnnotation!));
        var clone = JsonSerializer.Deserialize<NoteElement>(JsonSerializer.Serialize(e))!;
        clone.PdfAnnotation = PdfAnnotationService.ForPage(page, kind);
        PdfAnnotationPrecision.CaptureAnchor(page, clone);
        True(Json46(clone.PdfAnnotation!) == Json46(e.PdfAnnotation!), what + ": the same mark and anchor test_notes would store");
        PdfAnnotationPrecision.ValidateAnchor(page, e);
        PdfAnnotationService.Validate(page, e);
    }

    /// <summary>T143: PDF 文字註記 and PDF 螢光筆 (test_notes AddPdfText_Click, AddPdfHighlighter_Click) and the PDF mark
    /// of everything added on a PDF page (InkSurface_StrokeCollected, CaptureCurrentPage): not on a paper page (test_notes'
    /// messages), the values test_notes stores, anchors kept after moving and resizing, undo, saved and read back,
    /// English, 1024 wide.</summary>
    private static void T143PdfTextHighlighter()
    {
        // core
        string dir = NewDir("s46c-mark");
        string path = MixedNote46c(dir, "Marks");
        var s = InkEditSession.Open(Entry46(path), out _)!;
        var onPaper = s.AddStroke(0, Stroke46(100, 100, 300, 100))!;
        True(onPaper.PdfAnnotation is null, "a stroke on a paper page has no PDF mark");
        var hl = s.AddStroke(1, Stroke46(100, 200, 400, 240, "highlighter", "#FBC02D", 14, .5))!;
        SameMark46c(s.Page(1), hl, "highlighter", "highlighter stroke");
        var pen = s.AddStroke(1, Stroke46(100, 300, 400, 300))!;
        SameMark46c(s.Page(1), pen, "ink", "pen stroke");
        var box = s.AddTextBox(1)!;
        SameMark46c(s.Page(1), box, "text", "text box");
        var paperBox = s.AddTextBox(0)!;
        True(paperBox.PdfAnnotation is null, "a text box on a paper page has no PDF mark");
        var before = Json46(((TextElement)s.Elements(1).Single(e => e.Id == box.Id)).PdfAnnotation!.Anchor!);
        var t = s.BeginTransform(1, [box.Id])!;
        s.Move(t, 60, 40, false, 7);
        s.EndTransform(t);
        var moved = (TextElement)s.Elements(1).Single(e => e.Id == box.Id);
        True(Json46(moved.PdfAnnotation!.Anchor!) != before, "moving the box moves its PDF anchor");
        SameMark46c(s.Page(1), moved, "text", "moved text box");
        var t2 = s.BeginTransform(1, [pen.Id, hl.Id])!;
        s.Resize(t2, ResizeAnchor.SE, 40, 0);
        s.EndTransform(t2);
        foreach (var i in s.Ink(1)) SameMark46c(s.Page(1), i, i.PenStyle == "highlighter" ? "highlighter" : "ink", "resized " + i.PenStyle);
        s.Undo();
        SameMark46c(s.Page(1), s.Ink(1).Single(i => i.Id == pen.Id), "ink", "after undo");
        var saved = s.Save(new RestorePointStore(NewDir("s46c-mark-restore")));
        True(saved.Items.Single().Status == "WRITTEN", "saved: " + Json46(saved.Items));
        var again = InkEditSession.Open(Entry46(path), out _)!;
        foreach (var e in again.Elements(1)) SameMark46c(again.Page(1), e, e switch { TextElement => "text", InkElement { PenStyle: "highlighter" } => "highlighter", _ => "ink" }, "read back " + e.GetType().Name);
        True(again.Elements(0).All(e => e.PdfAnnotation is null), "the paper page's items still have no mark");

        // screen
        var (window, vm, _, view, ink) = OpenInk46("ink143", ShellText.Zh, 1280, root => { MixedNote46c(root, "Ink 143"); return "Ink 143"; });
        try
        {
            var canvas = Named<InkPageCanvas>(view, InkNames.Canvas);
            var session = ink.Session!;
            True(Named<Button>(view, InkNames.PdfText).Content as string == "PDF 文字註記" || Named<Button>(view, InkNames.PdfText).IsEffectivelyVisible, "PDF 文字註記 shows");
            int count = session.Elements(0).Count;
            Click46(window, view, InkNames.PdfText);
            True(session.Elements(0).Count == count && ink.Message == "請先匯入 PDF，再加入 PDF 文字註記。", "a paper page: test_notes' message, nothing added: " + ink.Message);
            Click46(window, view, InkNames.PdfHighlighter);
            True(ink.Style == "ballpoint" && ink.Message == "請先匯入 PDF，再使用 PDF 螢光筆。", "a paper page: the highlighter is not chosen: " + ink.Message);

            ink.NextCommand.Execute(null);
            Pump(() => ink.PageIndex == 1);
            Click46(window, view, InkNames.PdfHighlighter);
            True(ink.Style == "highlighter" && !ink.Calibrate && ink.IsPen && ink.Message == "PDF 螢光筆：在底圖上書寫；只會修改獨立標註層。",
                $"PDF 螢光筆: highlighter, calibration off, pen, test_notes' help line ({ink.Style}, {ink.Calibrate}, {ink.Message})");
            Stroke(window, canvas, Page46(canvas, ink, 120, 300, 420, 320));
            var drawn = session.Ink(1).Last();
            True(drawn.PenStyle == "highlighter", "the stroke is a highlighter stroke");
            SameMark46c(session.Page(1), drawn, "highlighter", "drawn highlighter");
            ink.StyleCommand.Execute("ballpoint");
            ink.Calibrate = true;
            Pump(() => true);
            var held = HeldStroke46(window, canvas, ink, Trace46("rectangle", 150, 500, 200, 120));
            var shape = session.Ink(1).Last();
            True(held.Previewed && shape.GeometryKind == "rectangle", "a held stroke on the PDF page becomes a rectangle");
            SameMark46c(session.Page(1), shape, "ink", "calibrated shape");
            Click46(window, view, InkNames.PdfText);
            var note = session.Elements(1).OfType<TextElement>().Last();
            True(ink.EditingText == note.Id, "PDF 文字註記 adds a text box and edits it");
            SameMark46c(session.Page(1), note, "text", "PDF text note");
            ink.EndTextEdit();
            Click46(window, view, InkNames.Select);
            ink.SelectIn(new PageRect(note.X + 130, note.Y + 70, 6, 6));
            True(ink.Selection.Count == 1 && ink.Selection.Contains(note.Id), "the note is selected");
            Drag46(window, canvas, ink, note.X + 140, note.Y + 80, note.X + 200, note.Y + 140, 6);
            var dragged = (TextElement)session.Elements(1).Single(e => e.Id == note.Id);
            // the drag is 60 x 60; smart alignment may snap it to the other items' edges
            True(dragged.X - note.X > 40 && dragged.Y - note.Y > 40, $"the note moved by dragging ({dragged.X - note.X:0.#}, {dragged.Y - note.Y:0.#})");
            SameMark46c(session.Page(1), dragged, "text", "dragged PDF text note");
        }
        finally { Close(window, vm); }

        var (w2, vm2, _, view2, ink2) = OpenInk46("ink143-en", ShellText.En, 1024, root => { MixedNote46c(root, "Ink 143 en"); return "Ink 143 en"; });
        try
        {
            var leftovers = new List<string>();
            NoChinese(view2, "ink editor", leftovers);
            True(leftovers.Count == 0, "English: " + string.Join("; ", leftovers.Take(5)));
            Click46(w2, view2, InkNames.PdfText);
            True(ink2.Message == "Import a PDF first, then add a PDF text note.", "English message: " + ink2.Message);
            foreach (string name in new[] { InkNames.PdfText, InkNames.PdfHighlighter, InkNames.ExportPdf })
            {
                var c = Named<Control>(view2, name);
                var r = c.TranslatePoint(new Point(c.Bounds.Width, c.Bounds.Height), w2);
                True(c.IsEffectivelyVisible && r is { } p && p.X <= 1024.5 && p.Y <= w2.Height + .5, $"1024 wide: {name} inside the window ({r})");
            }
        }
        finally { Close(w2, vm2); }
    }

    // ------------------------------------------------------------------ T144
    /// <summary>test_notes ExportPdfUnified_Click 【是】, literally, with its own vendored plans; the legacy step is
    /// PdfLegacyGeometryResolver's effect for these fixtures (a missing Geometry gets the source's).</summary>
    private static string TestNotesWay46c(NoteDocument note, IReadOnlyDictionary<string, byte[]> assets, PdfPageGeometry source)
    {
        try
        {
            bool canComposeNative;
            try { _ = PdfNativeCompositionPlan.Create(note, assets); canComposeNative = true; }
            catch (NotSupportedException) { canComposeNative = false; }
            if (canComposeNative) return "pages";
            // PdfLegacyGeometryResolver.ResolveForExport, transcribed (its PDFium page facts are `source` here)
            var candidate = JsonSerializer.Deserialize<NoteDocument>(JsonSerializer.Serialize(note))!;
            foreach (var p in candidate.Pages)
            {
                if (p.PdfBackground is not { } bg) continue;
                if (bg.Geometry is { } existing && !(existing.RotationDegrees == source.RotationDegrees && Math.Abs(existing.Left - source.Left) <= .01
                        && Math.Abs(existing.Bottom - source.Bottom) <= .01 && Math.Abs(existing.Width - source.Width) <= .01 && Math.Abs(existing.Height - source.Height) <= .01))
                    throw new InvalidDataException($"PDF page {bg.PageIndex + 1} saved geometry differs from source.");
                double w = source.DisplayWidth * (96.0 / 72.0), h = source.DisplayHeight * (96.0 / 72.0);
                if (Math.Abs(p.Width - w) > .05 || Math.Abs(p.Height - h) > .05)
                    throw new NotSupportedException($"Legacy PDF page {bg.PageIndex + 1} has canvas {p.Width:0.##} x {p.Height:0.##} DIP, but the actual source geometry needs " +
                        $"{w:0.##} x {h:0.##} DIP. Export was stopped to avoid moving the annotations; original .tnote is unchanged.");
                bg.Geometry ??= source;
            }
            _ = PdfNativeInkCompositionPlan.Create(candidate, assets);
            return "ink";
        }
        catch (Exception ex) { return "refused " + ex.GetType().Name + ": " + ex.Message; }
    }

    private static string LeafWay46c(NoteDocument note, IReadOnlyDictionary<string, byte[]> assets, PdfPageGeometry source)
    {
        var facts = new PdfFacts("", false, false, 3,
            Enumerable.Range(0, 3).Select(_ => new PdfPageSize(source.DisplayWidth, source.DisplayHeight, source.RotationDegrees,
                new PdfCropBox(source.Left, source.Bottom, source.Width, source.Height))).ToList());
        try
        {
            var plan = NotePdfExport.PlanNative(note, assets, _ => facts);
            if (plan.Kind == NotePdfExportKind.NativePages) return "pages";
            _ = NotePdfExport.InkAnnotations(plan.Resolved!, plan.Ink!, p => (plan.Resolved!.Pages[p].Width * .75, plan.Resolved.Pages[p].Height * .75));
            return "ink";
        }
        catch (Exception ex) { return "refused " + ex.GetType().Name + ": " + ex.Message; }
    }

    /// <summary>T144: Leaf decides 高品質原生 exactly as test_notes does (its own plans, in its own order) for the spec's
    /// list — one PDF, reordered, repeated, two PDFs, paper page, text box, picture, calibrated shape, hidden layer, old
    /// notes without Geometry (matching and not), rotated or off-page stroke, stale anchor, paper template — with the one
    /// known difference (a rotated PDF page with ink). The ink annotations put every point where test_notes' vector
    /// export puts it (PdfCoordinateMapper.ToPdf, 0.001 points), with its width, colour and alpha. 相容模式 refuses what
    /// test_notes' renderer refuses.</summary>
    private static void T144PdfExportRules()
    {
        byte[] a = MiniPdf46c, b = [.. MiniPdf46c, (byte)'\n'];
        var assets = new Dictionary<string, byte[]> { [Sha46c(a)] = a, [Sha46c(b)] = b };
        var g = new PdfPageGeometry(0, 0, 595, 842, 0);
        NoteDocument Doc(params NotePage[] pages) => new() { Title = "rules", Pages = [.. pages] };
        InkElement Ink(NotePage page, double x0, double y0, double x1, double y1, string style = "ballpoint")
        {
            var e = Line46(x0, y0, x1, y1, style);
            e.PdfAnnotation = PdfAnnotationService.ForPage(page, style == "highlighter" ? "highlighter" : "ink");
            if (e.PdfAnnotation is not null) PdfAnnotationPrecision.CaptureAnchor(page, e);
            return e;
        }
        NotePage With(NotePage p, params Func<NotePage, NoteElement>[] items) { foreach (var f in items) p.Layers[0].Elements.Add(f(p)); return p; }

        var cases = new List<(string Name, NoteDocument Doc, string Expect)>
        {
            ("one PDF", Doc(PdfPage46c(a)), "pages"),
            ("reordered", Doc(PdfPage46c(a, 1), PdfPage46c(a, 0)), "pages"),
            ("repeated", Doc(PdfPage46c(a), PdfPage46c(a)), "pages"),
            ("two PDFs", Doc(PdfPage46c(a), PdfPage46c(b)), "pages"),
            ("paper page", Doc(PdfPage46c(a), new NotePage { Name = "paper", Layers = [new NoteLayer()] }), "refused"),
            ("text box", Doc(With(PdfPage46c(a), p => new TextElement { X = 50, Y = 50, Width = 120, Height = 60, Text = "t", PdfAnnotation = PdfAnnotationService.ForPage(p, "text") })), "refused"),
            ("picture", Doc(With(PdfPage46c(a), _ => new ImageElement { X = 50, Y = 50, Width = 40, Height = 40, AssetId = Sha46c(a) })), "refused"),
            ("ink", Doc(With(PdfPage46c(a), p => Ink(p, 100, 100, 300, 120), p => Ink(p, 100, 200, 300, 200, "highlighter"))), "ink"),
            ("calibrated shape", Doc(With(PdfPage46c(a), p => { var e = Ink(p, 100, 400, 300, 400); e.GeometryKind = "line"; return e; })), "ink"),
            ("ink on two PDFs, reordered", Doc(With(PdfPage46c(b), p => Ink(p, 50, 50, 90, 90)), With(PdfPage46c(a, 1), p => Ink(p, 60, 60, 80, 80))), "ink"),
            ("hidden layer", Doc(new Func<NotePage>(() => { var p = With(PdfPage46c(a), q => Ink(q, 100, 100, 200, 100)); p.Layers[0].IsVisible = false; return p; })()), "refused"),
            ("old note, no Geometry", Doc(With(PdfPage46c(a, legacy: true), p => Ink(p, 100, 100, 200, 100))), "ink"),
            ("old note, canvas differs", Doc(new Func<NotePage>(() => { var p = With(PdfPage46c(a, legacy: true), q => Ink(q, 100, 100, 200, 100)); p.Width = 700; return p; })()), "refused"),
            ("rotated stroke", Doc(With(PdfPage46c(a), p => { var e = Ink(p, 100, 100, 200, 100); e.RotationDegrees = 30; return e; })), "refused"),
            ("off-page stroke", Doc(With(PdfPage46c(a), p => Ink(p, 100, 100, 900, 100))), "refused"),
            ("stale anchor", Doc(With(PdfPage46c(a), p => { var e = Ink(p, 100, 100, 200, 100); e.Samples[0] = new InkSample { X = 150, Y = 150, Pressure = .5 }; return e; })), "refused"),
            ("paper template on a PDF page", Doc(new Func<NotePage>(() => { var p = PdfPage46c(a); p.Template = new PageTemplateSettings { Kind = "lined" }; return p; })()), "refused"),
        };
        foreach (var (name, doc, expect) in cases)
        {
            string tn = TestNotesWay46c(doc, assets, g), leaf = LeafWay46c(doc, assets, g);
            Console.WriteLine($"  {name}: {leaf}");
            True(leaf == tn, $"{name}: Leaf decides as test_notes (test_notes: {tn}; Leaf: {leaf})");
            True(leaf.StartsWith(expect, StringComparison.Ordinal), $"{name}: expected {expect}, got {leaf}");
        }
        var legacyMismatch = LeafWay46c(cases.Single(c => c.Name == "old note, canvas differs").Doc, assets, g);
        True(legacyMismatch.Contains("Legacy PDF page 1 has canvas 700 x 1122.67 DIP, but the actual source geometry needs 793.33 x 1122.67 DIP. Export was stopped to avoid moving the annotations; original .tnote is unchanged.", StringComparison.Ordinal),
            "an old note whose canvas differs: test_notes' resolver message " + legacyMismatch);

        // the known difference: a rotated PDF page with ink
        var turned = new PdfPageGeometry(0, 0, 595, 842, 90);
        var rot = Doc(With(PdfPage46c(a, geometry: turned), p => Ink(p, 100, 100, 300, 100)));
        string tnRot = TestNotesWay46c(rot, assets, turned), leafRot = LeafWay46c(rot, assets, turned);
        True(tnRot == "ink" && leafRot.Contains("EXPORT_ROTATED_PAGE", StringComparison.Ordinal), $"known difference: test_notes draws ink on a rotated page, Leaf refuses ({tnRot} / {leafRot})");

        // where the points land
        var inkDoc = cases.Single(c => c.Name == "ink on two PDFs, reordered").Doc;
        var both = Doc(With(PdfPage46c(a), p => Ink(p, 100, 100, 300, 120), p => Ink(p, 120, 220, 330, 260, "highlighter"), p => Ink(p, 400, 600, 600, 900, "pencil")), inkDoc.Pages[0], inkDoc.Pages[1]);
        var plan = PdfNativeInkCompositionPlan.Create(both, assets);
        var annotations = NotePdfExport.InkAnnotations(both, plan, p => (both.Pages[p].PdfBackground!.Geometry!.Value.DisplayWidth, both.Pages[p].PdfBackground!.Geometry!.Value.DisplayHeight));
        int compared = 0;
        double worst = 0;
        for (int p = 0; p < both.Pages.Count; p++)
        {
            var geo = both.Pages[p].PdfBackground!.Geometry!.Value;
            var mine = annotations.Where(x => x.Page == p).ToList();
            var strokes = plan.StrokesByPage[p];
            // highlighters first, then the others, each group in the page's order
            var ordered = strokes.Where(s => s.Highlighter).Concat(strokes.Where(s => !s.Highlighter)).ToList();
            var pieces = mine.SelectMany(x => ((JsonArray)x.Spec["Ink"]!).Select(r => (Spec: x.Spec, Row: (JsonArray)r!))).ToList();
            True(pieces.Count == ordered.Count, $"page {p + 1}: one piece per stroke ({pieces.Count}/{ordered.Count})");
            for (int k = 0; k < ordered.Count; k++)
            {
                var (spec, row) = pieces[k];
                var vs = ordered[k];
                True(Math.Abs((double)spec["Border"]! - Math.Round(vs.WidthPoints, 3)) < 1e-9 && (string)spec["Color"]! == $"{vs.Red:X2}{vs.Green:X2}{vs.Blue:X2}"
                     && Math.Abs((double)spec["Opacity"]! - Math.Round(vs.Alpha / 255.0, 4)) < 1e-9, $"page {p + 1} stroke {k + 1}: width, colour and alpha are test_notes'");
                True(row.Count == vs.Points.Length * 2, $"page {p + 1} stroke {k + 1}: every point ({row.Count / 2}/{vs.Points.Length})");
                for (int i = 0; i < vs.Points.Length; i++)
                {
                    double rawX = geo.Left + (double)row[i * 2]!, rawY = geo.Bottom + geo.DisplayHeight - (double)row[i * 2 + 1]!;
                    worst = Math.Max(worst, Math.Max(Math.Abs(rawX - vs.Points[i].X), Math.Abs(rawY - vs.Points[i].Y)));
                    compared++;
                }
            }
        }
        True(compared > 100 && worst <= .001, $"{compared} points land where test_notes' vector export puts them (worst {worst:0.0000} points)");

        // 相容模式
        var hidden = cases.Single(c => c.Name == "hidden layer").Doc;
        Throws46c<NotSupportedException>(() => NotePdfExport.CheckCompatible(hidden, assets), ex => ex.Message == "Hidden annotation contents cannot be silently omitted.", "相容模式: a hidden layer with content");
        Throws46c<NotSupportedException>(() => NotePdfExport.CompatiblePixels(new NotePage { Width = 4097, Height = 100 }), ex => ex.Message == "Page size exceeds safe PDF compatibility export limits.", "相容模式: a page over 4096 units");
        Throws46c<NotSupportedException>(() => NotePdfExport.CompatiblePixels(new NotePage { Width = 3000, Height = 3000 }), ex => ex.Message == "High-resolution page exceeds the 5M pixel export budget.", "相容模式: over 5M pixels");
        var px = NotePdfExport.CompatiblePixels(PdfPage46c(a));
        True(px == ((int)Math.Ceiling(595 * 96 / 72.0 * 1.5), (int)Math.Ceiling(842 * 96 / 72.0 * 1.5)), "相容模式: 1.5 pixels per unit (" + px + ")");
        foreach (var name in new[] { "paper page", "text box", "picture" }) NotePdfExport.CheckCompatible(cases.Single(c => c.Name == name).Doc, assets);
        // test_notes PdfiumCompatibilityExporter preflight: a missing or altered picture or PDF stops the export.
        var missing = Doc(With(PdfPage46c(a), _ => new ImageElement { X = 50, Y = 50, Width = 40, Height = 40, AssetId = new string('0', 64) }));
        var altered = new Dictionary<string, byte[]> { [Sha46c(a)] = [.. a, (byte)' '] };
        foreach (var (what, d, s) in new[] { ("a missing picture", missing, (IReadOnlyDictionary<string, byte[]>)assets), ("an altered PDF", Doc(PdfPage46c(a)), altered) })
            Throws46c<InvalidDataException>(() => NotePdfExport.CheckCompatible(d, s), ex => ex.Message == "PDF/image asset missing, oversized or SHA-256 mismatch.", "相容模式: " + what);
        Throws46c<NotSupportedException>(() => NotePdfExport.CheckCompatible(Doc(With(PdfPage46c(a), _ => new PdfPageReferenceElement { X = 10, Y = 10, Width = 50, Height = 50, AssetId = Sha46c(a) })), assets),
            ex => ex.Message == "Embedded PDF object requires promotion to a page background.", "相容模式: an embedded PDF object");
        // An engine without CropBox facts: a code the screen shows, never an unknown exception.
        var noCrop = new PdfFacts(Sha46c(a), false, false, 2, [new PdfPageSize(595, 842, 0), new PdfPageSize(595, 842, 0)]);
        Throws46c<NotePdfExportException>(() => NotePdfExport.ResolveLegacyGeometry(cases.Single(c => c.Name == "old note, no Geometry").Doc, assets, _ => noCrop),
            ex => ex.Code == "ENGINE_TOO_OLD", "an engine without CropBox facts");
    }

    // ------------------------------------------------------------------ T145 (screen)
    private static (double Mean, double Over32) Diff46c(byte[] a, byte[] b)
    {
        long sum = 0, over = 0;
        int n = Math.Min(a.Length, b.Length) / 4;
        for (int i = 0; i < n; i++)
        {
            int d = 0;
            for (int c = 0; c < 3; c++) d = Math.Max(d, Math.Abs(a[i * 4 + c] - b[i * 4 + c]));
            sum += d;
            if (d > 32) over++;
        }
        return (sum / (double)n, over / (double)n);
    }

    /// <summary>T145 (screen): 匯出 PDF in the editor with the real engine — the choice and 取消, a save dialog closed
    /// without a name, 高品質原生 refused with test_notes' reason for a note with a text box (nothing written), 相容模式
    /// with unsaved changes on paper and PDF pages (read back: pages, sizes; each page against the editor's drawing),
    /// an existing name refused, the note file unchanged; English and 1024 wide; the longest pause while a 100-page note
    /// is exported (native pages, native with ink refused by the engine's 32-page limit, compatible).</summary>
    private static void T145PdfExportScreen()
    {
        if (Worker46c() is null) { Console.WriteLine("WARN T145 screen not run: no engine/bin in " + _repo); return; }
        var engine = Engine46c("s46c-screen");
        string src = NewDir("s46c-screen-src"), outDir = NewDir("s46c-screen-out");
        string pdf = TextPdf46c(engine, src, "Export 145.pdf", (595, 842, "Screen page one", 0), (595, 842, "Screen page two", 0));
        string? notePath = null;
        var (window, vm, _, view, ink) = OpenInk46("ink145", ShellText.Zh, 1280, root =>
        {
            var made = PdfNoteBuilder.Create(pdf, root, engine);
            notePath = made.NotePath;
            return "Export 145";
        }, engine);
        try
        {
            string noteSha = Sha46(notePath!);
            var canvas = Named<InkPageCanvas>(view, InkNames.Canvas);
            var session = ink.Session!;
            Pump(() => ink.Background?.PdfBackground is not null, 20);
            Click46(window, view, InkNames.PdfHighlighter);
            Stroke(window, canvas, Page46(canvas, ink, 100, 160, 500, 170));
            ink.StyleCommand.Execute("ballpoint");
            Stroke(window, canvas, Page46(canvas, ink, 100, 400, 600, 520));
            Click46(window, view, InkNames.PdfText);
            ink.EndTextEdit();
            ink.AddPageCommand.Execute(null);
            Pump(() => session.PageCount == 3);
            True(ink.HasUnsaved, "unsaved changes (they are exported as they are)");

            Click46(window, view, InkNames.ExportPdf);
            True(ink.AskingExport && Named<Control>(view, InkNames.ExportAsk).IsEffectivelyVisible, "匯出 PDF asks first");
            Click46(window, view, InkNames.ExportCancel);
            True(!ink.AskingExport, "取消 closes the question");
            string? asked = null;
            ink.PickPdfTarget = (name, native) => { asked = name; return Task.FromResult<string?>(null); };
            Click46(window, view, InkNames.ExportPdf);
            Click46(window, view, InkNames.ExportNative);
            Pump(() => !ink.IsExporting);
            True(asked == "Export 145.pdf" && ink.LastExport is null && Directory.GetFiles(outDir).Length == 0, "the save dialog closed without a name: nothing written (" + asked + ")");

            string native = Path.Combine(outDir, "native.pdf");
            ink.PickPdfTarget = (_, _) => Task.FromResult<string?>(native);
            Click46(window, view, InkNames.ExportPdf);
            Click46(window, view, InkNames.ExportNative);
            Pump(() => !ink.IsExporting, 60);
            True(!File.Exists(native) && ink.LastExportProblem is { } np && ink.Message.StartsWith("PDF 未匯出，原始筆記與 PDF 未修改。", StringComparison.Ordinal),
                "高品質原生 with a paper page and a text box: refused, nothing written: " + ink.Message);

            string compatible = Path.Combine(outDir, "compatible.pdf");
            ink.PickPdfTarget = (_, _) => Task.FromResult<string?>(compatible);
            double keep = _maxUiSlice;
            _maxUiSlice = 0;
            Click46(window, view, InkNames.ExportPdf);
            Click46(window, view, InkNames.ExportCompatible);
            Pump(() => !ink.IsExporting, 120);
            double compatSlice = _maxUiSlice;
            _maxUiSlice = Math.Max(keep, _maxUiSlice);
            True(ink.LastExport is { Kind: NotePdfExportKind.Compatible, Pages: 3 } && File.Exists(compatible), "相容模式: 3 pages written: " + ink.Message + " " + ink.LastExportProblem?.Message);
            True(ink.Message.StartsWith("相容模式 PDF 已輸出：compatible.pdf", StringComparison.Ordinal), "test_notes' finished message: " + ink.Message);
            var facts = engine.Inspect(compatible);
            True(facts.Pages == 3 && Enumerable.Range(0, 3).All(i => Math.Abs(facts.PageSizes[i].Width - session.Page(i).Width * .75) < .05 && Math.Abs(facts.PageSizes[i].Height - session.Page(i).Height * .75) < .05),
                "each page has the note page's size in points");

            // each page against the editor's own drawing of it
            var (doc, assets) = session.ExportCopy();
            var diffs = new List<string>();
            double worstMean = 0, worstOver = 0;
            for (int i = 0; i < 3; i++)
            {
                var (w, h) = NotePdfExport.CompatiblePixels(doc.Pages[i]);
                var rendered = engine.Render(compatible, i, w, h);
                var drawing = ink.CompatiblePage(doc, assets, engine, i);
                Pump(() => drawing.IsCompleted, 30);
                byte[] want = drawing.Result;
                var (mean, over) = Diff46c(want, rendered.Bgra);
                worstMean = Math.Max(worstMean, mean);
                worstOver = Math.Max(worstOver, over);
                diffs.Add($"page {i + 1}: mean {mean:0.00}/255, {over * 100:0.00}% pixels over 32");
            }
            Console.WriteLine("  compatible vs editor drawing: " + string.Join("; ", diffs));
            Measurements["s46c_compatible_mean_diff"] = Math.Round(worstMean, 3);
            Measurements["s46c_compatible_over32_share"] = Math.Round(worstOver, 5);
            Measurements["s46c_compatible_size_bytes"] = new FileInfo(compatible).Length;
            True(worstMean <= 1 && worstOver <= .005, $"相容模式 pages match the editor's drawing (user threshold 2026-11-22: mean <= 1, over-32 <= 0.5%): mean {worstMean:0.00}, over-32 {worstOver:P2}");

            Click46(window, view, InkNames.ExportPdf);
            Click46(window, view, InkNames.ExportCompatible);
            Pump(() => !ink.IsExporting, 120);
            True(ink.LastExportProblem?.Code == "DESTINATION_EXISTS" && ink.Message.Contains("已經有同名的檔案（compatible.pdf），不會覆寫", StringComparison.Ordinal), "an existing name: refused: " + ink.Message);
            True(Sha46(notePath!) == noteSha, "the note file is unchanged by exporting");
            Measurements["s46c_export_max_pause_small_s"] = Math.Round(compatSlice, 3);
        }
        finally { Close(window, vm); }

        // English, 1024 wide
        var engineEn = Engine46c("s46c-screen-en");
        string pdfEn = TextPdf46c(engineEn, src, "Export en.pdf", (595, 842, "English", 0));
        var (w2, vm2, _, view2, ink2) = OpenInk46("ink145-en", ShellText.En, 1024, root => { PdfNoteBuilder.Create(pdfEn, root, engineEn); return "Export en"; }, engineEn);
        try
        {
            Click46(w2, view2, InkNames.ExportPdf);
            Pump(() => true);
            var leftovers = new List<string>();
            NoChinese(view2, "ink editor with the export question", leftovers);
            True(leftovers.Count == 0, "English: " + string.Join("; ", leftovers.Take(5)));
            foreach (string name in new[] { InkNames.ExportNative, InkNames.ExportCompatible, InkNames.ExportCancel })
            {
                var c = Named<Control>(view2, name);
                var r = c.TranslatePoint(new Point(c.Bounds.Width, c.Bounds.Height), w2);
                True(c.IsEffectivelyVisible && r is { } p && p.X <= 1024.5 && p.Y <= w2.Height + .5, $"1024 wide: {name} inside the window ({r})");
            }
            Click46(w2, view2, InkNames.ExportCancel);
            string enOut = Path.Combine(outDir, "en.pdf");
            ink2.PickPdfTarget = (_, _) => Task.FromResult<string?>(enOut);
            Click46(w2, view2, InkNames.ExportPdf);
            Click46(w2, view2, InkNames.ExportNative);
            Pump(() => !ink2.IsExporting, 60);
            True(ink2.LastExport?.Kind == NotePdfExportKind.NativePages && ink2.Message.StartsWith("Native PDF pages exported: en.pdf", StringComparison.Ordinal), "English: native pages exported: " + ink2.Message);
        }
        finally { Close(w2, vm2); }

        // pauses: a 100-page note, both ways
        var engine100 = Engine46c("s46c-screen-100");
        string pdf100 = TextPdf46c(engine100, src, "Hundred.pdf", Enumerable.Range(0, 100).Select(i => (595.0, 842.0, "Page " + (i + 1), 0)).ToArray());
        var (w3, vm3, _, view3, ink3) = OpenInk46("ink145-100", ShellText.Zh, 1280, root => { PdfNoteBuilder.Create(pdf100, root, engine100); return "Hundred"; }, engine100);
        double nativeSlice, compatSlice100, nativeSeconds, compatSeconds;
        try
        {
            var canvas = Named<InkPageCanvas>(view3, InkNames.Canvas);
            string n100 = Path.Combine(outDir, "hundred-native.pdf"), c100 = Path.Combine(outDir, "hundred-compatible.pdf"), i100 = Path.Combine(outDir, "hundred-ink.pdf");
            double keep = _maxUiSlice;
            _maxUiSlice = 0;
            ink3.PickPdfTarget = (_, _) => Task.FromResult<string?>(n100);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Click46(w3, view3, InkNames.ExportPdf);
            Click46(w3, view3, InkNames.ExportNative);
            Pump(() => !ink3.IsExporting, 300);
            nativeSeconds = sw.Elapsed.TotalSeconds;
            nativeSlice = _maxUiSlice;
            True(ink3.LastExport is { Kind: NotePdfExportKind.NativePages, Pages: 100 }, "100 pages, native: " + ink3.Message);
            Stroke(w3, canvas, Page46(canvas, ink3, 100, 160, 500, 170));
            ink3.PickPdfTarget = (_, _) => Task.FromResult<string?>(i100);
            Click46(w3, view3, InkNames.ExportPdf);
            Click46(w3, view3, InkNames.ExportNative);
            Pump(() => !ink3.IsExporting, 300);
            True(!File.Exists(i100) && ink3.LastExportProblem?.Code == "WM_32_PAGE_LIMIT" && ink3.Message.Contains("最多 32 頁", StringComparison.Ordinal),
                "100 pages with ink, native: the engine's 32-page limit, nothing written: " + ink3.Message);
            nativeSlice = Math.Max(nativeSlice, _maxUiSlice);
            _maxUiSlice = 0;
            ink3.PickPdfTarget = (_, _) => Task.FromResult<string?>(c100);
            sw.Restart();
            Click46(w3, view3, InkNames.ExportPdf);
            Click46(w3, view3, InkNames.ExportCompatible);
            Pump(() => !ink3.IsExporting, 900);
            compatSeconds = sw.Elapsed.TotalSeconds;
            compatSlice100 = _maxUiSlice;
            _maxUiSlice = Math.Max(keep, Math.Max(nativeSlice, compatSlice100));
            True(ink3.LastExport is { Kind: NotePdfExportKind.Compatible, Pages: 100 }, "100 pages, compatible: " + ink3.Message);
            Measurements["s46c_compatible_100_size_bytes"] = new FileInfo(c100).Length;
        }
        finally { Close(w3, vm3); }
        Measurements["s46c_export_100_native_s"] = Math.Round(nativeSeconds, 3);
        Measurements["s46c_export_100_compatible_s"] = Math.Round(compatSeconds, 3);
        Measurements["s46c_export_100_max_pause_native_s"] = Math.Round(nativeSlice, 3);
        Measurements["s46c_export_100_max_pause_compatible_s"] = Math.Round(compatSlice100, 3);
        Console.WriteLine($"  export 100 pages: native {nativeSeconds:0.0}s (longest pause {nativeSlice:0.000}s), compatible {compatSeconds:0.0}s (longest pause {compatSlice100:0.000}s)");
        True(Math.Max(nativeSlice, compatSlice100) < 1.5, $"exporting 100 pages: longest UI pause {Math.Max(nativeSlice, compatSlice100):0.000}s < 1.5s");
    }

    private static void T145PdfExport()
    {
        T145PdfExportCore();
        T145PdfExportScreen();
    }
}
