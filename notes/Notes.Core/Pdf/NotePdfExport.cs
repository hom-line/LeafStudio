using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using DuplexScanPDF.Notes.Engine;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.Pdf;

/// <summary>S4.6c: which file 匯出 PDF wrote (test_notes ExportPdfUnified_Click's three results).</summary>
public enum NotePdfExportKind
{
    /// <summary>高品質原生, no notes on the pages: the PDF pages themselves (PdfNativeCompositionPlan).</summary>
    NativePages,
    /// <summary>高品質原生 with ink: the PDF pages, then the ink as PDF Ink annotations (D219 A).</summary>
    NativeInk,
    /// <summary>相容模式: one picture per page.</summary>
    Compatible,
}

/// <summary>S4.6c: a PDF export that stopped. <see cref="Code"/> is the engine's code (EngineException) or the export's
/// own (EXPORT_...); <see cref="Detail"/> is the reason as the engine or test_notes' plans give it.</summary>
public sealed class NotePdfExportException(string code, string detail = "") : Exception(code + (detail.Length > 0 ? ": " + detail : ""))
{
    public string Code { get; } = code;
    public string Detail { get; } = detail;
}

public sealed record NotePdfExportResult(string Path, string Sha256, int Pages, NotePdfExportKind Kind, int Annotations = 0, int Applies = 0);

/// <summary>S4.6c 匯出 PDF (spec S4_6C_NOTES_PDF_SPEC 2, D218 A): what may be exported and how the pages are ordered come
/// from test_notes' own plans (vendored unchanged: PdfNativeCompositionPlan, PdfNativeInkCompositionPlan); the file is
/// written by the DuplexScanPDF engine, never by a second PDFium (pdf-build for pages and pictures, review-apply for
/// the ink). Only new files are written (D32 WN): the target must not exist, the note and the PDFs it holds are only
/// read. Every result is read back through the engine before it is reported.</summary>
public static class NotePdfExport
{
    /// <summary>test_notes PdfCompatibilityPageRenderer: 1.5 pixels per unit, at most 4096 x 4096 and 5,000,000 pixels,
    /// JPEG quality 94, at most 16 MiB per page.</summary>
    public const double CompatiblePixelsPerUnit = 1.5;
    public const int CompatibleMaxPixels = 5_000_000, CompatibleMaxSide = 4096, JpegQuality = 94, MaxPageJpegBytes = 16 * 1024 * 1024;
    /// <summary>The engine's review-apply limits (DspEngine AnnotationPolicy, ReviewWriter, Leaf WmPlan): 32 strokes and
    /// 8192 numbers in one Ink annotation, at most 1000 annotations in a document, a border of 0.25 to 20 points.</summary>
    public const int MaxStrokesPerAnnotation = 32, MaxNumbersPerAnnotation = 8192, MaxPointsPerStroke = 4096, MaxChangesPerApply = 1000;
    public const string Author = "DuplexScanPDF";

    /// <summary>test_notes ExportPdfUnified_Click 【是】: the pages alone when PdfNativeCompositionPlan accepts the note
    /// (no notes on any page); otherwise the pages with ink (PdfNativeInkCompositionPlan, which refuses what it cannot
    /// write). NotSupportedException is the only answer that means "has notes"; any other refusal is thrown.</summary>
    public static NotePdfExportKind NativeKind(NoteDocument note, IReadOnlyDictionary<string, byte[]> assets)
    {
        try { _ = PdfNativeCompositionPlan.Create(note, assets); return NotePdfExportKind.NativePages; }
        catch (NotSupportedException) { return NotePdfExportKind.NativeInk; }
    }

    /// <summary>test_notes PdfCompatibilityPageRenderer.PlanPixels at 1.5 pixels per unit.</summary>
    public static (int Width, int Height) CompatiblePixels(NotePage page)
    {
        if (!double.IsFinite(page.Width) || !double.IsFinite(page.Height) || page.Width < 1 || page.Height < 1 || page.Width > 4096 || page.Height > 4096)
            throw new NotSupportedException("Page size exceeds safe PDF compatibility export limits.");
        int w = checked((int)Math.Ceiling(page.Width * CompatiblePixelsPerUnit));
        int h = checked((int)Math.Ceiling(page.Height * CompatiblePixelsPerUnit));
        if (w > CompatibleMaxSide || h > CompatibleMaxSide || (long)w * h > CompatibleMaxPixels)
            throw new NotSupportedException("High-resolution page exceeds the 5M pixel export budget.");
        return (w, h);
    }

    /// <summary>test_notes PdfiumCompatibilityExporter.Export's security preflight, in its order and with its messages:
    /// 1..100 pages; per page the pixel budget, a hidden layer with content (refused, never left out), an embedded PDF
    /// object, every picture (at most 16 MiB) and the page's PDF present with its SHA-256 (the asset id).</summary>
    public static void CheckCompatible(NoteDocument note, IReadOnlyDictionary<string, byte[]> assets)
    {
        DocumentValidator.Validate(note);
        if (note.Pages.Count < 1 || note.Pages.Count > DocumentValidator.MaxPages)
            throw new NotSupportedException("Compatibility export supports 1..100 pages.");
        foreach (var page in note.Pages)
        {
            _ = CompatiblePixels(page);
            if (page.Layers.Any(l => !l.IsVisible && l.Elements.Count != 0))
                throw new NotSupportedException("Hidden annotation contents cannot be silently omitted.");
            foreach (var element in page.Layers.SelectMany(l => l.Elements))
            {
                if (element is PdfPageReferenceElement)
                    throw new NotSupportedException("Embedded PDF object requires promotion to a page background.");
                if (element is ImageElement img) RequireAsset(img.AssetId, assets, 16 * 1024 * 1024);
            }
            if (page.PdfBackground is { } pdf) RequireAsset(pdf.AssetId, assets, PdfSourcePreflight.MaxEmbeddedPdfBytes);
        }
    }

    private static void RequireAsset(string id, IReadOnlyDictionary<string, byte[]> assets, long max)
    {
        if (!assets.TryGetValue(id, out var bytes) || bytes is null || bytes.Length < 8 || bytes.Length > max ||
            !string.Equals(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), id, StringComparison.Ordinal))
            throw new InvalidDataException("PDF/image asset missing, oversized or SHA-256 mismatch.");
    }

    /// <summary>test_notes PdfLegacyGeometryResolver.ResolveForExport, with the engine's page facts in place of PDFium:
    /// a detached copy whose PDF pages without Geometry get the source page's CropBox and rotation, only when the
    /// page size agrees with it (0.05 units); a saved Geometry that differs from the source (0.01 points) is refused.
    /// The note itself is never changed.</summary>
    public static NoteDocument ResolveLegacyGeometry(NoteDocument original, IReadOnlyDictionary<string, byte[]> assets, Func<string, PdfFacts> facts)
    {
        DocumentValidator.Validate(original);
        var detached = JsonSerializer.Deserialize<NoteDocument>(JsonSerializer.Serialize(original))
            ?? throw new InvalidDataException("Cannot clone the note for safe export.");
        foreach (var group in detached.Pages.Where(p => p.PdfBackground is not null).GroupBy(p => p.PdfBackground!.AssetId, StringComparer.Ordinal))
        {
            string id = group.Key;
            if (!assets.TryGetValue(id, out var bytes) || bytes is null || bytes.Length < 8 || bytes.LongLength > PdfSourcePreflight.MaxEmbeddedPdfBytes)
                throw new InvalidDataException("Embedded original PDF asset is missing or oversized.");
            if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), id, StringComparison.Ordinal))
                throw new InvalidDataException("Embedded original PDF SHA-256 mismatch.");
            var f = facts(id);
            foreach (var page in group)
            {
                var bg = page.PdfBackground!;
                if (bg.PageIndex < 0 || bg.PageIndex >= f.Pages) throw new InvalidDataException($"PDF source page {bg.PageIndex + 1} does not exist.");
                var size = f.PageSizes[bg.PageIndex];
                if (size.Crop is not { } c) throw new NotePdfExportException("ENGINE_TOO_OLD");
                var native = new PdfPageGeometry(c.Left, c.Bottom, c.Width, c.Height, size.Rotation);
                native.Validate();
                if (bg.Geometry is { } saved && !Same(saved, native))
                    throw new InvalidDataException($"PDF page {bg.PageIndex + 1} saved geometry differs from source.");
                double w = native.DisplayWidth * (96.0 / 72.0), h = native.DisplayHeight * (96.0 / 72.0);
                if (!double.IsFinite(page.Width) || !double.IsFinite(page.Height) || Math.Abs(page.Width - w) > .05 || Math.Abs(page.Height - h) > .05)
                    throw new NotSupportedException(string.Create(CultureInfo.InvariantCulture,
                        $"Legacy PDF page {bg.PageIndex + 1} has canvas {page.Width:0.##} x {page.Height:0.##} DIP, but the actual source geometry needs {w:0.##} x {h:0.##} DIP. Export was stopped to avoid moving the annotations; original .tnote is unchanged."));
                bg.Geometry ??= native;
            }
        }
        DocumentValidator.Validate(detached);
        return detached;
    }

    private static bool Same(PdfPageGeometry x, PdfPageGeometry y) =>
        x.RotationDegrees == y.RotationDegrees && Math.Abs(x.Left - y.Left) <= .01 && Math.Abs(x.Bottom - y.Bottom) <= .01
        && Math.Abs(x.Width - y.Width) <= .01 && Math.Abs(x.Height - y.Height) <= .01;

    // ------------------------------------------------------------------ ink as Ink annotations
    /// <summary>One Ink annotation to write: the review-apply spec (display points, top-left origin) and its page.</summary>
    public sealed record InkAnnotation(int Page, JsonObject Spec, int Strokes, int Numbers);

    /// <summary>D219 A: the accepted ink plan as Ink annotations on a page whose display frame is
    /// <paramref name="view"/>(page) points wide and high (the engine's own geometry, so a UserUnit is honoured).
    /// Highlighter strokes come first, as the editor draws them; consecutive strokes of the same colour, opacity,
    /// width and pen share one annotation (at most 32 strokes, 8192 numbers), so a handwritten page stays inside the
    /// engine's annotation budget. A stroke longer than 4096 points is split into pieces that share their end point.
    /// Points closer than 0.05 points to the previous one are dropped (the engine does the same when it draws), a
    /// single point becomes a dot of 0.06 points, and points are kept inside the annotation box, as Leaf's WmPlan does.
    /// Pages are 0-based output pages; a rotated page is refused (WmPlan.page_supported).</summary>
    public static List<InkAnnotation> InkAnnotations(NoteDocument resolved, PdfNativeInkCompositionPlan plan, Func<int, (double Width, double Height)> view,
        Func<string>? newId = null)
    {
        newId ??= () => Guid.NewGuid().ToString("N");
        var result = new List<InkAnnotation>();
        for (int p = 0; p < resolved.Pages.Count; p++)
        {
            var page = resolved.Pages[p];
            var inks = page.Layers.SelectMany(l => l.Elements).OfType<InkElement>().ToList();
            if (inks.Count != plan.StrokesByPage[p].Count) throw new InvalidDataException("Native page and ink stroke counts disagree.");
            if (inks.Count == 0) continue;
            if (page.PdfBackground!.Geometry!.Value.RotationDegrees % 360 != 0)
                throw new NotePdfExportException("EXPORT_ROTATED_PAGE", (p + 1).ToString(CultureInfo.InvariantCulture));
            var (vw, vh) = view(p);
            double sx = vw / page.Width, sy = vh / page.Height;
            var order = Enumerable.Range(0, inks.Count).Where(i => inks[i].PenStyle == "highlighter")
                .Concat(Enumerable.Range(0, inks.Count).Where(i => inks[i].PenStyle != "highlighter"));
            var group = new List<List<(double X, double Y)>>();
            (string Color, double Opacity, double Border, bool Highlighter)? key = null;
            int numbers = 0;
            void Flush()
            {
                if (group.Count == 0) return;
                result.Add(Annotation(p, group, key!.Value, vw, vh, newId()));
                group = [];
                numbers = 0;
            }
            foreach (int i in order)
            {
                var stroke = plan.StrokesByPage[p][i];
                var ink = inks[i];
                double border = Math.Round(stroke.WidthPoints, 3);
                if (!(border >= .25 && border <= 20)) throw new NotePdfExportException("EXPORT_STROKE_WIDTH", ink.Thickness.ToString(CultureInfo.InvariantCulture));
                var k = (stroke.Red.ToString("X2") + stroke.Green.ToString("X2") + stroke.Blue.ToString("X2"), Math.Round(stroke.Alpha / 255.0, 4), border, stroke.Highlighter);
                if (key != k) { Flush(); key = k; }
                foreach (var piece in Pieces(ink, sx, sy))
                {
                    if (group.Count >= MaxStrokesPerAnnotation || numbers + piece.Count * 2 > MaxNumbersPerAnnotation) Flush();
                    group.Add(piece);
                    numbers += piece.Count * 2;
                }
            }
            Flush();
        }
        return result;
    }

    /// <summary>The stroke in display points, without near-duplicate points, in pieces of at most 4096 points.</summary>
    private static List<List<(double X, double Y)>> Pieces(InkElement ink, double sx, double sy)
    {
        var pts = new List<(double X, double Y)>();
        foreach (var s in ink.Samples)
        {
            var q = (s.X * sx, s.Y * sy);
            if (pts.Count == 0 || Math.Abs(q.Item1 - pts[^1].X) + Math.Abs(q.Item2 - pts[^1].Y) > .05) pts.Add(q);
        }
        if (pts.Count == 1) pts.Add((pts[0].X + .06, pts[0].Y));
        var pieces = new List<List<(double X, double Y)>>();
        for (int start = 0; start < pts.Count - 1; start += MaxPointsPerStroke - 1)
            pieces.Add(pts.GetRange(start, Math.Min(MaxPointsPerStroke, pts.Count - start)));
        return pieces;
    }

    private static double R3(double v) => Math.Round(v, 3, MidpointRounding.ToEven);

    private static InkAnnotation Annotation(int page, List<List<(double X, double Y)>> strokes, (string Color, double Opacity, double Border, bool Highlighter) key,
        double vw, double vh, string id)
    {
        double b = key.Border, m = b / 2 + .5;
        var all = strokes.SelectMany(s => s).ToList();
        // Leaf WmPlan._clip_rect: inside the page, at least 2 points wide and high
        double x0 = Math.Max(0, all.Min(p => p.X) - m), y0 = Math.Max(0, all.Min(p => p.Y) - m);
        double x1 = Math.Min(vw, all.Max(p => p.X) + m), y1 = Math.Min(vh, all.Max(p => p.Y) + m);
        if (x1 - x0 < 2) { x1 = Math.Min(vw, x0 + 2); x0 = x1 - 2; }
        if (y1 - y0 < 2) { y1 = Math.Min(vh, y0 + 2); y0 = y1 - 2; }
        double[] rect = [R3(x0), R3(y0), R3(x1 - x0), R3(y1 - y0)];
        double loX = rect[0] + b / 2 + .01, loY = rect[1] + b / 2 + .01, hiX = rect[0] + rect[2] - b / 2 - .01, hiY = rect[1] + rect[3] - b / 2 - .01;
        var ink = new JsonArray();
        int numbers = 0;
        foreach (var s in strokes)
        {
            var row = new JsonArray();
            foreach (var (x, y) in s)
            {
                row.Add(R3(Math.Clamp(x, loX, Math.Max(loX, hiX))));
                row.Add(R3(Math.Clamp(y, loY, Math.Max(loY, hiY))));
            }
            numbers += row.Count;
            ink.Add(row);
        }
        var spec = new JsonObject
        {
            ["Id"] = id, ["Subtype"] = "Ink", ["Page"] = page,
            ["Rect"] = new JsonObject { ["X"] = rect[0], ["Y"] = rect[1], ["Width"] = rect[2], ["Height"] = rect[3] },
            ["Content"] = "", ["Author"] = Author,
            ["Color"] = key.Color, ["Opacity"] = key.Opacity, ["Border"] = b, ["FontSize"] = 12.0, ["Align"] = 0,
            ["Ink"] = ink,
        };
        return new InkAnnotation(page, spec, strokes.Count, numbers);
    }

    /// <summary>What 高品質原生 will write, decided before any file is written.</summary>
    public sealed record NativePlan(NotePdfExportKind Kind, PdfNativeCompositionPlan? Pages, NoteDocument? Resolved, PdfNativeInkCompositionPlan? Ink);

    /// <summary>test_notes ExportPdfUnified_Click 【是】 in its order: PdfNativeCompositionPlan when it accepts the note;
    /// otherwise the legacy geometry is resolved (<paramref name="facts"/>: the engine's facts of a source PDF, by asset
    /// id) and PdfNativeInkCompositionPlan decides. Any refusal is thrown as the plan throws it.</summary>
    public static NativePlan PlanNative(NoteDocument note, IReadOnlyDictionary<string, byte[]> assets, Func<string, PdfFacts> facts)
    {
        if (NativeKind(note, assets) == NotePdfExportKind.NativePages)
            return new NativePlan(NotePdfExportKind.NativePages, PdfNativeCompositionPlan.Create(note, assets), null, null);
        var resolved = ResolveLegacyGeometry(note, assets, facts);
        return new NativePlan(NotePdfExportKind.NativeInk, null, resolved, PdfNativeInkCompositionPlan.Create(resolved, assets));
    }

    // ------------------------------------------------------------------ writing through the engine
    /// <summary>高品質原生 (test_notes ExportPdfUnified_Click 【是】): the pages alone, or the pages and the ink.
    /// <paramref name="workFolder"/> holds the PDFs copied out of the note while the engine works (removed afterwards).</summary>
    public static NotePdfExportResult ExportNative(NoteDocument note, IReadOnlyDictionary<string, byte[]> assets, IPdfEngine engine, string target,
        string workFolder, CancellationToken cancel = default)
    {
        target = Path.GetFullPath(target);
        if (File.Exists(target)) throw new NotePdfExportException("DESTINATION_EXISTS", Path.GetFileName(target));
        using var work = new WorkFolder(workFolder);
        var sources = work.Sources(note, assets);
        var native = PlanNative(note, assets, id => Engine(() => engine.Inspect(sources[id])));
        var kind = native.Kind;
        if (kind == NotePdfExportKind.NativePages)
        {
            var built = Engine(() => engine.BuildPlan(PagePlan(native.Pages!.Pages, sources), target));
            Verify(engine, target, note, sources, built.Sha256, cancel, textToo: true);
            return new NotePdfExportResult(target, built.Sha256, built.Pages, kind);
        }
        if (engine is not IPdfWmEngine wm) throw new NotePdfExportException("EXPORT_ENGINE_NO_ANNOTATIONS");
        var resolved = native.Resolved!;
        var plan = native.Ink!;
        cancel.ThrowIfCancellationRequested();
        string pagesOnly = work.NewPath();
        Engine(() => engine.BuildPlan(PagePlan(plan.NativePages.Pages, sources), pagesOnly));
        var views = new Dictionary<int, (double, double)>();
        var annotations = InkAnnotations(resolved, plan, p =>
        {
            if (!views.TryGetValue(p, out var v)) views[p] = v = View(Engine(() => wm.AnnotationPage(pagesOnly, p, 0, 1)));
            return v;
        });
        if (annotations.Count == 0) throw new InvalidDataException("Native ink plan has no ink to write.");
        // the engine keeps at most 1000 annotations in a document (REVIEW_1000_ANNOTATIONS), so one apply writes them all
        if (annotations.Count > MaxChangesPerApply)
            throw new NotePdfExportException("EXPORT_ANNOTATION_LIMIT", annotations.Count.ToString(CultureInfo.InvariantCulture));
        cancel.ThrowIfCancellationRequested();
        var changes = new JsonArray();
        foreach (var a in annotations) changes.Add(new JsonObject { ["Action"] = "Upsert", ["Spec"] = a.Spec.DeepClone() });
        Engine(() => wm.WmApply("review-apply", pagesOnly, target, new JsonObject { ["Review"] = new JsonObject { ["Action"] = "Apply", ["Changes"] = changes } }, cancel: cancel));
        try
        {
            string sha = SafeFiles.Sha256Hex(target);
            Verify(engine, target, resolved, sources, sha, cancel, textToo: true);
            ReadBack(wm, target, annotations, cancel);
            return new NotePdfExportResult(target, sha, resolved.Pages.Count, kind, annotations.Count, 1);
        }
        catch { TryDelete(target); throw; }
    }

    /// <summary>相容模式 (test_notes PdfiumCompatibilityExporter): <paramref name="pageJpeg"/>(i) is page i drawn as the
    /// editor draws it, a JPEG of <see cref="CompatiblePixels"/>; the engine places each on a page of the note page's
    /// size in points (0.75 per unit). The pictures are produced one at a time, so a long note does not hold them all.</summary>
    public static NotePdfExportResult ExportCompatible(NoteDocument note, IReadOnlyDictionary<string, byte[]> assets, Func<int, byte[]> pageJpeg, IPdfEngine engine, string target,
        CancellationToken cancel = default)
    {
        target = Path.GetFullPath(target);
        if (File.Exists(target)) throw new NotePdfExportException("DESTINATION_EXISTS", Path.GetFileName(target));
        CheckCompatible(note, assets);
        var pages = new List<PdfBuildImage>(note.Pages.Count);
        for (int i = 0; i < note.Pages.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            byte[] jpeg = pageJpeg(i);
            if (jpeg.Length < 100 || jpeg.Length > MaxPageJpegBytes) throw new InvalidDataException("Page image is invalid or over the 16MiB/page budget.");
            pages.Add(new PdfBuildImage(jpeg, note.Pages[i].Width * .75, note.Pages[i].Height * .75));
        }
        cancel.ThrowIfCancellationRequested();
        var built = Engine(() => engine.Build(pages, target));
        try
        {
            var facts = Engine(() => engine.Inspect(target));
            if (facts.Pages != note.Pages.Count) throw new NotePdfExportException("EXPORT_VERIFY_PAGES");
            for (int i = 0; i < note.Pages.Count; i++)
            {
                var s = facts.PageSizes[i];
                if (s.Rotation % 360 != 0 || Math.Abs(s.Width - note.Pages[i].Width * .75) > .05 || Math.Abs(s.Height - note.Pages[i].Height * .75) > .05)
                    throw new NotePdfExportException("EXPORT_VERIFY_PAGE", (i + 1).ToString(CultureInfo.InvariantCulture));
            }
            return new NotePdfExportResult(target, built.Sha256, built.Pages, NotePdfExportKind.Compatible);
        }
        catch { TryDelete(target); throw; }
    }

    private static PdfPlan PagePlan(IReadOnlyList<PdfNativePageEntry> pages, IReadOnlyDictionary<string, string> sources)
    {
        var ids = pages.Select(p => p.AssetId).Distinct(StringComparer.Ordinal).ToList();
        var items = ids.Select(id => new PdfPlanItem("pdf", Path: sources[id])).ToList();
        var plan = new JsonArray();
        foreach (var p in pages) plan.Add(new JsonObject { ["Item"] = ids.IndexOf(p.AssetId), ["Page"] = p.SourcePageIndex });
        return new PdfPlan(items, plan);
    }

    private static (double, double) View(JsonObject inspection)
    {
        var g = inspection["Geometry"] as JsonObject ?? throw new NotePdfExportException("EXPORT_PAGE_GEOMETRY");
        double w = (double?)g["Width"] ?? 0, h = (double?)g["Height"] ?? 0;
        int rotation = (int?)g["Rotation"] ?? 0;
        if (rotation % 360 != 0) throw new NotePdfExportException("EXPORT_ROTATED_PAGE");
        if (!(w > 0 && h > 0)) throw new NotePdfExportException("EXPORT_PAGE_GEOMETRY");
        return (w, h);
    }

    /// <summary>Spec 2 驗證: the output has the note's page count; each page has the source page's size and rotation
    /// (0.01 points); in native modes its text is the source page's text.</summary>
    private static void Verify(IPdfEngine engine, string target, NoteDocument note, IReadOnlyDictionary<string, string> sources, string sha,
        CancellationToken cancel, bool textToo)
    {
        try
        {
            if (!string.Equals(SafeFiles.Sha256Hex(target), sha, StringComparison.OrdinalIgnoreCase)) throw new NotePdfExportException("OUTPUT_CHANGED");
            var facts = Engine(() => engine.Inspect(target));
            if (facts.Pages != note.Pages.Count) throw new NotePdfExportException("EXPORT_VERIFY_PAGES");
            var sourceFacts = new Dictionary<string, PdfFacts>(StringComparer.Ordinal);
            for (int i = 0; i < note.Pages.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                var bg = note.Pages[i].PdfBackground!;
                if (!sourceFacts.TryGetValue(bg.AssetId, out var src)) sourceFacts[bg.AssetId] = src = Engine(() => engine.Inspect(sources[bg.AssetId]));
                PdfPageSize a = facts.PageSizes[i], b = src.PageSizes[bg.PageIndex];
                if (a.Rotation != b.Rotation || Math.Abs(a.Width - b.Width) > .01 || Math.Abs(a.Height - b.Height) > .01)
                    throw new NotePdfExportException("EXPORT_VERIFY_PAGE", (i + 1).ToString(CultureInfo.InvariantCulture));
                if (textToo && Engine(() => engine.PageText(target, i)) != Engine(() => engine.PageText(sources[bg.AssetId], bg.PageIndex)))
                    throw new NotePdfExportException("EXPORT_VERIFY_TEXT", (i + 1).ToString(CultureInfo.InvariantCulture));
            }
        }
        catch { TryDelete(target); throw; }
    }

    /// <summary>Spec 2: every Ink annotation written is read back (ann-inspect): owned by DSP, Ink, same strokes and
    /// numbers, colour, opacity and width.</summary>
    private static void ReadBack(IPdfWmEngine wm, string target, List<InkAnnotation> written, CancellationToken cancel)
    {
        foreach (var byPage in written.GroupBy(a => a.Page))
        {
            var want = byPage.ToDictionary(a => (string)a.Spec["Id"]!, StringComparer.Ordinal);
            var found = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            int offset = 0;
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                var ins = Engine(() => wm.AnnotationPage(target, byPage.Key, offset));
                var entries = ins["Entries"] as JsonArray ?? [];
                foreach (var e in entries.OfType<JsonObject>())
                    if ((string?)e["Definition"]?["Id"] is { } id && want.ContainsKey(id)) found[id] = e;
                offset += entries.Count;
                if (entries.Count == 0 || offset >= ((int?)ins["Total"] ?? 0)) break;
            }
            foreach (var (id, a) in want)
            {
                if (!found.TryGetValue(id, out var e) || (string?)e["Status"] != "OWNED_CONTROLLED_EDIT" || (string?)e["Subtype"] != "Ink"
                    || e["Definition"] is not JsonObject d || d["Ink"] is not JsonArray ink || ink.Count != a.Strokes
                    || ink.Sum(s => (s as JsonArray)?.Count ?? 0) != a.Numbers
                    || !string.Equals((string?)d["Color"], (string?)a.Spec["Color"], StringComparison.OrdinalIgnoreCase)
                    || Math.Abs(((double?)d["Border"] ?? -1) - (double)a.Spec["Border"]!) > .001
                    || Math.Abs(((double?)d["Opacity"] ?? -1) - (double)a.Spec["Opacity"]!) > .001)
                    throw new NotePdfExportException("EXPORT_VERIFY_ANNOTATION", (byPage.Key + 1).ToString(CultureInfo.InvariantCulture));
            }
        }
    }

    private static T Engine<T>(Func<T> call)
    {
        try { return call(); }
        catch (EngineException ex) { throw new NotePdfExportException(ex.Code, ex.Detail); }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>A private folder for the PDFs copied out of the note (the engine reads files), removed with what is in it.</summary>
    private sealed class WorkFolder : IDisposable
    {
        private readonly string _dir;

        public WorkFolder(string parent)
        {
            _dir = OwnedTempFolders.NewPath(Path.GetFullPath(parent), "pdf-export-");
            Directory.CreateDirectory(_dir);
        }

        public string NewPath() => Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".pdf");

        /// <summary>Each PDF the pages use, written once as a new file, checked against its SHA-256 (the asset id).</summary>
        public Dictionary<string, string> Sources(NoteDocument note, IReadOnlyDictionary<string, byte[]> assets)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string id in note.Pages.Where(p => p.PdfBackground is not null).Select(p => p.PdfBackground!.AssetId).Distinct(StringComparer.Ordinal))
            {
                if (!assets.TryGetValue(id, out var bytes) || bytes is null || bytes.Length < 8)
                    throw new InvalidDataException("Missing or oversized source PDF.");
                if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), id, StringComparison.Ordinal))
                    throw new InvalidDataException("Source PDF SHA-256 mismatch.");
                string path = NewPath();
                using (var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    f.Write(bytes);
                    f.Flush(flushToDisk: true);
                }
                map[id] = path;
            }
            return map;
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
