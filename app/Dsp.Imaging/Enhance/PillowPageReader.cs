using System.Buffers.Binary;
using System.Runtime.InteropServices;
using DuplexScanPDF.Imaging.Tiff;
using SkiaSharp;

namespace DuplexScanPDF.Imaging.Enhance;

public sealed record PillowPage(string Kind, byte[] Pixels, int Width, int Height,
    int Orientation, int StoredWidth, int StoredHeight, double PageWidth, double PageHeight, bool Jpeg);

/// <summary>First-frame image-page facts and displayed BGR/BGRA pixels, matching export_plan.py.</summary>
public static class PillowPageReader
{
    public static PillowPage Load(string path)
    {
        using (var file = File.OpenRead(path))
        {
            Span<byte> head = stackalloc byte[4];
            file.ReadExactly(head);
            if (head.SequenceEqual("II*\0"u8) || head.SequenceEqual((ReadOnlySpan<byte>)[77, 77, 0, 42]))
            {
                var t = PillowTiffReader.Read(path);
                return new PillowPage(t.Kind, t.Pixels, t.Width, t.Height, t.Orientation,
                    t.StoredWidth, t.StoredHeight, t.PageWidth, t.PageHeight, t.Jpeg);
            }
        }
        byte[] encoded = File.ReadAllBytes(path);
        ImageSourceLimit.CheckHeader(encoded);
        using var stream = new MemoryStream(encoded, writable: false);
        using var codec = SKCodec.Create(stream) ?? throw new InvalidDataException("Image data invalid");
        int width = codec.Info.Width, height = codec.Info.Height;
        ImageSourceLimit.Check(width, height); // before SKBitmap allocation and GetPixels
        var metadata = ReadMetadata(encoded);
        int orientation = metadata.Orientation;
        RgbaImage image;
        if (encoded.Length >= 26 && encoded.AsSpan().StartsWith((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10]) &&
            encoded[24] == 16 && encoded[25] == 0)
        {
            var gray = PillowGray16Png.Decode(encoded);
            var data = new byte[checked(width * height * 4)];
            for (int p = 0; p < width * height; p++)
            {
                data[p * 4] = gray.Rgb[p * 3]; data[p * 4 + 1] = gray.Rgb[p * 3 + 1];
                data[p * 4 + 2] = gray.Rgb[p * 3 + 2]; data[p * 4 + 3] = 255;
            }
            image = new RgbaImage(width, height, data);
        }
        else
        {
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
            using var bitmap = new SKBitmap(info);
            if (codec.GetPixels(info, bitmap.GetPixels()) != SKCodecResult.Success)
                throw new InvalidDataException("Image data invalid");
            byte[] data = new byte[checked(width * height * 4)];
            Marshal.Copy(bitmap.GetPixels(), data, 0, data.Length);
            for (int i = 0; i < data.Length; i += 4)
                (data[i], data[i + 2]) = (data[i + 2], data[i]);
            if (GifTransparentColor(encoded) is { } color)
                for (int i = 0; i < data.Length; i += 4)
                    if (data[i + 3] == 0)
                    {
                        data[i] = color.R; data[i + 1] = color.G; data[i + 2] = color.B;
                    }
            image = new RgbaImage(width, height, data);
        }
        image = ExifOrientation.Apply(image, orientation);
        bool alpha = false;
        for (int i = 3; i < image.Data.Length; i += 4)
            if (image.Data[i] != 255) { alpha = true; break; }
        int channels = alpha ? 4 : 3;
        byte[] pixels = new byte[checked(image.Width * image.Height * channels)];
        for (int p = 0; p < image.Width * image.Height; p++)
        {
            int from = p * 4, to = p * channels;
            pixels[to] = image.Data[from + 2];
            pixels[to + 1] = image.Data[from + 1];
            pixels[to + 2] = image.Data[from];
            if (alpha) pixels[to + 3] = image.Data[from + 3];
        }
        double pageWidth = width * 72.0 / metadata.XDpi;
        double pageHeight = height * 72.0 / metadata.YDpi;
        if (orientation >= 5) (pageWidth, pageHeight) = (pageHeight, pageWidth);
        return new PillowPage(alpha ? "bgra" : "bgr", pixels, image.Width, image.Height,
            orientation, width, height, pageWidth, pageHeight, metadata.Jpeg);
    }

    public static int Orientation(ReadOnlySpan<byte> encoded) => ReadMetadata(encoded).Orientation;

    internal static (byte R, byte G, byte B)? GifTransparentColor(ReadOnlySpan<byte> gif)
    {
        if (gif.Length < 13 || !(gif.StartsWith("GIF87a"u8) || gif.StartsWith("GIF89a"u8))) return null;
        int globalSize = (gif[10] & 0x80) == 0 ? 0 : 3 * (1 << ((gif[10] & 7) + 1));
        int p = 13 + globalSize, transparent = -1;
        if (p > gif.Length) return null;
        while (p < gif.Length)
        {
            byte block = gif[p++];
            if (block == 0x21 && p < gif.Length)
            {
                byte label = gif[p++];
                if (label == 0xf9 && p + 6 <= gif.Length && gif[p] == 4)
                {
                    transparent = (gif[p + 1] & 1) != 0 ? gif[p + 4] : -1;
                    p += 6;
                }
                else
                {
                    while (p < gif.Length)
                    {
                        int n = gif[p++];
                        if (n == 0) break;
                        p += n;
                        if (p > gif.Length) return null;
                    }
                }
            }
            else if (block == 0x2c && p + 9 <= gif.Length)
            {
                int localSize = (gif[p + 8] & 0x80) == 0 ? 0 : 3 * (1 << ((gif[p + 8] & 7) + 1));
                p += 9;
                int paletteStart = localSize == 0 ? 13 : p;
                int paletteSize = localSize == 0 ? globalSize : localSize;
                int index = transparent * 3;
                if (transparent < 0 || index + 3 > paletteSize || paletteStart + index + 3 > gif.Length) return null;
                return (gif[paletteStart + index], gif[paletteStart + index + 1], gif[paletteStart + index + 2]);
            }
            else break;
        }
        return null;
    }

    private readonly record struct Metadata(int Orientation, double XDpi, double YDpi, bool Jpeg);

    private static Metadata ReadMetadata(ReadOnlySpan<byte> data)
    {
        int orientation = 1;
        double x = 96, y = 96;
        bool jpeg = false;
        if (data.StartsWith((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10]))
        {
            for (int p = 8; p + 12 <= data.Length;)
            {
                int n = BinaryPrimitives.ReadInt32BigEndian(data.Slice(p, 4));
                if (n < 0 || (long)p + n + 12 > data.Length) break;
                ReadOnlySpan<byte> tag = data.Slice(p + 4, 4), value = data.Slice(p + 8, n);
                if (tag.SequenceEqual("pHYs"u8) && n == 9 && value[8] == 1)
                {
                    x = BinaryPrimitives.ReadUInt32BigEndian(value[..4]) * 0.0254;
                    y = BinaryPrimitives.ReadUInt32BigEndian(value.Slice(4, 4)) * 0.0254;
                }
                if (tag.SequenceEqual("eXIf"u8)) orientation = Exif(value).Orientation;
                if (tag.SequenceEqual("IEND"u8)) break;
                p += n + 12;
            }
        }
        else if (data.Length >= 4 && data[0] == 0xff && data[1] == 0xd8)
        {
            int unit = 0, dx = 0, dy = 0, components = 0;
            double? exifX = null, exifY = null;
            int exifUnit = 2;
            for (int p = 2; p + 4 <= data.Length;)
            {
                if (data[p] != 0xff) break;
                byte marker = data[p + 1];
                if (marker is 0xda or 0xd9) break;
                int n = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(p + 2, 2));
                if (n < 2 || p + n + 2 > data.Length) break;
                var value = data.Slice(p + 4, n - 2);
                if (marker == 0xe0 && value.Length >= 12 && value.StartsWith("JFIF\0"u8))
                {
                    unit = value[7]; dx = BinaryPrimitives.ReadUInt16BigEndian(value.Slice(8, 2));
                    dy = BinaryPrimitives.ReadUInt16BigEndian(value.Slice(10, 2));
                }
                if (marker == 0xe1 && value.Length >= 6 && value.StartsWith("Exif\0\0"u8))
                {
                    var e = Exif(value[6..]);
                    orientation = e.Orientation;
                    exifX = e.XDpi; exifY = e.YDpi; exifUnit = e.Unit;
                }
                if (marker is >= 0xc0 and <= 0xcf and not (0xc4 or 0xc8 or 0xcc) && value.Length >= 6)
                    components = value[5];
                p += n + 2;
            }
            jpeg = components is 1 or 3;
            if (unit is 1 or 2 && dx > 0 && dy > 0)
            {
                x = dx * (unit == 2 ? 2.54 : 1.0);
                y = dy * (unit == 2 ? 2.54 : 1.0);
            }
            else if (exifX is not null && exifY is not null)
            {
                x = exifX.Value * (exifUnit == 3 ? 2.54 : 1.0);
                y = exifY.Value * (exifUnit == 3 ? 2.54 : 1.0);
            }
        }
        else if (data.Length >= 46 && data.StartsWith("BM"u8))
        {
            x = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(38, 4)) * 0.0254;
            y = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(42, 4)) * 0.0254;
        }
        else if (data.Length >= 12 && data.StartsWith("RIFF"u8) && data.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            for (int p = 12; p + 8 <= data.Length;)
            {
                int n = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(p + 4, 4));
                if (n < 0 || (long)p + 8 + n > data.Length) break;
                var value = data.Slice(p + 8, n);
                if (data.Slice(p, 4).SequenceEqual("EXIF"u8))
                    orientation = Exif(value.StartsWith("Exif\0\0"u8) ? value[6..] : value).Orientation;
                p += 8 + n + (n & 1);
            }
        }
        return new Metadata(orientation, Dpi(x), Dpi(y), jpeg);
    }

    private static double Dpi(double value)
    {
        double rounded = Math.Round(value, MidpointRounding.ToEven);
        return rounded is >= 16 and <= 10000 ? rounded : 96;
    }

    private static (int Orientation, double? XDpi, double? YDpi, int Unit) Exif(ReadOnlySpan<byte> t)
    {
        if (t.Length < 8) return (1, null, null, 2);
        bool le = t.StartsWith("II"u8);
        if (!le && !t.StartsWith("MM"u8)) return (1, null, null, 2);
        if (U16(t, 2, le) != 42) return (1, null, null, 2);
        uint start = U32(t, 4, le);
        if (start > t.Length - 2) return (1, null, null, 2);
        int count = U16(t, (int)start, le), orientation = 1, unit = 2;
        double? x = null, y = null;
        for (int i = 0; i < count; i++)
        {
            long p = (long)start + 2 + 12L * i;
            if (p + 12 > t.Length) break;
            int at = (int)p, tag = U16(t, at, le);
            if ((tag == 274 || tag == 296) && U16(t, at + 2, le) == 3 && U32(t, at + 4, le) == 1)
            {
                int v = U16(t, at + 8, le);
                if (tag == 274 && v is >= 1 and <= 8) orientation = v;
                if (tag == 296) unit = v;
            }
            if (tag is 282 or 283 && U16(t, at + 2, le) == 5 && U32(t, at + 4, le) == 1)
            {
                uint offset = U32(t, at + 8, le);
                if (offset <= t.Length - 8)
                {
                    uint denominator = U32(t, (int)offset + 4, le);
                    double? v = denominator == 0 ? null : (double)U32(t, (int)offset, le) / denominator;
                    if (tag == 282) x = v; else y = v;
                }
            }
        }
        return (orientation, x, y, unit);
    }

    private static ushort U16(ReadOnlySpan<byte> bytes, int at, bool le) =>
        le ? BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(at, 2)) : BinaryPrimitives.ReadUInt16BigEndian(bytes.Slice(at, 2));

    private static uint U32(ReadOnlySpan<byte> bytes, int at, bool le) =>
        le ? BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(at, 4)) : BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(at, 4));
}
