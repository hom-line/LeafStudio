using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace DuplexScanPDF.Imaging.Enhance;

/// <summary>Convert a page PNG to RGB and crop it as Pillow image.convert('RGB').crop does for OCR.</summary>
public static class PillowOcrCrop
{
    public static (byte[] Png, int Width, int Height, int Left, int Top) Crop(
        byte[] source, (double X, double Y, double W, double H) box)
    {
        using var stream = new MemoryStream(source, writable: false);
        using var codec = SKCodec.Create(stream) ?? throw new InvalidDataException("PNG image data");
        int width = codec.Info.Width, height = codec.Info.Height;
        ImageSourceLimit.Check(width, height);
        int left = Math.Max(0, checked((int)Math.Round((box.X - box.W / 2) * width)));
        int top = Math.Max(0, checked((int)Math.Round((box.Y - box.H / 2) * height)));
        int right = Math.Min(width, checked((int)Math.Round((box.X + box.W / 2) * width)));
        int bottom = Math.Min(height, checked((int)Math.Round((box.Y + box.H / 2) * height)));
        if (right - left < 5 || bottom - top < 5) return ([], 0, 0, left, top);
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(info);
        if (codec.GetPixels(info, bitmap.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException("PNG pixels");
        byte[] bgra = new byte[checked(width * height * 4)];
        Marshal.Copy(bitmap.GetPixels(), bgra, 0, bgra.Length);
        int cropWidth = right - left, cropHeight = bottom - top;
        byte[] rgb = new byte[checked(cropWidth * cropHeight * 3)];
        for (int y = 0; y < cropHeight; y++)
            for (int x = 0; x < cropWidth; x++)
            {
                int src = ((top + y) * width + left + x) * 4;
                int dst = (y * cropWidth + x) * 3;
                rgb[dst] = bgra[src + 2]; rgb[dst + 1] = bgra[src + 1]; rgb[dst + 2] = bgra[src];
            }
        return (EncodeRgb(rgb, cropWidth, cropHeight), cropWidth, cropHeight, left, top);
    }

    private static byte[] EncodeRgb(byte[] rgb, int width, int height)
    {
        using var output = new MemoryStream();
        output.Write((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10]);
        byte[] ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), height);
        ihdr[8] = 8; ihdr[9] = 2;
        Chunk(output, "IHDR"u8, ihdr);
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            for (int y = 0; y < height; y++)
            {
                zlib.WriteByte(0);
                zlib.Write(rgb, y * width * 3, width * 3);
            }
        }
        Chunk(output, "IDAT"u8, compressed.ToArray());
        Chunk(output, "IEND"u8, []);
        return output.ToArray();
    }

    private static void Chunk(Stream output, ReadOnlySpan<byte> type, byte[] data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        output.Write(length);
        output.Write(type);
        output.Write(data);
        uint crc = 0xffffffff;
        foreach (byte value in type) crc = Update(crc, value);
        foreach (byte value in data) crc = Update(crc, value);
        BinaryPrimitives.WriteUInt32BigEndian(length, ~crc);
        output.Write(length);
    }

    private static uint Update(uint crc, byte value)
    {
        crc ^= value;
        for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
        return crc;
    }
}
