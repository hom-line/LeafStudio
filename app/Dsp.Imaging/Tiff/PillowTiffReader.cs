using BitMiracle.LibTiff.Classic;
using DuplexScanPDF.Imaging.Enhance;
using LibTiff = BitMiracle.LibTiff.Classic.Tiff;

namespace DuplexScanPDF.Imaging.Tiff;

public sealed record PillowTiffImage(string Kind, byte[] Pixels, byte[] Rgb, int Width, int Height,
    int Orientation, int StoredWidth, int StoredHeight, double PageWidth, double PageHeight, bool Jpeg);

/// <summary>Reads the first TIFF directory with LibTiff.NET, then applies Pillow's
/// sample conversion, orientation, and image page sizing rules.</summary>
public static class PillowTiffReader
{
    public static PillowTiffImage Read(string path)
    {
        using LibTiff tiff = LibTiff.Open(path, "r") ?? throw new InvalidDataException("TIFF invalid");
        int rawWidth = Field(tiff, TiffTag.IMAGEWIDTH, 0);
        int rawHeight = Field(tiff, TiffTag.IMAGELENGTH, 0);
        ImageSourceLimit.Check(rawWidth, rawHeight);
        int bits = Field(tiff, TiffTag.BITSPERSAMPLE, 1);
        int samples = Field(tiff, TiffTag.SAMPLESPERPIXEL, 1);
        int photo = Field(tiff, TiffTag.PHOTOMETRIC, 1);
        int orientation = Field(tiff, TiffTag.ORIENTATION, 1);
        if (orientation is < 1 or > 8) orientation = 1;
        if (Field(tiff, TiffTag.PLANARCONFIG, 1) != 1)
            throw new InvalidDataException("TIFF planar layout");
        if (!((bits == 1 && samples == 1 && photo is 0 or 1) ||
              (bits == 8 && samples == 1 && photo is 0 or 1 or 3) ||
              (bits == 16 && samples == 1 && photo is 0 or 1) ||
              (bits == 8 && samples is 3 or 4 && photo == 2)))
            throw new InvalidDataException("TIFF pixel mode");

        ushort[][]? palette = null;
        if (photo == 3)
        {
            FieldValue[] fields = tiff.GetField(TiffTag.COLORMAP) ?? throw new InvalidDataException("TIFF palette");
            if (fields.Length < 3) throw new InvalidDataException("TIFF palette");
            palette = [fields[0].ToUShortArray(), fields[1].ToUShortArray(), fields[2].ToUShortArray()];
        }

        byte[] rgba = new byte[checked(rawWidth * rawHeight * 4)];
        int scanlineSize = tiff.ScanlineSize();
        byte[] row = new byte[scanlineSize];
        for (int y = 0; y < rawHeight; y++)
        {
            if (!tiff.ReadScanline(row, y)) throw new InvalidDataException("TIFF scanline");
            for (int x = 0; x < rawWidth; x++)
            {
                int r, g, b, a = 255;
                if (bits == 1)
                {
                    int bit = (row[x / 8] >> (7 - x % 8)) & 1;
                    r = g = b = (photo == 0 ? 1 - bit : bit) * 255;
                }
                else if (bits == 16)
                {
                    int value = row[x * 2] | (row[x * 2 + 1] << 8);
                    r = g = b = photo == 0 ? 255 - Math.Min(value, 255) : Math.Min(value, 255);
                }
                else if (photo == 3)
                {
                    int index = row[x];
                    if (palette is null || index >= palette[0].Length || index >= palette[1].Length || index >= palette[2].Length)
                        throw new InvalidDataException("TIFF palette index");
                    r = palette[0][index] >> 8;
                    g = palette[1][index] >> 8;
                    b = palette[2][index] >> 8;
                }
                else if (samples == 1)
                {
                    r = g = b = photo == 0 ? 255 - row[x] : row[x];
                }
                else
                {
                    int at = x * samples;
                    r = row[at]; g = row[at + 1]; b = row[at + 2];
                    if (samples == 4) a = row[at + 3];
                }
                int offset = (y * rawWidth + x) * 4;
                rgba[offset] = (byte)r; rgba[offset + 1] = (byte)g;
                rgba[offset + 2] = (byte)b; rgba[offset + 3] = (byte)a;
            }
        }
        RgbaImage display = ExifOrientation.Apply(new RgbaImage(rawWidth, rawHeight, rgba), orientation);
        int width = display.Width, height = display.Height;
        // Pillow's TIFF loader exposes the already oriented size before image_page_info reads it.
        int storedWidth = width, storedHeight = height;
        double xDpi = Dpi(tiff, TiffTag.XRESOLUTION);
        double yDpi = Dpi(tiff, TiffTag.YRESOLUTION);
        int unit = Field(tiff, TiffTag.RESOLUTIONUNIT, 2);
        if (unit == 3) { xDpi = Math.Round(xDpi * 2.54); yDpi = Math.Round(yDpi * 2.54); }
        if (unit == 1) { xDpi = 96; yDpi = 96; }
        xDpi = xDpi is >= 16 and <= 10000 ? xDpi : 96;
        yDpi = yDpi is >= 16 and <= 10000 ? yDpi : 96;
        double pageWidth = storedWidth * 72.0 / xDpi;
        double pageHeight = storedHeight * 72.0 / yDpi;
        if (orientation >= 5) (pageWidth, pageHeight) = (pageHeight, pageWidth);

        bool hasAlpha = false;
        for (int i = 3; i < display.Data.Length; i += 4)
            if (display.Data[i] < 255) { hasAlpha = true; break; }
        int channels = hasAlpha ? 4 : 3;
        byte[] pixels = new byte[checked(width * height * channels)];
        byte[] rgb = new byte[checked(width * height * 3)];
        for (int p = 0; p < width * height; p++)
        {
            int src = p * 4, dst = p * channels;
            pixels[dst] = display.Data[src + 2];
            pixels[dst + 1] = display.Data[src + 1];
            pixels[dst + 2] = display.Data[src];
            if (hasAlpha) pixels[dst + 3] = display.Data[src + 3];
            rgb[p * 3] = display.Data[src];
            rgb[p * 3 + 1] = display.Data[src + 1];
            rgb[p * 3 + 2] = display.Data[src + 2];
        }
        return new PillowTiffImage(hasAlpha ? "bgra" : "bgr", pixels, rgb, width, height,
            orientation, storedWidth, storedHeight, pageWidth, pageHeight, false);
    }

    private static int Field(LibTiff tiff, TiffTag tag, int fallback) => tiff.GetField(tag)?[0].ToInt() ?? fallback;

    private static double Dpi(LibTiff tiff, TiffTag tag)
    {
        FieldValue[]? value = tiff.GetField(tag);
        if (value is null) return 96;
        double dpi = Math.Round(value[0].ToDouble(), MidpointRounding.ToEven);
        return double.IsFinite(dpi) ? dpi : 96;
    }
}
