using System.Diagnostics;
using System.Text.Json;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Shell.UI.Restore;

namespace DuplexScanPDF.Imaging.Tests;

internal static class BackgroundTests
{
    internal static string ModelDirectory = "", WorkDirectory = "";
    internal sealed class ModelUnavailableException() : Exception("BiRefNet model or matching SHA-256 manifest unavailable.");

    private static RestoreBackgroundService Service()
    {
        var service = new RestoreBackgroundService(new BgModel(ModelDirectory),
            Path.Combine(WorkDirectory, "worker"), () => AlgoHost.Locate());
        if (!service.IsInstalled(CancellationToken.None)) throw new ModelUnavailableException();
        return service;
    }

    internal static void I25()
    {
        var service = Service();
        var measurements = new List<(string Scene, double IoU, double Edge)>();
        foreach (bool gradient in new[] { false, true })
        {
            // A shaded orange sphere at a fixed distance with an analytic silhouette over each background.
            const int width = 640, height = 480, cx = 320, cy = 240, radius = 148;
            var image = new RgbaImage(width, height);
            var truth = new bool[width * height];
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                double nx = (x + 0.5 - cx) / radius, ny = (y + 0.5 - cy) / radius;
                double r2 = nx * nx + ny * ny;
                int pixel = y * width + x, i = pixel * 4;
                truth[pixel] = r2 <= 1;
                if (truth[pixel])
                {
                    double light = 0.4 + 0.6 * Math.Max(0, 0.87 * Math.Sqrt(1 - r2) - 0.32 * nx - 0.37 * ny);
                    image.Data[i] = (byte)(245 * light);
                    image.Data[i + 1] = (byte)(131 * light);
                    image.Data[i + 2] = (byte)(29 * light);
                }
                else
                {
                    int bg = gradient ? 84 + 96 * x / width + 30 * y / height : 158;
                    image.Data[i] = (byte)bg;
                    image.Data[i + 1] = (byte)(bg + 15);
                    image.Data[i + 2] = (byte)(bg + 34);
                }
                image.Data[i + 3] = 255;
            }
            string scene = gradient ? "gradient" : "solid";
            var removal = service.Remove(image, () => { }, CancellationToken.None);
            var actual = new bool[truth.Length];
            int intersection = 0, union = 0;
            for (int i = 0; i < actual.Length; i++)
            {
                actual[i] = removal.Mask.RawAlpha(i % width, i / width) >= 128;
                if (actual[i] && truth[i]) intersection++;
                if (actual[i] || truth[i]) union++;
            }
            double iou = (double)intersection / union;
            double edge = EdgeError(Contour(truth, width, height), Contour(actual, width, height));
            measurements.Add((scene, iou, edge));
            Program.Measurements["i25_" + scene] = new { iou, edge_median_px = edge, seconds = removal.Elapsed.TotalSeconds, peak_bytes = removal.PeakBytes };
        }
        foreach (var (scene, iou, edge) in measurements)
            Program.True(iou >= 0.95 && edge <= 3, $"{scene}: IoU {iou:0.0000} >= 0.95 and median edge error {edge:0.000} px <= 3");
    }

    private static List<Pt> Contour(bool[] pixels, int w, int h)
    {
        var edge = new List<Pt>();
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int p = y * w + x;
            if (pixels[p] && (x == 0 || x == w - 1 || y == 0 || y == h - 1 ||
                !pixels[p - 1] || !pixels[p + 1] || !pixels[p - w] || !pixels[p + w])) edge.Add(new(x, y));
        }
        return edge;
    }

    private static double EdgeError(List<Pt> expected, List<Pt> actual)
    {
        if (expected.Count == 0 || actual.Count == 0) return double.MaxValue;
        return Program.Percentile(expected.Select(a => actual.Min(b => Pt.Distance(a, b)))
            .Concat(actual.Select(a => expected.Min(b => Pt.Distance(a, b)))).ToArray(), 0.5);
    }

    internal static void I26()
    {
        const int width = 80, height = 48;
        var image = RgbaImage.Filled(width, height, 119, 47, 201);
        byte[] original = (byte[])image.Data.Clone();
        var alpha = new byte[width * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++) alpha[y * width + x] = x < 20 ? (byte)0 : x < 40 ? (byte)128 : (byte)255;
        var mask = new BackgroundMask(width, height, alpha);
        string folder = Path.Combine(WorkDirectory, "i26-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string file = RestoreBackgroundService.Export(image, mask, folder, "rgba", CancellationToken.None);
        var png = ImageIo.Decode(file);
        for (int i = 0; i < width * height; i++)
        {
            Program.True(png.Data.AsSpan(i * 4, 3).SequenceEqual(original.AsSpan(i * 4, 3)), "straight PNG retains RGB at all opacities");
            if (i % width is not (19 or 20 or 39 or 40))
                Program.True(png.Data[i * 4 + 3] == alpha[i], "PNG alpha equals mask outside one-pixel feather");
        }
        Program.True(png.Data[19 * 4 + 3] == 32 && png.Data[20 * 4 + 3] == 96, "one pixel of feather on each side");
        for (int i = 0; i < 31; i++)
        {
            mask.BeginStroke();
            mask.Paint(65, 24, 4, keep: i % 2 == 1);
            mask.EndStroke();
        }
        for (int i = 0; i < 30; i++)
        {
            Program.True(mask.CanUndo, "30 brush actions can be undone");
            mask.Undo();
            Program.True(mask.RawAlpha(65, 24) == (i % 2 == 0 ? 255 : 0), "undo restores each prior alpha");
        }
        Program.True(!mask.CanUndo, "history keeps exactly 30 actions");
        for (int i = 0; i < 30; i++)
        {
            mask.Redo();
            Program.True(mask.RawAlpha(65, 24) == (i % 2 == 0 ? 255 : 0), "redo restores each changed alpha");
        }
        Program.True(!mask.CanRedo && image.Data.AsSpan().SequenceEqual(original), "brush never changes source pixels");
        string another = RestoreBackgroundService.Export(image, mask, folder, "rgba", CancellationToken.None);
        Program.True(another != file && ImageIo.Decode(another).Data[(24 * width + 65) * 4 + 3] == 0,
            "edited PNG saves to a new name");
    }

    internal static void I27()
    {
        var service = Service();
        var source = Synthetic.Make(4, 1920, 1080).Image;
        var runs = new List<BackgroundRemoval>();
        for (int i = 0; i < 3; i++)
        {
            var result = service.Remove(source, () => { }, CancellationToken.None);
            runs.Add(result);
            Program.True(HasExited(result.WorkerPid), "background worker exited before returning its result");
        }
        double median = Program.Percentile(runs.Select(r => r.Elapsed.TotalSeconds).ToArray(), 0.5);
        Program.Measurements["i27"] = new { median_seconds = median, runs = runs.Select(r => new { seconds = r.Elapsed.TotalSeconds, peak_bytes = r.PeakBytes }).ToArray() };
        Program.True(median <= 15 && runs.All(r => r.PeakBytes > 0 && r.PeakBytes <= 7.5 * 1024 * 1024 * 1024),
            $"median {median:0.000} s <= 15 and each peak <= 7.5 GiB");
    }

    private static bool HasExited(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return process.HasExited; }
        catch (ArgumentException) { return true; }
    }

    internal static void I28()
    {
        var service = Service();
        const string photo = "page-turn-065.jpg";
        string fixtures = Path.Combine(AppContext.BaseDirectory, "RealPhotos", "sequences");
        using var labels = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixtures, "sequences.json")));
        var corners = labels.RootElement.GetProperty("labeled").EnumerateArray().Single(item => item.GetProperty("file").GetString() == photo)
            .GetProperty("corners").EnumerateArray().Select(p => new Pt(p[0].GetDouble(), p[1].GetDouble())).ToArray();
        var image = ImageIo.Decode(Path.Combine(fixtures, photo));
        var removal = service.Remove(image, () => { }, CancellationToken.None);
        var mask = removal.Mask;
        int kept = 0, cover = 0;
        for (int y = (int)corners.Min(p => p.Y); y < corners.Max(p => p.Y); y++)
        for (int x = (int)corners.Min(p => p.X); x < corners.Max(p => p.X); x++)
        {
            if (!InCover(x + 0.5, y + 0.5, corners)) continue;
            cover++;
            if (mask.RawAlpha(x, y) >= 128) kept++;
        }
        double retention = (double)kept / cover;
        var removed = new List<double>();
        foreach (int top in new[] { 0, image.Height - 100 })
        foreach (int left in new[] { 0, image.Width - 100 })
        {
            int count = 0;
            for (int y = top; y < top + 100; y++)
                for (int x = left; x < left + 100; x++)
                    if (mask.RawAlpha(x, y) < 128) count++;
            removed.Add(count / 10000.0);
        }

        Program.Measurements["i28"] = new { cover_pixels = cover, cover_retained = retention, corners_removed = removed,
            seconds = removal.Elapsed.TotalSeconds, peak_bytes = removal.PeakBytes };
        if (Program.Dump is { } dump) DumpMagenta(image, mask, dump);
        Program.True(retention >= 0.98 && removed.All(v => v >= 0.98),
            $"cover retained {retention:P2} and corners removed {string.Join(", ", removed.Select(r => r.ToString("P2")))} (each >= 98%)");
    }

    private static bool InCover(double x, double y, Pt[] corners)
    {
        for (int i = 0; i < corners.Length; i++)
        {
            var a = corners[i];
            var b = corners[(i + 1) % corners.Length];
            if ((b.X - a.X) * (y - a.Y) - (b.Y - a.Y) * (x - a.X) < 0) return false;
        }
        return true;
    }

    private static void DumpMagenta(RgbaImage image, BackgroundMask mask, string dump)
    {
        var composite = new RgbaImage(image.Width, image.Height);
        for (int y = 0; y < image.Height; y++)
        {
            var row = composite.Data.AsSpan(y * image.Width * 4, image.Width * 4);
            mask.ComposeRow(image, y, row);
            for (int x = 0; x < row.Length; x += 4)
            {
                int a = row[x + 3];
                row[x] = (byte)((row[x] * a + 255 * (255 - a) + 127) / 255);
                row[x + 1] = (byte)((row[x + 1] * a + 127) / 255);
                row[x + 2] = (byte)((row[x + 2] * a + 255 * (255 - a) + 127) / 255);
                row[x + 3] = 255;
            }
        }
        SafeOutput.WriteNew(SafeOutput.FreeName(dump, "I28-page-turn-065-magenta", ".png"), stream => ImageIo.EncodePng(composite, stream));
    }
}
