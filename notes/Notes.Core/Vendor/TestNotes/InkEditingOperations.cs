using System.Collections.Generic;

namespace TestNotes.DocumentCore;

/// <summary>
/// Pure, deterministic editing helpers for the original test_notes format.
/// No dependency on Samsung, WPF, device input, or runtime services.
/// </summary>
public static class InkEditingOperations
{
    private const int MaxInputPoints = 100000;
    private const int MaxEraserPoints = 500;
    private const int MaxResampledPoints = 30000;

    public static int Group(IList<InkElement> pageInk, IEnumerable<Guid> selectedIds)
    {
        ArgumentNullException.ThrowIfNull(pageInk);
        ArgumentNullException.ThrowIfNull(selectedIds);
        var ids = selectedIds.ToHashSet();
        var selected = pageInk.Where(x => ids.Contains(x.Id)).ToArray();
        if (selected.Length < 2) return 0;
        // If multiple existing groups are being regrouped, include all members.
        var existing = selected.Where(x => x.GroupId.HasValue).Select(x => x.GroupId!.Value).ToHashSet();
        selected = pageInk.Where(x => ids.Contains(x.Id) || (x.GroupId.HasValue && existing.Contains(x.GroupId.Value))).ToArray();
        Guid newGroup = Guid.NewGuid();
        foreach (var ink in selected) ink.GroupId = newGroup;
        return selected.Length;
    }

    public static int Ungroup(IList<InkElement> pageInk, IEnumerable<Guid> selectedIds)
    {
        ArgumentNullException.ThrowIfNull(pageInk);
        ArgumentNullException.ThrowIfNull(selectedIds);
        var selected = selectedIds.ToHashSet();
        var groups = pageInk.Where(x => selected.Contains(x.Id) && x.GroupId.HasValue)
            .Select(x => x.GroupId!.Value).ToHashSet();
        int count = 0;
        foreach (var ink in pageInk)
            if (ink.GroupId is Guid group && groups.Contains(group))
            { ink.GroupId = null; count++; }
        return count;
    }

    /// <summary>Expand a rectangular ink selection to the complete logical groups.</summary>
    public static HashSet<Guid> ExpandSelection(IReadOnlyList<InkElement> pageInk, IEnumerable<Guid> selectedIds)
    {
        ArgumentNullException.ThrowIfNull(pageInk);
        var ids = selectedIds.ToHashSet();
        var groups = pageInk.Where(x => ids.Contains(x.Id) && x.GroupId.HasValue)
            .Select(x => x.GroupId!.Value).ToHashSet();
        foreach (var ink in pageInk)
            if (ink.GroupId is Guid group && groups.Contains(group)) ids.Add(ink.Id);
        return ids;
    }

    /// <summary>
    /// Splits a freehand stroke around a polyline eraser path. Returns unchanged
    /// source if no sampled stroke segment is touched. On a cut, first surviving
    /// fragment keeps the source ID; extra fragments receive independent IDs.
    /// Fitted geometric metadata is cleared only when actually cut.
    /// </summary>
    public static IReadOnlyList<InkElement> EraseAlongPath(InkElement source,
        IReadOnlyList<InkSample> path, double eraserDiameter)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(path);
        if (!double.IsFinite(eraserDiameter) || eraserDiameter < 1 || eraserDiameter > 100)
            throw new ArgumentOutOfRangeException(nameof(eraserDiameter));
        if (path.Count == 0 || path.Count > MaxEraserPoints) throw new ArgumentOutOfRangeException(nameof(path));
        if (source.Samples is null || source.Samples.Count == 0 || source.Samples.Count > MaxInputPoints)
            throw new InvalidDataException("Invalid source stroke.");
        foreach (var p in path.Concat(source.Samples))
            if (p is null || !double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Pressure))
                throw new InvalidDataException("Non-finite path point.");

        // Fast reject: do not resample thousands of unrelated strokes on each erase.
        double radius = eraserDiameter / 2 + source.Thickness / 2;
        double minX = path.Min(p => p.X) - radius, maxX = path.Max(p => p.X) + radius;
        double minY = path.Min(p => p.Y) - radius, maxY = path.Max(p => p.Y) + radius;
        if (source.Samples.All(p => p.X < minX) || source.Samples.All(p => p.X > maxX) ||
            source.Samples.All(p => p.Y < minY) || source.Samples.All(p => p.Y > maxY))
            return new[] { source };
        // Keep cost bounded: input stroke capped at 30k interpolated samples.
        double step = Math.Max(1, radius * 0.4);
        var sampled = new List<InkSample> { Copy(source.Samples[0]) };
        for (int i = 1; i < source.Samples.Count; i++)
        {
            var a = source.Samples[i-1]; var b = source.Samples[i];
            double length = Math.Sqrt(Math.Pow(b.X-a.X, 2) + Math.Pow(b.Y-a.Y, 2));
            int parts = Math.Max(1, (int)Math.Ceiling(length / step));
            if (sampled.Count + parts > MaxResampledPoints)
                throw new InvalidDataException("Stroke resampling limit exceeded; source preserved.");
            for (int j = 1; j <= parts; j++)
            {
                double t = (double)j / parts;
                sampled.Add(new InkSample { X = a.X + (b.X-a.X)*t, Y = a.Y+(b.Y-a.Y)*t,
                    Pressure = a.Pressure+(b.Pressure-a.Pressure)*t });
            }
        }

        double rSquared = radius * radius;
        var erased = new bool[sampled.Count];
        bool touched = false;
        for (int i = 0; i < sampled.Count; i++)
        {
            var p = sampled[i];
            for (int j = 0; j < path.Count; j++)
            {
                var a = path[j]; var b = path[Math.Min(j+1,path.Count-1)];
                if (DistanceSquaredToSegment(p, a, b) > rSquared) continue;
                erased[i] = true; touched = true; break;
            }
        }
        if (!touched) return new[] { source };
        var output = new List<InkElement>();
        var current = new List<InkSample>();
        void Flush()
        {
            if (current.Count >= 2)
            {
                var fragment = CloneStrokeStyle(source);
                fragment.Id = output.Count == 0 ? source.Id : Guid.NewGuid();
                fragment.Samples = current.ToList();
                fragment.X = current.Min(x => x.X);
                fragment.Y = current.Min(x => x.Y);
                fragment.Width = current.Max(x => x.X) - fragment.X;
                fragment.Height = current.Max(x => x.Y) - fragment.Y;
                output.Add(fragment);
            }
            current.Clear();
        }
        for (int i=0; i<sampled.Count; i++)
        {
            if (erased[i]) Flush();
            else current.Add(sampled[i]);
        }
        Flush();
        return output;
    }

    public static InkElement MoveLineEndpoint(InkElement source, bool moveStart,
        double x, double y, double pageWidth, double pageHeight, bool snapAxis = true)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.GeometryKind != "line" || source.Samples.Count < 2)
            throw new ArgumentException("Only a fitted line has editable endpoints.", nameof(source));
        if (!double.IsFinite(x) || !double.IsFinite(y)) throw new ArgumentOutOfRangeException(nameof(x));
        if (!double.IsFinite(pageWidth) || !double.IsFinite(pageHeight) || pageWidth <= 0 || pageHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(pageWidth));
        var result = CloneStrokeStyle(source);
        result.Id = source.Id;
        result.GeometryKind = source.GeometryKind;
        result.OriginalSamples = source.OriginalSamples?.Select(Copy).ToList();
        var fixedPoint = moveStart ? source.Samples[^1] : source.Samples[0];
        x = Math.Clamp(x, 0, pageWidth); y = Math.Clamp(y, 0, pageHeight);
        double dx = x-fixedPoint.X; double dy = y-fixedPoint.Y;
        if (dx*dx+dy*dy < 64) throw new ArgumentException("Line must remain at least 8 units long.");
        if (snapAxis)
        {
            double angle = Math.Atan2(Math.Abs(dy),Math.Abs(dx));
            if (angle < Math.PI/24) y = fixedPoint.Y; // within 7.5 degrees
            else if (Math.Abs(angle-Math.PI/2) < Math.PI/24) x = fixedPoint.X;
        }
        var moved = new InkSample { X = x, Y = y,
            Pressure = moveStart ? source.Samples[0].Pressure : source.Samples[^1].Pressure };
        result.Samples = moveStart ? new List<InkSample>{ moved, Copy(fixedPoint) }
            : new List<InkSample>{Copy(fixedPoint), moved};
        result.X = Math.Min(x,fixedPoint.X); result.Y = Math.Min(y,fixedPoint.Y);
        result.Width = Math.Abs(x-fixedPoint.X); result.Height = Math.Abs(y-fixedPoint.Y);
        return result;
    }

    // C2-A: a fitted arrow is stored as [tail, tip, wingA, tip, wingB].
    // Preserve its five-point topology, identity, pressure and the original sketch.
    // Transform the wing offsets in shaft-local coordinates to keep the arrowhead
    // attached when either end of the shaft is moved or the arrow is rotated.
    public static InkElement MoveArrowEndpoint(InkElement source, bool moveTail,
        double x, double y, double pageWidth, double pageHeight,
        bool snapAxis = true, bool snapDiagonal = false)
    {
        ValidateArrow(source, pageWidth, pageHeight);
        CheckFinite(x, y);
        InkSample oldTail = source.Samples[0], oldTip = source.Samples[1];
        double oldLength = Distance(oldTail, oldTip);
        if (oldLength < 18) throw new ArgumentException("Arrow shaft is too short.");
        x = Math.Clamp(x, 0, pageWidth);
        y = Math.Clamp(y, 0, pageHeight);
        InkSample fixedPoint = moveTail ? oldTip : oldTail;
        var adjusted = SnapEndpoint(fixedPoint, x, y, snapAxis, snapDiagonal);
        InkSample newTail = moveTail ? new InkSample { X = adjusted.X, Y = adjusted.Y, Pressure = oldTail.Pressure } : Copy(oldTail);
        InkSample newTip = moveTail ? Copy(oldTip) : new InkSample { X = adjusted.X, Y = adjusted.Y, Pressure = oldTip.Pressure };
        double newLength = Distance(newTail, newTip);
        if (newLength < 18) throw new ArgumentException("Arrow shaft must remain at least 18 units long.");
        double oldUx = (oldTip.X - oldTail.X) / oldLength;
        double oldUy = (oldTip.Y - oldTail.Y) / oldLength;
        double newUx = (newTip.X - newTail.X) / newLength;
        double newUy = (newTip.Y - newTail.Y) / newLength;
        double ratio = newLength / oldLength;

        InkSample Wing(int index)
        {
            InkSample oldWing = source.Samples[index];
            double vx = oldWing.X - oldTip.X, vy = oldWing.Y - oldTip.Y;
            // Axial and perpendicular components, as fractions of shaft length.
            double along = (vx * oldUx + vy * oldUy) * ratio;
            double across = (-vx * oldUy + vy * oldUx) * ratio;
            return new InkSample
            {
                X = newTip.X + along * newUx - across * newUy,
                Y = newTip.Y + along * newUy + across * newUx,
                Pressure = oldWing.Pressure
            };
        }
        return UpdatedArrow(source, newTail, newTip, Wing(2), Wing(4), pageWidth, pageHeight);
    }

    /// <summary>Move one arrowhead wing only (1 = first, 2 = second); leave the other wing unchanged.</summary>
    public static InkElement MoveArrowWing(InkElement source, int wingNumber,
        double x, double y, double pageWidth, double pageHeight)
    {
        ValidateArrow(source, pageWidth, pageHeight);
        if (wingNumber is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(wingNumber));
        CheckFinite(x, y);
        x = Math.Clamp(x, 0, pageWidth);
        y = Math.Clamp(y, 0, pageHeight);
        var tail = source.Samples[0]; var tip = source.Samples[1];
        double shaft = Distance(tail, tip);
        double vx = x - tip.X, vy = y - tip.Y;
        double wingLength = Math.Sqrt(vx * vx + vy * vy);
        double ux = (tip.X - tail.X) / shaft, uy = (tip.Y - tail.Y) / shaft;
        // A wing must be behind the tip, off the shaft and within a useful size.
        double backwards = -(vx * ux + vy * uy);
        double cross = ux * vy - uy * vx;
        if (wingLength < 5 || wingLength > shaft * 0.65 || backwards < shaft * 0.025 ||
            Math.Abs(cross) < shaft * 0.025)
            throw new ArgumentException("Invalid arrow wing geometry.");
        InkSample otherWing = source.Samples[wingNumber == 1 ? 4 : 2];
        double otherCross = ux * (otherWing.Y - tip.Y) - uy * (otherWing.X - tip.X);
        if (cross * otherCross >= 0)
            throw new ArgumentException("Wings must be on opposite sides of the arrow shaft.");
        InkSample moved = new() { X = x, Y = y, Pressure = source.Samples[wingNumber == 1 ? 2 : 4].Pressure };
        return UpdatedArrow(source, Copy(tail), Copy(tip),
            wingNumber == 1 ? moved : Copy(source.Samples[2]),
            wingNumber == 2 ? moved : Copy(source.Samples[4]), pageWidth, pageHeight);
    }

    private static InkElement UpdatedArrow(InkElement source, InkSample tail, InkSample tip,
        InkSample wing1, InkSample wing2, double width, double height)
    {
        var samples = new List<InkSample> { tail, tip, wing1, Copy(tip), wing2 };
        foreach (var p in samples)
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y) ||
                p.X < -0.001 || p.Y < -0.001 || p.X > width + 0.001 || p.Y > height + 0.001)
                throw new ArgumentException("Arrowhead would leave the page.");
        var result = CloneStrokeStyle(source);
        result.Id = source.Id;
        result.GeometryKind = "arrow";
        result.OriginalSamples = source.OriginalSamples?.Select(Copy).ToList();
        result.Samples = samples;
        result.X = samples.Min(p => p.X); result.Y = samples.Min(p => p.Y);
        result.Width = samples.Max(p => p.X) - result.X;
        result.Height = samples.Max(p => p.Y) - result.Y;
        return result;
    }

    private static void ValidateArrow(InkElement source, double width, double height)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.GeometryKind != "arrow" || source.Samples is null || source.Samples.Count != 5)
            throw new ArgumentException("Only a calibrated five-point arrow is editable.", nameof(source));
        CheckFinite(width, height);
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        foreach (var p in source.Samples)
        {
            if (p is null) throw new ArgumentException("Missing arrow sample.", nameof(source));
            CheckFinite(p.X, p.Y);
        }
        if (Distance(source.Samples[1], source.Samples[3]) > 0.1)
            throw new ArgumentException("Arrow tip is not repeated at index three.", nameof(source));
    }

    private static (double X, double Y) SnapEndpoint(InkSample fixedPoint,
        double x, double y, bool snapAxis, bool snapDiagonal)
    {
        if (!snapAxis) return (x, y);
        double dx = x - fixedPoint.X, dy = y - fixedPoint.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-6) return (x, y);
        double angle = Math.Atan2(dy, dx);
        double step = snapDiagonal ? Math.PI / 4 : Math.PI / 2;
        double target = Math.Round(angle / step) * step;
        double difference = Math.Atan2(Math.Sin(angle - target), Math.Cos(angle - target));
        if (Math.Abs(difference) > Math.PI / 24) return (x, y);
        // Orthogonal projection keeps the dragged x unchanged on horizontal snap
        // and the dragged y unchanged on vertical snap (no length drift).
        double projected = dx * Math.Cos(target) + dy * Math.Sin(target);
        return (fixedPoint.X + projected * Math.Cos(target), fixedPoint.Y + projected * Math.Sin(target));
    }

    private static void CheckFinite(double x, double y)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y))
            throw new ArgumentOutOfRangeException(nameof(x), "Coordinates must be finite.");
    }

    private static double Distance(InkSample a, InkSample b) =>
        Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static double DistanceSquaredToSegment(InkSample p, InkSample a, InkSample b)
    {
        double dx=b.X-a.X, dy=b.Y-a.Y;
        double t = dx*dx+dy*dy > 0 ? Math.Clamp(((p.X-a.X)*dx+(p.Y-a.Y)*dy)/(dx*dx+dy*dy),0,1) : 0;
        double x=a.X+t*dx-p.X, y=a.Y+t*dy-p.Y;
        return x*x+y*y;
    }

    private static InkSample Copy(InkSample p) => new() { X=p.X, Y=p.Y, Pressure=p.Pressure };
    private static InkElement CloneStrokeStyle(InkElement source) => new()
    {
        Thickness=source.Thickness, Color=source.Color, PenStyle=source.PenStyle,
        Opacity=source.Opacity, GroupId=source.GroupId, RotationDegrees=source.RotationDegrees,
        PdfAnnotation=PdfAnnotationService.Copy(source.PdfAnnotation)
    };
}
