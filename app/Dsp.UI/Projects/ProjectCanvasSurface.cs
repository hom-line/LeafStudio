using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using DuplexScanPDF.Notes.UI.Controls;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Explorer;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>VW1 (C2, C4, C6, C8 A): draws a <see cref="CanvasLayout"/>. It uses the camera the whiteboard and the note graph
/// share (<see cref="BoardCamera"/>) and draws only the cards and lines on screen.
/// <para>C4 A: a card is a rounded box with the kind's picture, the name (… when too long) and a short line (a folder's count, a
/// file's size and date); its border and its line have its project folder's colour; lines are curves from the right side of a
/// card to the left side of what is in it. Below <see cref="DotHeight"/> screen pixels a card is only a box of colour.</para>
/// <para>VW2a (D2, D3 A): a big card (<see cref="ProjectCanvas.BigH"/> high) shows its picture (<see cref="Picture"/>) or its first
/// lines (<see cref="FirstLines"/>) above its name; a small card at least <see cref="PictureHeight"/> pixels high shows a small
/// picture in place of its kind's. D6 A, D5 A and 聚焦此資料夾: cards can be faded (<see cref="SetFaded"/>), lit (<see cref="SetLit"/>)
/// or the canvas focused on one folder (<see cref="FocusOn"/>). D8 A: Ctrl+click adds or takes away a card, Shift+drag chooses the
/// cards in a box, Ctrl+A all on screen, Esc none.</para>
/// <para>Mouse: wheel = zoom at the pointer; drag a card = move it and what is under it (one step on release, <see cref="Moved"/>);
/// drag empty space = pan; double click = <see cref="Activated"/>; right click = <see cref="Context"/>. Keys (C8 A): arrows go to
/// the nearest card that way (pan when none is chosen), Enter = <see cref="Activated"/>, Space = <see cref="Hovered"/> of the
/// chosen card, + / −, Home = 全部顯示, Ctrl+Z / Ctrl+Y = <see cref="UndoAsked"/> / <see cref="RedoAsked"/>, Ctrl+F =
/// <see cref="FindAsked"/>, Esc = <see cref="EscapeAsked"/>.</para></summary>
public sealed class ProjectCanvasSurface : Control
{
    public const double DotHeight = 8;
    /// <summary>VW2a (D2 A): a small card this many pixels high (or more) shows a small picture.</summary>
    public const double PictureHeight = 60;
    public const double FadedOpacity = 0.22;
    /// <summary>The project folders' colours, in turn.</summary>
    public static readonly Color[] RootColors =
        [Color.Parse("#2F7FD8"), Color.Parse("#D9A032"), Color.Parse("#3FA36B"), Color.Parse("#C2508A"), Color.Parse("#7E62C8"), Color.Parse("#E07A3A"), Color.Parse("#2A9D9F"), Color.Parse("#8A8F98")];
    private static readonly Color Plain = Color.Parse("#8A8F98");
    private static readonly FontFamily Font = new("Microsoft JhengHei UI, Microsoft JhengHei, PingFang TC, Noto Sans CJK TC, sans-serif");
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Microsoft JhengHei UI, monospace");

    private readonly BoardCamera _cam = new(0.02, 4);
    private CanvasLayout? _layout;
    private bool _lines = true, _fitted;
    private int _selected = -1, _hover = -1, _flash = -1;
    private readonly HashSet<int> _chosen = [];
    private bool[]? _faded, _lit;
    private HashSet<int>? _focus;
    private DispatcherTimer? _flashTimer;
    private int _flashTicks;
    private enum Gesture { None, Pan, Move, Box, Dot }
    /// <summary>VW2b (D9, D11 A): the card under a drag that takes it (−1: none), and the words beside it.</summary>
    private int _dropOn = -1;
    private string? _dropText;
    /// <summary>VW2b (D10 A): the small dot on a folder card's right side: how far out it is pulled.</summary>
    public const double DotSize = 12, DotPull = 24;
    private Gesture _gesture;
    private Point _press, _last;
    private int _pressed = -1;
    private bool _moved;
    private HashSet<int> _moving = [];
    private double _dragDx, _dragDy;
    private bool _quick;
    private readonly DispatcherTimer _settle;
    private readonly Dictionary<(int Card, string Text, int Style), FormattedText> _texts = [];

    public ProjectCanvasSurface()
    {
        Focusable = true;
        ClipToBounds = true;
        // C4 / spec 4: while zooming, panning or dragging the lines are straight; the curves come back once it stops
        _settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _settle.Tick += (_, _) => { _settle.Stop(); _quick = false; InvalidateVisual(); ViewChanged?.Invoke(); };
    }

    /// <summary>A card was double clicked, or Enter pressed on it.</summary>
    public event Action<int>? Activated;
    /// <summary>A right click on a card (screen point).</summary>
    public event Action<int, Point>? Context;
    /// <summary>The pointer rests on a card (−1: none), or Space on the chosen one.</summary>
    public event Action<int>? Hovered;
    /// <summary>Cards were dragged (the ones dragged, not what is under them) by board units.</summary>
    public event Action<IReadOnlyList<int>, double, double>? Moved;
    public event Action? UndoAsked, RedoAsked;
    /// <summary>VW2a: Ctrl+F (D5 A) and Esc (the search, the focus, the chosen cards).</summary>
    public event Action? FindAsked, EscapeAsked;
    /// <summary>The camera stopped moving (to save where you are, to make the pictures on screen).</summary>
    public event Action? ViewChanged;
    /// <summary>The chosen cards changed.</summary>
    public event Action? ChosenChanged;
    /// <summary>VW2b (D11, D13 A): cards dragged onto a card that takes them (a folder: moved there; a topic: put in it).</summary>
    public event Action<IReadOnlyList<int>, int>? MovedOnto;
    /// <summary>VW2b (D10 A): the small dot of a folder card was pulled out: a new folder in it.</summary>
    public event Action<int>? DotPulled;
    /// <summary>VW2b: F2 (改名) and Delete (Shift: 永久刪除) on the chosen card.</summary>
    public event Action<int>? RenameAsked;
    public event Action<bool>? DeleteAsked;

    /// <summary>VW2b (D9, D11 A): what a card under a drag of the cards would take (null: it takes nothing, it is not lit).</summary>
    public Func<int, IReadOnlyList<int>, string?> DropText { get; set; } = (_, _) => null;
    /// <summary>VW2b (D10 A): whether a card has the small dot (a folder that can take a new one).</summary>
    public Func<int, bool> HasDot { get; set; } = _ => false;
    /// <summary>VW2b (D14 A): the words of a reference's badge and of a changed original's mark.</summary>
    public string RefBadge { get; set; } = "引用";
    public string StaleMark { get; set; } = "● 原件已更新";
    /// <summary>The card a drag would drop on (−1: none) and its words (tests).</summary>
    public int DropOn => _dropOn;
    public string? DropWords => _dropText;
    /// <summary>Topic lines drawn in the last frame (tests).</summary>
    public int LastDrawnTopicLines { get; private set; }

    public CanvasLayout? Layout => _layout;
    public bool Lines => _lines;
    public int Selected => _selected;
    /// <summary>D8 A: the chosen cards (the last chosen is <see cref="Selected"/>).</summary>
    public IReadOnlySet<int> Chosen => _chosen;
    public bool IsFlashing => _flash >= 0;
    public bool Focused => _focus is not null;
    public (double Zoom, double X, double Y) Camera => (_cam.Zoom, _cam.X, _cam.Y);
    public double Zoom => _cam.Zoom;
    /// <summary>What is on screen, in board units.</summary>
    public Rect ViewRect => _cam.View(Bounds.Size);
    /// <summary>Cards and lines drawn in the last frame (tests).</summary>
    public int LastDrawnCards { get; private set; }
    public int LastDrawnLines { get; private set; }
    public bool LastDrewCurves { get; private set; }
    /// <summary>Pictures drawn in the last frame (tests).</summary>
    public int LastDrawnPictures { get; private set; }
    /// <summary>Faded cards drawn in the last frame (tests).</summary>
    public int LastDrawnFaded { get; private set; }

    /// <summary>A new layout. <paramref name="keepCamera"/>: stay where you are (the same project); else 全部顯示, or the saved view.</summary>
    public void Show(CanvasLayout? layout, bool keepCamera, (double Zoom, double X, double Y)? saved = null)
    {
        var old = _layout;
        string? Key(int i) => old is not null && i >= 0 && i < old.Cards.Count ? old.Cards[i].Key : null;
        string? chosen = Key(_selected);
        var chosenKeys = _chosen.Select(Key).OfType<string>().ToList();
        var focusKey = _focus is not null ? _focusKey : null;
        _layout = layout;
        _texts.Clear();
        _moving = [];
        _selected = chosen is not null && layout is not null ? layout.IndexOf(chosen) : -1;
        _chosen.Clear();
        if (layout is not null)
            foreach (var k in chosenKeys)
                if (layout.IndexOf(k) is >= 0 and var at) _chosen.Add(at);
        if (_selected >= 0) _chosen.Add(_selected);
        _faded = _lit = null;
        _focus = focusKey is not null && layout?.IndexOf(focusKey) is >= 0 and var f ? layout.Below(f) : null;
        _hover = -1;
        _flash = -1;
        if (!keepCamera)
        {
            if (saved is { } v) { _cam.Set(v.Zoom, v.X, v.Y); _fitted = true; }
            else FitAll();
        }
        InvalidateVisual();
    }

    private string? _focusKey;

    public void SetLines(bool on)
    {
        _lines = on;
        InvalidateVisual();
    }

    public void SetCamera(double zoom, double x, double y)
    {
        _cam.Set(zoom, x, y);
        _fitted = true;
        InvalidateVisual();
    }

    /// <summary>D6 A, D5 A: the cards drawn faded (null: none). The array is the layout's length.</summary>
    public void SetFaded(bool[]? faded)
    {
        _faded = faded is not null && _layout is not null && faded.Length == _layout.Cards.Count ? faded : null;
        InvalidateVisual();
    }

    /// <summary>D5 A: the cards that match the search, drawn with a ring (null: none).</summary>
    public void SetLit(bool[]? lit)
    {
        _lit = lit is not null && _layout is not null && lit.Length == _layout.Cards.Count ? lit : null;
        InvalidateVisual();
    }

    /// <summary>聚焦此資料夾 (spec 3): only this folder and what is under it stay bright; the camera goes to it. −1: back.</summary>
    public void FocusOn(int card)
    {
        if (_layout is not { } l || card < 0 || card >= l.Cards.Count)
        {
            _focus = null;
            _focusKey = null;
            InvalidateVisual();
            return;
        }
        _focus = l.Below(card);
        _focusKey = l.Cards[card].Key;
        if (Bounds.Width >= 2)
        {
            var (left, top, right, bottom) = l.Extent(_focus);
            _cam.Fit(left, top, right, bottom, Bounds.Size, 40, 40, 0.02, 1.2);
            _fitted = true;
        }
        Quick();
    }

    /// <summary>A picture or the first lines are ready: draw again.</summary>
    public void Refresh() => InvalidateVisual();

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (!_fitted) FitAll();
    }

    /// <summary>全部顯示.</summary>
    public void FitAll()
    {
        if (_layout is not { Cards.Count: > 0 } l || Bounds.Width < 2 || Bounds.Height < 2) { InvalidateVisual(); return; }
        var (left, top, right, bottom) = l.Extent();
        _cam.Fit(left, top, right, bottom, Bounds.Size, 40, 40, 0.02, 1.2);
        _fitted = true;
        Quick();
    }

    public void ZoomBy(double factor, Point? at = null)
    {
        _cam.ZoomBy(factor, at, Bounds.Size);
        _fitted = true;
        Quick();
    }

    public void PanBy(double dx, double dy)
    {
        _cam.PanBy(dx, dy);
        _fitted = true;
        Quick();
    }

    /// <summary>D7 A: the small map: the camera goes to a board point.</summary>
    public void CenterOn(double x, double y)
    {
        _cam.CenterOn(x, y);
        _fitted = true;
        Quick();
    }

    private void Quick()
    {
        _quick = true;
        _settle.Stop();
        _settle.Start();
        InvalidateVisual();
    }

    /// <summary>C9 A (在畫布中顯示): the card comes to the middle, is chosen and rings twice.</summary>
    public void Flash(int card)
    {
        if (_layout is null || card < 0 || card >= _layout.Cards.Count) return;
        Choose(card, add: false);
        if (Bounds.Width >= 2)
        {
            if (_cam.Zoom < 0.6) _cam.Set(0.9, _cam.X, _cam.Y);
            _cam.CenterOn(_layout.X[card] + ProjectCanvas.CardW / 2, _layout.Y[card] + _layout.HeightOf(card) / 2);
        }
        _fitted = true;
        _flash = card;
        _flashTicks = 0;
        _flashTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _flashTimer.Tick -= FlashTick;
        _flashTimer.Tick += FlashTick;
        _flashTimer.Start();
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    private void FlashTick(object? sender, EventArgs e)
    {
        if (++_flashTicks >= 4) { _flashTimer?.Stop(); _flash = -1; }
        InvalidateVisual();
    }

    /// <summary>Chooses one card (−1: none).</summary>
    public void Select(int card) => Choose(card, add: false);

    /// <summary>D8 A: chooses a card; <paramref name="add"/>: keeps the others (Ctrl+click takes a chosen one away again).</summary>
    public void Choose(int card, bool add)
    {
        if (!add) _chosen.Clear();
        if (card >= 0 && add && _chosen.Contains(card))
        {
            _chosen.Remove(card);
            _selected = _chosen.Count > 0 ? _chosen.Max() : -1;
        }
        else if (card >= 0)
        {
            _chosen.Add(card);
            _selected = card;
        }
        else _selected = -1;
        InvalidateVisual();
        ChosenChanged?.Invoke();
    }

    /// <summary>D8 A: chooses these cards (Shift+drag, Ctrl+A).</summary>
    public void ChooseAll(IEnumerable<int> cards, bool add = false)
    {
        if (!add) _chosen.Clear();
        foreach (int c in cards) _chosen.Add(c);
        _selected = _chosen.Count > 0 ? (_selected >= 0 && _chosen.Contains(_selected) ? _selected : _chosen.Max()) : -1;
        InvalidateVisual();
        ChosenChanged?.Invoke();
    }

    /// <summary>The cards on screen now.</summary>
    public List<int> OnScreen(double marginPx = 0)
    {
        var list = new List<int>();
        if (_layout is not { } l || Bounds.Width < 2) return list;
        var view = _cam.View(Bounds.Size, marginPx);
        for (int i = 0; i < l.Cards.Count; i++)
            if (view.Intersects(Box(i))) list.Add(i);
        return list;
    }

    public Point ToScreen(double x, double y) => _cam.ToScreen(x, y, Bounds.Size);
    public Point ToWorld(Point p) => _cam.ToWorld(p, Bounds.Size);

    /// <summary>The middle of a card on screen (tests).</summary>
    public Point? ScreenPointOf(int card) => _layout is { } l && card >= 0 && card < l.Cards.Count
        ? ToScreen(l.X[card] + ProjectCanvas.CardW / 2, l.Y[card] + l.HeightOf(card) / 2) : null;

    private Rect Box(int i) => _moving.Contains(i)
        ? new Rect(_layout!.X[i] + _dragDx, _layout.Y[i] + _dragDy, ProjectCanvas.CardW, _layout.HeightOf(i))
        : new Rect(_layout!.X[i], _layout.Y[i], ProjectCanvas.CardW, _layout.HeightOf(i));

    /// <summary>The card under a screen point, or −1.</summary>
    public int HitTest(Point screen)
    {
        if (_layout is not { } l) return -1;
        var w = ToWorld(screen);
        for (int i = l.Cards.Count - 1; i >= 0; i--)
            if (Box(i).Contains(w)) return i;
        return -1;
    }

    private IBrush Res(string token, IBrush fallback) =>
        this.TryFindResource(LeafColors.Key(token), ActualThemeVariant, out var v) && v is IBrush b ? b : fallback;

    public static Color ColorOf(CanvasCard card) => card.Missing ? Plain
        : card.Color is { } c && Color.TryParse(c, out var topic) ? topic
        : card.Root >= 0 ? RootColors[card.Root % RootColors.Length] : Plain;

    /// <summary>A card on screen (the rename box is put over it).</summary>
    public Rect? ScreenBoxOf(int card)
    {
        if (_layout is not { } l || card < 0 || card >= l.Cards.Count) return null;
        var r = Box(card);
        var a = ToScreen(r.X, r.Y);
        var b = ToScreen(r.Right, r.Bottom);
        return new Rect(a, b);
    }

    /// <summary>D10 A: where a folder card's small dot is, in board units.</summary>
    private Rect DotOf(int i)
    {
        var r = Box(i);
        double d = DotSize / _cam.Zoom;
        return new Rect(r.Right - d / 2, r.Y + Math.Min(r.Height, ProjectCanvas.CardH) / 2 - d / 2, d, d);
    }

    /// <summary>VW2b (D9 A): a drag from outside the canvas at <paramref name="screen"/> (null: it left): the card under it that
    /// takes it is lit, with <paramref name="text"/>'s words. The card, or −1.</summary>
    public int ShowDrop(Point? screen, Func<int, string?> text)
    {
        int at = screen is { } p ? HitTest(p) : -1;
        string? words = at >= 0 ? text(at) : null;
        if (words is null) at = -1;
        if (at != _dropOn || words != _dropText)
        {
            _dropOn = at;
            _dropText = words;
            InvalidateVisual();
        }
        return at;
    }

    public static string GlyphOf(CanvasCard card) => card.Kind switch
    {
        "project" => "projects",
        "topics" or "topic" => "star",
        "root" or "folder" => "open",
        "notes" => "notes",
        "note" => "file-text",
        _ => ExplorerKinds.Glyph(Path.GetExtension(card.Name)),
    };

    private FormattedText Text(int card, string text, int style, IBrush brush, double width)
    {
        var key = (card, text, style);
        if (_texts.TryGetValue(key, out var ft)) return ft;
        if (_texts.Count > 6000) _texts.Clear();
        // style 0: the name; 1: the short line; 2: a card's first lines
        ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(style == 2 ? Mono : Font, FontStyle.Normal, style == 0 ? FontWeight.SemiBold : FontWeight.Normal), style switch { 0 => 12.5, 1 => 10, _ => 9 }, brush)
        { MaxTextWidth = Math.Max(width, 10), MaxLineCount = style == 2 ? 7 : 1, Trimming = TextTrimming.CharacterEllipsis };
        if (style == 2) ft.MaxTextHeight = ProjectCanvas.BigH - 50;
        _texts[key] = ft;
        return ft;
    }

    /// <summary>A card's short line (C4 A): a folder's count, a file's size and date.</summary>
    public Func<CanvasCard, string> Meta { get; set; } = c => "";
    /// <summary>VW2a (D3 A): a card's picture when it is ready (null: not yet, or none). Asked only for cards on screen.</summary>
    public Func<int, IImage?> Picture { get; set; } = _ => null;
    /// <summary>VW2a (D3 A): a text card's first lines when they are read (null: not yet, or none).</summary>
    public Func<int, string?> FirstLines { get; set; } = _ => null;

    /// <summary>D2 A: small cards are big enough on screen for a small picture.</summary>
    public bool ShowsPictures => ProjectCanvas.CardH * _cam.Zoom >= PictureHeight;

    public override void Render(DrawingContext dc)
    {
        var bounds = new Rect(Bounds.Size);
        dc.FillRectangle(Res("Page", Brushes.WhiteSmoke), bounds);
        LastDrawnCards = 0;
        LastDrawnLines = 0;
        LastDrewCurves = false;
        LastDrawnPictures = 0;
        LastDrawnFaded = 0;
        if (_layout is not { } l || l.Cards.Count == 0) return;
        IBrush text = Res("Text", Brushes.Black), muted = Res("Muted", Brushes.Gray), card = Res("Card", Brushes.White),
            accent = Res("Accent", Brushes.SteelBlue);
        double z = _cam.Zoom, px = 1 / z;
        var view = _cam.View(Bounds.Size, 40);
        bool dots = ProjectCanvas.CardH * z < DotHeight;
        bool curves = !_quick && _gesture == Gesture.None;
        bool smallPictures = ShowsPictures;
        var centre = Matrix.CreateTranslation(-_cam.X, -_cam.Y) * Matrix.CreateScale(z, z) * Matrix.CreateTranslation(Bounds.Width / 2, Bounds.Height / 2);
        bool Faded(int i) => _faded?[i] == true || _focus is not null && !_focus.Contains(i);
        using (dc.PushTransform(centre))
        {
            if (_lines && l.Edges.Length > 0)
            {
                var pens = new Dictionary<(Color, bool), Pen>();
                foreach (var (from, to) in l.Edges)
                {
                    Rect a = Box(from), b = Box(to);
                    if (!view.Intersects(a.Union(b))) continue;
                    var color = ColorOf(l.Cards[to]);
                    bool faded = Faded(to);
                    if (!pens.TryGetValue((color, faded), out var pen))
                        pens[(color, faded)] = pen = new Pen(new SolidColorBrush(color, faded ? 0.7 * FadedOpacity : 0.7), 1.5 * px);
                    var p0 = new Point(a.Right, a.Top + Math.Min(a.Height, ProjectCanvas.CardH) / 2);
                    var p1 = new Point(b.Left, b.Top + Math.Min(b.Height, ProjectCanvas.CardH) / 2);
                    if (curves)
                    {
                        var g = new StreamGeometry();
                        using (var ctx = g.Open())
                        {
                            double mid = (p0.X + p1.X) / 2;
                            ctx.BeginFigure(p0, false);
                            ctx.CubicBezierTo(new Point(mid, p0.Y), new Point(mid, p1.Y), p1);
                            ctx.EndFigure(false);
                        }
                        dc.DrawGeometry(null, pen, g);
                    }
                    else dc.DrawLine(pen, p0, p1);
                    LastDrawnLines++;
                }
                LastDrewCurves = curves && LastDrawnLines > 0;
            }
            LastDrawnTopicLines = 0;
            if (_lines && l.TopicLines is { Length: > 0 } topicLines)
            {
                // VW2b (D13 A): dashed, from the topic to what is in it
                foreach (var (from, to) in topicLines)
                {
                    Rect a = Box(from), b = Box(to);
                    if (!view.Intersects(a.Union(b))) continue;
                    var pen = new Pen(new SolidColorBrush(ColorOf(l.Cards[from]), Faded(to) ? 0.6 * FadedOpacity : 0.6), 1.2 * px, new DashStyle([4, 3], 0));
                    dc.DrawLine(pen, new Point(a.Right, a.Top + ProjectCanvas.CardH / 2), new Point(b.Left, b.Top + Math.Min(b.Height, ProjectCanvas.CardH) / 2));
                    LastDrawnTopicLines++;
                }
            }

            for (int i = 0; i < l.Cards.Count; i++)
            {
                var r = Box(i);
                if (!view.Intersects(r)) continue;
                var c = l.Cards[i];
                var color = ColorOf(c);
                bool faded = Faded(i);
                LastDrawnCards++;
                if (faded) LastDrawnFaded++;
                using var fade = faded ? dc.PushOpacity(FadedOpacity) : default(DrawingContext.PushedState?);
                if (dots)
                {
                    dc.FillRectangle(new SolidColorBrush(color, c.Missing ? 0.35 : 0.85), r);
                    if (_lit?[i] == true) dc.DrawRectangle(null, new Pen(accent, 2 * px), r.Inflate(4 * px));
                    continue;
                }
                bool chosen = _chosen.Contains(i);
                var border = new Pen(new SolidColorBrush(color), (chosen ? 2.5 : 1.2) * px);
                dc.DrawRectangle(c.Missing ? Res("Bar", Brushes.Gainsboro) : card, border, r, 6, 6);
                if (chosen && _chosen.Count > 1) dc.DrawRectangle(new SolidColorBrush(color, 0.10), null, r, 6, 6);
                if (i == _flash && _flashTicks % 2 == 0)
                    dc.DrawRectangle(null, new Pen(accent, 3 * px), r.Inflate(5), 9, 9);
                if (_lit?[i] == true) dc.DrawRectangle(null, new Pen(accent, 2.5 * px), r.Inflate(3), 8, 8);
                if (i == _hover && !chosen) dc.DrawRectangle(null, new Pen(new SolidColorBrush(color, 0.5), 3 * px), r.Inflate(2), 7, 7);
                if (i == _dropOn) dc.DrawRectangle(new SolidColorBrush(Colors.SteelBlue, 0.12), new Pen(accent, 3 * px), r.Inflate(4), 9, 9);
                IBrush fore = c.Missing ? muted : text;
                var glyphBrush = new SolidColorBrush(c.Missing ? Plain : color);
                bool big = r.Height > ProjectCanvas.CardH + 1;
                double textTop = r.Y;
                if (big)
                {
                    // D3 A: the picture, or the first lines, or the kind's picture large
                    var top = new Rect(r.X + 6, r.Y + 6, r.Width - 12, r.Height - 50);
                    if (!c.Missing && Picture(i) is { } pic)
                    {
                        DrawFitted(dc, pic, top);
                        LastDrawnPictures++;
                    }
                    else if (!c.Missing && FirstLines(i) is { Length: > 0 } lines)
                        dc.DrawText(Text(i, lines, 2, muted, top.Width - 4), new Point(top.X + 2, top.Y + 2));
                    else
                        LeafGlyphs.Draw(dc, GlyphOf(c), new Rect(top.Center.X - 24, top.Center.Y - 24, 48, 48), glyphBrush);
                    textTop = r.Bottom - ProjectCanvas.CardH;
                    LeafGlyphs.Draw(dc, GlyphOf(c), new Rect(r.X + 8, textTop + 10, 20, 20), glyphBrush);
                }
                else if (smallPictures && !c.Missing && !c.CanFold && Picture(i) is { } small)
                {
                    DrawFitted(dc, small, new Rect(r.X + 3, r.Y + 3, 30, 34));
                    LastDrawnPictures++;
                }
                else LeafGlyphs.Draw(dc, GlyphOf(c), new Rect(r.X + 8, r.Y + 10, 20, 20), glyphBrush);
                double textW = r.Width - 44 - (c.CanFold && c.Inside > 0 ? 18 : 0);
                dc.DrawText(Text(i, c.Name, 0, fore, textW), new Point(r.X + 34, textTop + 4));
                if (c.Ref && c.RefId is not null)
                {
                    // D14 A: 引用, and ● 原件已更新 when the original changed
                    var badge = Text(i, c.Stale ? RefBadge + "　" + StaleMark : RefBadge, 1, c.Stale ? accent : muted, textW);
                    dc.DrawText(badge, new Point(r.X + 34, textTop + 22));
                }
                else dc.DrawText(Text(i, Meta(c), 1, muted, textW), new Point(r.X + 34, textTop + 22));
                if (c.CanFold && c.Inside > 0)
                {
                    // ▸ folded, ▾ open
                    var g = new StreamGeometry();
                    double cx = r.Right - 14, cy = textTop + ProjectCanvas.CardH / 2;
                    using (var ctx = g.Open())
                    {
                        if (c.Folded) { ctx.BeginFigure(new Point(cx - 3, cy - 5), true); ctx.LineTo(new Point(cx + 4, cy)); ctx.LineTo(new Point(cx - 3, cy + 5)); }
                        else { ctx.BeginFigure(new Point(cx - 5, cy - 3), true); ctx.LineTo(new Point(cx + 5, cy - 3)); ctx.LineTo(new Point(cx, cy + 4)); }
                        ctx.EndFigure(true);
                    }
                    dc.DrawGeometry(muted, null, g);
                }
            }

            if (_hover >= 0 && _hover < l.Cards.Count && !dots && HasDot(_hover) && _gesture is Gesture.None or Gesture.Dot)
            {
                var d = DotOf(_hover);
                dc.DrawEllipse(accent, new Pen(card, 1.5 * px), d.Center, d.Width / 2, d.Height / 2);
            }
            if (_gesture == Gesture.Dot && _moved && _pressed >= 0)
            {
                var d = DotOf(_pressed);
                dc.DrawLine(new Pen(accent, 1.5 * px, new DashStyle([3, 3], 0)), d.Center, ToWorld(_last));
            }
            if (_dropOn >= 0 && _dropText is { } words && _dropOn < l.Cards.Count)
            {
                var r = Box(_dropOn);
                var ft = new FormattedText(words, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(Font), 12 * px, Brushes.White);
                var at = new Point(r.X, r.Y - ft.Height - 8 * px);
                dc.DrawRectangle(accent, null, new Rect(at.X - 4 * px, at.Y - 2 * px, ft.Width + 8 * px, ft.Height + 4 * px), 4 * px, 4 * px);
                dc.DrawText(ft, at);
            }

            if (_gesture == Gesture.Box && _moved)
            {
                var box = new Rect(ToWorld(_press), ToWorld(_last)).Normalize();
                dc.DrawRectangle(new SolidColorBrush(Colors.SteelBlue, 0.10), new Pen(accent, 1 * px), box);
            }
        }
    }

    /// <summary>Draws a picture as large as it fits in <paramref name="room"/>, in the middle.</summary>
    private static void DrawFitted(DrawingContext dc, IImage pic, Rect room)
    {
        var size = pic.Size;
        if (size.Width <= 0 || size.Height <= 0) return;
        double s = Math.Min(room.Width / size.Width, room.Height / size.Height);
        double w = size.Width * s, h = size.Height * s;
        dc.DrawImage(pic, new Rect(size), new Rect(room.X + (room.Width - w) / 2, room.Y + (room.Height - h) / 2, w, h));
    }

    // ------------------------------------------------------------------ mouse

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var pt = e.GetCurrentPoint(this);
        int hit = HitTest(pt.Position);
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control), shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (pt.Properties.IsRightButtonPressed)
        {
            if (hit >= 0)
            {
                if (!_chosen.Contains(hit)) Choose(hit, add: false);
                else { _selected = hit; InvalidateVisual(); }
                Context?.Invoke(hit, pt.Position);
            }
            e.Handled = true;
            return;
        }
        if (!pt.Properties.IsLeftButtonPressed) return;
        if (e.ClickCount >= 2 && hit >= 0)
        {
            Choose(hit, add: false);
            Activated?.Invoke(hit);
            e.Handled = true;
            return;
        }
        _press = _last = pt.Position;
        _pressed = hit;
        _moved = false;
        int dotted = _hover >= 0 && HasDot(_hover) && DotOf(_hover).Inflate(4 / _cam.Zoom).Contains(ToWorld(pt.Position)) ? _hover : -1;
        if (dotted >= 0)
        {
            _pressed = dotted;
            _gesture = Gesture.Dot;
        }
        else if (hit >= 0)
        {
            _gesture = Gesture.Move;
            if (ctrl) Choose(hit, add: true);
            else if (!_chosen.Contains(hit)) Choose(hit, add: false);
            else { _selected = hit; InvalidateVisual(); }
        }
        else _gesture = shift ? Gesture.Box : Gesture.Pan;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        if (_gesture == Gesture.None)
        {
            int h = HitTest(p);
            // D10 A: the small dot is half outside its card; the card stays the one under the pointer while on it
            if (h < 0 && _hover >= 0 && _layout is { } hl && _hover < hl.Cards.Count && HasDot(_hover) && DotOf(_hover).Inflate(4 / _cam.Zoom).Contains(ToWorld(p))) h = _hover;
            if (h != _hover) { _hover = h; InvalidateVisual(); Hovered?.Invoke(h); }
            return;
        }
        if (!_moved && Math.Abs(p.X - _press.X) + Math.Abs(p.Y - _press.Y) < 4) return;
        if (!_moved && _gesture == Gesture.Move && _layout is { } l)
        {
            _moving = [];
            if (_chosen.Contains(_pressed))
                foreach (int c in _chosen) _moving.UnionWith(l.MovesWith(c));
            else _moving = l.MovesWith(_pressed);
        }
        _moved = true;
        if (_gesture == Gesture.Pan) PanBy(p.X - _last.X, p.Y - _last.Y);
        else if (_gesture == Gesture.Move)
        {
            _dragDx = (p.X - _press.X) / _cam.Zoom;
            _dragDy = (p.Y - _press.Y) / _cam.Zoom;
            // D11 A: the card under the pointer that takes them lights up (not with Alt: only the place changes)
            int under = e.KeyModifiers.HasFlag(KeyModifiers.Alt) ? -1 : UnderDrag(p);
            string? words = under >= 0 ? DropText(under, Dragged()) : null;
            _dropOn = words is null ? -1 : under;
            _dropText = words;
            InvalidateVisual();
        }
        else InvalidateVisual();
        _last = p;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var g = _gesture;
        _gesture = Gesture.None;
        e.Pointer.Capture(null);
        int onto = _dropOn;
        _dropOn = -1;
        _dropText = null;
        if (g == Gesture.Dot)
        {
            if (_moved && _pressed >= 0 && Math.Abs(e.GetPosition(this).X - _press.X) + Math.Abs(e.GetPosition(this).Y - _press.Y) >= DotPull) DotPulled?.Invoke(_pressed);
        }
        else if (g == Gesture.Move && _moved && onto >= 0 && !e.KeyModifiers.HasFlag(KeyModifiers.Alt))
            MovedOnto?.Invoke(Dragged(), onto);          // D11 A: onto a folder or a topic; the cards' places are not changed
        else if (g == Gesture.Move && _moved && (_dragDx != 0 || _dragDy != 0))
        {
            // D8 A: the chosen cards move together; a card under another chosen one goes with that one
            Moved?.Invoke(Dragged(), _dragDx, _dragDy);
        }
        else if (g == Gesture.Box && _moved && _layout is { } l)
        {
            var box = new Rect(ToWorld(_press), ToWorld(_last)).Normalize();
            ChooseAll(Enumerable.Range(0, l.Cards.Count).Where(i => box.Intersects(Box(i))), add: e.KeyModifiers.HasFlag(KeyModifiers.Control));
        }
        else if (g == Gesture.Pan && !_moved && !e.KeyModifiers.HasFlag(KeyModifiers.Control) && _chosen.Count > 0) Choose(-1, add: false);
        _moving = [];
        _dragDx = _dragDy = 0;
        _pressed = -1;
        InvalidateVisual();
        if (g == Gesture.Pan && _moved) ViewChanged?.Invoke();
    }

    private IReadOnlyList<int> Dragged() => _chosen.Contains(_pressed) ? Topmost(_chosen) : [_pressed];

    /// <summary>The card under the pointer while cards are dragged, not one of those moving (−1: none).</summary>
    private int UnderDrag(Point screen)
    {
        if (_layout is not { } l) return -1;
        var w = ToWorld(screen);
        for (int i = l.Cards.Count - 1; i >= 0; i--)
            if (!_moving.Contains(i) && new Rect(l.X[i], l.Y[i], ProjectCanvas.CardW, l.HeightOf(i)).Contains(w)) return i;
        return -1;
    }

    /// <summary>The chosen cards that are not under another chosen card (what moves with them is worked out from these).</summary>
    public List<int> Topmost(IEnumerable<int> cards)
    {
        var set = cards.ToHashSet();
        if (_layout is not { } l) return [.. set];
        return [.. set.Where(c => l.Grid ? l.Cards[c].CanFold || !set.Contains(l.Cards[c].Parent) : !l.Above(c).Any(set.Contains)).Order()];
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_gesture == Gesture.None) return;
        _gesture = Gesture.None;
        _moving = [];
        _dragDx = _dragDy = 0;
        _dropOn = -1;
        _dropText = null;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_gesture == Gesture.None && _hover >= 0) { _hover = -1; InvalidateVisual(); Hovered?.Invoke(-1); }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        ZoomBy(e.Delta.Y > 0 ? 1.2 : 1 / 1.2, e.GetPosition(this));
        e.Handled = true;
    }

    // ------------------------------------------------------------------ keys (C8 A)

    /// <summary>The nearest card from the chosen one in a direction (dx, dy each −1, 0 or 1), or −1.</summary>
    public int Nearest(int from, int dx, int dy)
    {
        if (_layout is not { } l || from < 0 || from >= l.Cards.Count) return -1;
        var a = Box(from).Center;
        int best = -1;
        double bestScore = double.MaxValue;
        for (int i = 0; i < l.Cards.Count; i++)
        {
            if (i == from) continue;
            var b = Box(i).Center;
            double along = (b.X - a.X) * dx + (b.Y - a.Y) * dy;
            if (along <= 1) continue;
            double across = Math.Abs((b.X - a.X) * dy) + Math.Abs((b.Y - a.Y) * dx);
            double score = along + across * 3;
            if (score < bestScore) { bestScore = score; best = i; }
        }
        return best;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        (int dx, int dy)? arrow = e.Key switch { Key.Left => (-1, 0), Key.Right => (1, 0), Key.Up => (0, -1), Key.Down => (0, 1), _ => null };
        if (arrow is { } d)
        {
            if (_selected < 0 && _layout is { Cards.Count: > 0 }) PanBy(-d.dx * 40, -d.dy * 40);
            else if (Nearest(_selected, d.dx, d.dy) is >= 0 and var next) Flash(next, ring: false);
        }
        else if (e.Key == Key.Enter && _selected >= 0) Activated?.Invoke(_selected);
        else if (e.Key == Key.F2 && _selected >= 0) RenameAsked?.Invoke(_selected);
        else if (e.Key == Key.Delete && _selected >= 0) DeleteAsked?.Invoke(e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        else if (e.Key == Key.Space && _selected >= 0) Hovered?.Invoke(_selected);
        else if (e.Key is Key.OemPlus or Key.Add) ZoomBy(1.2);
        else if (e.Key is Key.OemMinus or Key.Subtract) ZoomBy(1 / 1.2);
        else if (e.Key == Key.Home) FitAll();
        else if (ctrl && e.Key == Key.Z) UndoAsked?.Invoke();
        else if (ctrl && e.Key == Key.Y) RedoAsked?.Invoke();
        else if (ctrl && e.Key == Key.F) FindAsked?.Invoke();
        else if (ctrl && e.Key == Key.A) ChooseAll(OnScreen());
        else if (e.Key == Key.Escape) EscapeAsked?.Invoke();
        else return;
        e.Handled = true;
    }

    /// <summary>Esc (D8 A): no card chosen. True if some were.</summary>
    public bool ChooseNone()
    {
        if (_chosen.Count == 0 && _selected < 0) return false;
        Choose(-1, add: false);
        return true;
    }

    /// <summary>Chooses a card and keeps it on screen (the arrows), without the ring.</summary>
    private void Flash(int card, bool ring)
    {
        if (ring) { Flash(card); return; }
        Choose(card, add: false);
        if (_layout is { } l && Bounds.Width >= 2)
        {
            var r = Box(card);
            var view = _cam.View(Bounds.Size, -40);
            if (!view.Contains(r)) _cam.CenterOn(r.Center.X, r.Center.Y);
        }
        InvalidateVisual();
        ViewChanged?.Invoke();
    }
}
