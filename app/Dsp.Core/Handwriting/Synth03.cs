using P = (double X, double Y);

namespace DuplexScanPDF.Dsp.Handwriting;

/// <summary>glyphsense_synth_gs03: synthetic variants of the author's own templates (in memory only).</summary>
internal static class Synth03
{
    private const double BlendMaxDistance = .25;
    private const double Slant = .16, Rotate = 4.0, Width = .18, Height = .06, Elastic = .035, Components = .04, Tremor = .006, Ends = .08;

    private static (double X0, double Y0, double X1, double Y1) Box(IReadOnlyList<IReadOnlyList<P>> strokes)
    {
        double x0 = double.NaN, x1 = double.NaN, y0 = double.NaN, y1 = double.NaN; bool first = true;
        foreach (var s in strokes)
            foreach (var (x, y) in s)
            {
                if (first) { x0 = x1 = x; y0 = y1 = y; first = false; continue; }
                if (x < x0) x0 = x;
                if (x > x1) x1 = x;
                if (y < y0) y0 = y;
                if (y > y1) y1 = y;
            }
        if (first) throw new ArgumentException("min() arg is an empty sequence");
        return (x0, y0, x1, y1);
    }

    public static P[] Resample(IReadOnlyList<P> stroke, int n)
    {
        if (stroke.Count == 1 || n <= 1) return Enumerable.Repeat(stroke[0], Math.Max(1, n)).ToArray();
        var d = new double[stroke.Count];
        for (int i = 1; i < stroke.Count; i++) d[i] = d[i - 1] + Py.Hypot(stroke[i].X - stroke[i - 1].X, stroke[i].Y - stroke[i - 1].Y);
        double total = d[^1];
        if (total <= 0) return Enumerable.Repeat(stroke[0], n).ToArray();
        var output = new P[n]; int k = 0;
        for (int i = 0; i < n; i++)
        {
            double t = total * i / (n - 1);
            while (k < d.Length - 2 && d[k + 1] < t) k++;
            double seg = d[k + 1] - d[k];
            double u = seg <= 0 ? 0.0 : (t - d[k]) / seg;
            output[i] = (stroke[k].X + u * (stroke[k + 1].X - stroke[k].X), stroke[k].Y + u * (stroke[k + 1].Y - stroke[k].Y));
        }
        return output;
    }

    private static double[] SmoothNoise(int n, PythonRandom rng, double amp)
    {
        if (n <= 1) return new double[Math.Max(0, n)];
        var raw = new double[n];
        for (int i = 0; i < n; i++) raw[i] = rng.Gauss(0, 1);
        var output = new double[n]; double acc = 0;
        for (int i = 0; i < n; i++) { acc = .8 * acc + .2 * raw[i]; output[i] = acc; }
        double m = Py.Sum(output) / n;
        double peak = Math.Abs(output[0] - m);
        for (int i = 1; i < n; i++) peak = Py.Max(peak, Math.Abs(output[i] - m));
        if (peak == 0) peak = 1.0;
        return output.Select(v => amp * (v - m) / peak).ToArray();
    }

    private static P[] TrimExtend(P[] stroke, PythonRandom rng, double amt)
    {
        if (stroke.Length < 3) return stroke.ToArray();
        var pts = Resample(stroke, Math.Max(8, stroke.Length));
        int n = pts.Length;
        var output = pts.ToList();
        for (int end = 0; end < 2; end++)
        {
            double f = rng.Uniform(-amt, amt);
            int cut = (int)(Math.Abs(f) * n);
            if (f < 0 && cut != 0 && n - cut > 3)
            {
                if (end == 0) output.RemoveRange(0, Math.Min(cut, output.Count));
                else output.RemoveRange(Math.Max(0, output.Count - cut), Math.Min(cut, output.Count));
            }
            else if (f > 0)
            {
                P a = end == 0 ? output[1] : output[^2], b = end == 0 ? output[0] : output[^1];
                double dx = b.X - a.X, dy = b.Y - a.Y;
                var extra = Enumerable.Range(0, Math.Max(1, cut)).Select(i => (b.X + dx * (i + 1), b.Y + dy * (i + 1))).ToList();
                if (end == 0) { extra.Reverse(); output.InsertRange(0, extra); }
                else output.AddRange(extra);
            }
        }
        return output.ToArray();
    }

    public static P[][] Vary(P[][] strokes, PythonRandom rng)
    {
        if (strokes.Length == 0) return [];
        var (x0, y0, x1, y1) = Box(strokes);
        double cx = (x0 + x1) / 2, cy = (y0 + y1) / 2;
        double size = Py.Max(x1 - x0, y1 - y0, 1e-6);
        // strength 1.0: L[k] = v * 1.0 is v
        var output = strokes.Select(s => s.ToArray()).ToArray();
        output = output.Select(s => TrimExtend(s, rng, Ends)).ToArray();
        if (output.Length > 1)
            output = output.Select(s =>
            {
                double dx = rng.Uniform(-1, 1) * Components * size;
                double dy = rng.Uniform(-1, 1) * Components * size;
                return s.Select(p => (p.X + dx, p.Y + dy)).ToArray();
            }).ToArray();
        output = output.Select(s =>
        {
            var nx = SmoothNoise(s.Length, rng, Tremor * size);
            var ny = SmoothNoise(s.Length, rng, Tremor * size);
            return s.Select((p, i) => (p.X + nx[i], p.Y + ny[i])).ToArray();
        }).ToArray();
        var terms = new (double Fx, double Fy, double Pp, double Q)[2];
        for (int i = 0; i < 2; i++)
            terms[i] = (rng.Uniform(.5, 1.5), rng.Uniform(.5, 1.5), rng.Uniform(0, 2 * Math.PI), rng.Uniform(0, 2 * Math.PI));
        double a = Elastic * size / terms.Length;
        P Bend(P p)
        {
            double u = (p.X - x0) / size, v = (p.Y - y0) / size;
            double dx = Py.Sum(terms.Select(t => a * Math.Sin(2 * Math.PI * t.Fx * v + t.Pp)));
            double dy = Py.Sum(terms.Select(t => a * Math.Sin(2 * Math.PI * t.Fy * u + t.Q)));
            return (p.X + dx, p.Y + dy);
        }
        output = output.Select(s => s.Select(Bend).ToArray()).ToArray();
        double k = rng.Uniform(-Slant, Slant);
        double ang = Py.Radians(rng.Uniform(-Rotate, Rotate));
        double sx = 1 + rng.Uniform(-Width, Width);
        double sy = 1 + rng.Uniform(-Height, Height);
        double ca = Math.Cos(ang), sa = Math.Sin(ang);
        P Affine(P p)
        {
            double x = p.X - cx, y = p.Y - cy;
            x = x - k * y;
            x *= sx; y *= sy;
            return (cx + ca * x - sa * y, cy + sa * x + ca * y);
        }
        return output.Select(s => s.Select(p => { var q = Affine(p); return (Py.Round(q.X, 4), Py.Round(q.Y, 4)); }).ToArray()).ToArray();
    }

    public static P[][]? Blend(P[][] a, P[][] b, double t)
    {
        if (a.Length == 0 || a.Length != b.Length) return null;
        var output = new List<P[]>();
        for (int s = 0; s < a.Length; s++)
        {
            int n = Math.Max(Math.Max(a[s].Length, b[s].Length), 8);
            var ra = Resample(a[s], n); var rb = Resample(b[s], n);
            if (Py.Dist(ra[0], rb[^1]) + Py.Dist(ra[^1], rb[0]) < Py.Dist(ra[0], rb[0]) + Py.Dist(ra[^1], rb[^1]))
                rb = rb.Reverse().ToArray();
            var ba0 = Box(a);
            double size = Py.Max(ba0.X1 - ba0.X0, ba0.Y1 - ba0.Y0, 1e-6);
            if (Py.Sum(ra.Zip(rb, (p, q) => Py.Dist(p, q))) / n > BlendMaxDistance * size) return null;
            output.Add(ra.Zip(rb, (p, q) => (Py.Round((1 - t) * p.X + t * q.X, 4), Py.Round((1 - t) * p.Y + t * q.Y, 4))).ToArray());
        }
        var bx = Box(output); var ba = Box(a); var bb = Box(b);
        if (bx.X1 - bx.X0 < .6 * Py.Min(ba.X1 - ba.X0, bb.X1 - bb.X0)) return null;
        if (bx.Y1 - bx.Y0 < .6 * Py.Min(ba.Y1 - ba.Y0, bb.Y1 - bb.Y0)) return null;
        return output.ToArray();
    }

    public static List<BankItem> Synthesize(List<BankItem> items, int perTemplate, int seed)
    {
        var output = new List<BankItem>();
        var byChar = new Dictionary<string, List<BankItem>>(StringComparer.Ordinal);
        foreach (var it in items)
        {
            if (!byChar.TryGetValue(it.Char, out var list)) byChar[it.Char] = list = [];
            list.Add(it);
        }
        foreach (var it in items)
        {
            var rng = new PythonRandom($"{seed}|{it.Char}|{it.Variant}|");
            for (int k = 0; k < perTemplate; k++) output.Add(Item(it, Vary(it.Strokes, rng)));
            foreach (var other in byChar[it.Char])
                if (Py.Compare(other.Variant, it.Variant) > 0)
                {
                    double t = rng.Uniform(.3, .7);
                    var mixed = Blend(it.Strokes, other.Strokes, t);
                    if (mixed is { Length: > 0 }) output.Add(Item(it, mixed));
                }
        }
        return output;
    }

    private static BankItem Item(BankItem src, P[][] strokes)
    {
        var (x0, y0, x1, y1) = Box(strokes);
        return new BankItem
        {
            Char = src.Char, Category = src.Category, Variant = "synth", Guide = src.Guide, Provenance = AuthorBank.Synthetic,
            Box = [Py.Round(x0, 4), Py.Round(y0, 4), Py.Round(x1, 4), Py.Round(y1, 4)], Strokes = strokes,
        };
    }
}
