using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.Ink;

/// <summary>S4.6 (D203 A): the filled outline of a stroke drawn the way test_notes (WPF InkCanvas) draws it.
/// - BuildDrawingAttributes: width = thickness; FitToCurve except pencil; highlighter ignores pressure;
///   fountain and highlighter have a square tip (fountain turned -30°), the others a round one.
/// - Pressure scales the width like WPF's stylus point PressureFactor (0.5 = the set width).
/// - S4.6b2: a calibrated shape (GeometryKind set) is drawn without the curve fit (test_notes CreateInkStroke), as
///   one piece per segment (the tip swept from one corner to the next, see <see cref="Pieces(InkElement)"/>): a shape
///   closes on itself or doubles back (an arrow's head), where a single outline polygon would cancel itself out.
/// One closed polygon per stroke (filled non-zero), so a translucent stroke has no darker overlaps. Pure, no
/// Avalonia: the canvas turns it into a geometry; the tests and the bounds use it directly.</summary>
public static class InkOutline
{
    public readonly record struct Pt(double X, double Y);

    /// <summary>Subdivisions per segment for the curve fit (Catmull-Rom through the samples).</summary>
    public const int CurveSteps = 4;

    public static bool FitsToCurve(string style) => style != "pencil";
    public static bool IgnoresPressure(string style) => style == "highlighter";
    public static bool SquareTip(string style) => style is "fountain" or "highlighter";
    public static double TipAngleDegrees(string style) => style == "fountain" ? -30 : 0;

    /// <summary>The width multiplier for one sample (WPF: PressureFactor 0.5 is the set width).</summary>
    public static double PressureFactor(string style, double pressure) =>
        IgnoresPressure(style) ? 1 : Math.Clamp(double.IsFinite(pressure) ? pressure : .5, 0, 1) * 2;

    /// <summary>The centre line actually drawn: the samples, or the curve through them.</summary>
    public static IReadOnlyList<(Pt P, double Pressure)> CentreLine(IReadOnlyList<InkSample> samples, string style, bool shape = false)
    {
        var raw = samples.Select(s => (new Pt(s.X, s.Y), s.Pressure)).ToList();
        if (shape || !FitsToCurve(style) || raw.Count < 3) return raw;
        var output = new List<(Pt, double)>(raw.Count * CurveSteps) { raw[0] };
        for (int i = 0; i < raw.Count - 1; i++)
        {
            var p0 = raw[Math.Max(0, i - 1)].Item1; var p1 = raw[i].Item1; var p2 = raw[i + 1].Item1; var p3 = raw[Math.Min(raw.Count - 1, i + 2)].Item1;
            for (int k = 1; k <= CurveSteps; k++)
            {
                double t = (double)k / CurveSteps, t2 = t * t, t3 = t2 * t;
                double x = .5 * (2 * p1.X + (-p0.X + p2.X) * t + (2 * p0.X - 5 * p1.X + 4 * p2.X - p3.X) * t2 + (-p0.X + 3 * p1.X - 3 * p2.X + p3.X) * t3);
                double y = .5 * (2 * p1.Y + (-p0.Y + p2.Y) * t + (2 * p0.Y - 5 * p1.Y + 4 * p2.Y - p3.Y) * t2 + (-p0.Y + 3 * p1.Y - 3 * p2.Y + p3.Y) * t3);
                output.Add((new Pt(x, y), raw[i].Pressure + (raw[i + 1].Pressure - raw[i].Pressure) * t));
            }
        }
        return output;
    }

    /// <summary>Half the stroke's width across a direction whose normal points at <paramref name="normalAngle"/>.</summary>
    public static double HalfWidth(string style, double width, double normalAngle)
    {
        if (!SquareTip(style)) return width / 2;
        double psi = normalAngle - TipAngleDegrees(style) * Math.PI / 180;
        return width / 2 * (Math.Abs(Math.Cos(psi)) + Math.Abs(Math.Sin(psi)));
    }

    /// <summary>The outline polygon (closed; last point not repeated).</summary>
    public static IReadOnlyList<Pt> Polygon(InkElement ink) => Polygon(ink.Samples, ink.PenStyle, ink.Thickness, ink.GeometryKind.Length > 0);

    /// <summary><paramref name="shape"/>: a calibrated shape, drawn through its corners without the curve fit.</summary>
    public static IReadOnlyList<Pt> Polygon(IReadOnlyList<InkSample> samples, string style, double thickness, bool shape = false)
    {
        if (samples.Count == 0) return [];
        var line = Dedupe(CentreLine(samples, style, shape));
        double W(int i) => Math.Max(.3, thickness * PressureFactor(style, line[i].Pressure));
        if (line.Count == 1) return Dot(line[0].P, W(0), style);

        int n = line.Count;
        var left = new Pt[n];
        var right = new Pt[n];
        double firstAngle = 0, lastAngle = 0;
        for (int i = 0; i < n; i++)
        {
            var a = line[Math.Max(0, i - 1)].P; var b = line[Math.Min(n - 1, i + 1)].P;
            double dx = b.X - a.X, dy = b.Y - a.Y, len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-9) { dx = 1; dy = 0; len = 1; }
            double nx = -dy / len, ny = dx / len;
            double r = HalfWidth(style, W(i), Math.Atan2(ny, nx));
            left[i] = new Pt(line[i].P.X + nx * r, line[i].P.Y + ny * r);
            right[i] = new Pt(line[i].P.X - nx * r, line[i].P.Y - ny * r);
            if (i == 0) firstAngle = Math.Atan2(dy, dx);
            if (i == n - 1) lastAngle = Math.Atan2(dy, dx);
        }
        var poly = new List<Pt>(n * 2 + 16);
        poly.AddRange(left);
        if (!SquareTip(style)) poly.AddRange(Arc(line[n - 1].P, (left[n - 1], right[n - 1]), lastAngle));
        for (int i = n - 1; i >= 0; i--) poly.Add(right[i]);
        if (!SquareTip(style)) poly.AddRange(Arc(line[0].P, (right[0], left[0]), firstAngle + Math.PI));
        return poly;
    }

    /// <summary>The filled pieces of a stroke: one outline for ordinary ink; for a calibrated shape, the tip swept
    /// along each segment (the convex hull of the tip at both ends, all wound the same way, so the pieces fill as one
    /// with the non-zero rule, the way WPF's stylus sweeps a polyline without curve fit).</summary>
    public static IReadOnlyList<IReadOnlyList<Pt>> Pieces(InkElement ink) => Pieces(ink.Samples, ink.PenStyle, ink.Thickness, ink.GeometryKind.Length > 0);

    public static IReadOnlyList<IReadOnlyList<Pt>> Pieces(IReadOnlyList<InkSample> samples, string style, double thickness, bool shape = false)
    {
        if (!shape) return [Polygon(samples, style, thickness)];
        if (samples.Count == 0) return [];
        var line = Dedupe(CentreLine(samples, style, shape: true));
        double W(int i) => Math.Max(.3, thickness * PressureFactor(style, line[i].Pressure));
        if (line.Count == 1) return [Dot(line[0].P, W(0), style)];
        var pieces = new List<IReadOnlyList<Pt>>(line.Count - 1);
        for (int i = 0; i + 1 < line.Count; i++)
            pieces.Add(Hull([.. Dot(line[i].P, W(i), style), .. Dot(line[i + 1].P, W(i + 1), style)]));
        return pieces;
    }

    /// <summary>The convex hull (Andrew's monotone chain), always wound the same way.</summary>
    private static List<Pt> Hull(List<Pt> pts)
    {
        pts.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
        static double Cross(Pt o, Pt a, Pt b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        var hull = new List<Pt>(pts.Count + 1);
        foreach (var p in pts)
        {
            while (hull.Count >= 2 && Cross(hull[^2], hull[^1], p) <= 0) hull.RemoveAt(hull.Count - 1);
            hull.Add(p);
        }
        int lower = hull.Count + 1;
        for (int i = pts.Count - 2; i >= 0; i--)
        {
            while (hull.Count >= lower && Cross(hull[^2], hull[^1], pts[i]) <= 0) hull.RemoveAt(hull.Count - 1);
            hull.Add(pts[i]);
        }
        hull.RemoveAt(hull.Count - 1);
        return hull;
    }

    /// <summary>The bounds of the drawn stroke (test_notes stores Stroke.GetBounds() as the element's box).</summary>
    public static (double X, double Y, double Width, double Height) Bounds(IReadOnlyList<InkSample> samples, string style, double thickness, bool shape = false)
    {
        var poly = shape ? Pieces(samples, style, thickness, shape: true).SelectMany(p => p).ToList() : Polygon(samples, style, thickness);
        if (poly.Count == 0) return (0, 0, 0, 0);
        double minX = poly.Min(p => p.X), minY = poly.Min(p => p.Y);
        return (minX, minY, Math.Max(0, poly.Max(p => p.X) - minX), Math.Max(0, poly.Max(p => p.Y) - minY));
    }

    /// <summary>Whether a round eraser at (x, y) touches the stroke (整筆擦除: WPF EraseByStroke).</summary>
    public static bool Hits(InkElement ink, double x, double y, double eraserDiameter)
    {
        if (ink.Samples.Count == 0) return false;
        double reach = eraserDiameter / 2 + ink.Thickness * (IgnoresPressure(ink.PenStyle) ? 1 : 2) / 2 * (SquareTip(ink.PenStyle) ? Math.Sqrt(2) : 1);
        if (x < ink.X - reach || x > ink.X + ink.Width + reach || y < ink.Y - reach || y > ink.Y + ink.Height + reach)
        {
            // the box may be stale for a stroke from another program: fall back to the samples
            if (ink.Samples.All(s => Math.Abs(s.X - x) > reach + 50 || Math.Abs(s.Y - y) > reach + 50)) return false;
        }
        double edge = eraserDiameter / 2;
        for (int i = 0; i < ink.Samples.Count; i++)
        {
            var a = ink.Samples[i]; var b = ink.Samples[Math.Min(ink.Samples.Count - 1, i + 1)];
            double half = ink.Thickness * Math.Max(PressureFactor(ink.PenStyle, a.Pressure), PressureFactor(ink.PenStyle, b.Pressure)) / 2;
            if (SegmentDistance(x, y, a.X, a.Y, b.X, b.Y) <= edge + half) return true;
        }
        return false;
    }

    public static double SegmentDistance(double px, double py, double ax, double ay, double bx, double by)
    {
        double dx = bx - ax, dy = by - ay, len2 = dx * dx + dy * dy;
        double t = len2 < 1e-12 ? 0 : Math.Clamp(((px - ax) * dx + (py - ay) * dy) / len2, 0, 1);
        double cx = ax + dx * t - px, cy = ay + dy * t - py;
        return Math.Sqrt(cx * cx + cy * cy);
    }

    private static List<(Pt P, double Pressure)> Dedupe(IReadOnlyList<(Pt P, double Pressure)> line)
    {
        var output = new List<(Pt, double)>(line.Count);
        foreach (var s in line)
            if (output.Count == 0 || Math.Abs(output[^1].Item1.X - s.P.X) + Math.Abs(output[^1].Item1.Y - s.P.Y) > 1e-6) output.Add(s);
        return output;
    }

    private static IEnumerable<Pt> Arc(Pt centre, (Pt From, Pt To) ends, double outward)
    {
        double r = Math.Sqrt(Math.Pow(ends.From.X - centre.X, 2) + Math.Pow(ends.From.Y - centre.Y, 2));
        double start = Math.Atan2(ends.From.Y - centre.Y, ends.From.X - centre.X);
        double end = Math.Atan2(ends.To.Y - centre.Y, ends.To.X - centre.X);
        // go round the outward side (through the stroke's direction at this end)
        double sweep = end - start;
        while (sweep <= -Math.PI) sweep += 2 * Math.PI;
        while (sweep > Math.PI) sweep -= 2 * Math.PI;
        double mid = start + sweep / 2;
        if (Math.Cos(mid - outward) < 0) sweep = sweep > 0 ? sweep - 2 * Math.PI : sweep + 2 * Math.PI;
        const int steps = 8;
        for (int k = 1; k < steps; k++)
        {
            double a = start + sweep * k / steps;
            yield return new Pt(centre.X + r * Math.Cos(a), centre.Y + r * Math.Sin(a));
        }
    }

    private static IReadOnlyList<Pt> Dot(Pt c, double width, string style)
    {
        if (SquareTip(style))
        {
            double a = TipAngleDegrees(style) * Math.PI / 180, h = width / 2;
            var pts = new List<Pt>();
            foreach (var (sx, sy) in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) })
                pts.Add(new Pt(c.X + (sx * h) * Math.Cos(a) - (sy * h) * Math.Sin(a), c.Y + (sx * h) * Math.Sin(a) + (sy * h) * Math.Cos(a)));
            return pts;
        }
        return Enumerable.Range(0, 16).Select(k => new Pt(c.X + width / 2 * Math.Cos(k * Math.PI / 8), c.Y + width / 2 * Math.Sin(k * Math.PI / 8))).ToList();
    }
}
