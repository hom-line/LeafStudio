using System.Numerics;

namespace DuplexScanPDF.Imaging;

/// <summary>One document found in a photo: its corners in the photo's pixels and a 0..1 confidence.</summary>
public sealed record DetectedDocument(Quad Corners, double Confidence)
{
    /// <summary>Suggested outline whose corners need confirmation.</summary>
    public bool Guess { get; init; }

    /// <summary>At least one side leaves the image, so the visible corners need confirmation.</summary>
    public bool Cut { get; init; }
}

/// <summary>Automatic document outlines (S4_8A_RESTORE_SPEC 4.1), several per photo. Works on a copy whose longer side
/// is about 1,000 px: smooths it, finds edges, floods the table in from the photo's border without crossing an
/// edge, and takes every large region the flood could not reach as a document. Each region's convex hull gives the
/// largest four-corner outline; each side is then fitted to the strongest edge nearby and the corners are the
/// crossings of the four fitted lines. A second pass (<see cref="LineQuad"/>, 2026-11-16) looks for the biggest
/// outline made of long straight edges, where one or two sides may be the photo's own border; it is added when the
/// region pass missed that page (the page runs past the photo's edge, so the flood went into it), and outlines found
/// inside it (boxes or text blocks on the page) are then dropped. A region outline also needs clean margin just
/// inside at least three of its sides, so the dark title blocks of a book cover that fills the photo are not taken
/// for documents. When both passes miss, four continuous real edges can also enclose a pale printed page with
/// ink or texture close to two edges. Documents that touch each other may still need manual adjustment.</summary>
public static class DocumentDetector
{
    public const int WorkSide = 1000;
    private const double Sigma = 2.5, MinAreaShare = 0.03, MinSolidity = 0.8;

    /// <summary>The whole photo as one outline (what the page shows when nothing was found).</summary>
    public static Quad FullFrame(int width, int height) => new(new(0, 0), new(width, 0), new(width, height), new(0, height));

    public static IReadOnlyList<DetectedDocument> Detect(RgbaImage photo, CancellationToken cancel = default)
    {
        var small = photo.Reduce(WorkSide, out double factor);
        int w = small.Width, h = small.Height;
        var gray = Blur(small.ToGray(), w, h, Sigma);
        cancel.ThrowIfCancellationRequested();
        var mag = Gradient(gray, w, h);
        float threshold = EdgeThreshold(mag);
        var edge = new bool[w * h];
        for (int i = 0; i < edge.Length; i++) edge[i] = mag[i] > threshold;
        edge = Dilate(edge, w, h);
        var table = FloodFromBorder(edge, w, h);
        cancel.ThrowIfCancellationRequested();
        var labels = new int[w * h];
        var found = new List<DetectedDocument>();
        int next = 0;
        double minArea = MinAreaShare * w * h;
        for (int start = 0; start < labels.Length; start++)
        {
            if (table[start] || labels[start] != 0) continue;
            next++;
            var pixels = Label(table, labels, w, h, start, next);
            if (pixels.Count < minArea) continue;
            var outline = Outline(pixels, labels, next, w, h, mag);
            if (outline is null) continue;
            var (quad, solidity) = outline.Value;
            if (solidity < MinSolidity || !quad.IsConvex) continue;
            double minSide = quad.Corners.Select((c, i) => Pt.Distance(c, quad.Corners[(i + 1) % 4])).Min();
            if (minSide < 0.04 * Math.Min(w, h)) continue;
            if (!LineQuad.Margins(quad, mag, w, h, threshold)) continue;
            found.Add(new(quad.Scale(factor), Math.Clamp(solidity, 0, 1)));
        }
        cancel.ThrowIfCancellationRequested();
        if (LineQuad.Find(gray, w, h, threshold, tryPalePage: found.Count == 0, cancel: cancel) is { } line)
        {
            var outline = Clamp(line.Quad, w, h).Scale(factor);
            var document = new DetectedDocument(outline, Math.Clamp(line.Support, 0, 1))
                { Guess = line.Guess, Cut = line.BorderSides > 0 };
            if (line.Guess)
                return [document.Cut ? document with { Corners = SnapToImageEdge(outline, photo.Width, photo.Height, factor) } : document];
            found = Merge(found, document, photo.Width, photo.Height, factor);
        }
        found = FineTune(photo, found, factor, cancel);
        found = [.. found.Select(d => d with { Corners = Clamp(d.Corners, photo.Width, photo.Height) })];
        // Reading order: rows from the top (a document whose centre is within half a height of the previous row's
        // joins it), left to right inside a row.
        var ordered = found.OrderBy(d => Centre(d.Corners).Y).ToList();
        var rows = new List<List<DetectedDocument>>();
        foreach (var d in ordered)
        {
            var row = rows.LastOrDefault();
            if (row is not null && Math.Abs(Centre(d.Corners).Y - Centre(row[0].Corners).Y) < Height(row[0].Corners) / 2) row.Add(d);
            else rows.Add([d]);
        }
        return [.. rows.SelectMany(r => r.OrderBy(d => Centre(d.Corners).X))];
    }

    /// <summary>Second pass at a finer scale (longer side up to 3,000 px): every side is fitted again to the edge
    /// within a few pixels of the first result, which roughly halves the corner error of the 1,000 px pass.</summary>
    private static List<DetectedDocument> FineTune(RgbaImage photo, List<DetectedDocument> found, double coarseScale, CancellationToken cancel)
    {
        if (found.Count == 0) return found;
        var mid = photo.Reduce(3000, out double f);
        int w = mid.Width, h = mid.Height;
        var mag = Gradient(Blur(mid.ToGray(), w, h, 1.2), w, h);
        cancel.ThrowIfCancellationRequested();
        return [.. found.Select(d =>
        {
            var refined = Refine(d.Corners.Scale(1 / f), mag, w, h, 4, 8).Scale(f);
            if (d.Cut)
            {
                var border = SnapToImageEdge(d.Corners, photo.Width, photo.Height, coarseScale);
                refined = PinFrameEdges(refined, border, photo.Width, photo.Height);
            }
            return d with { Corners = refined };
        })];
    }

    /// <summary>Combines the region outlines with the line outline: an outline that is nearly the same as a region
    /// one (IoU >= 0.85) or that cuts across one is not used; otherwise it is added and the region outlines lying
    /// inside it are dropped.</summary>
    private static List<DetectedDocument> Merge(List<DetectedDocument> regions, DetectedDocument line, int w, int h, double coarseScale)
    {
        var inside = new List<DetectedDocument>();
        foreach (var r in regions)
        {
            if (Overlap(r.Corners, line.Corners) >= 0.85)
            {
                if (!line.Cut) return regions;
                // The region and line passes may start the same outline at different corners.
                var outline = r.Corners.Corners;
                var border = SnapToImageEdge(line.Corners, w, h, coarseScale).Corners;
                int shift = Enumerable.Range(0, 4).MinBy(s => Enumerable.Range(0, 4)
                    .Sum(i => Pt.Distance(outline[i], border[(i + s) % 4])));
                var aligned = Quad.FromCorners([.. Enumerable.Range(0, 4).Select(i => border[(i + shift) % 4])]);
                var pinned = PinFrameEdges(r.Corners, aligned, w, h);
                // A closed region with a visible margin to the frame takes precedence over a clipping line.
                if (pinned.Corners.Zip(outline).Any(pair => Pt.Distance(pair.First, pair.Second) > 8 * coarseScale))
                    return regions;
                return [.. regions.Select(doc => doc == r ? doc with { Cut = true, Corners = pinned } : doc)];
            }
            bool cornersIn = r.Corners.Corners.All(c => Grow(line.Corners, 0.03).Contains(c));
            bool anyIn = r.Corners.Corners.Any(c => line.Corners.Contains(c)) || line.Corners.Corners.Any(c => r.Corners.Contains(c));
            if (cornersIn) inside.Add(r);
            else if (anyIn) return regions;
        }
        return [.. regions.Except(inside), line];
    }

    /// <summary>The outline moved outwards from its centre by <paramref name="share"/> of its size.</summary>
    private static Quad Grow(Quad q, double share)
    {
        var c = Centre(q);
        return Quad.FromCorners([.. q.Corners.Select(p => c + (p - c) * (1 + share))]);
    }

    /// <summary>Corners pulled onto the photo (a line outline whose side is the border may land a hair outside).</summary>
    private static Quad Clamp(Quad q, int w, int h) =>
        Quad.FromCorners([.. q.Corners.Select(p => new Pt(Math.Clamp(p.X, 0, w), Math.Clamp(p.Y, 0, h)))]);

    /// <summary>Aligns reconstructed frame-boundary corners to the corresponding image edges.</summary>
    public static Quad SnapToImageEdge(Quad quad, int width, int height, double tolerance)
    {
        return Quad.FromCorners([.. quad.Corners.Select(p => new Pt(Snap(p.X, width), Snap(p.Y, height)))]);
        double Snap(double value, int limit) => value < tolerance ? 0 : value > limit - tolerance ? limit : value;
    }

    private static Quad PinFrameEdges(Quad outline, Quad border, int w, int h) =>
        Quad.FromCorners([.. outline.Corners.Zip(border.Corners, (p, edge) =>
            new Pt(edge.X == 0 || edge.X == w ? edge.X : p.X, edge.Y == 0 || edge.Y == h ? edge.Y : p.Y))]);

    /// <summary>Intersection over union of two outlines, counted on a 120 x 120 grid over both.</summary>
    internal static double Overlap(Quad a, Quad b)
    {
        double x0 = Math.Min(a.Corners.Min(c => c.X), b.Corners.Min(c => c.X)), x1 = Math.Max(a.Corners.Max(c => c.X), b.Corners.Max(c => c.X));
        double y0 = Math.Min(a.Corners.Min(c => c.Y), b.Corners.Min(c => c.Y)), y1 = Math.Max(a.Corners.Max(c => c.Y), b.Corners.Max(c => c.Y));
        long both = 0, any = 0;
        for (int j = 0; j < 120; j++)
        for (int i = 0; i < 120; i++)
        {
            var p = new Pt(x0 + (x1 - x0) * (i + 0.5) / 120, y0 + (y1 - y0) * (j + 0.5) / 120);
            bool ia = a.Contains(p), ib = b.Contains(p);
            if (ia && ib) both++;
            if (ia || ib) any++;
        }
        return any == 0 ? 0 : (double)both / any;
    }

    private static Pt Centre(Quad q) => new(q.Corners.Average(c => c.X), q.Corners.Average(c => c.Y));
    private static double Height(Quad q) => q.Corners.Max(c => c.Y) - q.Corners.Min(c => c.Y);

    // ------------------------------------------------------------------ pixels
    internal static float[] Blur(float[] src, int w, int h, double sigma)
    {
        int r = (int)Math.Ceiling(3 * sigma);
        var k = new float[2 * r + 1];
        double sum = 0;
        for (int i = -r; i <= r; i++) { k[i + r] = (float)Math.Exp(-i * i / (2 * sigma * sigma)); sum += k[i + r]; }
        for (int i = 0; i < k.Length; i++) k[i] = (float)(k[i] / sum);
        var tmp = new float[w * h];
        var dst = new float[w * h];
        Parallel.For(0, h, y =>
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                float a = 0;
                int first = x - r;
                if (first >= 0 && x + r < w)
                {
                    for (int i = 0; i < k.Length; i++) a += k[i] * src[row + first + i];
                }
                else
                {
                    for (int i = 0; i < k.Length; i++) a += k[i] * src[row + Math.Clamp(first + i, 0, w - 1)];
                }
                tmp[row + x] = a;
            }
        });
        Parallel.For(0, h, y =>
        {
            int row = y * w;
            Span<int> rows = stackalloc int[k.Length];
            for (int i = 0; i < rows.Length; i++) rows[i] = Math.Clamp(y - r + i, 0, h - 1) * w;
            int x = 0;
            // Accumulate adjacent columns together, using the same kernel order as the scalar tail.
            for (; x <= w - Vector<float>.Count; x += Vector<float>.Count)
            {
                var a = Vector<float>.Zero;
                for (int i = 0; i < rows.Length; i++) a += new Vector<float>(tmp, rows[i] + x) * k[i];
                a.CopyTo(dst, row + x);
            }
            for (; x < w; x++)
            {
                float a = 0;
                for (int i = 0; i < rows.Length; i++) a += k[i] * tmp[rows[i] + x];
                dst[row + x] = a;
            }
        });
        return dst;
    }

    internal static float[] Gradient(float[] g, int w, int h)
    {
        var m = new float[w * h];
        Parallel.For(1, h - 1, y =>
        {
            for (int x = 1; x < w - 1; x++)
            {
                int i = y * w + x;
                float gx = g[i - w + 1] + 2 * g[i + 1] + g[i + w + 1] - g[i - w - 1] - 2 * g[i - 1] - g[i + w - 1];
                float gy = g[i + w - 1] + 2 * g[i + w] + g[i + w + 1] - g[i - w - 1] - 2 * g[i - w] - g[i - w + 1];
                m[i] = MathF.Sqrt(gx * gx + gy * gy);
            }
        });
        return m;
    }

    /// <summary>Edges are clearly above the photo's usual texture: a multiple of the median gradient, kept between
    /// fixed bounds so a very clean or very busy photo still works.</summary>
    internal static float EdgeThreshold(float[] mag)
    {
        var sample = new List<float>(mag.Length / 7 + 1);
        for (int i = 0; i < mag.Length; i += 7) sample.Add(mag[i]);
        sample.Sort();
        float median = sample[sample.Count / 2];
        return Math.Clamp(4 * median, 14f, 40f);
    }

    private static bool[] Dilate(bool[] m, int w, int h)
    {
        var o = new bool[m.Length];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            if (!m[y * w + x]) continue;
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int xx = x + dx, yy = y + dy;
                if (xx >= 0 && yy >= 0 && xx < w && yy < h) o[yy * w + xx] = true;
            }
        }
        return o;
    }

    /// <summary>True for the table: every non-edge pixel reachable from the photo's border without crossing an edge.</summary>
    private static bool[] FloodFromBorder(bool[] edge, int w, int h)
    {
        var seen = new bool[w * h];
        var queue = new Queue<int>();
        void Seed(int i) { if (!edge[i] && !seen[i]) { seen[i] = true; queue.Enqueue(i); } }
        for (int x = 0; x < w; x++) { Seed(x); Seed((h - 1) * w + x); }
        for (int y = 0; y < h; y++) { Seed(y * w); Seed(y * w + w - 1); }
        while (queue.Count > 0)
        {
            int i = queue.Dequeue();
            int x = i % w, y = i / w;
            if (x > 0) Seed(i - 1);
            if (x < w - 1) Seed(i + 1);
            if (y > 0) Seed(i - w);
            if (y < h - 1) Seed(i + w);
        }
        return seen;
    }

    private static List<int> Label(bool[] table, int[] labels, int w, int h, int start, int id)
    {
        var pixels = new List<int>();
        var stack = new Stack<int>();
        labels[start] = id;
        stack.Push(start);
        while (stack.Count > 0)
        {
            int i = stack.Pop();
            pixels.Add(i);
            int x = i % w, y = i / w;
            void Visit(int j) { if (!table[j] && labels[j] == 0) { labels[j] = id; stack.Push(j); } }
            if (x > 0) Visit(i - 1);
            if (x < w - 1) Visit(i + 1);
            if (y > 0) Visit(i - w);
            if (y < h - 1) Visit(i + w);
        }
        return pixels;
    }

    // ------------------------------------------------------------------ outline
    private static (Quad Quad, double Solidity)? Outline(List<int> pixels, int[] labels, int id, int w, int h, float[] mag)
    {
        var boundary = new List<Pt>();
        foreach (int i in pixels)
        {
            int x = i % w, y = i / w;
            bool edgeOfRegion = x == 0 || y == 0 || x == w - 1 || y == h - 1
                || labels[i - 1] != id || labels[i + 1] != id || labels[i - w] != id || labels[i + w] != id;
            if (edgeOfRegion) boundary.Add(new(x + 0.5, y + 0.5));
        }
        var hull = ConvexHull(boundary);
        if (hull.Count < 4) return null;
        var corners = LargestQuad(hull);
        var quad = Quad.Ordered(corners);
        quad = Refine(quad, mag, w, h, 6, 12);
        if (quad.Area <= 0) return null;
        return (quad, pixels.Count / quad.Area);
    }

    internal static List<Pt> ConvexHull(List<Pt> pts)
    {
        var p = pts.Distinct().OrderBy(a => a.X).ThenBy(a => a.Y).ToList();
        if (p.Count < 3) return p;
        var hull = new List<Pt>();
        for (int pass = 0; pass < 2; pass++)
        {
            int start = hull.Count;
            foreach (var a in p)
            {
                while (hull.Count >= start + 2 && Pt.Cross(hull[^1] - hull[^2], a - hull[^2]) <= 0) hull.RemoveAt(hull.Count - 1);
                hull.Add(a);
            }
            hull.RemoveAt(hull.Count - 1);
            p.Reverse();
        }
        return hull;
    }

    /// <summary>The four hull points enclosing the largest area (the hull is convex, so for fixed opposite corners the
    /// best third and fourth corners move forward monotonically).</summary>
    internal static Pt[] LargestQuad(List<Pt> hull)
    {
        var p = hull;
        if (p.Count > 160)
        {
            double step = p.Count / 160.0;
            p = [.. Enumerable.Range(0, 160).Select(i => hull[(int)(i * step)])];
        }
        int n = p.Count;
        double Tri(int a, int b, int c) => Math.Abs(Pt.Cross(p[b % n] - p[a % n], p[c % n] - p[a % n])) / 2;
        double best = -1;
        var result = new Pt[4];
        for (int i = 0; i < n; i++)
        {
            int j = i + 1, l = i + 3;
            for (int k = i + 2; k < i + n - 1; k++)
            {
                if (j >= k) j = i + 1;
                while (j + 1 < k && Tri(i, j + 1, k) >= Tri(i, j, k)) j++;
                if (l <= k) l = k + 1;
                while (l + 1 < i + n && Tri(i, k, l + 1) >= Tri(i, k, l)) l++;
                double area = Tri(i, j, k) + Tri(i, k, l);
                if (area > best)
                {
                    best = area;
                    result = [p[i % n], p[j % n], p[k % n], p[l % n]];
                }
            }
        }
        return result;
    }

    /// <summary>Fits each side to the strongest edge within a few pixels of it and returns the crossings of the four
    /// fitted lines; a side with too few edge samples, or a corner that would move far, keeps its first position.</summary>
    private static Quad Refine(Quad q, float[] mag, int w, int h, double reach, double maxMove)
    {
        var c = q.Corners;
        var lines = new (Pt P, Pt D)?[4];
        const int Samples = 40;
        for (int s = 0; s < 4; s++)
        {
            Pt a = c[s], b = c[(s + 1) % 4];
            var dir = b - a;
            double len = dir.Length;
            if (len < 1) continue;
            var d = dir * (1 / len);
            if (OnBorder(a, b, w, h)) { lines[s] = (a, d); continue; }
            var n = new Pt(-d.Y, d.X);
            var pts = new List<Pt>();
            for (int k = 0; k < Samples; k++)
            {
                var basePt = a + dir * (0.12 + 0.76 * k / (Samples - 1));
                double bestMag = 0, bestT = 0;
                for (double t = -reach; t <= reach; t += 0.5)
                {
                    var p = basePt + n * t;
                    double m = Bilinear(mag, w, h, p.X - 0.5, p.Y - 0.5);
                    if (m > bestMag) { bestMag = m; bestT = t; }
                }
                if (bestMag > 0) pts.Add(basePt + n * bestT);
            }
            if (pts.Count < Samples / 3) continue;
            lines[s] = FitLine(pts);
        }
        var refined = new Pt[4];
        for (int i = 0; i < 4; i++)
        {
            // Corner i is where side i-1 (ending at it) meets side i (starting at it).
            var l1 = lines[(i + 3) % 4];
            var l2 = lines[i];
            refined[i] = c[i];
            if (l1 is { } a1 && l2 is { } a2 && Intersect(a1, a2) is { } x && Pt.Distance(x, c[i]) < maxMove) refined[i] = x;
        }
        return Quad.FromCorners(refined);
    }

    /// <summary>True when both ends of a side lie on the same border of the w x h image (within 1.5 px): such a side
    /// is the photo's edge, not an edge in the picture, and is not fitted.</summary>
    private static bool OnBorder(Pt a, Pt b, int w, int h)
    {
        const double T = 1.5;
        return (a.X <= T && b.X <= T) || (a.Y <= T && b.Y <= T) || (a.X >= w - T && b.X >= w - T) || (a.Y >= h - T && b.Y >= h - T);
    }

    private static double Bilinear(float[] m, int w, int h, double x, double y)
    {
        int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
        if (x0 < 0 || y0 < 0 || x0 + 1 >= w || y0 + 1 >= h) return 0;
        double fx = x - x0, fy = y - y0;
        return (m[y0 * w + x0] * (1 - fx) + m[y0 * w + x0 + 1] * fx) * (1 - fy) + (m[(y0 + 1) * w + x0] * (1 - fx) + m[(y0 + 1) * w + x0 + 1] * fx) * fy;
    }

    /// <summary>Total least squares line through the points, after dropping the worst quarter once (outliers).</summary>
    private static (Pt P, Pt D) FitLine(List<Pt> pts)
    {
        var line = Fit(pts);
        var kept = pts.OrderBy(p => Math.Abs(Pt.Cross(line.D, p - line.P))).Take(Math.Max(2, pts.Count * 3 / 4)).ToList();
        return Fit(kept);

        static (Pt P, Pt D) Fit(List<Pt> q)
        {
            double mx = q.Average(p => p.X), my = q.Average(p => p.Y);
            double sxx = 0, syy = 0, sxy = 0;
            foreach (var p in q) { double dx = p.X - mx, dy = p.Y - my; sxx += dx * dx; syy += dy * dy; sxy += dx * dy; }
            double angle = 0.5 * Math.Atan2(2 * sxy, sxx - syy);
            return (new(mx, my), new(Math.Cos(angle), Math.Sin(angle)));
        }
    }

    private static Pt? Intersect((Pt P, Pt D) a, (Pt P, Pt D) b)
    {
        double den = Pt.Cross(a.D, b.D);
        if (Math.Abs(den) < 1e-9) return null;
        double t = Pt.Cross(b.P - a.P, b.D) / den;
        return a.P + a.D * t;
    }
}
