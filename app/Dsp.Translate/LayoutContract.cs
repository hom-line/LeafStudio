using System.Text.Json.Nodes;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Notes.Engine;

namespace DuplexScanPDF.Translate;

// S4.11 part B (S4_11_TRANSLATE_SPEC 3, D157 A, D158 A): translate_pdf.py in C#. The names and signatures below are
// Claude's contract (S4_11_CODEX_DISPATCH B); the bodies are Codex's. Behaviour = the Tk version's, including its bugs.

/// <summary>translate_pdf's measure functions: the width in points of <c>text</c> at font size <c>size</c>.</summary>
public delegate double MeasureText(string text, double size);

/// <summary>translate_pdf.calibrate's dict: lines, size, baselines (y of each line), scale (1.0 = the original size),
/// status exact | scaled | overflow. Size and baselines are rounded to 2 places, scale to 3 (Python round).</summary>
public sealed record Calibration(IReadOnlyList<string> Lines, double Size, IReadOnlyList<double> Baselines, double Scale, string Status);

/// <summary>translate_pdf.plan_box's tuple (box, size, lines, moved).</summary>
public sealed record BoxPlan(double[] Box, double Size, IReadOnlyList<string> Lines, bool Moved);

/// <summary>The layout functions of translate_pdf.py (no fonts, no engine). <c>measure</c> null = <see cref="RoughMeasure"/>.
/// Boxes are x0, y0, x1, y1.</summary>
public static class PageLayout
{
    public const double MinFont = 3.0;
    public const double LineGap = 1.22;
    public const double Pad = 0.6;
    public const double SmallFont = 5.0;
    public const double KeepRatio = 0.85;
    public const double BottomMargin = 24.0;
    public const double Descent = 0.22;
    public const double BaselineTol = 0.6;
    public const int StampDpi = 300;
    public const long MaxStampPixels = 6_000_000;
    public const int MeasurePx = 200;
    public const int RasterJpegQuality = 88;
    public const string Translated = "translated";
    public const string Mirror = "mirror";

    /// <summary>rough_measure: CJK / full-width (the _CJK_CHAR ranges) = 1 em, any other code point 0.55 em.</summary>
    public static double RoughMeasure(string text, double size) => LayoutImpl.RoughMeasure(text, size);
    /// <summary>wrap: lines no wider than <paramref name="width"/>; Latin breaks at spaces, CJK anywhere, an over-long
    /// word is cut by code points. '\n' starts a new paragraph.</summary>
    public static IReadOnlyList<string> Wrap(string text, double width, double size, MeasureText? measure = null) => LayoutImpl.Wrap(text, width, size, measure);
    /// <summary>fit_text: the largest size &lt;= start whose lines fit (steps of round(size * 0.9, 2)); at MinFont the
    /// lines are returned even if they overflow.</summary>
    public static (double Size, IReadOnlyList<string> Lines) FitText(string text, double width, double height, double startSize, MeasureText? measure = null) => LayoutImpl.FitText(text, width, height, startSize, measure);
    /// <summary>expand_down: the box grown downwards to the first obstacle below it that overlaps it horizontally, or
    /// the bottom margin; never shrinks.</summary>
    public static double[] ExpandDown(double[] box, IEnumerable<double[]> obstacles, double pageHeight, double margin = BottomMargin) => LayoutImpl.ExpandDown(box, obstacles, pageHeight, margin);
    /// <summary>plan_box (V0.9.8).</summary>
    public static BoxPlan PlanBox(string text, double[] box, IEnumerable<double[]> obstacles, double pageHeight, double startSize, MeasureText? measure = null) => LayoutImpl.PlanBox(text, box, obstacles, pageHeight, startSize, measure);
    /// <summary>calibrate (V0.9.9): same box, same left edge, each line on an original baseline when it fits at the
    /// original size, otherwise scaled down from the same top-left (f = max(MinFont / size, f * 0.94)).</summary>
    public static Calibration Calibrate(string text, double[] box, double size, IReadOnlyList<double>? baselines = null, MeasureText? measure = null) => LayoutImpl.Calibrate(text, box, size, baselines, measure);
    /// <summary>dominant_color: the most common colour (bins of 16 per channel, the bin's mean), 0-1 RGB rounded to 3
    /// places; <paramref name="fallback"/> (default white) when there are fewer than 3 channels or no pixel.</summary>
    public static double[] DominantColor(ReadOnlySpan<byte> samples, int channels = 3, double[]? fallback = null) => LayoutImpl.DominantColor(samples, channels, fallback);
    /// <summary>text_color: the original text colour (0xRRGGBB), or black when its luminance is within 0.35 of the
    /// background's.</summary>
    public static double[] TextColor(int colour, double[] background) => LayoutImpl.TextColor(colour, background);
    /// <summary>summarize: placed, exact, scaled, overflow, moved, min_scale, mean_scale (in this order) over the
    /// non-null results of a placement.</summary>
    public static JsonObject Summarize(IEnumerable<JsonObject?> results) => LayoutImpl.Summarize(results);
    /// <summary>frame_boxes: the original paragraph boxes in output-page points (both halves for mirror, translated
    /// half first).</summary>
    public static IReadOnlyList<double[]> FrameBoxes(PageWork page, string layout, double pageWidth) => LayoutImpl.FrameBoxes(page, layout, pageWidth);
}

/// <summary>translate_pdf.TextStyle and font_file: how the target language is measured and drawn. English is measured
/// as Helvetica for printable ASCII (others with arial.ttf); other languages with their Windows system font (the
/// Pillow getlength numbers: each advance at 200 px rounded to whole pixels, then scaled); no font = RoughMeasure.</summary>
public sealed class TextStyle
{
    /// <summary>FONT_FILES, in the Tk version's order.</summary>
    public static readonly IReadOnlyList<KeyValuePair<string, string[]>> FontFiles =
    [
        new("zh-TW", ["msjh.ttc"]), new("zh-CN", ["msyh.ttc"]), new("ja", ["YuGothM.ttc", "meiryo.ttc"]),
        new("ko", ["malgun.ttf"]), new("en", ["arial.ttf"]),
    ];
    /// <summary>FONT_LABELS.</summary>
    public static readonly IReadOnlyList<KeyValuePair<string, string>> FontLabels =
    [
        new("zh-TW", "Microsoft JhengHei"), new("zh-CN", "Microsoft YaHei"), new("ja", "Yu Gothic / Meiryo"),
        new("ko", "Malgun Gothic"), new("en", "Arial"),
    ];

    /// <param name="fontsFolder">null = %WINDIR%\Fonts. Tests pass an empty folder to get the no-font case.</param>
    public TextStyle(string lang, string? fontsFolder = null) { Lang = lang; FontPath = FontFile(lang, fontsFolder); }

    public string Lang { get; }
    /// <summary>The font file used, or null (then widths are RoughMeasure and pictures use Microsoft JhengHei by name).</summary>
    public string? FontPath { get; }
    public double Measure(string text, double size) => LayoutImpl.Measure(text, size, Lang, FontPath);
    /// <summary>font_file: the first FONT_FILES entry for the language (zh-TW's for an unknown one) that exists.</summary>
    public static string? FontFile(string lang, string? fontsFolder = null) => LayoutImpl.FontFile(lang, fontsFolder);
}

/// <summary>translate_pdf.EngineSources: source page facts and paragraph background colours (read only).</summary>
public interface ITranslateSources
{
    /// <summary>(width, height as displayed, /Rotate in degrees) of page <paramref name="pdfPage"/> (0-based).</summary>
    (double Width, double Height, int Rotation) Page(string path, int pdfPage);
    /// <summary>The paragraph's background colour (0-1 RGB) under <paramref name="bbox"/> (PDF points); white on any
    /// failure.</summary>
    double[] Colour(string path, int pdfPage, double[] bbox);
}

/// <summary>EngineSources through the shared engine: inspect for page sizes (cached per file), render at
/// <see cref="ColourScale"/> for colours (one page picture kept at a time). Render sizes follow pdf_backend.render_engine:
/// pixmap_size = max(1, ceil(points * scale - 0.001)) per side, lowered to fit DspEngineWorker.PagePixels.</summary>
public sealed class EngineSources : ITranslateSources
{
    public const double ColourScale = 0.5;
    private readonly EngineSourcesImpl impl;
    public EngineSources(IPdfEngine engine) => impl = new(engine);
    public (double Width, double Height, int Rotation) Page(string path, int pdfPage) => impl.Page(path, pdfPage);
    public double[] Colour(string path, int pdfPage, double[] bbox) => impl.Colour(path, pdfPage, bbox);
}

/// <summary>translate_pdf.Layout: the engine plan of a translated document (nothing written yet), the log of what
/// goes where, the /Info and the report.</summary>
public sealed class TranslatedLayout
{
    /// <summary>pdf-build inputs (PagePlan.items): source PDFs by path (deduplicated by full path, case-insensitive),
    /// page JPEGs and line pictures ("bgra") as data.</summary>
    public List<PdfPlanItem> Items { get; } = [];
    /// <summary>PagePlan.pages: one {"Item": -1, "Width", "Height", "Ops"} per output page.</summary>
    public JsonArray Pages { get; } = [];
    /// <summary>Layout.log as JSON arrays: ["show", x, pdf_page], ["image", x], ["cover", x0, y0] (rounded to 1 place),
    /// ["text", line, "helvetica" | "picture"], ["line"].</summary>
    public List<JsonArray> Log { get; } = [];
    /// <summary>Title, Creator, Subject (D45).</summary>
    public JsonObject Info { get; set; } = [];
    /// <summary>summarize() plus notes, layout, blocks (the non-null _place results), pictures.</summary>
    public JsonObject Report { get; set; } = [];
    public PdfPlan ToPlan() => new(Items, Pages, Info);
}

/// <summary>Errors of the translated PDF and the note package. Codes: DESTINATION_EXISTS (the output exists),
/// SOURCE_OVERWRITE (the output is one of the sources: 不能覆蓋來源文件), NEEDS_RENDERER (第 N 頁需要影像轉換器),
/// SOURCES_CHANGED (the work file's source hashes differ: 來源已改變，不能匯出翻譯 PDF), GATE_DENIED (export_new),
/// BUILD_VERIFY_FAILED (輸出驗證失敗：pages or SHA-256), BAD_LAYOUT (not translated / mirror), BAD_PAGE (an index out of
/// range).</summary>
public sealed class TranslatePdfException(string code, string detail = "") : Exception(code + (detail.Length > 0 ? ": " + detail : ""))
{
    public string Code { get; } = code;
    public string Detail { get; } = detail;
}

/// <summary>translate_pdf._build / export_translated_pdf / preview_page and translate_core.export_note_package.
/// <c>renderPage</c> gives the picture of a scanned, rotated or mirrored page (the Tk version's render_page).</summary>
public static class TranslatedPdf
{
    /// <summary>DIVIDER of the mirror layout.</summary>
    public static readonly double[] DividerStroke = [0.75, 0.75, 0.75, 1.0];
    public const double DividerWidth = 0.5;

    /// <summary>_build: the translated document for page <paramref name="indices"/>; nothing is written.
    /// <paramref name="style"/> null = new TextStyle(work.TargetLang).</summary>
    public static TranslatedLayout Build(TranslationWork work, IReadOnlyList<int> indices, string layout, Func<PageWork, RgbaImage>? renderPage,
        bool allowGrow, ITranslateSources sources, TextStyle? style = null) => PdfImpl.Build(work, indices, layout, renderPage, allowGrow, sources, style);

    /// <summary>export_translated_pdf, in this order: an existing output → DESTINATION_EXISTS; an output that is one of
    /// the sources → SOURCE_OVERWRITE; work.ChangedSources not empty → SOURCES_CHANGED (translate_ui's check, moved
    /// here); <see cref="ExportGate"/> over every PDF source (inspected through <paramref name="engine"/>) denied →
    /// GATE_DENIED (detail = the reasons, one per line); then <see cref="Build"/>, <see cref="IPdfEngine.BuildPlan"/>
    /// to "&lt;out name&gt;.tmp.pdf" in the same folder (the engine only writes .pdf; an own leftover of that name is
    /// removed first), the page count and the file's SHA-256 checked against the engine's answer (else the temporary
    /// file is removed → BUILD_VERIFY_FAILED), then renamed without replacing anything. Returns the report plus "path"
    /// and "pages".</summary>
    public static JsonObject Export(TranslationWork work, string outPath, IPdfEngine engine, string layout = PageLayout.Translated,
        Func<PageWork, RgbaImage>? renderPage = null, bool allowGrow = false, ITranslateSources? sources = null) => PdfImpl.Export(work, outPath, engine, layout, renderPage, allowGrow, sources);

    /// <summary>preview_page: page <paramref name="index"/> built in a new temporary folder (under the system temp
    /// folder), rendered at <paramref name="zoom"/> (render_engine's sizes, see <see cref="EngineSources"/>), the folder removed (nothing the user owns is written); <paramref name="frames"/> draws
    /// the original paragraph boxes in red (229, 57, 53), 1 px.</summary>
    public static (RgbaImage Image, JsonObject Report) Preview(TranslationWork work, int index, IPdfEngine engine, string layout = PageLayout.Translated,
        Func<PageWork, RgbaImage>? renderPage = null, double zoom = 1.4, bool allowGrow = false, bool frames = false,
        ITranslateSources? sources = null) => PdfImpl.Preview(work, index, engine, layout, renderPage, zoom, allowGrow, frames, sources);

    /// <summary>export_note_package: "&lt;name&gt;.dspnote.zip" with manifest.json (NotePackage.Manifest, indent 1,
    /// not ASCII-escaped), notes.md (work.ToMarkdown(now)) and pages/pNNN.png (longest side &lt;= imageSide) when
    /// <paramref name="renderPage"/> is given; written to "&lt;path&gt;.tmp" then renamed. Returns path, pages, images.</summary>
    public static JsonObject ExportNotePackage(TranslationWork work, string path, DateTimeOffset now, Func<PageWork, RgbaImage>? renderPage = null,
        int imageSide = 1600) => PdfImpl.ExportNotePackage(work, path, now, renderPage, imageSide);
}

/// <summary>pdf_security_gate.check("export_new", …) (C2) and the engine side of inspect_source.</summary>
public static class ExportGate
{
    /// <summary>Error → INSPECTION_FAILED; needs password → ENCRYPTED_NEEDS_PASSWORD; encrypted →
    /// PERMISSION_RESTRICTED; signed → SIGNED_DOCUMENT; form fields → a FORM_FIELDS warning (allowed). Images pass.</summary>
    public static TextCopyGate.Decision Check(IEnumerable<TextCopyGate.Source> sources) => PdfImpl.Check(sources);
    /// <summary>inspect_source through the engine: a non-PDF is an image; any engine failure fills Error (fail closed).</summary>
    public static TextCopyGate.Source Inspect(IPdfEngine engine, string path) => PdfImpl.Inspect(engine, path);
}
