using System.Buffers.Binary;

namespace DuplexScanPDF.Imaging.Enhance;

/// <summary>Repack a PNG for Tesseract without source metadata, especially pHYs.
/// The image chunks are kept verbatim, so the decoded samples and PNG color mode remain unchanged.</summary>
public static class PillowOcrPng
{
    private static ReadOnlySpan<byte> Signature => [137, 80, 78, 71, 13, 10, 26, 10];

    public static byte[] Resave(byte[] png)
    {
        ArgumentNullException.ThrowIfNull(png);
        if (!png.AsSpan().StartsWith(Signature)) throw new InvalidDataException("PNG signature");
        using var output = new MemoryStream(png.Length);
        output.Write(Signature);
        bool header = false, data = false, end = false;
        for (int p = Signature.Length; p + 12 <= png.Length;)
        {
            uint length = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(p, 4));
            if (length > int.MaxValue || (long)p + 12 + length > png.Length) throw new InvalidDataException("PNG chunk length");
            var type = png.AsSpan(p + 4, 4);
            bool keep = type.SequenceEqual("IHDR"u8) || type.SequenceEqual("PLTE"u8) ||
                        type.SequenceEqual("tRNS"u8) || type.SequenceEqual("IDAT"u8) || type.SequenceEqual("IEND"u8);
            if (type.SequenceEqual("IHDR"u8)) header = true;
            if (type.SequenceEqual("IDAT"u8)) data = true;
            if (type.SequenceEqual("IEND"u8)) end = true;
            if (keep) output.Write(png, p, checked((int)length + 12));
            p += checked((int)length + 12);
            if (end) break;
        }
        if (!header || !data || !end) throw new InvalidDataException("PNG image chunks");
        return output.ToArray();
    }
}
