using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Notes.Index;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.UI.Preview;

public sealed record PreviewStroke(Point[] Points, Color Color, double Thickness);
public sealed record PreviewText(Rect Box, string Text, double FontSize, Color Color, double Rotation, bool Opaque);
public sealed record PreviewImage(Rect Box, byte[] Bytes, double Rotation);

/// <summary>What one note page looks like, prepared off the UI thread (strokes thinned, texts cut) and drawn by
/// <see cref="Controls.NotePagePreview"/>. Same content as test_notes' PageThumbnailRenderer: PDF background
/// (from the engine), ink, text, pictures; shapes are not drawn there either.</summary>
public sealed class PagePreviewModel
{
    public const int MaxStrokes = 600;
    public const int MaxPointsPerStroke = 80;
    public double Width { get; init; }
    public double Height { get; init; }
    public IReadOnlyList<PreviewStroke> Strokes { get; init; } = [];
    public IReadOnlyList<PreviewText> Texts { get; init; } = [];
    public IReadOnlyList<PreviewImage> Images { get; init; } = [];
    public RenderedPage? PdfBackground { get; init; }
    /// <summary>The page has a PDF background but the engine could not draw it (shown as a marked box, never as blank).</summary>
    public string? PdfProblem { get; init; }
    public bool HasVisuals => Strokes.Count > 0 || Images.Count > 0 || PdfBackground is not null || PdfProblem is not null;

    private WriteableBitmap? _pdfBitmap;
    private readonly List<(PreviewImage Image, Bitmap? Bitmap)> _bitmaps = [];

    /// <summary>UI thread only: the PDF background as a bitmap (made once).</summary>
    internal WriteableBitmap? PdfBitmap()
    {
        if (_pdfBitmap is not null || PdfBackground is not { } p) return _pdfBitmap;
        var bmp = new WriteableBitmap(new PixelSize(p.Width, p.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var fb = bmp.Lock())
        {
            for (int row = 0; row < p.Height; row++)
                System.Runtime.InteropServices.Marshal.Copy(p.Bgra, row * p.Stride, fb.Address + row * fb.RowBytes, p.Width * 4);
        }
        return _pdfBitmap = bmp;
    }

    internal IReadOnlyList<(PreviewImage Image, Bitmap? Bitmap)> ImageBitmaps()
    {
        if (_bitmaps.Count == Images.Count) return _bitmaps;
        _bitmaps.Clear();
        foreach (var img in Images)
        {
            Bitmap? b = null;
            try { using var ms = new MemoryStream(img.Bytes, writable: false); b = Bitmap.DecodeToWidth(ms, 240); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or IOException) { }
            _bitmaps.Add((img, b));
        }
        return _bitmaps;
    }

    /// <summary>Build the preview of <paramref name="pageIndex"/>. PDF backgrounds are drawn by the DuplexScanPDF
    /// engine from the PDF bytes packed in the note (written to a private temp file the engine stages again).</summary>
    public static PagePreviewModel Build(LoadedNote note, int pageIndex, IPdfEngine? engine, string? engineProblem,
        ThumbnailCache? cache, string tempDirectory, int pixelBox = 360)
    {
        var page = note.Document.Pages[pageIndex];
        var strokes = new List<PreviewStroke>();
        var texts = new List<PreviewText>();
        var images = new List<PreviewImage>();
        foreach (var e in page.Layers.Where(l => l.IsVisible).SelectMany(l => l.Elements))
        {
            switch (e)
            {
                case InkElement ink when ink.Samples.Count > 0 && strokes.Count < MaxStrokes:
                    var c = ParseColor(ink.Color, Colors.DodgerBlue);
                    byte alpha = (byte)Math.Clamp((int)Math.Round(c.A * ink.Opacity), 1, 255);
                    strokes.Add(new PreviewStroke(Thin(ink.Samples), Color.FromArgb(alpha, c.R, c.G, c.B), Math.Max(0.5, ink.Thickness)));
                    break;
                case TextElement t when t.Width >= 1 && t.Height >= 1:
                    string s = t.Text ?? "";
                    texts.Add(new PreviewText(new Rect(t.X, t.Y, t.Width, t.Height), s.Length > 500 ? s[..500] : s,
                        Math.Clamp(t.FontSize, 6, 48), ParseColor(t.Color, Colors.Black), t.RotationDegrees, t.PdfAnnotation is null));
                    break;
                case ImageElement img when img.Width > 0 && img.Height > 0 && note.Assets.TryGetValue(img.AssetId, out var bytes):
                    images.Add(new PreviewImage(new Rect(img.X, img.Y, img.Width, img.Height), bytes, img.RotationDegrees));
                    break;
            }
        }
        RenderedPage? pdf = null;
        string? problem = null;
        if (page.PdfBackground is { } bg)
        {
            (pdf, problem) = RenderPdfBackground(note, bg, page.Width, page.Height, engine, engineProblem, cache, tempDirectory, pixelBox);
        }
        return new PagePreviewModel
        {
            Width = page.Width, Height = page.Height, Strokes = strokes, Texts = texts, Images = images,
            PdfBackground = pdf, PdfProblem = problem,
        };
    }

    private static (RenderedPage?, string?) RenderPdfBackground(LoadedNote note, PdfBackgroundReference bg, double pageW, double pageH,
        IPdfEngine? engine, string? engineProblem, ThumbnailCache? cache, string tempDirectory, int pixelBox)
    {
        if (!note.Assets.TryGetValue(bg.AssetId, out var pdfBytes)) return (null, "PDF_ASSET_MISSING");
        var (w, h) = ThumbnailCache.Fit(pageW, pageH, Math.Min(pixelBox, ThumbnailCache.MaxSide));
        string key = ThumbnailCache.MakeKey(bg.AssetId, bg.PageIndex, w, h);
        if (cache?.TryGet(key) is { } hit) return (hit, null);
        if (engine is null) return (null, engineProblem ?? "ENGINE_NOT_FOUND");
        Directory.CreateDirectory(tempDirectory);
        string tmp = Path.Combine(tempDirectory, bg.AssetId + ".pdf");
        try
        {
            if (!File.Exists(tmp)) File.WriteAllBytes(tmp, pdfBytes);
            var page = engine.Render(tmp, bg.PageIndex, w, h);
            cache?.Put(key, page);
            return (page, null);
        }
        catch (EngineException ex) { return (null, ex.Code); }
        catch (IOException ex) { return (null, ex.GetType().Name); }
    }

    /// <summary>Keep at most <see cref="MaxPointsPerStroke"/> points, always keeping the first and last.</summary>
    internal static Point[] Thin(IReadOnlyList<InkSample> samples)
    {
        if (samples.Count <= MaxPointsPerStroke) return samples.Select(p => new Point(p.X, p.Y)).ToArray();
        var pts = new Point[MaxPointsPerStroke];
        for (int i = 0; i < MaxPointsPerStroke; i++)
        {
            var p = samples[(int)Math.Round(i * (samples.Count - 1) / (double)(MaxPointsPerStroke - 1))];
            pts[i] = new Point(p.X, p.Y);
        }
        return pts;
    }

    internal static Color ParseColor(string? value, Color fallback) =>
        value is not null && Color.TryParse(value, out var c) ? c : fallback;
}
