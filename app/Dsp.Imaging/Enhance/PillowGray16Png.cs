using System.Buffers.Binary;
using System.IO.Compression;

namespace DuplexScanPDF.Imaging.Enhance;

/// <summary>
/// Non-interlaced 16-bit grayscale PNG conversion to RGB. Pillow reads this as
/// I;16 and clamps each 16-bit value to 255 when converting to RGB.
/// </summary>
public static class PillowGray16Png
{
    private static ReadOnlySpan<byte> Signature => [137, 80, 78, 71, 13, 10, 26, 10];

    public static (byte[] Rgb, int Width, int Height) Decode(ReadOnlySpan<byte> png)
    {
        if (!png.StartsWith(Signature)) throw new InvalidDataException("PNG signature");
        int width = 0, height = 0;
        using var compressed = new MemoryStream();
        for (int pos = 8; pos + 12 <= png.Length;)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(png.Slice(pos, 4));
            if (length < 0 || (long)pos + length + 12 > png.Length)
                throw new InvalidDataException("PNG chunk length");
            ReadOnlySpan<byte> type = png.Slice(pos + 4, 4);
            ReadOnlySpan<byte> data = png.Slice(pos + 8, length);
            if (type.SequenceEqual("IHDR"u8))
            {
                if (length != 13 || data[8] != 16 || data[9] != 0 || data[10] != 0 ||
                    data[11] != 0 || data[12] != 0)
                    throw new InvalidDataException("Not a non-interlaced 16-bit grayscale PNG");
                width = BinaryPrimitives.ReadInt32BigEndian(data[..4]);
                height = BinaryPrimitives.ReadInt32BigEndian(data.Slice(4, 4));
                ImageSourceLimit.Check(width, height);
            }
            else if (type.SequenceEqual("IDAT"u8)) compressed.Write(data);
            if (type.SequenceEqual("IEND"u8)) break;
            pos += length + 12;
        }
        if (width == 0 || height == 0) throw new InvalidDataException("Missing PNG header");
        int stride = checked(width * 2);
        var row = new byte[stride];
        var previous = new byte[stride];
        var rgb = new byte[checked(width * height * 3)];
        compressed.Position = 0;
        using var zlib = new ZLibStream(compressed, CompressionMode.Decompress);
        for (int y = 0; y < height; y++)
        {
            int filter = zlib.ReadByte();
            if (filter is < 0 or > 4) throw new InvalidDataException("PNG row filter");
            zlib.ReadExactly(row);
            for (int i = 0; i < stride; i++)
            {
                int left = i >= 2 ? row[i - 2] : 0;
                int above = previous[i];
                int upperLeft = i >= 2 ? previous[i - 2] : 0;
                int predictor = filter switch
                {
                    0 => 0,
                    1 => left,
                    2 => above,
                    3 => (left + above) / 2,
                    _ => Paeth(left, above, upperLeft),
                };
                row[i] = unchecked((byte)(row[i] + predictor));
            }
            for (int x = 0; x < width; x++)
            {
                int value = (row[x * 2] << 8) | row[x * 2 + 1];
                byte channel = (byte)Math.Min(value, 255);
                int at = (y * width + x) * 3;
                rgb[at] = rgb[at + 1] = rgb[at + 2] = channel;
            }
            (row, previous) = (previous, row);
        }
        return (rgb, width, height);
    }

    private static int Paeth(int a, int b, int c)
    {
        int prediction = a + b - c;
        int da = Math.Abs(prediction - a), db = Math.Abs(prediction - b), dc = Math.Abs(prediction - c);
        if (da <= db && da <= dc) return a;
        return db <= dc ? b : c;
    }
}
