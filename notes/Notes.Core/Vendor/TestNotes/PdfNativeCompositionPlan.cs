using System.Security.Cryptography;

namespace TestNotes.DocumentCore;

/// <summary>
/// B3-C2-A: lossless page composition for clean imported PDF pages. The resulting
/// page order may duplicate, omit or interleave pages from distinct sources.
/// NO visible/hidden note overlays or paper templates may be silently omitted.
/// </summary>
public sealed record PdfNativePageEntry(string AssetId, int SourcePageIndex);

public sealed class PdfNativeCompositionPlan
{
    public required IReadOnlyList<PdfNativePageEntry> Pages { get; init; }
    public required IReadOnlyDictionary<string, byte[]> Sources { get; init; }

    public static PdfNativeCompositionPlan Create(NoteDocument note,
        IReadOnlyDictionary<string, byte[]> assets)
    {
        ArgumentNullException.ThrowIfNull(note);
        ArgumentNullException.ThrowIfNull(assets);
        DocumentValidator.Validate(note);
        if (note.Pages.Count is < 1 or > DocumentValidator.MaxPages)
            throw new NotSupportedException("Only 1..100 PDF pages are supported.");
        var pages = new List<PdfNativePageEntry>(note.Pages.Count);
        var sources = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        long sourceBytes = 0;
        foreach (NotePage page in note.Pages)
        {
            PdfBackgroundReference pdf = page.PdfBackground ??
                throw new NotSupportedException("Paper-only pages require the approved compatibility export; native composition cannot omit them.");
            if (page.Template is not null)
                throw new NotSupportedException("Paper overlays require compatibility mode; not yet supported in native output.");
            if (page.Layers.Any(l => l.Elements.Count != 0))
                throw new NotSupportedException("Note annotations require B3-C2-B/C or explicit raster compatibility mode.");
            if (!assets.TryGetValue(pdf.AssetId, out byte[]? bytes) || bytes is null ||
                bytes.Length < 8 || bytes.Length > PdfSourcePreflight.MaxEmbeddedPdfBytes)
                throw new InvalidDataException("Missing or oversized source PDF.");
            if (!sources.ContainsKey(pdf.AssetId))
            {
                sourceBytes = checked(sourceBytes + bytes.Length);
                if (sourceBytes > 128L * 1024 * 1024)
                    throw new InvalidDataException("Native composition source budget exceeds 128 MiB.");
                string actual = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                if (!string.Equals(actual,pdf.AssetId,StringComparison.Ordinal))
                    throw new InvalidDataException("Source PDF SHA-256 mismatch.");
                sources.Add(pdf.AssetId,bytes.ToArray());
            }
            pages.Add(new PdfNativePageEntry(pdf.AssetId, pdf.PageIndex));
        }
        return new PdfNativeCompositionPlan { Pages = pages, Sources = sources };
    }
}
