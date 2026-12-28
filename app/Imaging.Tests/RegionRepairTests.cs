using System.Diagnostics;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Shell.UI.Restore;

namespace DuplexScanPDF.Imaging.Tests;

internal static class RegionRepairTests
{
    private static RepairResult Repair(RgbaImage paper, params RepairRect[] boxes) =>
        RegionRepair.Repair(paper, boxes, null, false, default);

    private static void Paint(RgbaImage image, RepairRect r, byte red, byte green, byte blue, byte? alpha = null)
    {
        for (int y = r.Y; y < r.Y + r.Height; y++)
        for (int x = r.X; x < r.X + r.Width; x++)
        {
            int i = (y * image.Width + x) * 4;
            image.Data[i] = red;
            image.Data[i + 1] = green;
            image.Data[i + 2] = blue;
            if (alpha is { } a) image.Data[i + 3] = a;
        }
    }

    private static RgbaImage Composite(RgbaImage image, RepairResult repair)
    {
        var composed = image.Clone();
        foreach (var patch in repair.Patches)
            for (int y = 0; y < patch.Height; y++)
            for (int x = 0; x < patch.Width; x++)
            {
                int i = y * patch.Width + x;
                if (patch.Mask[i] == 1)
                    patch.Rgba.AsSpan(i * 4, 4).CopyTo(composed.Data.AsSpan(((patch.Y + y) * image.Width + patch.X + x) * 4));
            }
        return composed;
    }

    internal static void I12()
    {
        var box = new RepairRect(86, 65, 52, 44);
        var random = new Random(4812);
        string[] cases = ["solid", "colored", "slope", "print"];
        foreach (string name in cases)
        {
            var clean = new RgbaImage(240, 190);
            for (int y = 0; y < clean.Height; y++)
            for (int x = 0; x < clean.Width; x++)
            {
                int i = (y * clean.Width + x) * 4, jitter = random.Next(-1, 2);
                int shadow = name == "slope" ? (x * 2 + y) / 8 : 0;
                clean.Data[i] = (byte)(name == "colored" ? 187 + jitter : 232 - shadow + jitter);
                clean.Data[i + 1] = (byte)(name == "colored" ? 211 + jitter : 232 - shadow + jitter);
                clean.Data[i + 2] = (byte)(name == "colored" ? 229 + jitter : 232 - shadow + jitter);
                clean.Data[i + 3] = 255;
            }
            if (name == "print")
            {
                Paint(clean, new(110, 59, 2, 4), 28, 30, 32);
                Paint(clean, new(113, 57, 2, 5), 28, 30, 32);
                Paint(clean, new(116, 58, 4, 1), 28, 30, 32);
            }
            var dirty = clean.Clone();
            Paint(dirty, box, 61, 38, 50);
            var original = (byte[])dirty.Data.Clone();
            var repair = Repair(dirty, box);
            Program.True(repair.Outcome == RepairOutcome.Applied, name + " applies: " + repair.Outcome);
            var result = Composite(dirty, repair);
            Program.True(dirty.Data.AsSpan().SequenceEqual(original), name + " input unchanged");
            for (int y = 0; y < dirty.Height; y++)
            for (int x = 0; x < dirty.Width; x++)
            {
                if (x >= box.X && x < box.X + box.Width && y >= box.Y && y < box.Y + box.Height) continue;
                int i = (y * dirty.Width + x) * 4;
                Program.True(result.Data.AsSpan(i, 4).SequenceEqual(dirty.Data.AsSpan(i, 4)), name + " outside unchanged");
            }
            var before = Measure(clean, dirty, box);
            var after = Measure(clean, result, box);
            Program.Measurements["i12_" + name] = new { beforeMae = before.Mae, afterMae = after.Mae, beforeSeamP95 = before.Seam, afterSeamP95 = after.Seam };
            Program.True(after.Mae <= (name == "slope" ? 8 : 2), name + " mean RGB error");
            Program.True(after.Seam <= 12, name + " seam p95");
        }

        var evenBand = RgbaImage.Filled(240, 190, 203, 203, 203);
        Paint(evenBand, box, 61, 38, 50);
        for (int x = box.X; x < box.X + box.Width; x++)
        {
            byte color = (byte)((x & 1) == 0 ? 183 : 223);
            Paint(evenBand, new(x, box.Y - 8, 1, 8), color, color, color);
        }
        Program.True(Repair(evenBand, box).Outcome == RepairOutcome.Applied, "even sample count uses the average of both middle values");

        var variance = RgbaImage.Filled(240, 190, 225, 225, 225);
        Paint(variance, box, 61, 38, 50);
        for (int x = box.X; x < box.X + box.Width; x += 2) Paint(variance, new(x, box.Y - 8, 1, 8), 10, 10, 10);
        var jump = RgbaImage.Filled(240, 190, 225, 225, 225);
        Paint(jump, box, 61, 38, 50);
        Paint(jump, new(box.X + 12, box.Y - 1, 25, 1), 10, 10, 10);
        // The latter has 25 / 416 outliers in its top band, and 25 / 192 edge jumps.
        foreach (var paper in new[] { variance, jump })
        {
            var separate = new RepairRect(174, 25, 15, 15);
            Paint(paper, separate, 18, 22, 27);
            var input = (byte[])paper.Data.Clone();
            var rejected = Repair(paper, separate, box);
            Program.True(rejected.Outcome == RepairOutcome.QualityRejected && rejected.Patches.Count == 0, "quality gate rejects full batch");
            Program.True(input.AsSpan().SequenceEqual(paper.Data), "quality rejection changes no pixels");
        }
    }

    private static (double Mae, int Seam) Measure(RgbaImage clean, RgbaImage actual, RepairRect b)
    {
        long sum = 0;
        var seam = new List<int>();
        for (int y = b.Y; y < b.Y + b.Height; y++)
        for (int x = b.X; x < b.X + b.Width; x++)
        {
            int i = (y * clean.Width + x) * 4;
            for (int c = 0; c < 3; c++) sum += Math.Abs(clean.Data[i + c] - actual.Data[i + c]);
            if (x == b.X) Pair(i, i - 4);
            if (x == b.X + b.Width - 1) Pair(i, i + 4);
            if (y == b.Y) Pair(i, i - clean.Width * 4);
            if (y == b.Y + b.Height - 1) Pair(i, i + clean.Width * 4);
        }
        seam.Sort();
        return ((double)sum / (3 * b.Width * b.Height), seam[(int)Math.Ceiling(0.95 * seam.Count) - 1]);

        void Pair(int a, int b0)
        {
            int max = 0;
            for (int c = 0; c < 3; c++)
                max = Math.Max(max, Math.Abs((actual.Data[a + c] - actual.Data[b0 + c]) - (clean.Data[a + c] - clean.Data[b0 + c])));
            seam.Add(max);
        }
    }

    internal static void I13()
    {
        var paper = RgbaImage.Filled(120, 100, 220, 170, 240);
        var a = new RepairRect(16, 15, 27, 28);
        var b = new RepairRect(34, 24, 23, 24);
        Paint(paper, a, 11, 22, 33);
        Paint(paper, b, 11, 22, 33);
        var forward = Repair(paper, a, b);
        var reverse = Repair(paper, new(a.X + a.Width, a.Y + a.Height, -a.Width, -a.Height), b, a);
        Program.True(forward.Outcome == RepairOutcome.Applied && reverse.Outcome == RepairOutcome.Applied, "overlap and reversed bounds repair");
        Program.True(Composite(paper, forward).Data.AsSpan().SequenceEqual(Composite(paper, reverse).Data), "same union pixels");
        Program.True(forward.Patches.Sum(p => p.Mask.Sum(v => (int)v)) == 27 * 28 + 23 * 24 - 9 * 19, "overlap counted once");

        var edge = RgbaImage.Filled(120, 100, 220, 220, 220, 0);
        Paint(edge, new(0, 0, 45, 55), 220, 220, 220, 255);
        var edgeBox = new RepairRect(0, 0, 15, 22);
        Paint(edge, edgeBox, 0, 0, 0);
        Paint(edge, new(2, 2, 1, 1), 12, 24, 36, 0);
        Paint(edge, new(4, 4, 1, 1), 0, 0, 0, 130);
        var applied = Repair(edge, edgeBox);
        Program.True(applied.Outcome == RepairOutcome.Applied, "edge with two usable sides");
        var cleaned = Composite(edge, applied);
        Program.True(cleaned.Data.AsSpan((2 * edge.Width + 2) * 4, 4).SequenceEqual(new byte[] { 12, 24, 36, 0 }), "zero alpha keeps RGB");
        Program.True(cleaned.Data.AsSpan((4 * edge.Width + 4) * 4, 4).SequenceEqual(new byte[] { 220, 220, 220, 130 }), "partial alpha keeps alpha and gets repaired");
        var binary = RegionRepair.Repair(edge, [edgeBox], null, true, default);
        Program.True(binary.Outcome == RepairOutcome.QualityRejected, "seam check uses binary output");
        var bw = RgbaImage.Filled(120, 100, 255, 255, 255);
        Paint(bw, edgeBox, 0, 0, 0);
        binary = RegionRepair.Repair(bw, [edgeBox], null, true, default);
        Program.True(binary.Outcome == RepairOutcome.Applied && binary.Patches.All(p => p.Rgba.Where((_, i) => i % 4 != 3).All(v => v is 0 or 255)), "binary RGB");

        Reject(edge, [new(70, 50, 10, 12)], RepairOutcome.TooFewSamples);
        var transparentBand = RgbaImage.Filled(120, 100, 255, 255, 255, 0);
        Paint(transparentBand, a, 0, 0, 0, 255);
        Reject(transparentBand, [a], RepairOutcome.TooFewSamples);
        var transparentRegion = RgbaImage.Filled(120, 100, 220, 220, 220);
        Paint(transparentRegion, a, 11, 17, 27, 0);
        Reject(transparentRegion, [a], RepairOutcome.TooFewSamples);
        var blocked = RegionRepair.Repair(paper, [a, b], (_, _) => true, false, default);
        Program.True(blocked.Outcome == RepairOutcome.TooFewSamples && blocked.Patches.Count == 0, "existing patches cannot supply samples");
        Reject(paper, [new(119, 90, 8, 0)], RepairOutcome.TooSmall);
        Reject(paper, [new(0, 0, 120, 100)], RepairOutcome.OverLimit);
        Reject(paper, Enumerable.Repeat(a, 9).ToArray(), RepairOutcome.OverLimit);
        CheckEffectiveLimit(120, 100, new(20, 20, 60, 45), new(30, 30, 30, 10), 2_400);
        CheckEffectiveLimit(2300, 2200, new(30, 30, 1001, 1000), new(40, 40, 100, 10), 1_000_000);
        Reject(RgbaImage.Filled(80, 80, 220, 220, 220), [a], RepairOutcome.NoChange);
        var cross = RgbaImage.Filled(220, 220, 220, 220, 220, 0);
        var cross1 = new RepairRect(109, 0, 3, 220);
        var cross2 = new RepairRect(0, 109, 220, 3);
        Paint(cross, cross1, 10, 10, 10, 255);
        Paint(cross, cross2, 10, 10, 10, 255);
        Reject(cross, [cross1, cross2], RepairOutcome.TooFewSamples);

        using var cancel = new CancellationTokenSource();
        var input = (byte[])paper.Data.Clone();
        var late = RegionRepair.Repair(paper, [a, b], null, false, cancel.Token, _ =>
        {
            cancel.Cancel();
            return true;
        });
        Program.True(late.Outcome == RepairOutcome.Cancelled && late.Patches.Count == 0 &&
            input.AsSpan().SequenceEqual(paper.Data), "cancel when candidate exists leaves no patches");
    }

    private static void CheckEffectiveLimit(int width, int height, RepairRect box, RepairRect clear, int limit)
    {
        var paper = RgbaImage.Filled(width, height, 220, 220, 220);
        Paint(paper, box, 10, 20, 30);
        Paint(paper, clear, 12, 24, 36, 0);
        var result = Repair(paper, box);
        Program.True(result.Outcome == RepairOutcome.Applied && result.Patches.Sum(p => p.Mask.Count(v => v != 0)) == limit,
            $"geometric union exceeds {limit}, but its effective mask fits exactly");
        Paint(paper, new(clear.X, clear.Y, 1, 1), 12, 24, 36, 1);
        Reject(paper, [box], RepairOutcome.OverLimit);
    }

    private static void Reject(RgbaImage paper, RepairRect[] boxes, RepairOutcome expected)
    {
        var pixels = (byte[])paper.Data.Clone();
        var r = Repair(paper, boxes);
        Program.True(r.Outcome == expected && r.Patches.Count == 0, $"expected {expected}, got {r.Outcome}");
        Program.True(pixels.AsSpan().SequenceEqual(paper.Data), "rejected input unchanged");
    }

    internal static RepairRect[] LargeRegions() => [.. Enumerable.Range(0, 8)
        .Select(i => new RepairRect(120 + i % 4 * 900, 120 + i / 4 * 1100, 500, 250))];

    internal static void P2()
    {
        var paper = RgbaImage.Filled(4000, 3000, 234, 232, 222);
        var boxes = LargeRegions();
        foreach (var box in boxes) Paint(paper, box, 15, 16, 17);
        var runs = new List<(double Repair, double Preview, double Total, long Work)>();
        var budget = new RestoreRetouchBudget();
        using var process = Process.GetCurrentProcess();
        for (int trial = -1; trial < 5; trial++)
        {
            long allocated = GC.GetTotalAllocatedBytes(true);
            var all = Stopwatch.StartNew();
            var r = Repair(paper, boxes);
            double repair = all.Elapsed.TotalMilliseconds;
            Program.True(r.Outcome == RepairOutcome.Applied && r.Patches.Sum(p => p.Mask.Sum(v => (int)v)) == 1_000_000, "P2 one million pixels repaired");
            var previewClock = Stopwatch.StartNew();
            var batch = new RetouchBatch(boxes, r.Patches);
            var snapshot = new RestoreComposite(paper, RetouchHistory.Empty.Append(batch));
            var (w, h) = RestoreComposite.ScaledSize(paper.Width, paper.Height, RestoreViewModel.PreviewSide);
            using var work = budget.Reserve(batch.Bytes + 4L * w * h);
            var preview = new RgbaImage(w, h);
            for (int y = 0; y < h; y++) snapshot.CopyScaledRow(y, w, h, preview.Data.AsSpan(y * w * 4, w * 4));
            Program.True(preview.Data[(60 * w + 60) * 4] == 234, "corrected preview includes the patch");
            double thumb = previewClock.Elapsed.TotalMilliseconds;
            long used = GC.GetTotalAllocatedBytes(true) - allocated;
            Program.True(used <= RestoreRetouchBudget.WorkLimit && budget.Usage.PeakWork <= RestoreRetouchBudget.WorkLimit, "P2 allocation limit");
            if (trial >= 0) runs.Add((repair, thumb, all.Elapsed.TotalMilliseconds, used));
        }
        Program.Measurements["p2_runs"] = runs.Select(r => new { algorithm_ms = r.Repair, preview_ms = r.Preview, total_ms = r.Total, allocated_bytes = r.Work }).ToArray();
        Program.Measurements["p2_median_algorithm_ms"] = runs.Select(r => r.Repair).Order().ElementAt(2);
        Program.Measurements["p2_median_preview_ms"] = runs.Select(r => r.Preview).Order().ElementAt(2);
        Program.Measurements["p2_median_total_ms"] = runs.Select(r => r.Total).Order().ElementAt(2);
        Program.Measurements["p2_peak_reserved_work_bytes"] = budget.Usage.PeakWork;
        Program.Measurements["p2_peak_managed_trial_bytes"] = runs.Max(r => r.Work);
        process.Refresh();
        Program.Measurements["p2_process_peak_working_set_bytes"] = process.PeakWorkingSet64;

        var interleaved = RgbaImage.Filled(380, 360, 234, 232, 222);
        RepairRect[] crossed =
        [
            new(40, 22, 9, 260), new(78, 24, 11, 262), new(117, 26, 13, 264), new(159, 28, 15, 266),
            new(23, 52, 240, 10), new(25, 97, 241, 12), new(27, 143, 242, 14), new(29, 193, 243, 16),
        ];
        foreach (var box in crossed) Paint(interleaved, box, 15, 16, 17);
        long reserved = RestoreViewModel.SolverWorkBytes(crossed);
        using var solver = budget.Reserve(reserved);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var repairResult = Repair(interleaved, crossed);
        long usedBySolver = GC.GetAllocatedBytesForCurrentThread() - before;
        Program.True(repairResult.Outcome == RepairOutcome.Applied, "eight interleaved rectangles repair");
        Program.True(usedBySolver <= reserved, $"interleaved solver allocated {usedBySolver} bytes within its {reserved}-byte reservation");
        Program.Measurements["p2_interleaved_allocated_bytes"] = usedBySolver;
        Program.Measurements["p2_interleaved_reserved_bytes"] = reserved;
    }
}
