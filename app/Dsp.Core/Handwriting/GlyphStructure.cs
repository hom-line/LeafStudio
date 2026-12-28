using DuplexScanPDF.Imaging.Enhance;
using P = (double X, double Y);

namespace DuplexScanPDF.Dsp.Handwriting;

/// <summary>glyphsense_structure_v7910: named structural features and confusable-pair margins.</summary>
internal static class Structure7910
{
    public static readonly string[] Names = ["aspect", "holes", "hole_top", "hole_bottom", "right_bumps", "right_flat",
        "left_flat", "left_notch", "left_stem", "right_stem_top", "bar_top", "bar_mid", "bar_bottom", "center_stem",
        "free_ends", "corners", "corner_tl", "grid"];
    private static readonly Dictionary<string, double> Scale = new()
    {
        ["aspect"] = .9, ["holes"] = 1.0, ["hole_top"] = 1.0, ["hole_bottom"] = 1.0, ["right_bumps"] = .3,
        ["right_flat"] = .6, ["left_flat"] = .6, ["left_notch"] = .35, ["left_stem"] = 1.0,
        ["right_stem_top"] = .5, ["bar_top"] = 1.0, ["bar_mid"] = 1.0, ["bar_bottom"] = 1.0,
        ["center_stem"] = .5, ["free_ends"] = 3.0, ["corners"] = 3.0, ["corner_tl"] = 1.0, ["grid"] = .8,
    };
    private static readonly Dictionary<string, double> Weight = new()
    {
        ["aspect"] = .8, ["holes"] = 1.2, ["hole_top"] = .6, ["hole_bottom"] = .6, ["right_bumps"] = .9,
        ["right_flat"] = .6, ["left_flat"] = .6, ["left_notch"] = .6, ["left_stem"] = .9,
        ["right_stem_top"] = .9, ["bar_top"] = .35, ["bar_mid"] = .35, ["bar_bottom"] = .3,
        ["center_stem"] = .6, ["free_ends"] = .7, ["corners"] = 0.0, ["corner_tl"] = 0.0, ["grid"] = 1.4,
    };
    private static readonly Dictionary<string, (string Name, double Value)[]> LabelSpec = new(StringComparer.Ordinal)
    {
        ["5"] = [("corner_tl", 1.0), ("corners", 2.0)],
        ["S"] = [("corner_tl", 0.0), ("corners", 0.0)],
        ["s"] = [("corner_tl", 0.0), ("corners", 0.0)],
        ["J"] = [("corner_tl", 0.0)],
    };

    public sealed class Features
    {
        public readonly Dictionary<string, double> Values = new(StringComparer.Ordinal);
        public double[] Grid = [];
        public Features With((string Name, double Value)[] spec)
        {
            var f = new Features { Grid = Grid };
            foreach (var (k, v) in Values) f.Values[k] = v;
            foreach (var (k, v) in spec) f.Values[k] = v;
            return f;
        }
    }

    private static List<P[]> Resampled(IReadOnlyList<IReadOnlyList<P>> strokes, double step = .012) =>
        Discrimination795.Resample(Glyph.Normalized(strokes), step).Where(p => p.Length > 0).ToList();

    private static (double X0, double Y0, double W, double H) Bbox(List<P[]> paths)
    {
        double x0 = double.NaN, x1 = double.NaN, y0 = double.NaN, y1 = double.NaN; bool first = true;
        foreach (var p in paths)
            foreach (var (x, y) in p)
            {
                if (first) { x0 = x1 = x; y0 = y1 = y; first = false; continue; }
                if (x < x0) x0 = x;
                if (x > x1) x1 = x;
                if (y < y0) y0 = y;
                if (y > y1) y1 = y;
            }
        if (first) throw new ArgumentException("min() arg is an empty sequence");
        return (x0, y0, Py.Max(x1 - x0, 1e-3), Py.Max(y1 - y0, 1e-3));
    }

    private static (int Count, double Top, double Bottom) Holes(List<P[]> paths, int size = 40)
    {
        var (x0, y0, w, h) = Bbox(paths);
        double side = Py.Max(w, h);
        var im = new byte[size * size];
        P Px(P p) => ((p.X - x0 + (side - w) / 2) / side * (size - 5) + 2, (p.Y - y0 + (side - h) / 2) / side * (size - 5) + 2);
        foreach (var p in paths)
        {
            var q = p.Select(Px).ToArray();
            if (q.Length > 1) PillowGlyph.Polyline(im, size, size, q, 2, 255);
            else PillowGlyph.Point(im, size, size, (int)q[0].X, (int)q[0].Y, 255);
        }
        var data = PillowGlyph.MaxFilter(im, size, size, 3);
        var seen = new bool[size * size];
        var holes = new List<(int Cells, double Cy)>();
        var stack = new Stack<int>();
        for (int start = 0; start < size * size; start++)
        {
            if (data[start] != 0 || seen[start]) continue;
            stack.Push(start); seen[start] = true;
            int cells = 0; long sumRow = 0; bool outside = false;
            while (stack.Count > 0)
            {
                int i = stack.Pop(); cells++; sumRow += i / size;
                int x = i % size, y = i / size;
                if (x == 0 || x == size - 1 || y == 0 || y == size - 1) outside = true;
                foreach (int j in new[] { x != 0 ? i - 1 : -1, x < size - 1 ? i + 1 : -1, i - size, i + size })
                    if (0 <= j && j < size * size && data[j] == 0 && !seen[j]) { seen[j] = true; stack.Push(j); }
            }
            if (!outside && cells >= 5) holes.Add((cells, (double)sumRow / cells / (size - 1)));
        }
        holes.Sort((a, b) => a.Cells != b.Cells ? b.Cells.CompareTo(a.Cells) : b.Cy.CompareTo(a.Cy));
        if (holes.Count > 3) holes.RemoveRange(3, holes.Count - 3);
        double pad = (side - h) / 2 / side;
        var rel = holes.Select(t => (t.Cy - 2.0 / (size - 1) - pad * (size - 5) / (size - 1)) /
            Py.Max(1e-3, h / side * (size - 5) / (size - 1))).ToList();
        return (holes.Count, rel.Any(r => r < .5) ? 1.0 : 0.0, rel.Any(r => r >= .5) ? 1.0 : 0.0);
    }

    private static (double[] Left, double[] Right) Profiles(List<P[]> paths, int rows = 16)
    {
        var (x0, y0, w, h) = Bbox(paths);
        var left = new double?[rows]; var right = new double?[rows];
        foreach (var p in paths)
            foreach (var (x, y) in p)
            {
                int r = Math.Min(rows - 1, (int)((y - y0) / h * rows));
                double u = (x - x0) / w;
                left[r] = left[r] is double l ? Py.Min(l, u) : u;
                right[r] = right[r] is double rr ? Py.Max(rr, u) : u;
            }
        double[] Fill(double?[] arr, double fallback)
        {
            var known = Enumerable.Range(0, rows).Where(i => arr[i] is not null).ToList();
            if (known.Count == 0) return Enumerable.Repeat(fallback, rows).ToArray();
            var output = new double[rows];
            for (int i = 0; i < rows; i++)
            {
                if (arr[i] is double v) { output[i] = v; continue; }
                int? lo = null, hi = null;
                foreach (int k in known) { if (k < i) lo = k; else if (k > i && hi is null) hi = k; }
                if (lo is null) output[i] = arr[hi!.Value]!.Value;
                else if (hi is null) output[i] = arr[lo.Value]!.Value;
                else
                {
                    double a = arr[lo.Value]!.Value, b = arr[hi.Value]!.Value;
                    output[i] = a + (b - a) * (i - lo.Value) / (hi.Value - lo.Value);
                }
            }
            return output;
        }
        return (Fill(left, 0.0), Fill(right, 1.0));
    }

    private static double MinOf(IEnumerable<double> values)
    {
        bool first = true; double m = 0;
        foreach (double v in values) { if (first || v < m) m = v; first = false; }
        return m;
    }

    private static double Notch(double[] profile)
    {
        int rows = profile.Length; double best = 0.0;
        for (int i = (int)(rows * .3); i < (int)(rows * .7) + 1; i++)
        {
            double above = i > 0 ? MinOf(profile.Take(i)) : profile[0];
            double below = i + 1 < rows ? MinOf(profile.Skip(i + 1)) : profile[^1];
            best = Py.Max(best, Py.Min(1.0, profile[i] - Py.Max(above, below)));
        }
        return best;
    }

    private static List<(P A, P B)> Segments(List<P[]> paths, double tolerance = .02)
    {
        var output = new List<(P, P)>();
        foreach (var p in paths)
        {
            var q = Geometry794.SimplifyPath(p, tolerance);
            for (int i = 0; i + 1 < q.Length; i++) output.Add((q[i], q[i + 1]));
        }
        return output;
    }

    private static List<(double Pos, double Start, double End)> MergeLines(List<(double Pos, double Start, double End)> lines,
        double crossTol, double gapTol)
    {
        var output = new List<(double Pos, double Start, double End)>();
        foreach (var (pos, a, b) in lines.OrderBy(t => t.Start).ThenBy(t => t.Pos))
        {
            bool merged = false;
            for (int i = 0; i < output.Count; i++)
            {
                var (p, s, e) = output[i];
                if (Math.Abs(p - pos) <= crossTol && a <= e + gapTol && b >= s - gapTol)
                {
                    double ws = (e - s) + (b - a);
                    if (ws == 0) ws = 1.0;
                    output[i] = ((p * (e - s) + pos * (b - a)) / ws, Py.Min(s, a), Py.Max(e, b));
                    merged = true;
                    break;
                }
            }
            if (!merged) output.Add((pos, a, b));
        }
        return output;
    }

    private static int FreeEnds(List<P[]> paths, double radius = .055, double skip = .10)
    {
        var pts = new List<(int Si, int I, P P)>();
        for (int si = 0; si < paths.Count; si++)
            for (int i = 0; i < paths[si].Length; i++) pts.Add((si, i, paths[si][i]));
        var (_, _, w, h) = Bbox(paths); double scale = Py.Max(w, h);
        int count = 0;
        for (int si = 0; si < paths.Count; si++)
        {
            var path = paths[si];
            if (path.Length < 2) continue;
            var acc = new double[path.Length];
            for (int i = 1; i < path.Length; i++) acc[i] = acc[i - 1] + Py.Dist(path[i - 1], path[i]);
            double total = acc[^1];
            if (total < .04 * scale) continue;
            foreach (int endIndex in new[] { 0, path.Length - 1 })
            {
                P e = path[endIndex]; bool touch = false;
                foreach (var (sj, j, p) in pts)
                {
                    if (sj == si && Math.Abs(acc[j] - acc[endIndex]) < skip * scale + radius * scale) continue;
                    if (Py.Dist(e, p) < radius * scale) { touch = true; break; }
                }
                if (!touch) count++;
            }
        }
        return Math.Min(6, count);
    }

    private static (int Count, double Tl) Corners(List<P[]> paths, double x0, double y0, double w, double h)
    {
        double scale = Py.Max(w, h);
        var segs = new List<(P A, P B)>();
        foreach (var p in paths)
        {
            var q = Geometry794.SimplifyPath(p, .025);
            for (int i = 0; i + 1 < q.Length; i++) if (Py.Dist(q[i], q[i + 1]) >= .12 * scale) segs.Add((q[i], q[i + 1]));
        }
        var found = new List<P>();
        for (int i = 0; i < segs.Count; i++)
        {
            var (a1, b1) = segs[i];
            for (int k = i + 1; k < segs.Count; k++)
            {
                var (a2, b2) = segs[k];
                (double D, P P1, P P2)? best = null;
                foreach (P p1 in new[] { a1, b1 })
                    foreach (P p2 in new[] { a2, b2 })
                    {
                        double d = Py.Dist(p1, p2);
                        if (d < .07 * scale && (best is null || d < best.Value.D)) best = (d, p1, p2);
                    }
                if (best is null) continue;
                P u1 = (b1.X - a1.X, b1.Y - a1.Y), u2 = (b2.X - a2.X, b2.Y - a2.Y);
                double cos = Math.Abs(u1.X * u2.X + u1.Y * u2.Y) / (Py.Hypot(u1.X, u1.Y) * Py.Hypot(u2.X, u2.Y));
                if (cos < .5)
                {
                    var (_, q1, q2) = best.Value;
                    double cx = ((q1.X + q2.X) / 2 - x0) / w, cy = ((q1.Y + q2.Y) / 2 - y0) / h;
                    if (found.All(f => Py.Dist((cx, cy), f) > .12)) found.Add((cx, cy));
                }
            }
        }
        return (Math.Min(4, found.Count), found.Any(f => f.X < .5 && f.Y < .4) ? 1.0 : 0.0);
    }

    public static Features Extract(IReadOnlyList<IReadOnlyList<P>> strokes)
    {
        var paths = Resampled(strokes);
        if (paths.Count == 0) throw new ArgumentException("empty ink");
        var (x0, y0, w, h) = Bbox(paths);
        var (holes, holeTop, holeBottom) = Holes(paths);
        var (left, right) = Profiles(paths);
        var f = new Features();
        var v = f.Values;
        v["aspect"] = Py.Max(-1.6, Py.Min(1.6, Math.Log(w / h)));
        v["holes"] = holes; v["hole_top"] = holeTop; v["hole_bottom"] = holeBottom;
        v["right_bumps"] = Notch(right.Select(r => 1 - r).ToArray());
        v["right_flat"] = (double)right[1..^1].Count(r => r >= .82) / (right.Length - 2);
        v["left_flat"] = (double)left[1..^1].Count(l => l <= .18) / (left.Length - 2);
        v["left_notch"] = Notch(left);
        double leftStem = 0, rightTop = 1, center = 0;
        var bars = new double[3];
        bool narrow = w < .35 * h;
        var verticals = new List<(double, double, double)>(); var horizontals = new List<(double, double, double)>();
        foreach (var (a, b) in Segments(paths))
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            if (Math.Abs(dx) <= Math.Abs(dy) * .36) verticals.Add(((a.X + b.X) / 2, Py.Min(a.Y, b.Y), Py.Max(a.Y, b.Y)));
            else if (Math.Abs(dy) <= Math.Abs(dx) * .36) horizontals.Add(((a.Y + b.Y) / 2, Py.Min(a.X, b.X), Py.Max(a.X, b.X)));
        }
        foreach (var (x, top0, bot0) in MergeLines(verticals, .035 * w, .07 * h))
        {
            double ua = (x - x0) / w, top = (top0 - y0) / h, bot = (bot0 - y0) / h, cover = bot - top;
            if ((ua <= .30 || narrow) && cover >= .55) leftStem = Py.Max(leftStem, Py.Min(1.0, cover / .8));
            if (ua >= .60 && !narrow && cover >= .22) rightTop = Py.Min(rightTop, top);
            if ((.30 <= ua && ua <= .70) || narrow) center = Py.Max(center, cover);
        }
        foreach (var (y, l, r) in MergeLines(horizontals, .035 * h, .07 * w))
            if (r - l >= .38 * w)
            {
                double vm = (y - y0) / h;
                bars[vm < .25 ? 0 : vm > .75 ? 2 : 1] = 1.0;
            }
        v["left_stem"] = leftStem; v["right_stem_top"] = rightTop; v["center_stem"] = Py.Min(1.0, center);
        v["bar_top"] = bars[0]; v["bar_mid"] = bars[1]; v["bar_bottom"] = bars[2];
        v["free_ends"] = FreeEnds(paths);
        var (c, tl) = Corners(paths, x0, y0, w, h);
        v["corners"] = c; v["corner_tl"] = tl;
        var grid = new double[9]; double total = 0;
        foreach (var p in paths)
            for (int i = 0; i + 1 < p.Length; i++)
            {
                P a = p[i], b = p[i + 1];
                double m = Py.Dist(a, b), u = ((a.X + b.X) / 2 - x0) / w, vv = ((a.Y + b.Y) / 2 - y0) / h;
                grid[Math.Min(2, (int)(vv * 3)) * 3 + Math.Min(2, (int)(u * 3))] += m; total += m;
            }
        f.Grid = total != 0 ? grid.Select(g => g / total).ToArray() : grid;
        return f;
    }

    public static double FeatureDistance(Features a, Features b, IReadOnlyList<string>? names = null, Dictionary<string, double>? weights = null)
    {
        names ??= Names;
        weights = weights is { Count: > 0 } ? weights : Weight;
        double num = 0, den = 0;
        foreach (string name in names)
        {
            double diff = name == "grid" ? .5 * Glyph.AbsSum(a.Grid, b.Grid) : Math.Abs(a.Values[name] - b.Values[name]);
            double w = weights.GetValueOrDefault(name, 1.0);
            num += w * Py.Min(1.0, diff / Scale[name]); den += w;
        }
        return den != 0 ? num / den : 0.0;
    }

    private static readonly Lazy<Dictionary<string, List<Features>>> _templates = new(() =>
    {
        var t = GlyphTemplates.Get;
        var bank = new Dictionary<string, List<Features>>(StringComparer.Ordinal);
        void Add(string label, P[][] paths)
        {
            if (!bank.TryGetValue(label, out var list)) bank[label] = list = [];
            list.Add(Extract(paths));
        }
        foreach (var (label, paths) in t.Glyphs) Add(label, paths);
        foreach (var source in new[] { t.DigitVariants, t.LowercaseVariants })
            foreach (var (label, variants) in source)
                foreach (var paths in variants) Add(label, paths);
        foreach (var (label, paths) in t.StructureVariants) Add(label, paths);
        return bank;
    }, LazyThreadSafetyMode.ExecutionAndPublication);

    public static double? StructuralAgreement(Features observed, string label)
    {
        if (!_templates.Value.TryGetValue(label, out var refs) || refs.Count == 0) return null;
        return 1.0 - MinOf(refs.Select(r => FeatureDistance(observed, r)));
    }

    public static double? PairMargin(Features observed, string first, string second)
    {
        if (first == second || Py.Len(first) != 1 || Py.Len(second) != 1) return null;
        string key = Py.Compare(first, second) < 0 ? first + second : second + first;
        if (!GlyphTemplates.Get.Confusable.TryGetValue(key, out var names)) return null;
        var refs = _templates.Value;
        if (!refs.ContainsKey(first) || !refs.ContainsKey(second)) return null;
        IEnumerable<Features> RefsFor(string label) =>
            LabelSpec.TryGetValue(label, out var spec) ? refs[label].Select(r => r.With(spec)) : refs[label];
        var weights = names.ToDictionary(n => n, n => Py.Max(.6, Weight.GetValueOrDefault(n, 1.0)), StringComparer.Ordinal);
        double da = MinOf(RefsFor(first).Select(r => FeatureDistance(observed, r, names, weights)));
        double db = MinOf(RefsFor(second).Select(r => FeatureDistance(observed, r, names, weights)));
        return Py.Max(-1.0, Py.Min(1.0, (db - da) / Py.Max(.12, da + db)));
    }
}
