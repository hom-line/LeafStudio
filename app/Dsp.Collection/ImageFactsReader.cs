using System.Buffers.Binary;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging;
using SkiaSharp;

namespace DuplexScanPDF.Collection;

public static partial class ImageFactsReader
{
    private const double DefaultDpi = 96.0;

    public static ImageFacts Read(string path, AlgoOps? algo = null)
    {
        string fileName = Path.GetFileName(path);
        string ext = Path.GetExtension(path).ToLowerInvariant();

        if (ext is ".tif" or ".tiff")
        {
            if (algo is null)
            {
                throw new CollectionException("FORMAT_UNSUPPORTED", fileName);
            }

            var loaded = algo.ImageLoad(path);
            return new ImageFacts(
                Orientation: loaded.Orientation,
                PixelWidth: loaded.StoredWidth,
                PixelHeight: loaded.StoredHeight,
                WidthPt: loaded.PageWidth,
                HeightPt: loaded.PageHeight,
                JpegAsIs: loaded.Jpeg);
        }

        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new CollectionException("FORMAT_UNSUPPORTED", fileName);
        }
        if (info.Length > MaxFileBytes)
        {
            throw new CollectionException("IMAGE_DATA_INVALID", fileName);
        }

        byte[] bytes = File.ReadAllBytes(path);
        // The format is what the file contains (as Pillow's Image.open), not what its name says: a JPEG saved as
        // ".png" is a JPEG. The extension only decides when the content is not recognised.
        string kind = ImageDecoder.Sniff(bytes) ?? ext switch
        {
            ".jpg" or ".jpeg" or ".jfif" => "jpeg",
            ".png" => "png",
            ".bmp" => "bmp",
            ".gif" => "gif",
            ".webp" => "webp",
            _ => "",
        };
        try
        {
            ImageFacts facts = kind switch
            {
                "tiff" => ReadTiff(path, fileName, algo),
                "jpeg" => ReadJpeg(bytes, fileName),
                "png" => ReadPng(bytes, fileName),
                "bmp" => ReadBmp(bytes, fileName),
                "gif" => ReadGif(bytes, fileName),
                "webp" => ReadWebp(path, fileName),
                _ => throw new CollectionException("FORMAT_UNSUPPORTED", fileName),
            };
            if (facts.PixelWidth < 1 || facts.PixelHeight < 1 || facts.PixelWidth > MaxSide || facts.PixelHeight > MaxSide
                || !(facts.WidthPt > 0) || !(facts.HeightPt > 0))
            {
                throw new CollectionException("IMAGE_DATA_INVALID", fileName);
            }
            return facts;
        }
        // a damaged or hostile header: offsets past the end, sizes that overflow
        catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentOutOfRangeException or OverflowException or ArgumentException)
        {
            throw new CollectionException("IMAGE_DATA_INVALID", fileName);
        }
    }

    /// <summary>Largest file read into memory for its header, and the largest side a picture may claim.</summary>
    internal const long MaxFileBytes = 512L * 1024 * 1024;
    internal const int MaxSide = 1 << 20;

    private static ImageFacts ReadTiff(string path, string fileName, AlgoOps? algo)
    {
        if (algo is null)
        {
            throw new CollectionException("FORMAT_UNSUPPORTED", fileName);
        }
        var loaded = algo.ImageLoad(path);
        return new ImageFacts(loaded.Orientation, loaded.StoredWidth, loaded.StoredHeight, loaded.PageWidth, loaded.PageHeight, loaded.Jpeg);
    }

    private static double CleanDpi(double? raw)
    {
        if (!raw.HasValue) return DefaultDpi;
        double rounded = Math.Round(raw.Value, MidpointRounding.ToEven);
        return rounded is >= 16.0 and <= 10000.0 ? rounded : DefaultDpi;
    }

    private static ImageFacts ReadJpeg(ReadOnlySpan<byte> f, string fileName)
    {
        if (f.Length < 4 || f[0] != 0xFF || f[1] != 0xD8)
        {
            throw new CollectionException("IMAGE_DATA_INVALID", fileName);
        }

        int orientation = ExifOrientation.Read(f);
        double? jfifDpiX = null, jfifDpiY = null;
        double? exifDpiX = null, exifDpiY = null;
        int pixelW = 0, pixelH = 0;
        int components = 0;

        int p = 2;
        while (p + 4 <= f.Length)
        {
            if (f[p] != 0xFF)
            {
                p++;
                continue;
            }

            byte marker = f[p + 1];
            if (marker is 0xD8 or 0xD9 or 0x00 || (marker >= 0xD0 && marker <= 0xD7))
            {
                p += 2;
                continue;
            }

            int len = (f[p + 2] << 8) | f[p + 3];
            if (len < 2 || p + 2 + len > f.Length) break;

            int payload = p + 4;
            int payloadLen = len - 2;

            // APP0 JFIF
            if (marker == 0xE0 && payloadLen >= 12 && f.Slice(payload, 5).SequenceEqual("JFIF\0"u8))
            {
                byte units = f[payload + 7];
                int xDensity = (f[payload + 8] << 8) | f[payload + 9];
                int yDensity = (f[payload + 10] << 8) | f[payload + 11];

                if (units is 1 or 2 && xDensity > 0 && yDensity > 0)
                {
                    double factor = units == 2 ? 2.54 : 1.0;
                    jfifDpiX = xDensity * factor;
                    jfifDpiY = yDensity * factor;
                }
            }
            // APP1 EXIF
            else if (marker == 0xE1 && payloadLen >= 14 && f.Slice(payload, 6).SequenceEqual("Exif\0\0"u8))
            {
                ReadExifResolution(f.Slice(payload + 6, payloadLen - 6), out exifDpiX, out exifDpiY);
            }
            // SOF0 - SOF15 (excluding DHT 0xC4, JPG 0xC8, DAC 0xCC)
            else if (marker is >= 0xC0 and <= 0xCF && marker is not 0xC4 and not 0xC8 and not 0xCC)
            {
                if (payloadLen >= 6)
                {
                    pixelH = (f[payload + 1] << 8) | f[payload + 2];
                    pixelW = (f[payload + 3] << 8) | f[payload + 4];
                    components = f[payload + 5];
                }
            }

            p += 2 + len;
        }

        if (pixelW <= 0 || pixelH <= 0)
        {
            throw new CollectionException("IMAGE_DATA_INVALID", fileName);
        }

        double dpiX, dpiY;
        if (jfifDpiX.HasValue && jfifDpiY.HasValue)
        {
            dpiX = CleanDpi(jfifDpiX.Value);
            dpiY = CleanDpi(jfifDpiY.Value);
        }
        else if (exifDpiX.HasValue && exifDpiY.HasValue)
        {
            dpiX = CleanDpi(exifDpiX.Value);
            dpiY = CleanDpi(exifDpiY.Value);
        }
        else
        {
            dpiX = DefaultDpi;
            dpiY = DefaultDpi;
        }

        bool jpegAsIs = components is 1 or 3;
        double pw = pixelW * 72.0 / dpiX;
        double ph = pixelH * 72.0 / dpiY;

        if (orientation >= 5)
        {
            (pw, ph) = (ph, pw);
        }

        return new ImageFacts(orientation, pixelW, pixelH, pw, ph, jpegAsIs);
    }

    private static void ReadExifResolution(ReadOnlySpan<byte> t, out double? dpiX, out double? dpiY)
    {
        dpiX = null;
        dpiY = null;
        if (t.Length < 8) return;

        bool le = t[0] == (byte)'I' && t[1] == (byte)'I';
        if (!le && !(t[0] == (byte)'M' && t[1] == (byte)'M')) return;

        byte[] b = t.ToArray();   // local functions cannot capture a span
        ushort U16(int o) => le ? (ushort)(b[o] | (b[o + 1] << 8)) : (ushort)((b[o] << 8) | b[o + 1]);
        uint U32(int o) => le ? (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24))
                              : (uint)((b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3]);

        if (U16(2) != 42) return;
        uint ifd = U32(4);
        if (ifd < 8 || (long)ifd + 2 > t.Length) return;

        int numEntries = U16((int)ifd);
        double? xRes = null, yRes = null;
        int unit = 2; // default inch

        for (int i = 0; i < numEntries; i++)
        {
            long entry = (long)ifd + 2 + 12L * i;
            if (entry + 12 > t.Length) break;
            int entryOffset = (int)entry;

            ushort tag = U16(entryOffset);
            ushort type = U16(entryOffset + 2);
            uint count = U32(entryOffset + 4);

            if (tag == 0x011A && type == 5 && count >= 1) // XResolution
            {
                uint valOffset = U32(entryOffset + 8);
                if ((long)valOffset + 8 <= t.Length)
                {
                    uint num = U32((int)valOffset);
                    uint den = U32((int)valOffset + 4);
                    if (den > 0) xRes = (double)num / den;
                }
            }
            else if (tag == 0x011B && type == 5 && count >= 1) // YResolution
            {
                uint valOffset = U32(entryOffset + 8);
                if ((long)valOffset + 8 <= t.Length)
                {
                    uint num = U32((int)valOffset);
                    uint den = U32((int)valOffset + 4);
                    if (den > 0) yRes = (double)num / den;
                }
            }
            else if (tag == 0x0128 && type == 3) // ResolutionUnit
            {
                unit = U16(entryOffset + 8);
            }
        }

        if (xRes.HasValue && yRes.HasValue)
        {
            double factor = unit == 3 ? 2.54 : 1.0;
            dpiX = xRes.Value * factor;
            dpiY = yRes.Value * factor;
        }
    }

    private static ImageFacts ReadPng(ReadOnlySpan<byte> f, string fileName)
    {
        if (f.Length < 24 || !f.Slice(0, 8).SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            throw new CollectionException("IMAGE_DATA_INVALID", fileName);
        }

        int w = BinaryPrimitives.ReadInt32BigEndian(f.Slice(16, 4));
        int h = BinaryPrimitives.ReadInt32BigEndian(f.Slice(20, 4));

        double? dpiX = null, dpiY = null;
        int p = 8;
        while (p + 8 <= f.Length)
        {
            int len = BinaryPrimitives.ReadInt32BigEndian(f.Slice(p, 4));
            if (len < 0 || p + 8 + len + 4 > f.Length) break;

            if (f.Slice(p + 4, 4).SequenceEqual("pHYs"u8) && len >= 9)
            {
                uint xPels = BinaryPrimitives.ReadUInt32BigEndian(f.Slice(p + 8, 4));
                uint yPels = BinaryPrimitives.ReadUInt32BigEndian(f.Slice(p + 12, 4));
                byte unit = f[p + 16];

                if (unit == 1) // metre
                {
                    dpiX = xPels * 0.0254;
                    dpiY = yPels * 0.0254;
                }
            }

            p += 8 + len + 4;
        }

        double dx = CleanDpi(dpiX);
        double dy = CleanDpi(dpiY);
        double pw = w * 72.0 / dx;
        double ph = h * 72.0 / dy;

        return new ImageFacts(1, w, h, pw, ph, false);
    }

    private static ImageFacts ReadBmp(ReadOnlySpan<byte> f, string fileName)
    {
        if (f.Length < 26 || f[0] != (byte)'B' || f[1] != (byte)'M')
        {
            throw new CollectionException("IMAGE_DATA_INVALID", fileName);
        }

        int headerSize = BinaryPrimitives.ReadInt32LittleEndian(f.Slice(14, 4));
        int w = BinaryPrimitives.ReadInt32LittleEndian(f.Slice(18, 4));
        long tall = Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(f.Slice(22, 4)));   // negative = top-down rows
        if (tall > MaxSide) throw new CollectionException("IMAGE_DATA_INVALID", fileName);
        int h = (int)tall;

        double? dpiX = null, dpiY = null;
        if (headerSize >= 40 && f.Length >= 46)
        {
            int xPels = BinaryPrimitives.ReadInt32LittleEndian(f.Slice(38, 4));
            int yPels = BinaryPrimitives.ReadInt32LittleEndian(f.Slice(42, 4));
            if (xPels > 0) dpiX = xPels * 0.0254;
            if (yPels > 0) dpiY = yPels * 0.0254;
        }

        double dx = CleanDpi(dpiX);
        double dy = CleanDpi(dpiY);
        double pw = w * 72.0 / dx;
        double ph = h * 72.0 / dy;

        return new ImageFacts(1, w, h, pw, ph, false);
    }

    private static ImageFacts ReadGif(ReadOnlySpan<byte> f, string fileName)
    {
        if (f.Length < 10 || (!f.Slice(0, 6).SequenceEqual("GIF87a"u8) && !f.Slice(0, 6).SequenceEqual("GIF89a"u8)))
        {
            throw new CollectionException("IMAGE_DATA_INVALID", fileName);
        }

        int w = BinaryPrimitives.ReadUInt16LittleEndian(f.Slice(6, 2));
        int h = BinaryPrimitives.ReadUInt16LittleEndian(f.Slice(8, 2));

        double pw = w * 72.0 / DefaultDpi;
        double ph = h * 72.0 / DefaultDpi;

        return new ImageFacts(1, w, h, pw, ph, false);
    }

    private static ImageFacts ReadWebp(string path, string fileName)
    {
        using var stream = File.OpenRead(path);
        using var codec = SKCodec.Create(stream);
        if (codec is null)
        {
            throw new CollectionException("IMAGE_DATA_INVALID", fileName);
        }

        int w = codec.Info.Width;
        int h = codec.Info.Height;
        double pw = w * 72.0 / DefaultDpi;
        double ph = h * 72.0 / DefaultDpi;

        return new ImageFacts(1, w, h, pw, ph, false);
    }
}
