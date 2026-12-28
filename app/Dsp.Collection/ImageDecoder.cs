using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging;
using SkiaSharp;

namespace DuplexScanPDF.Collection;

public sealed record DecodedImage(string Kind, byte[] Pixels, int Width, int Height);

internal static class ImageDecoder
{
    public static DecodedImage Decode(string path, AlgoOps? algo)
    {
        string fileName = Path.GetFileName(path);
        string ext = Path.GetExtension(path).ToLowerInvariant();

        var fileInfo = new FileInfo(path);
        if (!fileInfo.Exists || fileInfo.Length > ImageFactsReader.MaxFileBytes)
        {
            throw new CollectionException("IMAGE_DATA_INVALID", fileName);
        }
        byte[] head = new byte[16];
        int headLength;
        using (var probe = File.OpenRead(path)) headLength = probe.Read(head, 0, head.Length);
        string? kind = Sniff(head.AsSpan(0, headLength));

        if (kind == "tiff" || (kind is null && ext is ".tif" or ".tiff"))
        {
            if (algo is null)
            {
                throw new CollectionException("FORMAT_UNSUPPORTED", fileName);
            }

            var loaded = algo.ImageLoad(path);
            return new DecodedImage(loaded.Kind, loaded.Pixels, loaded.Width, loaded.Height);
        }

        using var stream = File.OpenRead(path);
        using var codec = SKCodec.Create(stream);
        if (codec is null)
        {
            throw new CollectionException("IMAGE_DATA_INVALID", fileName);
        }

        int rawW = codec.Info.Width;
        int rawH = codec.Info.Height;
        if (rawW <= 0 || rawH <= 0)
        {
            throw new CollectionException("IMAGE_DATA_INVALID", fileName);
        }
        // Before any pixel buffer is made. The engine refuses a picture page above 20 M pixels (IMAGE_PIXEL_LIMIT);
        // refusing here with the same code avoids decoding hundreds of megabytes first.
        if ((long)rawW * rawH > MaxPixels)
        {
            throw new CollectionException("IMAGE_PIXEL_LIMIT", fileName);
        }

        var imageInfo = new SKImageInfo(rawW, rawH, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(imageInfo);
        var result = codec.GetPixels(imageInfo, bitmap.GetPixels());
        if (result is not SKCodecResult.Success)     // a cut-off file (IncompleteInput) is refused, as Pillow does
        {
            throw new CollectionException("IMAGE_DATA_INVALID", fileName);
        }

        int orientation = 1;
        if (kind == "jpeg" || (kind is null && ext is ".jpg" or ".jpeg" or ".jfif"))
        {
            orientation = ExifOrientation.Read(File.ReadAllBytes(path));
        }

        int totalPixels = rawW * rawH;
        byte[] rawPixels = new byte[totalPixels * 4];
        Marshal.Copy(bitmap.GetPixels(), rawPixels, 0, rawPixels.Length);

        // Check for any transparency
        bool hasAlpha = false;
        for (int i = 0; i < totalPixels; i++)
        {
            if (rawPixels[i * 4 + 3] < 255)
            {
                hasAlpha = true;
                break;
            }
        }

        int ow = orientation >= 5 ? rawH : rawW;
        int oh = orientation >= 5 ? rawW : rawH;

        if (hasAlpha)
        {
            byte[] outBgRa = new byte[ow * oh * 4];
            if (orientation is >= 2 and <= 8)
            {
                for (int y = 0; y < oh; y++)
                for (int x = 0; x < ow; x++)
                {
                    var (sx, sy) = MapCoord(x, y, rawW, rawH, orientation);
                    Buffer.BlockCopy(rawPixels, (sy * rawW + sx) * 4, outBgRa, (y * ow + x) * 4, 4);
                }
            }
            else
            {
                Buffer.BlockCopy(rawPixels, 0, outBgRa, 0, rawPixels.Length);
            }
            return new DecodedImage("bgra", outBgRa, ow, oh);
        }
        else
        {
            byte[] outBgr = new byte[ow * oh * 3];
            if (orientation is >= 2 and <= 8)
            {
                for (int y = 0; y < oh; y++)
                for (int x = 0; x < ow; x++)
                {
                    var (sx, sy) = MapCoord(x, y, rawW, rawH, orientation);
                    int srcIdx = (sy * rawW + sx) * 4;
                    int dstIdx = (y * ow + x) * 3;
                    outBgr[dstIdx] = rawPixels[srcIdx];         // B
                    outBgr[dstIdx + 1] = rawPixels[srcIdx + 1]; // G
                    outBgr[dstIdx + 2] = rawPixels[srcIdx + 2]; // R
                }
            }
            else
            {
                for (int i = 0; i < totalPixels; i++)
                {
                    int srcIdx = i * 4;
                    int dstIdx = i * 3;
                    outBgr[dstIdx] = rawPixels[srcIdx];         // B
                    outBgr[dstIdx + 1] = rawPixels[srcIdx + 1]; // G
                    outBgr[dstIdx + 2] = rawPixels[srcIdx + 2]; // R
                }
            }
            return new DecodedImage("bgr", outBgr, ow, oh);
        }
    }

    internal const long MaxPixels = 20_000_000;

    /// <summary>The picture format by the file's first bytes: jpeg, png, bmp, gif, webp, tiff, or null.</summary>
    internal static string? Sniff(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "jpeg";
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A) return "png";
        if (b.Length >= 6 && b[0] == (byte)'G' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'8' && (b[4] == (byte)'7' || b[4] == (byte)'9') && b[5] == (byte)'a') return "gif";
        if (b.Length >= 12 && b[0] == (byte)'R' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'F'
            && b[8] == (byte)'W' && b[9] == (byte)'E' && b[10] == (byte)'B' && b[11] == (byte)'P') return "webp";
        if (b.Length >= 4 && ((b[0] == (byte)'I' && b[1] == (byte)'I' && b[2] == 42 && b[3] == 0) || (b[0] == (byte)'M' && b[1] == (byte)'M' && b[2] == 0 && b[3] == 42))) return "tiff";
        if (b.Length >= 2 && b[0] == (byte)'B' && b[1] == (byte)'M') return "bmp";
        return null;
    }

    private static (int X, int Y) MapCoord(int x, int y, int w, int h, int orientation) => orientation switch
    {
        2 => (w - 1 - x, y),
        3 => (w - 1 - x, h - 1 - y),
        4 => (x, h - 1 - y),
        5 => (y, x),
        6 => (y, h - 1 - x),
        7 => (w - 1 - y, h - 1 - x),
        8 => (w - 1 - y, x),
        _ => (x, y),
    };

    /// <summary>Encodes RGB bytes (3 bytes per pixel) into a standard ColorType 2 RGB PNG without alpha.</summary>
    public static byte[] EncodeRgbPng(byte[] rgb, int width, int height)
    {
        using var ms = new MemoryStream();
        // not a u8 literal: that would encode \x89 as two UTF-8 bytes
        ms.Write((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        byte[] ihdrData = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdrData.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdrData.AsSpan(4, 4), height);
        ihdrData[8] = 8; // bit depth
        ihdrData[9] = 2; // color type: RGB
        ihdrData[10] = 0; // compression
        ihdrData[11] = 0; // filter
        ihdrData[12] = 0; // interlace
        WriteChunk(ms, "IHDR"u8, ihdrData);

        using (var compressedMs = new MemoryStream())
        {
            using (var zlib = new ZLibStream(compressedMs, CompressionLevel.Fastest, leaveOpen: true))
            {
                int rowBytes = width * 3;
                byte[] filterByte = [0];
                for (int y = 0; y < height; y++)
                {
                    zlib.Write(filterByte);
                    zlib.Write(rgb, y * rowBytes, rowBytes);
                }
            }
            WriteChunk(ms, "IDAT"u8, compressedMs.ToArray());
        }

        WriteChunk(ms, "IEND"u8, []);
        return ms.ToArray();
    }

    // PNG CRC-32 (no System.IO.Hashing: that is a NuGet package, and S4.1 adds none)
    private static readonly uint[] CrcTable = MakeCrcTable();

    private static uint[] MakeCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    private static uint Crc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        byte[] lenBytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lenBytes, data.Length);
        stream.Write(lenBytes);
        stream.Write(type);
        stream.Write(data);

        uint crcVal = Crc(Crc(0xFFFFFFFFu, type), data) ^ 0xFFFFFFFFu;
        byte[] crcBytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crcVal);
        stream.Write(crcBytes);
    }
}
