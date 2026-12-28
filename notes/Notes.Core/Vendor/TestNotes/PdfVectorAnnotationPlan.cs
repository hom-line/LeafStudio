using System.Globalization;
using System.Security.Cryptography;

namespace TestNotes.DocumentCore;

/// <summary>Immutable, bounded vector-stroke export plan. No text or images are silently skipped.</summary>
public sealed record PdfVectorStroke(PdfPoint[] Points, float WidthPoints,
    byte Red, byte Green, byte Blue, byte Alpha, bool Highlighter);
public sealed record PdfVectorAnnotationPlan(byte[] SourceBytes,
    IReadOnlyList<IReadOnlyList<PdfVectorStroke>> StrokesByPage, int ExpectedPages);

public static class PdfVectorAnnotationPlanner
{
    public static PdfVectorAnnotationPlan Create(NoteDocument note, IReadOnlyDictionary<string, byte[]> assets)
    {
        ArgumentNullException.ThrowIfNull(note);
        ArgumentNullException.ThrowIfNull(assets);
        DocumentValidator.Validate(note);
        if (note.Pages.Count == 0) throw new NotSupportedException("No pages to export.");
        string? asset = null;
        var result = new List<IReadOnlyList<PdfVectorStroke>>();
        int totalPoints = 0;
        for (int pageIndex = 0; pageIndex < note.Pages.Count; pageIndex++)
        {
            var page = note.Pages[pageIndex];
            var pdf = page.PdfBackground;
            if (pdf is null || page.Template is not null || pdf.PageIndex != pageIndex)
                throw new NotSupportedException("B3-B requires original-order PDF-only pages without paper overlays.");
            if (asset is not null && !string.Equals(asset, pdf.AssetId, StringComparison.Ordinal))
                throw new NotSupportedException("Mixed PDF sources are reserved for B3-C.");
            asset = pdf.AssetId;
            if (pdf.Geometry is not { } geometry)
                throw new NotSupportedException("B3-B requires a recorded PDF CropBox/rotation geometry.");
            geometry.Validate();
            double actualWidth = geometry.DisplayWidth * 96.0 / 72;
            double actualHeight = geometry.DisplayHeight * 96.0 / 72;
            if (Math.Abs(page.Width - actualWidth) > 0.05 ||
                Math.Abs(page.Height - actualHeight) > 0.05)
                throw new NotSupportedException("PDF canvas size differs from recorded source geometry.");
            var strokes = new List<PdfVectorStroke>();
            foreach (var layer in page.Layers)
            {
                if (!layer.IsVisible && layer.Elements.Count != 0)
                    throw new NotSupportedException("Hidden objects are not silently omitted by the PDF exporter.");
                foreach (var element in layer.Elements)
                {
                    if (element is not InkElement ink)
                        throw new NotSupportedException("B3-B vector mode supports ink/highlighter geometry only; text/images/shapes require a later gate.");
                    if (ink.Samples.Count == 0 || ink.RotationDegrees != 0 ||
                        ink.Samples.Count > 100000 || ink.PenStyle is not
                        ("ballpoint" or "fountain" or "pencil" or "highlighter"))
                        throw new NotSupportedException("Unsupported/empty/rotated ink stroke.");
                    if (ink.PdfAnnotation?.Anchor is not null && ink.PdfAnnotation.Anchor.PdfPoints.Count != ink.Samples.Count)
                        throw new InvalidDataException("PDF ink anchor point count mismatch.");
                    var color = ParseHex(ink.Color);
                    byte alpha = (byte)Math.Clamp((int)Math.Round(color.A * ink.Opacity), 1, 255);
                    double ptWidth = ink.Thickness * geometry.DisplayWidth / page.Width;
                    if (!double.IsFinite(ptWidth) || ptWidth < 0.01 || ptWidth > 100)
                        throw new InvalidDataException("Invalid PDF stroke width.");
                    var points = new PdfPoint[ink.Samples.Count];
                    for (int j = 0; j < ink.Samples.Count; j++)
                    {
                        var sample = ink.Samples[j];
                        if (sample.X < -0.001 || sample.Y < -0.001 ||
                            sample.X > page.Width + 0.001 || sample.Y > page.Height + 0.001)
                            throw new NotSupportedException("Off-page ink cannot be safely clipped in B3-B.");
                        // Always use live visible coordinates: group edits and geometry fitting
                        // update InkSample positions; never use OriginalSamples (ghost layer).
                        points[j] = PdfCoordinateMapper.ToPdf(geometry,
                            new PdfPoint(sample.X, sample.Y), page.Width, page.Height);
                    }
                    totalPoints = checked(totalPoints + points.Length);
                    if (totalPoints > 300000)
                        throw new NotSupportedException("Stroke export point budget exceeded.");
                    strokes.Add(new PdfVectorStroke(points, (float)ptWidth,
                        color.R, color.G, color.B, alpha, ink.PenStyle == "highlighter"));
                }
            }
            result.Add(strokes);
        }
        if (asset is null || !assets.TryGetValue(asset, out var original) || original is null ||
            original.Length < 8 || original.LongLength > PdfSourcePreflight.MaxEmbeddedPdfBytes)
            throw new InvalidDataException("Source PDF missing or over the input limit.");
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(original)).ToLowerInvariant(), asset,
            StringComparison.Ordinal))
            throw new InvalidDataException("Source PDF SHA-256 mismatch.");
        return new PdfVectorAnnotationPlan((byte[])original.Clone(), result, note.Pages.Count);
    }

    private static (byte A, byte R, byte G, byte B) ParseHex(string? color)
    {
        if (color is null || color.Length is not (7 or 9) || color[0] != '#')
            throw new InvalidDataException("Unsupported ink color; expected #RRGGBB or #AARRGGBB.");
        uint value;
        if (!uint.TryParse(color.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
            throw new InvalidDataException("Invalid ink color.");
        if (color.Length == 7)
            return (255, (byte)(value >> 16), (byte)(value >> 8), (byte)value);
        return ((byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value);
    }
}
