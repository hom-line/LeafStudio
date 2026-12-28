namespace DuplexScanPDF.Imaging;

/// <summary>Measures detail at the source resolution and compares rectified camera pages.</summary>
public static class PageDetail
{
    public const double MinimumSharpness = 24;
    public const double ChangeThreshold = 9;
    public const int SignatureSide = 64;

    // Measure the variance of the luminance Laplacian on source pixels, excluding the document boundary.
    public static double Sharpness(RgbaImage image, Quad quad)
    {
        if (!quad.IsConvex || image.Width < 3 || image.Height < 3) return 0;
        const int Grid = 144;
        var map = Perspective.OutputToSource(quad, Grid, Grid);
        double sum = 0, squares = 0;
        int count = 0;
        for (int y = 8; y < Grid - 8; y++)
        for (int x = 8; x < Grid - 8; x++)
        {
            var point = map.Apply(new(x + 0.5, y + 0.5));
            int sx = (int)point.X, sy = (int)point.Y;
            if (sx < 1 || sx >= image.Width - 1 || sy < 1 || sy >= image.Height - 1) continue;
            int i = (sy * image.Width + sx) * 4;
            int row = image.Width * 4;
            double edge = 4 * Luma(image.Data, i) - Luma(image.Data, i - 4) - Luma(image.Data, i + 4)
                - Luma(image.Data, i - row) - Luma(image.Data, i + row);
            sum += edge;
            squares += edge * edge;
            count++;
        }
        return count == 0 ? 0 : squares / count - Math.Pow(sum / count, 2);
    }

    private static double Luma(byte[] data, int index) =>
        (77 * data[index] + 150 * data[index + 1] + 29 * data[index + 2]) / 256.0;

    public static byte[] Signature(RgbaImage image, Quad quad)
    {
        if (!quad.IsConvex) throw new ArgumentException("QUAD_NOT_CONVEX", nameof(quad));
        const int SampleSide = SignatureSide * 2;
        // Trim the perimeter so a small tracking error does not compare table or wall pixels.
        const int Inset = 4;
        var map = Perspective.OutputToSource(quad, SampleSide + 2 * Inset, SampleSide + 2 * Inset);
        var channels = new byte[3 * SampleSide * SampleSide];
        var hist = new int[3 * 256];
        for (int y = 0; y < SampleSide; y++)
        for (int x = 0; x < SampleSide; x++)
        {
            var p = map.Apply(new(x + Inset + 0.5, y + Inset + 0.5));
            int sx = Math.Clamp((int)p.X, 0, image.Width - 1);
            int sy = Math.Clamp((int)p.Y, 0, image.Height - 1);
            int i = (sy * image.Width + sx) * 4;
            int j = (y * SampleSide + x) * 3;
            for (int c = 0; c < 3; c++) hist[c * 256 + (channels[j + c] = image.Data[i + c])]++;
        }

        Span<double> gain = stackalloc double[3];
        for (int c = 0; c < 3; c++)
        {
            int remaining = SampleSide * SampleSide / 10;
            int paper = 255;
            while (paper > 32 && (remaining -= hist[c * 256 + paper]) > 0) paper--;
            gain[c] = 230.0 / paper;
        }
        var result = new byte[SignatureSide * SignatureSide];
        for (int y = 0; y < SignatureSide; y++)
        for (int x = 0; x < SignatureSide; x++)
        {
            int i = (2 * y * SampleSide + 2 * x) * 3;
            double gray = 0;
            for (int dy = 0; dy < 2; dy++)
            for (int dx = 0; dx < 2; dx++)
            {
                int j = i + (dy * SampleSide + dx) * 3;
                gray += channels[j] * gain[0] * 0.299 + channels[j + 1] * gain[1] * 0.587
                    + channels[j + 2] * gain[2] * 0.114;
            }
            result[y * SignatureSide + x] = (byte)Math.Clamp((int)Math.Round(gray / 4), 0, 255);
        }
        return result;
    }

    public static double Difference(ReadOnlySpan<byte> previous, ReadOnlySpan<byte> current)
    {
        if (previous.Length != SignatureSide * SignatureSide || current.Length != previous.Length)
            throw new ArgumentException("Expected a pair of 64×64 page signatures.");
        int sum = 0;
        for (int i = 0; i < previous.Length; i++) sum += Math.Abs(previous[i] - current[i]);
        return (double)sum / previous.Length;
    }
}
