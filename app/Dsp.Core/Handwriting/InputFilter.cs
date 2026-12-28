using P = (double X, double Y);

namespace DuplexScanPDF.Dsp.Handwriting;

/// <summary>glyphsense_input_filter: the shaky-hand filter (防手抖) used for recognition only.</summary>
internal static class InputFilter
{
    private const int TremorWindow = 21;
    private const double TremorThreshold = .25, Step = .012;

    private static List<P> Resample(IReadOnlyList<P> s, double step)
    {
        var output = new List<P> { s[0] };
        for (int i = 0; i + 1 < s.Count; i++)
        {
            var (x0, y0) = s[i]; var (x1, y1) = s[i + 1];
            double d = Py.Hypot(x1 - x0, y1 - y0);
            int n = step > 0 ? Math.Max(1, (int)(d / step)) : 1;
            for (int k = 1; k <= n; k++) output.Add((x0 + (x1 - x0) * k / n, y0 + (y1 - y0) * k / n));
        }
        return output;
    }

    private static double Size(IReadOnlyList<IReadOnlyList<P>> strokes, double? size)
    {
        if (size is double s && s != 0) return s;
        double x0 = 0, x1 = 0, y0 = 0, y1 = 0; bool first = true;
        foreach (var st in strokes)
            foreach (var (x, y) in st)
            {
                if (first) { x0 = x1 = x; y0 = y1 = y; first = false; continue; }
                if (x < x0) x0 = x;
                if (x > x1) x1 = x;
                if (y < y0) y0 = y;
                if (y > y1) y1 = y;
            }
        return Py.Max(x1 - x0, y1 - y0, 1e-9);
    }

    public static P[][] SmoothStrokes(IReadOnlyList<IReadOnlyList<P>> strokes, int window, double step = Step, double? size = null)
    {
        if (!strokes.Any(s => s.Count > 0) || window < 2) return strokes.Select(s => s.ToArray()).ToArray();
        double sz = Size(strokes, size);
        int half = window / 2;
        var output = new P[strokes.Count][];
        for (int si = 0; si < strokes.Count; si++)
        {
            var s = strokes[si];
            if (s.Count < 2) { output[si] = s.ToArray(); continue; }
            var r = Resample(s, step * sz);
            int n = r.Count;
            var sm = new P[n];
            for (int i = 0; i < n; i++)
            {
                if (i == 0 || i == n - 1) { sm[i] = r[i]; continue; }
                int k = Math.Min(half, Math.Min(i, n - 1 - i));
                int len = 2 * k + 1;
                var xs = new double[len]; var ys = new double[len];
                for (int j = 0; j < len; j++) { xs[j] = r[i - k + j].X; ys[j] = r[i - k + j].Y; }
                sm[i] = (Py.Sum(xs) / len, Py.Sum(ys) / len);
            }
            output[si] = sm;
        }
        return output;
    }

    private static List<P> Rdp(List<P> points, double eps)
    {
        if (points.Count < 3) return points.ToList();
        var (x0, y0) = points[0]; var (x1, y1) = points[^1];
        double dx = x1 - x0, dy = y1 - y0, n = Py.Hypot(dx, dy);
        double far = -1.0; int idx = 0;
        for (int i = 1; i < points.Count - 1; i++)
        {
            var (x, y) = points[i];
            double d = n > 1e-12 ? Math.Abs(dy * (x - x0) - dx * (y - y0)) / n : Py.Hypot(x - x0, y - y0);
            if (d > far) { far = d; idx = i; }
        }
        if (far <= eps) return [points[0], points[^1]];
        var left = Rdp(points.GetRange(0, idx + 1), eps);
        left.RemoveAt(left.Count - 1);
        left.AddRange(Rdp(points.GetRange(idx, points.Count - idx), eps));
        return left;
    }

    private static double Length(IEnumerable<IReadOnlyList<P>> strokes) =>
        Py.Sum(strokes.SelectMany(s => Enumerable.Range(0, Math.Max(0, s.Count - 1)).Select(i => Py.Hypot(s[i + 1].X - s[i].X, s[i + 1].Y - s[i].Y))));

    public static double Wobble(IReadOnlyList<IReadOnlyList<P>> strokes, int window = TremorWindow, double step = Step, double? size = null)
    {
        if (strokes.Sum(s => s.Count) < 3) return 0.0;
        double sz = Size(strokes, size);
        var raw = strokes.Where(s => s.Count >= 2).Select(s => (IReadOnlyList<P>)Resample(s, step * sz)).ToList();
        var smooth = SmoothStrokes(strokes, window, step, sz);
        double baseLength = Length(smooth);
        return baseLength > 0 ? Length(raw) / baseLength - 1.0 : 0.0;
    }

    /// <summary>steady(strokes, size, pixel): (strokes, applied).</summary>
    public static (P[][] Strokes, bool Applied) Steady(IReadOnlyList<IReadOnlyList<P>> strokes, double? size, double? pixel)
    {
        IReadOnlyList<IReadOnlyList<P>> s = strokes;
        if (pixel is double px && px != 0) s = strokes.Select(st => (IReadOnlyList<P>)Rdp(st.ToList(), 1.5 * px)).ToList();
        double w = Wobble(s, TremorWindow, Step, size);
        if (w > TremorThreshold) return (SmoothStrokes(s, TremorWindow, Step, size), true);
        return (s.Select(st => st.ToArray()).ToArray(), false);
    }
}
