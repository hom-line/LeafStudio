namespace DuplexScanPDF.Imaging;

/// <summary>An 8-bit RGBA image, rows top to bottom, 4 bytes per pixel, no padding.</summary>
public sealed class RgbaImage
{
    /// <summary>Upper bound on pixels for any image the restore mode handles (S4_8A_RESTORE_SPEC 6).</summary>
    public const long MaxPixels = 100_000_000;

    public int Width { get; }
    public int Height { get; }
    public byte[] Data { get; }

    public RgbaImage(int width, int height, byte[]? data = null)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "empty image");
        if ((long)width * height > MaxPixels) throw new ImageTooLargeException(width, height);
        Width = width;
        Height = height;
        Data = data ?? new byte[width * height * 4];
        if (Data.Length != width * height * 4) throw new ArgumentException("pixel data size", nameof(data));
    }

    public static RgbaImage Filled(int width, int height, byte r, byte g, byte b, byte a = 255)
    {
        var img = new RgbaImage(width, height);
        var d = img.Data;
        for (int i = 0; i < d.Length; i += 4) { d[i] = r; d[i + 1] = g; d[i + 2] = b; d[i + 3] = a; }
        return img;
    }

    public RgbaImage Clone() => new(Width, Height, (byte[])Data.Clone());

    /// <summary>Luma 0..255 (Rec. 601) of every pixel.</summary>
    public float[] ToGray()
    {
        var g = new float[Width * Height];
        var d = Data;
        for (int i = 0, p = 0; p < g.Length; i += 4, p++) g[p] = 0.299f * d[i] + 0.587f * d[i + 1] + 0.114f * d[i + 2];
        return g;
    }

    /// <summary>Box-averaged copy whose longer side is at most <paramref name="maxSide"/> (no upscaling); the factor
    /// is original / reduced (1 when unchanged).</summary>
    public RgbaImage Reduce(int maxSide, out double factor)
    {
        int longer = Math.Max(Width, Height);
        if (longer <= maxSide) { factor = 1; return this; }
        factor = (double)longer / maxSide;
        int w = Math.Max(1, (int)Math.Round(Width / factor)), h = Math.Max(1, (int)Math.Round(Height / factor));
        var outImg = new RgbaImage(w, h);
        double fx = (double)Width / w, fy = (double)Height / h;
        var src = Data;
        var dst = outImg.Data;
        int sw = Width;
        Parallel.For(0, h, y =>
        {
            int y0 = (int)(y * fy), y1 = Math.Max(y0 + 1, (int)((y + 1) * fy));
            for (int x = 0; x < w; x++)
            {
                int x0 = (int)(x * fx), x1 = Math.Max(x0 + 1, (int)((x + 1) * fx));
                long r = 0, g = 0, b = 0, a = 0;
                for (int yy = y0; yy < y1; yy++)
                {
                    int row = yy * sw * 4;
                    for (int xx = x0; xx < x1; xx++)
                    {
                        int i = row + xx * 4;
                        r += src[i]; g += src[i + 1]; b += src[i + 2]; a += src[i + 3];
                    }
                }
                int n = (y1 - y0) * (x1 - x0);
                int o = (y * w + x) * 4;
                dst[o] = (byte)(r / n); dst[o + 1] = (byte)(g / n); dst[o + 2] = (byte)(b / n); dst[o + 3] = (byte)(a / n);
            }
        });
        return outImg;
    }
}

public sealed class ImageTooLargeException(int width, int height)
    : Exception($"IMAGE_TOO_LARGE: {width} x {height} pixels is over the limit of {RgbaImage.MaxPixels:N0}");
