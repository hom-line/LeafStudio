using System.Security.Cryptography;

namespace TestNotes.DocumentCore;

/// <summary>
/// R2-B3-A fail-closed gate for a byte-source-preserving PDFium SaveAsCopy.
/// This does NOT render test_notes annotations, page templates, or rearranged pages.
/// An annotated or mixed note must be rejected, never silently flattened or omitted.
/// </summary>
public sealed record PdfSourceCopyPlan(string SourceAssetId, byte[] SourceBytes, int ExpectedPageCount);

public static class PdfExportPlan
{
    public static PdfSourceCopyPlan ForUnmodifiedSourceCopy(
        NoteDocument note, IReadOnlyDictionary<string, byte[]> assets)
    {
        ArgumentNullException.ThrowIfNull(note);
        ArgumentNullException.ThrowIfNull(assets);
        DocumentValidator.Validate(note);
        if (note.Pages.Count == 0)
            throw new NotSupportedException("Cannot export a zero-page PDF.");

        string? id = null;
        for (int index = 0; index < note.Pages.Count; ++index)
        {
            var page = note.Pages[index];
            var pdf = page.PdfBackground;
            if (pdf is null || page.Template is not null ||
                page.Layers.Any(layer => layer.Elements.Count != 0))
                throw new NotSupportedException("R2-B3-A supports only unannotated PDF pages; export with annotations is reserved for R2-B3-B/C.");
            if (pdf.PageIndex != index)
                throw new NotSupportedException("PDF page reorder/duplicates are not supported by the source-copy gate.");
            if (id is not null && !string.Equals(id, pdf.AssetId, StringComparison.Ordinal))
                throw new NotSupportedException("Mixed PDF sources are not supported by the source-copy gate.");
            id = pdf.AssetId;
        }

        if (id is null || !assets.TryGetValue(id, out byte[]? contents) || contents is null ||
            contents.Length < 8 || contents.LongLength > PdfSourcePreflight.MaxEmbeddedPdfBytes)
            throw new InvalidDataException("Missing or oversized original PDF asset.");
        string actual = Convert.ToHexString(SHA256.HashData(contents)).ToLowerInvariant();
        if (!string.Equals(actual, id, StringComparison.Ordinal))
            throw new InvalidDataException("PDF asset SHA-256 mismatch. Export canceled.");
        // Own a copy: callers cannot mutate source between planning and native writing.
        return new PdfSourceCopyPlan(id, (byte[])contents.Clone(), note.Pages.Count);
    }
}

/// <summary>Native gate: copies only the original source PDF, and never an annotated note.</summary>
public interface IPdfSourceCopyExporter
{
    void ExportSourceCopy(NoteDocument note, IReadOnlyDictionary<string, byte[]> assets,
        string newPdfPath, CancellationToken cancellationToken = default);
}
