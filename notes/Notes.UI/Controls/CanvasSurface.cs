using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using DuplexScanPDF.Notes.Canvas;
using DuplexScanPDF.Notes.UI.ViewModels;

namespace DuplexScanPDF.Notes.UI.Controls;

/// <summary>NC N5: draws a whiteboard (<see cref="CanvasViewModel"/>). Everything is drawn in board coordinates
/// under one transform, and only cards inside the visible area are drawn (N5 ④: 500 cards stay smooth).
/// Mouse: wheel = zoom at the pointer; drag a card = move the selection (one undo step on release); drag empty
/// space = pan; Shift+drag = box select; Ctrl+click = add/remove; double click = open the note / edit the text.
/// Keys: Delete, Ctrl+Z / Ctrl+Y, Ctrl+A, Ctrl+S, arrows (move the selection, or pan), + / −, Home.</summary>
public sealed class CanvasSurface : Control
{
    public static readonly StyledProperty<CanvasViewModel?> BoardProperty =
        AvaloniaProperty.Register<CanvasSurface, CanvasViewModel?>(nameof(Board));

    private static readonly FontFamily Font = new("Microsoft JhengHei UI, Microsoft JhengHei, PingFang TC, Noto Sans CJK TC, sans-serif");
    private const double PlainZoom = 0.35;   // below this, cards are plain boxes (no text)

    private enum Gesture { None, Pan, Move, Box }
    private double _zoom = 1, _camX, _camY;
    private CanvasViewModel? _hooked;
    private Gesture _gesture;
    private Point _press, _last;
    private bool _moved, _additive;
    private double _dragDx, _dragDy;
    private HashSet<string> _moving = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Id, string Text, double W, bool Bold, double Size), FormattedText> _texts = [];

    static CanvasSurface()
    {
        AffectsRender<CanvasSurface>(BoardProperty);
        FocusableProperty.OverrideDefaultValue<CanvasSurface>(true);
        ClipToBoundsProperty.OverrideDefaultValue<CanvasSurface>(true);
    }

    public CanvasViewModel? Board { get => GetValue(BoardProperty); set => SetValue(BoardProperty, value); }
    public double Zoom => _zoom;
    /// <summary>Cards drawn in the last frame (tests / smoke).</summary>
    public int LastDrawnNodes { get; private set; }
    public int LastDrawnEdges { get; private set; }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != BoardProperty) return;
        if (_hooked is not null) _hooked.Changed -= OnBoardChanged;
        _hooked = Board;
        if (_hooked is not null) _hooked.Changed += OnBoardChanged;
        _texts.Clear();
        FitAll();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_hooked is not null) _hooked.Changed -= OnBoardChanged;
        _hooked = null;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_hooked is null && Board is { } b) { _hooked = b; b.Changed += OnBoardChanged; }
    }

    private void OnBoardChanged()
    {
        if (_texts.Count > 4000) _texts.Clear();
        InvalidateVisual();
    }

    private bool _fitted;
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (!_fitted) FitAll();
    }

    // ------------------------------------------------------------ camera
    public void FitAll()
    {
        var nodes = Board?.Session.Document.Nodes;
        if (nodes is null || Bounds.Width < 2 || Bounds.Height < 2) { InvalidateVisual(); return; }
        _fitted = true;
        if (nodes.Count == 0) { _zoom = 1; _camX = Bounds.Width / 2 - 40; _camY = Bounds.Height / 2 - 40; InvalidateVisual(); return; }
        double l = nodes.Min(n => n.X), r = nodes.Max(n => n.X + n.W), t = nodes.Min(n => n.Y), b = nodes.Max(n => n.Y + n.H);
        _zoom = Math.Clamp(Math.Min((Bounds.Width - 40) / Math.Max(r - l, 1), (Bounds.Height - 40) / Math.Max(b - t, 1)), 0.03, 1.5);
        _camX = (l + r) / 2; _camY = (t + b) / 2;
        InvalidateVisual();
    }

    public void ZoomBy(double factor, Point? at = null)
    {
        var p = at ?? new Point(Bounds.Width / 2, Bounds.Height / 2);
        var before = ToWorld(p);
        _zoom = Math.Clamp(_zoom * factor, 0.03, 6);
        var after = ToWorld(p);
        _camX += before.X - after.X; _camY += before.Y - after.Y;
        InvalidateVisual();
    }

    public void PanBy(double dx, double dy)
    {
        _camX -= dx / _zoom; _camY -= dy / _zoom;
        InvalidateVisual();
    }

    public Point ToScreen(double x, double y) => new((x - _camX) * _zoom + Bounds.Width / 2, (y - _camY) * _zoom + Bounds.Height / 2);
    public Point ToWorld(Point p) => new((p.X - Bounds.Width / 2) / _zoom + _camX, (p.Y - Bounds.Height / 2) / _zoom + _camY);

    /// <summary>Screen point of a card's centre (tests / smoke).</summary>
    public Point? ScreenPointOf(string id) =>
        Board?.Session.Node(id) is { } n ? ToScreen(n.X + n.W / 2, n.Y + n.H / 2) : null;

    // ------------------------------------------------------------ drawing
    private IBrush Brush(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var v) && v is IBrush b ? b : fallback;

    private static Color? ParseColor(string? c) => c is not null && Color.TryParse(c, out var col) ? col : null;

    private FormattedText Text(string id, string text, double width, bool bold, double size, IBrush brush)
    {
        var key = (id, text, width, bold, size);
        if (_texts.TryGetValue(key, out var ft)) return ft;
        string shown = text.Length > 600 ? text[..600] + "…" : text;
        ft = new FormattedText(shown, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(Font, FontStyle.Normal, bold ? FontWeight.Bold : FontWeight.Normal), size, brush)
        { MaxTextWidth = Math.Max(width, 10), Trimming = TextTrimming.CharacterEllipsis };
        _texts[key] = ft;
        return ft;
    }

    private Rect Box(CanvasNode n) =>
        _moving.Contains(n.Id) ? new Rect(n.X + _dragDx, n.Y + _dragDy, n.W, n.H) : new Rect(n.X, n.Y, n.W, n.H);

    public override void Render(DrawingContext dc)
    {
        var bounds = new Rect(Bounds.Size);
        IBrush pageBg = Brush("NcBar", Brushes.WhiteSmoke);
        dc.FillRectangle(pageBg, bounds);
        LastDrawnNodes = 0; LastDrawnEdges = 0;
        var vm = Board;
        if (vm is null) return;
        var doc = vm.Session.Document;
        IBrush accent = Brush("NcAccent", Brushes.SteelBlue), text = Brush("NcText", Brushes.Black), muted = Brush("NcMuted", Brushes.Gray),
               border = Brush("NcBorder", Brushes.LightGray), card = Brush("NcPage", Brushes.White), warn = Brush("NcWarn", Brushes.DarkOrange),
               soft = Brush("NcAccentSoft", Brushes.AliceBlue);
        double px = 1 / _zoom;   // one screen pixel in board units
        var tl = ToWorld(new Point(0, 0));
        var view = new Rect(tl, ToWorld(new Point(Bounds.Width, Bounds.Height))).Inflate(20 * px);
        bool plain = _zoom < PlainZoom;
        var selPen = new Pen(accent, 3 * px);
        var cardPen = new Pen(border, 1 * px);
        var warnPen = new Pen(warn, 2 * px, new DashStyle([4, 3], 0));
        var edgePen = new Pen(muted, 1.5 * px);
        var hotEdgePen = new Pen(accent, 2.5 * px);
        var centre = Matrix.CreateTranslation(-_camX, -_camY) * Matrix.CreateScale(_zoom, _zoom) * Matrix.CreateTranslation(Bounds.Width / 2, Bounds.Height / 2);

        using (dc.PushTransform(centre))
        {
            var visible = new List<CanvasNode>();
            var boxes = new Dictionary<string, Rect>(doc.Nodes.Count, StringComparer.Ordinal);
            foreach (var n in doc.Nodes)
            {
                var r = Box(n);
                boxes[n.Id] = r;
                if (view.Intersects(r)) visible.Add(n);
            }
            // groups first (they sit behind their cards)
            foreach (var n in visible.Where(n => n.Kind == "group"))
            {
                var r = boxes[n.Id];
                var col = ParseColor(n.Color) ?? Color.FromRgb(0x4A, 0x7B, 0xD0);
                dc.DrawRectangle(new SolidColorBrush(col, 0.08), new Pen(new SolidColorBrush(col), 2 * px), r, 8, 8);
                if (vm.Selected.Contains(n.Id)) dc.DrawRectangle(null, selPen, r.Inflate(3 * px), 8, 8);
                if (!plain && n.Label is { Length: > 0 } label)
                {
                    var ft = Text(n.Id, label, Math.Max(r.Width - 16, 20), true, 16, new SolidColorBrush(col));
                    dc.DrawText(ft, new Point(r.X + 10, r.Y + 8));
                }
            }
            // lines
            var lines = new StreamGeometry();
            var hotLines = new StreamGeometry();
            var labels = new List<(Point At, CanvasEdge Edge)>();
            using (var g = lines.Open())
            using (var h = hotLines.Open())
            {
                foreach (var e in doc.Edges)
                {
                    if (!boxes.TryGetValue(e.From, out var a) || !boxes.TryGetValue(e.To, out var b)) continue;
                    if (!view.Intersects(a.Union(b))) continue;
                    var pa = Edge(a, b.Center); var pb = Edge(b, a.Center);
                    bool hot = vm.Selected.Contains(e.From) || vm.Selected.Contains(e.To) || vm.Selected.Contains(e.Id);
                    var geo = hot ? h : g;
                    geo.BeginFigure(pa, false); geo.LineTo(pb); geo.EndFigure(false);
                    if (e.Arrow is "end" or "both") Arrow(geo, pa, pb, px);
                    if (e.Arrow == "both") Arrow(geo, pb, pa, px);
                    if (e.Label is { Length: > 0 } && !plain) labels.Add((new Point((pa.X + pb.X) / 2, (pa.Y + pb.Y) / 2), e));
                    LastDrawnEdges++;
                }
            }
            dc.DrawGeometry(null, edgePen, lines);
            dc.DrawGeometry(null, hotEdgePen, hotLines);
            foreach (var (at, e) in labels)
            {
                var ft = Text(e.Id, e.Label!, 200, false, 13, muted);
                var r = new Rect(at.X - ft.Width / 2 - 4, at.Y - ft.Height / 2, ft.Width + 8, ft.Height);
                dc.FillRectangle(pageBg, r, 4);
                dc.DrawText(ft, r.TopLeft + new Vector(4, 0));
            }
            // cards
            foreach (var n in visible)
            {
                if (n.Kind == "group") continue;
                var r = boxes[n.Id];
                vm.Info.TryGetValue(n.Id, out var info);
                bool problem = info is { Problem.Length: > 0 };
                var fill = ParseColor(n.Color) is { } c ? new SolidColorBrush(c, 0.18) : (IBrush)card;
                dc.DrawRectangle(n.Kind == "text" && n.Color is null ? soft : fill, problem ? warnPen : cardPen, r, 6, 6);
                if (vm.Selected.Contains(n.Id)) dc.DrawRectangle(null, selPen, r.Inflate(3 * px), 7, 7);
                LastDrawnNodes++;
                if (plain)
                {
                    // far out: no text, but pictures stay (they are what you look for on a big board)
                    if (n.Kind == "pdfPage" && info?.Picture?.PdfBitmap() is { } pb) dc.DrawImage(pb, Fit(pb.Size, r.Deflate(4 * px)));
                    else if (n.Kind == "image" && info?.Image is { } ib) dc.DrawImage(ib, Fit(ib.Size, r.Deflate(4 * px)));
                    continue;
                }
                DrawCard(dc, n, r, info, text, muted, warn);
            }
            LastDrawnNodes += visible.Count(n => n.Kind == "group");
            if (_gesture == Gesture.Box && _moved)
            {
                var a = ToWorld(_press); var b = ToWorld(_last);
                dc.DrawRectangle(new SolidColorBrush(Colors.SteelBlue, 0.12), new Pen(accent, 1 * px), new Rect(a, b).Normalize());
            }
        }
        if (doc.Nodes.Count == 0)
        {
            var hint = new FormattedText(vm.EmptyText,
                CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(Font), 14, muted) { MaxTextWidth = Math.Max(Bounds.Width - 40, 100) };
            dc.DrawText(hint, new Point(20, 20));
        }
    }

    private void DrawCard(DrawingContext dc, CanvasNode n, Rect r, CanvasCardInfo? info, IBrush text, IBrush muted, IBrush warn)
    {
        var inner = r.Deflate(10);
        using var clip = dc.PushClip(r);
        switch (n.Kind)
        {
            case "text":
                dc.DrawText(Text(n.Id, n.Text ?? "", inner.Width, false, 15, text), inner.TopLeft);
                break;
            case "note":
            {
                var title = Text(n.Id + ":t", "📝 " + (info is null ? Board!.NoteCardFallback : Board!.CardTitle(n.Id, info)), inner.Width, true, 16, text);
                dc.DrawText(title, inner.TopLeft);
                double y = inner.Y + title.Height + 6;
                if (info is { Problem.Length: > 0 }) { var p = Text(n.Id + ":p", Board!.CardProblem(n.Id, info), inner.Width, false, 13, warn); dc.DrawText(p, new Point(inner.X, y)); y += p.Height + 4; }
                if (info is { Body.Length: > 0 }) dc.DrawText(Text(n.Id + ":b", info.Body, inner.Width, false, 13, muted), new Point(inner.X, y));
                break;
            }
            case "pdfPage":
            {
                var caption = Text(n.Id + ":t", info is null ? Board!.PdfCardFallback : Board!.CardTitle(n.Id, info), inner.Width, false, 12, muted);
                var pic = new Rect(r.X + 4, r.Y + 4, r.Width - 8, Math.Max(r.Height - caption.Height - 12, 4));
                if (info?.Picture?.PdfBitmap() is { } bmp) dc.DrawImage(bmp, Fit(bmp.Size, pic));
                else if (info is { Problem.Length: > 0 }) dc.DrawText(Text(n.Id + ":p", "⚠ " + Board!.CardProblem(n.Id, info), inner.Width, false, 13, warn), inner.TopLeft);
                else dc.DrawText(Text(n.Id + ":w", Board!.PreparingPageText, inner.Width, false, 13, muted), inner.TopLeft);
                dc.DrawText(caption, new Point(inner.X, r.Bottom - caption.Height - 4));
                break;
            }
            case "image":
                if (info?.Image is { } img) dc.DrawImage(img, Fit(img.Size, r.Deflate(4)));
                else dc.DrawText(Text(n.Id + ":w", info is { Problem.Length: > 0 } ? "⚠ " + Board!.CardProblem(n.Id, info) : Board!.ImageCardFallback, inner.Width, false, 13, muted), inner.TopLeft);
                break;
        }
    }

    private static Rect Fit(Size picture, Rect into)
    {
        if (picture.Width <= 0 || picture.Height <= 0) return into;
        double s = Math.Min(into.Width / picture.Width, into.Height / picture.Height);
        double w = picture.Width * s, h = picture.Height * s;
        return new Rect(into.X + (into.Width - w) / 2, into.Y + (into.Height - h) / 2, w, h);
    }

    /// <summary>Where the line from the card's centre towards <paramref name="toward"/> leaves the card.</summary>
    private static Point Edge(Rect r, Point toward)
    {
        var c = r.Center;
        double dx = toward.X - c.X, dy = toward.Y - c.Y;
        if (Math.Abs(dx) < 1e-9 && Math.Abs(dy) < 1e-9) return c;
        double sx = Math.Abs(dx) > 1e-9 ? r.Width / 2 / Math.Abs(dx) : double.MaxValue;
        double sy = Math.Abs(dy) > 1e-9 ? r.Height / 2 / Math.Abs(dy) : double.MaxValue;
        double s = Math.Min(Math.Min(sx, sy), 1);
        return new Point(c.X + dx * s, c.Y + dy * s);
    }

    private static void Arrow(StreamGeometryContext g, Point from, Point to, double px)
    {
        double dx = to.X - from.X, dy = to.Y - from.Y, len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-6) return;
        dx /= len; dy /= len;
        double size = 12 * px;
        var a = new Point(to.X - dx * size - dy * size * 0.5, to.Y - dy * size + dx * size * 0.5);
        var b = new Point(to.X - dx * size + dy * size * 0.5, to.Y - dy * size - dx * size * 0.5);
        g.BeginFigure(a, false); g.LineTo(to); g.LineTo(b); g.EndFigure(false);
    }

    // ------------------------------------------------------------ hit testing and gestures
    /// <summary>The card under a screen point: cards before groups, the one drawn last first.</summary>
    public string? HitTest(Point screen)
    {
        var doc = Board?.Session.Document;
        if (doc is null) return null;
        var w = ToWorld(screen);
        for (int i = doc.Nodes.Count - 1; i >= 0; i--)
        {
            var n = doc.Nodes[i];
            if (n.Kind != "group" && Box(n).Contains(w)) return n.Id;
        }
        for (int i = doc.Nodes.Count - 1; i >= 0; i--)
        {
            var n = doc.Nodes[i];
            if (n.Kind == "group" && Box(n).Contains(w)) return n.Id;
        }
        return null;
    }

    private void BeginMove()
    {
        var vm = Board!;
        _moving = new HashSet<string>(vm.Selected, StringComparer.Ordinal);
        foreach (var id in vm.Selected.ToList())
            if (vm.Session.Node(id) is { Kind: "group" }) foreach (var m in vm.Session.Members(id)) _moving.Add(m);
        _dragDx = _dragDy = 0;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var vm = Board;
        var pt = e.GetCurrentPoint(this);
        if (vm is null || !pt.Properties.IsLeftButtonPressed) return;
        Focus();
        _press = _last = pt.Position;
        _moved = false;
        var hit = HitTest(pt.Position);
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control), shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (e.ClickCount == 2 && hit is not null) { _gesture = Gesture.None; vm.Activate(hit); e.Handled = true; return; }
        if (shift && hit is null) { _gesture = Gesture.Box; _additive = ctrl; }
        else if (hit is not null)
        {
            if (ctrl) { vm.Toggle(hit); _gesture = Gesture.None; }
            else
            {
                if (!vm.Selected.Contains(hit)) vm.Select([hit], add: shift);
                _gesture = vm.IsReadOnly ? Gesture.Pan : Gesture.Move;
                if (_gesture == Gesture.Move) BeginMove();
            }
        }
        else _gesture = Gesture.Pan;
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_gesture == Gesture.None) return;
        var p = e.GetPosition(this);
        if (!_moved && Math.Abs(p.X - _press.X) + Math.Abs(p.Y - _press.Y) > 4) _moved = true;
        if (!_moved) return;
        switch (_gesture)
        {
            case Gesture.Pan: PanBy(p.X - _last.X, p.Y - _last.Y); break;
            case Gesture.Move: _dragDx = (p.X - _press.X) / _zoom; _dragDy = (p.Y - _press.Y) / _zoom; InvalidateVisual(); break;
            case Gesture.Box: InvalidateVisual(); break;
        }
        _last = p;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var vm = Board;
        var g = _gesture;
        _gesture = Gesture.None;
        if (vm is null || g == Gesture.None) return;
        _last = e.GetPosition(this);
        switch (g)
        {
            case Gesture.Pan when !_moved: vm.Select([]); break;
            case Gesture.Move when _moved:
                double dx = Math.Round(_dragDx), dy = Math.Round(_dragDy);
                _moving.Clear(); _dragDx = _dragDy = 0;
                vm.MoveSelected(dx, dy);
                break;
            case Gesture.Box when _moved:
                var a = ToWorld(_press); var b = ToWorld(_last);
                vm.SelectRect(a.X, a.Y, b.X, b.Y, _additive);
                break;
        }
        _moving.Clear(); _dragDx = _dragDy = 0;
        InvalidateVisual();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _gesture = Gesture.None; _moving.Clear(); _dragDx = _dragDy = 0;
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        ZoomBy(e.Delta.Y > 0 ? 1.15 : 1 / 1.15, e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var vm = Board;
        if (vm is null) return;
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        bool sel = vm.Selected.Count > 0 && !vm.IsReadOnly;
        double step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 50 : 10;
        switch (e.Key)
        {
            case Key.Z when ctrl: Run(vm.UndoCommand); break;
            case Key.Y when ctrl: Run(vm.RedoCommand); break;
            case Key.S when ctrl: Run(vm.SaveCommand); break;
            case Key.A when ctrl: vm.SelectAll(); break;
            case Key.Delete or Key.Back: Run(vm.DeleteCommand); break;
            case Key.Escape: vm.Select([]); break;
            case Key.OemPlus or Key.Add: ZoomBy(1.2); break;
            case Key.OemMinus or Key.Subtract: ZoomBy(1 / 1.2); break;
            case Key.Home: FitAll(); break;
            case Key.Left: if (sel) vm.Nudge(-step, 0); else PanBy(40, 0); break;
            case Key.Right: if (sel) vm.Nudge(step, 0); else PanBy(-40, 0); break;
            case Key.Up: if (sel) vm.Nudge(0, -step); else PanBy(0, 40); break;
            case Key.Down: if (sel) vm.Nudge(0, step); else PanBy(0, -40); break;
            default: return;
        }
        e.Handled = true;
    }

    private static void Run(RelayCommand c)
    {
        if (c.CanExecute(null)) c.Execute(null);
    }
}
