using System.Buffers.Binary;
using System.IO.Compression;

namespace DuplexScanPDF.Imaging.Enhance;

public sealed record FormulaPreparedImage(int Width, int Height, byte[] Gray, byte[] Contrast,
    int OcrWidth, int OcrHeight, byte[] OcrPixels, byte[] Png);

/// <summary>The L-mode stages of formula_tools.propose_formula, including a metadata-free PNG.</summary>
public static class PillowFormulaPrep
{
    public static FormulaPreparedImage Prepare(FormulaRgbImage image)
    {
        int width = image.Width, height = image.Height;
        if (width < 1 || height < 1 || image.Pixels.Length != checked(width * height * 3))
            throw new ArgumentException("Invalid formula RGB image.", nameof(image));
        var gray = new byte[width * height];
        for (int i = 0; i < gray.Length; i++)
            gray[i] = image.Pixels[i * 3];
        var contrast = new byte[gray.Length];
        byte[] contrastedRgb = PillowEnhanceRgb.Contrast(Triple(gray), width, height, 2);
        for (int i = 0; i < gray.Length; i++) contrast[i] = contrastedRgb[i * 3];
        int scale = width < 800 ? Math.Clamp((int)Math.Round(800.0 / width), 2, 4) : 1;
        int ocrWidth = checked(width * scale), ocrHeight = checked(height * scale);
        byte[] pixels = scale == 1 ? contrast : Resize(contrast, width, height, ocrWidth, ocrHeight);
        return new FormulaPreparedImage(width, height, gray, contrast, ocrWidth, ocrHeight,
            pixels, EncodePng(pixels, ocrWidth, ocrHeight));
    }

    private static byte[] Resize(byte[] gray, int width, int height, int targetWidth, int targetHeight)
    {
        byte[] resized = PillowEnhanceRgb.Resize(Triple(gray), width, height, targetWidth, targetHeight);
        var output = new byte[targetWidth * targetHeight];
        for (int i = 0; i < output.Length; i++) output[i] = resized[i * 3];
        return output;
    }

    private static byte[] Triple(byte[] gray)
    {
        var rgb = new byte[checked(gray.Length * 3)];
        for (int i = 0; i < gray.Length; i++)
            rgb[i * 3] = rgb[i * 3 + 1] = rgb[i * 3 + 2] = gray[i];
        return rgb;
    }

    private static byte[] EncodePng(byte[] pixels, int width, int height)
    {
        using var output = new MemoryStream();
        output.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header[..4], width);
        BinaryPrimitives.WriteInt32BigEndian(header.Slice(4, 4), height);
        header[8] = 8; // 8-bit L
        WriteChunk(output, "IHDR"u8, header);
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            for (int y = 0; y < height; y++)
            {
                zlib.WriteByte(0); // PNG filter None
                zlib.Write(pixels, y * width, width);
            }
        WriteChunk(output, "IDAT"u8, compressed.ToArray());
        WriteChunk(output, "IEND"u8, []);
        return output.ToArray();
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> prefix = stackalloc byte[8];
        BinaryPrimitives.WriteInt32BigEndian(prefix[..4], data.Length);
        type.CopyTo(prefix[4..]);
        stream.Write(prefix);
        stream.Write(data);
        uint crc = 0xffffffff;
        foreach (byte b in type) crc = CrcByte(crc, b);
        foreach (byte b in data) crc = CrcByte(crc, b);
        Span<byte> tail = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(tail, ~crc);
        stream.Write(tail);
    }

    private static uint CrcByte(uint crc, byte value)
    {
        crc ^= value;
        for (int i = 0; i < 8; i++) crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xedb88320u : 0);
        return crc;
    }
}
