using System.Security.Cryptography;

namespace TestNotes.DocumentCore;

/// <summary>R2-B0 metadata only: NOT proof that a PDF is valid, safe to render, or unencrypted.</summary>
public sealed record PdfSourceEvidence(string AssetId, long Length, string HeaderVersion)
{
    public bool RequiresFullParserValidation => true;
}

/// <summary>
/// Bounded, streaming file preflight (not a PDF parser). Must be followed by a trusted backend
/// that validates xref, encryption, page tree, page dimensions and source permissions.
/// </summary>
public static class PdfSourcePreflight
{
    // Matches NoteArchive MaxAssetBytes, so eligible source bytes can fit a .tnote asset.
    public const long MaxEmbeddedPdfBytes = 16L * 1024 * 1024;
    private static readonly byte[] HeaderPrefix = "%PDF-"u8.ToArray();

    public static PdfSourceEvidence Inspect(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) ||
            !string.Equals(Path.GetExtension(filePath), ".pdf", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected a PDF path.", nameof(filePath));

        string fullPath = Path.GetFullPath(filePath);
        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 64 * 1024, options: FileOptions.SequentialScan);
        if (stream.Length < 8 || stream.Length > MaxEmbeddedPdfBytes)
            throw new InvalidDataException("PDF file is empty, truncated or too large for a .tnote asset.");

        Span<byte> header = stackalloc byte[8];
        stream.ReadExactly(header);
        if (!header[..5].SequenceEqual(HeaderPrefix) ||
            header[5] < (byte)'1' || header[5] > (byte)'2' ||
            header[6] != (byte)'.' || header[7] < (byte)'0' || header[7] > (byte)'9')
            throw new InvalidDataException("Missing PDF version header. This is not a full PDF integrity check.");
        stream.Position = 0;
        byte[] digest = SHA256.HashData(stream);
        if (stream.Position != stream.Length)
            throw new InvalidDataException("PDF changed or could not be fully read.");
        string version = string.Create(3, header.ToArray(), (span, b) => {
            span[0] = (char)b[5]; span[1] = '.'; span[2] = (char)b[7];
        });
        return new PdfSourceEvidence(Convert.ToHexString(digest).ToLowerInvariant(),stream.Length,version);
    }
}

/// <summary>Backend contract for R2-B1; implementations must validate before drawing any content.</summary>
public interface IPdfDocumentAdapter : IDisposable
{
    int PageCount { get; }
    PdfPageGeometry GetPageGeometry(int pageIndex);
    /// <summary>Return BGRA32 data, rowStride >= width*4, alpha premultiplied/declared by backend.</summary>
    PdfRasterFrame Render(int pageIndex, int widthPx, int heightPx, CancellationToken cancellationToken = default);
}

public sealed record PdfRasterFrame(int Width, int Height, int RowStride, byte[] Bgra32);

public interface IPdfAdapterFactory
{
    /// <summary>
    /// Must validate complete PDF, require explicit handling of passwords and reject invalid content.
    /// The preflight hash/header alone must never authorize opening.
    /// </summary>
    IPdfDocumentAdapter OpenVerifiedPdf(ReadOnlyMemory<byte> contents, CancellationToken cancellationToken = default);
}

public interface IPdfAnnotationExporter
{
    /// <summary>May only write a NEW output; original source must remain untouched.</summary>
    void ExportAnnotatedCopy(NoteDocument note, IReadOnlyDictionary<string, byte[]> assets,
        string outputPath, CancellationToken cancellationToken = default);
}

/// <summary>Fail closed until approved PDF engine and license are installed in R2-B1/B3.</summary>
public sealed class PdfBackendNotConfigured : IPdfAdapterFactory, IPdfAnnotationExporter
{
    public IPdfDocumentAdapter OpenVerifiedPdf(ReadOnlyMemory<byte> contents,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("PDF renderer is not installed. R2-B0 is contracts/preflight only.");

    public void ExportAnnotatedCopy(NoteDocument note, IReadOnlyDictionary<string, byte[]> assets,
        string outputPath, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("PDF exporter is not installed. Original files were not changed.");
}
