using System.Runtime.InteropServices;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using SkiaSharp;

namespace DuplexScanPDF.Collection;

/// <summary>S4.3c1 (C-D3): the settings panels' preview of one page with the watermark and the header / footer, drawn
/// from the same pieces the export uses (<see cref="Watermark.OnImage"/> and <see cref="HeaderFooter.PageOps"/>).
/// A preview only: what the export writes is checked by X1-X4, not by this picture.</summary>
public static class ExportPreview
{
    /// <summary>The page's size in points as the export shows it (PDF page size, or the picture at its own DPI),
    /// turned by the page's rotation.</summary>
    public static (double Width, double Height) DisplayedSize(PageItem item, IPdfEngine engine, AlgoOps? algo)
    {
        double w, h;
        if (item.Kind == "pdf")
        {
            var facts = engine.Inspect(item.Path);
            if (item.PdfPage < 0 || item.PdfPage >= facts.PageSizes.Count)
                throw new CollectionException("SOURCE_CHANGED", Path.GetFileName(item.Path));
            w = facts.PageSizes[item.PdfPage].Width;
            h = facts.PageSizes[item.PdfPage].Height;
        }
        else
        {
            var facts = ImageFactsReader.Read(item.Path, algo);
            w = facts.WidthPt;
            h = facts.HeightPt;
        }
        int rotation = (item.PageRotation % 360 + 360) % 360;
        return rotation is 90 or 270 ? (h, w) : (w, h);
    }

    /// <summary>A new picture: <paramref name="page"/> (the page as displayed, any pixel size) with the watermark in
    /// its centre and the header / footer of page <paramref name="pageNumber"/> (1-based) of
    /// <paramref name="total"/>. <paramref name="pageWidth"/> x <paramref name="pageHeight"/> is the page in points
    /// (<see cref="DisplayedSize"/>). Inactive settings draw nothing. A missing watermark picture throws
    /// WATERMARK_IMAGE_MISSING as the export does.</summary>
    public static SKBitmap Draw(SKBitmap page, double pageWidth, double pageHeight, WatermarkConfig? watermark,
        HeaderFooterConfig? headerFooter, int pageNumber, int total, string fileName = "", string date = "")
    {
        var result = watermark is { Active: true } ? Watermark.OnImage(page, watermark) : page.Copy(SKColorType.Bgra8888)
            ?? throw new CollectionException("BAD_ARGUMENT", "page picture");
        if (headerFooter is not { Active: true }) return result;
        var pictures = new List<(byte[] Bgra, int W, int H, double[] Rect)>();
        var ops = HeaderFooter.PageOps(headerFooter, pageNumber, total, pageWidth, pageHeight, (bgra, w, h, rect) =>
        {
            pictures.Add((bgra, w, h, rect));
            return new System.Text.Json.Nodes.JsonObject { ["Kind"] = "image" };
        }, fileName ?? "", string.IsNullOrEmpty(date) ? HeaderFooter.Today() : date);
        float sx = (float)(result.Width / pageWidth), sy = (float)(result.Height / pageHeight);
        using var canvas = new SKCanvas(result);
        canvas.Scale(sx, sy);
        foreach (var op in ops)
        {
            if ((string?)op!["Kind"] != "text") continue;
            var c = op["Color"]!.AsArray();
            using var paint = new SKPaint
            {
                IsAntialias = true,
                Color = new SKColor((byte)Math.Round((double)c[0]! * 255), (byte)Math.Round((double)c[1]! * 255), (byte)Math.Round((double)c[2]! * 255)),
            };
            using var font = new SKFont(TextOps.Typeface("Arial", ""), (float)(double)op["Size"]!);
            canvas.DrawText((string)op["Text"]!, (float)(double)op["X"]!, (float)(double)op["Y"]!, SKTextAlign.Left, font, paint);
        }
        foreach (var (bgra, w, h, rect) in pictures)
        {
            var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul);
            var handle = GCHandle.Alloc(bgra, GCHandleType.Pinned);
            try
            {
                using var image = SKImage.FromPixelCopy(info, handle.AddrOfPinnedObject(), w * 4);
                canvas.DrawImage(image, new SKRect((float)rect[0], (float)rect[1], (float)rect[2], (float)rect[3]),
                    new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
            }
            finally { handle.Free(); }
        }
        canvas.Flush();
        return result;
    }
}
