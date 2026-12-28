namespace DuplexScanPDF.Imaging;

internal static partial class LineQuad
{
    // A pale cover can have several weak or interrupted edges, especially where loose sheets angle away
    // from it. Keep this search behind the stricter passes and require print inside the recovered surface.
    private static Result? FindFaintPaper(List<Line> lines, bool[] thin, float[] gray, float[] mag, float[] angles,
        int w, int h, float threshold, float bright, CancellationToken cancel)
    {
        var (positive, negative) = PaperVotes(thin, gray, angles, w, h, bright, out int diagonal);
        var litInside = Peaks(positive, diagonal, 17, 3, 5);
        var oppositeLitInside = Peaks(negative, diagonal, 17, 3, 5);
        static bool Across(Line l) => Math.Abs(l.Theta - Math.PI / 2) < Math.PI / 4;
        Line[] Candidates(bool across, bool normalInside, Line border) =>
            [.. lines.Where(l => Across(l) == across).Concat(
                litInside.Where(l => Across(l) == across && (across || l.Cos > 0) == normalInside))
            .Concat(oppositeLitInside.Where(l => Across(l) == across && (across || l.Cos > 0) != normalInside))
            .Distinct(), border];
        var tops = Candidates(true, true, new(Math.PI / 2, 0, true));
        var bottoms = Candidates(true, false, new(Math.PI / 2, h, true));
        var lefts = Candidates(false, true, new(0, 0, true));
        var rights = Candidates(false, false, new(0, w, true));
        var topLeft = Intersections(tops, lefts);
        var topRight = Intersections(tops, rights);
        var bottomLeft = Intersections(bottoms, lefts);
        var bottomRight = Intersections(bottoms, rights);
        var topY = tops.Select(line => YAt(line, w * .5)).ToArray();
        var bottomY = bottoms.Select(line => YAt(line, w * .5)).ToArray();
        var leftX = lefts.Select(line => XAt(line, h * .5)).ToArray();
        var rightX = rights.Select(line => XAt(line, h * .5)).ToArray();
        const double MaxAngleDifference = 35 * Math.PI / 180 + 1e-9;
        static bool ParallelEnough(Line a, Line b)
        {
            double angle = Math.Abs(a.Theta - b.Theta);
            return Math.Min(angle, Math.PI - angle) <= MaxAngleDifference;
        }
        var topSupport = new double[tops.Length, lefts.Length, rights.Length];
        var bottomSupport = new double[bottoms.Length, lefts.Length, rights.Length];
        const double MinimumSideSupport = .21;
        Result? best = null;
        double bestScore = 0;
        double areaMin = .04 * w * h, areaMax = .78 * w * h;
        var rightEdges = new List<(int Index, Pt Top, Pt Bottom, double Support)>(rights.Length);
        for (int t = 0; t < tops.Length; t++)
        {
            cancel.ThrowIfCancellationRequested();
            var top = tops[t];
            for (int b = 0; b < bottoms.Length; b++)
            {
                var bottom = bottoms[b];
                if (bottomY[b] - topY[t] < .16 * h || top.Border && bottom.Border || !ParallelEnough(top, bottom)) continue;
                int horizontalBorders = (top.Border ? 1 : 0) + (bottom.Border ? 1 : 0);
                rightEdges.Clear();
                for (int r = 0; r < rights.Length; r++)
                {
                    var right = rights[r];
                    if (horizontalBorders > 0 && right.Border || topRight[t, r] is not { } tr ||
                        bottomRight[b, r] is not { } br || Pt.Distance(tr, br) < .17 * h) continue;
                    double support = Side(right, tr, br);
                    if (support >= MinimumSideSupport) rightEdges.Add((r, tr, br, support));
                }
                if (rightEdges.Count == 0) continue;
                for (int l = 0; l < lefts.Length; l++)
                {
                    var left = lefts[l];
                    int leftBorders = horizontalBorders + (left.Border ? 1 : 0);
                    if (leftBorders > 1 || topLeft[t, l] is not { } tl || bottomLeft[b, l] is not { } bl ||
                        Pt.Distance(tl, bl) < .17 * h) continue;
                    double d = Side(left, bl, tl);
                    if (d < MinimumSideSupport) continue;
                    foreach (var (r, tr, br, rightScore) in rightEdges)
                    {
                        var right = rights[r];
                        int borders = leftBorders + (right.Border ? 1 : 0);
                        if (borders > 1 || rightX[r] - leftX[l] < .10 * w || !ParallelEnough(left, right)) continue;
                        double area = Math.Abs(Pt.Cross(tr - tl, br - tl) + Pt.Cross(br - tl, bl - tl)) * .5;
                        if (area < areaMin || area > areaMax ||
                            Pt.Distance(tl, tr) < .09 * w || Pt.Distance(br, bl) < .09 * w) continue;
                        ref double a = ref topSupport[t, l, r];
                        if (a == 0) a = CachedSupport(top, tl, tr);
                        if (a < MinimumSideSupport) continue;
                        ref double c = ref bottomSupport[b, l, r];
                        if (c == 0) c = CachedSupport(bottom, br, bl);
                        if (c < MinimumSideSupport) continue;
                        double coverage = (a + rightScore + c + d - borders) / (4 - borders);
                        if (coverage < (borders == 0 ? 0.50 : 0.55)) continue;
                        double score = coverage * coverage * Math.Pow(area, 0.72) * (borders == 0 ? 1 : 0.81);
                        if (score <= bestScore) continue;
                        var q = new Quad(tl, tr, br, bl);
                        if (!q.IsConvex || !AnglesOk(q) || !PaleInside(q, gray, w, h, bright * 0.78f) ||
                            !PrintedInterior(q, gray, w, h)) continue;
                        if (borders > 0)
                        {
                            var (from, to) = bottom.Border ? (br, bl) : top.Border ? (tl, tr) :
                                left.Border ? (bl, tl) : (tr, br);
                            if (!PaperReachesFrame(from, to)) continue;
                            if (bottom.Border) q = TightenTop(q);
                        }
                        bestScore = score;
                        best = new(q, coverage, borders, Guess: true);
                    }
                }
            }
        }
        if (best is { BorderSides: 0 })
            best = best with { Quad = RefineBottom(best.Quad) };
        return best;

        bool InFrame(Pt p) => p.X >= -0.01 && p.X <= w + 0.01 && p.Y >= -0.01 && p.Y <= h + 0.01;

        // A corner must be inside the frame. Compute it once for each pair of intersecting lines.
        Pt?[,] Intersections(Line[] across, Line[] down)
        {
            var corners = new Pt?[across.Length, down.Length];
            for (int i = 0; i < across.Length; i++)
            for (int j = 0; j < down.Length; j++)
            {
                double angle = Math.Abs(across[i].Theta - down[j].Theta);
                if (Math.Abs(angle - Math.PI / 2) > MaxAngleDifference) continue;
                var point = Cross(across[i], down[j]);
                if (point is { } p && InFrame(p)) corners[i, j] = p;
            }
            return corners;
        }

        double CachedSupport(Line line, Pt a, Pt b)
        {
            double support = Side(line, a, b);
            return support >= MinimumSideSupport ? support : -1;
        }

        Quad RefineBottom(Quad q)
        {
            var left = q.BottomLeft - q.TopLeft;
            var right = q.BottomRight - q.TopRight;
            var leftDirection = left * (1 / left.Length);
            var rightDirection = right * (1 / right.Length);
            double initial = BottomScore(q.BottomRight, q.BottomLeft);
            double bestBottom = initial;
            var result = q;
            // Search beyond the provisional edge when a row of print was mistaken for the paper's edge.
            int range = (int)Math.Min(0.18 * Math.Max(left.Length, right.Length), h * .12);
            for (int dl = -8; dl <= range; dl += 2)
            for (int dr = -8; dr <= range; dr += 2)
            {
                if (dl == 0 && dr == 0 || Math.Abs(dl - dr) > (q.BottomLeft - q.BottomRight).Length * .20) continue;
                var bl = q.BottomLeft + leftDirection * dl;
                var br = q.BottomRight + rightDirection * dr;
                if (!InFrame(bl) || !InFrame(br)) continue;
                double score = BottomScore(br, bl) - 0.045 * (Math.Abs(dl) + Math.Abs(dr));
                if (score <= bestBottom) continue;
                bestBottom = score;
                result = q with { BottomRight = br, BottomLeft = bl };
            }
            return bestBottom > initial + 4 && result.IsConvex ? result : q;
        }

        double BottomScore(Pt a, Pt b)
        {
            var d = b - a;
            var n = new Pt(-d.Y, d.X) * (1 / d.Length);
            const int Samples = 28;
            double score = 0;
            for (int i = 0; i < Samples; i++)
            {
                var p = a + d * (0.10 + 0.80 * (i + 0.5) / Samples);
                double paper = At(p + n * 8);
                if (paper < bright * 0.82) continue;
                double aStep = At(p + n * 3) - At(p - n * 3);
                double bStep = paper - (At(p - n * 7) + At(p - n * 11)) * 0.5;
                if (double.IsFinite(aStep) && double.IsFinite(bStep))
                    score += Math.Clamp(aStep, 0, 35) * 0.65 + Math.Clamp(bStep, 0, 45) * 0.35;
            }
            return score / Samples;
        }

        bool PaperReachesFrame(Pt a, Pt b)
        {
            var d = b - a;
            var inward = new Pt(-d.Y, d.X) * (1 / d.Length);
            int paper = 0;
            for (int i = 0; i < 15; i++)
            {
                var p = a + d * (0.25 + 0.5 * i / 14);
                double near = At(p + inward * 4), farther = At(p + inward * 23);
                if (near >= 0.84 * bright && near >= farther - 18) paper++;
            }
            return paper >= 11;
        }

        Quad TightenTop(Quad q)
        {
            // One side may follow the fan of sheets instead of the cover. A document cut by the
            // lower frame still has a visible top margin, so locate the ends of that brightness step.
            var a = q.TopLeft;
            var d = q.TopRight - a;
            double length = d.Length;
            var tangent = d * (1 / length);
            var inward = new Pt(-tangent.Y, tangent.X);
            int right = LastPaper(a, tangent, inward, length);
            int left = LastPaper(q.TopRight, tangent * -1, inward, length);
            var fixedQuad = q with { TopLeft = q.TopRight - tangent * left, TopRight = a + tangent * right };
            return fixedQuad.IsConvex ? fixedQuad : q;
        }

        int LastPaper(Pt a, Pt direction, Pt inward, double length)
        {
            int start = (int)(length * .72);
            int end = (int)Math.Min(length * 1.09, length + 12);
            int last = (int)length, supported = 0;
            for (int i = start; i < end; i++)
            {
                var p = a + direction * i;
                double inside = At(p + inward * 10), outside = At(p - inward * 7);
                if (inside - outside >= 6 && inside >= bright * 0.83)
                {
                    if (++supported >= 4) last = i;
                }
                else supported = 0;
            }
            return last;
        }

        double Side(Line line, Pt a, Pt b)
        {
            if (line.Border) return 1;
            var d = b - a;
            double length = d.Length;
            var n = new Pt(-d.Y, d.X) * (1 / length);
            double normalAngle = Math.Atan2(n.Y, n.X);
            const double AngleTolerance = .4275122649448695; // acos(0.91)
            const int Samples = 40;
            double gradientRange = Math.Max(8, threshold * 0.65);
            double hits = 0;
            for (int i = 0; i < Samples; i++)
            {
                if (hits + Samples - i < MinimumSideSupport * Samples) return 0;
                var p = a + d * ((i + 1.5) / (Samples + 2));
                double inner = At(p + n * 8);
                if (!(inner >= 0.76 * bright)) continue;
                double strongest = 3;
                for (int offset = -3; offset <= 3; offset++)
                {
                    var at = p + n * offset;
                    int x = (int)Math.Round(at.X), y = (int)Math.Round(at.Y);
                    if ((uint)x >= w || (uint)y >= h) continue;
                    int pixel = y * w + x;
                    if (mag[pixel] <= strongest) continue;
                    double difference = Math.Abs(normalAngle - angles[pixel]);
                    if (difference > Math.PI) difference = 2 * Math.PI - difference;
                    if (difference <= AngleTolerance || difference >= Math.PI - AngleTolerance)
                        strongest = mag[pixel];
                }
                if (strongest == 3) continue;
                double outer = At(p - n * 8);
                hits += Math.Clamp((strongest - 3) / gradientRange, 0, 1) * (inner >= outer - 2 ? 1 : 0.55);
            }
            return hits / Samples;
        }

        float At(Pt p)
        {
            int x = (int)Math.Round(p.X), y = (int)Math.Round(p.Y);
            return (uint)x < w && (uint)y < h ? gray[y * w + x] : float.NaN;
        }
    }

    private static (int[] Positive, int[] Negative) PaperVotes(bool[] thin, float[] gray, float[] angles,
        int w, int h, float bright, out int diagonal)
    {
        diagonal = (int)Math.Ceiling(new Pt(w, h).Length);
        int rhos = 2 * diagonal + 1;
        var positive = new int[Bins * rhos];
        var negative = new int[Bins * rhos];
        var cos = new double[Bins];
        var sin = new double[Bins];
        for (int t = 0; t < Bins; t++)
        {
            cos[t] = Math.Cos(t * Math.PI / Bins);
            sin[t] = Math.Sin(t * Math.PI / Bins);
        }
        for (int y = 12; y < h - 12; y++)
        for (int x = 12; x < w - 12; x++)
        {
            int i = y * w + x;
            if (!thin[i]) continue;
            double angle = angles[i];
            double nx = Math.Cos(angle), ny = Math.Sin(angle);
            float inner = At(x + 8 * nx, y + 8 * ny);
            float outer = At(x - 7 * nx, y - 7 * ny);
            float near = At(x + 5 * nx, y + 5 * ny);
            float sideA = At(x + 8 * nx + 6 * ny, y + 8 * ny - 6 * nx);
            float sideB = At(x + 8 * nx - 6 * ny, y + 8 * ny + 6 * nx);
            if (inner < 0.75 * bright || inner - outer < 2 || Math.Abs(inner - near) > 15 ||
                Math.Abs(inner - sideA) > 13 || Math.Abs(inner - sideB) > 13) continue;
            int centre = (int)Math.Round(angle * Bins / Math.PI);
            int weight = inner - outer >= 7 ? 3 : 1;
            for (int d = -3; d <= 3; d++)
            {
                int t = (centre + d + 2 * Bins) % Bins;
                int r = (int)Math.Round(x * cos[t] + y * sin[t]) + diagonal;
                var votes = nx * cos[t] + ny * sin[t] > 0 ? positive : negative;
                votes[t * rhos + r] += weight;
            }
        }
        return (positive, negative);

        float At(double x, double y) => gray[(int)Math.Round(y) * w + (int)Math.Round(x)];
    }

    private static bool PrintedInterior(Quad q, float[] gray, int w, int h)
    {
        const int Grid = 32;
        var map = Perspective.OutputToSource(q, Grid, Grid);
        int marks = 0, paper = 0;
        for (int y = 4; y < Grid - 4; y++)
        for (int x = 4; x < Grid - 4; x++)
        {
            var p = map.Apply(new(x + 0.5, y + 0.5));
            int xx = (int)p.X, yy = (int)p.Y;
            if (xx < 4 || xx >= w - 4 || yy < 4 || yy >= h - 4) continue;
            int i = yy * w + xx;
            float centre = gray[i];
            float localPaper = Math.Max(Math.Max(gray[i - 4], gray[i + 4]), Math.Max(gray[i - 4 * w], gray[i + 4 * w]));
            float drop = localPaper - centre;
            if (drop > 5 && drop < 65) marks++;
            if (drop < 5) paper++;
        }
        return marks >= 22 && paper >= 280;
    }
}
