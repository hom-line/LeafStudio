namespace DuplexScanPDF.Imaging.Enhance;

/// <summary>
/// RGB stages of Pillow's enhance path. Algorithms follow Pillow's public behavior,
/// independently written in C#.
/// </summary>
public static class PillowEnhanceRgb
{
    private const int PrecisionBits = 22;

    public static byte[] Resize(ReadOnlySpan<byte> rgb, int width, int height, int targetWidth, int targetHeight)
    {
        Validate(rgb, width, height);
        if (targetWidth < 1 || targetHeight < 1) throw new ArgumentOutOfRangeException(nameof(targetWidth));
        byte[] current = rgb.ToArray();
        if (targetWidth != width)
        {
            var (bounds, coeffs, ksize) = Coefficients(width, targetWidth);
            var output = new byte[checked(targetWidth * height * 3)];
            for (int y = 0; y < height; y++)
            for (int x = 0; x < targetWidth; x++)
            for (int channel = 0; channel < 3; channel++)
            {
                long sum = 1L << (PrecisionBits - 1);
                for (int k = 0; k < bounds[x * 2 + 1]; k++)
                    sum += (long)current[(y * width + bounds[x * 2] + k) * 3 + channel] * coeffs[x * ksize + k];
                output[(y * targetWidth + x) * 3 + channel] = Clip(sum >> PrecisionBits);
            }
            current = output;
            width = targetWidth;
        }
        if (targetHeight != height)
        {
            var (bounds, coeffs, ksize) = Coefficients(height, targetHeight);
            var output = new byte[checked(width * targetHeight * 3)];
            for (int y = 0; y < targetHeight; y++)
            for (int x = 0; x < width; x++)
            for (int channel = 0; channel < 3; channel++)
            {
                long sum = 1L << (PrecisionBits - 1);
                for (int k = 0; k < bounds[y * 2 + 1]; k++)
                    sum += (long)current[((bounds[y * 2] + k) * width + x) * 3 + channel] * coeffs[y * ksize + k];
                output[(y * width + x) * 3 + channel] = Clip(sum >> PrecisionBits);
            }
            current = output;
        }
        return current;
    }

    public static byte[] Contrast(ReadOnlySpan<byte> rgb, int width, int height, float factor)
    {
        Validate(rgb, width, height);
        long luma = 0;
        for (int i = 0; i < rgb.Length; i += 3)
            luma += (19595 * rgb[i] + 38470 * rgb[i + 1] + 7471 * rgb[i + 2] + 32768) >> 16;
        int mean = (int)((double)luma / (width * height) + 0.5);
        var output = new byte[rgb.Length];
        for (int i = 0; i < rgb.Length; i++) output[i] = Blend((byte)mean, rgb[i], factor);
        return output;
    }

    public static byte[] Sharpness(ReadOnlySpan<byte> rgb, int width, int height, float factor)
    {
        Validate(rgb, width, height);
        var output = new byte[rgb.Length];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        for (int channel = 0; channel < 3; channel++)
        {
            int i = (y * width + x) * 3 + channel;
            byte blurred = rgb[i];
            if (x > 0 && x < width - 1 && y > 0 && y < height - 1)
            {
                int sum = 5 * rgb[i];
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                    if (dy != 0 || dx != 0) sum += rgb[((y + dy) * width + x + dx) * 3 + channel];
                blurred = Clip((sum + 6) / 13);
            }
            output[i] = Blend(blurred, rgb[i], factor);
        }
        return output;
    }

    public static byte[] GaussianBlur(ReadOnlySpan<byte> rgb, int width, int height, double radius)
    {
        Validate(rgb, width, height);
        if (radius != 1.05) throw new ArgumentOutOfRangeException(nameof(radius), "The enhance path uses radius 1.05.");
        // At radius 1.05 Pillow 13.0.0 uses three 0.2905-pixel box passes in
        // each axis. The axes are processed in groups (HHH, then VVV).
        const double boxRadius = 0.2905;
        byte[] result = rgb.ToArray();
        for (int pass = 0; pass < 3; pass++)
            result = BoxBlurAxis(result, width, height, boxRadius, horizontal: true);
        for (int pass = 0; pass < 3; pass++)
            result = BoxBlurAxis(result, width, height, boxRadius, horizontal: false);
        return result;
    }

    public static byte[] UnsharpMask(ReadOnlySpan<byte> rgb, int width, int height)
    {
        byte[] blur = GaussianBlur(rgb, width, height, 1.05);
        var output = new byte[rgb.Length];
        for (int i = 0; i < rgb.Length; i++)
        {
            int difference = rgb[i] - blur[i];
            output[i] = Math.Abs(difference) > 4
                ? Clip(rgb[i] + difference * 115 / 100)
                : rgb[i];
        }
        return output;
    }

    private static byte[] BoxBlurAxis(byte[] input, int width, int height, double radius, bool horizontal)
    {
        var output = new byte[input.Length];
        int whole = (int)Math.Floor(radius);
        double fraction = radius - whole;
        double divisor = 2 * radius + 1;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        for (int channel = 0; channel < 3; channel++)
        {
            double total = 0;
            for (int delta = -whole; delta <= whole; delta++)
            {
                int sx = horizontal ? Math.Clamp(x + delta, 0, width - 1) : x;
                int sy = horizontal ? y : Math.Clamp(y + delta, 0, height - 1);
                total += input[(sy * width + sx) * 3 + channel];
            }
            for (int side = -1; side <= 1; side += 2)
            {
                int delta = side * (whole + 1);
                int sx = horizontal ? Math.Clamp(x + delta, 0, width - 1) : x;
                int sy = horizontal ? y : Math.Clamp(y + delta, 0, height - 1);
                total += fraction * input[(sy * width + sx) * 3 + channel];
            }
            output[(y * width + x) * 3 + channel] = Clip((long)Math.Floor(total / divisor + 0.5));
        }
        return output;
    }

    private static byte Blend(byte first, byte second, float factor) =>
        Clip((int)(first + (second - first) * factor));

    private static byte Clip(long v) => v < 0 ? (byte)0 : v > 255 ? (byte)255 : (byte)v;

    private static void Validate(ReadOnlySpan<byte> rgb, int width, int height)
    {
        if (width < 1 || height < 1 || (long)width * height * 3 != rgb.Length)
            throw new ArgumentException("Invalid RGB buffer or dimensions.");
    }

    private static double Lanczos(double x)
    {
        static double Sinc(double v) => v == 0 ? 1.0 : Math.Sin(Math.PI * v) / (Math.PI * v);
        return x is > -3.0 and < 3.0 ? Sinc(x) * Sinc(x / 3.0) : 0.0;
    }

    private static (int[] Bounds, int[] Coeffs, int Ksize) Coefficients(int input, int output)
    {
        double scale = input / (double)output;
        double filterScale = Math.Max(scale, 1.0);
        double support = 3.0 * filterScale;
        int ksize = (int)Math.Ceiling(support) * 2 + 1;
        var bounds = new int[output * 2];
        var coeffs = new int[output * ksize];
        var k = new double[ksize];
        for (int outX = 0; outX < output; outX++)
        {
            double center = (outX + 0.5) * scale;
            int left = Math.Max(0, (int)(center - support + 0.5));
            int right = Math.Min(input, (int)(center + support + 0.5));
            int count = right - left;
            double sum = 0;
            for (int x = 0; x < count; x++)
            {
                k[x] = Lanczos((x + left - center + 0.5) / filterScale);
                sum += k[x];
            }
            for (int x = 0; x < count; x++)
            {
                double value = sum != 0 ? k[x] / sum : k[x];
                double scaled = value * (1 << PrecisionBits);
                coeffs[outX * ksize + x] = (int)(scaled < 0 ? scaled - 0.5 : scaled + 0.5);
            }
            bounds[outX * 2] = left;
            bounds[outX * 2 + 1] = count;
        }
        return (bounds, coeffs, ksize);
    }
}
