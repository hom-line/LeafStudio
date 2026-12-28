namespace DuplexScanPDF.Imaging;

/// <summary>Second way to find a document (added 2026-11-16 after the first M6 try): from straight lines instead of
/// regions, so a page with one side past the photo's edge, or with a gap in its outline, is still found. Long straight
/// edges are found with a Hough transform on thinned edges; the photo's own borders are also allowed as sides (at most
/// two), every other side must have clean margin just inside it (<see cref="CleanInside"/>) and the inside must have
/// something printed on it (<see cref="HasContent"/>). Every pair of roughly horizontal lines and pair of roughly vertical lines makes a
/// candidate; a side counts only if an edge runs along nearly all of it without a long break, so lines that merely
/// continue across the table (two documents side by side, a striped table) are not taken. The biggest well-supported
/// candidate wins. Works on the detector's ~1,000 px copy.</summary>
internal static partial class LineQuad
{
    internal sealed record Result(Quad Quad, double Support, int BorderSides, bool Guess = false);

    private sealed record Line(double Theta, double Rho, bool Border)
    {
        public double Cos { get; } = Math.Cos(Theta);
        public double Sin { get; } = Math.Sin(Theta);
    }

    private const int MaxPeaksPerDirection = 30;
    private const double MinCoverage = 0.7, MinEndCoverage = 0.6, MinStep = 4, MinContent = 0.12, MaxGapShare = 0.15, MinAreaShare = 0.12, MaxAreaShare = 0.97;

    public static Result? Find(float[] gray, int w, int h, float threshold, bool tryPalePage = false,
        CancellationToken cancel = default)
    {
        var (mag, ang) = Sobel(gray, w, h);
        // Votes come from much weaker edges than the region pass uses (a page's edge against a pale wall can be faint);
        // whether a candidate side really has an edge under it is checked separately.
        var thin = Thin(mag, ang, w, h, 0.25f * threshold);
        var votes = Vote(thin, ang, w, h, out int diagonal);
        var result = Search(Peaks(votes, diagonal, (int)(0.12 * Math.Min(w, h)), 5, 12));
        if (result is not null || !tryPalePage) return result;
        float bright = BrightReference(gray, w, h);
        if (bright <= 0) return null;
        var faint = Peaks(votes, diagonal, (int)(0.04 * Math.Min(w, h)), 2, 4);
        return Search(Peaks(votes, diagonal, (int)(0.05 * Math.Min(w, h)), 3, 5), bright)
            ?? FindGuess(faint, gray, mag, w, h, threshold, bright, cancel)
            ?? FindFaintPaper(faint, thin, gray, mag, ang, w, h, threshold, bright, cancel);

        Result? Search(List<Line> lines, float brightReference = 0)
        {
            bool palePage = brightReference > 0;
            double minStep = palePage ? MinStep * brightReference / 255 : MinStep;
            // Lines that hug a photo border duplicate a boundary of the frame.
            lines.RemoveAll(l => HugsBorder(l, w, h));
            if (Trace is not null) foreach (var l in lines) Trace($"peak theta {l.Theta * 180 / Math.PI:0} rho {l.Rho:0}");
            if (!palePage)
            {
                lines.Add(new(0, 0, true));
                lines.Add(new(0, w, true));
                lines.Add(new(Math.PI / 2, 0, true));
                lines.Add(new(Math.PI / 2, h, true));
            }
            // A line whose normal is near vertical runs across (top/bottom); otherwise it runs down (left/right).
            var across = lines.Where(l => Math.Abs(l.Theta - Math.PI / 2) < Math.PI / 4).OrderBy(l => YAt(l, w / 2.0)).ToList();
            var down = lines.Where(l => Math.Abs(l.Theta - Math.PI / 2) >= Math.PI / 4).OrderBy(l => XAt(l, h / 2.0)).ToList();
            var sideCache = new Dictionary<(Line, Line, Line), (double Coverage, bool Ok)>();
            (double Coverage, bool Ok) SideOf(Line line, Line from, Line to)
            {
                if (sideCache.TryGetValue((line, from, to), out var r)) return r;
                if (line.Border) r = (1, true);
                else if (Cross(line, from) is not { } a || Cross(line, to) is not { } b) r = (0, false);
                else r = Support(a, b, gray, mag, ang, w, h, threshold, reach: palePage ? 4 : 2, minStep: minStep);
                sideCache[(line, from, to)] = r;
                return r;
            }
            Result? best = null;
            double bestScore = 0;
            double minW = (palePage ? 0.12 : 0.15) * w, minH = (palePage ? 0.12 : 0.15) * h;
            for (int t = 0; t < across.Count; t++)
            for (int b = t + 1; b < across.Count; b++)
            {
                Line top = across[t], bottom = across[b];
                if (YAt(bottom, w / 2.0) - YAt(top, w / 2.0) < minH) continue;
                for (int l = 0; l < down.Count; l++)
                for (int r = l + 1; r < down.Count; r++)
                {
                    Line left = down[l], right = down[r];
                    if (XAt(right, h / 2.0) - XAt(left, h / 2.0) < minW) continue;
                    int borders = (top.Border ? 1 : 0) + (bottom.Border ? 1 : 0) + (left.Border ? 1 : 0) + (right.Border ? 1 : 0);
                    if (borders > 2) continue;
                    if (Cross(top, left) is not { } tl || Cross(top, right) is not { } tr
                        || Cross(bottom, right) is not { } br || Cross(bottom, left) is not { } bl) continue;
                    var q = new Quad(tl, tr, br, bl);
                    if (!q.Corners.All(c => c.X >= -1 && c.Y >= -1 && c.X <= w + 1 && c.Y <= h + 1)) continue;
                    double area = q.Area;
                    if (area < (palePage ? 0.06 : MinAreaShare) * w * h || area > MaxAreaShare * w * h || !q.IsConvex || !AnglesOk(q)) continue;
                    double score0 = palePage ? Math.Sqrt(area) : area * Math.Pow(0.97, borders);
                    if (score0 <= bestScore) continue; // cannot win even with full support
                    var s1 = SideOf(top, left, right);
                    if (!s1.Ok) continue;
                    var s2 = SideOf(right, top, bottom);
                    if (!s2.Ok) continue;
                    var s3 = SideOf(bottom, left, right);
                    if (!s3.Ok) continue;
                    var s4 = SideOf(left, top, bottom);
                    if (!s4.Ok) continue;
                    // Just inside every real side there is clean margin: cover art, a label's print or a striped table
                    // has edges right there and is not taken for a page.
                    double weakest = Math.Min(Math.Min(s1.Coverage, s2.Coverage), Math.Min(s3.Coverage, s4.Coverage));
                    if (palePage)
                    {
                        // Four long, well-supported edges rule out isolated holes and repeated short strokes.
                        // Require pale paper inside and allow printing or shelf texture near at most two sides.
                        if (weakest < 0.82 || !PaleInside(q, gray, w, h, 0.75f * brightReference)) continue;
                        var corners = q.Corners;
                        int clean = corners.Where((a, i) => CleanInside(a, corners[(i + 1) % 4], mag, w, h, threshold)).Count();
                        if (clean < 2) continue;
                    }
                    else if (!top.Border && !CleanInside(tl, tr, mag, w, h, threshold) ||
                        !right.Border && !CleanInside(tr, br, mag, w, h, threshold) ||
                        !bottom.Border && !CleanInside(br, bl, mag, w, h, threshold) ||
                        !left.Border && !CleanInside(bl, tl, mag, w, h, threshold)) continue;
                    if (!HasContent(q, mag, w, h, threshold)) continue;
                    double support = new[] { (s1, top), (s2, right), (s3, bottom), (s4, left) }.Where(x => !x.Item2.Border).Average(x => x.Item1.Coverage);
                    // The largest outline can run into a neighbouring surface. Prefer continuity on all four sides
                    // in the pale-page search, where many close peaks can compete for the same side.
                    double score = score0 * support * (palePage ? weakest : 1);
                    if (score > bestScore) { bestScore = score; best = new(q, support, borders); }
                }
            }
            return best;
        }
    }

    /// <summary>Suggest a lighter printed surface only after every strict pass fails. A page next to another pale
    /// surface can lose part of one edge, so assess the signed step into the paper and require three strong sides.</summary>
    private static Result? FindGuess(List<Line> lines, float[] gray, float[] mag, int w, int h, float threshold,
        float bright, CancellationToken cancel)
    {
        const double WeakSide = 0.40, StrongSide = 0.72;
        lines.RemoveAll(l => HugsBorder(l, w, h));
        var across = lines.Where(IsAcross).OrderBy(l => YAt(l, w / 2.0)).ToArray();
        var down = lines.Where(l => !IsAcross(l)).OrderBy(l => XAt(l, h / 2.0)).ToArray();
        static bool IsAcross(Line line) => Math.Abs(line.Theta - Math.PI / 2) < Math.PI / 4;

        double minStep = Math.Max(4, 0.025 * bright);
        var sideCache = new Dictionary<(Line, Line, Line), double>();
        double SideOf(Line line, Line from, Line to, Pt a, Pt b)
        {
            var key = (line, from, to);
            if (!sideCache.TryGetValue(key, out double coverage))
                sideCache[key] = coverage = LighterInside(a, b, gray, w, h, minStep);
            return coverage;
        }

        Result? best = null;
        double bestScore = 0;
        for (int t = 0; t < across.Length; t++)
        {
            cancel.ThrowIfCancellationRequested();
            var top = across[t];
            for (int b = t + 1; b < across.Length; b++)
            {
                var bottom = across[b];
                if (YAt(bottom, w / 2.0) - YAt(top, w / 2.0) < 0.12 * h) continue;
                for (int l = 0; l < down.Length; l++)
                for (int r = l + 1; r < down.Length; r++)
                {
                    var left = down[l];
                    var right = down[r];
                    if (XAt(right, h / 2.0) - XAt(left, h / 2.0) < 0.08 * w ||
                        Cross(top, left) is not { } tl || Cross(top, right) is not { } tr ||
                        Cross(bottom, right) is not { } br || Cross(bottom, left) is not { } bl) continue;
                    var q = new Quad(tl, tr, br, bl);
                    var corners = q.Corners;
                    if (corners.Any(p => p.X < 0 || p.Y < 0 || p.X > w || p.Y > h)) continue;
                    double area = q.Area;
                    if (area < 0.03 * w * h || area > MaxAreaShare * w * h || !q.IsConvex || !AnglesOk(q)) continue;
                    double size = Math.Sqrt(area);
                    if (size <= bestScore) continue;

                    double s1 = SideOf(top, left, right, tl, tr);
                    if (s1 < WeakSide) continue;
                    double s2 = SideOf(right, top, bottom, tr, br);
                    if (s2 < WeakSide || s1 < StrongSide && s2 < StrongSide) continue;
                    double s3 = SideOf(bottom, right, left, br, bl);
                    double s4 = SideOf(left, bottom, top, bl, tl);
                    double weakest = Math.Min(Math.Min(s1, s2), Math.Min(s3, s4));
                    if (weakest < WeakSide || (s1 < StrongSide ? 1 : 0) + (s2 < StrongSide ? 1 : 0) +
                        (s3 < StrongSide ? 1 : 0) + (s4 < StrongSide ? 1 : 0) > 1) continue;
                    double support = (s1 + s2 + s3 + s4) / 4;
                    double score = size * support * Math.Sqrt(weakest);
                    if (score <= bestScore || !PaleInside(q, gray, w, h, 0.75f * bright) ||
                        !HasContent(q, mag, w, h, threshold)) continue;
                    int clean = corners.Where((a, i) => CleanInside(a, corners[(i + 1) % 4], mag, w, h, threshold)).Count();
                    if (clean < 2) continue;
                    bestScore = score;
                    best = new(q, support, 0, Guess: true);
                }
            }
        }
        return best;
    }

    private static double LighterInside(Pt a, Pt b, float[] gray, int w, int h, double minStep)
    {
        const int Samples = 48;
        var d = b - a;
        double length = d.Length;
        if (length < 0.04 * Math.Min(w, h)) return 0;
        var n = new Pt(-d.Y, d.X) * (1 / length);
        int hits = 0, start = 0, end = 0;
        for (int i = 0; i < Samples; i++)
        {
            var p = a + d * (0.03 + 0.94 * (i + 0.5) / Samples);
            double step = (At(p + n * 4) + At(p + n * 7) - At(p - n * 4) - At(p - n * 7)) / 2;
            if (!(step >= minStep)) continue;
            hits++;
            if (i < 8) start++;
            if (i >= Samples - 8) end++;
        }
        return start >= 3 && end >= 3 ? (double)hits / Samples : 0;

        float At(Pt p)
        {
            int x = (int)Math.Round(p.X), y = (int)Math.Round(p.Y);
            return (uint)x < w && (uint)y < h ? gray[y * w + x] : float.NaN;
        }
    }

    private static float BrightReference(float[] gray, int w, int h)
    {
        // A bright percentile represents lit surfaces and ignores small highlights.
        const int grid = 40;
        Span<float> samples = stackalloc float[grid * grid];
        for (int y = 0; y < grid; y++)
        for (int x = 0; x < grid; x++)
            samples[y * grid + x] = gray[((2 * y + 1) * h / (2 * grid)) * w + (2 * x + 1) * w / (2 * grid)];
        samples.Sort();
        return samples[9 * samples.Length / 10];
    }

    private static bool PaleInside(Quad q, float[] gray, int w, int h, float minLuma)
    {
        var map = Perspective.OutputToSource(q, 20, 20);
        int pale = 0;
        for (int y = 2; y < 18; y++)
        for (int x = 2; x < 18; x++)
        {
            var p = map.Apply(new(x + 0.5, y + 0.5));
            int sx = (int)p.X, sy = (int)p.Y;
            if ((uint)sx < w && (uint)sy < h && gray[sy * w + sx] >= minLuma) pale++;
        }
        return pale >= 176;
    }

    /// <summary>Diagnostics (tests only): coverage, longest break and end coverage of each side of a given outline.</summary>
    internal static string Explain(float[] gray, int w, int h, float threshold, Quad q)
    {
        var (mag, ang) = Sobel(gray, w, h);
        var c = q.Corners;
        return $"content {ContentShare(q, mag, w, h, threshold):0.000}; " + string.Join("; ", Enumerable.Range(0, 4).Select(i =>
        {
            LastDetail = "";
            var r = Support(c[i], c[(i + 1) % 4], gray, mag, ang, w, h, threshold);
            string detail = LastDetail ?? "";
            LastDetail = null;
            return $"side {i}: cov {r.Coverage:0.00} ok {r.Ok} {detail} clean inside {CleanInside(c[i], c[(i + 1) % 4], mag, w, h, threshold)}";
        }));
    }

    /// <summary>Diagnostics only: non-null while <see cref="Explain"/> collects the details of one side.</summary>
    [ThreadStatic] private static string? LastDetail;

    /// <summary>Diagnostics only (the test program's --detect): receives the lines found.</summary>
    internal static Action<string>? Trace;

    /// <summary>True when the band 8..16 px inside the side (to the right of a-to-b, which is inside for corners in
    /// clockwise order) has an edge in under 20% of its samples. The band starts 8 px in because the smoothed side
    /// itself is a few pixels wide.</summary>
    private static bool CleanInside(Pt a, Pt b, float[] mag, int w, int h, float threshold)
    {
        var dir = b - a;
        double len = dir.Length;
        if (len < 10) return false;
        var d = dir * (1 / len);
        var n = new Pt(-d.Y, d.X);
        int samples = 0, hits = 0;
        for (double s = 0.1 * len; s <= 0.9 * len; s += 3)
        for (int k = 8; k <= 16; k += 2)
        {
            var p = a + d * s + n * k;
            int x = (int)Math.Round(p.X), y = (int)Math.Round(p.Y);
            if (x < 1 || y < 1 || x >= w - 1 || y >= h - 1) continue;
            samples++;
            if (mag[y * w + x] > threshold) hits++;
        }
        return samples > 0 && hits < 0.2 * samples;
    }

    /// <summary>True when at least 12% of the middle of the outline (10% in from each side) has an edge: a document has
    /// something printed on it, while a smooth blurred background between two straight edges does not. A blank page is
    /// left to the region pass or to the user.</summary>
    /// <summary>True when at least three of the four sides have clean margin just inside (a region outline).</summary>
    internal static bool Margins(Quad q, float[] mag, int w, int h, float threshold)
    {
        var c = q.Corners;
        return Enumerable.Range(0, 4).Count(i => CleanInside(c[i], c[(i + 1) % 4], mag, w, h, threshold)) >= 3;
    }

    private static bool HasContent(Quad q, float[] mag, int w, int h, float threshold) => ContentShare(q, mag, w, h, threshold) >= MinContent;

    private static double ContentShare(Quad q, float[] mag, int w, int h, float threshold)
    {
        var c = q.Corners;
        const int N = 60;
        int samples = 0, hits = 0;
        for (int j = 0; j < N; j++)
        for (int i = 0; i < N; i++)
        {
            double u = 0.1 + 0.8 * (i + 0.5) / N, v = 0.1 + 0.8 * (j + 0.5) / N;
            var top = c[0] + (c[1] - c[0]) * u;
            var bottom = c[3] + (c[2] - c[3]) * u;
            var p = top + (bottom - top) * v;
            int x = (int)p.X, y = (int)p.Y;
            if (x < 1 || y < 1 || x >= w - 1 || y >= h - 1) continue;
            samples++;
            if (mag[y * w + x] > threshold) hits++;
        }
        return samples == 0 ? 0 : (double)hits / samples;
    }

    private static bool HugsBorder(Line l, int w, int h)
    {
        double mx = 0.02 * w, my = 0.02 * h;
        if (Math.Abs(l.Theta - Math.PI / 2) < Math.PI / 4)
        {
            double y0 = YAt(l, 0), y1 = YAt(l, w);
            return (y0 <= my && y1 <= my) || (y0 >= h - my && y1 >= h - my);
        }
        double x0 = XAt(l, 0), x1 = XAt(l, h);
        return (x0 <= mx && x1 <= mx) || (x0 >= w - mx && x1 >= w - mx);
    }

    private static double YAt(Line l, double x) => Math.Abs(l.Sin) < 1e-9 ? double.NaN : (l.Rho - x * l.Cos) / l.Sin;
    private static double XAt(Line l, double y) => Math.Abs(l.Cos) < 1e-9 ? double.NaN : (l.Rho - y * l.Sin) / l.Cos;

    private static Pt? Cross(Line a, Line b)
    {
        double det = a.Cos * b.Sin - a.Sin * b.Cos;
        if (Math.Abs(det) < 1e-6) return null;
        return new((a.Rho * b.Sin - b.Rho * a.Sin) / det, (a.Cos * b.Rho - b.Cos * a.Rho) / det);
    }

    /// <summary>Interior angles 55..125 degrees and opposite sides within 35 degrees of parallel (a photographed page
    /// is never more skewed than that).</summary>
    private static bool AnglesOk(Quad q)
    {
        var c = q.Corners;
        for (int i = 0; i < 4; i++)
        {
            var a = c[(i + 3) % 4] - c[i];
            var b = c[(i + 1) % 4] - c[i];
            double cos = (a.X * b.X + a.Y * b.Y) / (a.Length * b.Length);
            if (Math.Abs(cos) > Math.Cos(55 * Math.PI / 180)) return false;
        }
        for (int i = 0; i < 2; i++)
        {
            var a = c[i + 1] - c[i];
            var b = c[(i + 3) % 4] - c[(i + 2) % 4];
            double cos = -(a.X * b.X + a.Y * b.Y) / (a.Length * b.Length);
            if (cos < Math.Cos(35 * Math.PI / 180)) return false;
        }
        return true;
    }

    private static (float[] Mag, float[] Ang) Sobel(float[] g, int w, int h)
    {
        var m = new float[w * h];
        var a = new float[w * h];
        Parallel.For(1, h - 1, y =>
        {
            for (int x = 1; x < w - 1; x++)
            {
                int i = y * w + x;
                float gx = g[i - w + 1] + 2 * g[i + 1] + g[i + w + 1] - g[i - w - 1] - 2 * g[i - 1] - g[i + w - 1];
                float gy = g[i + w - 1] + 2 * g[i + w] + g[i + w + 1] - g[i - w - 1] - 2 * g[i - w] - g[i - w + 1];
                m[i] = MathF.Sqrt(gx * gx + gy * gy);
                a[i] = MathF.Atan2(gy, gx);
            }
        });
        return (m, a);
    }

    /// <summary>Edge pixels that are the strongest across the edge (non-maximum suppression).</summary>
    private static bool[] Thin(float[] mag, float[] ang, int w, int h, float threshold)
    {
        var o = new bool[w * h];
        Parallel.For(2, h - 2, y =>
        {
            for (int x = 2; x < w - 2; x++)
            {
                int i = y * w + x;
                if (mag[i] <= threshold) continue;
                int dx = (int)Math.Round(Math.Cos(ang[i])), dy = (int)Math.Round(Math.Sin(ang[i]));
                if (mag[i] >= mag[i + dy * w + dx] && mag[i] >= mag[i - dy * w - dx]) o[i] = true;
            }
        });
        return o;
    }

    private const int Bins = 180;

    /// <summary>Each thin edge pixel votes for lines within 4 degrees of its own edge direction.</summary>
    private static int[] Vote(bool[] thin, float[] ang, int w, int h, out int diag)
    {
        diag = (int)Math.Ceiling(Math.Sqrt((double)w * w + (double)h * h));
        int rhos = 2 * diag + 1;
        var acc = new int[Bins * rhos];
        var cos = new double[Bins];
        var sin = new double[Bins];
        for (int t = 0; t < Bins; t++) { cos[t] = Math.Cos(t * Math.PI / Bins); sin[t] = Math.Sin(t * Math.PI / Bins); }
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int i = y * w + x;
            if (!thin[i]) continue;
            double a = ang[i];
            if (a < 0) a += Math.PI;
            int centre = (int)Math.Round(a * Bins / Math.PI);
            for (int d = -4; d <= 4; d++)
            {
                int t = ((centre + d) % Bins + Bins) % Bins;
                int r = (int)Math.Round(x * cos[t] + y * sin[t]) + diag;
                acc[t * rhos + r]++;
            }
        }
        return acc;
    }

    /// <summary>Up to 30 lines in each direction, with neighbouring peaks suppressed.</summary>
    private static List<Line> Peaks(int[] acc, int diag, int minVotes, int angleGap, int rhoGap)
    {
        int rhos = 2 * diag + 1;
        var cands = new List<(int Votes, int T, int R)>();
        for (int t = 0; t < Bins; t++)
        for (int r = 0; r < rhos; r++)
        {
            int v = acc[t * rhos + r];
            if (v >= Math.Max(1, minVotes)) cands.Add((v, t, r));
        }
        cands.Sort((p, q) => q.Votes.CompareTo(p.Votes));
        var kept = new List<Line>();
        var keptRaw = new List<(int T, int R)>();
        int acrossCount = 0, downCount = 0;
        foreach (var c in cands)
        {
            bool near = false;
            foreach (var k in keptRaw)
            {
                int dt = Math.Abs(c.T - k.T);
                // Near 0 / 180 degrees the same line has the opposite rho.
                if (dt <= angleGap && Math.Abs(c.R - k.R) <= rhoGap) { near = true; break; }
                if (Bins - dt <= angleGap && Math.Abs((c.R - diag) + (k.R - diag)) <= rhoGap) { near = true; break; }
            }
            if (near) continue;
            // Lines are kept per direction, so the many text lines of a page cannot push its other sides out.
            bool isAcross = Math.Abs(c.T - Bins / 2) < Bins / 4;
            if (isAcross ? acrossCount >= MaxPeaksPerDirection : downCount >= MaxPeaksPerDirection) continue;
            if (isAcross) acrossCount++; else downCount++;
            keptRaw.Add((c.T, c.R));
            kept.Add(new(c.T * Math.PI / Bins, c.R - diag, false));
            if (acrossCount >= MaxPeaksPerDirection && downCount >= MaxPeaksPerDirection) break;
        }
        return kept;
    }

    /// <summary>Whether the side from a to b is a real edge, judged two ways; either is enough. (1) An edge under it:
    /// within 2 px, gradient above 70% of the threshold, its direction within 20 degrees of the side's normal. (2) A
    /// steady step in brightness across it: the mean of 3..6 px on one side minus the other is at least 4 grey levels,
    /// with the same sign as along most of the side (a cream page on a white desk has almost no gradient, but a clear
    /// step). The pale-page pass scales that step to the image brightness. Each way needs coverage >= 70%,
    /// no break longer than 15% of the side, and at least 60% of each end tenth.
    /// The ends matter: a page side runs right into its corners, while a line of text stops at the page margin and a
    /// side stretched past a real corner runs over the table there.</summary>
    private static (double Coverage, bool Ok) Support(Pt a, Pt b, float[] gray, float[] mag, float[] ang,
        int w, int h, float threshold, int reach = 2, double minStep = MinStep)
    {
        var dir = b - a;
        double len = dir.Length;
        if (len < 10) return (0, false);
        var d = dir * (1 / len);
        var n = new Pt(-d.Y, d.X);
        double normalAngle = Math.Atan2(n.Y, n.X);
        double cosTol = Math.Cos(20 * Math.PI / 180);
        float weak = 0.7f * threshold;
        const double Step = 2;
        var at = new List<double>();
        var grad = new List<bool>();
        var diffs = new List<double>();
        for (double s = 0.03 * len; s <= 0.97 * len; s += Step)
        {
            var p = a + d * s;
            bool hit = false;
            for (int k = -reach; k <= reach && !hit; k++)
            {
                int x = (int)Math.Round(p.X + n.X * k), y = (int)Math.Round(p.Y + n.Y * k);
                if (x < 1 || y < 1 || x >= w - 1 || y >= h - 1) continue;
                int i = y * w + x;
                if (mag[i] <= weak) continue;
                if (Math.Abs(Math.Cos(ang[i] - normalAngle)) >= cosTol) hit = true;
            }
            double plus = 0, minus = 0;
            int np = 0, nm = 0;
            for (int k = 3; k <= 6; k++)
            {
                int x = (int)Math.Round(p.X + n.X * k), y = (int)Math.Round(p.Y + n.Y * k);
                if (x >= 0 && y >= 0 && x < w && y < h) { plus += gray[y * w + x]; np++; }
                x = (int)Math.Round(p.X - n.X * k); y = (int)Math.Round(p.Y - n.Y * k);
                if (x >= 0 && y >= 0 && x < w && y < h) { minus += gray[y * w + x]; nm++; }
            }
            at.Add(s / len);
            grad.Add(hit);
            diffs.Add(np > 0 && nm > 0 ? plus / np - minus / nm : 0);
        }
        if (at.Count == 0) return (0, false);
        var g = Judge(at, grad, len, Step);
        if (LastDetail is not null) LastDetail = $"gap {g.Gap:0.00} ends {g.Start:0.00}/{g.End:0.00}";
        if (g.Ok) return (g.Coverage, true);
        double sign = Math.Sign(diffs.Sum());
        var st = Judge(at, [.. diffs.Select(v => v * sign >= minStep)], len, Step);
        if (LastDetail is not null) LastDetail += $" | step cov {st.Coverage:0.00} gap {st.Gap:0.00} ends {st.Start:0.00}/{st.End:0.00}";
        return st.Ok ? (st.Coverage, true) : (g.Coverage, false);
    }

    private static (double Coverage, double Gap, double Start, double End, bool Ok) Judge(List<double> at, IReadOnlyList<bool> hits, double len, double step)
    {
        int samples = hits.Count, total = 0, run = 0, longest = 0, startN = 0, startHits = 0, endN = 0, endHits = 0;
        for (int i = 0; i < samples; i++)
        {
            bool hit = hits[i];
            if (at[i] <= 0.13) { startN++; if (hit) startHits++; }
            if (at[i] >= 0.87) { endN++; if (hit) endHits++; }
            if (hit) { total++; run = 0; }
            else { run++; longest = Math.Max(longest, run); }
        }
        double coverage = (double)total / samples, gap = longest * step / len;
        double start = startN == 0 ? 0 : (double)startHits / startN, end = endN == 0 ? 0 : (double)endHits / endN;
        bool ok = coverage >= MinCoverage && gap <= MaxGapShare && startN > 0 && endN > 0 && start >= MinEndCoverage && end >= MinEndCoverage;
        return (coverage, gap, start, end, ok);
    }
}
