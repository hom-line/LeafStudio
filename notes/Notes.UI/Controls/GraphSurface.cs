using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using DuplexScanPDF.Notes.UI.ViewModels;

namespace DuplexScanPDF.Notes.UI.Controls;

/// <summary>NC N4: draws a <see cref="GraphScene"/>. Only nodes and links inside the visible area are drawn;
/// titles appear when zoomed in far enough (and always for the selected note and its neighbours). Drag = move,
/// wheel = zoom at the pointer, click = select, double click = open. A new set of notes is fitted to the screen.
/// S6.83j: each folder group has its colour and shape (<see cref="Palette"/>, hidden groups are not drawn); the note
/// under the pointer grows, its neighbours and lines light up and the rest fade (J6); click = open (I7); right click
/// = the menu (J8); <see cref="Flash"/> rings the note the user came back from (J9).</summary>
public sealed class GraphSurface : Control
{
    public static readonly StyledProperty<GraphScene?> SceneProperty =
        AvaloniaProperty.Register<GraphSurface, GraphScene?>(nameof(Scene));
    public static readonly StyledProperty<Guid?> SelectedIdProperty =
        AvaloniaProperty.Register<GraphSurface, Guid?>(nameof(SelectedId));
    public static readonly StyledProperty<GraphPalette?> PaletteProperty =
        AvaloniaProperty.Register<GraphSurface, GraphPalette?>(nameof(Palette));

    private static readonly FontFamily Font = new("Microsoft JhengHei UI, Microsoft JhengHei, PingFang TC, Noto Sans CJK TC, sans-serif");
    private const double LabelZoomNodes = 160;   // titles for everything when at most this many nodes are visible

    private double _zoom = 1, _camX, _camY;
    private int _fittedSet = -1;
    private bool _userMoved;
    private Point? _press;
    private Point _last;
    private bool _dragging;
    private readonly Dictionary<(int Set, int Node, bool Bold), FormattedText> _labels = [];

    static GraphSurface()
    {
        AffectsRender<GraphSurface>(SceneProperty, SelectedIdProperty, PaletteProperty);
        FocusableProperty.OverrideDefaultValue<GraphSurface>(true);
    }

    public GraphScene? Scene { get => GetValue(SceneProperty); set => SetValue(SceneProperty, value); }
    public Guid? SelectedId { get => GetValue(SelectedIdProperty); set => SetValue(SelectedIdProperty, value); }

    public GraphPalette? Palette { get => GetValue(PaletteProperty); set => SetValue(PaletteProperty, value); }

    public event Action<Guid?>? NodeClicked;
    public event Action<Guid>? NodeActivated;
    /// <summary>S6.83j J6: the note under the pointer changed (null: none).</summary>
    public event Action<Guid?>? NodeHovered;
    /// <summary>S6.83j J8: right click on a note (screen point for the menu).</summary>
    public event Action<Guid, Point>? NodeContext;

    private Guid? _hover;
    private Guid? _flash;
    private DateTime _flashUntil;
    private Avalonia.Threading.DispatcherTimer? _flashTimer;
    public Guid? HoveredId => _hover;
    public (double Zoom, double X, double Y) Camera => (_zoom, _camX, _camY);

    /// <summary>J9 A: a ring around <paramref name="id"/> for 0.6 s.</summary>
    public void Flash(Guid id)
    {
        _flash = id;
        _flashUntil = DateTime.UtcNow.AddSeconds(0.6);
        _flashTimer ??= new Avalonia.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(40), Avalonia.Threading.DispatcherPriority.Render, (_, _) =>
        {
            if (DateTime.UtcNow >= _flashUntil) { _flash = null; _flashTimer?.Stop(); }
            InvalidateVisual();
        });
        _flashTimer.Start();
        InvalidateVisual();
    }
    public bool IsFlashing => _flash is not null;

    /// <summary>Sets the note under the pointer (tests can call it too).</summary>
    public void SetHover(Guid? id)
    {
        if (_hover == id) return;
        _hover = id;
        InvalidateVisual();
        NodeHovered?.Invoke(id);
    }

    public double Zoom => _zoom;
    /// <summary>Nodes drawn in the last frame (tests / smoke).</summary>
    public int LastDrawnNodes { get; private set; }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SceneProperty && Scene is { } s && s.SetId != _fittedSet)
        {
            _fittedSet = s.SetId;
            _userMoved = false;
            _labels.Clear();
            FitAll();
        }
        else if (change.Property == SceneProperty && Scene is { Final: true } && !_userMoved)
        {
            FitAll();   // the picture spread out while settling; refit unless the user has moved it
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (!_userMoved) FitAll();
    }

    /// <summary>Whole picture on screen.</summary>
    public void FitAll()
    {
        var s = Scene;
        if (s is null || s.Nodes.Length == 0 || Bounds.Width < 2 || Bounds.Height < 2) { InvalidateVisual(); return; }
        double minX = s.X.Min(), maxX = s.X.Max(), minY = s.Y.Min(), maxY = s.Y.Max();
        double w = Math.Max(maxX - minX, 1), h = Math.Max(maxY - minY, 1);
        // room for titles (about 160 px wide) and the hint line at the bottom
        _zoom = Math.Clamp(Math.Min(Math.Max(Bounds.Width - 180, 40) / w, Math.Max(Bounds.Height - 90, 40) / h), 0.02, 4);
        _camX = (minX + maxX) / 2;
        _camY = (minY + maxY) / 2;
        InvalidateVisual();
    }

    /// <summary>Zoom by <paramref name="factor"/> keeping <paramref name="at"/> (screen point) in place.</summary>
    public void ZoomBy(double factor, Point? at = null)
    {
        var p = at ?? new Point(Bounds.Width / 2, Bounds.Height / 2);
        var before = ToWorld(p);
        _zoom = Math.Clamp(_zoom * factor, 0.02, 8);
        var after = ToWorld(p);
        _camX += before.X - after.X;
        _camY += before.Y - after.Y;
        _userMoved = true;
        InvalidateVisual();
    }

    public void PanBy(double dx, double dy)
    {
        _camX -= dx / _zoom;
        _camY -= dy / _zoom;
        _userMoved = true;
        InvalidateVisual();
    }

    private Point ToScreen(double x, double y) => new((x - _camX) * _zoom + Bounds.Width / 2, (y - _camY) * _zoom + Bounds.Height / 2);
    private Point ToWorld(Point p) => new((p.X - Bounds.Width / 2) / _zoom + _camX, (p.Y - Bounds.Height / 2) / _zoom + _camY);
    private static double Radius(GraphSceneNode n) => 4 + Math.Min(n.Degree, 12) * 0.5;

    private IBrush Brush(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var v) && v is IBrush b ? b : fallback;

    public override void Render(DrawingContext dc)
    {
        var bounds = new Rect(Bounds.Size);
        dc.FillRectangle(Brushes.Transparent, bounds);   // makes the whole area hit-testable
        var s = Scene;
        LastDrawnNodes = 0;
        if (s is null || s.Nodes.Length == 0) return;
        IBrush accent = Brush("NcAccent", Brushes.SteelBlue), text = Brush("NcText", Brushes.Black),
               border = Brush("NcBorder", Brushes.LightGray), page = Brush("NcPage", Brushes.White);
        var palette = Palette ?? GraphPalette.Empty;
        int focus = _hover is { } hid ? Array.FindIndex(s.Nodes, n => n.Id == hid) : -1;
        int selected = SelectedId is { } sid ? Array.FindIndex(s.Nodes, n => n.Id == sid) : -1;
        bool fading = focus >= 0;
        var hidden = new bool[s.Nodes.Length];
        for (int i = 0; i < s.Nodes.Length; i++) hidden[i] = palette.IsHidden(s.Nodes[i].Id);
        var view = bounds.Inflate(20);
        var neighbours = new HashSet<int>();
        var geometry = new StreamGeometry();
        var hot = new StreamGeometry();
        using (var g = geometry.Open())
        using (var h = hot.Open())
        {
            foreach (var (a, b) in s.Edges)
            {
                if (hidden[a] || hidden[b]) continue;
                var pa = ToScreen(s.X[a], s.Y[a]);
                var pb = ToScreen(s.X[b], s.Y[b]);
                if (!view.Intersects(new Rect(pa, pb).Normalize())) continue;
                bool isHot = a == focus || b == focus;
                if (isHot) { neighbours.Add(a == focus ? b : a); h.BeginFigure(pa, false); h.LineTo(pb); h.EndFigure(false); }
                else { g.BeginFigure(pa, false); g.LineTo(pb); g.EndFigure(false); }
            }
        }
        using (dc.PushOpacity(fading ? 0.25 : 1)) dc.DrawGeometry(null, new Pen(border, 1), geometry);
        dc.DrawGeometry(null, new Pen(accent, 2), hot);
        var visible = new List<int>();
        for (int i = 0; i < s.Nodes.Length; i++)
        {
            if (hidden[i]) continue;
            var p = ToScreen(s.X[i], s.Y[i]);
            if (view.Contains(p)) visible.Add(i);
        }
        LastDrawnNodes = visible.Count;
        // one geometry per group and state (normal / faded): 2,000 notes stay a few draw calls
        var groups = new Dictionary<(int Cat, bool Faded), StreamGeometry>();
        var contexts = new Dictionary<(int Cat, bool Faded), StreamGeometryContext>();
        foreach (int i in visible)
        {
            bool faded = fading && i != focus && !neighbours.Contains(i);
            int cat = palette.Of.TryGetValue(s.Nodes[i].Id, out int c) ? c : -1;
            var key = (cat, faded);
            if (!contexts.TryGetValue(key, out var ctx))
            {
                var geo = new StreamGeometry();
                groups[key] = geo;
                contexts[key] = ctx = geo.Open();
            }
            double r = Radius(s.Nodes[i]) * (i == focus ? 1.6 : 1);
            int shape = cat >= 0 ? palette.Items[cat].Shape : -1;
            AddShape(ctx, shape, ToScreen(s.X[i], s.Y[i]), r);
        }
        foreach (var ctx in contexts.Values) ctx.Dispose();
        foreach (var ((cat, faded), geo) in groups)
        {
            IBrush fill = cat >= 0 ? palette.Items[cat].Brush : Brush("NcMuted", Brushes.Gray);
            using (dc.PushOpacity(faded ? 0.25 : 1)) dc.DrawGeometry(fill, null, geo);
        }
        if (focus >= 0 && !hidden[focus])
        {
            var p = ToScreen(s.X[focus], s.Y[focus]);
            double r = Radius(s.Nodes[focus]) * 1.6 + 3;
            dc.DrawEllipse(null, new Pen(text, 2), p, r, r);
        }
        if (selected >= 0 && selected != focus && !hidden[selected])
        {
            var p = ToScreen(s.X[selected], s.Y[selected]);
            double r = Radius(s.Nodes[selected]) + 3;
            dc.DrawEllipse(null, new Pen(text, 1.5), p, r, r);
        }
        if (_flash is { } fid && Array.FindIndex(s.Nodes, n => n.Id == fid) is int fi and >= 0 && !hidden[fi])
        {
            double left = Math.Clamp((_flashUntil - DateTime.UtcNow).TotalSeconds / 0.6, 0, 1);
            var p = ToScreen(s.X[fi], s.Y[fi]);
            double r = Radius(s.Nodes[fi]) + 4 + (1 - left) * 18;
            using (dc.PushOpacity(left)) dc.DrawEllipse(null, new Pen(accent, 3), p, r, r);
        }
        bool allLabels = visible.Count <= LabelZoomNodes && _zoom >= 0.9;   // ~54 px between neighbours: room for titles
        foreach (int i in visible)
        {
            bool isFocus = i == focus, isNb = neighbours.Contains(i);
            if (fading && !isFocus && !isNb) continue;
            if (!allLabels && !isFocus && !isNb) continue;
            var key = (s.SetId, i, isFocus);
            if (!_labels.TryGetValue(key, out var ft))
            {
                string title = s.Nodes[i].Title.Length > 30 ? s.Nodes[i].Title[..30] + "…" : s.Nodes[i].Title;
                ft = new FormattedText(title, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface(Font, FontStyle.Normal, isFocus ? FontWeight.Bold : FontWeight.Normal), 12, text);
                _labels[key] = ft;
            }
            var p = ToScreen(s.X[i], s.Y[i]);
            double r = Radius(s.Nodes[i]) * (isFocus ? 1.6 : 1);
            var at = new Point(p.X - ft.Width / 2, p.Y + r + 2);
            dc.FillRectangle(page, new Rect(at, new Size(ft.Width, ft.Height)).Inflate(new Thickness(2, 0)), 3);
            dc.DrawText(ft, at);
        }
    }

    /// <summary>J3 A: the 10 shapes (0 circle, 1 square, 2 triangle, 3 diamond, 4 hexagon, 5 star, 6 triangle down,
    /// 7 pentagon, 8 plus, 9 octagon); -1 (other) is a circle.</summary>
    public static void AddShape(StreamGeometryContext g, int shape, Point c, double r)
    {
        void Poly(int n, double rot, double scale = 1.15)
        {
            double rr = r * scale;
            for (int k = 0; k < n; k++)
            {
                double a = rot + k * 2 * Math.PI / n;
                var q = new Point(c.X + rr * Math.Cos(a), c.Y + rr * Math.Sin(a));
                if (k == 0) g.BeginFigure(q, true); else g.LineTo(q);
            }
            g.EndFigure(true);
        }
        switch (shape)
        {
            case 1: { double h = r * 0.9; g.BeginFigure(new Point(c.X - h, c.Y - h), true); g.LineTo(new Point(c.X + h, c.Y - h)); g.LineTo(new Point(c.X + h, c.Y + h)); g.LineTo(new Point(c.X - h, c.Y + h)); g.EndFigure(true); break; }
            case 2: Poly(3, -Math.PI / 2, 1.3); break;
            case 3: Poly(4, -Math.PI / 2, 1.25); break;
            case 4: Poly(6, 0); break;
            case 5:
                {
                    for (int k = 0; k < 10; k++)
                    {
                        double a = -Math.PI / 2 + k * Math.PI / 5, rr = k % 2 == 0 ? r * 1.4 : r * 0.6;
                        var q = new Point(c.X + rr * Math.Cos(a), c.Y + rr * Math.Sin(a));
                        if (k == 0) g.BeginFigure(q, true); else g.LineTo(q);
                    }
                    g.EndFigure(true);
                    break;
                }
            case 6: Poly(3, Math.PI / 2, 1.3); break;
            case 7: Poly(5, -Math.PI / 2, 1.2); break;
            case 8:
                {
                    double w = r * 0.45, l = r * 1.2;
                    Point[] pts = [new(c.X - w, c.Y - l), new(c.X + w, c.Y - l), new(c.X + w, c.Y - w), new(c.X + l, c.Y - w), new(c.X + l, c.Y + w), new(c.X + w, c.Y + w),
                                   new(c.X + w, c.Y + l), new(c.X - w, c.Y + l), new(c.X - w, c.Y + w), new(c.X - l, c.Y + w), new(c.X - l, c.Y - w), new(c.X - w, c.Y - w)];
                    g.BeginFigure(pts[0], true);
                    foreach (var q in pts.Skip(1)) g.LineTo(q);
                    g.EndFigure(true);
                    break;
                }
            case 9: Poly(8, Math.PI / 8, 1.08); break;
            default:
                g.BeginFigure(new Point(c.X + r, c.Y), true);
                g.ArcTo(new Point(c.X - r, c.Y), new Size(r, r), 0, false, SweepDirection.Clockwise);
                g.ArcTo(new Point(c.X + r, c.Y), new Size(r, r), 0, false, SweepDirection.Clockwise);
                g.EndFigure(true);
                break;
        }
    }

    /// <summary>The node under a screen point (within its radius + 4 px), or null.</summary>
    public Guid? HitTest(Point p)
    {
        var s = Scene;
        if (s is null) return null;
        int best = -1;
        double bestD = double.MaxValue;
        var palette = Palette;
        for (int i = 0; i < s.Nodes.Length; i++)
        {
            if (palette?.IsHidden(s.Nodes[i].Id) == true) continue;
            var q = ToScreen(s.X[i], s.Y[i]);
            double d = (q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y);
            double r = Radius(s.Nodes[i]) + 4;
            if (d <= r * r && d < bestD) { best = i; bestD = d; }
        }
        return best >= 0 ? s.Nodes[best].Id : null;
    }

    /// <summary>Screen point of a node (tests / smoke).</summary>
    public Point? ScreenPointOf(Guid id)
    {
        var s = Scene;
        if (s is null) return null;
        int i = Array.FindIndex(s.Nodes, n => n.Id == id);
        return i < 0 ? null : ToScreen(s.X[i], s.Y[i]);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var pt = e.GetCurrentPoint(this);
        if (pt.Properties.IsRightButtonPressed)
        {
            Focus();
            if (HitTest(pt.Position) is { } menuId) { SetHover(menuId); NodeContext?.Invoke(menuId, pt.Position); }
            e.Handled = true;
            return;
        }
        if (!pt.Properties.IsLeftButtonPressed) return;
        Focus();
        _press = _last = pt.Position;
        _dragging = false;
        e.Handled = true;          // S6.83j I7 A: one click opens (on release), so no double click here
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_press is not { } start) { SetHover(HitTest(e.GetPosition(this))); return; }
        var p = e.GetPosition(this);
        if (!_dragging && Math.Abs(p.X - start.X) + Math.Abs(p.Y - start.Y) > 4) _dragging = true;
        if (_dragging) PanBy(p.X - _last.X, p.Y - _last.Y);
        _last = p;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_press is null) return;
        if (!_dragging)
        {
            var id = HitTest(e.GetPosition(this));
            NodeClicked?.Invoke(id);
            if (id is { } open) NodeActivated?.Invoke(open);
        }
        _press = null;
        _dragging = false;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_press is null) SetHover(null);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        ZoomBy(e.Delta.Y > 0 ? 1.2 : 1 / 1.2, e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.Key)
        {
            case Key.OemPlus or Key.Add: ZoomBy(1.2); break;
            case Key.OemMinus or Key.Subtract: ZoomBy(1 / 1.2); break;
            case Key.Left: PanBy(40, 0); break;
            case Key.Right: PanBy(-40, 0); break;
            case Key.Up: PanBy(0, 40); break;
            case Key.Down: PanBy(0, -40); break;
            case Key.Home: _userMoved = false; FitAll(); break;
            default: return;
        }
        e.Handled = true;
    }
}
