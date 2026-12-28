namespace DuplexScanPDF.Imaging.Enhance;

using System.Buffers.Binary;

/// <summary>The source dimensions exceed the Python image service's predecode limit.</summary>
public sealed class ImagePixelLimitException : Exception
{
    public ImagePixelLimitException() : base("Image pixel limit") { }
}

internal static class ImageSourceLimit
{
    public const long MaxPixels = 100_000_000; // algo/algo_ops.py: _open, MAX_PIXELS
    public const long PillowBombErrorPixels = 178_956_970; // 2 * Pillow 13.0.0 Image.MAX_IMAGE_PIXELS

    public static void Check(int width, int height)
    {
        if (width < 1 || height < 1) throw new InvalidDataException("Image dimensions invalid");
        long pixels = (long)width * height;
        // Pillow raises DecompressionBombError during Image.open, before algo_ops._open checks MAX_PIXELS.
        if (pixels > PillowBombErrorPixels) throw new InvalidDataException("Pillow image size bomb");
        if (pixels > MaxPixels) throw new ImagePixelLimitException();
    }

    public static void CheckHeader(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 24 && data.StartsWith((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10]))
            Check(BinaryPrimitives.ReadInt32BigEndian(data.Slice(16, 4)), BinaryPrimitives.ReadInt32BigEndian(data.Slice(20, 4)));
        else if (data.Length >= 26 && data.StartsWith("BM"u8))
            Check(BinaryPrimitives.ReadInt32LittleEndian(data.Slice(18, 4)),
                Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(data.Slice(22, 4))));
        else if (data.Length >= 10 && (data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8)))
            Check(BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(6, 2)), BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(8, 2)));
        else if (data.Length >= 4 && data[0] == 0xff && data[1] == 0xd8)
        {
            for (int p = 2; p + 4 <= data.Length;)
            {
                if (data[p] != 0xff || data[p + 1] is 0xda or 0xd9) break;
                int n = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(p + 2, 2));
                if (n < 2 || p + n + 2 > data.Length) break;
                byte marker = data[p + 1];
                if (marker is >= 0xc0 and <= 0xcf and not (0xc4 or 0xc8 or 0xcc) && n >= 8)
                {
                    Check(BinaryPrimitives.ReadUInt16BigEndian(data.Slice(p + 7, 2)),
                        BinaryPrimitives.ReadUInt16BigEndian(data.Slice(p + 5, 2)));
                    break;
                }
                p += n + 2;
            }
        }
        else if (data.Length >= 30 && data.StartsWith("RIFF"u8) && data.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            var type = data.Slice(12, 4);
            if (type.SequenceEqual("VP8X"u8))
                Check(1 + data[24] + (data[25] << 8) + (data[26] << 16),
                    1 + data[27] + (data[28] << 8) + (data[29] << 16));
            else if (type.SequenceEqual("VP8L"u8) && data.Length >= 25 && data[20] == 0x2f)
                Check(1 + (data[21] | ((data[22] & 0x3f) << 8)),
                    1 + ((data[22] >> 6) | (data[23] << 2) | ((data[24] & 0x0f) << 10)));
            else if (type.SequenceEqual("VP8 "u8) && data.Length >= 30)
                Check(BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(26, 2)) & 0x3fff,
                    BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(28, 2)) & 0x3fff);
        }
    }
}
