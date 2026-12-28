using System.Buffers.Binary;
using System.IO.Compression;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Shell.UI.Restore;
using SkiaSharp;

namespace DuplexScanPDF.Shell.UI.Workspace;

internal sealed class OcrImageLimitException : IOException;

internal sealed class OcrImageBudget
{
    internal const long WorkLimit = 48L * 1024 * 1024;
    internal const int PngLimit = 16 * 1024 * 1024;
    internal long PeakWorkBytes { get; private set; }
    internal int PeakPngBytes { get; private set; }

    internal void Record(long workBytes, int pngBytes = 0)
    {
        if (workBytes > WorkLimit || pngBytes > PngLimit) throw new OcrImageLimitException();
        PeakWorkBytes = Math.Max(PeakWorkBytes, workBytes);
        PeakPngBytes = Math.Max(PeakPngBytes, pngBytes);
    }
}

/// <summary>One decoded OCR source. Resampling and compositing are done a row at a time.</summary>
internal sealed partial class OcrPageImage : IDisposable
{
    private readonly SKBitmap? _bitmap;
    private readonly byte[]? _bytes;
    private readonly int _sourceWidth, _sourceHeight, _stride, _channels;
    private readonly int _orientation, _rotation;
    private readonly bool _mirrorH, _mirrorV, _white, _straightAlpha;
    private readonly double _scaleX, _scaleY;
    private readonly int _orientedWidth, _orientedHeight;
    private readonly CubicRows? _cubic;

    // PNG chunk/row buffers, compression workspace and the file stream used for staging.
    internal const int RowWorkspace = 1024 * 1024;

    public int Width { get; }
    public int Height { get; }
    public int PngCapacity { get; }
    public OcrImageBudget Budget { get; }

    internal OcrPageImage(OcrImageBudget budget, PageItem page, int width, int height, int maxSide, int orientation, int stride, int channels,
        SKBitmap? bitmap, byte[]? bytes, bool white, bool straightAlpha)
    {
        Budget = budget;
        _bitmap = bitmap;
        _bytes = bytes;
        _sourceWidth = width;
        _sourceHeight = height;
        _stride = stride;
        _channels = channels;
        _orientation = orientation;
        _rotation = (page.PageRotation % 360 + 360) % 360;
        _mirrorH = page.MirrorH;
        _mirrorV = page.MirrorV;
        _white = white;
        _straightAlpha = straightAlpha;
        bool swap = orientation is >= 5 and <= 8;
        _orientedWidth = swap ? height : width;
        _orientedHeight = swap ? width : height;
        double scale = Math.Min(1, maxSide / (double)Math.Max(_orientedWidth, _orientedHeight));
        int scaledWidth = Math.Max(1, (int)Math.Round(_orientedWidth * scale));
        int scaledHeight = Math.Max(1, (int)Math.Round(_orientedHeight * scale));
        _scaleX = _orientedWidth / (double)scaledWidth;
        _scaleY = _orientedHeight / (double)scaledHeight;
        bool turned = _rotation is 90 or 270;
        Width = turned ? scaledHeight : scaledWidth;
        Height = turned ? scaledWidth : scaledHeight;
        long workBytes = (bytes?.LongLength ?? (long)stride * height) + RowWorkspace;
        int orientedWidth = turned ? _orientedHeight : _orientedWidth;
        int orientedHeight = turned ? _orientedWidth : _orientedHeight;
        if (!white && scale < 1)
            workBytes += CubicRows.ReserveBytes(orientedWidth, orientedHeight, Width, Height);
        SourceWorkBytes = workBytes;
        long remaining = OcrImageBudget.WorkLimit - workBytes;
        if (remaining <= 0) throw new OcrImageLimitException();
        long raw = (3L * Width + 1) * Height;
        PngCapacity = (int)Math.Min(Math.Min(OcrImageBudget.PngLimit / 2, remaining), raw + raw / 32 + 4096);
        budget.Record(workBytes + PngCapacity, PngCapacity);
        if (!white && scale < 1)
            _cubic = new(orientedWidth, orientedHeight, Width, Height);
    }

    public void Dispose()
    {
        _patchRows?.Dispose();
        _bitmap?.Dispose();
    }

    internal unsafe void CopyRgbRow(int row, byte[] output)
    {
        if (_patchRows is not null)
        {
            CopyPatchedRgbRow(row, output);
            return;
        }
        CopySourceRow(row, output, premultiplied: false);
    }

    private unsafe void CopySourceRow(int row, byte[] output, bool premultiplied, int offset = 0)
    {
        fixed (byte* managed = _bytes)
        {
            byte* data = _bitmap is null ? managed : (byte*)_bitmap.GetPixels();
            if (_cubic is not null && !premultiplied)
            {
                _cubic.CopyRow(this, data, row, output);
                return;
            }
            for (int column = 0; column < Width; column++)
            {
                var (x, y) = _rotation switch
                {
                    90 => (row, Width - 1 - column),
                    180 => (Width - 1 - column, Height - 1 - row),
                    270 => (Height - 1 - row, column),
                    _ => (column, row),
                };
                int w = _rotation is 90 or 270 ? Height : Width;
                int h = _rotation is 90 or 270 ? Width : Height;
                if (_mirrorH) x = w - 1 - x;
                if (_mirrorV) y = h - 1 - y;
                double ox = (x + 0.5) * _scaleX - 0.5;
                double oy = (y + 0.5) * _scaleY - 0.5;
                var (sx, sy) = BeforeExif(ox, oy);
                int left = (int)sx, top = (int)sy;
                int right = Math.Min(left + 1, _sourceWidth - 1), bottom = Math.Min(top + 1, _sourceHeight - 1);
                double u = sx - left, v = sy - top;
                byte* a = data + top * _stride + left * _channels;
                byte* b = data + top * _stride + right * _channels;
                byte* c = data + bottom * _stride + left * _channels;
                byte* d = data + bottom * _stride + right * _channels;
                int channels = premultiplied ? 4 : 3;
                for (int channel = 0; channel < channels; channel++)
                {
                    int bgra = premultiplied ? channel : 2 - channel;
                    double value = premultiplied
                        ? Interpolate(Premultiplied(a, bgra), Premultiplied(b, bgra), Premultiplied(c, bgra), Premultiplied(d, bgra), u, v)
                        : Interpolate(Value(a, bgra), Value(b, bgra), Value(c, bgra), Value(d, bgra), u, v);
                    output[offset + (premultiplied ? 0 : 1) + column * channels + channel] =
                        (byte)Math.Clamp((int)Math.Round(value), 0, 255);
                }
            }
        }
    }

    private (double X, double Y) BeforeExif(double x, double y) => _orientation switch
    {
        2 => (_sourceWidth - 1 - x, y),
        3 => (_sourceWidth - 1 - x, _sourceHeight - 1 - y),
        4 => (x, _sourceHeight - 1 - y),
        5 => (y, x),
        6 => (y, _sourceHeight - 1 - x),
        7 => (_sourceWidth - 1 - y, _sourceHeight - 1 - x),
        8 => (_sourceWidth - 1 - y, x),
        _ => (x, y),
    };

    private unsafe byte* PixelAt(byte* data, int column, int row)
    {
        var (x, y) = _rotation switch
        {
            90 => (row, _orientedHeight - 1 - column),
            180 => (_orientedWidth - 1 - column, _orientedHeight - 1 - row),
            270 => (_orientedWidth - 1 - row, column),
            _ => (column, row),
        };
        if (_mirrorH) x = _orientedWidth - 1 - x;
        if (_mirrorV) y = _orientedHeight - 1 - y;
        var (sx, sy) = BeforeExif(x, y);
        return data + (int)sy * _stride + (int)sx * _channels;
    }

    /// <summary>Region OCR uses the same antialiased bicubic reduction as Tk's PIL thumbnail.
    /// Only the horizontally resampled rows needed for the current output row are retained.</summary>
    private sealed class CubicRows
    {
        private const int Precision = 22;
        private const int Unit = 1 << Precision;
        private readonly record struct Kernel(int Start, int[] Weight);
        private readonly Kernel[] _horizontal, _vertical;
        private readonly byte[][] _rows;
        private readonly int[] _rowNumber;

        internal CubicRows(int sourceWidth, int sourceHeight, int width, int height)
        {
            _horizontal = Kernels(sourceWidth, width);
            _vertical = Kernels(sourceHeight, height);
            int rows = Taps(sourceHeight, height);
            _rows = Enumerable.Range(0, rows).Select(_ => new byte[width * 3]).ToArray();
            _rowNumber = Enumerable.Repeat(-1, rows).ToArray();
        }

        internal static long ReserveBytes(int sourceWidth, int sourceHeight, int width, int height) =>
            (long)width * (48 + 4L * Taps(sourceWidth, width)) +
            (long)height * (48 + 4L * Taps(sourceHeight, height)) +
            (long)Taps(sourceHeight, height) * (48 + width * 3L);

        private static int Taps(int source, int target) => (int)Math.Ceiling(4 * source / (double)target) + 1;

        private static Kernel[] Kernels(int source, int target)
        {
            double scale = source / (double)target;
            var kernels = new Kernel[target];
            for (int i = 0; i < target; i++)
            {
                double center = (i + 0.5) * scale;
                int first = Math.Max(0, (int)(center - 2 * scale + 0.5));
                int last = Math.Min(source, (int)(center + 2 * scale + 0.5));
                var weights = new int[last - first];
                double sum = 0;
                for (int j = 0; j < weights.Length; j++) sum += Bicubic((first + j + 0.5 - center) / scale);
                for (int j = 0; j < weights.Length; j++)
                    weights[j] = (int)Math.Round(Unit * Bicubic((first + j + 0.5 - center) / scale) / sum, MidpointRounding.AwayFromZero);
                kernels[i] = new(first, weights);
            }
            return kernels;
        }

        private static double Bicubic(double coordinate)
        {
            double x = Math.Abs(coordinate);
            if (x < 1) return ((1.5 * x - 2.5) * x) * x + 1;
            if (x < 2) return ((-0.5 * x + 2.5) * x - 4) * x + 2;
            return 0;
        }

        private static byte RoundColor(int value) => (byte)Math.Clamp((value + Unit / 2) >> Precision, 0, 255);

        internal unsafe void CopyRow(OcrPageImage source, byte* pixels, int row, byte[] output)
        {
            var vertical = _vertical[row];
            for (int i = 0; i < vertical.Weight.Length; i++)
            {
                int y = vertical.Start + i;
                int index = y % _rows.Length;
                if (_rowNumber[index] == y) continue;
                _rowNumber[index] = y;
                var intermediate = _rows[index];
                for (int x = 0; x < _horizontal.Length; x++)
                {
                    var horizontal = _horizontal[x];
                    int r = 0, g = 0, b = 0;
                    for (int j = 0; j < horizontal.Weight.Length; j++)
                    {
                        var pixel = source.PixelAt(pixels, horizontal.Start + j, y);
                        int weight = horizontal.Weight[j];
                        r += weight * source.Value(pixel, 2);
                        g += weight * source.Value(pixel, 1);
                        b += weight * source.Value(pixel, 0);
                    }
                    intermediate[x * 3] = RoundColor(r);
                    intermediate[x * 3 + 1] = RoundColor(g);
                    intermediate[x * 3 + 2] = RoundColor(b);
                }
            }
            for (int column = 0; column < _horizontal.Length * 3; column++)
            {
                int value = 0;
                for (int i = 0; i < vertical.Weight.Length; i++)
                    value += _rows[(vertical.Start + i) % _rows.Length][column] * vertical.Weight[i];
                output[1 + column] = RoundColor(value);
            }
        }
    }

    private static double Interpolate(int a, int b, int c, int d, double u, double v) =>
        ((1 - u) * a + u * b) * (1 - v) + ((1 - u) * c + u * d) * v;

    private unsafe int Value(byte* pixel, int channel)
    {
        if (_channels == 3) return pixel[channel];
        int alpha = pixel[3];
        int value = pixel[channel];
        if (_white) return (_straightAlpha ? (value * alpha + 127) / 255 : value) + 255 - alpha;
        return _straightAlpha || alpha == 0 ? value : Math.Min(255, (value * 255 + alpha / 2) / alpha);
    }
}

internal sealed class OcrPngBuffer : MemoryStream
{
    public OcrPngBuffer(int capacity) : base(new byte[capacity], 0, capacity, true, true) => SetLength(0);

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void WriteByte(byte value)
    {
        Span<byte> one = stackalloc byte[1] { value };
        Write(one);
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length > Capacity - Position) throw new OcrImageLimitException();
        int start = (int)Position;
        long end = Position + buffer.Length;
        if (end > Length) SetLength(end);
        buffer.CopyTo(GetBuffer().AsSpan(start));
        Position = end;
    }
}

internal static partial class PagePixels
{
    // Part B can composite the captured committed repairs here before either OCR mode encodes the page.
    internal static OcrPageImage ComposeForOcr(PageItem page, int maxSide, bool region, Func<IPdfEngine?> engine,
        Func<AlgoHost?> algo, OcrImageBudget budget, CancellationToken cancel, IReadOnlyList<PageObject>? patches = null)
    {
        var image = OpenOcrSource(page, maxSide, region, engine, algo, budget, cancel);
        try
        {
            if (patches is { Count: > 0 }) image.AttachPatches(patches, cancel);
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    private static OcrPageImage OpenOcrSource(PageItem page, int maxSide, bool region, Func<IPdfEngine?> engine,
        Func<AlgoHost?> algo, OcrImageBudget budget, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        try
        {
            if (page.Kind == "pdf")
            {
                var pdf = engine() ?? throw new CollectionException("PAGE_IMAGE_UNAVAILABLE");
                var size = pdf.Inspect(page.Path).PageSizes[page.PdfPage];
                double longest = Math.Max(size.Width, size.Height);
                double scale = maxSide / longest;
                if (region) scale = Math.Min(2, scale);
                int width = Math.Max(1, (int)Math.Round(size.Width * scale));
                int height = Math.Max(1, (int)Math.Round(size.Height * scale));
                budget.Record(4L * width * height + OcrPageImage.RowWorkspace);
                cancel.ThrowIfCancellationRequested();
                var rendered = pdf.Render(page.Path, page.PdfPage, width, height);
                return new(budget, page, rendered.Width, rendered.Height, maxSide, 1, rendered.Stride, 4,
                    null, rendered.Bgra, white: !region, straightAlpha: false);
            }

            var file = new FileInfo(page.Path);
            if (!file.Exists || file.Length > ImageFactsReader.MaxFileBytes) throw new CollectionException("PAGE_IMAGE_UNAVAILABLE");
            using var input = File.OpenRead(page.Path);
            Span<byte> head = stackalloc byte[16];
            int headLength = input.Read(head);
            string? kind = ImageDecoder.Sniff(head[..headLength]);
            input.Position = 0;
            if (kind == "tiff" || (kind is null && file.Extension.ToLowerInvariant() is ".tif" or ".tiff"))
            {
                if (ReadTiffInfo(input, head[..headLength]) is not { } size ||
                    (long)size.Width * size.Height > ImageDecoder.MaxPixels)
                    throw new CollectionException("PAGE_IMAGE_UNAVAILABLE");
                long fullDecode = 4L * size.Width * size.Height + OcrPageImage.RowWorkspace;
                if (OperatingSystem.IsWindows() && (!region || fullDecode >= OcrImageBudget.WorkLimit))
                {
                    try { return DecodeReducedForOcr(page, size.Width, size.Height, maxSide, size.Orientation, region, budget, cancel); }
                    catch (System.Runtime.InteropServices.COMException) when (fullDecode < OcrImageBudget.WorkLimit)
                    {
                        // Keep the existing decoder for TIFF variants unsupported by Windows when it fits.
                    }
                }
                budget.Record(fullDecode);
                cancel.ThrowIfCancellationRequested();
                var loaded = Decode(page.Path, algo);
                int channels = loaded.Kind == "bgr" ? 3 : 4;
                return new(budget, page, loaded.Width, loaded.Height, maxSide, 1, loaded.Width * channels, channels,
                    null, loaded.Pixels, white: !region, straightAlpha: true);
            }

            using var codec = SKCodec.Create(input) ?? throw new CollectionException("PAGE_IMAGE_UNAVAILABLE");
            var dimensions = codec.Info.Size;
            if (dimensions.Width < 1 || dimensions.Height < 1 ||
                (long)dimensions.Width * dimensions.Height > ImageDecoder.MaxPixels)
                throw new CollectionException("PAGE_IMAGE_UNAVAILABLE");
            int longestSide = Math.Max(dimensions.Width, dimensions.Height);
            if (longestSide > maxSide)
            {
                var scaled = codec.GetScaledDimensions(maxSide / (float)longestSide);
                if (Math.Max(scaled.Width, scaled.Height) >= maxSide &&
                    (region || Math.Max(scaled.Width, scaled.Height) < longestSide))
                    dimensions = scaled;
                else if (OperatingSystem.IsWindows() && !region && kind is "png" or "jpeg" or "bmp" or "gif")
                    return DecodeReducedForOcr(page, dimensions.Width, dimensions.Height, maxSide, (int)codec.EncodedOrigin,
                        region, budget, cancel);
            }
            budget.Record((long)dimensions.Width * dimensions.Height * 4 + OcrPageImage.RowWorkspace);
            var info = new SKImageInfo(dimensions.Width, dimensions.Height, SKColorType.Bgra8888,
                region ? SKAlphaType.Unpremul : SKAlphaType.Premul);
            var bitmap = new SKBitmap(info);
            try
            {
                if (codec.GetPixels(info, bitmap.GetPixels()) != SKCodecResult.Success)
                    throw new CollectionException("PAGE_IMAGE_UNAVAILABLE");
                return new(budget, page, info.Width, info.Height, maxSide, (int)codec.EncodedOrigin, bitmap.RowBytes, 4,
                    bitmap, null, white: !region, straightAlpha: region);
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
        }
        catch (Exception ex) when (ex is not (OcrImageLimitException or OperationCanceledException))
        {
            throw new CollectionException("PAGE_IMAGE_UNAVAILABLE");
        }
    }

    // Read the stored size and orientation of the first TIFF frame before allocating pixels.
    private static (int Width, int Height, int Orientation)? ReadTiffInfo(Stream stream, ReadOnlySpan<byte> header)
    {
        if (header.Length < 8 || !header[..2].SequenceEqual("II"u8) && !header[..2].SequenceEqual("MM"u8)) return null;
        bool littleEndian = header[..2].SequenceEqual("II"u8);
        ushort Short(ReadOnlySpan<byte> bytes) => littleEndian
            ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) : BinaryPrimitives.ReadUInt16BigEndian(bytes);
        uint Long(ReadOnlySpan<byte> bytes) => littleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : BinaryPrimitives.ReadUInt32BigEndian(bytes);
        ulong Long8(ReadOnlySpan<byte> bytes) => littleEndian
            ? BinaryPrimitives.ReadUInt64LittleEndian(bytes) : BinaryPrimitives.ReadUInt64BigEndian(bytes);

        int version = Short(header[2..]);
        bool big = version == 43 && header.Length >= 16 && Short(header[4..]) == 8 && Short(header[6..]) == 0;
        if (version != 42 && !big) return null;
        ulong offset = big ? Long8(header[8..]) : Long(header[4..]);
        if (offset < (ulong)(big ? 16 : 8) || offset >= (ulong)stream.Length) return null;
        stream.Position = (long)offset;
        Span<byte> entry = stackalloc byte[20];
        stream.ReadExactly(entry[..(big ? 8 : 2)]);
        ulong count = big ? Long8(entry) : Short(entry);
        if (count > 4096) return null;
        ulong width = 0, height = 0;
        int orientation = 1;
        for (ulong i = 0; i < count; i++)
        {
            stream.ReadExactly(entry[..(big ? 20 : 12)]);
            int tag = Short(entry);
            if (tag is not (256 or 257 or 274) || (big ? Long8(entry[4..]) : Long(entry[4..])) != 1) continue;
            var value = entry[(big ? 12 : 8)..];
            ulong dimension = Short(entry[2..]) switch { 3 => Short(value), 4 => Long(value), 16 when big => Long8(value), _ => 0 };
            if (tag == 256) width = dimension;
            if (tag == 257) height = dimension;
            if (tag == 274 && dimension is >= 1 and <= 8) orientation = (int)dimension;
        }
        return width is > 0 and <= int.MaxValue && height is > 0 and <= int.MaxValue
            ? ((int)width, (int)height, orientation) : null;
    }

    internal static void EncodeOcrPng(OcrPageImage image, Stream output, int maxSide, CancellationToken cancel) =>
        ImageIo.WriteRgbPng(output, image.Width, image.Height, cancel, image.CopyRgbRow,
            maxSide == 1600 ? CompressionLevel.NoCompression : CompressionLevel.Fastest);
}
