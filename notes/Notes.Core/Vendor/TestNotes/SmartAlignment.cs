using System.Collections.Generic;

namespace TestNotes.DocumentCore;

/// <summary>
/// C2-C alignment and non-destructive, uniform group transformations. Pure geometry:
/// WPF, pixel scaling, and document serialization never enter these calculations.
/// </summary>
public static class SmartAlignment
{
    public readonly record struct Box(double X, double Y, double Width, double Height)
    {
        public double Right => X + Width;
        public double Bottom => Y + Height;
        public double CenterX => X + Width / 2;
        public double CenterY => Y + Height / 2;
        public Box Moved(double dx, double dy) => new(X + dx, Y + dy, Width, Height);
    }

    public readonly record struct Result(double Dx, double Dy, double? GuideX, double? GuideY,
        bool EqualSpaceX, bool EqualSpaceY);

    private static void Validate(Box box, double pageWidth, double pageHeight)
    {
        if (!double.IsFinite(box.X) || !double.IsFinite(box.Y) ||
            !double.IsFinite(box.Width) || !double.IsFinite(box.Height) ||
            box.Width < 0 || box.Height < 0 ||
            !double.IsFinite(pageWidth) || !double.IsFinite(pageHeight) ||
            pageWidth <= 0 || pageHeight <= 0 ||
            box.Width > pageWidth || box.Height > pageHeight)
            throw new ArgumentException("Invalid alignment geometry.");
    }

    /// <summary>Returns clamped movement plus independent X/Y snap guides; Alt disables snapping, not bounds.</summary>
    public static Result Move(Box moving, double desiredDx, double desiredDy,
        double pageWidth, double pageHeight, IReadOnlyList<Box> stationary,
        double threshold = 7, bool snap = true)
    {
        ArgumentNullException.ThrowIfNull(stationary);
        Validate(moving, pageWidth, pageHeight);
        if (!double.IsFinite(desiredDx) || !double.IsFinite(desiredDy) ||
            !double.IsFinite(threshold) || threshold < 0 || threshold > 100)
            throw new ArgumentOutOfRangeException(nameof(desiredDx));
        double dx = Math.Clamp(desiredDx, -moving.X, pageWidth - moving.Right);
        double dy = Math.Clamp(desiredDy, -moving.Y, pageHeight - moving.Bottom);
        if (!snap) return new(dx, dy, null, null, false, false);
        Box candidate = moving.Moved(dx, dy);
        double bestX = threshold + 1, bestY = threshold + 1;
        double? guideX = null, guideY = null;
        bool spaceX = false, spaceY = false;
        var targets = new List<Box>(stationary.Count + 1) { new Box(0, 0, pageWidth, pageHeight) };
        foreach (var target in stationary)
        {
            Validate(target, pageWidth, pageHeight);
            targets.Add(target);
        }
        // Independent axes: a vertical guide must not interfere with horizontal alignment.
        foreach (Box target in targets)
        {
            var xs = new[] { target.X, target.CenterX, target.Right };
            var ys = new[] { target.Y, target.CenterY, target.Bottom };
            foreach (double x in xs)
                foreach (double a in new[] { candidate.X, candidate.CenterX, candidate.Right })
                {
                    double correction = x - a, error = Math.Abs(correction);
                    if (error > threshold || error >= bestX ||
                        candidate.X + correction < -0.0001 || candidate.Right + correction > pageWidth + 0.0001)
                        continue;
                    bestX = error; guideX = x; spaceX = false;
                    // Always compare against the original, uncorrected pointer candidate.
                    dx = Math.Clamp(desiredDx, -moving.X, pageWidth - moving.Right) + correction;
                }
            foreach (double y in ys)
                foreach (double a in new[] { candidate.Y, candidate.CenterY, candidate.Bottom })
                {
                    double correction = y - a, error = Math.Abs(correction);
                    if (error > threshold || error >= bestY ||
                        candidate.Y + correction < -0.0001 || candidate.Bottom + correction > pageHeight + 0.0001)
                        continue;
                    bestY = error; guideY = y; spaceY = false;
                    dy = Math.Clamp(desiredDy, -moving.Y, pageHeight - moving.Bottom) + correction;
                }
        }
        // Equal spacing between two stationary items on the same row/column.
        // Only offer this when the candidate lies strictly between them.
        for (int i = 0; i < stationary.Count; i++)
        for (int j = i + 1; j < stationary.Count; j++)
        {
            Box a = stationary[i], b = stationary[j];
            Box left = a.X <= b.X ? a : b, right = a.X <= b.X ? b : a;
            double available = right.X - left.Right - moving.Width;
            bool sameRow = Math.Min(left.Bottom, right.Bottom) > Math.Max(left.Y, right.Y);
            if (available >= 0 && sameRow && candidate.X >= left.Right - threshold &&
                candidate.Right <= right.X + threshold)
            {
                double targetX = left.Right + available / 2;
                double correction = targetX - candidate.X;
                if (Math.Abs(correction) <= threshold && Math.Abs(correction) < bestX)
                {
                    bestX = Math.Abs(correction); dx = Math.Clamp(desiredDx, -moving.X, pageWidth - moving.Right) + correction;
                    guideX = targetX + moving.Width / 2; spaceX = true;
                }
            }
            Box top = a.Y <= b.Y ? a : b, bottom = a.Y <= b.Y ? b : a;
            double heightAvailable = bottom.Y - top.Bottom - moving.Height;
            bool sameColumn = Math.Min(top.Right, bottom.Right) > Math.Max(top.X, bottom.X);
            if (heightAvailable >= 0 && sameColumn && candidate.Y >= top.Bottom - threshold &&
                candidate.Bottom <= bottom.Y + threshold)
            {
                double targetY = top.Bottom + heightAvailable / 2;
                double correction = targetY - candidate.Y;
                if (Math.Abs(correction) <= threshold && Math.Abs(correction) < bestY)
                {
                    bestY = Math.Abs(correction); dy = Math.Clamp(desiredDy, -moving.Y, pageHeight - moving.Bottom) + correction;
                    guideY = targetY + moving.Height / 2; spaceY = true;
                }
            }
        }
        return new(dx, dy, guideX, guideY, spaceX, spaceY);
    }

    /// <summary>
    /// Builds a new set of ink objects with one common rigid rotation + uniform scaling.
    /// GeometryKind, stable IDs, pressure, group IDs and original samples are preserved;
    /// no edit is committed when any transformed point leaves the page.
    /// </summary>
    public static IReadOnlyList<InkElement> TransformGroup(IReadOnlyList<InkElement> selected,
        double pivotX, double pivotY, double scale, double rotationDegrees,
        double pageWidth, double pageHeight)
    {
        ArgumentNullException.ThrowIfNull(selected);
        if (selected.Count < 2 || selected.Count > 5000 ||
            !double.IsFinite(pivotX) || !double.IsFinite(pivotY) ||
            !double.IsFinite(scale) || scale < 0.15 || scale > 20 ||
            !double.IsFinite(rotationDegrees) || Math.Abs(rotationDegrees) > 360 ||
            !double.IsFinite(pageWidth) || !double.IsFinite(pageHeight) ||
            pageWidth <= 0 || pageHeight <= 0)
            throw new ArgumentException("Invalid group transform.");
        double angle = rotationDegrees * Math.PI / 180;
        double cos = Math.Cos(angle) * scale, sin = Math.Sin(angle) * scale;
        var output = new List<InkElement>(selected.Count);
        foreach (InkElement source in selected)
        {
            if (source is null || source.Samples is null || source.Samples.Count < 2)
                throw new ArgumentException("Invalid group stroke.");
            // Clone the standard model so future optional properties are preserved.
            var ink = new InkElement
            {
                Id = source.Id, GroupId = source.GroupId,
                Color = source.Color, Thickness = source.Thickness, PenStyle = source.PenStyle,
                Opacity = source.Opacity, GeometryKind = source.GeometryKind,
                RotationDegrees = source.RotationDegrees,
                OriginalSamples = source.OriginalSamples?.Select(p => new InkSample
                { X = p.X, Y = p.Y, Pressure = p.Pressure }).ToList()
            };
            foreach (InkSample p in source.Samples)
            {
                if (p is null || !double.IsFinite(p.X) || !double.IsFinite(p.Y) ||
                    !double.IsFinite(p.Pressure)) throw new ArgumentException("Invalid stroke sample.");
                double x = pivotX + cos * (p.X - pivotX) - sin * (p.Y - pivotY);
                double y = pivotY + sin * (p.X - pivotX) + cos * (p.Y - pivotY);
                if (!double.IsFinite(x) || !double.IsFinite(y) ||
                    x < -0.001 || y < -0.001 || x > pageWidth + 0.001 || y > pageHeight + 0.001)
                    throw new ArgumentException("Group transform leaves the page.");
                ink.Samples.Add(new InkSample { X = Math.Clamp(x, 0, pageWidth),
                    Y = Math.Clamp(y, 0, pageHeight), Pressure = p.Pressure });
            }
            ink.X = ink.Samples.Min(p => p.X); ink.Y = ink.Samples.Min(p => p.Y);
            ink.Width = ink.Samples.Max(p => p.X) - ink.X;
            ink.Height = ink.Samples.Max(p => p.Y) - ink.Y;
            // Group transforms must not leave any fitted shape too small for
            // the existing precision editor to reopen after Save/Undo/Redo.
            if (ink.GeometryKind is "triangle" or "rectangle" or "diamond" or "ellipse")
                GeometryPrecisionEditing.GetControls(ink);
            if (ink.GeometryKind is "line" or "arrow")
            {
                double dx = ink.Samples[1].X - ink.Samples[0].X;
                double dy = ink.Samples[1].Y - ink.Samples[0].Y;
                if (dx * dx + dy * dy < (ink.GeometryKind == "arrow" ? 324 : 64))
                    throw new ArgumentException("Group geometry collapsed.");
            }
            output.Add(ink);
        }
        return output;
    }
}
