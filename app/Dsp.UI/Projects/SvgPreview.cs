using Avalonia.Media.Imaging;
using SkiaSharp;
using Svg.Skia;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>S6.16 (the user, 2026-12-02: 要裝 SVG 套件同意): an SVG block's picture. Svg.Skia 4.9.1 (MIT; built on the
/// SkiaSharp 3.119 that Avalonia already ships) draws the SVG source, which the note store has already checked safe
/// (no script, no link or url() out of the file, no DTD), into a bitmap at most <paramref name="maxWidth"/> pixels wide.
/// Called off the UI thread. Null when the SVG draws nothing.</summary>
internal static class SvgPreview
{
    public const int MaxHeight = 2048;

    public static Bitmap? Render(string svgText, int maxWidth)
    {
        using var svg = SKSvg.CreateFromSvg(svgText);
        var picture = svg.Picture;
        if (picture is null) return null;
        var rect = picture.CullRect;
        if (rect.Width <= 0 || rect.Height <= 0) return null;
        float scale = Math.Min(maxWidth / rect.Width, MaxHeight / rect.Height);
        int width = Math.Max(1, (int)Math.Ceiling(rect.Width * scale)), height = Math.Max(1, (int)Math.Ceiling(rect.Height * scale));
        using var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(scale);
            canvas.Translate(-rect.Left, -rect.Top);
            canvas.DrawPicture(picture);
        }
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = new MemoryStream(data.ToArray());
        return new Bitmap(stream);
    }
}
