using DuplexScanPDF.Collection;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Shell.UI.Workspace;

namespace DuplexScanPDF.Imaging.Tests;

internal static class EditRepairPatchTests
{
    internal static void I14()
    {
        byte[] premultiplied = [20, 40, 60, 128, 229, 211, 187, 255, 0, 0, 0, 0];
        OcrPageImage.BgraToStraightRgba(premultiplied);
        Program.True(premultiplied.SequenceEqual(new byte[] { 120, 80, 40, 128, 187, 211, 229, 255, 0, 0, 0, 0 }),
            "premultiplied BGRA converted to straight RGBA, alpha stays exact");

        string folder = Path.Combine(Path.GetTempPath(), "LeafStudio-test-imaging-i14-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var box = new RepairRect(86, 65, 52, 44);
        foreach (bool slope in new[] { false, true })
        {
            var truth = RgbaImage.Filled(240, 190, 187, 211, 229);
            if (slope)
                for (int y = 0; y < truth.Height; y++)
                for (int x = 0; x < truth.Width; x++)
                    for (int c = 0; c < 3; c++) truth.Data[(y * truth.Width + x) * 4 + c] -= (byte)((2 * x + y) / 8);
            var dirty = truth.Clone();
            Paint(dirty, new(101, 78, 26, 5), 28, 255);
            Paint(dirty, new(101, 83, 4, 11), 28, 255);
            Paint(dirty, new(114, 83, 4, 11), 28, 255);
            Paint(dirty, new(105, 87, 10, 3), 28, 255);
            Paint(dirty, new(102, 100, 1, 1), 0, 0);
            Paint(dirty, new(108, 100, 1, 1), 26, 128);
            var outcome = RegionRepair.Repair(dirty, [box], null, false, default);
            Program.True(outcome.Outcome == RepairOutcome.Applied, "synthetic paper repair");
            var patch = outcome.Patches.Single();
            Program.True(patch.Mask.Count(a => a != 0) == box.Width * box.Height - 1, "solver mask omits transparent pixel");
            string path = Path.Combine(folder, slope ? "slope.png" : "solid.png");
            var picture = RepairPatchPicture.Make(patch, box);
            File.WriteAllBytes(path, RepairPatchPicture.Encode(picture));
            var imageObject = new PageObject("patch", "page", "image", Path: path,
                X: (box.X + box.Width / 2.0) / dirty.Width, Y: (box.Y + box.Height / 2.0) / dirty.Height,
                W: box.Width / (double)dirty.Width, H: box.Height / (double)dirty.Height) { PatchAsset = "patch" };
            using var rows = new PagePatchRows([imageObject], dirty.Width, dirty.Height, _ => { }, default);
            var composited = dirty.Clone();
            var row = new byte[dirty.Width * 4];
            for (int y = 0; y < dirty.Height; y++)
            {
                for (int x = 0; x < dirty.Width; x++)
                {
                    int i = (y * dirty.Width + x) * 4, j = x * 4;
                    int alpha = dirty.Data[i + 3];
                    row[j + 3] = (byte)alpha;
                    for (int c = 0; c < 3; c++) row[j + c] = (byte)((dirty.Data[i + 2 - c] * alpha + 127) / 255);
                    bool expected = Inside(box, x, y) && alpha == 255;
                    Program.True(rows.Covers(x, y) == expected, "projected PNG mask matches work-pixel selection");
                }
                rows.Composite(y, row);
                OcrPageImage.BgraToStraightRgba(row);
                row.CopyTo(composited.Data, y * row.Length);
            }

            long rgb = 0;
            int compared = 0;
            var seams = new List<double>();
            for (int y = 0; y < dirty.Height; y++)
            for (int x = 0; x < dirty.Width; x++)
            {
                int i = (y * dirty.Width + x) * 4;
                Program.True(composited.Data[i + 3] == dirty.Data[i + 3], "unchanged alpha");
                if (!Inside(box, x, y) || dirty.Data[i + 3] < 255)
                {
                    Program.True(composited.Data.AsSpan(i, 4).SequenceEqual(dirty.Data.AsSpan(i, 4)),
                        "unchanged RGBA outside the picture mask");
                    continue;
                }
                for (int c = 0; c < 3; c++)
                {
                    rgb += Math.Abs(composited.Data[i + c] - truth.Data[i + c]);
                    compared++;
                }
                if (x == box.X) AddSeam(i, i - 4);
                if (x == box.X + box.Width - 1) AddSeam(i, i + 4);
                if (y == box.Y) AddSeam(i, i - dirty.Width * 4);
                if (y == box.Y + box.Height - 1) AddSeam(i, i + dirty.Width * 4);
            }
            double meanError = rgb / (double)compared;
            double seam = seams.Order().ElementAt((int)Math.Ceiling(seams.Count * .95) - 1);
            Program.Measurements[slope ? "i14_slope" : "i14_solid"] = new { meanError, p95 = seam, maskOffsetPixels = 0 };
            Program.True(meanError <= (slope ? 8 : 2), "mean RGB error within specification");
            Program.True(seam <= 12, "seam p95 within specification");

            void AddSeam(int a, int b)
            {
                seams.Add(Enumerable.Range(0, 3).Max(c => Math.Abs(composited.Data[a + c] - composited.Data[b + c])));
            }
        }

        var overlapping = RgbaImage.Filled(240, 190, 221, 215, 206);
        var second = new RepairRect(112, 87, 45, 40);
        Paint(overlapping, box, 27, 255);
        Paint(overlapping, second, 27, 255);
        var union = RegionRepair.Repair(overlapping, [box, second], null, false, default);
        Program.True(union.Outcome == RepairOutcome.Applied, "overlap repair");
        var occupied = new HashSet<(int X, int Y)>();
        foreach (var patch in union.Patches)
        for (int y = 0; y < patch.Height; y++)
        for (int x = 0; x < patch.Width; x++)
            if (patch.Mask[y * patch.Width + x] != 0)
                Program.True(occupied.Add((x + patch.X, y + patch.Y)), "overlap painted once");
        Program.True(occupied.Count == 52 * 44 + 45 * 40 - 26 * 22, "exact union");
        using var stop = new CancellationTokenSource();
        Reject(RegionRepair.Repair(overlapping, [box, second], null, false, stop.Token, _ => { stop.Cancel(); return true; }),
            RepairOutcome.Cancelled);
        Reject(RegionRepair.Repair(overlapping, [box], (_, _) => true, false, default), RepairOutcome.TooFewSamples);
        var clear = RgbaImage.Filled(240, 190, 0, 0, 0, 0);
        Paint(clear, box, 28, 255);
        Reject(RegionRepair.Repair(clear, [box], null, false, default), RepairOutcome.TooFewSamples);
        Reject(RegionRepair.Repair(overlapping, [new(0, 0, 100, 100)], null, false, default), RepairOutcome.OverLimit);
        var large = RgbaImage.Filled(2600, 2300, 224, 218, 208);
        Reject(RegionRepair.Repair(large, [new(20, 20, 1001, 1000)], null, false, default), RepairOutcome.OverLimit);
        var stripes = RgbaImage.Filled(240, 190, 224, 218, 208);
        Paint(stripes, box, 28, 255);
        for (int x = box.X; x < box.X + box.Width; x += 2)
            Paint(stripes, new(x, box.Y - 8, 1, 8), 10, 255);
        Reject(RegionRepair.Repair(stripes, [box], null, false, default), RepairOutcome.QualityRejected);
    }

    private static bool Inside(RepairRect r, int x, int y) => x >= r.X && y >= r.Y && x < r.X + r.Width && y < r.Y + r.Height;

    private static void Paint(RgbaImage image, RepairRect r, byte shade, byte alpha)
    {
        for (int y = r.Y; y < r.Y + r.Height; y++)
        for (int x = r.X; x < r.X + r.Width; x++)
        {
            int i = (y * image.Width + x) * 4;
            image.Data[i] = image.Data[i + 1] = image.Data[i + 2] = shade;
            image.Data[i + 3] = alpha;
        }
    }

    private static void Reject(RepairResult result, RepairOutcome outcome) =>
        Program.True(result.Outcome == outcome && result.Patches.Count == 0, $"expected {outcome} without a candidate, got {result.Outcome}");
}
