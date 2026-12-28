// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace LeafStem.Engine.Binary;

public sealed record BinaryHexRow(
    long Offset,
    string OffsetHex,
    string HexBytesFormatted,
    string AsciiPreview,
    int ByteCount);

public sealed record BinaryHexPage(
    string FilePath,
    long FileSizeBytes,
    long PageIndex,
    long TotalPages,
    long StartOffset,
    int BytesInPage,
    IReadOnlyList<BinaryHexRow> Rows);

public sealed record BinaryFileSignatureInfo(
    string FilePath,
    long FileSizeBytes,
    string DetectedFormat,
    string MagicBytesHex,
    string PrefixSha256);

public sealed record BinarySearchMatch(
    bool Found,
    long Offset,
    long PageIndex,
    long ScannedBytes,
    bool HitScanLimit);

/// <summary>
/// On-demand paginated streaming Hex Inspector engine (4KB per page = 256 rows × 16 bytes).
/// Uses <see cref="FileStream.Seek"/> so multi-gigabyte binary files open instantaneously with minimal memory.
/// </summary>
public static class BinaryHexStreamReader
{
    public const int BytesPerRow = 16;
    public const int RowsPerPage = 256;
    public const int PageSizeBytes = BytesPerRow * RowsPerPage; // 4096 bytes (4KB)
    public const long DefaultMaxSearchBytes = 64L * 1024 * 1024; // 64MB safety cap

    public static BinaryHexPage ReadPage(string filePath, long pageIndex)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new BinaryHexPage(filePath ?? string.Empty, 0, 0, 1, 0, 0, Array.Empty<BinaryHexRow>());
        }

        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: PageSizeBytes);
        long fileSize = fs.Length;
        long totalPages = Math.Max(1, (fileSize + PageSizeBytes - 1) / PageSizeBytes);
        long clampedPage = Math.Clamp(pageIndex, 0, totalPages - 1);
        long startOffset = clampedPage * PageSizeBytes;

        fs.Seek(startOffset, SeekOrigin.Begin);
        byte[] buffer = new byte[PageSizeBytes];
        int bytesRead = ReadExactUpTo(fs, buffer, PageSizeBytes);

        var rows = new List<BinaryHexRow>((bytesRead + BytesPerRow - 1) / BytesPerRow);
        var hexSb = new StringBuilder(BytesPerRow * 3 + 2);
        var asciiSb = new StringBuilder(BytesPerRow);

        for (int rowOffset = 0; rowOffset < bytesRead; rowOffset += BytesPerRow)
        {
            int count = Math.Min(BytesPerRow, bytesRead - rowOffset);
            hexSb.Clear();
            asciiSb.Clear();

            for (int i = 0; i < BytesPerRow; i++)
            {
                if (i == 8) hexSb.Append(' '); // Subtle 8-byte midpoint gap

                if (i < count)
                {
                    byte b = buffer[rowOffset + i];
                    hexSb.Append(b.ToString("X2"));
                    hexSb.Append(' ');
                    asciiSb.Append(b >= 0x20 && b <= 0x7E ? (char)b : '.');
                }
                else
                {
                    hexSb.Append("   ");
                    asciiSb.Append(' ');
                }
            }

            long absOffset = startOffset + rowOffset;
            rows.Add(new BinaryHexRow(
                Offset: absOffset,
                OffsetHex: absOffset.ToString("X8"),
                HexBytesFormatted: hexSb.ToString().TrimEnd(),
                AsciiPreview: asciiSb.ToString(),
                ByteCount: count));
        }

        return new BinaryHexPage(filePath, fileSize, clampedPage, totalPages, startOffset, bytesRead, rows);
    }

    public static BinaryFileSignatureInfo InspectSignature(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new BinaryFileSignatureInfo(filePath ?? string.Empty, 0, "檔案不存在", string.Empty, string.Empty);
        }

        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        long fileSize = fs.Length;
        byte[] header = new byte[(int)Math.Min(65536, fileSize)];
        int read = ReadExactUpTo(fs, header, header.Length);

        int magicLen = Math.Min(16, read);
        string magicHex = magicLen > 0 ? Convert.ToHexString(header.AsSpan(0, magicLen)) : string.Empty;
        string format = IdentifyMagicFormat(header.AsSpan(0, read));
        string prefixHash = Convert.ToHexString(SHA256.HashData(header.AsSpan(0, read))).ToLowerInvariant();

        return new BinaryFileSignatureInfo(filePath, fileSize, format, magicHex, prefixHash);
    }

    public static async Task<string> ComputeFullSha256Async(string filePath, CancellationToken cancellationToken = default)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 131072, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(fs, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool TryParseOffset(string? input, out long offset)
    {
        offset = 0;
        if (string.IsNullOrWhiteSpace(input)) return false;
        string trimmed = input.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return long.TryParse(trimmed[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out offset) && offset >= 0;
        }
        return long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out offset) && offset >= 0;
    }

    public static bool TryParseHexPattern(string? hexText, out byte[] pattern)
    {
        pattern = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(hexText)) return false;
        string cleaned = hexText.Replace(" ", string.Empty).Replace("-", string.Empty).Replace("0x", string.Empty, StringComparison.OrdinalIgnoreCase);
        if (cleaned.Length == 0 || cleaned.Length % 2 != 0) return false;
        try
        {
            pattern = Convert.FromHexString(cleaned);
            return pattern.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    public static BinarySearchMatch SearchBytes(
        string filePath,
        byte[] pattern,
        long startOffset = 0,
        long maxScanBytes = DefaultMaxSearchBytes,
        CancellationToken cancellationToken = default)
    {
        if (pattern.Length == 0 || !File.Exists(filePath))
        {
            return new BinarySearchMatch(false, -1, 0, 0, false);
        }

        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 65536);
        long clampedStart = Math.Clamp(startOffset, 0, fs.Length);
        fs.Seek(clampedStart, SeekOrigin.Begin);

        const int chunkSize = 65536;
        int overlap = Math.Max(0, pattern.Length - 1);
        byte[] buf = new byte[chunkSize + overlap];
        int carry = 0;
        long totalScanned = 0;
        long windowFileOffset = clampedStart;

        while (totalScanned < maxScanBytes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int toRead = (int)Math.Min(chunkSize, maxScanBytes - totalScanned);
            int read = fs.Read(buf, carry, toRead);
            if (read <= 0) break;

            int validLen = carry + read;
            int foundIdx = IndexOfBytes(buf.AsSpan(0, validLen), pattern);
            if (foundIdx >= 0)
            {
                long absOffset = windowFileOffset + foundIdx;
                return new BinarySearchMatch(true, absOffset, absOffset / PageSizeBytes, totalScanned + read, false);
            }

            totalScanned += read;
            if (validLen >= overlap && overlap > 0)
            {
                Buffer.BlockCopy(buf, validLen - overlap, buf, 0, overlap);
                carry = overlap;
                windowFileOffset = clampedStart + totalScanned - carry;
            }
            else
            {
                carry = 0;
                windowFileOffset = clampedStart + totalScanned;
            }
        }

        bool hitCap = totalScanned >= maxScanBytes && (clampedStart + totalScanned) < fs.Length;
        return new BinarySearchMatch(false, -1, 0, totalScanned, hitCap);
    }

    public static string IdentifyMagicFormat(ReadOnlySpan<byte> header)
    {
        if (header.Length >= 4)
        {
            if (header[0] == (byte)'G' && header[1] == (byte)'G' && header[2] == (byte)'U' && header[3] == (byte)'F')
                return "GGUF Model (LLM Weights)";
            if (header[0] == 0x89 && header[1] == (byte)'P' && header[2] == (byte)'N' && header[3] == (byte)'G')
                return "PNG Image";
            if (header[0] == (byte)'%' && header[1] == (byte)'P' && header[2] == (byte)'D' && header[3] == (byte)'F')
                return "PDF Document";
            if (header[0] == 0x7F && header[1] == (byte)'E' && header[2] == (byte)'L' && header[3] == (byte)'F')
                return "ELF Executable / Shared Object";
            if (header[0] == (byte)'P' && header[1] == (byte)'K' && header[2] == 0x03 && header[3] == 0x04)
                return "ZIP / Office OpenXML Archive";
            if (header[0] == (byte)'R' && header[1] == (byte)'I' && header[2] == (byte)'F' && header[3] == (byte)'F')
                return "RIFF Container (WAV / AVI / WebP)";
        }

        if (header.Length >= 16 && Encoding.ASCII.GetString(header[..15]) == "SQLite format 3")
            return "SQLite 3 Database";

        if (header.Length >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
            return "JPEG Image";

        if (header.Length >= 2)
        {
            if (header[0] == (byte)'M' && header[1] == (byte)'Z')
                return "PE / Windows Executable (EXE / DLL)";
            if (header[0] == 0x1F && header[1] == 0x8B)
                return "GZIP Compressed Archive";
        }

        return "Raw Binary Data";
    }

    private static int ReadExactUpTo(Stream stream, byte[] buffer, int maxCount)
    {
        int total = 0;
        while (total < maxCount)
        {
            int n = stream.Read(buffer, total, maxCount - total);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }

    private static int IndexOfBytes(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needle)
    {
        return haystack.IndexOf(needle);
    }
}
