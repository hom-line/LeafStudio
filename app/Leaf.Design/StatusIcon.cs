using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>S6.32 (N2 A): what a task, a run, a node or a file operation is doing. Blocked looks like Waiting, in the
/// warning colour.</summary>
public enum LeafStatus { Idle, Working, Done, Waiting, Blocked, Review, Failed, Cancelled, Superseded }

/// <summary>S6.32 (D1, N2, N3 A): the picture of a <see cref="LeafStatus"/>, in the line style of the Leaf glyphs. A
/// change plays once in 0.2 s (the check and the cross are drawn, the others fade in); only Working keeps turning, and
/// only while it can be seen. With animations off it never moves. The words are beside it, so it is not read out.</summary>
public sealed class StatusIcon : Control
{
    public const double Seconds = 0.2, TurnSeconds = 1.2;
    private const double StepDegrees = 10;

    public static readonly StyledProperty<IBrush?> ForegroundProperty = AvaloniaProperty.Register<StatusIcon, IBrush?>(nameof(Foreground));
    private static readonly Geometry Question = Geometry.Parse("M9.6,10 Q9.6,7.8 12,7.8 Q14.4,7.8 14.4,9.9 Q14.4,11.3 12,12.7 V13.3 M12,16 L12.01,16");

    private readonly UiPrefs? _prefs;
    private readonly FrameTicker _ticker;
    private StatusChange? _change;
    private Window? _window;
    private List<Visual> _above = [];
    private bool _inView = true;
    private double _angle;

    static StatusIcon() => AffectsRender<StatusIcon>(ForegroundProperty);

    public StatusIcon(LeafStatus status, UiPrefs? prefs, StatusChange? change = null, double size = 16)
    {
        _prefs = prefs;
        _change = change;
        _ticker = new FrameTicker(this, Tick);
        Width = Height = size;
        IsHitTestVisible = false;
        VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
        EffectiveViewportChanged += (_, e) =>
        {
            _inView = e.EffectiveViewport.Width > 0 && e.EffectiveViewport.Height > 0 && e.EffectiveViewport.Intersects(new Rect(Bounds.Size));
            Update();
        };
        Status = status;
        Paint();
    }

    public LeafStatus Status { get; private set; }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    /// <summary>Something moves now (tests: never while still, hidden or with animations off).</summary>
    public bool TimerRunning => _ticker.IsEnabled;
    /// <summary>Frames of a change drawn before its last one.</summary>
    public int InBetweenFrames { get; private set; }
    /// <summary>The state a change is (or was) played from; null = shown at once.</summary>
    public LeafStatus? PlayedFrom { get; private set; }

    /// <summary>Another state, played from the one shown.</summary>
    public void Show(LeafStatus status, bool animate = true)
    {
        if (status == Status) return;
        _change = animate ? new StatusChange(Status) : null;
        Status = status;
        Paint();
        Update();
    }

    public static string Token(LeafStatus status) => status switch
    {
        LeafStatus.Working => "Accent",
        LeafStatus.Done => "Success",
        LeafStatus.Blocked or LeafStatus.Review => "Warn",
        LeafStatus.Failed => "Danger",
        _ => "Muted",
    };

    private void Paint()
    {
        this[!ForegroundProperty] = Leaf.Res(Token(Status));
        InvalidateVisual();
    }

    private bool CanMove => _prefs?.AnimationsEnabled == true && _inView && IsEffectivelyVisible && TopLevel.GetTopLevel(this) is not null
                            && _window?.WindowState != WindowState.Minimized;

    /// <summary>Starts or stops the frames for what is shown now.</summary>
    private void Update()
    {
        if (!CanMove)
        {
            _change = null;
            _ticker.Stop();
        }
        else
        {
            if (_change is { } c && !c.Start()) _change = null;
            if (_change is not null) PlayedFrom = _change.From;
            if (_change is not null || Status == LeafStatus.Working) _ticker.Start();
            else _ticker.Stop();
        }
        InvalidateVisual();
    }

    private void Tick()
    {
        if (!CanMove) { Update(); return; }
        if (_change is { } c)
        {
            if (c.Progress < 1) InBetweenFrames++;
            else _change = null;
            InvalidateVisual();
            if (_change is null && Status != LeafStatus.Working) _ticker.Stop();
        }
        if (Status != LeafStatus.Working) return;
        // one clock for all of them: a row that is built again goes on from the same place
        double angle = Math.Floor(Environment.TickCount64 % (long)(TurnSeconds * 1000) / (TurnSeconds * 1000) * 360 / StepDegrees) * StepDegrees;
        if (angle == _angle) return;
        _angle = angle;
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_prefs is not null) _prefs.Changed += Update;
        _window = TopLevel.GetTopLevel(this) as Window;
        // hidden with the page, the tab or the window around it
        _above = this.GetSelfAndVisualAncestors().ToList();
        foreach (var v in _above) v.PropertyChanged += OnAboveChanged;
        Update();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_prefs is not null) _prefs.Changed -= Update;
        foreach (var v in _above) v.PropertyChanged -= OnAboveChanged;
        _above = [];
        _window = null;
        _ticker.Stop();
    }

    private void OnAboveChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == IsVisibleProperty || e.Property == Window.WindowStateProperty) Dispatcher.UIThread.Post(Update);
    }

    public override void Render(DrawingContext context)
    {
        double side = Math.Min(Bounds.Width, Bounds.Height);
        if (Foreground is not { } brush || side <= 0) return;
        double scale = side / LeafGlyphs.Design;
        var pen = new Pen(brush, LeafGlyphs.StrokeWidth(side) / scale, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        double t = _change is { } c ? StateIcon.Ease(c.Progress) : 1;
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation((Bounds.Width - side) / 2, (Bounds.Height - side) / 2)))
        {
            // the check and the cross are drawn inside a ring that is already there
            bool drawn = Status is LeafStatus.Done or LeafStatus.Failed;
            if (t < 1 && !drawn && _change is { } from)
                using (context.PushOpacity(1 - t)) Draw(context, pen, from.From, 1);
            using (context.PushOpacity(drawn ? 1 : t)) Draw(context, pen, Status, drawn ? t : 1);
        }
    }

    private void Draw(DrawingContext ctx, Pen pen, LeafStatus status, double part)
    {
        var centre = new Point(12, 12);
        if (status == LeafStatus.Working)
        {
            var arc = new StreamGeometry();
            using (var g = arc.Open())
            {
                double a = _angle * Math.PI / 180, b = a + 1.5 * Math.PI;
                g.BeginFigure(new Point(12 + 8.5 * Math.Cos(a), 12 + 8.5 * Math.Sin(a)), false);
                g.ArcTo(new Point(12 + 8.5 * Math.Cos(b), 12 + 8.5 * Math.Sin(b)), new Size(8.5, 8.5), 0, true, SweepDirection.Clockwise);
                g.EndFigure(false);
            }
            ctx.DrawGeometry(null, pen, arc);
            return;
        }
        ctx.DrawEllipse(null, pen, centre, 8.5, 8.5);
        switch (status)
        {
            case LeafStatus.Done: Strokes(ctx, pen, part, [[new(8, 12.4), new(10.9, 15.2), new(16, 9.4)]]); break;
            case LeafStatus.Failed: Strokes(ctx, pen, part, [new(9, 9), new(15, 15)], [new(15, 9), new(9, 15)]); break;
            case LeafStatus.Waiting or LeafStatus.Blocked: Strokes(ctx, pen, 1, [new(10, 9), new(10, 15)], [new(14, 9), new(14, 15)]); break;
            case LeafStatus.Cancelled: Strokes(ctx, pen, 1, [[new(6, 18), new(18, 6)]]); break;
            case LeafStatus.Superseded: Strokes(ctx, pen, 1, [new(8, 12), new(16, 12)], [new(13, 9), new(16, 12), new(13, 15)]); break;
            case LeafStatus.Review: ctx.DrawGeometry(null, pen, Question); break;
        }
    }

    /// <summary>Draws the first <paramref name="part"/> (0..1) of the lines, one after the other.</summary>
    private static void Strokes(DrawingContext ctx, Pen pen, double part, params Point[][] lines)
    {
        double left = part * lines.Sum(l => l.Zip(l.Skip(1), Point.Distance).Sum());
        foreach (var line in lines)
            for (int i = 1; i < line.Length && left > 0.01; i++)
            {
                double length = Point.Distance(line[i - 1], line[i]), k = Math.Min(1, left / length);
                ctx.DrawLine(pen, line[i - 1], line[i - 1] + (line[i] - line[i - 1]) * k);
                left -= length;
            }
    }
}

/// <summary>One change of state, shared by the icons that show it: a row built again in the middle goes on from there.</summary>
public sealed class StatusChange(LeafStatus from)
{
    private const double StartWithin = 0.5;
    private readonly Stopwatch _age = Stopwatch.StartNew();
    private Stopwatch? _playing;

    public LeafStatus From => from;
    public double Progress => _playing is { } p ? Math.Min(1, p.Elapsed.TotalSeconds / StatusIcon.Seconds) : 0;

    /// <summary>False when it is over, or when it happened too long ago to be played (a row scrolled into view).</summary>
    internal bool Start()
    {
        if (_playing is null && _age.Elapsed.TotalSeconds <= StartWithin) _playing = Stopwatch.StartNew();
        return _playing is not null && Progress < 1;
    }
}

/// <summary>S6.32 (N3 A): the states a list showed last, so that only a row whose state really changed while the list
/// was on screen plays it. Opening a page, scrolling, another project or another language play nothing.</summary>
public sealed class StatusMemory
{
    private Dictionary<string, LeafStatus> _last = [];
    private readonly Dictionary<string, StatusChange> _changes = new(StringComparer.Ordinal);
    private Stopwatch? _seen;

    /// <summary>A page that is opened shows what it knew, then reads again: what changed meanwhile is not played.</summary>
    public const double OpeningSeconds = 1;

    public StatusMemory(Control list) => list.DetachedFromVisualTree += (_, _) => { _last = []; _changes.Clear(); _seen = null; };

    private void See(Control list)
    {
        if (!list.IsEffectivelyVisible || TopLevel.GetTopLevel(list) is null) _seen = null;
        else _seen ??= Stopwatch.StartNew();
    }

    /// <summary>Before the list gets its rows: what they show now.</summary>
    public void Set(Control list, IEnumerable<(string Key, LeafStatus Status)> rows)
    {
        See(list);
        bool play = _seen?.Elapsed.TotalSeconds > OpeningSeconds;
        var now = new Dictionary<string, LeafStatus>(StringComparer.Ordinal);
        foreach (var (key, status) in rows)
        {
            now[key] = status;
            if (!_last.TryGetValue(key, out var old)) _changes.Remove(key);
            else if (old != status)
            {
                if (play) _changes[key] = new StatusChange(old);
                else _changes.Remove(key);
            }
        }
        foreach (string gone in _changes.Keys.Where(k => !now.ContainsKey(k)).ToList()) _changes.Remove(gone);
        _last = now;
        // its section may be opened right after the rows are filled
        Dispatcher.UIThread.Post(() => See(list));
    }

    public StatusChange? Change(string key) => _changes.GetValueOrDefault(key);
}

/// <summary>S6.32 (N1, N3 A): 處理中 beside its words. It turns while the work runs; when the work says it succeeded the
/// check stays for a second. Work that failed or was stopped leaves no check.</summary>
public sealed class BusyMark : StackPanel
{
    public const double DoneSeconds = 1;
    private readonly UiPrefs? _prefs;
    private readonly Control? _label;
    private StatusIcon? _icon;
    private int? _finished;
    private int _shown;

    public BusyMark(UiPrefs? prefs, Control? label = null)
    {
        _prefs = prefs;
        _label = label;
        Orientation = Orientation.Horizontal;
        Spacing = 6;
        IsVisible = false;
        if (label is not null) Children.Add(label);
    }

    public StatusIcon? Icon => _icon;

    /// <summary><paramref name="finished"/> counts the work that succeeded.</summary>
    public void Set(bool busy, int finished)
    {
        bool done = !busy && _finished is { } before && finished > before;
        // while something runs the count waits, so that a success inside it still gets its check at the end
        if (!busy || _finished is null) _finished = finished;
        if (_label is not null) _label.IsVisible = busy;
        if (busy)
        {
            _shown++;
            Put(LeafStatus.Working);
        }
        else if (done)
        {
            int shown = ++_shown;
            if (_icon is null) Put(LeafStatus.Working);
            IsVisible = true;
            _icon!.Show(LeafStatus.Done);
            _ = Hide(shown);
        }
        else if (_icon?.Status != LeafStatus.Done) IsVisible = false;
    }

    private void Put(LeafStatus status)
    {
        if (_icon?.Status != status)
        {
            if (_icon is not null) Children.Remove(_icon);
            Children.Insert(0, _icon = new StatusIcon(status, _prefs));
        }
        IsVisible = true;
    }

    private async Task Hide(int shown)
    {
        await Task.Delay(TimeSpan.FromSeconds(DoneSeconds)).ConfigureAwait(false);
        Dispatcher.UIThread.Post(() => { if (_shown == shown) Clear(); });
    }

    private void Clear()
    {
        IsVisible = false;
        if (_icon is not null) Children.Remove(_icon);
        _icon = null;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _finished = null;
        _shown++;
        Dispatcher.UIThread.Post(() => { if (_finished is null) Clear(); });
    }
}
