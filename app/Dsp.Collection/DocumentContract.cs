namespace DuplexScanPDF.Collection;

// S4.2 contract (S4_2_REPAIR_SPEC 3). The types and signatures in this file are fixed by Claude and are what
// app/Collection.Tests (R1-R11) calls.
// Do not change a signature or a code without asking; add new files next to this one.

/// <summary>A point of a line, an arrow or a brush stroke, as fractions of the object's own box (0..1).
/// S4.3a: a pen or pencil point may carry the pressure (0.45..1.25 is used) and the time in milliseconds since the
/// stroke began, as the Tk version's [x, y, pressure, ms]; both null otherwise.</summary>
public readonly record struct ObjectPoint(double X, double Y, double? Pressure = null, long? Time = null);

/// <summary>Something drawn on a page: a picture, one of eight shapes, and (S4.3a) a brush stroke ("ink": pen,
/// pencil, highlighter), a mosaic or a text. The Tk version's annotation_utils.Annotation with the same field
/// meanings (ink grouping fields apart).
/// <paramref name="X"/>, <paramref name="Y"/> are the centre and <paramref name="W"/>, <paramref name="H"/> the size,
/// all as fractions of the page as displayed; <paramref name="Angle"/> is clockwise degrees.
/// <paramref name="Stroke"/> / <paramref name="Fill"/>: "#rrggbb", or "" for none. <paramref name="StrokeWidth"/> is
/// points on a page whose short side is 650 points (export_plan._style). <paramref name="Opacity"/> 0..100.
/// <paramref name="Path"/>: the picture file of an "image" object (only read).
/// <paramref name="Points"/>: the two ends of a line or an arrow inside the box (null: the shape's default), or the
/// points of a brush stroke or mosaic inside the box.
/// <paramref name="Brush"/>: pen | pencil | highlighter (kind ink) or mosaic (kind mosaic).
/// <paramref name="Text"/> ... <paramref name="Background"/>: a text object ("" background: none; a line feed separates lines).
/// <paramref name="MosaicStrength"/>: 1..3.
/// S4.14a: <paramref name="InkGroupId"/> (Tk ink_group_id: "" none), <paramref name="InkStartedMs"/> and
/// <paramref name="InkFinishedMs"/> (Tk ink_started_ms / ink_finished_ms: Unix milliseconds when a pen or pencil
/// stroke began and ended, 0 unknown); kind "formula": <paramref name="Text"/> is the formula, drawn by FormulaOps.</summary>
public sealed partial record PageObject(string Id, string PageUid, string Kind = "shape", string Shape = "rect", string Path = "",
    double X = 0.5, double Y = 0.5, double W = 0.32, double H = 0.18, int Angle = 0,
    string Stroke = "#000000", string Fill = "", double StrokeWidth = 2.0, string StrokeStyle = "solid", int Opacity = 100,
    IReadOnlyList<ObjectPoint>? Points = null,
    string Brush = "pen", string Text = "", string FontFamily = "Microsoft JhengHei", int FontSize = 20,
    string TextColor = "#000000", string Background = "", int MosaicStrength = 3,
    string InkGroupId = "", long InkStartedMs = 0, long InkFinishedMs = 0)
{
    public static readonly IReadOnlyList<string> Shapes = ["rect", "roundrect", "ellipse", "circle", "triangle", "diamond", "arrow", "line"];
    public static readonly IReadOnlyList<string> StrokeStyles = ["solid", "dash", "dot"];
    /// <summary>S4.3a; S4.14a adds "formula".</summary>
    public static readonly IReadOnlyList<string> Kinds = ["shape", "image", "ink", "mosaic", "text", "formula"];
    public static readonly IReadOnlyList<string> Brushes = ["pen", "pencil", "highlighter", "mosaic"];
    /// <summary>Points a brush stroke or a mosaic may have (a shape: 64).</summary>
    public const int MaxStrokePoints = 20_000;
    /// <summary>Characters a text object may have.</summary>
    public const int MaxTextLength = 10_000;
}

/// <summary>S4.8b2 (D247 A, spec 2.3): one page's OCR lines that the user checked in ③ and asked to export as a hidden
/// search layer. <see cref="Result"/> is in the pixels of the picture that was recognised (the page as displayed:
/// rotation and mirror applied), exactly what <c>ExportOptions.AcceptedOcr</c> takes. <see cref="ContentVersion"/> is
/// ③'s opaque key of what was recognised (source, transform, committed patches) and <see cref="Languages"/> the
/// Tesseract languages used; ③ compares both before showing or exporting the layer. Immutable: a change is a new
/// record through <c>DocumentModel.SetOcrLayer</c> / <c>Apply</c>.</summary>
public sealed record PageOcrLayer(string PageUid, string ContentVersion, string Languages, DuplexScanPDF.Dsp.OcrResult Result);
