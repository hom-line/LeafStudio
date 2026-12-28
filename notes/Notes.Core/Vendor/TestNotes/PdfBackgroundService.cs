namespace TestNotes.DocumentCore;

/// <summary>
/// A reference to original source bytes in .tnote assets, never a flattened bitmap.
/// An absent field is the same as legacy non-PDF page. No engine is included in R2-B0.
/// </summary>
public sealed class PdfBackgroundReference
{
    public string AssetId { get; set; } = "";
    public int PageIndex { get; set; }
    /// <summary>Actual PDFium CropBox and /Rotate at the time of import.
    /// Optional so R2-B1 and older .tnote files still deserialize unchanged.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PdfPageGeometry? Geometry { get; set; }
}

public static class PdfBackgroundService
{
    public static void Validate(PdfBackgroundReference? background)
    {
        if (background is null) return;
        DocumentValidator.AssetId(background.AssetId);
        if (background.PageIndex < 0 || background.PageIndex > 999999)
            throw new InvalidDataException("Invalid PDF source page index.");
        background.Geometry?.Validate();
    }

    /// <summary>
    /// Attaches validated ASSET ID only. Caller must pass bytes in .tnote asset dictionary,
    /// and R2-B1 must still validate/authorize actual PDF before rendering.
    /// Caller owns transaction boundary and thumbnail invalidation.
    /// </summary>
    public static bool Set(NotePage page, PdfBackgroundReference? value)
    {
        ArgumentNullException.ThrowIfNull(page);
        Validate(value);
        var old = page.PdfBackground;
        if (old?.AssetId == value?.AssetId && old?.PageIndex == value?.PageIndex &&
            old?.Geometry == value?.Geometry) return false;
        page.PdfBackground = value is null ? null : new PdfBackgroundReference {
            AssetId = value.AssetId, PageIndex = value.PageIndex, Geometry = value.Geometry
        };
        return true;
    }
}
