using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace TestNotes.DocumentCore;

/// <summary>
/// C2-B: combine C2-A's original native PDF page sequence with B3-B1-like
/// path strokes. Reject unsupported content rather than silently flattening it.
/// The returned plan is entirely detached from the caller's .tnote model.
/// </summary>
public sealed class PdfNativeInkCompositionPlan
{
    public required PdfNativeCompositionPlan NativePages { get; init; }
    public required IReadOnlyList<IReadOnlyList<PdfVectorStroke>> StrokesByPage { get; init; }
    public int TotalStrokes => StrokesByPage.Sum(x => x.Count);

    public static PdfNativeInkCompositionPlan Create(NoteDocument note,
        IReadOnlyDictionary<string, byte[]> assets)
    {
        ArgumentNullException.ThrowIfNull(note);
        ArgumentNullException.ThrowIfNull(assets);
        DocumentValidator.Validate(note);
        if (note.Pages.Count == 0) throw new NotSupportedException("No PDF pages to export.");
        // Clone first and clear visual annotations *only on the detached clone*.
        // The native-page planner still validates every PDF source digest, page
        // template, 128 MiB aggregate input budget, and original page order.
        var backgroundOnly = JsonSerializer.Deserialize<NoteDocument>(JsonSerializer.Serialize(note))
            ?? throw new InvalidDataException("Could not clone PDF note for export planning.");
        var strokesByPage = new List<IReadOnlyList<PdfVectorStroke>>(note.Pages.Count);
        int totalPoints = 0;
        foreach (NotePage page in note.Pages)
        {
            PdfBackgroundReference pdf = page.PdfBackground ??
                throw new NotSupportedException("Native export requires PDF-backed pages; use raster compatibility mode for paper pages.");
            if (page.Template is not null)
                throw new NotSupportedException("Paper template overlays require explicit raster compatibility mode.");
            PdfPageGeometry geometry = pdf.Geometry ??
                throw new NotSupportedException("PDF CropBox/rotation geometry must be verified before native ink export.");
            geometry.Validate();
            if (Math.Abs(page.Width-geometry.DisplayWidth*96.0/72) > .05 ||
                Math.Abs(page.Height-geometry.DisplayHeight*96.0/72) > .05)
                throw new InvalidDataException("PDF canvas dimensions disagree with verified CropBox/rotation.");
            var strokes = new List<PdfVectorStroke>();
            foreach (NoteLayer layer in page.Layers)
            {
                if (!layer.IsVisible && layer.Elements.Count > 0)
                    throw new NotSupportedException("Hidden annotation layer cannot be omitted in native export.");
                foreach (NoteElement element in layer.Elements)
                {
                    if (element is not InkElement ink)
                        throw new NotSupportedException("Native overlay exports only InkElement; text, images and independent shapes require C2-C or compatibility mode.");
                    if (ink.Samples.Count == 0 || ink.Samples.Count > 100000 ||
                        ink.RotationDegrees != 0 || ink.PenStyle is not
                        ("ballpoint" or "fountain" or "pencil" or "highlighter"))
                        throw new NotSupportedException("Unsupported, empty or rotated ink annotation.");
                    if (ink.PdfAnnotation is { } reference)
                    {
                        if (!string.Equals(reference.AssetId,pdf.AssetId,StringComparison.Ordinal) ||
                            reference.PageIndex != pdf.PageIndex)
                            throw new InvalidDataException("Ink annotation source/page identity mismatches the PDF background.");
                        if (reference.Anchor is { } anchor)
                        {
                            if (anchor.PdfPoints.Count != ink.Samples.Count)
                                throw new InvalidDataException("Source PDF anchor / ink sample count differs.");
                            // The anchor is checked against current live ink coordinates
                            // so stale pre-transform coordinates never enter the export.
                            PdfAnnotationPrecision.ValidateAnchor(page,ink);
                        }
                    }
                    (byte a,byte red,byte green,byte blue)=ParseHex(ink.Color);
                    double alpha=Math.Clamp(Math.Round(a*ink.Opacity),1,255);
                    double width=ink.Thickness*geometry.DisplayWidth/page.Width;
                    if (!double.IsFinite(width) || width<0.01 || width>100)
                        throw new InvalidDataException("Invalid PDF stroke width.");
                    var points=new PdfPoint[ink.Samples.Count];
                    for(int j=0;j<points.Length;j++)
                    {
                        InkSample sample=ink.Samples[j];
                        if (!double.IsFinite(sample.X) || !double.IsFinite(sample.Y) ||
                            sample.X < -.001 || sample.Y < -.001 ||
                            sample.X > page.Width+.001 || sample.Y > page.Height+.001)
                            throw new NotSupportedException("Off-page stroke cannot be safely cropped in native export.");
                        points[j]=PdfCoordinateMapper.ToPdf(geometry,
                            new PdfPoint(sample.X,sample.Y),page.Width,page.Height);
                    }
                    totalPoints=checked(totalPoints+points.Length);
                    if (totalPoints>300000) throw new NotSupportedException("Ink export exceeds 300,000 sample-point budget.");
                    strokes.Add(new PdfVectorStroke(points,(float)width,
                        red,green,blue,(byte)alpha,ink.PenStyle=="highlighter"));
                }
            }
            strokesByPage.Add(strokes);
        }
        foreach (NotePage page in backgroundOnly.Pages)
            foreach (NoteLayer layer in page.Layers) layer.Elements.Clear();
        PdfNativeCompositionPlan pagePlan=PdfNativeCompositionPlan.Create(backgroundOnly,assets);
        if (pagePlan.Pages.Count != strokesByPage.Count)
            throw new InvalidDataException("Native page and ink page counts disagree.");
        return new PdfNativeInkCompositionPlan { NativePages=pagePlan, StrokesByPage=strokesByPage };
    }

    private static (byte A,byte R,byte G,byte B) ParseHex(string? color)
    {
        if (color is null || color.Length is not (7 or 9) || color[0]!='#' ||
            !uint.TryParse(color.AsSpan(1),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out uint value))
            throw new InvalidDataException("Ink color must be #RRGGBB or #AARRGGBB.");
        return color.Length==7 ? ((byte)255,(byte)(value>>16),(byte)(value>>8),(byte)value) :
            ((byte)(value>>24),(byte)(value>>16),(byte)(value>>8),(byte)value);
    }
}
