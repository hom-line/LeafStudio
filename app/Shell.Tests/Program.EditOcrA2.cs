using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Collection;
using DuplexScanPDF.Shell.UI.Edit;
using DuplexScanPDF.Shell.UI.Repair;
using DuplexScanPDF.Shell.UI.Workspace;
using SkiaSharp;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    private static void T169EditOcrImageBudget()
    {
        if (Worker46c() is null) throw new InvalidOperationException("BLOCKED_DEPENDENCY: engine worker");
        using var engine = Engine46c("edit-ocr-budget");
        string dir = NewDir("edit-ocr-budget");
        string Text(string key) => ShellText.Get(ShellText.En, key);
        using var shared = new CollectionViewModel(Text, () => engine, () => null, () => null, null);
        using var repair = new RepairViewModel(shared, Text, () => engine, () => null, () => null, null);
        using var vm = new EditViewModel(shared, repair, Text);
        var fake = new RestoreOcrFake(OcrLabel("eng"));
        vm.PageOcr = fake;
        var attempted = new List<int>();
        var preparedSizes = new List<(int Width, int Height)>();
        SKSizeI sentSize = default;
        int sentBytes = 0;
        OcrImageBudget? budget = null;
        fake.Run = (png, _, _) =>
        {
            using var codec = SKCodec.Create(new MemoryStream(png));
            sentSize = codec.Info.Size;
            sentBytes = png.Length;
            return EditLines("read");
        };

        string png = Path.Combine(dir, "12mp.png"), jpeg = Path.Combine(dir, "12mp.jpg");
        using (var bitmap = new SKBitmap(4000, 3000))
        {
            bitmap.Erase(SKColors.White);
            using (var file = File.Create(png))
                True(bitmap.Encode(file, SKEncodedImageFormat.Png, 100), "12 MP PNG");
            using (var file = File.Create(jpeg))
                True(bitmap.Encode(file, SKEncodedImageFormat.Jpeg, 95), "12 MP JPEG");
        }
        string tiff = WriteOcrTiff(dir, "12mp.tif", 4000, 3000);
        string largerTiff = WriteOcrTiff(dir, "12.71mp.tif", 4100, 3100);
        string a4 = TextPdf46c(engine, dir, "a4.pdf", (595.28, 841.89, "A4", 0));

        foreach (var (name, path, kind) in new[]
                 { ("png", png, "image"), ("jpeg", jpeg, "image"), ("tiff", tiff, "image"),
                   ("large_tiff", largerTiff, "image"), ("a4", a4, "pdf") })
        {
            RunPage(name, path, kind);
            True(attempted.SequenceEqual([2000]), name + " completed on the first preparation");
            Eq(1, fake.Calls, name + " sent exactly once: " + vm.Status);
            int longSide = Math.Max(sentSize.Width, sentSize.Height);
            True(longSide is > 0 and <= 2000, name + " has a valid bounded image");
            if (kind == "pdf") NearValue(2000, longSide, 1, "A4 whole-page render long side");
        }

        string noise = Path.Combine(dir, "noise.png");
        using (var bitmap = new SKBitmap(new SKImageInfo(3464, 3464, SKColorType.Bgra8888, SKAlphaType.Opaque)))
        {
            var random = new Random(481602);
            var row = new byte[bitmap.RowBytes];
            for (int y = 0; y < bitmap.Height; y++)
            {
                random.NextBytes(row);
                for (int x = 3; x < row.Length; x += 4) row[x] = 255;
                Marshal.Copy(row, 0, bitmap.GetPixels() + y * bitmap.RowBytes, row.Length);
            }
            using var file = File.Create(noise);
            True(bitmap.Encode(file, SKEncodedImageFormat.Png, 100), "high-entropy square PNG");
        }

        RunPage("retry", noise, "image");
        True(attempted.SequenceEqual([2000, 1600]), "real encoding limit triggers only one retry");
        True(preparedSizes.SequenceEqual([(2000, 2000), (1600, 1600)]), "the retry prepares a reduced image");
        Eq(1, fake.Calls, "1600 px retry sent exactly once: " + vm.Status);
        Eq(new SKSizeI(1600, 1600), sentSize, "only the smaller PNG was sent");

        RunPage("both_limits", noise, "image", forceLimit: true);
        True(attempted.SequenceEqual([2000, 1600]), "two bounded attempts before refusing");
        Eq(0, fake.Calls, "both encodes exceeding capacity send nothing");
        Eq(Text("edit.ocr.limit"), vm.Status, "limit reported");

        void RunPage(string name, string path, string kind, bool forceLimit = false)
        {
            fake.Calls = sentBytes = 0;
            sentSize = default;
            budget = null;
            attempted.Clear();
            preparedSizes.Clear();
            vm.Document.Load([new(name, kind, path)], []);
            vm.WriteRecognitionPng = (image, output, side, token) =>
            {
                budget = image.Budget;
                attempted.Add(side);
                preparedSizes.Add((image.Width, image.Height));
                if (forceLimit)
                {
                    Span<byte> chunk = stackalloc byte[4096];
                    chunk.Clear();
                    while (true) output.Write(chunk);
                }
                PagePixels.EncodeOcrPng(image, output, side, token);
            };
            var clock = Stopwatch.StartNew();
            Wait(vm.RecognizePage());
            True(budget is { PeakWorkBytes: > 0 and <= 48L * 1024 * 1024,
                PeakPngBytes: > 0 and <= 16 * 1024 * 1024 }, name + " stayed within both measured byte budgets: " + vm.Status);
            Measurements["t169_budget_" + name] = new
            {
                attempts = attempted.ToArray(), sent = fake.Calls, width = sentSize.Width, height = sentSize.Height,
                sent_bytes = sentBytes, work_peak_bytes = budget!.PeakWorkBytes, png_peak_bytes = budget.PeakPngBytes,
                elapsed_ms = clock.Elapsed.TotalMilliseconds,
            };
        }
    }

    private static string WriteOcrTiff(string dir, string name, int width, int height)
    {
        // A first-frame, uncompressed 8-bit grayscale TIFF with bounded strips.
        const int RowsPerStrip = 32, Tags = 10;
        int strips = (height + RowsPerStrip - 1) / RowsPerStrip;
        int offsets = 8 + 2 + Tags * 12 + 4, counts = offsets + strips * 4, pixels = counts + strips * 4;
        string path = Path.Combine(dir, name);
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("II"u8);
        writer.Write((ushort)42);
        writer.Write(8);
        writer.Write((ushort)Tags);
        Tag(256, 4, 1, width);
        Tag(257, 4, 1, height);
        Tag(258, 3, 1, 8);
        Tag(259, 3, 1, 1);
        Tag(262, 3, 1, 1);
        Tag(273, 4, strips, offsets);
        Tag(277, 3, 1, 1);
        Tag(278, 4, 1, RowsPerStrip);
        Tag(279, 4, strips, counts);
        Tag(284, 3, 1, 1);
        writer.Write(0);
        for (int strip = 0; strip < strips; strip++) writer.Write(pixels + strip * RowsPerStrip * width);
        for (int strip = 0; strip < strips; strip++) writer.Write(Math.Min(RowsPerStrip, height - strip * RowsPerStrip) * width);
        var row = new byte[width];
        Array.Fill(row, (byte)255);
        for (int y = 0; y < height; y++) writer.Write(row);
        return path;

        void Tag(ushort tag, ushort type, int count, int value)
        {
            writer.Write(tag);
            writer.Write(type);
            writer.Write(count);
            writer.Write(value);
        }
    }

    private static void T169EditOcrSearchLayerExport()
    {
        if (Worker46c() is null) throw new InvalidOperationException("BLOCKED_DEPENDENCY: engine worker");
        using var engine = Engine46c("edit-ocr-export");
        string dir = NewDir("edit-ocr-export");
        string image = EditOcrPicture(dir);
        const string original = "original PDF text", added = "reviewed scan", rejected = "unused duplicate";
        string pdf = TextPdf46c(engine, dir, "original.pdf", (595.28, 841.89, original, 0));
        byte[] sourceHash = SHA256.HashData(File.ReadAllBytes(pdf));
        string Text(string key) => ShellText.Get(ShellText.Zh, key);
        using var shared = new CollectionViewModel(Text, () => engine, () => null, () => null, null);
        using var repair = new RepairViewModel(shared, Text, () => engine, () => null, () => null, null);
        using var vm = new EditViewModel(shared, repair, Text);
        var fake = new RestoreOcrFake(OcrLabel("eng")) { Run = (_, _, _) => EditLines(added) };
        vm.PageOcr = fake;
        vm.Document.Load([new("scan", "image", image), new("text", "pdf", pdf)], []);
        shared.SetOutput(dir, "exported.pdf");
        Wait(vm.RecognizePage());
        Wait(vm.AcceptPageOcr());
        Eq(added, vm.AcceptedOcrLines.Single().Text, "image's reviewed text was fixed");

        vm.Document.SetCurrentPage(2);
        fake.Run = (_, _, _) => EditLines(rejected);
        Wait(vm.RecognizePage());
        Wait(vm.AcceptPageOcr());
        Eq(Text("edit.ocr.has_text"), vm.Status, "native text rejects a duplicate layer");
        True(!vm.Document.OcrLayers.ContainsKey("text"), "text page has no fixed layer");
        Wait(vm.ExportEditedDocument());
        var exported = shared.LastExport ?? throw new InvalidOperationException("real export failed: " + shared.Status);
        string scanText = engine.PageText(exported.Path, 0);
        string pdfText = engine.PageText(exported.Path, 1);
        True(scanText.Contains(added, StringComparison.Ordinal), "the PDF's image page contains the reviewed line: " + scanText);
        True(pdfText.Contains(original, StringComparison.Ordinal) && !pdfText.Contains(rejected, StringComparison.Ordinal),
            "the PDF's second page retains the original text without the refused layer: " + pdfText);
        string reason = string.Format(Text("edit.ocr.skipped_page"), 2, Text("edit.ocr.has_text"));
        Eq(string.Format(Text("edit.ocr.export_skipped"), reason), vm.Status, "summary gives the output page and why it was skipped");
        True(sourceHash.SequenceEqual(SHA256.HashData(File.ReadAllBytes(pdf))), "source PDF SHA-256 is unchanged");

        // Changing only source metadata invalidates the fixed image layer even if its view used the cached version.
        File.SetLastWriteTimeUtc(image, File.GetLastWriteTimeUtc(image).AddSeconds(5));
        shared.SetOutput(dir, "stale.pdf");
        Wait(vm.ExportEditedDocument());
        Eq(Text("edit.ocr.export_stale"), vm.Status, "export refreshed the source stamp before writing");
        True(ReferenceEquals(exported, shared.LastExport) && !File.Exists(Path.Combine(dir, "stale.pdf")), "stale layer blocked a second export");
        Measurements["t169_export"] = new { image_text = scanText.Trim(), pdf_text = pdfText.Trim(), skipped_page = 2,
            source_sha256 = Convert.ToHexString(sourceHash), stale_export_blocked = true };
    }
}
