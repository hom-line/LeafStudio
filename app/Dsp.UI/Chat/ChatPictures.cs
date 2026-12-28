using Avalonia.Media.Imaging;
using DuplexScanPDF.Dsp;
using SkiaSharp;

namespace DuplexScanPDF.Shell.UI.Chat;

/// <summary>S6.38 (U3, U4 A): a picture Leaf Chat sent, read with the picture library the window already has. Nothing else opens it.</summary>
internal static class ChatPictures
{
    public const int MaxSide = 8000, PreviewWidth = 1600;

    private static SKEncodedImageFormat? Format(string mediaType) => mediaType switch
    {
        "image/png" => SKEncodedImageFormat.Png,
        "image/jpeg" => SKEncodedImageFormat.Jpeg,
        _ => null,
    };

    // after agy's review: one picture at a time (each may need 8000 x 8000 x 4 bytes for a moment)
    private static readonly object Decoding = new();

    /// <summary>The whole picture decodes, it is what its media type says and at most <see cref="MaxSide"/> on each side.</summary>
    public static bool Decodes(Stream content, string mediaType)
    {
        if (Format(mediaType) is not { } format) return false;
        lock (Decoding)
        {
            using var codec = SKCodec.Create(content);
            if (codec is null || codec.EncodedFormat != format) return false;
            int w = codec.Info.Width, h = codec.Info.Height;
            if (w is < 1 or > MaxSide || h is < 1 or > MaxSide) return false;
            // the library has no row-by-row reading: at most 8000 x 8000 x 4 bytes, for a moment
            using var whole = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul));
            return codec.GetPixels(whole.Info, whole.GetPixels()) == SKCodecResult.Success;
        }
    }

    /// <summary>At most <see cref="PreviewWidth"/> pixels on its longer side; null when it cannot be read, also when memory runs out (it came from
    /// an AI: nothing about it may end the program).</summary>
    public static Bitmap? Preview(byte[] bytes)
    {
        try
        {
            int width, height;
            using (var codec = SKCodec.Create(new MemoryStream(bytes, writable: false)))
            {
                if (codec is null || codec.Info.Width is < 1 or > MaxSide || codec.Info.Height is < 1 or > MaxSide) return null;
                (width, height) = (codec.Info.Width, codec.Info.Height);
            }
            int target = width >= height ? Math.Min(width, PreviewWidth) : Math.Max(1, (int)((long)width * Math.Min(height, PreviewWidth) / height));
            using var ms = new MemoryStream(bytes, writable: false);
            return target >= width ? new Bitmap(ms) : Bitmap.DecodeToWidth(ms, target);
        }
        catch (Exception e)
        {
            Diagnostics.Record(e);
            return null;
        }
    }
}
