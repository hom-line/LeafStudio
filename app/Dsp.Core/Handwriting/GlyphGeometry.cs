using DuplexScanPDF.Imaging.Enhance;
using P = (double X, double Y);

namespace DuplexScanPDF.Dsp.Handwriting;

/// <summary>A GlyphSense "L" mask (Pillow image of white ink on black), row-major.</summary>
internal sealed class Mask(byte[] data, int width, int height)
{
    public const int Size = 40;
    public byte[] Data { get; } = data;
    public int Width { get; } = width;
    public int Height { get; } = height;
    public static Mask Blank(int w = Size, int h = Size) => new(new byte[w * h], w, h);
    public byte this[int x, int y] => Data[y * Width + x];
}

/// <summary>glyphsense_v79 (_normalized, raster, similarity) and glyphsense_refine_v791 (restore_board_aspect,
/// affine_mask, _distance_map, shape_similarity, stroke_signature, smooth_turn_ratio, ...), line for line.</summary>
internal static class Glyph
{
    // ------------------------------------------------------------------ glyphsense_v79
    public static P[][] Normalized(IReadOnlyList<IReadOnlyList<P>> strokes)
    {
        var paths = new List<P[]>();
        foreach (var stroke in strokes)
        {
            if (stroke.Count > 5000) throw new ArgumentException("筆畫採樣過多");
            var path = new P[stroke.Count];
            for (int i = 0; i < stroke.Count; i++)
            {
                double x = stroke[i].X, y = stroke[i].Y;
                if (!(double.IsFinite(x) && double.IsFinite(y))) throw new ArgumentException("筆畫座標不是有限數值");
                path[i] = (Py.Max(0, Py.Min(1, x)), Py.Max(0, Py.Min(1, y)));
            }
            if (path.Length > 0) paths.Add(path);
        }
        if (paths.Count == 0) return [];
        double x0 = double.NaN, x1 = double.NaN, y0 = double.NaN, y1 = double.NaN;
        bool first = true;
        foreach (var s in paths)
            foreach (var (x, y) in s)
            {
                if (first) { x0 = x1 = x; y0 = y1 = y; first = false; continue; }
                if (x < x0) x0 = x;
                if (x > x1) x1 = x;
                if (y < y0) y0 = y;
                if (y > y1) y1 = y;
            }
        double scale = .80 / Py.Max(x1 - x0, y1 - y0, .025);
        double offx = (1 - (x1 - x0) * scale) / 2, offy = (1 - (y1 - y0) * scale) / 2;
        var output = new P[paths.Count][];
        for (int i = 0; i < paths.Count; i++)
        {
            var s = paths[i];
            var o = new P[s.Length];
            for (int j = 0; j < s.Length; j++) o[j] = (offx + (s[j].X - x0) * scale, offy + (s[j].Y - y0) * scale);
            output[i] = o;
        }
        return output;
    }

    /// <summary>raster(strokes): 40x40, width 2, round(x*39), the 3x3 ellipse at each end.</summary>
    public static Mask Raster(IReadOnlyList<IReadOnlyList<P>> strokes)
    {
        const int size = Mask.Size;
        var paths = Normalized(strokes);
        var im = Mask.Blank();
        foreach (var s in paths)
        {
            var pts = new P[s.Length];
            for (int i = 0; i < s.Length; i++) pts[i] = (Py.Round0(s[i].X * (size - 1)), Py.Round0(s[i].Y * (size - 1)));
            if (pts.Length > 1) PillowGlyph.Polyline(im.Data, size, size, pts, 2, 255);
            if (pts.Length == 1) PillowGlyph.Ellipse3(im.Data, size, size, (int)pts[0].X, (int)pts[0].Y, 255);
            else
            {
                PillowGlyph.Ellipse3(im.Data, size, size, (int)pts[0].X, (int)pts[0].Y, 255);
                PillowGlyph.Ellipse3(im.Data, size, size, (int)pts[^1].X, (int)pts[^1].Y, 255);
            }
        }
        return im;
    }

    public static Mask Binary(Mask m, int threshold = 128)
    {
        var d = new byte[m.Data.Length];
        for (int i = 0; i < d.Length; i++) d[i] = m.Data[i] >= threshold ? (byte)255 : (byte)0;
        return new Mask(d, m.Width, m.Height);
    }

    public static double Similarity(Mask left, Mask right)
    {
        var a = Binary(left); var b = Binary(right);
        int totalA = 0, totalB = 0;
        foreach (byte v in a.Data) if (v > 0) totalA++;
        foreach (byte v in b.Data) if (v > 0) totalB++;
        if (totalA == 0 || totalB == 0) return 0.0;
        var da = PillowGlyph.MaxFilter(a.Data, a.Width, a.Height, 5);
        var db = PillowGlyph.MaxFilter(b.Data, b.Width, b.Height, 5);
        int ca = 0, cb = 0;
        for (int i = 0; i < a.Data.Length; i++) if (a.Data[i] > 0 && db[i] > 0) ca++;
        for (int i = 0; i < b.Data.Length; i++) if (b.Data[i] > 0 && da[i] > 0) cb++;
        double coverA = (double)ca / totalA, coverB = (double)cb / totalB;
        return Py.Round(2 * coverA * coverB / Py.Max(.0001, coverA + coverB), 4);
    }

    // ------------------------------------------------------------------ glyphsense_refine_v791
    public static P[][] RestoreBoardAspect(IReadOnlyList<IReadOnlyList<P>> strokes, (int W, int H)? canvas)
    {
        if (canvas is null) return strokes.Select(s => s.ToArray()).ToArray();
        var (w, h) = canvas.Value;
        if (w <= 0 || h <= 0) throw new ArgumentException("Invalid canvas dimensions");
        double longest = Py.Max(w, h);
        return strokes.Select(s => s.Select(p => (p.X * w / longest, p.Y * h / longest)).ToArray()).ToArray();
    }

    public static Mask AffineMask(Mask img)
    {
        const int size = Mask.Size;
        var inp = Binary(img);
        var bbox = PillowGlyph.GetBbox(inp.Data, inp.Width, inp.Height);
        var output = Mask.Blank();
        if (bbox is null) return output;
        var (l, t, r, b) = bbox.Value;
        byte[] box = PillowGlyph.Crop(inp.Data, inp.Width, l, t, r, b);
        int w = r - l, h = b - t;
        int tw = Math.Max(1, w >= 5 ? 32 : w), th = Math.Max(1, h >= 5 ? 32 : h);
        byte[] fitted = PillowGlyph.Resize(box, w, h, tw, th, PillowGlyph.Filter.Bilinear);
        for (int i = 0; i < fitted.Length; i++) fitted[i] = fitted[i] >= 100 ? (byte)255 : (byte)0;
        PillowGlyph.Paste(output.Data, size, size, fitted, tw, th, (size - tw) / 2, (size - th) / 2);
        return output;
    }

    public sealed record DistanceMap(int[] Dist, int[] Ink);

    public static DistanceMap Distance(Mask im)
    {
        const int size = Mask.Size;
        var data = im.Data;
        var dist = new int[size * size];
        var ink = new List<int>();
        for (int i = 0; i < dist.Length; i++)
        {
            bool filled = data[i] >= 128;
            dist[i] = filled ? 0 : 16;
            if (filled) ink.Add(i);
        }
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int i = y * size + x;
                if (x > 0) dist[i] = Math.Min(dist[i], dist[i - 1] + 1);
                if (y > 0) dist[i] = Math.Min(dist[i], dist[i - size] + 1);
            }
        for (int y = size - 1; y >= 0; y--)
            for (int x = size - 1; x >= 0; x--)
            {
                int i = y * size + x;
                if (x < size - 1) dist[i] = Math.Min(dist[i], dist[i + 1] + 1);
                if (y < size - 1) dist[i] = Math.Min(dist[i], dist[i + size] + 1);
            }
        return new DistanceMap(dist, ink.ToArray());
    }

    public static double ShapeSimilarity(DistanceMap am, DistanceMap bm)
    {
        int[] a = am.Dist, apos = am.Ink, b = bm.Dist, bpos = bm.Ink;
        if (apos.Length == 0 || bpos.Length == 0) return 0.0;
        long sa = 0, sb = 0; int ta = 0, tb = 0;
        foreach (int i in apos) { sa += Math.Min(8, b[i]); if (b[i] <= 2) ta++; }
        foreach (int i in bpos) { sb += Math.Min(8, a[i]); if (a[i] <= 2) tb++; }
        double avgA = (double)sa / (8 * apos.Length), avgB = (double)sb / (8 * bpos.Length);
        double chamfer = Py.Max(0, 1 - (avgA + avgB) * .5);
        double tolA = (double)ta / apos.Length, tolB = (double)tb / bpos.Length;
        double balanced = 2 * tolA * tolB / Py.Max(.00001, tolA + tolB);
        double density = (double)Math.Min(apos.Length, bpos.Length) / Math.Max(apos.Length, bpos.Length);
        return .55 * chamfer + .35 * balanced + .10 * density;
    }

    public static double[] StrokeSignature(IReadOnlyList<IReadOnlyList<P>> strokes)
    {
        var bins = new double[4];
        double length = 0;
        foreach (var stroke in strokes)
            for (int i = 0; i + 1 < stroke.Count; i++)
            {
                double dx = stroke[i + 1].X - stroke[i].X, dy = stroke[i + 1].Y - stroke[i].Y;
                double norm = Py.Hypot(dx, dy);
                if (norm < 1e-5) continue;
                double deg = Py.Mod(Py.Degrees(Math.Atan2(dy, dx)), 180);
                int k = deg > 157.5 || deg <= 22.5 ? 0 : deg <= 67.5 ? 3 : deg <= 112.5 ? 2 : 1;
                bins[k] += norm; length += norm;
            }
        if (length < 1e-5) return [0.0, 0.0, 0.0, 0.0];
        return bins.Select(v => v / length).ToArray();
    }

    public static double SmoothTurnRatio(IReadOnlyList<IReadOnlyList<P>> strokes)
    {
        int smooth = 0, bends = 0;
        foreach (var path in strokes)
            for (int i = 0; i + 2 < path.Count; i++)
            {
                P p = path[i], q = path[i + 1], r = path[i + 2];
                double ux = q.X - p.X, uy = q.Y - p.Y, vx = r.X - q.X, vy = r.Y - q.Y;
                if (Py.Hypot(ux, uy) * Py.Hypot(vx, vy) < 1e-9) continue;
                double angle = Math.Abs(Py.Degrees(Math.Atan2(ux * vy - uy * vx, ux * vx + uy * vy)));
                if (angle > 12)
                {
                    bends++;
                    if (angle < 100) smooth++;
                }
            }
        return (double)smooth / Math.Max(1, bends);
    }

    public static double DirectionSimilarity(double[] a, double[] b)
    {
        var d = new double[Math.Min(a.Length, b.Length)];
        for (int i = 0; i < d.Length; i++) d[i] = Math.Abs(a[i] - b[i]);
        return Py.Max(0.0, 1 - Py.Sum(d) / 2);
    }

    public static double StrokeCountSimilarity(int n1, int n2) => n1 == n2 ? 1.0 : Math.Exp(-.8 * Math.Abs(n1 - n2));

    public static double CenterLineHints(IReadOnlyList<IReadOnlyList<P>> strokes) =>
        Geometry794.HorizontalCrossbarStrength(Normalized(strokes));

    public static double AbsSum(IReadOnlyList<double> a, IReadOnlyList<double> b, int count = int.MaxValue)
    {
        int n = Math.Min(Math.Min(a.Count, b.Count), count);
        var d = new double[n];
        for (int i = 0; i < n; i++) d[i] = Math.Abs(a[i] - b[i]);
        return Py.Sum(d);
    }
}

/// <summary>GeometryBank's per-template and per-input descriptors.</summary>
internal sealed class GlyphFeatures
{
    public Glyph.DistanceMap? Base, Affine;
    public Mask? MaskImage, Stretch;
    public required double[] Directions;
    public required int N;
    public required double Middle, Curve, Bridge;
    public required Topology792.Descriptor Topology;
    public required Discrimination795.Descriptor Discrimination;
    public required double[] CurveRegions;
}

/// <summary>glyphsense_refine_v791.GeometryBank: cached template descriptors.</summary>
internal sealed class GeometryBank<TKey> where TKey : notnull
{
    public readonly List<TKey> Keys = [];
    public readonly Dictionary<TKey, GlyphFeatures> Features = [];

    public GeometryBank(IEnumerable<KeyValuePair<TKey, P[][]>> labels)
    {
        foreach (var (label, paths) in labels)
        {
            var bas = Glyph.Raster(paths);
            var stretched = Glyph.AffineMask(bas);
            var f = Describe(paths, bas);
            f.Base = Glyph.Distance(bas);
            f.Affine = Glyph.Distance(stretched);
            f.MaskImage = bas; f.Stretch = stretched;
            if (!Features.ContainsKey(label)) Keys.Add(label);
            Features[label] = f;
        }
    }

    public static GlyphFeatures PrepareInput(IReadOnlyList<IReadOnlyList<P>> strokes, Mask mask) => Describe(strokes, mask);

    private static GlyphFeatures Describe(IReadOnlyList<IReadOnlyList<P>> paths, Mask mask) => new()
    {
        Directions = Glyph.StrokeSignature(paths), N = paths.Count, Middle = Glyph.CenterLineHints(paths),
        Curve = Glyph.SmoothTurnRatio(paths), Topology = Topology792.Describe(paths, mask),
        Bridge = Relation793.BridgeBetweenSlopedSupports(paths), Discrimination = Discrimination795.Describe(paths),
        CurveRegions = Curve796.CurveSignature(paths),
    };

    /// <summary>score(strokes, mask, label, input_features): <paramref name="inputBase"/> / <paramref name="inputAffine"/>
    /// are the input's distance maps (the same for every label; Python recomputes them).</summary>
    public double Score(Glyph.DistanceMap inputBase, Glyph.DistanceMap inputAffine, bool hasStrokes, TKey label, GlyphFeatures observed)
    {
        var t = Features[label];
        double original = Glyph.ShapeSimilarity(inputBase, t.Base!);
        double stretched = Glyph.ShapeSimilarity(inputAffine, t.Affine!);
        double result = .40 * original + .60 * stretched;
        if (hasStrokes) result = Combine(result, observed, t);
        return Py.Round(Py.Min(1, Py.Max(0, result)), 4);
    }

    public static double Combine(double result, GlyphFeatures observed, GlyphFeatures t)
    {
        double directions = Glyph.DirectionSimilarity(observed.Directions, t.Directions);
        double count = Glyph.StrokeCountSimilarity(observed.N, t.N);
        double interior = Py.Max(0, 1 - Math.Abs(observed.Middle - t.Middle));
        double curve = 1 - Math.Abs(observed.Curve - t.Curve);
        double topology = Topology792.Similarity(observed.Topology, t.Topology);
        result = .51 * result + .13 * directions + .04 * count + .09 * interior + .03 * curve + .20 * topology;
        result = .85 * result + .15 * Relation793.Similarity(observed.Bridge, t.Bridge);
        result = .90 * result + .10 * Discrimination795.Similarity(observed.Discrimination, t.Discrimination);
        result = .94 * result + .06 * Curve796.Similarity(observed.CurveRegions, t.CurveRegions);
        return result;
    }
}

/// <summary>glyphsense_geometry_v794.</summary>
internal static class Geometry794
{
    public static double PointSegmentDistance(P p, P a, P b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, d2 = dx * dx + dy * dy;
        if (d2 < 1e-14) return Py.Hypot(p.X - a.X, p.Y - a.Y);
        double t = Py.Max(0.0, Py.Min(1.0, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / d2));
        return Py.Hypot(p.X - a.X - t * dx, p.Y - a.Y - t * dy);
    }

    public static P[] SimplifyPath(IReadOnlyList<P> path, double tolerance = .012)
    {
        if (!(0 <= tolerance && tolerance <= .1)) throw new ArgumentException("invalid simplification tolerance");
        var points = new List<P>();
        foreach (var (x, y) in path)
        {
            if (!(double.IsFinite(x) && double.IsFinite(y))) throw new ArgumentException("non-finite pen coordinate");
            if (points.Count == 0 || Py.Hypot(x - points[^1].X, y - points[^1].Y) > 1e-7) points.Add((x, y));
        }
        if (points.Count <= 2) return points.ToArray();
        var keep = new SortedSet<int> { 0, points.Count - 1 };
        var pending = new Stack<(int, int)>();
        pending.Push((0, points.Count - 1));
        while (pending.Count > 0)
        {
            var (start, end) = pending.Pop();
            if (end <= start + 1) continue;
            P a = points[start], b = points[end];
            int best = start + 1; double deviation = PointSegmentDistance(points[best], a, b);
            for (int i = start + 2; i < end; i++)
            {
                double d = PointSegmentDistance(points[i], a, b);
                if (d > deviation) { deviation = d; best = i; }
            }
            if (deviation > tolerance)
            {
                keep.Add(best);
                pending.Push((start, best));
                pending.Push((best, end));
            }
        }
        return keep.Select(i => points[i]).ToArray();
    }

    public static P[][] SimplifyStrokes(IReadOnlyList<IReadOnlyList<P>> strokes, double tolerance = .012) =>
        strokes.Where(p => p.Count > 0).Select(p => SimplifyPath(p, tolerance)).ToArray();

    public readonly record struct Segment(char Orientation, P Start, double Length, P End);

    public static IEnumerable<Segment> FittedSegments(IReadOnlyList<IReadOnlyList<P>> strokes, double tolerance = .012)
    {
        foreach (var path in SimplifyStrokes(strokes, tolerance))
            for (int i = 0; i + 1 < path.Length; i++)
            {
                P a = path[i], b = path[i + 1];
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double length = Py.Hypot(dx, dy);
                if (length < 1e-5) continue;
                char o = Math.Abs(dy) <= Math.Abs(dx) * .35 ? 'h' : Math.Abs(dx) <= Math.Abs(dy) * .35 ? 'v' : dx * dy >= 0 ? '\\' : '/';
                yield return new Segment(o, a, length, b);
            }
    }

    public static double HorizontalCrossbarStrength(IReadOnlyList<IReadOnlyList<P>> strokes, double tolerance = .012)
    {
        double strength = 0;
        foreach (var s in FittedSegments(strokes, tolerance))
        {
            double mid = (s.Start.Y + s.End.Y) / 2;
            if (s.Orientation == 'h' && .28 < mid && mid < .76 && Math.Abs(s.End.X - s.Start.X) > .10)
                strength += Math.Abs(s.End.X - s.Start.X);
        }
        return Py.Min(1.0, strength);
    }
}

/// <summary>glyphsense_topology_v792.</summary>
internal static class Topology792
{
    public sealed record Descriptor(double[] Horizontal, double[] Vertical, double[] Diagonal, int Holes);

    public static int InkHoles(Mask image)
    {
        int width = image.Width, height = image.Height;
        var data = image.Data;
        var seen = new bool[width * height];
        int holes = 0;
        var q = new Queue<int>();
        for (int i = 0; i < data.Length; i++)
        {
            if (!(data[i] < 128) || seen[i]) continue;
            q.Enqueue(i); seen[i] = true; int size = 0; bool exterior = false;
            while (q.Count > 0)
            {
                int idx = q.Dequeue(); size++;
                int x = idx % width, y = idx / width;
                if (x == 0 || x == width - 1 || y == 0 || y == height - 1) exterior = true;
                Visit(x - 1, y); Visit(x + 1, y); Visit(x, y - 1); Visit(x, y + 1);
            }
            if (!exterior && size >= 4) holes++;
        }
        return Math.Min(3, holes);

        void Visit(int nx, int ny)
        {
            if (!(0 <= nx && nx < width && 0 <= ny && ny < height)) return;
            int j = ny * width + nx;
            if (data[j] < 128 && !seen[j]) { seen[j] = true; q.Enqueue(j); }
        }
    }

    public static IEnumerable<Geometry794.Segment> StraightSegments(IReadOnlyList<IReadOnlyList<P>> strokes) =>
        Geometry794.FittedSegments(Glyph.Normalized(strokes));

    public static Descriptor Describe(IReadOnlyList<IReadOnlyList<P>> strokes, Mask? mask)
    {
        mask ??= Glyph.Raster(strokes);
        var horizontal = new double[3]; var vertical = new double[3]; var angled = new double[2];
        foreach (var s in StraightSegments(strokes))
        {
            double ym = (s.Start.Y + s.End.Y) * 0.5;
            int region = ym < .27 ? 0 : ym > .77 ? 2 : 1;
            switch (s.Orientation)
            {
                case 'h': horizontal[region] += Math.Abs(s.End.X - s.Start.X); break;
                case 'v': vertical[region] += Math.Abs(s.End.Y - s.Start.Y); break;
                case '/': angled[0] += s.Length; break;
                case '\\': angled[1] += s.Length; break;
            }
        }
        return new Descriptor(horizontal.Select(v => Py.Min(1.0, v)).ToArray(), vertical.Select(v => Py.Min(1.0, v)).ToArray(),
            angled.Select(v => Py.Min(1.0, v)).ToArray(), InkHoles(mask));
    }

    public static double Similarity(Descriptor left, Descriptor right)
    {
        double horizontal = Glyph.AbsSum(left.Horizontal, right.Horizontal) / 3;
        double vertical = Glyph.AbsSum(left.Vertical, right.Vertical) / 3;
        double diagonal = Glyph.AbsSum(left.Diagonal, right.Diagonal) / 2;
        double central = Math.Abs(left.Horizontal[1] - right.Horizontal[1]);
        int holes = Math.Min(1, Math.Abs(left.Holes - right.Holes));
        double diff = .48 * central + .18 * horizontal + .12 * vertical + .14 * diagonal + .08 * holes;
        return Py.Max(0.0, 1.0 - diff);
    }
}

/// <summary>glyphsense_relation_v793.</summary>
internal static class Relation793
{
    private readonly record struct Run(char Orientation, P Start, double Length, P End);

    private static List<Run> Supports(P[][] paths)
    {
        var output = new List<Run>();
        foreach (var path in paths)
        {
            if (path.Length < 2) continue;
            var breaks = new List<int> { 0 };
            for (int i = 1; i < path.Length - 1; i++)
            {
                double before = path[i].Y - path[i - 1].Y, after = path[i + 1].Y - path[i].Y;
                if (before * after < 0 && Py.Min(Math.Abs(before), Math.Abs(after)) > .012) breaks.Add(i);
            }
            breaks.Add(path.Length - 1);
            for (int k = 0; k + 1 < breaks.Count; k++)
            {
                P start = path[breaks[k]], end = path[breaks[k + 1]];
                double dx = end.X - start.X, dy = end.Y - start.Y;
                if (Math.Abs(dx) < .055 || Math.Abs(dy) < .22) continue;
                output.Add(new Run(dx * dy < 0 ? '/' : '\\', start, Py.Hypot(dx, dy), end));
            }
        }
        return output;
    }

    private static double? XAtY(Run run, double y)
    {
        var (x0, y0) = run.Start; var (x1, y1) = run.End;
        if (Math.Abs(y1 - y0) < 1e-8) return null;
        double t = (y - y0) / (y1 - y0);
        if (t < -.15 || t > 1.15) return null;
        return x0 + t * (x1 - x0);
    }

    public static double BridgeBetweenSlopedSupports(IReadOnlyList<IReadOnlyList<P>> strokes)
    {
        var paths = Glyph.Normalized(strokes);
        if (paths.Length == 0) return 0.0;
        var horizontals = Topology792.StraightSegments(paths).Where(r => r.Orientation == 'h' && r.Length >= .16).ToList();
        var runs = Supports(paths);
        var left = runs.Where(r => r.Orientation == '/').ToList();
        var right = runs.Where(r => r.Orientation == '\\').ToList();
        if (!(horizontals.Count > 0 && left.Count > 0 && right.Count > 0)) return 0.0;
        double best = 0.0;
        foreach (var h in horizontals)
        {
            var (x0, y0) = h.Start; var (x1, y1) = h.End;
            double y = (y0 + y1) / 2;
            if (!(.26 <= y && y <= .77)) continue;
            double lo = x1 < x0 ? x1 : x0, hi = x1 < x0 ? x0 : x1;
            foreach (var a in left)
            {
                double? xaN = XAtY(a, y);
                if (xaN is not double xa) continue;
                foreach (var b in right)
                {
                    double? xbN = XAtY(b, y);
                    if (xbN is not double xb || xb - xa < .15) continue;
                    double upperA = Py.Min(a.Start.Y, a.End.Y), upperB = Py.Min(b.Start.Y, b.End.Y);
                    double lowerA = Py.Max(a.Start.Y, a.End.Y), lowerB = Py.Max(b.Start.Y, b.End.Y);
                    if (Py.Min(y - upperA, y - upperB) < .12 || Py.Min(lowerA - y, lowerB - y) < .11) continue;
                    P tipA = a.End.Y < a.Start.Y ? a.End : a.Start, tipB = b.End.Y < b.Start.Y ? b.End : b.Start;
                    double apex = Py.Hypot(tipA.X - tipB.X, tipA.Y - tipB.Y);
                    if (apex > .26) continue;
                    double barSpan = Py.Max(.05, hi - lo);
                    double coverLeft = Py.Max(0.0, 1.0 - Py.Max(0.0, lo - xa, xa - hi) / .23);
                    double coverRight = Py.Max(0.0, 1.0 - Py.Max(0.0, lo - xb, xb - hi) / .23);
                    double tip = Py.Max(0.0, 1.0 - apex / .28);
                    double evidence = Py.Min(1.0, barSpan / .36) * coverLeft * coverRight;
                    evidence *= .72 + .28 * tip;
                    best = Py.Max(best, evidence);
                }
            }
        }
        return Py.Max(0.0, Py.Min(1.0, best));
    }

    public static double Similarity(double ink, double reference) => Py.Max(0.0, 1.0 - Math.Abs(ink - reference));
}

/// <summary>glyphsense_discrimination_v795.</summary>
internal static class Discrimination795
{
    public sealed record Descriptor(double[] Occup, double[] Orient, double[] Cross, P[] Ends);

    public static List<P[]> Resample(IReadOnlyList<IReadOnlyList<P>> paths, double step = .018)
    {
        var output = new List<P[]>();
        foreach (var original in paths)
        {
            if (original.Count == 0) continue;
            if (original.Count == 1) { output.Add([original[0]]); continue; }
            var lengths = new double[original.Count - 1];
            for (int i = 0; i < lengths.Length; i++)
                lengths[i] = Py.Hypot(original[i + 1].X - original[i].X, original[i + 1].Y - original[i].Y);
            double distance = Py.Sum(lengths);
            if (distance <= 1e-8) { output.Add([original[0]]); continue; }
            int count = (int)Math.Min(1500, Math.Max(2, Math.Ceiling(distance / step) + 1));
            var points = new P[count];
            int idx = 0; double travel = 0;
            for (int n = 0; n < count; n++)
            {
                double dest = n * distance / (count - 1);
                while (idx < lengths.Length - 1 && travel + lengths[idx] < dest) { travel += lengths[idx]; idx++; }
                P a = original[idx], b = original[idx + 1]; double ln = lengths[idx];
                double t = ln != 0 ? Py.Max(0.0, Py.Min(1.0, (dest - travel) / ln)) : 0.0;
                points[n] = (a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y));
            }
            output.Add(points);
        }
        return output;
    }

    public static Descriptor Describe(IReadOnlyList<IReadOnlyList<P>> strokes)
    {
        var paths = Resample(Glyph.Normalized(strokes));
        var occup = new double[25]; var orient = new double[36]; var cross = new double[5];
        var ends = new List<P>();
        double total = 0;
        foreach (var path in paths)
        {
            if (path.Length == 0) continue;
            if (path.Length > 1) { ends.Add(path[0]); ends.Add(path[^1]); }
            for (int i = 0; i + 1 < path.Length; i++)
            {
                P a = path[i], b = path[i + 1];
                double dx = b.X - a.X, dy = b.Y - a.Y, magnitude = Py.Hypot(dx, dy);
                if (magnitude <= 1e-7) continue;
                double x = (a.X + b.X) / 2, y = (a.Y + b.Y) / 2;
                int ix = Math.Min(4, Math.Max(0, (int)(x * 5))), iy = Math.Min(4, Math.Max(0, (int)(y * 5)));
                occup[iy * 5 + ix] += magnitude;
                int ax = Math.Min(2, Math.Max(0, (int)(x * 3))), ay = Math.Min(2, Math.Max(0, (int)(y * 3)));
                double angle = Py.Mod(Math.Atan2(dy, dx), Math.PI);
                int bin = angle < Math.PI / 8 || angle >= 7 * Math.PI / 8 ? 0 : angle < 3 * Math.PI / 8 ? 1 : angle < 5 * Math.PI / 8 ? 2 : 3;
                orient[(ay * 3 + ax) * 4 + bin] += magnitude;
                cross[iy] += magnitude;
                total += magnitude;
            }
        }
        if (total == 0) return new Descriptor(occup, orient, cross, []);
        P[] sortedEnds = ends.Count <= 8
            ? ends.Select(p => (Py.Round(p.X, 3), Py.Round(p.Y, 3))).OrderBy(p => p.Item1).ThenBy(p => p.Item2).Select(p => (P)p).ToArray()
            : [];
        return new Descriptor(occup.Select(v => v / total).ToArray(), orient.Select(v => v / total).ToArray(),
            cross.Select(v => v / total).ToArray(), sortedEnds);
    }

    public static double Similarity(Descriptor left, Descriptor right)
    {
        static double Overlap(double[] x, double[] y) => Py.Max(0.0, 1.0 - Glyph.AbsSum(x, y) * .5);
        double score = .44 * Overlap(left.Occup, right.Occup) + .37 * Overlap(left.Orient, right.Orient) + .19 * Overlap(left.Cross, right.Cross);
        P[] a = left.Ends, b = right.Ends;
        if (a.Length == 2 && b.Length == 2)
        {
            double d0 = Py.Dist(a[0], b[0]) + Py.Dist(a[1], b[1]);
            double d1 = Py.Dist(a[0], b[1]) + Py.Dist(a[1], b[0]);
            score = .94 * score + .06 * Py.Max(0.0, 1.0 - Py.Min(d0, d1) / 1.4);
        }
        return Py.Max(0.0, Py.Min(1.0, score));
    }
}

/// <summary>glyphsense_curve_v796.</summary>
internal static class Curve796
{
    public static double[] CurveSignature(IReadOnlyList<IReadOnlyList<P>> strokes)
    {
        var paths = Discrimination795.Resample(Geometry794.SimplifyStrokes(Glyph.Normalized(strokes), .008), .02);
        var yEnergy = new double[4];
        double bending = 0, travel = 0, weighted = 0;
        foreach (var path in paths)
        {
            if (path.Length < 5) continue;
            for (int i = 2; i < path.Length - 2; i++)
            {
                P a = path[i - 2], b = path[i], c = path[i + 2];
                double ux = b.X - a.X, uy = b.Y - a.Y, vx = c.X - b.X, vy = c.Y - b.Y;
                if (Py.Min(Py.Hypot(ux, uy), Py.Hypot(vx, vy)) < 1e-7) continue;
                double angle = Math.Abs(Math.Atan2(ux * vy - uy * vx, ux * vx + uy * vy));
                double weight = Py.Min(.8, angle) / .8;
                yEnergy[Math.Min(3, Math.Max(0, (int)(b.Y * 4)))] += weight;
                bending += weight; travel += 1;
                weighted += weight * weight;
            }
        }
        if (travel == 0) return new double[6];
        double div = Py.Max(1.0, bending);
        return [yEnergy[0] / div, yEnergy[1] / div, yEnergy[2] / div, yEnergy[3] / div,
            Py.Min(1.0, bending / travel), Py.Min(1.0, weighted / travel)];
    }

    public static double Similarity(double[] a, double[] b)
    {
        double pos = Py.Max(0.0, 1.0 - Glyph.AbsSum(a, b, 4) * .5);
        double amount = Py.Max(0.0, 1.0 - 2 * Math.Abs(a[4] - b[4]));
        double intensity = Py.Max(0.0, 1.0 - 2 * Math.Abs(a[5] - b[5]));
        return .5 * pos + .32 * amount + .18 * intensity;
    }
}
