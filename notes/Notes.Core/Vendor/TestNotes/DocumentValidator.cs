using System.Text.RegularExpressions;

namespace TestNotes.DocumentCore;

public static class DocumentValidator
{
    public const int MaxPages = 100;
    public const int MaxElementsPerLayer = 5000;
    private static readonly Regex Sha256 = new("^[0-9a-f]{64}$", RegexOptions.CultureInvariant);

    public static void Validate(NoteDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.SchemaVersion != 1) throw new InvalidDataException("Unsupported document schema version.");
        if (document.Id == Guid.Empty) throw new InvalidDataException("Empty document ID.");
        if (document.Title is null || document.Title.Length > 1000) throw new InvalidDataException("Invalid title.");
        if (document.Pages is null || document.Pages.Count > MaxPages) throw new InvalidDataException("Invalid pages.");
        var ids = new HashSet<Guid> { document.Id };
        foreach (var page in document.Pages)
        {
            if (page is null || !ids.Add(page.Id) || page.Id == Guid.Empty) throw new InvalidDataException("Invalid/duplicate page ID.");
            if (page.Name is null || page.Name.Length > 80) throw new InvalidDataException("Invalid page name.");
            Range(page.Width, 1, 100000); Range(page.Height, 1, 100000);
            FlowTextService.Validate(page.FlowText);
            OneNoteInspiredMetadata.ValidateTags(page.Tags);
            PageTemplateService.Validate(page.Template);
            PdfBackgroundService.Validate(page.PdfBackground);
            if (page.Layers is null || page.Layers.Count > 100) throw new InvalidDataException("Invalid layers.");
            foreach (var layer in page.Layers)
            {
                if (layer is null || !ids.Add(layer.Id) || layer.Id == Guid.Empty) throw new InvalidDataException("Invalid/duplicate layer ID.");
                if (layer.Name is null || layer.Name.Length > 256) throw new InvalidDataException("Invalid layer name.");
                if (layer.Elements is null || layer.Elements.Count > MaxElementsPerLayer) throw new InvalidDataException("Invalid elements.");
                foreach (var e in layer.Elements)
                {
                    if (e is null || e.Id == Guid.Empty || !ids.Add(e.Id)) throw new InvalidDataException("Invalid/duplicate element ID.");
                    Range(e.X,-100000,100000); Range(e.Y,-100000,100000);
                    Range(e.Width,0,100000); Range(e.Height,0,100000);
                    Range(e.RotationDegrees,-360,360);
                    PdfAnnotationService.Validate(page,e);
                    switch (e)
                    {
                        case TextElement t:
                            if (t.Text is null || t.Text.Length > 1000000) throw new InvalidDataException("Text too long.");
                            Range(t.FontSize,1,400); break;
                        case InkElement ink:
                            OneNoteInspiredMetadata.ValidateReplay(ink.Replay);
                            if (ink.GroupId == Guid.Empty) throw new InvalidDataException("Invalid ink group ID.");
                            Range(ink.Thickness,0.01,100);
                            if (!PenPresets.IsSupportedStyle(ink.PenStyle))
                                throw new InvalidDataException("Unsupported ink pen style.");
                            Range(ink.Opacity,0.05,1.0);
                            if (ink.Samples is null || ink.Samples.Count > 100000) throw new InvalidDataException("Invalid stroke.");
                            foreach (var pt in ink.Samples) ValidateInkPoint(pt);
                            if (ink.GeometryKind is null || (ink.GeometryKind.Length > 0 &&
                                !GeometryRecognition.Kinds.Contains(ink.GeometryKind, StringComparer.Ordinal)))
                                throw new InvalidDataException("Invalid geometry kind.");
                            if (ink.OriginalSamples is not null)
                            {
                                if (ink.GeometryKind.Length == 0 || ink.OriginalSamples.Count < 3 ||
                                    ink.OriginalSamples.Count > 100000)
                                    throw new InvalidDataException("Invalid original geometry stroke.");
                                foreach (var pt in ink.OriginalSamples) ValidateInkPoint(pt);
                            }
                            break;
                        case ImageElement img:
                            AssetId(img.AssetId);
                            if (img.MediaType is not ("image/png" or "image/jpeg")) throw new InvalidDataException("Unsupported image type.");
                            break;
                        case PdfPageReferenceElement pdf:
                            AssetId(pdf.AssetId);
                            if (pdf.PageIndex < 0) throw new InvalidDataException("Invalid PDF page index.");
                            break;
                        case ShapeElement shape:
                            if (shape.Shape is not ("line" or "rectangle" or "ellipse" or "arrow"))
                                throw new InvalidDataException("Unsupported shape type.");
                            Range(shape.StrokeWidth,0.01,100); break;
                        default: throw new InvalidDataException("Unknown element type.");
                    }
                }
            }
        }
        TextAudioAnchorService.Validate(document, ids);
    }
    private static void ValidateInkPoint(InkSample pt)
    {
        if (pt is null) throw new InvalidDataException("Invalid ink point.");
        Range(pt.X, -100000, 100000);
        Range(pt.Y, -100000, 100000);
        Range(pt.Pressure, 0, 1);
    }

    public static void AssetId(string id)
    {
        if (id is null || !Sha256.IsMatch(id)) throw new InvalidDataException("Invalid asset ID.");
    }
    private static void Range(double value,double min,double max)
    {
        if (!double.IsFinite(value) || value<min || value>max) throw new InvalidDataException("Invalid numeric value.");
    }
}
