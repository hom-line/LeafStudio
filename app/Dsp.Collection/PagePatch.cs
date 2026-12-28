namespace DuplexScanPDF.Collection;

// S4.8b2 part B contract (S4_8B2_SPEC 2.4, 2.5; D248 A, D249 A, D251 A). Fixed by Claude; app/Collection.Tests C19
// and C20 call it. Do not change a signature without asking.

/// <summary>S4.8b2 (D249 A, spec 2.4): the OCR line a correction replaced. <see cref="LineKey"/> is ③'s identity of
/// that line (the same key for the patch and the replacement text of one correction, so a second correction of the
/// line updates that pair); <see cref="OriginalText"/> is what OCR read; <see cref="Left"/>..<see cref="Bottom"/> the
/// line's box as fractions of the page as displayed (rotation and mirror applied), as the objects' own X / Y.</summary>
public sealed record OcrCorrection(string LineKey, string OriginalText, double Left, double Top, double Right, double Bottom)
{
    internal bool IsValid =>
        !string.IsNullOrEmpty(LineKey) && OriginalText is not null
        && double.IsFinite(Left) && double.IsFinite(Top) && double.IsFinite(Right) && double.IsFinite(Bottom)
        && Right > Left && Bottom > Top;
}

public sealed partial record PageObject
{
    /// <summary>S4.8b2 (D251 A): non-empty for a background-repair patch: a <c>Kind = "image"</c> object whose
    /// <see cref="Path"/> is the immutable PNG <see cref="PatchStore"/> keeps under this id. The document keeps a page's
    /// patches below its other objects (oldest first) whatever is added or reordered; export and the canvas draw
    /// them as any picture.</summary>
    public string PatchAsset { get; init; } = "";

    /// <summary>S4.8b2 (D249 A): set on both objects of a corrected OCR line (the patch, when there is one, and the
    /// replacement text); null otherwise.</summary>
    public OcrCorrection? Correction { get; init; }

    /// <summary>True for a background-repair patch (<see cref="PatchAsset"/> set).</summary>
    public bool IsPatch => PatchAsset.Length > 0;
}
