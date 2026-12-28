using DuplexScanPDF.Imaging;
using DuplexScanPDF.Notes.Engine;

namespace DuplexScanPDF.Shell.UI.Restore;

public enum ExportFormat { Png, Jpeg }

/// <summary>S4_8A_RESTORE_SPEC 4.5/6: saving restored documents. Images are named <c>&lt;source&gt;_doc&lt;n&gt;</c>;
/// a PDF has one page per document, each a JPEG (quality 90) on a page sized for 200 dpi, written by the engine's
/// pdf-build. Every file is new (<see cref="SafeOutput"/>); the source pictures are only ever read.</summary>
public static class RestoreExport
{
    public const double PdfDpi = 200;
    /// <summary>The engine's limit per image (BuildLimits.MaxImagePixels).</summary>
    public const long PdfMaxPixels = 20_000_000;

    public static List<string> SaveImages(IReadOnlyList<RgbaImage> docs, string folder, string sourceStem, ExportFormat format)
    {
        var saved = new List<string>();
        string ext = format == ExportFormat.Png ? ".png" : ".jpg";
        for (int i = 0; i < docs.Count; i++)
        {
            string path = SafeOutput.FreeName(folder, $"{sourceStem}_doc{i + 1}", ext);
            var doc = docs[i];
            SafeOutput.WriteNew(path, s => { if (format == ExportFormat.Png) ImageIo.EncodePng(doc, s); else ImageIo.EncodeJpeg(doc, s); });
            saved.Add(path);
        }
        return saved;
    }

    public static (string Path, PdfBuildResult Result) SavePdf(IPdfEngine engine, IReadOnlyList<RgbaImage> docs, string folder, string stem)
    {
        var pages = docs.Select(PdfPage).ToList();
        string path = SafeOutput.FreeName(folder, stem, ".pdf");
        return (path, engine.Build(pages, path));
    }

    internal static PdfBuildImage PdfPage(RgbaImage doc)
    {
        double wPt = doc.Width / PdfDpi * 72, hPt = doc.Height / PdfDpi * 72;
        double k = Math.Min(1, 14_400 / Math.Max(wPt, hPt));
        var img = doc;
        if ((long)doc.Width * doc.Height > PdfMaxPixels)
        {
            double s = Math.Sqrt((double)PdfMaxPixels / ((long)doc.Width * doc.Height));
            img = doc.Reduce((int)(Math.Max(doc.Width, doc.Height) * s), out _);
        }
        return new PdfBuildImage(ImageIo.EncodeJpeg(img), wPt * k, hPt * k);
    }
    internal static string SaveImage(RestoreComposite image, string folder, string stem, ExportFormat format,
        RestoreRetouchBudget budget, CancellationToken cancel,
        Action<RestoreComposite, Stream, ExportFormat, CancellationToken>? write = null)
    {
        cancel.ThrowIfCancellationRequested();
        string path = SafeOutput.FreeName(folder, stem, format == ExportFormat.Png ? ".png" : ".jpg");
        SafeOutput.WriteNew(path, stream =>
        {
            cancel.ThrowIfCancellationRequested();
            if (write is null) ImageIo.Encode(image, stream, format, image.Width, image.Height, budget, cancel);
            else write(image, stream, format, cancel);
            // After the callback returns the file is allowed to flush and publish.
            cancel.ThrowIfCancellationRequested();
        });
        return path;
    }

    internal static string SavePdf(IPdfEngine engine, IReadOnlyList<RestoreComposite> docs, string folder, string stem,
        RestoreRetouchBudget budget, CancellationToken cancel)
    {
        var pages = new List<PdfBuildImage>();
        var pageLeases = new List<IDisposable>();
        try
        {
            foreach (var image in docs)
            {
                cancel.ThrowIfCancellationRequested();
                double wPt = image.Width / PdfDpi * 72, hPt = image.Height / PdfDpi * 72;
                double k = Math.Min(1, 14_400 / Math.Max(wPt, hPt));
                long pixels = (long)image.Width * image.Height;
                int side = Math.Max(image.Width, image.Height);
                if (pixels > PdfMaxPixels) side = Math.Max(1, (int)(side * Math.Sqrt((double)PdfMaxPixels / pixels)));
                var (w, h) = RestoreComposite.ScaledSize(image.Width, image.Height, side);
                using var stream = new PdfPageBuffer(budget);
                ImageIo.Encode(image, stream, ExportFormat.Jpeg, w, h, budget, cancel);
                pageLeases.Add(budget.Reserve(stream.Length + 256));
                pages.Add(new(stream.ToArray(), wPt * k, hPt * k));
            }
            string path = SafeOutput.FreeName(folder, stem, ".pdf");
            cancel.ThrowIfCancellationRequested();
            engine.Build(pages, path); // Once sent, this file is counted if Build succeeds.
            return path;
        }
        finally { foreach (var lease in pageLeases) lease.Dispose(); }
    }

    private sealed class PdfPageBuffer(RestoreRetouchBudget budget) : MemoryStream
    {
        private IDisposable? _capacity;

        private void Ensure(int add)
        {
            int needed = checked((int)Position + add);
            if (needed <= Capacity) return;
            int capacity = Math.Max(needed, Math.Max(4096, Capacity * 2));
            var lease = budget.Reserve(capacity);
            try { Capacity = capacity; }
            catch { lease.Dispose(); throw; }
            _capacity?.Dispose();
            _capacity = lease;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Ensure(count);
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            Ensure(buffer.Length);
            base.Write(buffer);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _capacity?.Dispose();
            base.Dispose(disposing);
        }
    }
}
