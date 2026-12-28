using System.Diagnostics;
using System.Text.Json;
using DuplexScanPDF.Imaging.Camera;
using DuplexScanPDF.Shell.UI.Restore;

namespace DuplexScanPDF.Imaging.Tests;

internal static class AutoCaptureTests
{
    private static readonly string Fixtures = Path.Combine(AppContext.BaseDirectory, "RealPhotos", "sequences");
    private static JsonDocument Labels() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Fixtures, "sequences.json")));
    private static string Name(JsonElement item) => item.ValueKind == JsonValueKind.String
        ? item.GetString()! : item.GetProperty("file").GetString()!;
    private static RgbaImage Photo(JsonElement item) => ImageIo.Decode(Path.Combine(Fixtures, Name(item)));
    private static Quad Corners(JsonElement item) => Quad.FromCorners([.. item.GetProperty("corners").EnumerateArray().Select(Point)]);
    private static Pt Point(JsonElement item) => new(item[0].GetDouble(), item[1].GetDouble());

    internal static void I20()
    {
        using var labels = Labels();
        var root = labels.RootElement;
        var labeled = root.GetProperty("labeled").EnumerateArray().Select(item =>
        {
            var truth = Corners(item);
            var image = Photo(item);
            var found = DocumentDetector.Detect(image);
            var doc = found.Count == 1 ? found[0] : null;
            var errors = doc is null ? [] : DetectTests.Align(doc.Corners, truth).Corners.Zip(truth.Corners,
                (a, b) => Pt.Distance(a, b) / new Pt(image.Width, image.Height).Length).ToArray();
            Overlay(image, truth, found, Name(item));
            return new { file = Name(item), count = found.Count, doc?.Guess, doc?.Cut, errors,
                passed = doc is { Cut: false } && errors.All(e => e <= (doc.Guess ? 0.03 : 0.02)) };
        }).ToArray();
        var empty = root.GetProperty("empty_sequence").EnumerateArray()
            .Select(item => new { file = Name(item), count = DocumentDetector.Detect(Photo(item)).Count }).ToArray();
        var cut = root.GetProperty("cut_off").EnumerateArray().Select(item =>
        {
            var image = Photo(item);
            var top = item.GetProperty("top").EnumerateArray().Select(Point).ToArray();
            var bottom = item.GetProperty("leaves_bottom_x");
            var truth = new Quad(top[0], top[1], new(bottom[1].GetDouble(), image.Height),
                new(bottom[0].GetDouble(), image.Height));
            var found = DocumentDetector.Detect(image);
            var doc = found.Count == 1 ? found[0] : null;
            double diagonal = new Pt(image.Width, image.Height).Length;
            double[] errors = doc is null ? [] : [Pt.Distance(doc.Corners.TopLeft, top[0]) / diagonal,
                Pt.Distance(doc.Corners.TopRight, top[1]) / diagonal];
            Overlay(image, truth, found, Name(item));
            return new { file = Name(item), count = found.Count, doc?.Cut, errors,
                passed = doc is { Cut: true } && errors.All(e => e <= 0.03) };
        }).ToArray();
        Program.Measurements["i20_labeled"] = labeled;
        Program.Measurements["i20_empty"] = empty;
        Program.Measurements["i20_cut_off"] = cut;
        Program.True(labeled.Count(row => row.passed) >= 5 && empty.All(row => row.count == 0) && cut.All(row => row.passed),
            $"valid labeled {labeled.Count(row => row.passed)}/6, background false positives {empty.Sum(row => row.count)}/11, valid cut {cut.Count(row => row.passed)}/2");

        var timings = Directory.GetFiles(Fixtures, "*.jpg").OrderBy(file => file, StringComparer.Ordinal).Select(file =>
        {
            var image = ImageIo.Decode(file);
            long start = Stopwatch.GetTimestamp();
            DocumentDetector.Detect(image);
            return new { file = Path.GetFileName(file), ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds };
        }).ToArray();
        // The fixture directory contains 49 JPEGs and the labels JSON.
        Program.True(timings.Length >= 49, $"detection timed for all available frames, got {timings.Length}");
        double median = Program.Percentile(timings.Select(frame => frame.ms).ToArray(), 0.5);
        double longest = timings.Max(frame => frame.ms);
        Program.Measurements["i20_detection_time"] = new { median_ms = median, max_ms = longest, frames = timings };

        // Odd dimensions make the coarse detector's bottom boundary round to a different pixel.
        var closeUp = Synthetic.MakeCloseUp(3, width: 1601, height: 1201).Image;
        var strictCut = DocumentDetector.Detect(closeUp);
        Program.True(strictCut is [{ Guess: false, Cut: true }], "synthetic close-up is a strict cut detection");
        var corners = strictCut[0].Corners;
        Program.Measurements["i20_strict_cut_bottom"] = new { height = closeUp.Height,
            left_y = corners.BottomLeft.Y, right_y = corners.BottomRight.Y };
        Program.True(corners.BottomLeft.Y == closeUp.Height && corners.BottomRight.Y == closeUp.Height,
            "both lower corners of a strict cut detection lie exactly on the image edge");
        Program.True(median <= 120 && longest <= 250, $"detection median {median:0.00} ms <= 120 ms, max {longest:0.00} ms <= 250 ms");
    }

    private static void Overlay(RgbaImage image, Quad expected, IReadOnlyList<DetectedDocument> found, string file)
    {
        if (Program.Dump is not { } dump) return;
        DetectTests.Draw(image, expected, 70, 160, 255, radius: 2, dashed: true);
        foreach (var doc in found)
            DetectTests.Draw(image, doc.Corners, doc.Cut || doc.Guess ? (byte)255 : (byte)0,
                doc.Cut ? (byte)140 : (byte)255, 0, radius: 3, dashed: doc.Guess && !doc.Cut);
        Png.Save(image, Path.Combine(dump, "i20-" + Path.GetFileNameWithoutExtension(file) + "-outline.png"));
    }

    internal static void I21()
    {
        using var labels = Labels();
        var displayed = new List<Quad>();
        Quad? previous = null;
        double diagonal = 0;
        int cut = 0, count = 0, firstMiss = -1;
        foreach (var item in labels.RootElement.GetProperty("still_cut_sequence").EnumerateArray())
        {
            var image = Photo(item);
            diagonal = new Pt(image.Width, image.Height).Length;
            int ms = item.GetProperty("ms").GetInt32();
            count++;
            if (DocumentDetector.Detect(image) is [{ Cut: true } doc])
            {
                cut++;
                firstMiss = -1;
                previous = previous is null ? doc.Corners :
                    RestorePage.CameraOutline.Smooth(previous, doc.Corners, diagonal, cut: true);
            }
            else
            {
                if (firstMiss < 0) firstMiss = ms;
                if (ms - firstMiss >= 1000) previous = null;
            }
            if (previous is not null) displayed.Add(previous);
        }
        double Deviation(Func<Quad, Pt> select)
        {
            var points = displayed.Select(select).ToArray();
            if (points.Length == 0) return 1;
            var mean = new Pt(points.Average(p => p.X), points.Average(p => p.Y));
            return Math.Sqrt(points.Average(p => Math.Pow(Pt.Distance(p, mean), 2))) / diagonal;
        }
        double left = Deviation(q => q.TopLeft), right = Deviation(q => q.TopRight);
        Program.Measurements["i21_still_cut"] = new { cut, count, displayed = displayed.Count, left, right };
        Program.True(cut >= 0.90 * count && left <= 0.003 && right <= 0.003,
            $"cut {cut}/{count}, displayed corner deviations {left:P3}, {right:P3}");
    }

    internal static void I22()
    {
        using var labels = Labels();
        var root = labels.RootElement;
        var sharp = root.GetProperty("labeled").EnumerateArray().Select(item =>
            new { file = Name(item), score = PageDetail.Sharpness(Photo(item), Corners(item)) }).ToArray();
        // The blurry sequence has no manual corners. Use its visible outline when detected.
        var blurry = root.GetProperty("blurry").EnumerateArray().Select(item =>
        {
            var image = Photo(item);
            var doc = DocumentDetector.Detect(image).MaxBy(doc => doc.Corners.Area);
            return new { file = Name(item), score = doc is null ? (double?)null : PageDetail.Sharpness(image, doc.Corners) };
        }).ToArray();
        Program.Measurements["i22_threshold"] = PageDetail.MinimumSharpness;
        Program.Measurements["i22_sharp"] = sharp;
        Program.Measurements["i22_blurry"] = blurry;
        Program.True(sharp.All(row => row.score >= PageDetail.MinimumSharpness) &&
            blurry.All(row => row.score < PageDetail.MinimumSharpness), "each clear page is sharp and each blurry page measures below threshold");
    }

    internal static void I23()
    {
        using var labels = Labels();
        var output = labels.RootElement.GetProperty("labeled").EnumerateArray().Select(item =>
        {
            var original = Photo(item);
            var geometry = Perspective.Straighten(original, Corners(item));
            var clear = Lighting.Repair(geometry, LightMode.Clear);
            if (Program.Dump is { } dump)
            {
                string stem = Path.GetFileNameWithoutExtension(Name(item));
                Png.Save(geometry, Path.Combine(dump, "i23-" + stem + "-rectified.png"));
                Png.Save(clear, Path.Combine(dump, "i23-" + stem + "-clear.png"));
            }
            int w = clear.Width, h = clear.Height;
            var text = new Quad(new(w * .16, h * .61), new(w * .84, h * .61),
                new(w * .84, h * .84), new(w * .16, h * .84));
            var paper = PaperLab(geometry, clear);
            double hue = HueDelta(geometry, clear);
            var lines = LineWidths(geometry, clear);
            string file = Name(item);
            // S4.8 Clear, measured at the same dimensions and text ROI, before changing Lighting.
            double? baseline = file switch
            {
                "page-turn-046.jpg" => 77.1567468137946,
                "page-turn-065.jpg" => 99.50061960864508,
                _ => null,
            };
            double score = PageDetail.Sharpness(clear, text);
            return new { file, score, baseline, ratio = score / baseline, paper.A, paper.B, hue,
                lines.Before, lines.After, lines.Broken };
        }).ToArray();
        Program.Measurements["i23_clear"] = output;
        Program.True(output.All(row => (row.ratio is null or >= 1.20) && row.A <= 3 && row.B <= 3 &&
            row.hue <= 10 && Math.Abs(row.Before - row.After) <= 1 && row.Broken == 0),
            "text sharpness +20%, both paper Lab components <= 3, logo hue drift <= 10°, no broken lines and median widths within 1 px");
    }

    private static (double A, double B) PaperLab(RgbaImage original, RgbaImage clear)
    {
        var a = new List<double>();
        var b = new List<double>();
        for (int y = original.Height / 8; y < original.Height * 7 / 8; y += 3)
        for (int x = original.Width / 12; x < original.Width * 11 / 12; x += 3)
        {
            // Use the side margins and reject dark print using the source only.
            if (x > original.Width * .18 && x < original.Width * .82) continue;
            int i = (y * original.Width + x) * 4;
            if (Luma(original, i) < 100) continue;
            double r = Linear(clear.Data[i]), g = Linear(clear.Data[i + 1]), bl = Linear(clear.Data[i + 2]);
            double fx = Lab((0.4124564 * r + 0.3575761 * g + 0.1804375 * bl) / 0.95047);
            double fy = Lab(0.2126729 * r + 0.7151522 * g + 0.0721750 * bl);
            double fz = Lab((0.0193339 * r + 0.1191920 * g + 0.9503041 * bl) / 1.08883);
            a.Add(Math.Abs(500 * (fx - fy)));
            b.Add(Math.Abs(200 * (fy - fz)));
        }
        return (Median(a), Median(b));

        static double Linear(byte b) => b <= 10 ? b / (255 * 12.92) : Math.Pow((b / 255.0 + 0.055) / 1.055, 2.4);
        static double Lab(double value) => value > 0.008856 ? Math.Cbrt(value) : 7.787 * value + 16.0 / 116;
    }

    private static double HueDelta(RgbaImage original, RgbaImage clear)
    {
        var changes = new List<double>();
        for (int y = original.Height / 40; y < original.Height / 5; y++)
        for (int x = original.Width / 8; x < original.Width * 7 / 8; x++)
        {
            int i = (y * original.Width + x) * 4;
            byte[] p = original.Data;
            int r = p[i], g = p[i + 1], b = p[i + 2];
            if (r - b < 24 || r - g < 12 || g < b) continue;
            double delta = Math.Abs(Hue(original.Data, i) - Hue(clear.Data, i));
            changes.Add(Math.Min(delta, 360 - delta));
        }
        return Median(changes);

        static double Hue(byte[] data, int i)
        {
            double r = data[i], g = data[i + 1], b = data[i + 2];
            return (360 + Math.Atan2(Math.Sqrt(3) * (g - b), 2 * r - g - b) * 180 / Math.PI) % 360;
        }
    }

    private static (double Before, double After, int Broken) LineWidths(RgbaImage original, RgbaImage clear)
    {
        var before = new List<double>();
        var after = new List<double>();
        int broken = 0;
        for (int x = original.Width / 4; x < original.Width * 3 / 4; x += 4)
        {
            int y = original.Height / 4;
            int last = (int)(original.Height * .59);
            while (y < last)
            {
                int end = y;
                double white = LocalPaper(original, x, y);
                if (white - At(original, x, y) < 22) { y++; continue; }
                while (end < last && white - At(original, x, end) >= 22) end++;
                int width = end - y;
                if (width is >= 2 and <= 12)
                {
                    int mid = (y + end - 1) / 2;
                    double lo = At(clear, x, mid), hi = LocalPaper(clear, x, mid);
                    if (hi - lo < 20) broken++;
                    else
                    {
                        before.Add(WidthAtHalfContrast(original, x, mid));
                        after.Add(WidthAtHalfContrast(clear, x, mid));
                    }
                }
                y = end;
            }
        }
        return (Median(before), Median(after), broken);

        static double At(RgbaImage image, int x, int y) => Luma(image, (y * image.Width + x) * 4);
        static double LocalPaper(RgbaImage image, int x, int y) =>
            Math.Max(At(image, x, y - 12), At(image, x, y + 12));
        static int WidthAtHalfContrast(RgbaImage image, int x, int mid)
        {
            double threshold = (At(image, x, mid) + LocalPaper(image, x, mid)) * .5;
            int from = mid, to = mid;
            while (from > 0 && mid - from < 16 && At(image, x, from - 1) <= threshold) from--;
            while (to + 1 < image.Height && to - mid < 16 && At(image, x, to + 1) <= threshold) to++;
            return to - from + 1;
        }
    }

    private static double Luma(RgbaImage image, int i) =>
        (299 * image.Data[i] + 587 * image.Data[i + 1] + 114 * image.Data[i + 2]) / 1000.0;

    private static double Median(List<double> values)
    {
        if (values.Count == 0) return 1000;
        values.Sort();
        return values[values.Count / 2];
    }

    internal static void I24()
    {
        var first = Page(0);
        var next = Page(1);
        var q = DocumentDetector.FullFrame(first.Width, first.Height);
        var baseline = PageDetail.Signature(first, q);
        double changed = PageDetail.Difference(baseline, PageDetail.Signature(next, q));
        var random = new Random(257);
        double[] unchanged = [.. new[] { (0.9, 0.9, 0.9), (1.1, 1.1, 1.1), (1.08, .88, 1.07), (.90, 1.1, .94) }
            .Select(gain =>
            {
                var noisy = first.Clone();
                double[] gains = [gain.Item1, gain.Item2, gain.Item3];
                for (int i = 0; i < noisy.Data.Length; i += 4)
                    for (int c = 0; c < 3; c++)
                        noisy.Data[i + c] = (byte)Math.Clamp(noisy.Data[i + c] * gains[c] + random.Next(-7, 8), 0, 255);
                return PageDetail.Difference(baseline, PageDetail.Signature(noisy, q));
            })];
        Program.Measurements["i24_change"] = new { changed, unchanged, threshold = PageDetail.ChangeThreshold };
        Program.True(changed > PageDetail.ChangeThreshold && unchanged.All(d => d <= PageDetail.ChangeThreshold),
            "the same-position page turn is detected and lighting changes or noise are ignored");

        static RgbaImage Page(int page)
        {
            var image = RgbaImage.Filled(480, 600, 215, 213, 210);
            for (int y = 55; y < 550; y++)
            for (int x = 54; x < 426; x++)
            {
                int index = (y * image.Width + x) * 4;
                if ((y + page * 16) % (38 + 7 * page) < 6 && x % 23 < 17)
                    for (int c = 0; c < 3; c++) image.Data[index + c] = 58;
            }
            return image;
        }
    }
}
