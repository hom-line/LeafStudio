using System.Text.Json.Nodes;

namespace DuplexScanPDF.Collection;

/// <summary>S4.3a: how a brush stroke is drawn (S4_3A_EDIT_SPEC 3.1). <see cref="Kind"/>: pen | pencil | highlighter |
/// mosaic; <see cref="Mode"/>: free | straight; <see cref="Width"/> points on a page whose short side is 650 points;
/// <see cref="Pressure"/>: the pressure of a free pen or pencil stroke is kept (simulated from the mouse speed, or the
/// stylus's); <see cref="Smoothing"/>: <see cref="InkOps.SmoothOff"/>, <see cref="InkOps.SmoothNormal"/> or
/// <see cref="InkOps.SmoothStrong"/>.</summary>
public sealed record BrushSettings(string Kind = "pen", string Mode = "free", string Color = "#000000", double Width = 3.0,
    int Opacity = 100, int MosaicStrength = 3, bool Pressure = true, double Smoothing = InkOps.SmoothNormal)
{
    /// <summary>The Tk version's defaults of each brush (BRUSH_DEFAULTS).</summary>
    public static BrushSettings Default(string kind) => kind switch
    {
        "pen" => new BrushSettings("pen", Color: "#000000", Width: 3.0, Opacity: 100),
        "pencil" => new BrushSettings("pencil", Color: "#454545", Width: 2.2, Opacity: 82),
        "highlighter" => new BrushSettings("highlighter", Color: "#fff000", Width: 15.0, Opacity: 40),
        "mosaic" => new BrushSettings("mosaic", Color: "#000000", Width: 10.0, Opacity: 100, MosaicStrength: 3),
        _ => throw new CollectionException("BAD_ARGUMENT", "brush"),
    };
}

/// <summary>S4.3a: brush strokes, the Tk version's stroke_path_modes.brush_path_points, smart_edit.smooth_stroke,
/// smart_ink.mouse_pressure, AnnotationEditorMixin._annot_brush_save and export_plan._ink_ops.
/// app/Collection.Tests E3, E4 compare them with tools/s43_reference.py.</summary>
public static class InkOps
{
    /// <summary>smooth_stroke strengths of the Tk version's 關閉 / 一般 / 強.</summary>
    public const double SmoothOff = 0.0, SmoothNormal = 0.68, SmoothStrong = 0.95;

    /// <summary>The render size _annot_brush_save smooths with when no page picture is shown.</summary>
    public const double DefaultRenderWidth = 850, DefaultRenderHeight = 1100;

    /// <summary>brush_path_points: every point of a free stroke; the first and last of a straight one.</summary>
    public static IReadOnlyList<(double X, double Y)> PathPoints(IReadOnlyList<(double X, double Y)> points, string mode)
    {
        if (mode is not ("free" or "straight")) throw new CollectionException("BAD_ARGUMENT", "mode");
        if (points.Count == 0) return [];
        if (mode == "free") return points.ToArray();
        return points.Count > 1 ? [points[0], points[^1]] : [points[0]];
    }

    private static double Distance((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>smart_edit._deduplicate.</summary>
    private static List<(double X, double Y)> Deduplicate(IReadOnlyList<(double X, double Y)> points, double minimum)
    {
        if (points.Count == 0) return [];
        var dst = new List<(double X, double Y)> { points[0] };
        for (int i = 1; i < points.Count - 1; i++)
            if (Distance(points[i], dst[^1]) >= minimum) dst.Add(points[i]);
        if (points.Count > 1 && Distance(dst[^1], points[^1]) > .001) dst.Add(points[^1]);
        return dst;
    }

    /// <summary>smooth_stroke: points (page fractions) of a page of <paramref name="pageWidth"/> x
    /// <paramref name="pageHeight"/> pixels; points closer than 1.2 pixels are merged, turns sharper than about 65°
    /// and both ends are kept, other points move towards their neighbours by 0.25 x <paramref name="strength"/>.</summary>
    public static IReadOnlyList<(double X, double Y)> Smooth(IReadOnlyList<(double X, double Y)> points, double pageWidth, double pageHeight, double strength = SmoothNormal)
    {
        if (points.Count == 0) return [];
        double pw = pageWidth, ph = pageHeight;
        strength = Math.Max(0.0, Math.Min(1.0, strength));
        var ps = Deduplicate(points.Select(p => (p.X * pw, p.Y * ph)).ToList(), 1.2);
        if (ps.Count < 3) return ps.Select(p => (p.X / pw, p.Y / ph)).ToArray();
        var dst = new List<(double X, double Y)> { ps[0] };
        for (int i = 1; i < ps.Count - 1; i++)
        {
            var (prev, cur, nxt) = (ps[i - 1], ps[i], ps[i + 1]);
            double ux = cur.X - prev.X, uy = cur.Y - prev.Y, vx = nxt.X - cur.X, vy = nxt.Y - cur.Y;
            double dot = ux * vx + uy * vy;
            double product = Math.Max(1e-9, Hypot(ux, uy) * Hypot(vx, vy));
            if (dot / product < .42)
            {
                dst.Add(cur);
            }
            else
            {
                double alpha = .25 * strength;
                dst.Add((alpha * prev.X + (1 - 2 * alpha) * cur.X + alpha * nxt.X,
                         alpha * prev.Y + (1 - 2 * alpha) * cur.Y + alpha * nxt.Y));
            }
        }
        dst.Add(ps[^1]);
        return dst.Select(p => (p.X / pw, p.Y / ph)).ToArray();
    }

    /// <summary>math.hypot (exact to the last bit for the values a stroke has, as Python's).</summary>
    private static double Hypot(double x, double y) => double.Hypot(x, y);

    /// <summary>mouse_pressure: a pressure 0.48..1.12 from how fast the pointer moved between two screen positions
    /// (pixels), rounded to three decimals.</summary>
    public static double MousePressure((double X, double Y) previous, (double X, double Y) current, double elapsedMs, double previousPressure = 0.80)
    {
        if (elapsedMs <= 0) return Math.Max(.48, Math.Min(1.12, previousPressure));
        double speed = Hypot(current.X - previous.X, current.Y - previous.Y) * 1000.0 / Math.Max(2.0, elapsedMs);
        double ideal = Math.Max(.48, Math.Min(1.12, 1.12 - speed / 2400.0));
        return PyRound(Math.Max(.48, Math.Min(1.12, .48 * previousPressure + .52 * ideal)), 3);
    }

    /// <summary>A stylus pressure (0..1) on the same 0.48..1.12 scale (S4_3A_EDIT_SPEC 9; the Tk version had none).</summary>
    public static double StylusPressure(double pressure) => .48 + Math.Clamp(double.IsFinite(pressure) ? pressure : 0.5, 0, 1) * (1.12 - .48);

    /// <summary>Python's round(x, n): to the nearest, halves to even, on the decimal value.</summary>
    internal static double PyRound(double x, int digits)
    {
        // Python rounds the exact binary value of x (round(2.675, 2) == 2.67): x = m * 2^e exactly, so
        // x * 10^digits = m * 10^digits / 2^-e is split into a whole part and a remainder in integers.
        if (!double.IsFinite(x) || x == 0) return x;
        long bits = BitConverter.DoubleToInt64Bits(x);
        bool negative = bits < 0;
        int exponent = (int)((bits >> 52) & 0x7FF);
        long mantissa = bits & 0xFFFFFFFFFFFFFL;
        if (exponent == 0) exponent++; else mantissa |= 1L << 52;
        exponent -= 1075;
        var scaled = new System.Numerics.BigInteger(mantissa) * System.Numerics.BigInteger.Pow(10, digits);
        System.Numerics.BigInteger whole;
        if (exponent >= 0)
        {
            whole = scaled << exponent;
        }
        else
        {
            var divisor = System.Numerics.BigInteger.One << -exponent;
            whole = System.Numerics.BigInteger.DivRem(scaled, divisor, out var rest);
            int half = (rest * 2).CompareTo(divisor);
            if (half > 0 || (half == 0 && !whole.IsEven)) whole += 1;
        }
        double result = (double)whole / Math.Pow(10, digits);
        return negative ? -result : result;
    }

    /// <summary>_annot_brush_save: the object a finished stroke becomes, or null for no points. <paramref name="samples"/>
    /// are the pointer positions as page fractions (as displayed) with, when known, the pressure and the milliseconds
    /// since the stroke began. A straight stroke keeps its two ends; a free pen, pencil or highlighter stroke of four
    /// points or more is smoothed on a page of <paramref name="renderWidth"/> x <paramref name="renderHeight"/>
    /// pixels (the picture shown; 850 x 1100 when none); the box is the points' bounds plus a margin (at least
    /// 0.008 of the page each way); points are stored as fractions of the box, with pressure and time for a free pen
    /// or pencil stroke when <see cref="BrushSettings.Pressure"/> is on and the samples have them.</summary>
    public static PageObject? Stroke(string id, string pageUid, BrushSettings brush, IReadOnlyList<ObjectPoint> samples,
        double renderWidth = DefaultRenderWidth, double renderHeight = DefaultRenderHeight)
    {
        if (!PageObject.Brushes.Contains(brush.Kind)) throw new CollectionException("BAD_ARGUMENT", "brush");
        if (samples.Count == 0) return null;
        if (samples.Count > PageObject.MaxStrokePoints) throw new CollectionException("BAD_ARGUMENT", "points");
        var pts = PathPoints(samples.Select(s => (s.X, s.Y)).ToList(), brush.Mode)
            .Select(p => (X: Math.Max(0, Math.Min(1, p.X)), Y: Math.Max(0, Math.Min(1, p.Y)))).ToList();
        if (pts.Count == 0) return null;
        bool usePressure = brush.Mode == "free" && brush.Pressure && brush.Kind is "pen" or "pencil"
            && samples.All(s => s.Pressure is not null);
        if (brush.Mode == "free" && brush.Kind != "mosaic" && pts.Count >= 4)
            pts = Smooth(pts, renderWidth, renderHeight, brush.Smoothing).ToList();
        double pad = Math.Max(.006, brush.Width * (brush.Kind == "mosaic" ? .0009 : .0022));
        double left = Math.Max(0, pts.Min(p => p.X) - pad), right = Math.Min(1, pts.Max(p => p.X) + pad);
        double top = Math.Max(0, pts.Min(p => p.Y) - pad), bottom = Math.Min(1, pts.Max(p => p.Y) + pad);
        double w = Math.Max(.008, right - left), h = Math.Max(.008, bottom - top);
        var local = new ObjectPoint[pts.Count];
        for (int i = 0; i < pts.Count; i++)
        {
            var (x, y) = pts[i];
            if (usePressure)
            {
                // smoothing may merge points, so a point takes the sample at the same share of the stroke
                var s = samples[(int)Math.Round(i * (samples.Count - 1) / (double)Math.Max(1, pts.Count - 1), MidpointRounding.ToEven)];
                local[i] = new ObjectPoint((x - left) / w, (y - top) / h, s.Pressure, s.Time ?? 0);
            }
            else
            {
                local[i] = new ObjectPoint((x - left) / w, (y - top) / h);
            }
        }
        return new PageObject(id, pageUid, brush.Kind == "mosaic" ? "mosaic" : "ink", Brush: brush.Kind, Stroke: brush.Color,
            StrokeWidth: brush.Width, Opacity: brush.Opacity, MosaicStrength: brush.MosaicStrength,
            X: (left + right) / 2, Y: (top + bottom) / 2, W: w, H: h, Points: local);
    }

    /// <summary>_ink_ops: a pen, pencil or highlighter stroke as the engine's path operations on a page of
    /// <paramref name="pageWidth"/> x <paramref name="pageHeight"/> points (as displayed); null for anything else.
    /// One point: a filled circle. A pen or pencil stroke with pressure: one line per segment whose width follows the
    /// pressure (0.45..1.25). Otherwise one open line with round caps and joins. The object's angle is not used;
    /// a pencil is 0.82 times as opaque.</summary>
    public static JsonArray? For(PageObject a, double pageWidth, double pageHeight)
    {
        if (a.Brush is not ("pen" or "pencil" or "highlighter") || a.Points is not { Count: > 0 } points) return null;
        double W = pageWidth, H = pageHeight;
        double cx = a.X * W, cy = a.Y * H, w = a.W * W, h = a.H * H;
        var pts = points.Select(p => new ObjectPoint(cx - w / 2 + p.X * w, cy - h / 2 + p.Y * h)).ToArray();
        double[] c = ShapeOps.ParseRgb(a.Stroke) ?? [0.0, 0.0, 0.0];
        double opacity = a.Opacity / 100.0 * (a.Brush == "pencil" ? .82 : 1.0);
        double width = Math.Max(.25, a.StrokeWidth * Math.Min(W, H) / 650);
        if (pts.Length == 1) return [Circle(pts[0], Math.Max(.25, width / 2), c, opacity)];
        if (points.Any(p => p.Pressure is not null) && a.Brush is "pen" or "pencil")
        {
            var values = points.Select(p => p.Pressure is { } v ? Math.Max(.45, Math.Min(1.25, v)) : 1.0).ToArray();
            var ops = new JsonArray();
            for (int i = 0; i < pts.Length - 1; i++)
                ops.Add(ShapeOps.MakeLine(pts[i], pts[i + 1], c, Math.Max(.25, width * (values[i] + values[i + 1]) / 2), null, opacity));
            return ops;
        }
        return [ShapeOps.MakePoly(pts, closed: false, stroke: c, fill: null, width: width, strokeOpacity: opacity, cap: 1, join: 1)];
    }

    /// <summary>export_plan._circle: a filled circle of four Bézier curves.</summary>
    internal static JsonObject Circle(ObjectPoint centre, double radius, double[] fill, double opacity)
    {
        double k = .5522847498 * radius, cx = centre.X, cy = centre.Y;
        return new JsonObject
        {
            ["Kind"] = "path",
            ["Points"] = new JsonArray
            {
                new JsonArray { cx + radius, cy },
                new JsonArray { cx + radius, cy + k, cx + k, cy + radius, cx, cy + radius },
                new JsonArray { cx - k, cy + radius, cx - radius, cy + k, cx - radius, cy },
                new JsonArray { cx - radius, cy - k, cx - k, cy - radius, cx, cy - radius },
                new JsonArray { cx + k, cy - radius, cx + radius, cy - k, cx + radius, cy },
            },
            ["Closed"] = true,
            ["Fill"] = new JsonArray { fill[0], fill[1], fill[2], opacity },
        };
    }
}
