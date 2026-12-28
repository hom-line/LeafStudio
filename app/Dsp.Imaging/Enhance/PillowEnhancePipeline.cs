namespace DuplexScanPDF.Imaging.Enhance;

/// <summary>End-to-end RGB enhancement and Pillow-compatible JPEG output.</summary>
public static class PillowEnhancePipeline
{
    public static byte[] Run(PillowRgbImage image, double widthPt, double heightPt, string level)
    {
        (int dpi, float contrast, float sharpness) = level switch
        {
            "light" => (200, 1.12f, 1.08f),
            "standard" => (300, 1.28f, 1.18f),
            "high" => (400, 1.38f, 1.26f),
            _ => throw new ArgumentException("Enhancement level", nameof(level)),
        };
        if (!double.IsFinite(widthPt) || !double.IsFinite(heightPt) ||
            widthPt < 1 || widthPt > 14400 || heightPt < 1 || heightPt > 14400)
            throw new ArgumentOutOfRangeException(nameof(widthPt));
        int width = Math.Max(image.Width, checked((int)Math.Round(widthPt * dpi / 72, MidpointRounding.ToEven)));
        int height = Math.Max(image.Height, checked((int)Math.Round(heightPt * dpi / 72, MidpointRounding.ToEven)));
        double cap = Math.Min(1.0, Math.Min(6200.0 / Math.Max(width, height),
            Math.Sqrt(24_000_000.0 / ((double)width * height))));
        int targetWidth = Math.Max(1, (int)(width * cap));
        int targetHeight = Math.Max(1, (int)(height * cap));
        byte[] rgb = PillowEnhanceRgb.Resize(image.Pixels, image.Width, image.Height, targetWidth, targetHeight);
        rgb = PillowEnhanceRgb.Contrast(rgb, targetWidth, targetHeight, contrast);
        rgb = PillowEnhanceRgb.Sharpness(rgb, targetWidth, targetHeight, sharpness);
        if (level == "high") rgb = PillowEnhanceRgb.UnsharpMask(rgb, targetWidth, targetHeight);
        return PillowJpegEncoder.Encode(rgb, targetWidth, targetHeight, dpi);
    }
}
