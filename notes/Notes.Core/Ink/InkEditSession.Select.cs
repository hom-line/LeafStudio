using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.Ink;

/// <summary>A rectangle in page units (WPF Rect's rules where test_notes relies on them).</summary>
public readonly record struct PageRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public double CenterX => X + Width / 2;
    public double CenterY => Y + Height / 2;

    public static PageRect FromPoints(double x1, double y1, double x2, double y2) =>
        new(Math.Min(x1, x2), Math.Min(y1, y2), Math.Abs(x2 - x1), Math.Abs(y2 - y1));

    /// <summary>WPF Rect.IntersectsWith: touching edges count.</summary>
    public bool Intersects(PageRect o) => o.X <= Right && o.Right >= X && o.Y <= Bottom && o.Bottom >= Y;

    public bool Contains(double x, double y) => x >= X && x <= Right && y >= Y && y <= Bottom;

    public PageRect Union(PageRect o)
    {
        double l = Math.Min(X, o.X), t = Math.Min(Y, o.Y);
        return new PageRect(l, t, Math.Max(Right, o.Right) - l, Math.Max(Bottom, o.Bottom) - t);
    }
}

/// <summary>A 2-D affine transform with WPF Matrix's conventions (row vector: x' = x·M11 + y·M21 + Dx), so the ink
/// moves exactly as test_notes' Stroke.Transform(matrix, false) moves it.</summary>
public readonly record struct Affine(double M11, double M12, double M21, double M22, double Dx, double Dy)
{
    public static readonly Affine Identity = new(1, 0, 0, 1, 0, 0);

    public bool IsIdentity => this == Identity;
    public bool IsTranslation => M11 == 1 && M12 == 0 && M21 == 0 && M22 == 1;

    public (double X, double Y) Apply(double x, double y) => (x * M11 + y * M21 + Dx, x * M12 + y * M22 + Dy);

    /// <summary>This transform followed by <paramref name="b"/> (WPF: this * b).</summary>
    public Affine Then(Affine b) => new(
        M11 * b.M11 + M12 * b.M21, M11 * b.M12 + M12 * b.M22,
        M21 * b.M11 + M22 * b.M21, M21 * b.M12 + M22 * b.M22,
        Dx * b.M11 + Dy * b.M21 + b.Dx, Dx * b.M12 + Dy * b.M22 + b.Dy);

    public static Affine Translate(double dx, double dy) => new(1, 0, 0, 1, dx, dy);

    /// <summary>WPF Matrix.CreateScaling(sx, sy, cx, cy).</summary>
    public static Affine ScaleAt(double sx, double sy, double cx, double cy) => new(sx, 0, 0, sy, cx - sx * cx, cy - sy * cy);

    /// <summary>WPF Matrix.RotateAt (degrees, clockwise on the page).</summary>
    public static Affine RotateAt(double degrees, double cx, double cy)
    {
        double a = degrees % 360.0 * (Math.PI / 180.0), sin = Math.Sin(a), cos = Math.Cos(a);
        return new(cos, sin, -sin, cos, cx * (1.0 - cos) + cy * sin, cy * (1.0 - cos) - cx * sin);
    }
}

/// <summary>test_notes ResizeAnchor: the eight handles of the selection box.</summary>
public enum ResizeAnchor { NW, N, NE, E, SE, S, SW, W }

/// <summary>A move, resize or rotate drag of the selection (test_notes 統一框選). Nothing on the page changes until it
/// ends: the canvas draws the selected ink through <see cref="InkMatrix"/> and the text boxes and pictures from
/// <see cref="Boxes"/>; <see cref="InkEditSession.EndTransform"/> then puts the moved elements in place as one undo
/// step. <see cref="Bounds"/> follows the drag (the ink part estimated from the moved samples; exact again once it
/// ends).</summary>
public sealed class SelectionTransform
{
    internal SelectionTransform(int page, double pageWidth, double pageHeight, List<InkElement> ink, List<NoteElement> overlays, List<SmartAlignment.Box> stationary)
    {
        Page = page;
        PageWidth = pageWidth;
        PageHeight = pageHeight;
        Ink = ink;
        Overlays = overlays;
        Stationary = stationary;
        foreach (var o in overlays) Boxes[o.Id] = new OverlayBox(o.X, o.Y, o.Width, o.Height, o.RotationDegrees);
        Bounds = Measure();
    }

    public readonly record struct OverlayBox(double X, double Y, double Width, double Height, double Rotation);

    public int Page { get; }
    internal double PageWidth { get; }
    internal double PageHeight { get; }
    internal List<InkElement> Ink { get; }
    internal List<NoteElement> Overlays { get; }
    internal List<SmartAlignment.Box> Stationary { get; }

    /// <summary>Where the selected ink is drawn during the drag.</summary>
    public Affine InkMatrix { get; internal set; } = Affine.Identity;

    /// <summary>Each selected text box or picture during the drag.</summary>
    public Dictionary<Guid, OverlayBox> Boxes { get; } = [];

    public IReadOnlyCollection<Guid> InkIds => Ink.Select(i => i.Id).ToList();

    public PageRect Bounds { get; internal set; }
    public bool Changed { get; internal set; }

    /// <summary>The last move's alignment guides (null: none shown).</summary>
    public SmartAlignment.Result? Snap { get; internal set; }

    /// <summary>test_notes: two or more strokes and nothing else scale uniformly and rotate around a fixed pivot.</summary>
    public bool InkOnlyGroup => Ink.Count >= 2 && Overlays.Count == 0;

    internal double LastAngle { get; set; }
    internal double PivotX { get; set; }
    internal double PivotY { get; set; }

    /// <summary>The selection box now: each stroke's moved samples with its own outline margin, and each box's
    /// rotated bounds (test_notes OverlayBounds).</summary>
    internal PageRect Measure()
    {
        PageRect? all = null;
        foreach (var ink in Ink)
        {
            if (ink.Samples.Count == 0) continue;
            PageRect box;
            if (InkMatrix.IsTranslation) box = new PageRect(ink.X + InkMatrix.Dx, ink.Y + InkMatrix.Dy, ink.Width, ink.Height);
            else
            {
                double sx0 = double.MaxValue, sy0 = double.MaxValue, sx1 = double.MinValue, sy1 = double.MinValue;
                double mx0 = double.MaxValue, my0 = double.MaxValue, mx1 = double.MinValue, my1 = double.MinValue;
                foreach (var s in ink.Samples)
                {
                    sx0 = Math.Min(sx0, s.X); sy0 = Math.Min(sy0, s.Y); sx1 = Math.Max(sx1, s.X); sy1 = Math.Max(sy1, s.Y);
                    var (x, y) = InkMatrix.Apply(s.X, s.Y);
                    mx0 = Math.Min(mx0, x); my0 = Math.Min(my0, y); mx1 = Math.Max(mx1, x); my1 = Math.Max(my1, y);
                }
                double l = mx0 - (sx0 - ink.X), t = my0 - (sy0 - ink.Y);
                box = new PageRect(l, t, Math.Max(0, mx1 + (ink.X + ink.Width - sx1) - l), Math.Max(0, my1 + (ink.Y + ink.Height - sy1) - t));
            }
            all = all is { } a ? a.Union(box) : box;
        }
        foreach (var b in Boxes.Values)
        {
            var box = InkEditSession.RotatedBounds(b.X, b.Y, b.Width, b.Height, b.Rotation);
            all = all is { } a ? a.Union(box) : box;
        }
        return all ?? new PageRect(0, 0, 0, 0);
    }
}

public sealed partial class InkEditSession
{
    /// <summary>test_notes OverlayBounds: the box of a rotated text box or picture.</summary>
    public static PageRect RotatedBounds(double x, double y, double w, double h, double degrees)
    {
        double r = degrees * Math.PI / 180.0;
        double width = Math.Abs(w * Math.Cos(r)) + Math.Abs(h * Math.Sin(r));
        double height = Math.Abs(w * Math.Sin(r)) + Math.Abs(h * Math.Cos(r));
        return new PageRect(x + (w - width) / 2, y + (h - height) / 2, width, height);
    }

    /// <summary>An element's box for selecting: the ink's drawn bounds, a box's rotated bounds.</summary>
    public static PageRect BoundsOf(NoteElement e) => e is InkElement
        ? new PageRect(e.X, e.Y, Math.Max(0, e.Width), Math.Max(0, e.Height))
        : RotatedBounds(e.X, e.Y, e.Width, e.Height, e.RotationDegrees);

    /// <summary>框選 (test_notes InkSurface mouse-up): everything whose box touches the drawn rectangle (at least 3×3),
    /// then each touched stroke's whole group (ExpandInkGroupsInSelection).</summary>
    public IReadOnlyList<Guid> SelectIn(int page, PageRect area)
    {
        if (area.Width < 3 || area.Height < 3) return [];
        var hit = Elements(page).Where(e => e is InkElement or TextElement or ImageElement && area.Intersects(BoundsOf(e))).Select(e => e.Id).ToHashSet();
        var ink = Ink(page).ToList();
        var all = InkEditingOperations.ExpandSelection(ink, hit);
        return Elements(page).Where(e => hit.Contains(e.Id) || all.Contains(e.Id)).Select(e => e.Id).ToList();
    }

    /// <summary>The selection box (test_notes SelectedStrokeBounds); null when nothing is selected.</summary>
    public PageRect? SelectionBounds(int page, IReadOnlyCollection<Guid> ids)
    {
        PageRect? all = null;
        foreach (var e in Elements(page).Where(e => ids.Contains(e.Id)))
        {
            var box = BoundsOf(e);
            all = all is { } a ? a.Union(box) : box;
        }
        return all;
    }

    // ------------------------------------------------------------------ drags
    /// <summary>Starts moving, resizing or rotating the selection. Null when nothing selected is on the page.</summary>
    public SelectionTransform? BeginTransform(int page, IReadOnlyCollection<Guid> ids)
    {
        var p = _pages[page];
        var ink = Elements(page).OfType<InkElement>().Where(i => ids.Contains(i.Id)).ToList();
        var overlays = Elements(page).Where(e => e is TextElement or ImageElement && ids.Contains(e.Id)).ToList();
        if (ink.Count + overlays.Count == 0) return null;
        var stationary = Elements(page).Where(e => !ids.Contains(e.Id)).Select(BoundsOf)
            .Where(r => r.Width > 0 || r.Height > 0)
            .Select(r => new SmartAlignment.Box(r.X, r.Y, r.Width, r.Height)).ToList();
        return new SelectionTransform(page, p.Width, p.Height, ink, overlays, stationary);
    }

    /// <summary>Moving the selection by (dx, dy) page units (test_notes PreviewMouseMove with SmartAlignment.Move:
    /// kept on the page, snapped to the other items' edges and centres unless <paramref name="snap"/> is off).</summary>
    public SmartAlignment.Result Move(SelectionTransform t, double dx, double dy, bool snap, double threshold)
    {
        var b = t.Bounds;
        SmartAlignment.Result r;
        try
        {
            var visible = t.Stationary.Where(s => s.Width <= t.PageWidth && s.Height <= t.PageHeight && s.X >= -t.PageWidth && s.Y >= -t.PageHeight).ToList();
            r = SmartAlignment.Move(new SmartAlignment.Box(b.X, b.Y, b.Width, b.Height), dx, dy, t.PageWidth, t.PageHeight, visible, Math.Clamp(threshold, 0, 100), snap);
        }
        catch (ArgumentException)
        {
            // a selection wider than the page (or a stroke outside it): move without snapping, never further off
            double cx = b.X + dx < 0 && dx < 0 ? Math.Min(0, -b.X) : b.Right + dx > t.PageWidth && dx > 0 ? Math.Max(0, t.PageWidth - b.Right) : dx;
            double cy = b.Y + dy < 0 && dy < 0 ? Math.Min(0, -b.Y) : b.Bottom + dy > t.PageHeight && dy > 0 ? Math.Max(0, t.PageHeight - b.Bottom) : dy;
            r = new SmartAlignment.Result(cx, cy, null, null, false, false);
        }
        t.Snap = r;
        if (r.Dx == 0 && r.Dy == 0) return r;
        t.InkMatrix = t.InkMatrix.Then(Affine.Translate(r.Dx, r.Dy));
        foreach (var id in t.Boxes.Keys.ToList())
        {
            var o = t.Boxes[id];
            t.Boxes[id] = o with { X = o.X + r.Dx, Y = o.Y + r.Dy };
        }
        t.Bounds = new PageRect(b.X + r.Dx, b.Y + r.Dy, b.Width, b.Height);
        t.Changed = true;
        return r;
    }

    private static (double X, double Y) OppositePivot(PageRect b, ResizeAnchor a) => a switch
    {
        ResizeAnchor.NW => (b.Right, b.Bottom),
        ResizeAnchor.N => (b.CenterX, b.Bottom),
        ResizeAnchor.NE => (b.X, b.Bottom),
        ResizeAnchor.E => (b.X, b.CenterY),
        ResizeAnchor.SE => (b.X, b.Y),
        ResizeAnchor.S => (b.CenterX, b.Y),
        ResizeAnchor.SW => (b.Right, b.Y),
        _ => (b.Right, b.CenterY),
    };

    /// <summary>One step of dragging a handle by (h, v) page units since the last step (test_notes
    /// ResizeSelection_DragDelta). Two or more strokes alone scale uniformly around the opposite handle (never below
    /// 15 %, never off the page); otherwise the box follows the handle, at least 25 units, text boxes at least
    /// 100 × 70 and pictures 20 × 20.</summary>
    public bool Resize(SelectionTransform t, ResizeAnchor anchor, double h, double v)
    {
        var old = t.Bounds;
        if (t.InkOnlyGroup)
        {
            if (old.Width < 1 || old.Height < 1) return false;
            double gx = anchor switch { ResizeAnchor.NW or ResizeAnchor.W or ResizeAnchor.SW => -h / old.Width, ResizeAnchor.NE or ResizeAnchor.E or ResizeAnchor.SE => h / old.Width, _ => 0 };
            double gy = anchor switch { ResizeAnchor.NW or ResizeAnchor.N or ResizeAnchor.NE => -v / old.Height, ResizeAnchor.SW or ResizeAnchor.S or ResizeAnchor.SE => v / old.Height, _ => 0 };
            double fraction = Math.Abs(gx) >= Math.Abs(gy) ? gx : gy;
            double scale = Math.Max(0.15, 1 + fraction);
            if (Math.Abs(scale - 1) < 0.0001) return false;
            var (px, py) = OppositePivot(old, anchor);
            return TryTransformInk(t, Affine.ScaleAt(scale, scale, px, py));
        }
        if (old.Width < 1 || old.Height < 1) return false;
        double left = old.X, right = old.Right, top = old.Y, bottom = old.Bottom;
        const double minSize = 25;
        if (anchor is ResizeAnchor.NW or ResizeAnchor.W or ResizeAnchor.SW) left = Math.Clamp(left + h, 0, Math.Max(0, right - minSize));
        if (anchor is ResizeAnchor.NE or ResizeAnchor.E or ResizeAnchor.SE) right = Math.Clamp(right + h, left + minSize, Math.Max(left + minSize, t.PageWidth));
        if (anchor is ResizeAnchor.NW or ResizeAnchor.N or ResizeAnchor.NE) top = Math.Clamp(top + v, 0, Math.Max(0, bottom - minSize));
        if (anchor is ResizeAnchor.SW or ResizeAnchor.S or ResizeAnchor.SE) bottom = Math.Clamp(bottom + v, top + minSize, Math.Max(top + minSize, t.PageHeight));
        var next = PageRect.FromPoints(left, top, right, bottom);
        double sx = next.Width / old.Width, sy = next.Height / old.Height;
        foreach (var o in t.Overlays)
        {
            var b = t.Boxes[o.Id];
            double minW = o is TextElement ? 100 : 20, minH = o is TextElement ? 70 : 20;
            t.Boxes[o.Id] = b with
            {
                X = Math.Clamp(next.X + (b.X - old.X) * sx, 0, t.PageWidth),
                Y = Math.Clamp(next.Y + (b.Y - old.Y) * sy, 0, t.PageHeight),
                Width = Math.Max(minW, b.Width * sx),
                Height = Math.Max(minH, b.Height * sy),
            };
        }
        t.InkMatrix = t.InkMatrix.Then(new Affine(sx, 0, 0, sy, next.X - sx * old.X, next.Y - sy * old.Y));
        t.Bounds = t.Measure();
        t.Changed = true;
        return true;
    }

    /// <summary>test_notes TryTransformInkGroup: every stroke moved by the step must stay on the page, and lines,
    /// arrows and recognised shapes must stay valid; otherwise nothing moves.</summary>
    private static bool TryTransformInk(SelectionTransform t, Affine step)
    {
        var proposed = t.InkMatrix.Then(step);
        foreach (var ink in t.Ink)
        {
            foreach (var s in ink.Samples)
            {
                var (x, y) = proposed.Apply(s.X, s.Y);
                if (!double.IsFinite(x) || !double.IsFinite(y) || x < 0 || y < 0 || x > t.PageWidth || y > t.PageHeight) return false;
            }
            if (ink.GeometryKind.Length == 0) continue;
            var moved = Moved(ink, proposed);
            try
            {
                if (moved.GeometryKind is "triangle" or "rectangle" or "diamond" or "ellipse") GeometryPrecisionEditing.GetControls(moved);
                else if (moved.GeometryKind is "line" or "arrow" && moved.Samples.Count >= 2)
                {
                    double dx = moved.Samples[1].X - moved.Samples[0].X, dy = moved.Samples[1].Y - moved.Samples[0].Y;
                    if (dx * dx + dy * dy < (moved.GeometryKind == "arrow" ? 324 : 64)) return false;
                }
            }
            catch (ArgumentException) { return false; }
        }
        t.InkMatrix = proposed;
        t.Bounds = t.Measure();
        t.Changed = true;
        return true;
    }

    /// <summary>Starts a rotation drag at the pointer's angle (test_notes RotateThumb_DragStarted: a stroke group
    /// turns around the box centre as it was when the drag started).</summary>
    public void BeginRotate(SelectionTransform t, double pointerX, double pointerY)
    {
        t.PivotX = t.Bounds.CenterX;
        t.PivotY = t.Bounds.CenterY;
        t.LastAngle = Angle(pointerX, pointerY, t.PivotX, t.PivotY);
    }

    /// <summary>The rotation handle moved to (x, y); <paramref name="snap15"/> (Shift) rounds each step to 15°.</summary>
    public bool RotateTo(SelectionTransform t, double pointerX, double pointerY, bool snap15)
    {
        var b = t.Bounds;
        bool group = t.InkOnlyGroup;
        double now = group ? Angle(pointerX, pointerY, t.PivotX, t.PivotY) : Angle(pointerX, pointerY, b.CenterX, b.CenterY);
        double delta = NormalizeAngle(now - t.LastAngle);
        if (snap15) delta = Math.Round(delta / 15.0) * 15.0;
        if (Math.Abs(delta) < 0.1) return false;
        if (group)
        {
            if (!TryTransformInk(t, Affine.RotateAt(delta, t.PivotX, t.PivotY))) return false;
            t.LastAngle = now;
            return true;
        }
        Rotate(t, delta);
        t.LastAngle = now;
        return true;
    }

    /// <summary>test_notes RotateSelectionCore: boxes turn around the selection centre and turn themselves; strokes
    /// turn around the same centre.</summary>
    private static void Rotate(SelectionTransform t, double degrees)
    {
        var b = t.Bounds;
        double cx = b.CenterX, cy = b.CenterY;
        var turn = Affine.RotateAt(degrees, cx, cy);
        foreach (var id in t.Boxes.Keys.ToList())
        {
            var o = t.Boxes[id];
            var (nx, ny) = turn.Apply(o.X + o.Width / 2, o.Y + o.Height / 2);
            t.Boxes[id] = o with { X = nx - o.Width / 2, Y = ny - o.Height / 2, Rotation = NormalizeAngle(o.Rotation + degrees) };
        }
        if (t.Ink.Count > 0) t.InkMatrix = t.InkMatrix.Then(turn);
        t.Bounds = t.Measure();
        t.Changed = true;
    }

    private static double Angle(double x, double y, double cx, double cy) => Math.Atan2(y - cy, x - cx) * (180 / Math.PI);

    /// <summary>test_notes NormalizeAngle: −180…180.</summary>
    public static double NormalizeAngle(double value)
    {
        double n = value % 360;
        return n < -180 ? n + 360 : n > 180 ? n - 360 : n;
    }

    /// <summary>Ends the drag: the moved elements replace the old ones (one undo step). Cancelled or unchanged: the
    /// page stays as it was. Returns the ids now selected.</summary>
    public IReadOnlyList<Guid> EndTransform(SelectionTransform t, bool cancel = false)
    {
        var ids = t.Ink.Select(i => i.Id).Concat(t.Overlays.Select(o => o.Id)).ToList();
        if (cancel || !t.Changed) return ids;
        var page = _pages[t.Page];
        var replaced = new Dictionary<Guid, NoteElement>();
        foreach (var ink in t.Ink) replaced[ink.Id] = Anchored(page, Moved(ink, t.InkMatrix));
        foreach (var o in t.Overlays)
        {
            var b = t.Boxes[o.Id];
            var copy = Edit.NotePageWriter.CloneElement(o);
            copy.X = b.X; copy.Y = b.Y; copy.Width = b.Width; copy.Height = b.Height; copy.RotationDegrees = b.Rotation;
            replaced[o.Id] = Anchored(page, copy);
        }
        Record(t.Page);
        SetElements(t.Page, Elements(t.Page).Select(e => replaced.TryGetValue(e.Id, out var n) ? n : e).ToList());
        return ids;
    }

    /// <summary>±15° buttons (test_notes RotateLeft/RotateRight: one undo step).</summary>
    public bool RotateSelection(int page, IReadOnlyCollection<Guid> ids, double degrees)
    {
        var t = BeginTransform(page, ids);
        if (t is null) return false;
        Rotate(t, degrees);
        EndTransform(t);
        return true;
    }

    /// <summary>A stroke moved by a transform (test_notes Stroke.Transform(matrix, false) then ExportInk): the points
    /// move, the pen's width does not; the box is the new drawn bounds (a plain move shifts it exactly).</summary>
    internal static InkElement Moved(InkElement s, Affine m)
    {
        if (m.IsIdentity) return s;
        var samples = s.Samples.Select(p => { var (x, y) = m.Apply(p.X, p.Y); return new InkSample { X = x, Y = y, Pressure = p.Pressure }; }).ToList();
        var ink = new InkElement
        {
            Id = s.Id, RotationDegrees = s.RotationDegrees, PdfAnnotation = PdfAnnotationService.Copy(s.PdfAnnotation), GroupId = s.GroupId,
            Samples = samples, Replay = s.Replay, Thickness = s.Thickness, PenStyle = s.PenStyle, Opacity = s.Opacity, Color = s.Color,
            GeometryKind = s.GeometryKind, OriginalSamples = s.OriginalSamples,
        };
        if (m.IsTranslation) { ink.X = s.X + m.Dx; ink.Y = s.Y + m.Dy; ink.Width = s.Width; ink.Height = s.Height; }
        else
        {
            var box = InkOutline.Bounds(samples, s.PenStyle, s.Thickness, s.GeometryKind.Length > 0);
            ink.X = box.X; ink.Y = box.Y; ink.Width = box.Width; ink.Height = box.Height;
        }
        return ink;
    }

    /// <summary>test_notes CaptureCurrentPage: an element marked as a PDF annotation gets its PDF position again.</summary>
    private static T Anchored<T>(NotePage page, T e) where T : NoteElement
    {
        if (e.PdfAnnotation is null) return e;
        try { PdfAnnotationPrecision.CaptureAnchor(page, e); }
        catch (InvalidDataException) { }
        return e;
    }

    // ------------------------------------------------------------------ group, delete, copy, paste
    /// <summary>群組筆跡 (test_notes GroupInk_Click: at least two strokes). Returns how many strokes are in the group.</summary>
    public int Group(int page, IReadOnlyCollection<Guid> ids) => Regroup(page, ids, group: true);

    /// <summary>解除群組. Returns how many strokes left their group.</summary>
    public int Ungroup(int page, IReadOnlyCollection<Guid> ids) => Regroup(page, ids, group: false);

    private int Regroup(int page, IReadOnlyCollection<Guid> ids, bool group)
    {
        var originals = Ink(page).ToList();
        var copies = originals.Select(CopyInk).ToList();
        int count = group ? InkEditingOperations.Group(copies, ids) : InkEditingOperations.Ungroup(copies, ids);
        if (count == 0) return 0;
        var changed = new Dictionary<Guid, InkElement>();
        for (int i = 0; i < originals.Count; i++)
            if (originals[i].GroupId != copies[i].GroupId) changed[originals[i].Id] = copies[i];
        Record(page);
        SetElements(page, Elements(page).Select(e => changed.TryGetValue(e.Id, out var n) ? n : e).ToList());
        return count;
    }

    private static InkElement CopyInk(InkElement s) => new()
    {
        Id = s.Id, X = s.X, Y = s.Y, Width = s.Width, Height = s.Height, RotationDegrees = s.RotationDegrees,
        PdfAnnotation = PdfAnnotationService.Copy(s.PdfAnnotation), GroupId = s.GroupId, Samples = s.Samples, Replay = s.Replay,
        Thickness = s.Thickness, PenStyle = s.PenStyle, Opacity = s.Opacity, Color = s.Color, GeometryKind = s.GeometryKind,
        OriginalSamples = s.OriginalSamples,
    };

    /// <summary>刪除 the selection. Returns how many went.</summary>
    public int Delete(int page, IReadOnlyCollection<Guid> ids)
    {
        var keep = Elements(page).Where(e => !ids.Contains(e.Id)).ToList();
        int gone = Elements(page).Count - keep.Count;
        if (gone == 0) return 0;
        Record(page);
        SetElements(page, keep);
        // S4.6d1: a deleted text box takes its audio anchors with it (test_notes TextAudioAnchorService.DeleteText)
        var goneText = ids.ToHashSet();
        if (_anchors?.Any(a => goneText.Contains(a.TextItemId)) == true)
        {
            var left = _anchors.Where(a => !goneText.Contains(a.TextItemId)).ToList();
            _anchors = left.Count == 0 ? null : left;
        }
        return gone;
    }

    /// <summary>複製 (test_notes CopySelected_Click: kept only while the editor is open).</summary>
    public List<NoteElement> Copy(int page, IReadOnlyCollection<Guid> ids) =>
        Elements(page).Where(e => ids.Contains(e.Id)).Select(Edit.NotePageWriter.CloneElement).ToList();

    /// <summary>貼上 (test_notes PasteSelected_Click): new ids, new groups, shifted by 16 units per paste (at most 8
    /// times) without leaving the page. Returns the new ids, or null when the page would be over its limit.</summary>
    public IReadOnlyList<Guid>? Paste(int page, IReadOnlyList<NoteElement> clipboard, int sequence)
    {
        if (clipboard.Count == 0) return [];
        if (Elements(page).Count + clipboard.Count > DocumentValidator.MaxElementsPerLayer) return null;
        var target = _pages[page];
        double offset = 16 * Math.Min(Math.Max(1, sequence), 8);
        var groups = new Dictionary<Guid, Guid>();
        var added = new List<NoteElement>();
        foreach (var item in clipboard)
        {
            var clone = Edit.NotePageWriter.CloneElement(item);
            clone.Id = Guid.NewGuid();
            clone.PdfAnnotation = PdfAnnotationService.Retarget(target, clone.PdfAnnotation);
            if (clone is InkElement { GroupId: Guid oldGroup } grouped)
            {
                if (!groups.TryGetValue(oldGroup, out Guid newGroup)) groups[oldGroup] = newGroup = Guid.NewGuid();
                grouped.GroupId = newGroup;
            }
            double dx = Math.Min(offset, Math.Max(0, target.Width - item.X - item.Width));
            double dy = Math.Min(offset, Math.Max(0, target.Height - item.Y - item.Height));
            clone.X += dx; clone.Y += dy;
            if (clone is InkElement ink) foreach (var p in ink.Samples) { p.X += dx; p.Y += dy; }
            added.Add(Anchored(target, clone));
        }
        Record(page);
        SetElements(page, [.. Elements(page), .. added]);
        return added.Select(e => e.Id).ToList();
    }
}
