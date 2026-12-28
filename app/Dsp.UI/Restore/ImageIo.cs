using System.Buffers.Binary;
using System.IO.Compression;
using DuplexScanPDF.Imaging;
using SkiaSharp;

namespace DuplexScanPDF.Shell.UI.Restore;

/// <summary>A picture the restore mode cannot read; <see cref="Code"/> is a fixed code shown to the user.</summary>
public sealed class ImageReadException(string code, string detail = "") : Exception(code + (detail.Length > 0 ? ": " + detail : ""))
{
    public string Code { get; } = code;
}

/// <summary>S4_8A_RESTORE_SPEC 5/6: JPEG, PNG and (since 2026-11-16) WebP in, JPEG and PNG out, through the SkiaSharp
/// that ships with Avalonia (no other image library). The format is read from the file's content, not its name
/// (pictures saved from the web are often WebP named .png). Limits: 200 MB per file and 100 million pixels, checked
/// from the header before any pixel is decoded; a damaged or cut-off file is refused rather than shown half grey.
/// EXIF orientation is applied (JPEG by our own reader, WebP by SkiaSharp's).</summary>
public static class ImageIo
{
    public const long MaxFileBytes = 200L * 1024 * 1024;

    public static RgbaImage Decode(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new ImageReadException("SOURCE_NOT_FOUND", info.Name);
        if (info.Length > MaxFileBytes) throw new ImageReadException("IMAGE_FILE_TOO_LARGE", info.Name);
        byte[] bytes;
        using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (f.Length > MaxFileBytes) throw new ImageReadException("IMAGE_FILE_TOO_LARGE", info.Name);
            bytes = new byte[f.Length];
            f.ReadExactly(bytes);
        }
        return Decode(bytes);
    }

    public static RgbaImage Decode(byte[] bytes)
    {
        if (bytes.Length > MaxFileBytes) throw new ImageReadException("IMAGE_FILE_TOO_LARGE");
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data) ?? throw new ImageReadException("IMAGE_CORRUPT");
        if (codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png or SKEncodedImageFormat.Webp))
            throw new ImageReadException("FORMAT_UNSUPPORTED", codec.EncodedFormat.ToString());
        int w = codec.Info.Width, h = codec.Info.Height;
        if (w <= 0 || h <= 0) throw new ImageReadException("IMAGE_CORRUPT");
        if ((long)w * h > RgbaImage.MaxPixels) throw new ImageTooLargeException(w, h);
        var img = new RgbaImage(w, h);
        var target = new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        unsafe
        {
            fixed (byte* p = img.Data)
            {
                var result = codec.GetPixels(target, (IntPtr)p);
                if (result != SKCodecResult.Success) throw new ImageReadException("IMAGE_CORRUPT", result.ToString());
            }
        }
        if (codec.EncodedFormat == SKEncodedImageFormat.Jpeg)
        {
            int o = ExifOrientation.Read(bytes);
            if (o is >= 2 and <= 8) img = ExifOrientation.Apply(img, o);
        }
        else if (codec.EncodedFormat == SKEncodedImageFormat.Webp && (int)codec.EncodedOrigin is >= 2 and <= 8 and var wo)
            img = ExifOrientation.Apply(img, wo);
        return img;
    }

    public static void EncodePng(RgbaImage img, Stream output) => Encode(img, output, SKEncodedImageFormat.Png, 100);

    public static void EncodeJpeg(RgbaImage img, Stream output, int quality = 90) => Encode(img, output, SKEncodedImageFormat.Jpeg, quality);

    public static byte[] EncodeJpeg(RgbaImage img, int quality = 90)
    {
        using var ms = new MemoryStream();
        EncodeJpeg(img, ms, quality);
        return ms.ToArray();
    }

    private static void Encode(RgbaImage img, Stream output, SKEncodedImageFormat format, int quality)
    {
        var info = new SKImageInfo(img.Width, img.Height, SKColorType.Rgba8888,
            format == SKEncodedImageFormat.Jpeg ? SKAlphaType.Opaque : SKAlphaType.Unpremul);
        unsafe
        {
            fixed (byte* p = img.Data)
            {
                using var pixmap = new SKPixmap(info, (IntPtr)p, img.Width * 4);
                using var encoded = pixmap.Encode(format, quality) ?? throw new IOException("IMAGE_ENCODE_FAILED");
                encoded.SaveTo(output);
            }
        }
    }
    internal static void Encode(RestoreComposite image, Stream output, ExportFormat format, int width, int height,
        RestoreRetouchBudget budget, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (format == ExportFormat.Png)
        {
            // The deflater consumes one scanline and emits bounded IDAT chunks.
            using var work = budget.Reserve(4L * width + 1024 * 1024);
            WritePng(image, output, image.Width, image.Height, whiteBackground: false, cancel);
            return;
        }

        using var codecWork = budget.Reserve(32L * width + 1024 * 1024);
        bool compose = image.IsPatched || width != image.Width || height != image.Height;
        using var pixels = compose ? budget.Reserve(4L * width * height) : null;
        byte[] data = compose ? new byte[checked(width * height * 4)] : image.Image.Data;
        if (compose)
        {
            for (int y = 0; y < height; y++)
            {
                cancel.ThrowIfCancellationRequested();
                var row = data.AsSpan(y * width * 4, width * 4);
                if (width == image.Width && height == image.Height) image.CopyRow(y, 0, row);
                else image.CopyScaledRow(y, width, height, row);
            }
        }
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var sink = new EncoderSink(output, cancel);
        unsafe
        {
            fixed (byte* p = data)
            {
                using var pixmap = new SKPixmap(info, (IntPtr)p, width * 4);
                bool written = pixmap.Encode(sink, SKEncodedImageFormat.Jpeg, 90);
                sink.Finish(written);
            }
        }
    }

    // Skia's write callback crosses a native boundary. Report managed stream errors once control returns.
    private sealed class EncoderSink(Stream output, CancellationToken cancel) : SKAbstractManagedWStream
    {
        private Exception? _failure;
        private long _length;
        protected override bool OnWrite(IntPtr buffer, IntPtr size)
        {
            if (_failure is not null) return false;
            try
            {
                cancel.ThrowIfCancellationRequested();
                unsafe { output.Write(new ReadOnlySpan<byte>((void*)buffer, checked((int)size))); }
                _length += (long)size;
                return true;
            }
            catch (Exception ex) { _failure = ex; return false; }
        }
        protected override void OnFlush() { }
        protected override IntPtr OnBytesWritten() => (IntPtr)_length;

        public void Finish(bool written)
        {
            if (_failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(_failure);
            if (!written) throw new IOException("IMAGE_ENCODE_FAILED");
        }
    }

    internal static void EncodeOcrPng(RestoreComposite image, Stream output, int maxSide, CancellationToken cancel)
    {
        var (width, height) = RestoreComposite.ScaledSize(image.Width, image.Height, maxSide);
        // The smaller retry uses stored deflate blocks so high-entropy pages have a predictable encoded size.
        var compression = maxSide == RestoreViewModel.OcrRetrySide ? CompressionLevel.NoCompression : CompressionLevel.Fastest;
        WritePng(image, output, width, height, whiteBackground: true, cancel, compression);
    }

    private static void WritePng(RestoreComposite image, Stream output, int width, int height, bool whiteBackground,
        CancellationToken cancel, CompressionLevel compression = CompressionLevel.Fastest)
    {
        var rgba = whiteBackground ? new byte[checked(width * 4)] : null;
        WritePngRows(output, width, height, whiteBackground ? 3 : 4, cancel, (y, row) =>
        {
            if (rgba is null) image.CopyRow(y, 0, row.AsSpan(1));
            else
            {
                image.CopyScaledRow(y, width, height, rgba);
                for (int x = 0; x < width; x++)
                {
                    int src = x * 4, dst = 1 + x * 3;
                    int alpha = rgba[src + 3];
                    for (int c = 0; c < 3; c++)
                        row[dst + c] = (byte)((rgba[src + c] * alpha + 255 * (255 - alpha) + 127) / 255);
                }
            }
        }, compression);
    }

    internal static void WriteRgbPng(Stream output, int width, int height, CancellationToken cancel,
        Action<int, byte[]> copyRow, CompressionLevel compression) =>
        WritePngRows(output, width, height, 3, cancel, copyRow, compression);

    internal static void WriteBgPng(RgbaImage source, BackgroundMask? mask, Stream output, CancellationToken cancel) =>
        WritePngRows(output, source.Width, source.Height, 4, cancel, (y, row) =>
        {
            if (mask is null) source.Data.AsSpan(y * source.Width * 4, source.Width * 4).CopyTo(row.AsSpan(1));
            else mask.ComposeRow(source, y, row.AsSpan(1));
        }, CompressionLevel.Fastest);

    internal static BackgroundMask ReadBgMask(string path, int width, int height)
    {
        using var file = File.OpenRead(path);
        Span<byte> header = stackalloc byte[26];
        file.ReadExactly(header);
        if (file.Length > MaxFileBytes || !header[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            !header[12..16].SequenceEqual("IHDR"u8) || BinaryPrimitives.ReadInt32BigEndian(header[16..]) != width ||
            BinaryPrimitives.ReadInt32BigEndian(header[20..]) != height || header[24] != 8 || header[25] != 0)
            throw new ImageReadException("BG_MASK_INVALID");
        // Keep the checked file open while Skia reads it.
        using var stream = new SKFileStream(path);
        using var codec = SKCodec.Create(stream) ?? throw new ImageReadException("BG_MASK_INVALID");
        var alpha = new byte[checked(width * height)];
        var info = new SKImageInfo(width, height, SKColorType.Gray8, SKAlphaType.Opaque);
        unsafe
        {
            fixed (byte* p = alpha)
                if (codec.GetPixels(info, (IntPtr)p) != SKCodecResult.Success) throw new ImageReadException("BG_MASK_INVALID");
        }
        return new BackgroundMask(width, height, alpha);
    }

    private static void WritePngRows(Stream output, int width, int height, int channels, CancellationToken cancel,
        Action<int, byte[]> copyRow, CompressionLevel compression)
    {
        output.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        Span<byte> header = stackalloc byte[13];
        header.Clear();
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 8;
        header[9] = channels == 3 ? (byte)2 : (byte)6; // RGB or RGBA
        Chunk(output, "IHDR"u8, header);
        using var chunks = new PngChunks(output);
        using (var zip = new ZLibStream(chunks, compression, leaveOpen: true))
        {
            var row = new byte[checked(1 + width * channels)];
            for (int y = 0; y < height; y++)
            {
                cancel.ThrowIfCancellationRequested();
                copyRow(y, row);
                // The Sub filter keeps flat paper and gradients inexpensive to encode.
                row[0] = 1;
                for (int i = row.Length - 1; i > channels; i--)
                    row[i] = unchecked((byte)(row[i] - row[i - channels]));
                zip.Write(row);
            }
        }
        chunks.Flush();
        Chunk(output, "IEND"u8, []);
    }

    private static void Chunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        stream.Write(number);
        stream.Write(type);
        stream.Write(data);
        uint crc = Crc(type, uint.MaxValue);
        crc = Crc(data, crc);
        BinaryPrimitives.WriteUInt32BigEndian(number, ~crc);
        stream.Write(number);
    }

    private static uint Crc(ReadOnlySpan<byte> data, uint crc)
    {
        foreach (byte value in data) crc = CrcTable[(byte)(crc ^ value)] ^ (crc >> 8);
        return crc;
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(i =>
    {
        uint crc = (uint)i;
        for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xedb88320u : 0u);
        return crc;
    }).ToArray();

    private sealed class PngChunks(Stream output) : Stream
    {
        private readonly byte[] _buffer = new byte[64 * 1024];
        private int _used;

        public override void Write(ReadOnlySpan<byte> bytes)
        {
            while (!bytes.IsEmpty)
            {
                int count = Math.Min(bytes.Length, _buffer.Length - _used);
                bytes[..count].CopyTo(_buffer.AsSpan(_used));
                _used += count;
                if (_used == _buffer.Length) Flush();
                bytes = bytes[count..];
            }
        }
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Flush()
        {
            if (_used == 0) return;
            Chunk(output, "IDAT"u8, _buffer.AsSpan(0, _used));
            _used = 0;
        }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
