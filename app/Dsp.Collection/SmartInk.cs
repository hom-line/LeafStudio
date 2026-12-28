namespace DuplexScanPDF.Collection;

// S4.14a (S4_14_SMART_INK_SPEC 2.1, D182 A): the smart "draw and hold" of the Tk version's smart_ink.py and
// annotation_editor.py (_annot_smart_arm / _annot_smart_hold / _annot_adjust_held_line / _annot_smart_commit).
// Contract by Claude; bodies by the implementing branch. T119 compares every public answer here with
// tools/s414a_reference.py (Tk's own functions), to 1e-9 for numbers and exactly for words.

/// <summary>smart_ink.HoldCandidate. <paramref name="Shape"/>: line | ellipse | rect | triangle | diamond.
/// <paramref name="Points"/>: a line's two ends (page fractions), else empty. <paramref name="Bounds"/>: left, top,
/// right, bottom (page fractions). <paramref name="Score"/>: Tk's confidence (0..1).</summary>
public sealed record HoldCandidate(string Shape, IReadOnlyList<(double X, double Y)> Points,
    (double Left, double Top, double Right, double Bottom) Bounds, double Score);

/// <summary>smart_ink.AdjustedLine. <paramref name="Axis"/>: null, "horizontal", "vertical", "reference" or
/// "reference_endpoint". <paramref name="AngleDeg"/>: round(deg, 1) as Python rounds (half to even).</summary>
public sealed record AdjustedLine((double X, double Y) End, string? Axis, double AngleDeg);

public static class SmartInk
{
    /// <summary>annotation_editor _smart_hold_delay_ms: the pen must rest this long.</summary>
    public const int HoldDelayMs = 680;
    /// <summary>A pointer move of at least this many screen pixels re-arms the timer and drops a shape preview.</summary>
    public const double MovePixels = 1.25;
    /// <summary>A held line shorter than this (page picture pixels) is kept as the free stroke (_annot_smart_hold release).</summary>
    public const double MinLinePixels = 8;
    /// <summary>A held shape narrower or lower than this (page fraction) is not made (_annot_smart_commit).</summary>
    public const double MinShapeFraction = .007;

    /// <summary>smart_ink.recognize_hold(points, page_size): null when the stroke looks like writing or is too small.
    /// <paramref name="points"/> page fractions; <paramref name="pageWidth"/> x <paramref name="pageHeight"/> the page
    /// picture's pixels (landscape: swapped, as _annot_page_dimensions).</summary>
    public static HoldCandidate? RecognizeHold(IReadOnlyList<(double X, double Y)> points, double pageWidth = 850, double pageHeight = 1100)
    {
        var pts = points.Select(p => (X: p.X * pageWidth, Y: p.Y * pageHeight)).ToList();
        if (pts.Count < 3) return null;
        double left = pts.Min(p => p.X), right = pts.Max(p => p.X), top = pts.Min(p => p.Y), bottom = pts.Max(p => p.Y);
        double width = right - left, height = bottom - top, diag = double.Hypot(width, height);
        if (diag < 22) return null;
        var start = pts[0];
        var end = pts[^1];
        double chord = PyMath.Dist(start, end);
        double total = PyMath.Sum(pts.Zip(pts.Skip(1), (a, b) => PyMath.Dist(a, b)));
        if (total < 24) return null;
        var bounds = (left / pageWidth, top / pageHeight, right / pageWidth, bottom / pageHeight);
        if (chord > 22 && total / chord < 1.16)
        {
            double residual = pts.Max(p => Math.Abs((end.X - start.X) * (p.Y - start.Y) - (end.Y - start.Y) * (p.X - start.X)) / chord);
            if (residual < Math.Max(3.8, diag * .048))
                return new HoldCandidate("line", [(start.X / pageWidth, start.Y / pageHeight), (end.X / pageWidth, end.Y / pageHeight)], bounds, .93);
        }
        if (width < 22 || height < 22 || chord > diag * .19 || total < diag * 1.85 || pts.Count < 12) return null;
        double cx = (left + right) / 2, cy = (top + bottom) / 2, rx = width / 2, ry = height / 2;
        double ellipseError = PyMath.Sum(pts.Select(p => Math.Abs(double.Hypot((p.X - cx) / rx, (p.Y - cy) / ry) - 1))) / pts.Count;
        double rectangleError = PyMath.Sum(pts.Select(p => Math.Min(Math.Min(Math.Abs(p.X - left), Math.Abs(p.X - right)),
            Math.Min(Math.Abs(p.Y - top), Math.Abs(p.Y - bottom))))) / pts.Count / Math.Min(width, height);
        string? shape = null;
        double score = 0;
        if (ellipseError < .115 && (rectangleError > .050 || ellipseError < rectangleError * 1.70))
        {
            shape = "ellipse";
            score = Math.Max(0, 1 - ellipseError * 2.0);
        }
        else if (rectangleError < .075 && ellipseError > .075)
        {
            shape = "rect";
            score = Math.Max(0, 1 - rectangleError * 2.0);
        }
        if (shape is null) return Polygon(pts, left, top, right, bottom, pageWidth, pageHeight);
        return new HoldCandidate(shape, [], bounds, score);
    }

    private static double SegmentDistance((double X, double Y) p, (double X, double Y) a, (double X, double Y) b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, length2 = dx * dx + dy * dy;
        if (length2 < 1e-10) return PyMath.Dist(p, a);
        double t = Math.Max(0.0, Math.Min(1.0, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / length2));
        return double.Hypot(p.X - a.X - t * dx, p.Y - a.Y - t * dy);
    }

    /// <summary>smart_ink._polygon_candidate.</summary>
    private static HoldCandidate? Polygon(List<(double X, double Y)> pts, double left, double top, double right, double bottom, double pw, double ph)
    {
        double w = right - left, h = bottom - top, diag = double.Hypot(w, h);
        if (Math.Min(w, h) < 24 || diag < 42 || pts.Count < 12) return null;
        double chord = PyMath.Dist(pts[0], pts[^1]);
        double total = PyMath.Sum(pts.Zip(pts.Skip(1), (a, b) => PyMath.Dist(a, b)));
        if (chord > diag * .24 || total < diag * 1.9) return null;
        var shapes = new (string Name, (double X, double Y)[] V)[]
        {
            ("triangle", [(left, bottom), ((left + right) / 2, top), (right, bottom)]),
            ("diamond", [((left + right) / 2, top), (right, (top + bottom) / 2), ((left + right) / 2, bottom), (left, (top + bottom) / 2)]),
        };
        var results = new List<(double Loss, string Name)>();
        foreach (var (name, v) in shapes)
        {
            var segments = v.Select((a, i) => (A: a, B: v[(i + 1) % v.Length])).ToArray();
            double edge = PyMath.Sum(pts.Select(pt => segments.Min(s => SegmentDistance(pt, s.A, s.B)))) / pts.Count / diag;
            double corner = PyMath.Sum(v.Select(vx => pts.Min(pt => PyMath.Dist(pt, vx)))) / v.Length / diag;
            if (edge < .043 && corner < .115) results.Add((edge + corner * .24, name));
        }
        if (results.Count == 0) return null;
        var best = results.OrderBy(r => r.Loss).ThenBy(r => r.Name, StringComparer.Ordinal).First();
        return new HoldCandidate(best.Name, [], (left / pw, top / ph, right / pw, bottom / ph), Math.Max(.5, 1 - best.Loss * 4));
    }

    /// <summary>smart_ink.preview_geometry(shape, bounds): the outline points of a triangle, diamond, arrow or line
    /// (page fractions); empty for any other shape (it is drawn as its box).</summary>
    public static IReadOnlyList<(double X, double Y)> PreviewGeometry(string shape, (double Left, double Top, double Right, double Bottom) bounds)
    {
        var (left, top, right, bottom) = bounds;
        double cx = (left + right) / 2, cy = (top + bottom) / 2;
        return shape switch
        {
            "triangle" => [(left, bottom), (cx, top), (right, bottom), (left, bottom)],
            "diamond" => [(cx, top), (right, cy), (cx, bottom), (left, cy), (cx, top)],
            "arrow" => [(left, cy), (right, cy), (right - (right - left) * .24, top), (right, cy), (right - (right - left) * .24, bottom)],
            "line" => [(left, top), (right, bottom)],
            _ => [],
        };
    }

    private static double Clamp01(double v) => Math.Max(0.0, Math.Min(1.0, v));

    /// <summary>smart_ink.adjust_held_line with Tk's defaults (axis engage 6 / release 11 degrees, reference engage 7 /
    /// release 12 degrees, endpoint engage 13 / release 22 pixels). <paramref name="referenceEnd"/>: the first
    /// calibrated end (hold_reference_line[1]); the reference snap is on when it is given and
    /// <paramref name="referenceSnap"/> is true.</summary>
    public static AdjustedLine AdjustHeldLine((double X, double Y) start, (double X, double Y) cursor, double pageWidth, double pageHeight,
        bool snap = true, string? previousAxis = null, bool shift = false, (double X, double Y)? referenceEnd = null, bool referenceSnap = true)
    {
        const double engage = 6.0, release = 11.0, refEngage = 7.0, refRelease = 12.0, epEngage = 13.0, epRelease = 22.0;
        double w = Math.Max(1.0, pageWidth), h = Math.Max(1.0, pageHeight);
        double sx = Clamp01(start.X), sy = Clamp01(start.Y), ex = Clamp01(cursor.X), ey = Clamp01(cursor.Y);
        double dx = (ex - sx) * w, dy = (ey - sy) * h;
        double distance = double.Hypot(dx, dy);
        double degrees = distance > 0 ? Math.Atan2(dy, dx) * PyMath.RadToDeg : 0.0;
        string? axis = null;
        if (distance >= 14 && (snap || shift))
        {
            double dh = Math.Atan2(Math.Abs(dy), Math.Abs(dx)) * PyMath.RadToDeg;
            double dv = 90.0 - dh;
            if (shift) axis = dh <= dv ? "horizontal" : "vertical";
            else if (previousAxis == "horizontal" && dh <= release) axis = "horizontal";
            else if (previousAxis == "vertical" && dv <= release) axis = "vertical";
            else if (dh <= engage) axis = "horizontal";
            else if (dv <= engage) axis = "vertical";
        }
        if (axis == "horizontal") { ey = sy; degrees = dx >= 0 ? 0.0 : 180.0; }
        else if (axis == "vertical") { ex = sx; degrees = dy >= 0 ? 90.0 : -90.0; }

        if (referenceSnap && referenceEnd is { } re && !shift)
        {
            double rx = Clamp01(re.X), ry = Clamp01(re.Y);
            double rdx = (rx - sx) * w, rdy = (ry - sy) * h;
            double rlength = double.Hypot(rdx, rdy);
            if (rlength >= 14 && distance >= 9)
            {
                double rawX = Clamp01(cursor.X), rawY = Clamp01(cursor.Y);
                double endpointError = double.Hypot((rawX - rx) * w, (rawY - ry) * h);
                double epLimit = previousAxis == "reference_endpoint" ? epRelease : epEngage;
                double refDegrees = PyMath.Round(Math.Atan2(rdy, rdx) * PyMath.RadToDeg, 1);
                if (endpointError <= epLimit) return new AdjustedLine((rx, ry), "reference_endpoint", refDegrees);
                double dot = dx * rdx + dy * rdy;
                double cosDelta = Math.Max(-1.0, Math.Min(1.0, dot / (distance * rlength)));
                double angularError = Math.Acos(cosDelta) * PyMath.RadToDeg;
                double angularLimit = previousAxis is "reference" or "reference_endpoint" ? refRelease : refEngage;
                if (dot > 0 && angularError <= angularLimit)
                {
                    double projection = dot / rlength, u = rdx / rlength, v = rdy / rlength;
                    return new AdjustedLine((Clamp01(sx + u * projection / w), Clamp01(sy + v * projection / h)), "reference", refDegrees);
                }
            }
        }
        return new AdjustedLine((ex, ey), axis, PyMath.Round(degrees, 1));
    }

    /// <summary>_annot_smart_commit for a shape (not a line): a shape object on the page with the candidate's box and
    /// the brush's colour, width and opacity (other fields: PageObject defaults, as Annotation.new); null when the box
    /// is narrower or lower than <see cref="MinShapeFraction"/> or the candidate is a line.</summary>
    public static PageObject? ShapeOf(HoldCandidate candidate, string id, string pageUid, BrushSettings brush)
    {
        if (candidate.Shape == "line") return null;
        var (left, top, right, bottom) = candidate.Bounds;
        if (right - left < MinShapeFraction || bottom - top < MinShapeFraction) return null;
        return new PageObject(id, pageUid, "shape", Shape: candidate.Shape, X: (left + right) / 2, Y: (top + bottom) / 2,
            W: right - left, H: bottom - top, Stroke: brush.Color, StrokeWidth: brush.Width, Opacity: brush.Opacity);
    }
}

/// <summary>One brush stroke's "draw and hold" state (the Tk gesture dict's hold_* entries), driven by the canvas:
/// pure logic (no Avalonia, no timer), so the shell tests drive it directly. The canvas calls <see cref="Moved"/> on
/// every pointer move with the stroke's free points so far, <see cref="Due"/> on its timer, and
/// <see cref="Release"/> on pointer up.
/// <para>Rules (annotation_editor): only for free mode, a brush other than mosaic, and when the option is on. Each
/// move of at least <see cref="SmartInk.MovePixels"/> (screen pixels, measured as StrokeRecorder measures) re-arms
/// the <see cref="SmartInk.HoldDelayMs"/> timer and drops a shape candidate. When the timer is due,
/// <see cref="SmartInk.RecognizeHold"/> runs on the points; a line candidate starts "adjusting": the reference line
/// is (start, AdjustHeldLine(start, candidate end, snap).End) and from then on every move adjusts the end with
/// AdjustHeldLine (previous axis, shift, the reference end and the reference option) and never returns to free
/// drawing.</para></summary>
public sealed class HoldGesture
{
    private readonly double _w, _h;
    private readonly bool _enabled, _axisSnap, _referenceSnap;
    private double? _dueAt;
    private HoldCandidate? _candidate;
    private (double X, double Y) _start;
    private ((double X, double Y) Start, (double X, double Y) End)? _reference;
    private string? _axis;
    private double _angle;

    /// <param name="pageWidth">the page picture's pixels (as _annot_page_dimensions)</param>
    /// <param name="enabled">smart hold on, free mode and not mosaic</param>
    public HoldGesture(double pageWidth, double pageHeight, bool enabled, bool axisSnap, bool referenceSnap)
    {
        _w = pageWidth > 0 && double.IsFinite(pageWidth) ? pageWidth : 850;
        _h = pageHeight > 0 && double.IsFinite(pageHeight) ? pageHeight : 1100;
        _enabled = enabled;
        _axisSnap = axisSnap;
        _referenceSnap = referenceSnap;
    }

    /// <summary>The time (ms, the caller's clock) at which <see cref="Due"/> should run, or null when not armed.</summary>
    public double? DueAt => _dueAt;

    /// <summary>The current candidate (a line while adjusting carries the adjusted end), or null.</summary>
    public HoldCandidate? Candidate => _candidate;

    /// <summary>True once a line candidate has appeared: moves adjust its end.</summary>
    public bool Adjusting { get; private set; }

    /// <summary>The fixed dashed reference line while adjusting, else null.</summary>
    public ((double X, double Y) Start, (double X, double Y) End)? ReferenceLine => Adjusting ? _reference : null;

    /// <summary>The snap shown while adjusting (AdjustedLine.Axis and AngleDeg), for the hint.</summary>
    public string? Axis => _axis;
    public double AngleDeg => _angle;

    /// <summary>The pointer moved at <paramref name="timeMs"/>. <paramref name="points"/>: the stroke's free points so far
    /// (page fractions; the last one is the pointer when it moved far enough); <paramref name="movedFar"/>: the move
    /// was at least <see cref="SmartInk.MovePixels"/> from the last point. While adjusting, <paramref name="cursor"/> sets
    /// the end. True when the preview changed (redraw).</summary>
    public bool Moved(IReadOnlyList<(double X, double Y)> points, (double X, double Y) cursor, bool movedFar, bool shift, double timeMs)
    {
        if (!_enabled) return false;
        if (Adjusting)
        {
            Adjust(cursor, shift);
            return true;
        }
        if (!movedFar) return false;
        bool changed = _candidate is not null;
        _candidate = null;
        _dueAt = timeMs + SmartInk.HoldDelayMs;
        return changed;
    }

    private void Adjust((double X, double Y) cursor, bool shift)
    {
        if (_candidate is not { Shape: "line" } c) return;
        var r = SmartInk.AdjustHeldLine(_start, cursor, _w, _h, _axisSnap, _axis, shift, _reference?.End, _referenceSnap);
        _axis = r.Axis;
        _angle = r.AngleDeg;
        var (p0, p1) = (_start, r.End);
        _candidate = new HoldCandidate("line", [p0, p1], (Math.Min(p0.X, p1.X), Math.Min(p0.Y, p1.Y), Math.Max(p0.X, p1.X), Math.Max(p0.Y, p1.Y)), c.Score);
    }

    /// <summary>The timer fired at <paramref name="timeMs"/>: when armed and due, recognise. True when a candidate appeared.</summary>
    public bool Due(IReadOnlyList<(double X, double Y)> points, double timeMs)
    {
        if (!_enabled || Adjusting || _dueAt is not { } due || timeMs + 0.5 < due || points.Count == 0) return false;
        _dueAt = null;
        var candidate = SmartInk.RecognizeHold(points, _w, _h);
        if (candidate is null) return false;
        _candidate = candidate;
        if (candidate.Shape == "line")
        {
            Adjusting = true;
            _axis = null;
            _start = points[0];
            var first = SmartInk.AdjustHeldLine(points[0], candidate.Points[^1], _w, _h, _axisSnap);
            _reference = (points[0], first.End);
            Adjust(candidate.Points[^1], false);
        }
        return true;
    }

    /// <summary>Pointer up at <paramref name="cursor"/>: what the stroke becomes. "free": save the drawn stroke as usual
    /// (no candidate, or a held line shorter than <see cref="SmartInk.MinLinePixels"/>); "line": a straight stroke
    /// through <see cref="Candidate"/>'s two points (no grouping); "shape": <see cref="SmartInk.ShapeOf"/>.</summary>
    public string Release((double X, double Y) cursor, bool shift)
    {
        _dueAt = null;
        if (_candidate is null) return "free";
        if (Adjusting && _candidate.Shape == "line")
        {
            Adjust(cursor, shift);
            var p0 = _candidate!.Points[0];
            var p1 = _candidate.Points[1];
            if (double.Hypot((p1.X - p0.X) * _w, (p1.Y - p0.Y) * _h) < SmartInk.MinLinePixels) return "free";
            return "line";
        }
        return "shape";
    }

    /// <summary>Esc (Tk "Esc 取消此筆"): drop the candidate and the timer; the canvas also drops the stroke, as its Esc does.</summary>
    public void Cancel()
    {
        _dueAt = null;
        _candidate = null;
        Adjusting = false;
    }
}
