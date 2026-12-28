namespace DuplexScanPDF.Imaging.Enhance;

/// <summary>BiRefNet output to Pillow's L-mode mask: clip, np.rint to uint8, then BILINEAR.</summary>
public static class BgPostprocess
{
    public const int ModelSide = 1024;

    public static byte[] ToAlpha(ReadOnlySpan<float> output, int width, int height)
    {
        if (output.Length != ModelSide * ModelSide || width < 1 || height < 1 ||
            Math.Max(width, height) > 8000)
            throw new InvalidDataException("BG_MASK_INVALID");
        var alpha = new byte[output.Length];
        for (int i = 0; i < output.Length; i++)
        {
            float value = output[i];
            if (!float.IsFinite(value)) throw new InvalidDataException("BG_MASK_INVALID");
            float scaled = Math.Clamp(value, 0f, 1f) * 255f;
            alpha[i] = (byte)MathF.Round(scaled, MidpointRounding.ToEven);
        }
        return PillowBgBilinear.ResizeGray(alpha, ModelSide, ModelSide, width, height);
    }
}
