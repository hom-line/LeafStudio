namespace DuplexScanPDF.Imaging.Enhance;

public sealed record BgPreparedInput(byte[] ResizedRgb, float[] Tensor);

/// <summary>RGBA to the BiRefNet 1024-square RGB and normalized NCHW float32 input.</summary>
public static class BgPreprocess
{
    public const int ModelSide = 1024;
    private static readonly float[] Mean = [.485f, .456f, .406f];
    private static readonly float[] StandardDeviation = [.229f, .224f, .225f];

    public static BgPreparedInput Prepare(ReadOnlySpan<byte> rgba, int width, int height)
    {
        if (width < 1 || height < 1 || rgba.Length != checked(width * height * 4))
            throw new ArgumentException("Invalid RGBA input.");
        var rgb = new byte[checked(width * height * 3)];
        for (int i = 0; i < width * height; i++)
        {
            rgb[i * 3] = rgba[i * 4];
            rgb[i * 3 + 1] = rgba[i * 4 + 1];
            rgb[i * 3 + 2] = rgba[i * 4 + 2];
        }
        byte[] resized = PillowBgBilinear.ResizeRgb(rgb, width, height, ModelSide, ModelSide);
        var tensor = new float[3 * ModelSide * ModelSide];
        for (int pixel = 0; pixel < ModelSide * ModelSide; pixel++)
            for (int channel = 0; channel < 3; channel++)
            {
                float value = resized[pixel * 3 + channel] / 255f;
                value -= Mean[channel];
                value /= StandardDeviation[channel];
                tensor[channel * ModelSide * ModelSide + pixel] = value;
            }
        return new BgPreparedInput(resized, tensor);
    }
}
