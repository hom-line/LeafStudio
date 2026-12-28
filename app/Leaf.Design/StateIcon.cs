using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>S4.10 R0 spec 1.6: an icon that shows several states at once and plays one short animation when its
/// state changes (D95: once, 0.15 to 0.6 s, then still; none at all when animations are off). Subclasses draw a
/// frame for a progress from 0 (old state) to 1 (new state). A timer runs only while an animation plays.</summary>
public abstract class StateIcon : Control
{
    public static readonly StyledProperty<IBrush?> ForegroundProperty = AvaloniaProperty.Register<StateIcon, IBrush?>(nameof(Foreground));
    public static readonly StyledProperty<IBrush?> AccentProperty = AvaloniaProperty.Register<StateIcon, IBrush?>(nameof(Accent));

    private FrameTicker? _timer;
    private readonly Stopwatch _clock = new();
    private double _progress = 1;

    static StateIcon() => AffectsRender<StateIcon>(ForegroundProperty, AccentProperty);

    protected StateIcon()
    {
        Width = Height = 24;
        this[!ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(LeafColors.Key("Text"));
        this[!AccentProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(LeafColors.Key("Accent"));
    }

    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public IBrush? Accent { get => GetValue(AccentProperty); set => SetValue(AccentProperty, value); }
    /// <summary>Whether a change animates (set from <see cref="UiPrefs.AnimationsEnabled"/>); false jumps to the last frame.</summary>
    public Func<bool> AnimationsEnabled { get; set; } = () => true;
    /// <summary>Length of the change animation in seconds (0.15 to 0.6).</summary>
    public virtual double Duration => 0.35;
    /// <summary>0..1 while animating, 1 when still.</summary>
    public double Progress => _progress;
    public bool TimerRunning => _timer?.IsEnabled == true;
    /// <summary>Frames drawn while animating since the last change (tests: none when animations are off).</summary>
    public int InBetweenFrames { get; private set; }
    /// <summary>Accessible name and tooltip for the current state.</summary>
    public abstract string Describe(bool english);
    private bool _english;
    /// <summary>Language of the accessible name and tooltip; setting it refreshes both (Copilot R0 review 6). S6.58
    /// (agy #6): also when the value stays the same, since English and every other language but zh-TW are "true".</summary>
    public bool English
    {
        get => _english;
        set
        {
            _english = value;
            string name = Describe(value);
            AutomationProperties.SetName(this, name);
            ToolTip.SetTip(this, name);
        }
    }

    /// <summary>Call after the subclass changed its state: plays the change once (or jumps when animations are off, or
    /// when <paramref name="animate"/> is false, as while a slider is dragged: S4.9 spec 4.4).</summary>
    protected void StateChanged(bool animate = true)
    {
        string name = Describe(English);
        AutomationProperties.SetName(this, name);
        ToolTip.SetTip(this, name);
        InBetweenFrames = 0;
        if (!animate || !AnimationsEnabled() || !IsEffectivelyVisible)
        {
            StopTimer();
            _progress = 1;
            InvalidateVisual();
            return;
        }
        _progress = 0;
        _clock.Restart();
        _timer ??= new FrameTicker(this, Tick);
        _timer.Start();
        InvalidateVisual();
    }

    private void Tick()
    {
        _progress = Math.Min(1, _clock.Elapsed.TotalSeconds / Duration);
        if (_progress >= 1) StopTimer();
        else InBetweenFrames++;
        InvalidateVisual();
    }

    private void StopTimer()
    {
        _timer?.Stop();
        _clock.Reset();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        StopTimer();
        _progress = 1;
    }

    public sealed override void Render(DrawingContext context)
    {
        if (Foreground is null) return;
        double side = Math.Min(Bounds.Width, Bounds.Height);
        if (side <= 0) return;
        double scale = side / LeafGlyphs.Design;
        var origin = new Point((Bounds.Width - side) / 2, (Bounds.Height - side) / 2);
        double width = LeafGlyphs.StrokeWidth(side) / scale;
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(origin.X, origin.Y)))
            DrawFrame(context, Ease(_progress), width);
    }

    /// <summary>Draws in the 24 x 24 design box; <paramref name="t"/> is the eased progress, <paramref name="width"/>
    /// the stroke width in design units.</summary>
    protected abstract void DrawFrame(DrawingContext ctx, double t, double width);

    protected Pen Stroke(IBrush? brush, double width) => new(brush ?? Foreground, width, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

    /// <summary>Ease-out (cubic).</summary>
    public static double Ease(double t) => 1 - Math.Pow(1 - Math.Clamp(t, 0, 1), 3);

    protected static double Lerp(double a, double b, double t) => a + (b - a) * t;
}

/// <summary>Demo for ① (spec 1.6): one sheet = one-sided, two offset sheets = two-sided; the arrow shows the order
/// (forward / reverse). Changing sides slides the second sheet in or out; changing order turns the arrow.</summary>
public sealed class DuplexOrderIcon : StateIcon
{
    private bool _duplex, _reverse, _wasDuplex, _wasReverse;

    public bool Duplex { get => _duplex; set { if (_duplex == value) return; _wasDuplex = _duplex; _wasReverse = _reverse; _duplex = value; StateChanged(); } }
    public bool Reverse { get => _reverse; set { if (_reverse == value) return; _wasDuplex = _duplex; _wasReverse = _reverse; _reverse = value; StateChanged(); } }

    public DuplexOrderIcon() => StateChanged();

    public override string Describe(bool english) => english
        ? (_duplex ? "Two-sided" : "One-sided") + ", " + (_reverse ? "reverse order" : "forward order")
        : (_duplex ? "雙面" : "單面") + "，" + (_reverse ? "反向順序" : "正向順序");

    protected override void DrawFrame(DrawingContext ctx, double t, double width)
    {
        var pen = Stroke(Foreground, width);
        // the second sheet: present when two-sided, sliding from behind the first
        double back = Lerp(_wasDuplex ? 1 : 0, _duplex ? 1 : 0, t);
        if (back > 0.01)
        {
            double dx = 4 * back;
            using (ctx.PushOpacity(back))
                ctx.DrawGeometry(null, pen, Sheet(6 + dx, 3 - dx * 0.25));
        }
        ctx.DrawGeometry(null, pen, Sheet(5, 4));
        // order arrow under the sheet, turning half a circle between forward and reverse
        double from = _wasReverse ? Math.PI : 0, to = _reverse ? Math.PI : 0;
        double angle = Lerp(from, to, t);
        var c = new Point(10.5, 20);
        double cos = Math.Cos(angle);
        var a = new Point(c.X - 4.5 * cos, c.Y);
        var b = new Point(c.X + 4.5 * cos, c.Y);
        var g = new StreamGeometry();
        using (var s = g.Open())
        {
            s.BeginFigure(a, false); s.LineTo(b); s.EndFigure(false);
            double dir = Math.Sign(cos == 0 ? 1 : cos);
            s.BeginFigure(new Point(b.X - 2 * dir, b.Y - 2), false); s.LineTo(b); s.LineTo(new Point(b.X - 2 * dir, b.Y + 2)); s.EndFigure(false);
        }
        ctx.DrawGeometry(null, Stroke(Accent, width), g);
    }

    private static Geometry Sheet(double x, double y)
    {
        const double w = 11, h = 12.5;
        return Geometry.Parse(FormattableString.Invariant(
            $"M{x + 1},{y} H{x + w - 3} L{x + w},{y + 3} V{y + h - 1} Q{x + w},{y + h} {x + w - 1},{y + h} H{x + 1} Q{x},{y + h} {x},{y + h - 1} V{y + 1} Q{x},{y} {x + 1},{y} Z"));
    }
}

/// <summary>Demo for ⑥ (spec 1.6): automatic corner detection = four small corner arcs; manual = four solid dots.
/// Changing mode morphs arcs into dots and back.</summary>
public sealed class CornerModeIcon : StateIcon
{
    private bool _manual, _wasManual;

    public bool Manual { get => _manual; set { if (_manual == value) return; _wasManual = _manual; _manual = value; StateChanged(); } }

    public CornerModeIcon() => StateChanged();

    public override double Duration => 0.3;

    public override string Describe(bool english) => english
        ? (_manual ? "Corners: manual" : "Corners: automatic") : (_manual ? "角點：手動" : "角點：自動");

    protected override void DrawFrame(DrawingContext ctx, double t, double width)
    {
        double m = Lerp(_wasManual ? 1 : 0, _manual ? 1 : 0, t);   // 0 = arcs, 1 = dots
        var pen = Stroke(Foreground, width);
        var corners = new[] { new Point(5, 5), new Point(19, 5), new Point(19, 19), new Point(5, 19) };
        var dirs = new[] { (1, 1), (-1, 1), (-1, -1), (1, -1) };
        double arm = Lerp(4, 0.01, m);
        for (int i = 0; i < 4; i++)
        {
            var p = corners[i];
            var (dx, dy) = dirs[i];
            var g = new StreamGeometry();
            using (var s = g.Open())
            {
                s.BeginFigure(new Point(p.X, p.Y + dy * arm), false);
                s.QuadraticBezierTo(p, new Point(p.X + dx * arm, p.Y));
                s.EndFigure(false);
            }
            ctx.DrawGeometry(null, pen, g);
            if (m > 0.01) ctx.DrawEllipse(Accent, null, p, 2.2 * m, 2.2 * m);
        }
        // the page outline the corners hold
        using (ctx.PushOpacity(0.55))
            ctx.DrawGeometry(null, Stroke(Foreground, width * 0.8), Geometry.Parse("M8.5,8.5 L15.5,8 L16,15.5 L8,15 Z"));
    }
}
