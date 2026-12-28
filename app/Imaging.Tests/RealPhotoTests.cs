using System.Text.Json;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Shell.UI.Restore;

namespace DuplexScanPDF.Imaging.Tests;

internal static class RealPhotoTests
{
    private static (RgbaImage Photo, Quad Truth, double[][] Regions) ReadBooklet()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "RealPhotos", "booklet-white-wall");
        using var labels = JsonDocument.Parse(File.ReadAllText(fixture + ".json"));
        var root = labels.RootElement;
        var regions = root.GetProperty("regions_in_rectified_fraction");
        return (ImageIo.Decode(fixture + ".png"), LabelledCorners(root),
            [.. new[] { "logo", "drawing", "title" }.Select(name => regions.GetProperty(name).EnumerateArray()
                .Select(x => x.GetDouble()).ToArray())]);
    }

    internal static void I16()
    {
        var (photo, truth, _) = ReadBooklet();
        double diagonal = new Pt(photo.Width, photo.Height).Length;
        Check(photo, "original", "i16");
        Check(WithLight(photo, 0.75, 0.75, 0.75), "dim light", "i16_dim");
        Check(WithLight(photo, 1.0, 0.92, 0.8), "warm light", "i16_warm");

        void Check(RgbaImage image, string lighting, string key)
        {
            var found = DocumentDetector.Detect(image);
            Program.Measurements[key + "_found"] = found.Count;
            Program.True(found is [{ Guess: false }], $"exactly one strict booklet outline in {lighting}, found {found.Count}");
            var aligned = DetectTests.Align(found[0].Corners, truth);
            var errors = aligned.Corners.Zip(truth.Corners, Pt.Distance).Select(d => d / diagonal).ToArray();
            Program.Measurements[key + "_corner_errors"] = errors;
            Program.True(errors.All(e => e <= 0.02), $"each booklet corner error in {lighting} <= 2% of diagonal, max {errors.Max():P2}");
        }
    }

    private static RgbaImage WithLight(RgbaImage photo, double red, double green, double blue)
    {
        var image = photo.Clone();
        for (int i = 0; i < image.Data.Length; i += 4)
        {
            image.Data[i] = (byte)Math.Round(image.Data[i] * red);
            image.Data[i + 1] = (byte)Math.Round(image.Data[i + 1] * green);
            image.Data[i + 2] = (byte)Math.Round(image.Data[i + 2] * blue);
        }
        return image;
    }

    internal static void I17()
    {
        var (photo, truth, regions) = ReadBooklet();
        var (w, h) = Perspective.OutputSize(truth, new(photo.Width / 2.0, photo.Height / 2.0));
        var before = Perspective.Warp(photo, truth, w, h);
        var geometry = Perspective.Straighten(photo, truth, out var retained);
        var after = Lighting.Repair(geometry, LightMode.Clear);
        if (Program.Dump is { } dump) Png.Save(after, Path.Combine(dump, "i17-booklet-clear.png"));

        var original = Measure(before, regions);
        double width = retained.Right - retained.Left, height = retained.Bottom - retained.Top;
        double[][] croppedRegions = [.. regions.Select(r => new[]
        {
            (r[0] - retained.Left) / width, (r[1] - retained.Top) / height,
            (r[2] - retained.Left) / width, (r[3] - retained.Top) / height,
        })];
        var clear = Measure(after, croppedRegions);
        Program.Measurements["i17_retained_bounds"] = new[] { retained.Left, retained.Top, retained.Right, retained.Bottom };
        double scale = (double)Math.Max(after.Width, after.Height) / Math.Max(w, h);
        Program.Measurements["i17_before"] = original;
        Program.Measurements["i17_clear"] = clear;
        Program.Measurements["i17_long_side_ratio"] = scale;
        var problems = new List<string>();
        if (clear.Paper < 245) problems.Add($"paper median {clear.Paper:0.0} >= 245");
        if (clear.EdgeDark.Any(share => share >= 0.01))
            problems.Add($"each dark edge share < 1%, saw {string.Join(", ", clear.EdgeDark.Select(v => v.ToString("P2")))}");
        if (clear.Hue is < 5 or > 40) problems.Add($"logo hue {clear.Hue:0.0} within 5..40 degrees");
        if (clear.Saturation < original.Saturation)
            problems.Add($"logo saturation {clear.Saturation:P2} >= {original.Saturation:P2}");
        if (clear.DrawingContrast < original.DrawingContrast || clear.TitleContrast < original.TitleContrast)
            problems.Add("paper-to-ink contrast preserved in both drawing and title");
        if (clear.DrawingInk > original.DrawingInk + 5 || clear.TitleInk > original.TitleInk + 5)
            problems.Add($"darkest 5% ink stays within +5 luma: drawing {original.DrawingInk:0.00} to {clear.DrawingInk:0.00}, " +
                $"title {original.TitleInk:0.00} to {clear.TitleInk:0.00}");
        if (scale < 1.9) problems.Add($"long side ratio {scale:0.00} >= 1.9");
        Program.True(problems.Count == 0, string.Join("; ", problems));
        var zero = Lighting.Repair(geometry, LightMode.Clear, clearStrength: 0);
        var maximum = Lighting.Repair(geometry, LightMode.Clear, clearStrength: 100);
        Program.True(zero.Data.AsSpan().SequenceEqual(geometry.Data), "Clear at 0 preserves the rectified pixels");
        Program.True(!maximum.Data.AsSpan().SequenceEqual(after.Data), "Clear at 100 changes the strength from the default");
    }

    internal static void I18()
    {
        var photo = new RgbaImage(5000, 640);
        Array.Fill(photo.Data, (byte)255);
        var corners = new Quad(new(100, 100), new(4900, 100), new(4900, 500), new(100, 500));
        var straight = Perspective.Straighten(photo, corners);
        int longSide = Math.Max(straight.Width, straight.Height);
        Program.Measurements["i18_large_document_long_side"] = longSide;
        Program.True(longSide >= 4800, $"a 4800 px document keeps at least 4800 px, got {longSide}");
    }

    internal static void I19()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "RealPhotos", "booklet-tilted-shelf");
        using var labels = JsonDocument.Parse(File.ReadAllText(fixture + ".json"));
        var photo = ImageIo.Decode(fixture + ".png");
        var truth = LabelledCorners(labels.RootElement);
        var problems = new List<string>();
        Check(photo, truth, "original", "i19", original: true);
        var smaller = photo.Reduce(1920, out _);
        Program.True(smaller.Width == 1920 && smaller.Height == 1080, "the resized fixture is 1920 × 1080");
        Check(smaller, Map(truth, p => new Pt(p.X * smaller.Width / photo.Width, p.Y * smaller.Height / photo.Height)),
            "1920 × 1080", "i19_1080p");
        Check(WithLight(photo, 0.75, 0.75, 0.75), truth, "dim light", "i19_dim");
        Check(WithLight(photo, 1.0, 0.92, 0.8), truth, "warm light", "i19_warm");
        var (rotated, rotatedTruth) = RotateBooklet(photo, truth, labels.RootElement.GetProperty("empty_crops")[0]);
        Check(rotated, rotatedTruth, "4° rotation", "i19_rotated");
        Check(Crop(photo, 300, 200, photo.Width, photo.Height), Map(truth, p => p - new Pt(300, 200)),
            "300 × 200 top-left crop", "i19_cropped");

        var cropCounts = new List<int>();
        foreach (var bounds in labels.RootElement.GetProperty("empty_crops").EnumerateArray())
            cropCounts.Add(DocumentDetector.Detect(Crop(photo,
                bounds[0].GetInt32(), bounds[1].GetInt32(), bounds[2].GetInt32(), bounds[3].GetInt32())).Count);
        Program.Measurements["i19_empty_crop_counts"] = cropCounts;
        Program.True(cropCounts.SequenceEqual(new[] { 0, 0 }), "zero strict or guessed outlines on both empty crops");

        var (whiteWall, whiteTruth, _) = ReadBooklet();
        var whiteFound = DocumentDetector.Detect(whiteWall);
        Program.True(whiteFound is [{ Guess: false }], "white-wall booklet keeps its single strict outline");
        double whiteError = DetectTests.Align(whiteFound[0].Corners, whiteTruth).Corners
            .Zip(whiteTruth.Corners, Pt.Distance).Max() / new Pt(whiteWall.Width, whiteWall.Height).Length;
        Program.True(whiteError <= 0.02, $"white-wall strict outline error stays <= 2%, max {whiteError:P2}");

        var (guesses, extra) = DetectTests.SyntheticOutlines();
        Program.Measurements["i19_synthetic_scenes"] = Program.SceneCount;
        Program.Measurements["i19_synthetic_guesses"] = guesses;
        Program.Measurements["i19_synthetic_extra"] = extra;
        Program.True(guesses == 0 && extra == 0, $"40 synthetic scenes keep zero guesses and extra outlines, got {guesses}/{extra}");
        Program.True(problems.Count == 0, string.Join("; ", problems));

        void Check(RgbaImage image, Quad expected, string variant, string key, bool original = false)
        {
            var found = DocumentDetector.Detect(image);
            Program.Measurements[key + "_found"] = found.Count;
            if (found.Count != 1)
            {
                problems.Add($"exactly one tilted booklet outline in {variant}, found {found.Count}");
                return;
            }
            var doc = found[0];
            var aligned = DetectTests.Align(doc.Corners, expected);
            double diagonal = new Pt(image.Width, image.Height).Length;
            var errors = aligned.Corners.Zip(expected.Corners, Pt.Distance).Select(distance => distance / diagonal).ToArray();
            Program.Measurements[key + "_guess"] = doc.Guess;
            Program.Measurements[key + "_corner_errors"] = errors;
            double limit = original && !doc.Guess ? 0.02 : 0.03;
            if (errors.Any(e => e > limit))
                problems.Add($"each tilted booklet corner error in {variant} <= {limit:P0}, max {errors.Max():P2}");
            if (original && Program.Dump is { } dump)
            {
                var overlay = image.Clone();
                DetectTests.Draw(overlay, doc.Corners, doc.Guess ? (byte)255 : (byte)0, 255, 0, radius: 3, dashed: doc.Guess);
                Png.Save(overlay, Path.Combine(dump, "i19-booklet-tilted-outline.png"));
            }
        }
    }

    private static RgbaImage Crop(RgbaImage photo, int left, int top, int right, int bottom)
    {
        var crop = new RgbaImage(right - left, bottom - top);
        for (int row = 0; row < crop.Height; row++)
            photo.Data.AsSpan(((top + row) * photo.Width + left) * 4, crop.Width * 4)
                .CopyTo(crop.Data.AsSpan(row * crop.Width * 4));
        return crop;
    }

    private static Quad Map(Quad corners, Func<Pt, Pt> transform) =>
        Quad.FromCorners([.. corners.Corners.Select(transform)]);

    private static (RgbaImage Image, Quad Truth) RotateBooklet(RgbaImage photo, Quad truth, JsonElement wall)
    {
        const double angle = 4 * Math.PI / 180;
        var center = new Pt(photo.Width / 2.0, photo.Height / 2.0);
        int padding = (int)Math.Ceiling(2 * center.Length * Math.Sin(angle / 2)) + 2;
        var offset = new Pt(padding, padding);
        int wallX = (wall[0].GetInt32() + wall[2].GetInt32()) / 2;
        int wallY = (wall[1].GetInt32() + wall[3].GetInt32()) / 2;
        int pixel = (wallY * photo.Width + wallX) * 4;
        var padded = RgbaImage.Filled(photo.Width + padding * 2, photo.Height + padding * 2,
            photo.Data[pixel], photo.Data[pixel + 1], photo.Data[pixel + 2]);
        int rowBytes = photo.Width * 4;
        for (int y = 0; y < photo.Height; y++)
            photo.Data.AsSpan(y * rowBytes, rowBytes)
                .CopyTo(padded.Data.AsSpan(((y + padding) * padded.Width + padding) * 4, rowBytes));
        var frame = DocumentDetector.FullFrame(photo.Width, photo.Height);
        var inverse = Map(frame, p => Rotate(p, -angle) + offset);
        return (Perspective.Warp(padded, inverse, photo.Width, photo.Height), Map(truth, p => Rotate(p, angle)));

        Pt Rotate(Pt point, double radians)
        {
            var p = point - center;
            double cos = Math.Cos(radians), sin = Math.Sin(radians);
            return center + new Pt(p.X * cos - p.Y * sin, p.X * sin + p.Y * cos);
        }
    }

    private static Quad LabelledCorners(JsonElement root) => Quad.FromCorners(
        [.. root.GetProperty("documents")[0].GetProperty("corners").EnumerateArray()
            .Select(p => new Pt(p[0].GetDouble(), p[1].GetDouble()))]);

    private sealed record Quality(double Paper, double[] EdgeDark, double Hue, double Saturation,
        double DrawingContrast, double TitleContrast, double DrawingInk, double TitleInk);

    private static Quality Measure(RgbaImage image, double[][] regions)
    {
        var (w, h, data) = (image.Width, image.Height, image.Data);
        var paper = new int[256];
        var drawing = new int[256];
        var title = new int[256];
        var edgeCounts = new int[4];
        var edgeDark = new int[4];
        double hueSin = 0, hueCos = 0, saturation = 0;
        int colors = 0;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            double u = (x + 0.5) / w, v = (y + 0.5) / h;
            int i = (y * w + x) * 4;
            int r = data[i], g = data[i + 1], b = data[i + 2];
            int luma = (int)Math.Round(0.299 * r + 0.587 * g + 0.114 * b);
            if (v < 0.03) Edge(0, luma);
            if (u > 0.97) Edge(1, luma);
            if (v > 0.97) Edge(2, luma);
            if (u < 0.03) Edge(3, luma);
            if (Inside(regions[0], u, v))
            {
                int max = Math.Max(r, Math.Max(g, b)), delta = max - Math.Min(r, Math.Min(g, b));
                if (max == 0 || (double)delta / max < 0.25) continue;
                double hue = max == r ? (g - b) / (double)delta :
                    max == g ? 2 + (b - r) / (double)delta : 4 + (r - g) / (double)delta;
                hue *= Math.PI / 3;
                hueSin += Math.Sin(hue);
                hueCos += Math.Cos(hue);
                saturation += (double)delta / max;
                colors++;
            }
            else if (Inside(regions[1], u, v)) drawing[luma]++;
            else if (Inside(regions[2], u, v)) title[luma]++;
            else paper[luma]++;
        }
        Program.True(colors > 0, "logo has saturated pixels");
        double white = PaperMedian(paper);
        double drawingInk = DarkestMean(drawing), titleInk = DarkestMean(title);
        return new(white, [.. edgeDark.Zip(edgeCounts, (dark, count) => (double)dark / count)],
            (Math.Atan2(hueSin, hueCos) * 180 / Math.PI + 360) % 360, saturation / colors,
            white - drawingInk, white - titleInk, drawingInk, titleInk);

        void Edge(int side, int luma)
        {
            edgeCounts[side]++;
            if (luma < 128) edgeDark[side]++;
        }
    }

    private static bool Inside(double[] region, double u, double v) =>
        u >= region[0] && v >= region[1] && u < region[2] && v < region[3];

    private static int PaperMedian(int[] histogram)
    {
        int remaining = (histogram.Sum() + 1) / 2;
        for (int i = 0; i < histogram.Length; i++)
            if ((remaining -= histogram[i]) <= 0) return i;
        throw new InvalidOperationException("no paper samples");
    }

    private static double DarkestMean(int[] histogram)
    {
        int pixels = Math.Max(1, (int)Math.Ceiling(histogram.Sum() * 0.05));
        int remaining = pixels, sum = 0;
        for (int i = 0; i < histogram.Length && remaining > 0; i++)
        {
            int take = Math.Min(remaining, histogram[i]);
            sum += i * take;
            remaining -= take;
        }
        return (double)sum / pixels;
    }
}
