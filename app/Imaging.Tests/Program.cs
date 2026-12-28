// S4.8a tests (S4_8A_RESTORE_SPEC 7.1): the restore mode's image algorithms on 40 synthetic photos whose answers are
// known. Thresholds are the spec's and are written before the implementation; they are not to be loosened.
//   DuplexScanPDF.Imaging.Tests [--evidence <dir>] [--only I4] [--dump <dir>]
//   DuplexScanPDF.Imaging.Tests --detect <picture> [--out <overlay.png>]   (prints the outlines found; no test)
using System.Diagnostics;
using System.Buffers.Binary;
using System.Text.Json;
using DuplexScanPDF.Imaging;

namespace DuplexScanPDF.Imaging.Tests;

internal static class Program
{
    internal const int SceneCount = 40;
    private static readonly List<(string Name, string Result, string Detail)> Results = [];
    internal static readonly Dictionary<string, object> Measurements = [];
    internal static string? Dump;

    private static int Main(string[] args)
    {
        if (Arg(args, "--s51a-fake-worker") is { } fakeLog) return FakeWorker(fakeLog);
        string? evidence = Arg(args, "--evidence");
        string? only = Arg(args, "--only");
        Dump = Arg(args, "--dump");
        EnginePath = Arg(args, "--engine");
        BackgroundTests.ModelDirectory = Arg(args, "--bg-models") ?? DuplexScanPDF.Dsp.BgModel.LocateDirectory();
        BackgroundTests.WorkDirectory = Arg(args, "--bg-work") ?? Path.Combine(Path.GetTempPath(), "LeafStudio-test-imaging-bg-" + Guid.NewGuid().ToString("N"));
        if (Arg(args, "--detect") is { } probe) return Probe.Detect(probe, Arg(args, "--out"));
        if (Dump is not null) Directory.CreateDirectory(Dump);
        var tests = new (string Name, Action Body)[]
        {
            ("S51A-JPEG-Pillow-byte-match", S51aJpegTests.ComparePillow),
            ("S51A-RGB-Pillow-stages", S51aJpegTests.CompareRgbStages),
            ("S51A-Skia-Pillow-decode", S51aDecodeTests.CompareSkiaPixels),
            ("S51A-production-reader", S51aDecodeTests.CompareProductionReader),
            ("S51A-TIFF-Pillow-parity", S51aTiffTests.ComparePillow),
            ("S51A-image-page-Pillow-parity", S51aPageTests.ComparePillow),
            ("S51A-image-pixel-limit", S51aPageTests.PixelLimit),
            ("S51A-no-Python-commands", S51aNoPythonTests.EnhanceAndImageLoad),
            ("I1-I3-detect-documents", DetectTests.I1to3),
            ("I4-rectify-markers", PerspectiveTests.I4Markers),
            ("I5-rectify-aspect", PerspectiveTests.I5Aspect),
            ("I6-lighting-even-paper", LightingTests.I6),
            ("I7-lighting-keeps-contrast", LightingTests.I7),
            ("I8-exif-orientation", ExifTests.I8),
            ("I9-export-safe-write", ExportTests.I9),
            ("I10-refuse-bad-images", ExportTests.I10),
            ("I11-close-up-page-past-edge", DetectTests.I11CloseUps),
            ("E1-engine-build-pdf", ExportTests.E1),
            ("P1-speed-12mp", SpeedTests.P1),
            ("I12-region-repair-quality", RegionRepairTests.I12),
            ("I13-region-repair-edges-and-cancellation", RegionRepairTests.I13),
            ("P2-region-repair-12mp", RegionRepairTests.P2),
            ("I14-edit-repair-patches", EditRepairPatchTests.I14),
            ("I15-camera-contract", CameraTests.I15),
            ("I16-white-booklet-outline", RealPhotoTests.I16),
            ("I17-white-booklet-clear", RealPhotoTests.I17),
            ("I18-straighten-large-document", RealPhotoTests.I18),
            ("I19-tilted-booklet-outline", RealPhotoTests.I19),
            ("I20-camera-sequence-outlines", AutoCaptureTests.I20),
            ("I21-camera-sequence-stability", AutoCaptureTests.I21),
            ("I22-camera-sequence-sharpness", AutoCaptureTests.I22),
            ("I23-camera-sequence-clear", AutoCaptureTests.I23),
            ("I24-camera-page-change", AutoCaptureTests.I24),
            ("I25-background-synthetic", BackgroundTests.I25),
            ("I26-background-mask-edit-and-png", BackgroundTests.I26),
            ("I27-background-performance", BackgroundTests.I27),
            ("I28-background-real-photo", BackgroundTests.I28),
        };
        foreach (var (name, body) in tests)
        {
            if (only is not null && !name.StartsWith(only, StringComparison.OrdinalIgnoreCase)) continue;
            if (name.StartsWith("I27-", StringComparison.Ordinal) && !string.Equals(only, "I27", StringComparison.OrdinalIgnoreCase)) continue;
            var sw = Stopwatch.StartNew();
            try
            {
                body();
                Results.Add((name, "PASS", $"{sw.Elapsed.TotalSeconds:0.000}s"));
                Console.WriteLine($"PASS {name} ({sw.Elapsed.TotalSeconds:0.000}s)");
            }
            catch (BackgroundTests.ModelUnavailableException ex)
            {
                Results.Add((name, "BLOCKED_DEPENDENCY", ex.Message));
                Console.WriteLine($"BLOCKED_DEPENDENCY {name}: {ex.Message}");
            }
            catch (Exception ex)
            {
                Results.Add((name, "FAIL", ex.Message));
                Console.WriteLine($"FAIL {name}: {ex.Message}");
            }
        }
        int failed = Results.Count(r => r.Result == "FAIL");
        int passed = Results.Count(r => r.Result == "PASS");
        int blocked = Results.Count - passed - failed;
        Console.WriteLine($"IMAGING TESTS: {passed} passed, {failed} failed" + (blocked == 0 ? "" : $", {blocked} blocked"));
        foreach (var kv in Measurements.OrderBy(k => k.Key)) Console.WriteLine($"  {kv.Key} = {JsonSerializer.Serialize(kv.Value)}");
        if (evidence is not null)
        {
            Directory.CreateDirectory(evidence);
            File.WriteAllLines(Path.Combine(evidence, "imaging_results.txt"), Results.Select(r => $"{r.Result}\t{r.Name}\t{r.Detail}"));
            File.WriteAllText(Path.Combine(evidence, "imaging_measurements.json"),
                JsonSerializer.Serialize(Measurements, new JsonSerializerOptions { WriteIndented = true }));
        }
        return failed == 0 ? 0 : 1;
    }

    private static int FakeWorker(string log)
    {
        using Stream input = Console.OpenStandardInput(), output = Console.OpenStandardOutput();
        while (true)
        {
            byte[] header = new byte[4];
            try { input.ReadExactly(header); }
            catch (EndOfStreamException) { return 0; }
            int length = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (length is < 1 or > 4_194_304) return 2;
            byte[] body = new byte[length];
            input.ReadExactly(body);
            using var request = JsonDocument.Parse(body);
            string command = request.RootElement.GetProperty("Command").GetString() ?? "";
            File.AppendAllText(log, command + "\n");
            byte[] reply = JsonSerializer.SerializeToUtf8Bytes(new
            {
                version = 2,
                id = request.RootElement.GetProperty("Id").GetInt64(),
                status = "ERROR",
                code = "UNEXPECTED_CALL"
            });
            BinaryPrimitives.WriteInt32LittleEndian(header, reply.Length);
            output.Write(header);
            output.Write(reply);
            output.Flush();
        }
    }

    /// <summary>--engine: DspEngine.Worker.exe for E1 (default engine\bin of the repo).</summary>
    internal static string? EnginePath;

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    internal static void True(bool ok, string what)
    {
        if (!ok) throw new InvalidOperationException("Expected: " + what);
    }

    internal static double Percentile(IReadOnlyList<double> values, double p)
    {
        var s = values.OrderBy(v => v).ToArray();
        if (s.Length == 0) return double.NaN;
        double idx = p * (s.Length - 1);
        int lo = (int)Math.Floor(idx), hi = (int)Math.Ceiling(idx);
        return s[lo] + (s[hi] - s[lo]) * (idx - lo);
    }

    private static readonly Dictionary<int, Synthetic.Scene> Cache = [];
    internal static Synthetic.Scene Scene(int seed)
    {
        lock (Cache)
        {
            if (!Cache.TryGetValue(seed, out var s)) Cache[seed] = s = Synthetic.Make(seed);
            return s;
        }
    }
}

internal static class PerspectiveTests
{
    /// <summary>How well a quad rectifies the document <paramref name="doc"/>: mean distance of the nine markers from
    /// where they belong in the output, as a fraction of the output width; and the output aspect error.</summary>
    internal static (double MarkerError, double AspectError) Rectify(Synthetic.Scene scene, Synthetic.Doc doc, Quad quad)
    {
        var centre = new Pt(scene.Image.Width / 2.0, scene.Image.Height / 2.0);
        var (w, h) = Perspective.OutputSize(quad, centre);
        var outToSrc = Perspective.OutputToSource(quad, w, h);
        var srcToOut = Homography.Map(quad.Corners, [new(0, 0), new(w, 0), new(w, h), new(0, h)]);
        _ = outToSrc;
        double sum = 0;
        var markers = doc.Page.Markers;
        foreach (var m in markers)
        {
            var r = srcToOut.Apply(doc.PageToImage.Apply(m));
            var want = new Pt(m.X * w / doc.Page.Width, m.Y * h / doc.Page.Height);
            sum += Pt.Distance(r, want) / w;
        }
        double aspect = (double)w / h / (doc.Page.Width / doc.Page.Height);
        return (sum / markers.Length, Math.Abs(aspect - 1));
    }

    /// <summary>I4 with the true corners (step 1; step 3 repeats it with detected corners): mean marker error <= 1%.</summary>
    internal static void I4Markers()
    {
        var errors = new List<double>();
        for (int s = 0; s < Program.SceneCount; s++)
        {
            var scene = Program.Scene(s);
            foreach (var d in scene.Docs) errors.Add(Rectify(scene, d, d.Corners).MarkerError);
        }
        double mean = errors.Average();
        Program.Measurements["i4_true_corners_marker_error_mean"] = Math.Round(mean, 5);
        Program.True(mean <= 0.01, $"mean marker error {mean:P2} <= 1% (true corners)");
    }

    /// <summary>I5 with the true corners: every aspect error <= 3%.</summary>
    internal static void I5Aspect()
    {
        var errors = new List<double>();
        for (int s = 0; s < Program.SceneCount; s++)
        {
            var scene = Program.Scene(s);
            foreach (var d in scene.Docs) errors.Add(Rectify(scene, d, d.Corners).AspectError);
        }
        Program.Measurements["i5_true_corners_aspect_error_max"] = Math.Round(errors.Max(), 5);
        Program.Measurements["i5_true_corners_aspect_error_median"] = Math.Round(Program.Percentile(errors, 0.5), 5);
        Program.True(errors.Max() <= 0.03, $"largest aspect error {errors.Max():P2} <= 3% (true corners)");
        // The warp itself: corners of the output land on the quad's corners.
        var scene0 = Program.Scene(0);
        var q = scene0.Docs[0].Corners;
        var outImg = Perspective.Warp(scene0.Image, q, 300, 400);
        Program.True(outImg.Width == 300 && outImg.Height == 400, "warp output size");
        bool threw = false;
        try { Perspective.Warp(scene0.Image, new Quad(q.TopLeft, q.BottomRight, q.TopRight, q.BottomLeft), 10, 10); }
        catch (ArgumentException) { threw = true; }
        Program.True(threw, "a crossed quadrilateral is refused");
    }
}

internal static class ExifTests
{
    internal static byte[] Jpeg(int orientation, bool littleEndian)
    {
        var tiff = new List<byte>();
        void U16(int v) { if (littleEndian) { tiff.Add((byte)v); tiff.Add((byte)(v >> 8)); } else { tiff.Add((byte)(v >> 8)); tiff.Add((byte)v); } }
        void U32(int v) { if (littleEndian) { U16(v & 0xFFFF); U16(v >> 16); } else { U16(v >> 16); U16(v & 0xFFFF); } }
        tiff.AddRange(littleEndian ? "II"u8.ToArray() : "MM"u8.ToArray());
        U16(42); U32(8);
        U16(2);                                   // two entries: something else, then orientation
        U16(0x010F); U16(2); U32(4); U32(0x41424344);
        U16(0x0112); U16(3); U32(1); U16(orientation); U16(0);
        U32(0);
        var app1 = new List<byte> { 0xFF, 0xE1 };
        int len = 2 + 6 + tiff.Count;
        app1.Add((byte)(len >> 8)); app1.Add((byte)len);
        app1.AddRange("Exif\0\0"u8.ToArray());
        app1.AddRange(tiff);
        return [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0x00, 0x00, .. app1, 0xFF, 0xDA, 0x00, 0x02, 0xFF, 0xD9];
    }

    /// <summary>I8: orientation 1-8 read in both byte orders; each applied transform shows the stored image upright.</summary>
    internal static void I8()
    {
        int ok = 0;
        for (int o = 1; o <= 8; o++)
        {
            bool read = ExifOrientation.Read(Jpeg(o, true)) == o && ExifOrientation.Read(Jpeg(o, false)) == o;
            // A 3 x 2 upright picture with distinct pixels, stored as a camera would for orientation o.
            var upright = new RgbaImage(3, 2);
            for (int i = 0; i < 6; i++) upright.Data[i * 4] = (byte)(10 * (i + 1));
            var stored = Store(upright, o);
            var back = ExifOrientation.Apply(stored, o);
            bool same = back.Width == 3 && back.Height == 2 && back.Data.AsSpan().SequenceEqual(upright.Data);
            if (read && same) ok++;
            else Console.WriteLine($"  orientation {o}: read {read}, upright {same}");
        }
        Program.True(ExifOrientation.Read([0xFF, 0xD8, 0xFF]) == 1 && ExifOrientation.Read("not a jpeg"u8) == 1, "malformed data gives 1");
        Program.Measurements["i8_orientations_ok"] = ok;
        Program.True(ok == 8, $"{ok}/8 orientations");
    }

    /// <summary>The inverse of the display transform: what the camera stored for an upright picture.</summary>
    private static RgbaImage Store(RgbaImage upright, int o)
    {
        int inverse = o switch { 6 => 8, 8 => 6, _ => o };
        return ExifOrientation.Apply(upright, inverse);
    }
}

internal static class LightingTests
{
    /// <summary>Flat pages of the first scenes, each under a soft shadow (as a photo would show it) with sensor noise.</summary>
    private static IEnumerable<(RgbaImage Shaded, bool[] Paper)> Pages()
    {
        for (int s = 0; s < 12; s++)
        {
            var page = Program.Scene(s).Docs[0].Page;
            var (img, mask) = Synthetic.Flat(page);
            Synthetic.Shade(img, new Random(1000 + s), 0.4);
            yield return (img, mask);
        }
    }

    private static (double Mean, double Std) Stats(RgbaImage img, bool[] mask, bool paper)
    {
        var g = img.ToGray();
        double sum = 0, sq = 0;
        int n = 0;
        for (int i = 0; i < g.Length; i++)
        {
            if (mask[i] != paper) continue;
            sum += g[i]; sq += g[i] * g[i]; n++;
        }
        double mean = sum / n;
        return (mean, Math.Sqrt(Math.Max(0, sq / n - mean * mean)));
    }

    /// <summary>I6: paper unevenness (std / mean of paper pixels) after repair <= 40% of before, for every page.</summary>
    internal static void I6()
    {
        var ratios = new List<double>();
        foreach (var (img, mask) in Pages())
        {
            var (m0, s0) = Stats(img, mask, true);
            var fixedImg = Lighting.Repair(img, LightMode.Auto);
            var (m1, s1) = Stats(fixedImg, mask, true);
            ratios.Add((s1 / m1) / (s0 / m0));
        }
        Program.Measurements["i6_unevenness_ratio_max"] = Math.Round(ratios.Max(), 4);
        Program.Measurements["i6_unevenness_ratio_median"] = Math.Round(Program.Percentile(ratios, 0.5), 4);
        Program.True(ratios.Max() <= 0.40, $"largest unevenness ratio {ratios.Max():0.000} <= 0.40");
    }

    /// <summary>I7: text / paper contrast ((paper - ink) / paper) after repair >= 90% of before, for every page and for
    /// the Auto, Enhance and Gray modes.</summary>
    internal static void I7()
    {
        var ratios = new List<double>();
        foreach (var (img, mask) in Pages())
        {
            var (p0, _) = Stats(img, mask, true);
            var (i0, _) = Stats(img, mask, false);
            double before = (p0 - i0) / p0;
            foreach (var mode in new[] { LightMode.Auto, LightMode.Enhance, LightMode.Gray })
            {
                var f = Lighting.Repair(img, mode);
                var (p1, _) = Stats(f, mask, true);
                var (i1, _) = Stats(f, mask, false);
                ratios.Add((p1 - i1) / p1 / before);
            }
        }
        Program.Measurements["i7_contrast_ratio_min"] = Math.Round(ratios.Min(), 4);
        Program.True(ratios.Min() >= 0.90, $"smallest contrast ratio {ratios.Min():0.000} >= 0.90");
        var bw = Lighting.Repair(Pages().First().Shaded, LightMode.BlackWhite);
        Program.True(bw.Data.Where((_, i) => i % 4 == 0).All(v => v is 0 or 255), "black-and-white mode gives only black and white");
        var orig = Pages().First().Shaded;
        Program.True(Lighting.Repair(orig, LightMode.Original).Data.AsSpan().SequenceEqual(orig.Data), "original mode keeps the pixels");
    }
}

internal static class SpeedTests
{
    /// <summary>Spec 7.3 on this PC, median of 5 runs: detecting the documents of a 12-megapixel photo <= 1.0 s;
    /// rectifying plus lighting repair of one document <= 1.5 s.</summary>
    internal static void P1()
    {
        var scene = Synthetic.Make(5, 4000, 3000);
        var detect = new List<double>();
        var fix = new List<double>();
        var straighten = new List<double>();
        IReadOnlyList<DetectedDocument> found = [];
        for (int run = 0; run < 6; run++)
        {
            var sw = Stopwatch.StartNew();
            found = DocumentDetector.Detect(scene.Image);
            if (run > 0) detect.Add(sw.Elapsed.TotalSeconds);
            var centre = new Pt(scene.Image.Width / 2.0, scene.Image.Height / 2.0);
            var q = found.Count > 0 ? found[0].Corners : scene.Docs[0].Corners;
            sw.Restart();
            var (w, h) = Perspective.OutputSize(q, centre);
            var flat = Lighting.Repair(Perspective.Warp(scene.Image, q, w, h), LightMode.Auto);
            if (run > 0) fix.Add(sw.Elapsed.TotalSeconds);
            if (run == 0) Program.Measurements["p1_document_pixels"] = $"{flat.Width} x {flat.Height}";
            sw.Restart();
            var clear = Lighting.Repair(Perspective.Straighten(scene.Image, q), LightMode.Clear);
            if (run > 0) straighten.Add(sw.Elapsed.TotalSeconds);
            if (run == 0) Program.Measurements["p1_clear_document_pixels"] = $"{clear.Width} x {clear.Height}";
        }
        double d = Program.Percentile(detect, 0.5), f = Program.Percentile(fix, 0.5), c = Program.Percentile(straighten, 0.5);
        Program.Measurements["p1_detect_12mp_median_s"] = Math.Round(d, 3);
        Program.Measurements["p1_rectify_light_median_s"] = Math.Round(f, 3);
        Program.Measurements["p1_straighten_clear_median_s"] = Math.Round(c, 3);
        Program.Measurements["p1_found"] = found.Count;
        Program.True(found.Count == scene.Docs.Length, $"found {found.Count} of {scene.Docs.Length} documents at 12 MP");
        Program.True(d <= 1.0, $"detect median {d:0.000} s <= 1.0 s");
        Program.True(f <= 1.5, $"rectify + lighting median {f:0.000} s <= 1.5 s");
        Program.True(c <= 1.5, $"upscaled straighten + Clear median {c:0.000} s <= 1.5 s");
    }
}
