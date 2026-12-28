using System.Runtime.InteropServices;
using DuplexScanPDF.Imaging.Tiff;
using SkiaSharp;

namespace DuplexScanPDF.Imaging.Enhance;

public sealed record PillowRgbImage(byte[] Pixels, int Width, int Height);

/// <summary>Reads the RGB input for Pillow's enhancement path. Skia decodes PNG/JPEG;
/// the 16-bit grayscale PNG case follows Pillow's I;16 conversion separately.</summary>
public static class PillowImageReader
{
    public static PillowRgbImage Read(string path)
    {
        using (var stream = File.OpenRead(path))
        {
            Span<byte> head = stackalloc byte[4];
            stream.ReadExactly(head);
            if (head.SequenceEqual("II*\0"u8) || head.SequenceEqual((ReadOnlySpan<byte>)[0x4D, 0x4D, 0, 0x2A]))
            {
                var tiff = PillowTiffReader.Read(path);
                return new PillowRgbImage(tiff.Rgb, tiff.Width, tiff.Height);
            }
        }
        return Decode(File.ReadAllBytes(path));
    }

    public static PillowRgbImage Decode(byte[] encoded)
    {
        ArgumentNullException.ThrowIfNull(encoded);
        ImageSourceLimit.CheckHeader(encoded);
        if (encoded.Length >= 26 && encoded.AsSpan().StartsWith((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10]) &&
            encoded[24] == 16 && encoded[25] == 0)
        {
            var gray = PillowGray16Png.Decode(encoded);
            return new PillowRgbImage(gray.Rgb, gray.Width, gray.Height);
        }

        using var stream = new MemoryStream(encoded, writable: false);
        using var codec = SKCodec.Create(stream) ?? throw new InvalidDataException("Image data invalid");
        int width = codec.Info.Width, height = codec.Info.Height;
        ImageSourceLimit.Check(width, height);
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(info);
        if (codec.GetPixels(info, bitmap.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException("Image data invalid");
        byte[] bgra = new byte[checked(width * height * 4)];
        Marshal.Copy(bitmap.GetPixels(), bgra, 0, bgra.Length);
        byte[] rgba = new byte[bgra.Length];
        for (int i = 0; i < bgra.Length; i += 4)
        {
            rgba[i] = bgra[i + 2]; rgba[i + 1] = bgra[i + 1];
            rgba[i + 2] = bgra[i]; rgba[i + 3] = bgra[i + 3];
        }
        if (PillowPageReader.GifTransparentColor(encoded) is { } transparent)
            for (int i = 0; i < rgba.Length; i += 4)
                if (rgba[i + 3] == 0)
                {
                    rgba[i] = transparent.R; rgba[i + 1] = transparent.G; rgba[i + 2] = transparent.B;
                }
        int orientation = PillowPageReader.Orientation(encoded);
        RgbaImage upright = ExifOrientation.Apply(new RgbaImage(width, height, rgba), orientation);
        var rgb = new byte[checked(upright.Width * upright.Height * 3)];
        for (int p = 0; p < upright.Width * upright.Height; p++)
        {
            rgb[p * 3] = upright.Data[p * 4];
            rgb[p * 3 + 1] = upright.Data[p * 4 + 1];
            rgb[p * 3 + 2] = upright.Data[p * 4 + 2];
        }
        return new PillowRgbImage(rgb, upright.Width, upright.Height);
    }
}
