using System.IO;

namespace TestNotes.DocumentCore;

/// <summary>
/// Persist editable overlay geometry in original PDF points, not viewport coordinates.
/// This changes only optional metadata; the original PDF remains immutable.
/// </summary>
public static class PdfAnnotationPrecision
{
    private const double TolerancePt = 0.01;

    /// <summary>Capture after a complete gesture, not during each mouse-move.
    /// Replacing an anchor does not create its own Undo transaction.</summary>
    public static bool CaptureAnchor(NotePage page, NoteElement element)
    {
        ArgumentNullException.ThrowIfNull(page); ArgumentNullException.ThrowIfNull(element);
        if (element.PdfAnnotation is not { } reference ||
            page.PdfBackground?.Geometry is not { } geometry) return false;
        PdfBackgroundService.Validate(page.PdfBackground);
        if (reference.AssetId != page.PdfBackground.AssetId ||
            reference.PageIndex != page.PdfBackground.PageIndex)
            throw new InvalidDataException("Annotation source differs from page source.");
        geometry.Validate();
        // A page created by the supported importer uses exactly 96/72 DIPs
        // per PDF point; allow later uniform page resizing, never axis skew.
        double aspectX = page.Width / geometry.DisplayWidth;
        double aspectY = page.Height / geometry.DisplayHeight;
        if (!double.IsFinite(aspectX) || !double.IsFinite(aspectY) ||
            Math.Abs(aspectX-aspectY) > Math.Max(aspectX,aspectY)*1e-8)
            throw new InvalidDataException("PDF page size and CropBox aspect ratio disagree.");
        var points = ElementPagePoints(element);
        var result = new PdfAnnotationAnchor
        {
            CanvasWidthDip = page.Width, CanvasHeightDip = page.Height,
            PdfPoints = points.Select(p => PdfCoordinateMapper.ToPdf(geometry,p,page.Width,page.Height)).ToList()
        };
        // WPF StylusPoint may quantize sub-pixel positions while reloading the
        // same visual. Preserve the authoritative source points if the visual
        // did not materially change, avoiding repeated lossy round-trips.
        if (reference.Anchor is { } current &&
            current.CanvasWidthDip == result.CanvasWidthDip &&
            current.CanvasHeightDip == result.CanvasHeightDip &&
            current.PdfPoints is not null &&
            current.PdfPoints.Count == result.PdfPoints.Count &&
            current.PdfPoints.Zip(result.PdfPoints).All(pair =>
                Math.Abs(pair.First.X-pair.Second.X) <= 0.005 &&
                Math.Abs(pair.First.Y-pair.Second.Y) <= 0.005))
            return false;
        reference.Anchor = result;
        return true;
    }

    /// <summary>Reproject on page-canvas dimension changes, never on zoom/pan/DPI updates.
    /// For a legacy annotation (or an unchanged canvas) this is a no-op.</summary>
    public static bool ReprojectIfResized(NotePage page, NoteElement element)
    {
        ArgumentNullException.ThrowIfNull(page); ArgumentNullException.ThrowIfNull(element);
        if (element.PdfAnnotation?.Anchor is not { } anchor ||
            page.PdfBackground?.Geometry is not { } geometry) return false;
        ValidateAnchorEnvelope(page, element, anchor);
        if (anchor.CanvasWidthDip == page.Width && anchor.CanvasHeightDip == page.Height)
            return false;
        // Reject non-uniform resizing of a rotated WPF overlay; otherwise rotation
        // and aspect would silently diverge. Explicit page-resize support is future work.
        double sx = page.Width/anchor.CanvasWidthDip;
        double sy = page.Height/anchor.CanvasHeightDip;
        if (Math.Abs(sx-sy) > Math.Max(sx,sy) * 1e-8)
            throw new InvalidDataException("Non-uniform PDF canvas rescaling requires explicit migration.");
        var output = anchor.PdfPoints.Select(p => PdfCoordinateMapper.ToCanvas(
            geometry,p,page.Width,page.Height)).ToArray();
        if (element is InkElement ink)
        {
            if (output.Length != ink.Samples.Count) throw new InvalidDataException("Ink anchor count mismatch.");
            for (int i=0; i<output.Length; i++)
            { ink.Samples[i].X=output[i].X; ink.Samples[i].Y=output[i].Y; }
        }
        else if (element is TextElement text)
        {
            if (output.Length != 4) throw new InvalidDataException("Text anchor requires four corners.");
            text.X = output[0].X; text.Y = output[0].Y;
            text.Width = output[1].X-output[0].X;
            text.Height = output[3].Y-output[0].Y;
        }
        else throw new InvalidDataException("Unsupported PDF annotation precision type.");
        anchor.CanvasWidthDip=page.Width;
        anchor.CanvasHeightDip=page.Height;
        return true;
    }

    /// <summary>Use for persisted anchor metadata integrity, not for mid-gesture visuals.</summary>
    public static void ValidateAnchor(NotePage page, NoteElement element)
    {
        var anchor = element.PdfAnnotation?.Anchor ?? throw new InvalidDataException("PDF anchor missing.");
        ValidateAnchorEnvelope(page, element, anchor);
        if (page.PdfBackground?.Geometry is not { } geometry)
            throw new InvalidDataException("PDF anchor requires source page geometry.");
        var expected = ElementPagePoints(element);
        if (expected.Length != anchor.PdfPoints.Count)
            throw new InvalidDataException("PDF anchor / element point count mismatch.");
        for (int i=0; i<expected.Length; i++)
        {
            PdfPoint pdf = PdfCoordinateMapper.ToPdf(geometry,expected[i],page.Width,page.Height);
            PdfPoint stored = anchor.PdfPoints[i];
            if (Math.Abs(pdf.X-stored.X)>TolerancePt || Math.Abs(pdf.Y-stored.Y)>TolerancePt)
                throw new InvalidDataException("PDF annotation anchor is stale or altered.");
        }
    }

    private static void ValidateAnchorEnvelope(NotePage page, NoteElement element, PdfAnnotationAnchor anchor)
    {
        if (!double.IsFinite(anchor.CanvasWidthDip) || !double.IsFinite(anchor.CanvasHeightDip) ||
            anchor.CanvasWidthDip <= 0 || anchor.CanvasHeightDip <= 0 ||
            anchor.CanvasWidthDip>100000 || anchor.CanvasHeightDip>100000 ||
            anchor.PdfPoints is null || anchor.PdfPoints.Count > 100000 ||
            (element is TextElement && anchor.PdfPoints.Count!=4) ||
            (element is InkElement ink && (ink.Samples is null ||
                anchor.PdfPoints.Count!=ink.Samples.Count)))
            throw new InvalidDataException("Invalid PDF source anchor.");
        if (page.PdfBackground?.Geometry is not { } geometry)
            throw new InvalidDataException("PDF page geometry required for anchor.");
        foreach (var p in anchor.PdfPoints)
            _ = PdfCoordinateMapper.ToCanvas(geometry,p,page.Width,page.Height);
    }

    private static PdfPoint[] ElementPagePoints(NoteElement e) => e switch
    {
        InkElement i when i.Samples is not null && i.Samples.All(p=>p is not null) =>
            i.Samples.Select(p=>new PdfPoint(p.X,p.Y)).ToArray(),
        // Rectangle corners are unrotated; the object keeps a separate RotationDegrees.
        TextElement t => [new(t.X,t.Y), new(t.X+t.Width,t.Y),
            new(t.X+t.Width,t.Y+t.Height), new(t.X,t.Y+t.Height)],
        _ => throw new InvalidDataException("Precision anchors support ink/text only.")
    };
}
