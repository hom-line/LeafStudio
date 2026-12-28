namespace DuplexScanPDF.Imaging.Enhance;

/// <summary>8-bit Pillow BILINEAR resampling for the background model's RGB input and L mask.</summary>
public static class PillowBgBilinear
{
    private const int PrecisionBits = 22;

    public static byte[] ResizeRgb(ReadOnlySpan<byte> rgb, int width, int height, int targetWidth, int targetHeight) =>
        Resize(rgb, width, height, targetWidth, targetHeight, 3);

    public static byte[] ResizeGray(ReadOnlySpan<byte> gray, int width, int height, int targetWidth, int targetHeight) =>
        Resize(gray, width, height, targetWidth, targetHeight, 1);

    private static byte[] Resize(ReadOnlySpan<byte> source, int width, int height, int targetWidth, int targetHeight, int channels)
    {
        if (width < 1 || height < 1 || targetWidth < 1 || targetHeight < 1 ||
            source.Length != checked(width * height * channels))
            throw new ArgumentException("Invalid BILINEAR image dimensions.");
        byte[] current = source.ToArray();
        // Pillow reduces the shrinking axis before enlarging the other one.
        if (targetHeight < height && targetWidth > width)
        {
            current = Vertical(current, width, height, targetHeight, channels);
            height = targetHeight;
        }
        if (targetWidth != width)
        {
            current = Horizontal(current, width, height, targetWidth, channels);
            width = targetWidth;
        }
        if (targetHeight != height) current = Vertical(current, width, height, targetHeight, channels);
        return current;
    }

    private static byte[] Horizontal(byte[] current, int width, int height, int targetWidth, int channels)
    {
        var (bounds, coeffs, ksize) = Coefficients(width, targetWidth);
        var output = new byte[checked(targetWidth * height * channels)];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < targetWidth; x++)
        for (int channel = 0; channel < channels; channel++)
        {
            long sum = 1L << (PrecisionBits - 1);
            int left = bounds[x * 2], count = bounds[x * 2 + 1];
            for (int k = 0; k < count; k++)
                sum += (long)current[(y * width + left + k) * channels + channel] * coeffs[x * ksize + k];
            output[(y * targetWidth + x) * channels + channel] = Clip(sum >> PrecisionBits);
        }
        return output;
    }

    private static byte[] Vertical(byte[] current, int width, int height, int targetHeight, int channels)
    {
        var (bounds, coeffs, ksize) = Coefficients(height, targetHeight);
        var output = new byte[checked(width * targetHeight * channels)];
        for (int y = 0; y < targetHeight; y++)
        for (int x = 0; x < width; x++)
        for (int channel = 0; channel < channels; channel++)
        {
            long sum = 1L << (PrecisionBits - 1);
            int top = bounds[y * 2], count = bounds[y * 2 + 1];
            for (int k = 0; k < count; k++)
                sum += (long)current[((top + k) * width + x) * channels + channel] * coeffs[y * ksize + k];
            output[(y * width + x) * channels + channel] = Clip(sum >> PrecisionBits);
        }
        return output;
    }

    private static (int[] Bounds, int[] Coeffs, int Ksize) Coefficients(int input, int output)
    {
        double scale = input / (double)output;
        double filterScale = Math.Max(scale, 1);
        double support = filterScale;
        int ksize = (int)Math.Ceiling(support) * 2 + 1;
        var bounds = new int[output * 2];
        var coeffs = new int[output * ksize];
        var taps = new double[ksize];
        for (int outX = 0; outX < output; outX++)
        {
            double center = (outX + .5) * scale;
            int left = Math.Max(0, (int)(center - support + .5));
            int right = Math.Min(input, (int)(center + support + .5));
            int count = right - left;
            double total = 0;
            for (int x = 0; x < count; x++)
            {
                double distance = (x + left - center + .5) / filterScale;
                taps[x] = Math.Abs(distance) < 1 ? 1 - Math.Abs(distance) : 0;
                total += taps[x];
            }
            for (int x = 0; x < count; x++)
            {
                double value = total != 0 ? taps[x] / total : taps[x];
                double fixedValue = value * (1 << PrecisionBits);
                coeffs[outX * ksize + x] = (int)(fixedValue < 0 ? fixedValue - .5 : fixedValue + .5);
            }
            bounds[outX * 2] = left;
            bounds[outX * 2 + 1] = count;
        }
        return (bounds, coeffs, ksize);
    }

    private static byte Clip(long value) => value < 0 ? (byte)0 : value > 255 ? (byte)255 : (byte)value;
}
