using System.Diagnostics;
using DuplexScanPDF.Imaging.Enhance;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S5.1e2 (E4 A): the Pillow drawing pieces of GlyphSense against Pillow 13 itself, made on the spot by
/// tools/s51e2_pillow_probe.py (every width-2 segment and every 3x3 ellipse on a 40x40 mask, 4,000 masks through the
/// filters and resizes, every crop size of affine_mask, 20,000 random resize sizes). Bit-exact.</summary>
internal static partial class Program
{
    /// <summary>Runs a tools/ script with the worktree-isolated Python environment (as T207) and returns its output folder.</summary>
    private static string RunE2Probe(string script, string name, params string[] parts)
    {
        string folder = Path.Combine(_repo, "tmp", "e2run-" + name + "-" + Guid.NewGuid().ToString("N")[..8]);
        RunE2Tool(script, [folder, .. parts]);
        return folder;
    }

    /// <summary>A new folder under the repository's tmp for a reference made on the spot (S5.1e2 tests).</summary>
    private static string E2Folder(string name)
    {
        string folder = Path.Combine(_repo, "tmp", "e2run-" + name + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>tools/<paramref name="script"/> with <paramref name="args"/> in the worktree-isolated Python environment; its output.</summary>
    private static string RunE2Tool(string script, string[] args)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("LEAF_TEST_PYTHON") ?? Python())
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = _repo,
        };
        foreach (string arg in Py413b([Path.Combine(_repo, "tools", script), .. args])) start.ArgumentList.Add(arg);
        string env = E2Folder("env");   // a fresh APPDATA each time: no memory file from another run
        start.Environment["APPDATA"] = Path.Combine(env, "appdata");
        start.Environment["LOCALAPPDATA"] = Path.Combine(env, "localappdata");
        start.Environment["TEMP"] = Path.Combine(env, "temp");
        start.Environment["TMP"] = start.Environment["TEMP"];
        start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        start.Environment["OPENBLAS_NUM_THREADS"] = "1";
        start.Environment["PYTHONPATH"] = @"C:\Users\USER\AppData\Roaming\Python\Python312\site-packages";
        foreach (string key in new[] { "APPDATA", "LOCALAPPDATA", "TEMP" }) Directory.CreateDirectory(start.Environment[key]!);
        using var p = Process.Start(start)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        string err = p.StandardError.ReadToEnd();
        if (!p.WaitForExit(1_200_000)) { p.Kill(true); throw new TimeoutException(script); }
        True(p.ExitCode == 0, script + " ran: " + (stdout.Result + err).Trim());
        return stdout.Result;
    }

    private static void T216HandwritingPillow()
    {
        string folder = S53aRef("t216");
        {
            var failures = new List<string>();
            void Fail(string what) { if (failures.Count < 40) failures.Add(what); }
            // ---- width-2 segments
            byte[] lines = S53aBytes(Path.Combine(folder, "lines2.bin"));
            Eq(40 * 40 * 40 * 40 * 8, lines.Length, "every segment of a 40x40 mask");
            int lineDiff = 0, index = 0;
            var image = new byte[1600];
            for (int x0 = 0; x0 < 40; x0++)
            for (int y0 = 0; y0 < 40; y0++)
            for (int x1 = 0; x1 < 40; x1++)
            for (int y1 = 0; y1 < 40; y1++, index++)
            {
                Array.Clear(image);
                PillowGlyph.Line(image, 40, 40, x0, y0, x1, y1, 2, 255);
                if (BitConverter.ToUInt32(lines, index * 8) != Crc32(image) || BitConverter.ToUInt32(lines, index * 8 + 4) != Adler32(image))
                {
                    lineDiff++;
                    Fail($"line ({x0},{y0})-({x1},{y1})");
                }
            }
            // ---- 3x3 ellipses
            byte[] ellipses = S53aBytes(Path.Combine(folder, "ellipse.bin"));
            int ellipseDiff = 0;
            for (int x = 0; x < 40; x++)
            for (int y = 0; y < 40; y++)
            {
                Array.Clear(image);
                PillowGlyph.Ellipse3(image, 40, 40, x, y, 255);
                if (!image.AsSpan().SequenceEqual(ellipses.AsSpan((x * 40 + y) * 1600, 1600))) { ellipseDiff++; Fail($"ellipse ({x},{y})"); }
            }
            // ---- filters and resizes
            using var ops = new BinaryReader(new MemoryStream(S53aBytes(Path.Combine(folder, "ops.bin"))));
            int count = ops.ReadInt32();
            var diffs = new Dictionary<string, int> { ["max3"] = 0, ["max5"] = 0, ["bilinear24"] = 0, ["bicubic20"] = 0, ["bbox"] = 0, ["affine"] = 0 };
            for (int n = 0; n < count; n++)
            {
                byte[] mask = ops.ReadBytes(1600);
                void Check(string name, byte[] actual, byte[] expected)
                {
                    if (actual.AsSpan().SequenceEqual(expected)) return;
                    diffs[name]++;
                    Fail($"{name} mask {n}");
                }
                Check("max3", PillowGlyph.MaxFilter(mask, 40, 40, 3), ops.ReadBytes(1600));
                Check("max5", PillowGlyph.MaxFilter(mask, 40, 40, 5), ops.ReadBytes(1600));
                Check("bilinear24", PillowGlyph.Resize(mask, 40, 40, 24, 24, PillowGlyph.Filter.Bilinear), ops.ReadBytes(576));
                Check("bicubic20", PillowGlyph.Resize(mask, 40, 40, 20, 20, PillowGlyph.Filter.Bicubic), ops.ReadBytes(400));
                int l = ops.ReadInt32(), t = ops.ReadInt32(), r = ops.ReadInt32(), b = ops.ReadInt32(), fw = ops.ReadInt32(), fh = ops.ReadInt32();
                var box = PillowGlyph.GetBbox(mask, 40, 40);
                if (l < 0)
                {
                    if (box is not null) { diffs["bbox"]++; Fail($"bbox mask {n}"); }
                    continue;
                }
                byte[] expectedFit = ops.ReadBytes(fw * fh);
                if (box != (l, t, r, b)) { diffs["bbox"]++; Fail($"bbox mask {n}"); continue; }
                byte[] crop = PillowGlyph.Crop(mask, 40, l, t, r, b);
                Check("affine", PillowGlyph.Resize(crop, r - l, b - t, fw, fh, PillowGlyph.Filter.Bilinear), expectedFit);
            }
            // ---- every crop size of affine_mask
            using var crops = new BinaryReader(new MemoryStream(S53aBytes(Path.Combine(folder, "crops.bin"))));
            int cropDiff = 0;
            for (int w = 1; w <= 40; w++)
            for (int h = 1; h <= 40; h++)
            {
                byte[] data = crops.ReadBytes(w * h);
                int tw = w >= 5 ? 32 : w, th = h >= 5 ? 32 : h;
                byte[] expected = crops.ReadBytes(tw * th);
                if (!PillowGlyph.Resize(data, w, h, tw, th, PillowGlyph.Filter.Bilinear).AsSpan().SequenceEqual(expected))
                {
                    cropDiff++;
                    failures.Insert(0, $"crop {w}x{h} -> {tw}x{th}");
                }
            }
            // ---- random sizes 1..64 both ways, BILINEAR and BICUBIC (which pass Pillow runs first)
            using var orders = new BinaryReader(new MemoryStream(S53aBytes(Path.Combine(folder, "orders.bin"))));
            int orderCount = orders.ReadInt32(), orderDiff = 0;
            Eq(20000, orderCount, "random resize sizes");
            for (int n = 0; n < orderCount; n++)
            {
                int w = orders.ReadInt32(), h = orders.ReadInt32(), tw = orders.ReadInt32(), th = orders.ReadInt32(), f = orders.ReadInt32();
                byte[] data = orders.ReadBytes(w * h), expected = orders.ReadBytes(tw * th);
                var filter = f == 0 ? PillowGlyph.Filter.Bilinear : PillowGlyph.Filter.Bicubic;
                if (!PillowGlyph.Resize(data, w, h, tw, th, filter).AsSpan().SequenceEqual(expected))
                {
                    orderDiff++;
                    Fail($"resize {w}x{h} -> {tw}x{th} ({filter})");
                }
            }
            Measurements["t216_resize_size_differences"] = orderDiff;
            Measurements["t216_line_differences"] = lineDiff;
            Measurements["t216_ellipse_differences"] = ellipseDiff;
            Measurements["t216_crop_differences"] = cropDiff;
            foreach (var (k, v) in diffs) Measurements["t216_" + k + "_differences"] = v;
            if (failures.Count > 0)
                throw new InvalidOperationException($"lines {lineDiff}, ellipses {ellipseDiff}, crops {cropDiff}, sizes {orderDiff}, " +
                    string.Join(", ", diffs.Select(d => d.Key + " " + d.Value)) + "; first: " + string.Join(" | ", failures));
        }
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }

    private static uint Adler32(ReadOnlySpan<byte> data)
    {
        uint a = 1, b = 0;
        foreach (byte value in data) { a = (a + value) % 65521; b = (b + a) % 65521; }
        return (b << 16) | a;
    }
}
