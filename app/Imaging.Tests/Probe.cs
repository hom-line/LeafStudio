using DuplexScanPDF.Shell.UI.Restore;

namespace DuplexScanPDF.Imaging.Tests;

/// <summary>--detect: runs the automatic outlines on one picture and prints them (a diagnostic, not a test). With
/// --out it also writes the picture with the outlines drawn in red.</summary>
internal static class Probe
{
    public static int Detect(string path, string? output)
    {
        var img = path.StartsWith("closeup:", StringComparison.Ordinal) ? Synthetic.MakeCloseUp(int.Parse(path[8..])).Image : ImageIo.Decode(path);
        var small = img.Reduce(DocumentDetector.WorkSide, out double factor);
        var gray = DocumentDetector.Blur(small.ToGray(), small.Width, small.Height, 2.5);
        var mag = DocumentDetector.Gradient(gray, small.Width, small.Height);
        float thr = DocumentDetector.EdgeThreshold(mag);
        if (Environment.GetEnvironmentVariable("PROBE_TRACE") == "1") LineQuad.Trace = m => Console.WriteLine("    " + m);
        var lq = LineQuad.Find(gray, small.Width, small.Height, thr);
        LineQuad.Trace = null;
        if (Environment.GetEnvironmentVariable("PROBE_QUAD") is { } pq)
        {
            var v = pq.Split(',').Select(double.Parse).ToArray();
            var mq = new Quad(new(v[0], v[1]), new(v[2], v[3]), new(v[4], v[5]), new(v[6], v[7])).Scale(1 / factor);
            Console.WriteLine("  given outline: " + LineQuad.Explain(gray, small.Width, small.Height, thr, mq));
        }
        Console.WriteLine($"  threshold {thr:0.0}; line outline: " + (lq is null ? "none" : $"support {lq.Support:0.000}, borders {lq.BorderSides}, " + string.Join(" ", lq.Quad.Scale(factor).Corners.Select(c => $"({c.X:0},{c.Y:0})"))));
        var found = DocumentDetector.Detect(img);
        Console.WriteLine($"{Path.GetFileName(path)}: {img.Width}x{img.Height}, {found.Count} found");
        foreach (var d in found)
            Console.WriteLine("  conf " + d.Confidence.ToString("0.000") + "  " + string.Join("  ", d.Corners.Corners.Select(c => $"({c.X:0},{c.Y:0})")));
        if (output is null) return 0;
        var o = img.Clone();
        int t = Math.Max(1, Math.Max(img.Width, img.Height) / 400);
        foreach (var d in found)
        {
            var c = d.Corners.Corners;
            for (int s = 0; s < 4; s++) Line(o, c[s], c[(s + 1) % 4], t);
        }
        using var f = File.Create(output);
        ImageIo.EncodePng(o, f);
        return 0;
    }

    private static void Line(RgbaImage img, Pt a, Pt b, int t)
    {
        int n = (int)Math.Ceiling(Pt.Distance(a, b)) + 1;
        for (int i = 0; i <= n; i++)
        {
            double x = a.X + (b.X - a.X) * i / n, y = a.Y + (b.Y - a.Y) * i / n;
            for (int dy = -t; dy <= t; dy++)
            for (int dx = -t; dx <= t; dx++)
            {
                int xx = (int)x + dx, yy = (int)y + dy;
                if (xx < 0 || yy < 0 || xx >= img.Width || yy >= img.Height) continue;
                int k = (yy * img.Width + xx) * 4;
                img.Data[k] = 255; img.Data[k + 1] = 0; img.Data[k + 2] = 0; img.Data[k + 3] = 255;
            }
        }
    }
}
