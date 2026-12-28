using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering;
using Avalonia.Threading;

namespace DuplexScanPDF.Shell.UI.Branding;

/// <summary>The start-up animation, second version (S4_0B_BRANDING_SPEC appendix A.2), drawn over the window's content
/// while the shell loads underneath: a leaf sways down onto the top-right corner of a crooked page, the page turns
/// straight and the leaf's vein grows, the page fades leaving its corner as the leaf's fold (the mark), the name fades
/// in, then the mark moves into the home page's brand row (<see cref="DockTarget"/>) while the layer fades. 1.3 s in
/// all. Any click or key (the view forwards keys and window deactivation to <see cref="Skip"/>) ends it at once. With
/// <c>reducedMotion</c> it only shows the still mark for 0.4 s. Time comes from a stopwatch, so a slow frame never
/// makes it longer. It redraws on every frame of the window (TopLevel.RequestAnimationFrame); a slow background timer
/// makes sure it ends even when no frames come (minimised).</summary>
public sealed class SplashOverlay : Control, ICustomHitTest
{
    public const double Total = 1.3, ReducedTotal = 0.4;
    /// <summary>Where the home page's brand mark is, in this layer's coordinates (null or empty: fade in place).</summary>
    public Func<Rect?>? DockTarget { get; set; }
    /// <summary>Draws this moment instead of the clock (tests: frame strips); the clock still ends the animation.</summary>
    internal double? FixedTime { get; set; }
    /// <summary>Where the mark was last drawn (tests).</summary>
    public Rect DockedTo { get; private set; }
    private readonly string _word;
    private readonly bool _reduced;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DispatcherTimer _timer;
    private bool _finished;

    public SplashOverlay(string word, bool reducedMotion)
    {
        Name = "Splash";
        _word = word;
        _reduced = reducedMotion;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, (_, _) => Tick());
        _timer.Start();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        TopLevel.GetTopLevel(this)?.RequestAnimationFrame(OnFrame);
    }

    private void OnFrame(TimeSpan _)
    {
        Tick();
        if (!_finished) TopLevel.GetTopLevel(this)?.RequestAnimationFrame(OnFrame);
    }

    /// <summary>Raised once, when the animation ends or is skipped; the argument is how long it was shown (ms).</summary>
    public event Action<double>? Finished;
    public bool IsFinished => _finished;
    public bool ReducedMotion => _reduced;
    public double Duration => _reduced ? ReducedTotal : Total;
    public double ElapsedSeconds => _clock.Elapsed.TotalSeconds;

    public bool HitTest(Point point) => !_finished;

    public void Skip() => Finish();

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        e.Handled = true;
        Finish();
    }

    /// <summary>Frame and timer ticks, and drawn frames, so far (tests).</summary>
    public int Ticks { get; private set; }
    public int Frames { get; private set; }

    private void Tick()
    {
        Ticks++;
        if (_finished) return;
        if (FixedTime is null && _clock.Elapsed.TotalSeconds >= Duration) Finish();
        else InvalidateVisual();
    }

    private void Finish()
    {
        if (_finished) return;
        _finished = true;
        _timer.Stop();
        IsHitTestVisible = false;
        Finished?.Invoke(_clock.Elapsed.TotalMilliseconds);
    }

    // ------------------------------------------------------------------ drawing
    private static double Clamp01(double v) => v < 0 ? 0 : v > 1 ? 1 : v;
    /// <summary>0..1 progress of <paramref name="t"/> through [a, b], eased out.</summary>
    private static double Span(double t, double a, double b)
    {
        double x = Clamp01((t - a) / (b - a));
        return 1 - (1 - x) * (1 - x) * (1 - x);
    }
    /// <summary>0..1 progress through [a, b], eased in and out.</summary>
    private static double Smooth(double t, double a, double b)
    {
        double x = Clamp01((t - a) / (b - a));
        return x * x * (3 - 2 * x);
    }
    private static double Lerp(double a, double b, double f) => a + (b - a) * f;
    private static Color Mix(Color a, Color b, double f) =>
        Color.FromRgb((byte)Math.Round(Lerp(a.R, b.R, f)), (byte)Math.Round(Lerp(a.G, b.G, f)), (byte)Math.Round(Lerp(a.B, b.B, f)));

    /// <summary>Where the leaf is while it falls (s = 0..1 through 0.15-0.65 s): offset in design units and turn in
    /// degrees. One sway only: 0 -> left 6 -> right 3 -> 0; +15 deg -> -5 deg -> 0.</summary>
    private static (double X, double Y, double Deg) Fall(double s)
    {
        double x = s < 0.4 ? Lerp(0, -6, Smooth(s, 0, 0.4)) : s < 0.75 ? Lerp(-6, 3, Smooth(s, 0.4, 0.75)) : Lerp(3, 0, Smooth(s, 0.75, 1));
        double y = -40 * (1 - Span(s, 0, 1));
        double deg = s < 0.6 ? Lerp(15, -5, Smooth(s, 0, 0.6)) : Lerp(-5, 0, Smooth(s, 0.6, 1));
        return (x, y, deg);
    }

    public override void Render(DrawingContext ctx)
    {
        if (_finished) return;
        Frames++;
        double t = FixedTime ?? _clock.Elapsed.TotalSeconds;
        var palette = LeafMark.For(ActualThemeVariant);
        var page = (this.FindResource("NcPage") as IBrush) ?? Brushes.White;
        var text = (this.FindResource("NcText") as IBrush) ?? Brushes.Black;
        double dock = _reduced ? 0 : Smooth(t, 1.05, Total);
        using (ctx.PushOpacity(_reduced ? 1 : 1 - dock)) ctx.FillRectangle(page, new Rect(Bounds.Size));

        var face = new Typeface(new FontFamily("Microsoft JhengHei UI, Microsoft JhengHei, PingFang TC, Noto Sans CJK TC, sans-serif"), FontStyle.Normal, FontWeight.Medium);
        var word = new FormattedText(_word, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, 40, text);
        const double mark = 150, gap = 20;
        double groupWidth = mark + gap + word.Width;
        double x0 = (Bounds.Width - groupWidth) / 2, y0 = (Bounds.Height - mark) / 2;
        var markBox = new Rect(x0, y0, mark, mark);
        double scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;

        if (_reduced)
        {
            LeafMark.Draw(ctx, markBox, mark * scaling, palette);
            ctx.DrawText(word, new Point(x0 + mark + gap, y0 + (mark - word.Height) / 2));
            return;
        }

        double groupAlpha = 1;
        if (dock > 0)
        {
            if (DockTarget?.Invoke() is { Width: > 0 } target)
                markBox = new Rect(Lerp(markBox.X, target.X, dock), Lerp(markBox.Y, target.Y, dock),
                    Lerp(markBox.Width, target.Width, dock), Lerp(markBox.Height, target.Height, dock));
            else groupAlpha = 1 - dock;
        }
        DockedTo = markBox;

        using (ctx.PushOpacity(groupAlpha))
        {
            double scale = markBox.Width / LeafMark.Design;
            using (ctx.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(markBox.X, markBox.Y)))
            {
                double pageAlpha = Span(t, 0, 0.15) * (1 - Span(t, 0.85, 1.05));
                double straight = Span(t, 0.65, 0.85);
                if (pageAlpha > 0)
                    using (ctx.PushOpacity(pageAlpha))
                        DrawPage(ctx, 1 - straight);
                if (t >= 0.15)
                {
                    var (dx, dy, deg) = Fall(Clamp01((t - 0.15) / 0.5));
                    var c = LeafMark.Centre;
                    var fall = Matrix.CreateTranslation(-c.X, -c.Y) * Matrix.CreateRotation(Math.PI / 180 * deg) * Matrix.CreateTranslation(c.X + dx, c.Y + dy);
                    using (ctx.PushOpacity(Span(t, 0.15, 0.3)))
                    using (ctx.PushTransform(fall))
                    {
                        ctx.DrawGeometry(new SolidColorBrush(palette.Body), null, LeafMark.Body);
                        LeafMark.DrawVein(ctx, palette.Vein, LeafMark.VeinWidth(markBox.Width * scaling), Span(t, 0.65, 0.85));
                    }
                }
                if (t >= 0.85)
                    using (ctx.PushOpacity(Span(t, 0.85, 0.95)))
                        ctx.DrawGeometry(new SolidColorBrush(Mix(Colors.White, palette.Fold, Span(t, 0.85, 1.05))), null, LeafMark.Fold);
            }
            double wordAlpha = Span(t, 0.85, 1.05) * (1 - dock);
            if (wordAlpha > 0)
                using (ctx.PushOpacity(wordAlpha))
                    ctx.DrawText(word, new Point(x0 + mark + gap - 8 * (1 - wordAlpha), y0 + (mark - word.Height) / 2));
        }
    }

    /// <summary>The page in the 120 design box, as large as the mark, turned about its top-right corner (where the leaf
    /// lands): <paramref name="crooked"/> 1 = 6 deg to the left with a shadow on its right half, 0 = straight and clean.</summary>
    private static void DrawPage(DrawingContext ctx, double crooked)
    {
        var p = LeafMark.Corner;
        var turn = Matrix.CreateTranslation(-p.X, -p.Y) * Matrix.CreateRotation(Math.PI / 180 * -6 * crooked) * Matrix.CreateTranslation(p.X, p.Y);
        using var _ = ctx.PushTransform(turn);
        var sheet = new Rect(16, 14, 87, 90);
        var gray = new SolidColorBrush(Color.Parse("#B4B2A9"));
        ctx.DrawRectangle(Brushes.White, new Pen(gray, 1), sheet, 3, 3);
        var line = new Pen(gray, 2, lineCap: PenLineCap.Round);
        foreach (var (y, right) in new[] { (34.0, 70.0), (46.0, 90.0), (58.0, 84.0), (70.0, 90.0), (82.0, 76.0), (94.0, 86.0) })
            ctx.DrawLine(line, new Point(26, y), new Point(right, y));
        if (crooked > 0)
            ctx.FillRectangle(new SolidColorBrush(Color.Parse("#444441"), 0.16 * crooked), new Rect(60, 14, 43, 90));
    }
}
