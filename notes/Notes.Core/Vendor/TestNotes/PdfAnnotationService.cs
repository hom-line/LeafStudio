using System.Text.Json.Serialization;

namespace TestNotes.DocumentCore;

/// <summary>
/// Optional, independently authored annotation association for a single source PDF page.
/// Coordinates remain the existing page-local test_notes DIP until R2-B2-C mapping gates.
/// Never describes native PDF annotations or modifies the source PDF bytes.
/// </summary>
public sealed class PdfAnnotationReference
{
    public string AssetId { get; set; } = "";
    public int PageIndex { get; set; }
    public string Kind { get; set; } = "ink"; // ink | highlighter | text
    /// <summary>R2-B2-C: stable coordinates in the *unrotated* source PDF CropBox space.
    /// Null for older documents or before the first captured edit.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PdfAnnotationAnchor? Anchor { get; set; }
}

public static class PdfAnnotationService
{
    public static PdfAnnotationReference? ForPage(NotePage page, string kind)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (kind is not ("ink" or "highlighter" or "text"))
            throw new InvalidDataException("Unknown PDF annotation type.");
        var source = page.PdfBackground;
        if (source is null) return null;
        PdfBackgroundService.Validate(source);
        return new PdfAnnotationReference { AssetId = source.AssetId, PageIndex = source.PageIndex, Kind = kind };
    }

    public static PdfAnnotationReference? Copy(PdfAnnotationReference? source) => source is null ? null :
        new PdfAnnotationReference { AssetId = source.AssetId, PageIndex = source.PageIndex,
            Kind = source.Kind, Anchor = source.Anchor is null ? null : new PdfAnnotationAnchor
            {
                CanvasWidthDip = source.Anchor.CanvasWidthDip,
                CanvasHeightDip = source.Anchor.CanvasHeightDip,
                PdfPoints = source.Anchor.PdfPoints.Select(p => new PdfPoint(p.X, p.Y)).ToList()
            } };

    // Page changes must discard a previous PDF anchor until the target geometry is known.
    public static PdfAnnotationReference? Retarget(NotePage target, PdfAnnotationReference? source)
        => source is null ? null : ForPage(target, source.Kind);

    public static void Validate(NotePage page, NoteElement element)
    {
        var reference = element.PdfAnnotation;
        if (reference is null) return; // R2-B1 / legacy editable overlays remain valid.
        PdfBackgroundService.Validate(page.PdfBackground);
        if (page.PdfBackground is null || reference.AssetId != page.PdfBackground.AssetId ||
            reference.PageIndex != page.PdfBackground.PageIndex ||
            reference.Kind is not ("ink" or "highlighter" or "text"))
            throw new InvalidDataException("PDF annotation points at another source page.");
        if (reference.Anchor is not null)
            PdfAnnotationPrecision.ValidateAnchor(page, element);
        if (element is InkElement ink)
        {
            if (reference.Kind == "text" ||
                (reference.Kind == "highlighter") != (ink.PenStyle == "highlighter"))
                throw new InvalidDataException("PDF annotation ink style mismatch.");
        }
        else if (element is TextElement)
        {
            if (reference.Kind != "text")
                throw new InvalidDataException("PDF annotation text type mismatch.");
        }
        else throw new InvalidDataException("PDF annotation type is not supported.");
    }
}

/// <summary>A source-PDF anchor; sample positions or the four unrotated text-box corners.
/// The element's RotationDegrees remains independent and is never cumulatively transformed.</summary>
public sealed class PdfAnnotationAnchor
{
    public double CanvasWidthDip { get; set; }
    public double CanvasHeightDip { get; set; }
    public List<PdfPoint> PdfPoints { get; set; } = new();
}
