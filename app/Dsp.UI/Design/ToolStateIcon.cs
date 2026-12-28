using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>S4.9 spec 4 (flow style, `_handoff/s4_9_icon_styles/flow-*.svg`): how the pen state icon draws a
/// <see cref="ToolState"/> in a 24 x 24 design box. Only the stroke itself, on a transparent background:
/// pen = smooth S curve; pencil = fine grain (dots over a faint line); highlighter = wide, flat-ended, see-through band;
/// mosaic = 4 x 4 cells in grey, larger with strength; select = dashed frame in the pen's colour. Straight = a straight
/// line; pressure = thinner ends. A colour that would be hard to see on the backdrop gets a 1 px outline in the text
/// colour (spec 4.3). Pure: the same arguments draw the same pixels.</summary>
public static class ToolGlyph
{
    public const double Design = 24;
    private const int Samples = 48;
    private static readonly double[] MosaicAlpha = [.85, .35, .75, .2, .3, .8, .25, .9, .7, .2, .85, .4, .25, .75, .35, .8];
    private static readonly Point[] Curve = SampleCurve(new(4, 18), new(10, 18), new(8, 6), new(20, 6));
    private static readonly Point[] Line = SampleLine(new(5, 18), new(19, 6));
    private static readonly Point[] Band = SampleLine(new(4, 13), new(20, 11));

    /// <summary>Spec 4.2: a brush width of 0.2 to 24 pt as a stroke width in design units, on a log scale (1 to 12 px
    /// in a 48 px icon); every step stays visible and the widest never fills the icon.</summary>
    public static double LineWidth(double points) => 0.5 + 5.5 * Math.Log(Math.Clamp(points, 0.2, 24) / 0.2) / Math.Log(120);

    /// <summary>Whether <paramref name="state"/> gets the contrast outline on <paramref name="backdrop"/> (spec 4.3:
    /// the stroke as drawn, blended with its opacity, under 3:1 against the backdrop; fine grain - the pencil, or a
    /// stroke under 3 px - asks 4.5:1, as WCAG does for small text, since its pixels are rarely fully covered).
    /// <paramref name="pixelsPerUnit"/>: icon size / 24.</summary>
    public static bool NeedsOutline(ToolState state, Color backdrop, double pixelsPerUnit = 2) =>
        Outlined(state.Tool, state.Rgb, state.DrawnOpacity, Math.Max(LineWidth(state.Width), 1 / pixelsPerUnit) * pixelsPerUnit, backdrop);

    private static bool Outlined(string tool, Color rgb, double opacity, double widthPx, Color backdrop)
    {
        if (tool == "mosaic") return false;
        double need = tool == "pencil" || (tool != "select" && widthPx < 3) ? 4.5 : 3;
        return LeafColors.Contrast(Blend(rgb, opacity, backdrop), backdrop) < need;
    }

    /// <summary>Draws <paramref name="state"/> inside <paramref name="box"/>. <paramref name="text"/>: the theme's text
    /// colour (mosaic cells, outline); <paramref name="backdrop"/>: what the icon sits on, null for no outline;
    /// <paramref name="t"/> 0..1 animates from <paramref name="from"/>.</summary>
    public static void Draw(DrawingContext ctx, ToolState state, Rect box, Color text, Color? backdrop = null, double t = 1, ToolState? from = null)
    {
        double side = Math.Min(box.Width, box.Height);
        if (side <= 0) return;
        double px = side / Design;
        var origin = new Point(box.X + (box.Width - side) / 2, box.Y + (box.Height - side) / 2);
        using (ctx.PushTransform(Matrix.CreateScale(px, px) * Matrix.CreateTranslation(origin.X, origin.Y)))
            Frame(ctx, from, state, t, px, text, backdrop);
    }

    /// <summary>One frame in design units (already scaled by <paramref name="px"/> pixels per unit). Spec 4.4: a change
    /// that keeps the path morphs colour, width and opacity; any other fades the old stroke out and draws the new one
    /// from its start.</summary>
    internal static void Frame(DrawingContext ctx, ToolState? from, ToolState to, double t, double px, Color text, Color? backdrop)
    {
        t = Math.Clamp(t, 0, 1);
        if (from is null || t >= 1)
        {
            Paint(ctx, to, Look.Of(to), 1, px, text, backdrop);
            return;
        }
        if (from.SamePath(to))
        {
            Paint(ctx, to, Look.Lerp(Look.Of(from), Look.Of(to), t), 1, px, text, backdrop);
            return;
        }
        double fade = Math.Clamp(1 - t / 0.3, 0, 1);
        if (fade > 0)
            using (ctx.PushOpacity(fade))
                Paint(ctx, from, Look.Of(from), 1, px, text, backdrop);
        double grow = Math.Clamp((t - 0.2) / 0.8, 0, 1);
        if (grow > 0) Paint(ctx, to, Look.Of(to), grow, px, text, backdrop);
    }

    private readonly record struct Look(Color Rgb, double Width, double Opacity)
    {
        public static Look Of(ToolState s) => new(s.Rgb, s.Width, s.DrawnOpacity);

        public static Look Lerp(Look a, Look b, double t) => new(
            Color.FromRgb(Mix(a.Rgb.R, b.Rgb.R, t), Mix(a.Rgb.G, b.Rgb.G, t), Mix(a.Rgb.B, b.Rgb.B, t)),
            a.Width + (b.Width - a.Width) * t, a.Opacity + (b.Opacity - a.Opacity) * t);

        private static byte Mix(byte a, byte b, double t) => (byte)Math.Round(a + (b - a) * t);
    }

    private static void Paint(DrawingContext ctx, ToolState shape, Look look, double grow, double px, Color text, Color? backdrop)
    {
        double one = 1 / px;
        double w = Math.Max(LineWidth(look.Width), one);
        var ink = new SolidColorBrush(look.Rgb, look.Opacity);
        bool outline = backdrop is { } bg && Outlined(shape.Tool, look.Rgb, look.Opacity, w * px, bg);
        var edge = new SolidColorBrush(text);
        switch (shape.Tool)
        {
            case "mosaic": Mosaic(ctx, shape.MosaicStrength, grow, text); break;
            case "select": Select(ctx, ink, outline ? edge : null, grow, one); break;
            case "highlighter": Highlighter(ctx, ink, outline ? edge : null, w, grow, one); break;
            case "pencil": Pencil(ctx, shape, ink, look, outline ? edge : null, w, grow, one); break;
            default: Pen(ctx, shape, ink, outline ? edge : null, w, grow, one); break;
        }
        if (look.Opacity < 0.15 && shape.Tool != "mosaic")
        {
            // spec 4.3: a small checker in the corner says "very see-through"
            var check = new SolidColorBrush(text, 0.35);
            ctx.DrawRectangle(check, null, new Rect(19.5, 19.5, 1.5, 1.5));
            ctx.DrawRectangle(check, null, new Rect(21, 21, 1.5, 1.5));
        }
    }

    private static bool Tapered(ToolState s) => s.Pressure && !s.Straight && s.Tool is "pen" or "pencil";

    /// <summary>Spec 4.1 pressure: the width along the stroke (0..1 of its length); thin ends, full in the middle.</summary>
    private static double Taper(double s) => 0.3 + 0.7 * Math.Sin(Math.PI * Math.Clamp(s, 0, 1));

    private static void Pen(DrawingContext ctx, ToolState s, IBrush ink, IBrush? edge, double w, double grow, double one)
    {
        var path = s.Straight ? Line : Curve;
        var (pts, at) = Partial(path, grow);
        if (pts.Count < 2) return;
        if (Tapered(s))
        {
            var poly = Ribbon(pts, at, w);
            if (edge is not null) ctx.DrawGeometry(null, new Pen(edge, 2 * one, lineJoin: PenLineJoin.Round), poly);
            ctx.DrawGeometry(ink, null, poly);
            return;
        }
        var g = Polyline(pts);
        if (edge is not null) ctx.DrawGeometry(null, new Pen(edge, w + 2 * one, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), g);
        ctx.DrawGeometry(null, new Pen(ink, w, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), g);
    }

    private static void Pencil(DrawingContext ctx, ToolState s, IBrush ink, Look look, IBrush? edge, double w, double grow, double one)
    {
        var path = s.Straight ? Line : Curve;
        var (pts, at) = Partial(path, grow);
        if (pts.Count < 2) return;
        // the faint line under the grain
        ctx.DrawGeometry(null, new Pen(new SolidColorBrush(look.Rgb, look.Opacity * 0.35), Math.Max(w * 0.45, one), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), Polyline(pts));
        double dot = Math.Max(w * 0.6, one);
        double step = Math.Max(dot * 1.35, 2 * one);
        double total = Length(path);
        double reach = total * grow;
        var dots = new List<(Point P, double R)>();
        for (double d = 0; d <= reach + 1e-9; d += step)
        {
            double r = dot / 2 * (Tapered(s) ? Taper(d / total) : 1);
            dots.Add((PointAt(path, d), Math.Max(r, one / 2)));
        }
        if (edge is not null)
            foreach (var (p, r) in dots) ctx.DrawEllipse(edge, null, p, r + one, r + one);
        var grain = new StreamGeometry();
        using (var c = grain.Open())
            foreach (var (p, r) in dots)
            {
                c.BeginFigure(new Point(p.X - r, p.Y), true);
                c.ArcTo(new Point(p.X + r, p.Y), new Size(r, r), 0, false, SweepDirection.Clockwise);
                c.ArcTo(new Point(p.X - r, p.Y), new Size(r, r), 0, false, SweepDirection.Clockwise);
                c.EndFigure(true);
            }
        ctx.DrawGeometry(ink, null, grain);
    }

    private static void Highlighter(DrawingContext ctx, IBrush ink, IBrush? edge, double w, double grow, double one)
    {
        var a = Band[0];
        var b = Band[^1];
        var end = new Point(a.X + (b.X - a.X) * grow, a.Y + (b.Y - a.Y) * grow);
        if (Distance(a, end) < 0.01) return;
        var n = Normal(a, end) * (w / 2);
        var poly = new StreamGeometry();
        using (var c = poly.Open())
        {
            c.BeginFigure(a + n, true);
            c.LineTo(end + n);
            c.LineTo(end - n);
            c.LineTo(a - n);
            c.EndFigure(true);
        }
        if (edge is not null) ctx.DrawGeometry(null, new Pen(edge, 2 * one, lineJoin: PenLineJoin.Miter), poly);
        ctx.DrawGeometry(ink, null, poly);
    }

    private static void Select(DrawingContext ctx, IBrush ink, IBrush? edge, double grow, double one)
    {
        // dashes 2 units, gaps 1.5 units; while the change plays the dashes march once round
        const double th = 1.25, dash = 2, gap = 1.5;
        double offset = (1 - grow) * (dash + gap) * 2;
        var rect = new Rect(4.5, 4.5, 15, 15);
        if (edge is not null)
        {
            double t2 = th + 2 * one;
            ctx.DrawRectangle(null, new Pen(edge, t2, new DashStyle([(dash + 2 * one) / t2, Math.Max(gap - 2 * one, 0.1) / t2], (offset + one) / t2)), rect, 2, 2);
        }
        ctx.DrawRectangle(null, new Pen(ink, th, new DashStyle([dash / th, gap / th], offset / th)), rect, 2, 2);
    }

    private static void Mosaic(DrawingContext ctx, int strength, double grow, Color text)
    {
        double cell = 3.0 + 0.4 * (Math.Clamp(strength, 1, 3) - 1), gap = 1.0;
        double total = 4 * cell + 3 * gap, x0 = (Design - total) / 2;
        for (int i = 0; i < 16; i++)
        {
            double show = Math.Clamp(grow * 17 - i, 0, 1);
            if (show <= 0) continue;
            int row = i / 4, col = i % 4;
            ctx.DrawRectangle(new SolidColorBrush(text, MosaicAlpha[i] * show), null,
                new Rect(x0 + col * (cell + gap), x0 + row * (cell + gap), cell, cell));
        }
    }

    // ---- paths

    private static Point[] SampleCurve(Point p0, Point p1, Point p2, Point p3)
    {
        var pts = new Point[Samples + 1];
        for (int i = 0; i <= Samples; i++)
        {
            double t = (double)i / Samples, u = 1 - t;
            pts[i] = new Point(
                u * u * u * p0.X + 3 * u * u * t * p1.X + 3 * u * t * t * p2.X + t * t * t * p3.X,
                u * u * u * p0.Y + 3 * u * u * t * p1.Y + 3 * u * t * t * p2.Y + t * t * t * p3.Y);
        }
        return pts;
    }

    private static Point[] SampleLine(Point a, Point b)
    {
        var pts = new Point[Samples + 1];
        for (int i = 0; i <= Samples; i++)
        {
            double t = (double)i / Samples;
            pts[i] = new Point(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
        }
        return pts;
    }

    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static double Length(Point[] path)
    {
        double sum = 0;
        for (int i = 1; i < path.Length; i++) sum += Distance(path[i - 1], path[i]);
        return sum;
    }

    private static Point PointAt(Point[] path, double distance)
    {
        for (int i = 1; i < path.Length; i++)
        {
            double seg = Distance(path[i - 1], path[i]);
            if (distance <= seg)
            {
                double f = seg <= 0 ? 0 : distance / seg;
                return new Point(path[i - 1].X + (path[i].X - path[i - 1].X) * f, path[i - 1].Y + (path[i].Y - path[i - 1].Y) * f);
            }
            distance -= seg;
        }
        return path[^1];
    }

    /// <summary>The first <paramref name="grow"/> of the path by length, and where each point sits along the whole path (0..1).</summary>
    private static (List<Point> Points, List<double> At) Partial(Point[] path, double grow)
    {
        double total = Length(path), reach = total * Math.Clamp(grow, 0, 1), walked = 0;
        var pts = new List<Point> { path[0] };
        var at = new List<double> { 0 };
        for (int i = 1; i < path.Length; i++)
        {
            double seg = Distance(path[i - 1], path[i]);
            if (walked + seg >= reach)
            {
                double f = seg <= 0 ? 0 : (reach - walked) / seg;
                pts.Add(new Point(path[i - 1].X + (path[i].X - path[i - 1].X) * f, path[i - 1].Y + (path[i].Y - path[i - 1].Y) * f));
                at.Add(reach / total);
                break;
            }
            walked += seg;
            pts.Add(path[i]);
            at.Add(walked / total);
        }
        return (pts, at);
    }

    private static Vector Normal(Point a, Point b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, len = Math.Sqrt(dx * dx + dy * dy);
        return len <= 0 ? new Vector(0, 0) : new Vector(-dy / len, dx / len);
    }

    private static Geometry Polyline(List<Point> pts)
    {
        var g = new StreamGeometry();
        using var c = g.Open();
        c.BeginFigure(pts[0], false);
        for (int i = 1; i < pts.Count; i++) c.LineTo(pts[i]);
        c.EndFigure(false);
        return g;
    }

    /// <summary>A pressure stroke: a filled outline whose width follows <see cref="Taper"/>.</summary>
    private static Geometry Ribbon(List<Point> pts, List<double> at, double w)
    {
        int n = pts.Count;
        var left = new Point[n];
        var right = new Point[n];
        for (int i = 0; i < n; i++)
        {
            var nv = Normal(pts[Math.Max(i - 1, 0)], pts[Math.Min(i + 1, n - 1)]) * (w / 2 * Taper(at[i]));
            left[i] = pts[i] + nv;
            right[i] = pts[i] - nv;
        }
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(left[0], true);
            for (int i = 1; i < n; i++) c.LineTo(left[i]);
            for (int i = n - 1; i >= 0; i--) c.LineTo(right[i]);
            c.EndFigure(true);
        }
        return g;
    }

    private static Color Blend(Color ink, double alpha, Color back)
    {
        alpha = Math.Clamp(alpha, 0, 1);
        byte M(byte f, byte b) => (byte)Math.Round(f * alpha + b * (1 - alpha));
        return Color.FromRgb(M(ink.R, back.R), M(ink.G, back.G), M(ink.B, back.B));
    }
}

/// <summary>S4.9 (R2 spec 2, D118 A): the pen state icon at the start of ③'s action rail. One picture says the tool,
/// colour, width, opacity, straight and pressure; it redraws once when the state changes (0.45 s for a new stroke,
/// 0.2 s for colour / width / opacity), never while still, and not at all with interface animation off or while a
/// slider is dragged (<see cref="SetState"/> with animate false). Tooltip and accessible name:
/// <see cref="ToolState.Describe"/>.</summary>
public sealed class ToolStateIcon : StateIcon
{
    public const double StrokeSeconds = 0.45, MorphSeconds = 0.2;
    /// <summary>What the icon sits on (the rail by default); colours hard to see on it get an outline.</summary>
    public static readonly StyledProperty<IBrush?> BackdropProperty = AvaloniaProperty.Register<ToolStateIcon, IBrush?>(nameof(Backdrop));

    private ToolState _state = ToolState.Default, _from = ToolState.Default;
    private bool _morph;

    static ToolStateIcon() => AffectsRender<ToolStateIcon>(BackdropProperty);

    public ToolStateIcon()
    {
        Width = Height = 32;
        this[!BackdropProperty] = Leaf.Res("Bar");
        StateChanged(false);
    }

    public IBrush? Backdrop { get => GetValue(BackdropProperty); set => SetValue(BackdropProperty, value); }
    public ToolState State => _state;
    /// <summary>The change being shown is a morph (same path) rather than a new stroke.</summary>
    public bool Morphing => _morph;
    public override double Duration => _morph ? MorphSeconds : StrokeSeconds;

    /// <summary>Shows <paramref name="state"/>; <paramref name="animate"/> false jumps to it (slider drags).</summary>
    public void SetState(ToolState state, bool animate = true)
    {
        if (state == _state) return;
        _from = _state;
        _morph = state.SamePath(_state);
        _state = state;
        StateChanged(animate);
    }

    public override string Describe(bool english) => _state.Describe(english);

    protected override void DrawFrame(DrawingContext ctx, double t, double width)
    {
        double px = Math.Min(Bounds.Width, Bounds.Height) / ToolGlyph.Design;
        if (px <= 0) return;
        var text = (Foreground as ISolidColorBrush)?.Color ?? Colors.Black;
        Color? back = (Backdrop as ISolidColorBrush)?.Color;
        ToolGlyph.Frame(ctx, _from, _state, t, px, text, back);
    }
}

/// <summary>S4.10 R2: one of ③'s colours as a dot (rail colour segment, colour list): the colour filled, a 1 px outline
/// in the text colour when the colour would fall under 3:1 on <see cref="Backdrop"/> (white and yellow on light,
/// black and dark grey on dark), an accent ring when <see cref="Selected"/>. Tooltip and accessible name: the colour's
/// name (S4.9: colours are named, never read as codes).</summary>
public sealed class LeafSwatch : Control
{
    public static readonly StyledProperty<IBrush?> BackdropProperty = AvaloniaProperty.Register<LeafSwatch, IBrush?>(nameof(Backdrop));
    public static readonly StyledProperty<IBrush?> TextProperty = AvaloniaProperty.Register<LeafSwatch, IBrush?>(nameof(Text));
    public static readonly StyledProperty<IBrush?> AccentProperty = AvaloniaProperty.Register<LeafSwatch, IBrush?>(nameof(Accent));
    private string _code = "#000000";
    private bool _selected, _english;

    static LeafSwatch() => AffectsRender<LeafSwatch>(BackdropProperty, TextProperty, AccentProperty);

    public LeafSwatch(string code = "#000000", bool english = false)
    {
        Width = Height = 24;
        _english = english;
        this[!BackdropProperty] = Leaf.Res("Bar");
        this[!TextProperty] = Leaf.Res("Text");
        this[!AccentProperty] = Leaf.Res("Accent");
        Code = code;
    }

    public IBrush? Backdrop { get => GetValue(BackdropProperty); set => SetValue(BackdropProperty, value); }
    public IBrush? Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public IBrush? Accent { get => GetValue(AccentProperty); set => SetValue(AccentProperty, value); }

    /// <summary>The colour code (one of <see cref="ToolState.Palette"/> or any #rrggbb).</summary>
    public string Code
    {
        get => _code;
        set
        {
            _code = value;
            string name = ColorName(value, _english);
            AutomationProperties.SetName(this, name);
            ToolTip.SetTip(this, name);
            InvalidateVisual();
        }
    }

    public bool Selected { get => _selected; set { _selected = value; InvalidateVisual(); } }

    /// <summary>The outline is drawn (the colour alone is under 3:1 on the backdrop).</summary>
    public bool Outlined => Backdrop is ISolidColorBrush b && LeafColors.Contrast(Rgb, b.Color) < 3;

    private Color Rgb => (ToolState.Default with { Color = _code }).Rgb;

    /// <summary>The colour's name in Chinese or English; its code when it is not one of ③'s seven.</summary>
    public static string ColorName(string code, bool english)
    {
        var key = (ToolState.Default with { Color = code }).ColorKey;
        return key is null ? code : global::DuplexScanPDF.Dsp.ShellText.Get(global::DuplexScanPDF.Dsp.ShellText.Lang(english), key);
    }

    public override void Render(DrawingContext context)
    {
        double side = Math.Min(Bounds.Width, Bounds.Height);
        if (side <= 0) return;
        var c = new Point(Bounds.Width / 2, Bounds.Height / 2);
        double r = side / 2 - 3;
        if (_selected && Accent is { } accent) context.DrawEllipse(null, new Pen(accent, 2), c, side / 2 - 1, side / 2 - 1);
        context.DrawEllipse(new SolidColorBrush(Rgb), Outlined && Text is { } t ? new Pen(t, 1) : null, c, r, r);
    }
}
