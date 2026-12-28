using System.Security.Cryptography;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Shell.UI.Restore;

namespace DuplexScanPDF.Imaging.Tests;

/// <summary>I9 (sources unchanged, never overwrite, safe write), I10 (oversize or damaged pictures refused) and E1
/// (pdf-build through the real engine, checked with Inspect). S4_8A_RESTORE_SPEC 7.1.</summary>
internal static class ExportTests
{
    private static string NewDir(string name)
    {
        string d = Path.Combine(Path.GetTempPath(), "LeafStudio-test-imaging-" + name + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(d);
        return d;
    }

    private static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    internal static RgbaImage Pattern(int w, int h)
    {
        var img = new RgbaImage(w, h);
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int i = (y * w + x) * 4;
            img.Data[i] = (byte)(x * 255 / w); img.Data[i + 1] = (byte)(y * 255 / h); img.Data[i + 2] = (byte)((x ^ y) & 255); img.Data[i + 3] = 255;
        }
        return img;
    }

    private static T Throws<T>(Action a, string what) where T : Exception
    {
        try { a(); }
        catch (T ex) { return ex; }
        catch (Exception ex) { throw new InvalidOperationException($"Expected {typeof(T).Name}: {what}; got {ex.GetType().Name} {ex.Message}"); }
        throw new InvalidOperationException($"Expected {typeof(T).Name}: {what}; nothing thrown");
    }

    private static bool NoTemp(string folder) => !Directory.EnumerateFiles(folder, "*.tmp").Any();

    internal static void I9()
    {
        string dir = NewDir("i9");
        try
        {
            // A source picture: read only.
            string src = Path.Combine(dir, "photo.png");
            using (var f = File.Create(src)) ImageIo.EncodePng(Pattern(320, 200), f);
            string before = Sha(src);
            var decoded = ImageIo.Decode(src);
            Program.True(decoded.Data.AsSpan().SequenceEqual(Pattern(320, 200).Data), "PNG round trip is exact");
            var docs = new[] { Lighting.Repair(decoded, LightMode.Auto), Pattern(100, 140) };

            var first = RestoreExport.SaveImages(docs, dir, "photo", ExportFormat.Png);
            Program.True(first.Select(Path.GetFileName).SequenceEqual(["photo_doc1.png", "photo_doc2.png"]), "names <source>_doc<n>: " + string.Join(",", first.Select(Path.GetFileName)));
            string firstSha = Sha(first[0]);
            var second = RestoreExport.SaveImages(docs, dir, "photo", ExportFormat.Jpeg);
            var third = RestoreExport.SaveImages(docs, dir, "photo", ExportFormat.Png);
            Program.True(third.Select(Path.GetFileName).SequenceEqual(["photo_doc1 (2).png", "photo_doc2 (2).png"]), "taken names get (2): " + string.Join(",", third.Select(Path.GetFileName)));
            Program.True(Sha(first[0]) == firstSha, "earlier export not overwritten");
            Program.True(ImageIo.Decode(second[0]).Width == docs[0].Width, "JPEG export readable");

            // Failure in the middle of writing: no target, no temporary file.
            string failing = Path.Combine(dir, "broken.png");
            Throws<IOException>(() => SafeOutput.WriteNew(failing, s => { s.Write(new byte[1000]); throw new IOException("disk full (simulated)"); }), "write failure surfaces");
            Program.True(!File.Exists(failing), "no half-written file");
            Program.True(NoTemp(dir), "no temporary file left after a failure");

            // WriteNew refuses an existing file and leaves it as it was.
            Throws<IOException>(() => SafeOutput.WriteNew(first[1], s => s.WriteByte(0)), "existing file refused");
            Program.True(Sha(first[0]) == firstSha && NoTemp(dir), "existing file unchanged");

            Program.True(Sha(src) == before, "source picture unchanged (SHA-256)");
            Program.Measurements["i9_files_written"] = first.Count + second.Count + third.Count;
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private static byte[] WithOrientation(byte[] jpeg, ushort orientation)
    {
        byte[] tiff = [0x49, 0x49, 0x2A, 0, 8, 0, 0, 0, 1, 0, 0x12, 0x01, 3, 0, 1, 0, 0, 0, (byte)orientation, 0, 0, 0, 0, 0, 0, 0];
        byte[] exif = [.. "Exif\0\0"u8, .. tiff];
        int len = exif.Length + 2;
        byte[] app1 = [0xFF, 0xE1, (byte)(len >> 8), (byte)len, .. exif];
        return [.. jpeg.AsSpan(0, 2), .. app1, .. jpeg.AsSpan(2)];
    }

    internal static void I10()
    {
        string dir = NewDir("i10");
        try
        {
            var problems = new List<string>();
            void Expect(string what, string code, Action a)
            {
                try { a(); problems.Add($"{what}: accepted"); }
                catch (ImageReadException ex) when (ex.Code == code) { }
                catch (ImageTooLargeException) when (code == "IMAGE_TOO_LARGE") { }
                catch (Exception ex) { problems.Add($"{what}: {ex.GetType().Name} {ex.Message}"); }
            }
            // A valid PNG header claiming 20,000 x 20,000 pixels (400 M): refused from the header, nothing allocated.
            using var ms = new MemoryStream();
            ImageIo.EncodePng(Pattern(8, 8), ms);
            byte[] png = ms.ToArray();
            byte[] huge = (byte[])png.Clone();
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(huge.AsSpan(16), 20_000);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(huge.AsSpan(20), 20_000);
            FixCrc(huge, 12, 17);
            long mem = GC.GetTotalAllocatedBytes(precise: true);
            Expect("400 M pixel PNG header", "IMAGE_TOO_LARGE", () => ImageIo.Decode(huge));
            long used = GC.GetTotalAllocatedBytes(precise: true) - mem;
            if (used > 50_000_000) problems.Add($"oversize refusal allocated {used / 1e6:0} MB");

            byte[] jpeg = ImageIo.EncodeJpeg(Pattern(400, 300));
            Expect("cut-off JPEG", "IMAGE_CORRUPT", () => ImageIo.Decode(jpeg.AsSpan(0, jpeg.Length / 2).ToArray()));
            Expect("cut-off PNG", "IMAGE_CORRUPT", () => ImageIo.Decode(png.AsSpan(0, png.Length - 20).ToArray()));
            var rnd = new Random(10);
            byte[] noise = new byte[50_000];
            rnd.NextBytes(noise);
            Expect("random bytes", "IMAGE_CORRUPT", () => ImageIo.Decode(noise));
            Expect("empty", "IMAGE_CORRUPT", () => ImageIo.Decode([]));
            byte[] bmp = [0x42, 0x4D, 0x3A, 0, 0, 0, 0, 0, 0, 0, 0x36, 0, 0, 0, 0x28, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0x18, 0, 0, 0, 0, 0, 4, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0];
            Expect("BMP (not JPEG/PNG/WebP)", "FORMAT_UNSUPPORTED", () => ImageIo.Decode(bmp));
            string big = Path.Combine(dir, "big.jpg");
            using (var f = new FileStream(big, FileMode.CreateNew)) f.SetLength(ImageIo.MaxFileBytes + 1);
            Expect("file over 200 MB", "IMAGE_FILE_TOO_LARGE", () => ImageIo.Decode(big));
            Expect("missing file", "SOURCE_NOT_FOUND", () => ImageIo.Decode(Path.Combine(dir, "none.jpg")));

            // The good cases still work: EXIF orientation 6 turns 400 x 300 into 300 x 400.
            var turned = ImageIo.Decode(WithOrientation(jpeg, 6));
            if (turned.Width != 300 || turned.Height != 400) problems.Add($"EXIF 6 gave {turned.Width}x{turned.Height}");
            // WebP (added 2026-11-16: pictures saved from the web are often WebP named .png) is read by its content,
            // whatever the file is called; a cut-off WebP is refused like the others.
            var pattern = Pattern(400, 300);
            byte[] webp;
            using (var sk = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(400, 300, SkiaSharp.SKColorType.Rgba8888, SkiaSharp.SKAlphaType.Unpremul)))
            {
                System.Runtime.InteropServices.Marshal.Copy(pattern.Data, 0, sk.GetPixels(), pattern.Data.Length);
                using var data = sk.Encode(SkiaSharp.SKEncodedImageFormat.Webp, 100);
                webp = data.ToArray();
            }
            string webpAsPng = Path.Combine(dir, "saved-from-web.png");
            File.WriteAllBytes(webpAsPng, webp);
            var w = ImageIo.Decode(webpAsPng);
            if (w.Width != 400 || w.Height != 300) problems.Add($"WebP named .png gave {w.Width}x{w.Height}");
            else
            {
                double diff = 0;
                for (int i = 0; i < w.Data.Length; i += 4) diff += Math.Abs(w.Data[i] - pattern.Data[i]) + Math.Abs(w.Data[i + 1] - pattern.Data[i + 1]) + Math.Abs(w.Data[i + 2] - pattern.Data[i + 2]);
                diff /= w.Width * w.Height * 3.0;
                if (diff > 3) problems.Add($"WebP pixels differ by {diff:0.0} on average");
            }
            Expect("cut-off WebP", "IMAGE_CORRUPT", () => ImageIo.Decode(webp.AsSpan(0, webp.Length / 2).ToArray()));
            Program.Measurements["i10_cases"] = 11;
            Program.True(problems.Count == 0, string.Join("; ", problems));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private static void FixCrc(byte[] png, int typeOffset, int length)
    {
        uint crc = 0xFFFFFFFF;
        for (int i = typeOffset; i < typeOffset + length; i++)
        {
            crc ^= png[i];
            for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
        }
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(typeOffset + length), crc ^ 0xFFFFFFFF);
    }

    internal static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "engine", "engine.lock.json")) && Directory.Exists(Path.Combine(d.FullName, "notes")))
                return d.FullName;
        throw new DirectoryNotFoundException("DuplexScanPDF repo root not found.");
    }

    /// <summary>E1: two restored documents into one PDF through the real engine; Inspect reads back 2 pages of the
    /// 200 dpi sizes; a second export to the same name is refused and leaves the first file as it was.</summary>
    internal static void E1()
    {
        string repo = RepoRoot();
        string worker = Program.EnginePath ?? Path.Combine(repo, "engine", "bin", EngineLock.WorkerExe);
        string lockPath = Path.Combine(repo, "engine", "engine.lock.json");
        string dir = NewDir("e1"), ws = NewDir("e1-ws");
        try
        {
            var docs = new[] { Pattern(1654, 2339), Pattern(1200, 800) };
            using var engine = new DspEngineWorker(worker, lockPath, ws);
            var (path, result) = RestoreExport.SavePdf(engine, docs, dir, "photo_restored");
            Program.True(Path.GetFileName(path) == "photo_restored.pdf", "PDF name " + Path.GetFileName(path));
            Program.True(result.Pages == 2 && Sha(path) == result.Sha256, "engine reply matches the file");
            var facts = engine.Inspect(path);
            Program.True(facts.Pages == 2, $"PDF pages {facts.Pages}");
            for (int i = 0; i < 2; i++)
            {
                double w = docs[i].Width / 200.0 * 72, h = docs[i].Height / 200.0 * 72;
                var s = facts.PageSizes[i];
                Program.True(Math.Abs(s.Width - w) < 0.5 && Math.Abs(s.Height - h) < 0.5, $"page {i + 1} {s.Width:0.0}x{s.Height:0.0} pt, want {w:0.0}x{h:0.0}");
            }
            string sha = Sha(path);
            var ex = Throws<EngineException>(() => engine.Build([RestoreExport.PdfPage(docs[1])], path), "existing PDF refused");
            Program.True(ex.Code == "DESTINATION_EXISTS" && Sha(path) == sha, "existing PDF unchanged");
            var (again, _) = RestoreExport.SavePdf(engine, docs, dir, "photo_restored");
            Program.True(Path.GetFileName(again) == "photo_restored (2).pdf" && Sha(path) == sha, "second export gets (2)");
            Program.True(NoTemp(dir), "no temporary file left");
            Program.Measurements["e1_pdf_bytes"] = result.Size;
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
            try { Directory.Delete(ws, recursive: true); } catch (IOException) { }
        }
    }
}
