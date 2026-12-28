namespace DuplexScanPDF.Collection;

// S4.14a (S4_14_SMART_INK_SPEC 2.1): 筆跡校準, the Tk version's smart_edit.classify_stroke / fit_stroke_segments
// (smooth_stroke is InkOps.Smooth, S4.3a) and annotation_editor._annot_calibrate / _annot_calibrate_selected.
// Contract by Claude; bodies by the implementing branch. T119 compares with tools/s414a_reference.py.

public static class InkCalibration
{
    /// <summary>The kinds of the two Tk menus: the selection's 筆跡校準 (auto, line, polyline, smooth, circle, square)
    /// and a single stroke's (auto, line, polyline, smooth, circle, ellipse, square, rect).</summary>
    public static readonly IReadOnlyList<string> SelectionKinds = ["auto", "line", "polyline", "smooth", "circle", "square"];
    public static readonly IReadOnlyList<string> StrokeKinds = ["auto", "line", "polyline", "smooth", "circle", "ellipse", "square", "rect"];

    /// <summary>smart_edit.classify_stroke(points, page_size): (kind, confidence); kind is polyline, line, none,
    /// circle, ellipse, square or rect.</summary>
    public static (string Kind, double Confidence) Classify(IReadOnlyList<(double X, double Y)> points, double pageWidth, double pageHeight)
    {
        if (points.Count < 2) return ("line", 0.0);
        var ps = points.Select(p => (X: p.X * pageWidth, Y: p.Y * pageHeight)).ToList();
        if (ps.Count > 1500)
        {
            int step = Math.Max(1, ps.Count / 1200);
            ps = ps.Where((_, i) => i % step == 0).ToList();
        }
        double left = ps.Min(p => p.X), right = ps.Max(p => p.X), top = ps.Min(p => p.Y), bottom = ps.Max(p => p.Y);
        double w = Math.Max(1e-8, right - left), h = Math.Max(1e-8, bottom - top);
        double diag = double.Hypot(w, h);
        double length = PyMath.Sum(ps.Zip(ps.Skip(1), (a, b) => PyMath.Dist(a, b)));
        double chord = PyMath.Dist(ps[0], ps[^1]);
        double aspect = Math.Max(w, h) / Math.Min(w, h);
        double close = chord / Math.Max(diag, 1e-8);
        double residual = PyMath.Sum(ps.Select(p => PointLineDistance(p, ps[0], ps[^1]))) / ps.Count / Math.Max(diag, 1e-8);
        if (chord / Math.Max(diag, 1e-8) > .38 && length / Math.Max(chord, 1e-8) > 1.16 && residual > .048
            && Rdp(ps, Math.Max(2.5, .022 * diag)).Count >= 3)
            return ("polyline", Math.Max(.50, Math.Min(.95, residual * 3)));
        if (chord / diag > .57 && length / Math.Max(chord, 1e-8) < 1.75 && residual < .095)
            return ("line", Math.Max(.5, 1 - Math.Min(1.0, residual / .15)));
        if (close > .42 || length < diag * 1.35) return ("none", 0.0);
        double cx = (left + right) / 2, cy = (top + bottom) / 2;
        double circular = PyMath.Sum(ps.Select(p => Math.Abs(double.Hypot((p.X - cx) / (w / 2), (p.Y - cy) / (h / 2)) - 1.0))) / ps.Count;
        double rectError = PyMath.Sum(ps.Select(p => Math.Min(Math.Min(Math.Abs(p.X - left), Math.Abs(p.X - right)),
            Math.Min(Math.Abs(p.Y - top), Math.Abs(p.Y - bottom))))) / ps.Count / Math.Min(w, h);
        if (circular < .19 && (circular < rectError * 2.9 || rectError > .072))
            return (aspect < 1.22 ? "circle" : "ellipse", Math.Max(.45, 1 - circular * 3));
        if (rectError < .14) return (aspect < 1.2 ? "square" : "rect", Math.Max(.42, 1 - rectError * 3));
        if (circular < .28) return (aspect < 1.22 ? "circle" : "ellipse", .45);
        return ("none", 0.0);
    }

    private static double PointLineDistance((double X, double Y) p, (double X, double Y) a, (double X, double Y) b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, den = double.Hypot(dx, dy);
        return Math.Abs(dy * p.X - dx * p.Y + b.X * a.Y - b.Y * a.X) / Math.Max(den, 1e-8);
    }

    /// <summary>smart_edit._rdp.</summary>
    private static List<(double X, double Y)> Rdp(List<(double X, double Y)> points, double epsilon)
    {
        if (points.Count < 3) return [.. points];
        var a = points[0];
        var b = points[^1];
        bool far = PyMath.Dist(a, b) > 1e-7;
        int best = 0;
        double bestDistance = double.NegativeInfinity;
        for (int k = 1; k < points.Count - 1; k++)
        {
            double d = far ? PointLineDistance(points[k], a, b) : PyMath.Dist(points[k], a);
            if (d > bestDistance) { bestDistance = d; best = k - 1; }
        }
        if (bestDistance <= epsilon) return [a, b];
        var head = Rdp(points.GetRange(0, best + 2), epsilon);
        head.RemoveAt(head.Count - 1);
        head.AddRange(Rdp(points.GetRange(best + 1, points.Count - best - 1), epsilon));
        return head;
    }

    /// <summary>smart_edit._deduplicate.</summary>
    private static List<(double X, double Y)> Deduplicate(List<(double X, double Y)> points, double minimum)
    {
        if (points.Count == 0) return [];
        var dst = new List<(double X, double Y)> { points[0] };
        for (int i = 1; i < points.Count - 1; i++)
            if (PyMath.Dist(points[i], dst[^1]) >= minimum) dst.Add(points[i]);
        if (points.Count > 1 && PyMath.Dist(dst[^1], points[^1]) > .001) dst.Add(points[^1]);
        return dst;
    }

    /// <summary>smart_edit.fit_stroke_segments(points, page_size, method): method auto | line | polyline | smooth.</summary>
    public static IReadOnlyList<(double X, double Y)> Fit(IReadOnlyList<(double X, double Y)> points, double pageWidth, double pageHeight, string method)
    {
        if (points.Count < 2) return points.ToArray();
        double pw = pageWidth, ph = pageHeight;
        var ps = Deduplicate(points.Select(p => (p.X * pw, p.Y * ph)).ToList(), 1.0);
        if (ps.Count < 2) return points.ToArray();
        if (method == "smooth") return InkOps.Smooth(points, pw, ph, .68);
        double left = ps.Min(q => q.X), right = ps.Max(q => q.X), top = ps.Min(q => q.Y), bottom = ps.Max(q => q.Y);
        double diag = Math.Max(1.0, double.Hypot(right - left, bottom - top));
        var fitted = Rdp(ps, Math.Max(2.5, .025 * diag));
        if (method == "line") fitted = [ps[0], ps[^1]];
        if (fitted.Count > 12) fitted = Rdp(ps, Math.Max(4.0, .065 * diag));
        if (fitted.Count > 18)
            fitted = Enumerable.Range(0, 18).Select(j => ps[(int)PyMath.Round(j * (ps.Count - 1) / 17.0)]).ToList();
        var result = new List<(double X, double Y)> { fitted[0] };
        foreach (var old in fitted.Skip(1))
        {
            var prev = result[^1];
            double dx = old.X - prev.X, dy = old.Y - prev.Y;
            (double X, double Y) q;
            if (Math.Abs(dy) < Math.Max(3.0, Math.Abs(dx) * .21)) q = (old.X, prev.Y);
            else if (Math.Abs(dx) < Math.Max(3.0, Math.Abs(dy) * .21)) q = (prev.X, old.Y);
            else if (method == "polyline") q = Math.Abs(dx) >= Math.Abs(dy) ? (old.X, prev.Y) : (prev.X, old.Y);
            else q = old;
            if (PyMath.Dist(q, prev) > 0.5) result.Add(q);
        }
        if (result.Count < 2) return points.ToArray();
        return result.Select(p => (Math.Min(1.0, Math.Max(0.0, p.X / pw)), Math.Min(1.0, Math.Max(0.0, p.Y / ph)))).ToArray();
    }

    /// <summary>_annot_calibrate(aid, kind) on one ink object: (the kind used, the new object with the same id), or
    /// (kind, null) when nothing changes ("auto" that classifies as "none"; fewer than two points; a fit with fewer than
    /// two points). "auto" classifies with the PHYSICAL page size (<paramref name="physicalWidth"/> x
    /// <paramref name="physicalHeight"/>: the PDF page's points or the picture's pixels; Tk's fallback (.707, 1));
    /// line / polyline / smooth fit with the page PICTURE's pixels (<paramref name="renderWidth"/> x
    /// <paramref name="renderHeight"/>) and stay a pen stroke without pressure; circle / ellipse / rect / square become a
    /// shape (square: rect with equal physical sides). Not an ink object: (kind, null).</summary>
    public static (string Kind, PageObject? Result) Calibrate(PageObject o, string kind, double renderWidth, double renderHeight,
        double physicalWidth, double physicalHeight)
    {
        if (o.Kind != "ink") return (kind, null);
        var pts = (o.Points ?? []).Select(p => (X: o.X - o.W / 2 + p.X * o.W, Y: o.Y - o.H / 2 + p.Y * o.H)).ToList();
        if (kind == "auto")
        {
            kind = Classify(pts, physicalWidth, physicalHeight).Kind;
            if (kind == "none") return ("none", null);
        }
        if (kind is "line" or "polyline" or "smooth")
        {
            if (pts.Count < 2) return (kind, null);
            var fitted = Fit(pts, renderWidth, renderHeight, kind);
            if (fitted.Count < 2) return (kind, null);
            double l = Math.Max(0, fitted.Min(q => q.X) - .002), r = Math.Min(1, fitted.Max(q => q.X) + .002);
            double t = Math.Max(0, fitted.Min(q => q.Y) - .002), b = Math.Min(1, fitted.Max(q => q.Y) + .002);
            double w = Math.Max(.006, r - l), h = Math.Max(.006, b - t);
            var points = fitted.Select(q => new ObjectPoint(Math.Max(0.0, Math.Min(1.0, (q.X - l) / w)), Math.Max(0.0, Math.Min(1.0, (q.Y - t) / h)))).ToArray();
            return (kind, (o with { X = (l + r) / 2, Y = (t + b) / 2, W = w, H = h, Kind = "ink", Brush = "pen", Points = points }).Clamped());
        }
        var shape = o with
        {
            Kind = "shape", Shape = kind == "square" ? "rect" : kind, Fill = "",
            Stroke = string.IsNullOrEmpty(o.Stroke) ? "#000000" : o.Stroke, StrokeStyle = "solid", Points = null,
        };
        if (kind == "square")
        {
            double side = Math.Min(o.W * physicalWidth, o.H * physicalHeight);
            shape = shape with { W = side / physicalWidth, H = side / physicalHeight };
        }
        return (kind, shape.Clamped());
    }
}
