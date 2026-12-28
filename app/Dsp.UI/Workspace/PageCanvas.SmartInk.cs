using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Shell.UI.Edit;

namespace DuplexScanPDF.Shell.UI.Workspace;

// S4.14a (S4_14_SMART_INK_SPEC 2.1): what the canvas does for smart ink. Contract by Claude (what Shell.Tests T120-T122
// read and what EditPage wires); bodies by Claude (Codex was out of quota; the user chose "Claude does it"). The canvas
// stays a drawing surface: every decision is the view model's (EditViewModel.SmartInk.cs).
// Timers are delay loops on the UI thread (await Task.Delay), as ReportPage's: the headless test platform does not
// run a DispatcherTimer.
public partial class PageCanvas
{
    private Func<double, double, HoldGesture>? _holdFactory;
    private HoldGesture? _activeHold;
    private int _holdWait;
    private IReadOnlyList<string> _selectedIds = [];
    private bool _marqueeMode, _marqueeDrag;
    private (double X, double Y) _marqueeStart;
    private (double Left, double Top, double Right, double Bottom)? _marquee;
    private (double Left, double Top, double Right, double Bottom)? _groupHighlight;
    private int _highlightVersion;
    private Func<string, string>? _smartText;
    private Action<StrokeRecorder, HoldGesture, (double X, double Y), bool>? _holdReleased;
    private Action<string>? _toggleRequested;
    private Action<(double X0, double Y0, double X1, double Y1), bool>? _marqueeReleased;

    private static readonly Color SelectionBlue = Color.FromRgb(0x19, 0x76, 0xD2);

    /// <summary>Set by EditPage (vm.BeginHold): makes the hold gesture when a brush stroke starts (arguments: the page
    /// picture's pixels, PictureSize, landscape as shown). Null: no smart hold. While the stroke is drawn the canvas
    /// feeds the gesture (HoldGesture.Moved on every move, a timer that calls HoldGesture.Due at DueAt) and draws its
    /// preview: a shape candidate's outline (SmartInk.PreviewGeometry, or the box for rect / ellipse) or the adjusted
    /// line in the brush colour, the dashed reference line, and the axis hint text (edit.smart.hint.*) near the end.</summary>
    public Func<double, double, HoldGesture>? HoldFactory { get => _holdFactory; set => _holdFactory = value; }

    /// <summary>The ShellText lookup for the hint text near a held line's end (set by EditPage).</summary>
    public Func<string, string>? SmartText { get => _smartText; set => _smartText = value; }

    /// <summary>The gesture of the stroke being drawn, or null.</summary>
    public HoldGesture? ActiveHold => _activeHold;

    /// <summary>Raised instead of StrokeDrawn when the released stroke had a hold gesture: (the recorder, the gesture, the
    /// release point in page fractions, Shift held). EditPage calls vm.EndHold.</summary>
    public event Action<StrokeRecorder, HoldGesture, (double X, double Y), bool>? HoldReleased
    {
        add => _holdReleased += value;
        remove => _holdReleased -= value;
    }

    /// <summary>The selected objects to outline (EditViewModel.SelectedIds; SelectedObjectId stays the first one, with
    /// its handles).</summary>
    public IReadOnlyList<string> SelectedIds
    {
        get => _selectedIds;
        set
        {
            _selectedIds = value.ToList();
            InvalidateVisual();
        }
    }

    /// <summary>Raised on Ctrl+click on an object in select mode (EditPage: vm.ToggleSelected).</summary>
    public event Action<string>? ToggleRequested
    {
        add => _toggleRequested += value;
        remove => _toggleRequested -= value;
    }

    /// <summary>Marquee mode (EditViewModel.MarqueeMode): a left drag draws the dashed marquee instead of moving the
    /// page; Ctrl+drag on an empty spot in select mode does the same without the mode.</summary>
    public bool MarqueeMode
    {
        get => _marqueeMode;
        set
        {
            _marqueeMode = value;
            Cursor = value ? new Cursor(StandardCursorType.Cross) : _brush is null ? Cursor.Default : new Cursor(StandardCursorType.Cross);
        }
    }

    /// <summary>The marquee while it is dragged (left, top, right, bottom in page fractions), else null.</summary>
    public (double Left, double Top, double Right, double Bottom)? Marquee => _marquee;

    private (double Left, double Top, double Right, double Bottom)? _regionOutline;

    internal void SetRegionOutline((double Left, double Top, double Right, double Bottom)? area)
    {
        if (_regionOutline == area) return;
        _regionOutline = area;
        InvalidateVisual();
    }

    /// <summary>Raised when the marquee is released: (x0, y0, x1, y1 in page fractions, Ctrl held). EditPage calls
    /// vm.SelectInRect.</summary>
    public event Action<(double X0, double Y0, double X1, double Y1), bool>? MarqueeReleased
    {
        add => _marqueeReleased += value;
        remove => _marqueeReleased -= value;
    }

    /// <summary>Draws the dashed group box (InkGroups.GroupBox of the strokes, InkGroups.HighlightOffset screen pixels
    /// outside, InkGroups.HighlightColor) for InkGroups.HighlightMs; a group of fewer than two strokes draws nothing.</summary>
    public void ShowGroupHighlight(IReadOnlyList<PageObject> group)
    {
        if (group.Count < 2 || InkGroups.GroupBox(group.Select(InkGroups.Envelope)) is not { } box) return;
        _groupHighlight = box;
        int version = ++_highlightVersion;
        InvalidateVisual();
        _ = ClearHighlightLater(version);
    }

    private async Task ClearHighlightLater(int version)
    {
        await Task.Delay(InkGroups.HighlightMs);
        if (version != _highlightVersion) return;
        _groupHighlight = null;
        InvalidateVisual();
    }

    /// <summary>The group box being shown (page fractions, without the offset), or null.</summary>
    public (double Left, double Top, double Right, double Bottom)? GroupHighlight => _groupHighlight;

    // ---- the hold gesture, driven from StartStroke / MoveStroke / FinishStroke

    private void BeginHoldGesture()
    {
        _holdWait++;
        if (_holdFactory is null) { _activeHold = null; return; }
        var (w, h) = PictureSize;
        _activeHold = _holdFactory(w, h);
    }

    private IReadOnlyList<(double X, double Y)> StrokePoints() =>
        _activeStroke is { } s ? s.Samples.Select(p => (p.X, p.Y)).ToList() : [];

    private void FeedHold((double X, double Y) cursor, bool movedFar, bool shift)
    {
        if (_activeHold is not { } hold) return;
        double now = _strokeClock.Elapsed.TotalMilliseconds;
        if (hold.Moved(StrokePoints(), cursor, movedFar, shift, now)) InvalidateVisual();
        if (movedFar && hold.DueAt is { } due && !hold.Adjusting) _ = WaitForHold(++_holdWait, due - now);
    }

    private async Task WaitForHold(int ticket, double delayMs)
    {
        while (true)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(1, delayMs)));
            if (ticket != _holdWait || _activeHold is not { } hold || _activeStroke is null) return;
            double now = _strokeClock.Elapsed.TotalMilliseconds;
            if (hold.DueAt is not { } due) return;
            if (now + 0.5 < due) { delayMs = due - now; continue; }
            if (hold.Due(StrokePoints(), now)) InvalidateVisual();
            return;
        }
    }

    private void EndHoldGesture()
    {
        _holdWait++;
        _activeHold = null;
    }

    private void DrawHoldPreview(DrawingContext dc, Rect pr)
    {
        if (_activeHold is not { Candidate: { } c } hold || _brush is null) return;
        var color = Color.TryParse(_brush.Color, out var parsed) ? parsed : Colors.Black;
        double thickness = Math.Max(1, _brush.Width * Math.Min(pr.Width, pr.Height) / 650);
        var ghost = new Pen(new SolidColorBrush(color, .85), thickness, new DashStyle([3, 2], 0), PenLineCap.Round);
        if (hold.ReferenceLine is { } reference)
        {
            var refPen = new Pen(new SolidColorBrush(Color.FromArgb(150, 0x7b, 0xae, 0xde)), 1.2, new DashStyle([5, 4], 0));
            dc.DrawLine(refPen, ToView(reference.Start.X, reference.Start.Y), ToView(reference.End.X, reference.End.Y));
        }
        if (c.Shape == "line" && c.Points.Count == 2)
        {
            var end = ToView(c.Points[1].X, c.Points[1].Y);
            dc.DrawLine(new Pen(new SolidColorBrush(color), thickness, lineCap: PenLineCap.Round), ToView(c.Points[0].X, c.Points[0].Y), end);
            if (_smartText is { } t)
            {
                string hint = hold.Axis is { } axis ? t("edit.smart.hint." + axis) : string.Format(t("edit.smart.hint.angle"), hold.AngleDeg);
                var text = new FormattedText(hint, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    Typeface.Default, 12, new SolidColorBrush(SelectionBlue));
                dc.DrawText(text, new Point(end.X + 10, end.Y - 20));
            }
            return;
        }
        var (l, tp, r, b) = c.Bounds;
        var rect = new Rect(ToView(l, tp), ToView(r, b));
        if (c.Shape == "ellipse") dc.DrawEllipse(null, ghost, rect);
        else if (c.Shape == "rect") dc.DrawRectangle(null, ghost, rect);
        else
        {
            var pts = SmartInk.PreviewGeometry(c.Shape, c.Bounds);
            for (int i = 1; i < pts.Count; i++) dc.DrawLine(ghost, ToView(pts[i - 1].X, pts[i - 1].Y), ToView(pts[i].X, pts[i].Y));
        }
    }

    // ---- selection: Ctrl+click and the marquee, from OnPointerPressed / Moved / Released

    /// <summary>Select mode, left button: Ctrl on an object toggles it; the marquee mode, or Ctrl on an empty spot,
    /// starts the marquee. True when handled.</summary>
    private bool StartSmartSelection(PointerPressedEventArgs e)
    {
        if (_brush is not null || _page is null || _pendingShape is not null) return false;
        var point = e.GetPosition(this);
        bool ctrl = (e.KeyModifiers & KeyModifiers.Control) != 0;
        if (!_marqueeMode && !ctrl) return false;
        var hit = _marqueeMode ? null : HitTestObject(point);
        if (hit is not null)
        {
            _toggleRequested?.Invoke(hit.Id);
            return true;
        }
        e.Pointer.Capture(this);
        _marqueeDrag = true;
        var (x, y) = ToPage(point);
        _marqueeStart = (x, y);
        _marquee = (x, y, x, y);
        InvalidateVisual();
        return true;
    }

    private bool MoveMarquee(PointerEventArgs e)
    {
        if (!_marqueeDrag) return false;
        var (x, y) = ToPage(e.GetPosition(this));
        _marquee = (Math.Min(_marqueeStart.X, x), Math.Min(_marqueeStart.Y, y), Math.Max(_marqueeStart.X, x), Math.Max(_marqueeStart.Y, y));
        InvalidateVisual();
        return true;
    }

    private bool FinishMarquee(PointerReleasedEventArgs e)
    {
        if (!_marqueeDrag) return false;
        e.Pointer.Capture(null);
        _marqueeDrag = false;
        var (x, y) = ToPage(e.GetPosition(this));
        _marquee = null;
        InvalidateVisual();
        _marqueeReleased?.Invoke((_marqueeStart.X, _marqueeStart.Y, x, y), (e.KeyModifiers & KeyModifiers.Control) != 0);
        return true;
    }

    private void DrawSmartOverlays(DrawingContext dc, Rect pr)
    {
        if (_page is not null && _selectedIds.Count > 1)
        {
            var pen = new Pen(new SolidColorBrush(SelectionBlue), 1.2, new DashStyle([3, 3], 0));
            foreach (var o in _objects)
            {
                if (o.PageUid != _page.Uid || o.Id == _selectedObjectId || !_selectedIds.Contains(o.Id)) continue;
                var c = ToView(o.X, o.Y);
                using (dc.PushTransform(new RotateTransform(o.Angle, c.X, c.Y).Value))
                    dc.DrawRectangle(null, pen, new Rect(c.X - o.W * pr.Width / 2, c.Y - o.H * pr.Height / 2, o.W * pr.Width, o.H * pr.Height));
            }
        }
        if ((_marquee ?? _regionOutline) is { } m)
        {
            var rect = new Rect(ToView(m.Left, m.Top), ToView(m.Right, m.Bottom));
            dc.DrawRectangle(new SolidColorBrush(SelectionBlue, .08), new Pen(new SolidColorBrush(SelectionBlue), 1.2, new DashStyle([5, 3], 0)), rect);
        }
        if (_groupHighlight is { } g)
        {
            double off = InkGroups.HighlightOffset;
            var a = ToView(g.Left, g.Top);
            var b = ToView(g.Right, g.Bottom);
            var pen = new Pen(new SolidColorBrush(Color.Parse(InkGroups.HighlightColor)), 1.5, new DashStyle([4, 3], 0));
            dc.DrawRectangle(null, pen, new Rect(a.X - off, a.Y - off, b.X - a.X + 2 * off, b.Y - a.Y + 2 * off));
        }
    }
}
