using DuplexScanPDF.Imaging;

namespace DuplexScanPDF.Imaging.Tests;

internal static class DetectTests
{
    internal sealed record Match(int Scene, Synthetic.Doc Truth, Quad? Found, double Iou, double CornerError);

    private static Pt[] Shift(Pt[] c, int k) => [.. Enumerable.Range(0, 4).Select(i => c[(i + k) % 4])];

    /// <summary>The detected corners in the order of the true ones (the detector cannot know which side is the top).</summary>
    internal static Quad Align(Quad found, Quad truth)
    {
        var f = found.Corners;
        int best = Enumerable.Range(0, 4).MinBy(k => Shift(f, k).Zip(truth.Corners).Sum(z => Pt.Distance(z.First, z.Second)));
        return Quad.FromCorners(Shift(f, best));
    }

    internal static double Iou(Quad a, Quad b)
    {
        double x0 = Math.Min(a.Corners.Min(c => c.X), b.Corners.Min(c => c.X)), x1 = Math.Max(a.Corners.Max(c => c.X), b.Corners.Max(c => c.X));
        double y0 = Math.Min(a.Corners.Min(c => c.Y), b.Corners.Min(c => c.Y)), y1 = Math.Max(a.Corners.Max(c => c.Y), b.Corners.Max(c => c.Y));
        double step = Math.Max(x1 - x0, y1 - y0) / 300;
        long both = 0, any = 0;
        for (double y = y0; y <= y1; y += step)
        for (double x = x0; x <= x1; x += step)
        {
            bool ia = a.Contains(new(x, y)), ib = b.Contains(new(x, y));
            if (ia && ib) both++;
            if (ia || ib) any++;
        }
        return any == 0 ? 0 : (double)both / any;
    }

    private static List<Match>? _matches;
    private static int _extra, _found, _guesses;

    internal static (int Guesses, int Extra) SyntheticOutlines()
    {
        Matches();
        return (_guesses, _extra);
    }

    /// <summary>Runs the detector on all scenes once; matches each true document to its best detected outline.</summary>
    internal static List<Match> Matches()
    {
        if (_matches is not null) return _matches;
        var list = new List<Match>();
        for (int s = 0; s < Program.SceneCount; s++)
        {
            var scene = Program.Scene(s);
            var detections = DocumentDetector.Detect(scene.Image);
            _guesses += detections.Count(d => d.Guess);
            var found = detections.Select(d => d.Corners).ToList();
            _found += found.Count;
            double diag = Math.Sqrt(scene.Image.Width * (double)scene.Image.Width + scene.Image.Height * (double)scene.Image.Height);
            var used = new HashSet<int>();
            foreach (var t in scene.Docs)
            {
                int bi = -1;
                double biou = 0;
                for (int i = 0; i < found.Count; i++)
                {
                    double iou = Iou(found[i], t.Corners);
                    if (iou > biou) { biou = iou; bi = i; }
                }
                Quad? q = bi >= 0 ? Align(found[bi], t.Corners) : null;
                double err = q is null ? double.NaN : q.Corners.Zip(t.Corners.Corners).Max(z => Pt.Distance(z.First, z.Second)) / diag;
                if (bi >= 0 && biou >= 0.9) used.Add(bi);
                list.Add(new(s, t, q, biou, err));
            }
            _extra += found.Count - used.Count;
            if (Program.Dump is not null) Png.Save(Overlay(scene, found), Path.Combine(Program.Dump, $"scene{s:00}.png"));
        }
        return _matches = list;
    }

    /// <summary>I1 detection >= 95% of documents (IoU >= 0.9); I2 extra outlines <= 5%; I3 corner error (largest corner
    /// of each document, share of the photo's diagonal) median <= 0.5%, 95th percentile <= 1.5%; I4 and I5 again with
    /// the detected corners.</summary>
    internal static void I1to3()
    {
        var m = Matches();
        int total = m.Count, hit = m.Count(x => x.Iou >= 0.9);
        double rate = (double)hit / total;
        double extra = _found == 0 ? 0 : (double)_extra / _found;
        var good = m.Where(x => x.Iou >= 0.9).ToList();
        var errs = good.Select(x => x.CornerError).ToList();
        double med = Program.Percentile(errs, 0.5), p95 = Program.Percentile(errs, 0.95);
        var rect = good.Select(x => PerspectiveTests.Rectify(Program.Scene(x.Scene), x.Truth, x.Found!)).ToList();
        double markerMean = rect.Count == 0 ? double.NaN : rect.Average(r => r.MarkerError);
        double aspectMax = rect.Count == 0 ? double.NaN : rect.Max(r => r.AspectError);
        Program.Measurements["i1_documents"] = total;
        Program.Measurements["i1_detected"] = hit;
        Program.Measurements["i1_rate"] = Math.Round(rate, 4);
        Program.Measurements["i2_outlines"] = _found;
        Program.Measurements["i2_extra"] = _extra;
        Program.Measurements["i3_corner_error_median"] = Math.Round(med, 5);
        Program.Measurements["i3_corner_error_p95"] = Math.Round(p95, 5);
        Program.Measurements["i4_detected_marker_error_mean"] = Math.Round(markerMean, 5);
        Program.Measurements["i5_detected_aspect_error_max"] = Math.Round(aspectMax, 5);
        foreach (var x in good)
        {
            var sc = Program.Scene(x.Scene);
            var ctr = new Pt(sc.Image.Width / 2.0, sc.Image.Height / 2.0);
            double ae = PerspectiveTests.Rectify(sc, x.Truth, x.Found!).AspectError;
            if (ae > 0.02)
                Console.WriteLine($"  aspect scene {x.Scene}: detected {ae:P2}, true-corner {PerspectiveTests.Rectify(sc, x.Truth, x.Truth.Corners).AspectError:P2}, f det {Perspective.Focal(x.Found!, ctr):0}, f true {Perspective.Focal(x.Truth.Corners, ctr):0}, side-ratio err {Math.Abs(Perspective.SideRatio(x.Found!) / (x.Truth.Page.Width / x.Truth.Page.Height) - 1):P2}, page {x.Truth.Page.Width:0}x{x.Truth.Page.Height:0}");
        }
        foreach (var x in m.Where(x => x.Iou < 0.9 || x.CornerError > 0.015))
            Console.WriteLine($"  scene {x.Scene} ({Program.Scene(x.Scene).Table}): IoU {x.Iou:0.000}, corner error {x.CornerError:P2}");
        var problems = new List<string>();
        if (rate < 0.95) problems.Add($"I1 detected {hit}/{total} = {rate:P1} (>= 95%)");
        if (extra > 0.05) problems.Add($"I2 extra outlines {_extra}/{_found} = {extra:P1} (<= 5%)");
        if (!(med <= 0.005)) problems.Add($"I3 median corner error {med:P2} (<= 0.5%)");
        if (!(p95 <= 0.015)) problems.Add($"I3 95th percentile corner error {p95:P2} (<= 1.5%)");
        if (!(markerMean <= 0.01)) problems.Add($"I4 mean marker error with detected corners {markerMean:P2} (<= 1%)");
        if (!(aspectMax <= 0.03)) problems.Add($"I5 largest aspect error with detected corners {aspectMax:P2} (<= 3%)");
        Program.True(problems.Count == 0, string.Join("; ", problems));
    }

    internal const int CloseUpCount = 12;

    /// <summary>I11 (added 2026-11-16 after the first M6 try: a real exam page with one side past the photo's edge got
    /// no outline, and boxes inside the page were taken for documents). Twelve close-ups, one page each with a ruled
    /// box in it and one whole side outside the photo. Thresholds written before the fix: the visible page found
    /// (IoU >= 0.9) in >= 11 of 12; at most 1 extra outline in all 12; corner error 95th percentile <= 1.5% of the
    /// diagonal (the same bound as I3).</summary>
    internal static void I11CloseUps()
    {
        int hit = 0, extra = 0;
        var errs = new List<double>();
        for (int s = 0; s < CloseUpCount; s++)
        {
            var scene = Synthetic.MakeCloseUp(s);
            var truth = scene.Docs[0].Corners;
            var found = DocumentDetector.Detect(scene.Image).Select(d => d.Corners).ToList();
            double diag = Math.Sqrt(scene.Image.Width * (double)scene.Image.Width + scene.Image.Height * (double)scene.Image.Height);
            int bi = -1;
            double biou = 0;
            for (int i = 0; i < found.Count; i++) { double iou = Iou(found[i], truth); if (iou > biou) { biou = iou; bi = i; } }
            bool ok = biou >= 0.9;
            if (ok)
            {
                hit++;
                var q = Align(found[bi], truth);
                errs.Add(q.Corners.Zip(truth.Corners).Max(z => Pt.Distance(z.First, z.Second)) / diag);
            }
            extra += found.Count - (ok ? 1 : 0);
            Console.WriteLine($"  close-up {s} ({scene.Table}): {found.Count} found, IoU {biou:0.000}" + (ok ? $", corner error {errs[^1]:P2}" : ""));
            if (Program.Dump is not null) Png.Save(Overlay(scene, found), Path.Combine(Program.Dump, $"closeup{s:00}.png"));
        }
        double p95 = errs.Count == 0 ? double.NaN : Program.Percentile(errs, 0.95);
        Program.Measurements["i11_closeups"] = CloseUpCount;
        Program.Measurements["i11_detected"] = hit;
        Program.Measurements["i11_extra"] = extra;
        Program.Measurements["i11_corner_error_p95"] = double.IsNaN(p95) ? -1 : Math.Round(p95, 5);
        var problems = new List<string>();
        if (hit < 11) problems.Add($"I11 detected {hit}/{CloseUpCount} (>= 11)");
        if (extra > 1) problems.Add($"I11 extra outlines {extra} (<= 1)");
        if (!(p95 <= 0.015)) problems.Add($"I11 95th percentile corner error {p95:P2} (<= 1.5%)");
        Program.True(problems.Count == 0, string.Join("; ", problems));
    }

    private static RgbaImage Overlay(Synthetic.Scene scene, List<Quad> found)
    {
        var img = scene.Image.Clone();
        foreach (var d in scene.Docs) Draw(img, d.Corners, 0, 255, 0);
        foreach (var q in found) Draw(img, q, 255, 0, 255);
        return img;
    }

    internal static void Draw(RgbaImage img, Quad q, byte r, byte g, byte b, int radius = 1, bool dashed = false)
    {
        var c = q.Corners;
        for (int s = 0; s < 4; s++)
        {
            Pt a = c[s], e = c[(s + 1) % 4];
            int n = (int)Pt.Distance(a, e) + 1;
            for (int k = 0; k <= n; k++)
            {
                if (dashed && k % 30 >= 18) continue;
                var p = a + (e - a) * ((double)k / n);
                for (int dy = -radius; dy <= radius; dy++)
                for (int dx = -radius; dx <= radius; dx++)
                {
                    int x = (int)p.X + dx, y = (int)p.Y + dy;
                    if (x < 0 || y < 0 || x >= img.Width || y >= img.Height) continue;
                    int i = (y * img.Width + x) * 4;
                    img.Data[i] = r; img.Data[i + 1] = g; img.Data[i + 2] = b;
                }
            }
        }
    }
}

/// <summary>Minimal PNG writer for debugging dumps (RGBA, zlib from the base library).</summary>
internal static class Png
{
    internal static void Save(RgbaImage img, string path)
    {
        using var raw = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(raw, System.IO.Compression.CompressionLevel.Fastest, true))
            for (int y = 0; y < img.Height; y++) { z.WriteByte(0); z.Write(img.Data, y * img.Width * 4, img.Width * 4); }
        using var f = File.Create(path);
        f.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr, img.Width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), img.Height);
        ihdr[8] = 8; ihdr[9] = 6;
        Chunk(f, "IHDR", ihdr);
        Chunk(f, "IDAT", raw.ToArray());
        Chunk(f, "IEND", []);
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        s.Write(len);
        var t = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(t);
        s.Write(data);
        uint crc = Crc(data, Crc(t, 0xFFFFFFFF)) ^ 0xFFFFFFFF;
        var c = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(c, crc);
        s.Write(c);
    }

    private static uint Crc(byte[] data, uint crc)
    {
        foreach (byte b in data)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
        }
        return crc;
    }
}
