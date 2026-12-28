using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;

namespace DuplexScanPDF.Collection;

// S4.1 contract (S4_1_COLLECTION_SPEC 3). The types and signatures in this file are fixed by Claude and are what
// app/Collection.Tests (C1-C13) calls; the bodies marked NotImplemented are the work of branch
// gemini/s4.1-collection. Do not change a signature or a code without asking; add new files next to this one.

/// <summary>A refusal the user can be told about. Codes: NO_SOURCES, ODD_PAGES, ENCRYPTED_NEEDS_PASSWORD,
/// SOURCE_SIGNED, BAD_ROTATION, FORMAT_UNSUPPORTED, IMAGE_DATA_INVALID. Engine and service refusals keep their own
/// exception types and codes (EngineException: IMAGE_PIXEL_LIMIT, BUILD_LIMIT, SOURCE_CHANGED, DESTINATION_EXISTS, ...;
/// AlgoException: OCR_UNAVAILABLE, OCR_LANGUAGE_MISSING, ...).</summary>
public sealed class CollectionException(string code, string detail = "") : Exception(detail.Length > 0 ? code + ": " + detail : code)
{
    public string Code { get; } = code;
    /// <summary>The file name the refusal is about (never a full path), or empty.</summary>
    public string Detail { get; } = detail;
}

/// <summary>One page of the document being put together (dsp_core.pages.PageItem).
/// <paramref name="Kind"/> "image" or "pdf"; <paramref name="PdfPage"/> 0-based; <paramref name="Origin"/> main |
/// supplement | copy; <paramref name="PageRotation"/> clockwise degrees (0, 90, 180, 270).
/// Rotation and mirroring have no screen in S4.1 but are carried into the plan (S4.2 / S4.3 use them).</summary>
public sealed record PageItem(string Uid, string Kind, string Path, int PdfPage = 0, string Label = "", string Origin = "main",
    int PageRotation = 0, bool MirrorH = false, bool MirrorV = false);

/// <summary>What dsp_core.export_plan.image_page_info gives for a picture: EXIF orientation (1-8), the stored pixel
/// size, the page size in points as displayed, and whether the file is placed as is (a JPEG in RGB or grey).</summary>
public sealed record ImageFacts(int Orientation, int PixelWidth, int PixelHeight, double WidthPt, double HeightPt, bool JpegAsIs);

/// <summary><paramref name="Quality"/> off | light | standard | high (export_quality.LEVELS);
/// <paramref name="RasterScans"/>: also enhance PDF pages that are one full-page scan without text;
/// <paramref name="SearchableOcr"/>: add invisible text to pages that have none.
/// S4.3c1: <paramref name="Watermark"/> and <paramref name="HeaderFooter"/> (null or off = none);
/// <paramref name="FileName"/> fills {fileName} (empty = the output's file name) and <paramref name="Date"/> {date}
/// (empty = today).
/// S4.13b (D176 A): <paramref name="OcrLanguages"/> are the Tesseract languages of the searchable layer (the chosen
/// preset's, e.g. "chi_tra+eng"); PlanBuilder passes them to IOcrEngine.Recognize instead of the fixed default.</summary>
public sealed record ExportOptions(string Quality = "off", bool RasterScans = false, bool SearchableOcr = false,
    WatermarkConfig? Watermark = null, HeaderFooterConfig? HeaderFooter = null, string FileName = "", string Date = "",
    string OcrLanguages = AlgoOps.DefaultLanguages, IReadOnlyDictionary<string, OcrResult>? AcceptedOcr = null)
{
    // S4.8b2 (D247 A, spec 2.3): AcceptedOcr maps a page Uid to the lines the user checked in ③, in the pixels of the
    // picture that was recognised (OcrResult.Width/Height; that picture is the page as displayed: rotation and mirror
    // applied). Such a page gets those lines as its hidden text layer and is never recognised again; when the page
    // already has text (PDF: PageText not blank, or PageObjects.TextObjects > 0) it is skipped and listed in
    // PlanMetrics.SkippedOcrPages. Pages not in the map follow SearchableOcr exactly as before.
    public static readonly IReadOnlyList<string> Qualities = ["off", "light", "standard", "high"];
}

/// <summary>Text recognition for the searchable layer (tests use a fake; the app uses <see cref="AlgoOcr"/>).</summary>
public interface IOcrEngine
{
    /// <param name="png">the finished page picture</param>
    /// <param name="languages">"chi_tra+eng"</param>
    OcrResult Recognize(byte[] png, string languages);
}

/// <summary>The real recogniser: Tesseract through the algorithm service.</summary>
public sealed class AlgoOcr(AlgoOps ops) : IOcrEngine
{
    public OcrResult Recognize(byte[] png, string languages) => ops.Ocr(png, languages);
}

/// <summary>export_plan's metrics that S4.1 can produce.</summary>
public sealed record PlanMetrics(int OcrPages, int OcrLines, int HeaderFooterPages = 0)
{
    /// <summary>S4.8b2: Uids of pages with checked OCR (<see cref="ExportOptions.AcceptedOcr"/>) that were not given a
    /// text layer because they already have text.</summary>
    public IReadOnlyList<string> SkippedOcrPages { get; init; } = [];
}
public sealed record BuiltPlan(PdfPlan Plan, PlanMetrics Metrics);
public sealed record ExportResult(string Path, string Sha256, int Pages, PlanMetrics Metrics);

/// <summary>dsp_core.pages: which files count, in which order, and the pages they give.</summary>
public static partial class SourceList
{
    public static readonly IReadOnlySet<string> SupportedImages = new HashSet<string>(StringComparer.Ordinal)
        { ".jpg", ".jpeg", ".jfif", ".png", ".bmp", ".tif", ".tiff", ".webp", ".gif" };
    public static readonly IReadOnlySet<string> SupportedInputs = new HashSet<string>(SupportedImages, StringComparer.Ordinal) { ".pdf" };

    internal static NotImplementedException NotYet() => new("S4.1: not implemented yet (branch gemini/s4.1-collection)");
}

/// <summary>image_page_info for one picture file. Formats the shell cannot decode itself (TIFF) go through the
/// algorithm service (<paramref name="algo"/>; without it: FORMAT_UNSUPPORTED).</summary>
public static partial class ImageFactsReader
{
}

/// <summary>dsp_core.export_plan.build_plan (S4.1; objects S4.2 / S4.3a; watermark and header / footer S4.3c1):
/// page items and options to the page plan the engine's pdf-build takes. Sources are only read.
/// <paramref name="algo"/> is needed for enhancement and TIFF; <paramref name="ocr"/> for the searchable layer
/// (a missing one when it is needed: AlgoException ALGO_NOT_INSTALLED).</summary>
public sealed partial class PlanBuilder(IPdfEngine engine, AlgoOps? algo = null, IOcrEngine? ocr = null)
{
    internal IPdfEngine Engine { get; } = engine;
    internal AlgoOps? Algo { get; } = algo;
    internal IOcrEngine? Ocr { get; } = ocr;
}

/// <summary>Plan, then the engine's BuildPlan: a new PDF at <c>output</c>, which must not exist
/// (EngineException DESTINATION_EXISTS; callers pick the name with <see cref="SourceList.FreeOutputName"/>).
/// A PDF source with a digital signature is refused (SOURCE_SIGNED). Cancelling (OperationCanceledException) or any
/// failure leaves no file behind, and no source is ever written.</summary>
public sealed partial class CollectionExporter(IPdfEngine engine, AlgoOps? algo = null, IOcrEngine? ocr = null)
{
    internal PlanBuilder Builder { get; } = new(engine, algo, ocr);
}
