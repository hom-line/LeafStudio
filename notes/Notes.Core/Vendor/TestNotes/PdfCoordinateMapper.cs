namespace TestNotes.DocumentCore;

/// <summary>PDF crop box in PDF points, origin bottom-left; rotation is clockwise in 90-degree steps.</summary>
public readonly record struct PdfPageGeometry(double Left, double Bottom, double Width, double Height, int RotationDegrees)
{
    public void Validate()
    {
        if (!double.IsFinite(Left) || !double.IsFinite(Bottom) ||
            !double.IsFinite(Width) || !double.IsFinite(Height) || Width <= 0 || Height <= 0 ||
            Width > 100000 || Height > 100000 || RotationDegrees is not (0 or 90 or 180 or 270))
            throw new InvalidDataException("Invalid PDF crop box/rotation.");
    }
    [System.Text.Json.Serialization.JsonIgnore]
    public double DisplayWidth => RotationDegrees is 90 or 270 ? Height : Width;
    [System.Text.Json.Serialization.JsonIgnore]
    public double DisplayHeight => RotationDegrees is 90 or 270 ? Width : Height;
}

public readonly record struct PdfPoint(double X, double Y);

public static class PdfCoordinateMapper
{
    /// <summary>Maps a PDF point (bottom-left origin) into the test_notes canvas (top-left origin).</summary>
    public static PdfPoint ToCanvas(PdfPageGeometry page, PdfPoint pdf, double canvasWidth, double canvasHeight)
    {
        Validate(page, pdf, canvasWidth, canvasHeight);
        double u = pdf.X - page.Left, v = pdf.Y - page.Bottom;
        (double x,double y) = page.RotationDegrees switch {
            0 => (u,page.Height-v),
            90 => (v,u),
            180 => (page.Width-u,v),
            270 => (page.Height-v,page.Width-u),
            _ => throw new InvalidDataException("Invalid rotation.")
        };
        return new(x * canvasWidth/page.DisplayWidth,y * canvasHeight/page.DisplayHeight);
    }

    /// <summary>Inverse map, needed for exporting annotations without coordinate drift.</summary>
    public static PdfPoint ToPdf(PdfPageGeometry page, PdfPoint canvas, double canvasWidth, double canvasHeight)
    {
        Validate(page,canvas,canvasWidth,canvasHeight);
        double x = canvas.X * page.DisplayWidth/canvasWidth;
        double y = canvas.Y * page.DisplayHeight/canvasHeight;
        (double u,double v) = page.RotationDegrees switch {
            0 => (x,page.Height-y),
            90 => (y,x),
            180 => (page.Width-x,y),
            270 => (page.Width-y,page.Height-x),
            _ => throw new InvalidDataException("Invalid rotation.")
        };
        return new(page.Left+u,page.Bottom+v);
    }

    private static void Validate(PdfPageGeometry page,PdfPoint point,double width,double height)
    {
        page.Validate();
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y) ||
            !double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0 ||
            width > 100000 || height > 100000)
            throw new InvalidDataException("Invalid PDF/canvas coordinates.");
    }
}
