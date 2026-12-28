using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>The five style settings of ②'s next shape (or the selected one): line colour, fill, line width, line style
/// and opacity.</summary>
public sealed record ShapeStyle(string Stroke = "#000000", string Fill = "", double StrokeWidth = 2, string StrokeStyle = "solid", int Opacity = 100)
{
    public static readonly string[] Colours = ["#000000", "#ffffff", "#e53935", "#fb8c00", "#fdd835", "#43a047", "#1976d2", "#8e24aa", "#757575"];

    public static Color Rgb(string hex) => Color.TryParse(string.IsNullOrEmpty(hex) ? "#000000" : hex, out var c) ? Color.FromRgb(c.R, c.G, c.B) : Colors.Black;
}

/// <summary>S4.10 R4 (spec 3.1, D130 A): ②'s shape style in one icon - a small square whose outline has the line colour,
/// width (1 to 50 pt on a log scale, 1 to 4 design units) and style (solid, dashed, dotted), whose inside has the fill
/// (none = a faint hatch) and which is drawn at the opacity (never below 30 % so it stays visible). A colour hard to see
/// on the backdrop gets a thin outline in the text colour, as the pen icon does. A change morphs in 0.2 s.</summary>
public sealed class ShapeStyleIcon : StateIcon
{
    public const double Seconds = 0.2;
    public static readonly StyledProperty<IBrush?> BackdropProperty = AvaloniaProperty.Register<ShapeStyleIcon, IBrush?>(nameof(Backdrop));
    private ShapeStyle _style = new(), _was = new();

    static ShapeStyleIcon() => AffectsRender<ShapeStyleIcon>(BackdropProperty);

    public ShapeStyleIcon()
    {
        this[!BackdropProperty] = Leaf.Res("Bar");
        StateChanged(false);
    }

    /// <summary>What the icon sits on (decides the contrast outline); the rail's bar colour by default.</summary>
    public IBrush? Backdrop { get => GetValue(BackdropProperty); set => SetValue(BackdropProperty, value); }
    public ShapeStyle Style => _style;
    public override double Duration => Seconds;

    public void SetState(ShapeStyle style, bool animate = true)
    {
        if (style == _style) return;
        _was = _style;
        _style = style;
        StateChanged(animate);
    }

    /// <summary>The outline width in design units for a line width in points (log scale, 1 to 4).</summary>
    public static double LineWidth(double points) => 1 + 3 * Math.Log(Math.Clamp(points, 1, 50)) / Math.Log(50);

    /// <summary>The drawn opacity: never below 30 % so a nearly transparent shape still shows.</summary>
    public static double DrawnOpacity(int opacity) => 0.3 + 0.7 * Math.Clamp(opacity, 0, 100) / 100.0;

    /// <summary>Whether the line colour, as drawn, is under 3:1 against <paramref name="backdrop"/> (it then gets the
    /// thin outline).</summary>
    public static bool NeedsOutline(ShapeStyle s, Color backdrop) =>
        LeafColors.Contrast(Blend(ShapeStyle.Rgb(s.Stroke), DrawnOpacity(s.Opacity), backdrop), backdrop) < 3;

    public override string Describe(bool english) => Describe(_style, english);

    public static string Describe(ShapeStyle s, bool english)
    {
        string lang = ShellText.Lang(english);
        string T(string key) => ShellText.Get(lang, key);
        string Colour(string hex)
        {
            string key = "shapeicon.colour." + hex.ToLowerInvariant();
            string name = T(key);
            return name == key ? hex : name;
        }
        string fill = string.IsNullOrEmpty(s.Fill) ? T("shapeicon.no_fill") : string.Format(T("shapeicon.fill"), Colour(s.Fill));
        return string.Format(T("shapeicon.describe"), Colour(s.Stroke), s.StrokeWidth.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture),
            T("repair.stroke_style." + s.StrokeStyle), fill, Math.Clamp(s.Opacity, 0, 100));
    }

    protected override void DrawFrame(DrawingContext ctx, double t, double width)
    {
        var text = (Foreground as ISolidColorBrush)?.Color ?? Colors.Black;
        Color? backdrop = (Backdrop as ISolidColorBrush)?.Color;
        if (t >= 1 || _was == _style)
        {
            Paint(ctx, _style.StrokeStyle, ShapeStyle.Rgb(_style.Stroke), Fill(_style), LineWidth(_style.StrokeWidth), DrawnOpacity(_style.Opacity), text, backdrop, width);
            return;
        }
        // colour, fill, width and opacity morph; the line style switches half way
        string lineStyle = t < 0.5 ? _was.StrokeStyle : _style.StrokeStyle;
        var stroke = Mix(ShapeStyle.Rgb(_was.Stroke), ShapeStyle.Rgb(_style.Stroke), t);
        Color? fill = (Fill(_was), Fill(_style)) switch
        {
            ({ } a, { } b) => Mix(a, b, t),
            (null, { } b) => Color.FromArgb((byte)(255 * t), b.R, b.G, b.B),
            ({ } a, null) => Color.FromArgb((byte)(255 * (1 - t)), a.R, a.G, a.B),
            _ => null,
        };
        Paint(ctx, lineStyle, stroke, fill, Lerp(LineWidth(_was.StrokeWidth), LineWidth(_style.StrokeWidth), t),
            Lerp(DrawnOpacity(_was.Opacity), DrawnOpacity(_style.Opacity), t), text, backdrop, width);
    }

    private static Color? Fill(ShapeStyle s) => string.IsNullOrEmpty(s.Fill) ? null : ShapeStyle.Rgb(s.Fill);

    private static void Paint(DrawingContext ctx, string lineStyle, Color stroke, Color? fill, double lineWidth, double opacity, Color text, Color? backdrop, double hairline)
    {
        var square = new Rect(4.5, 4.5, 15, 15);
        using (ctx.PushOpacity(opacity))
        {
            if (fill is { } f) ctx.DrawRectangle(new SolidColorBrush(f), null, square, 2.5, 2.5);
            else
            {
                // no fill: a faint diagonal hatch
                using (ctx.PushClip(new RoundedRect(square, 2.5)))
                using (ctx.PushOpacity(0.35))
                {
                    var hatch = new Pen(new SolidColorBrush(text), hairline * 0.6);
                    for (double d = -12; d <= 15; d += 4.5) ctx.DrawLine(hatch, new Point(square.X + d, square.Bottom), new Point(square.X + d + 15, square.Y));
                }
            }
            bool outline = backdrop is { } bg && LeafColors.Contrast(Blend(stroke, opacity, bg), bg) < 3;
            if (outline)
                ctx.DrawRectangle(null, new Pen(new SolidColorBrush(text), lineWidth + 1.2, lineJoin: PenLineJoin.Round) { DashStyle = Dash(lineStyle, lineWidth + 1.2) }, square, 2.5, 2.5);
            var pen = new Pen(new SolidColorBrush(stroke), lineWidth, lineCap: lineStyle == "dot" ? PenLineCap.Round : PenLineCap.Flat, lineJoin: PenLineJoin.Round)
            {
                DashStyle = Dash(lineStyle, lineWidth),
            };
            ctx.DrawRectangle(null, pen, square, 2.5, 2.5);
        }
    }

    /// <summary>Dashes in units of the pen width: dash = 2.2 / gap 1.4 design units; dot = round dots 1.6 apart.</summary>
    private static IDashStyle? Dash(string style, double penWidth) => style switch
    {
        "dash" => new DashStyle([2.6 / penWidth + 1, 1.6 / penWidth + 0.6], 0),
        "dot" => new DashStyle([0.01, 1.8 / penWidth + 1.2], 0),
        _ => null,
    };

    private static Color Mix(Color a, Color b, double t) =>
        Color.FromRgb((byte)Math.Round(Lerp(a.R, b.R, t)), (byte)Math.Round(Lerp(a.G, b.G, t)), (byte)Math.Round(Lerp(a.B, b.B, t)));

    private static Color Blend(Color c, double alpha, Color under) => Color.FromRgb(
        (byte)Math.Round(c.R * alpha + under.R * (1 - alpha)),
        (byte)Math.Round(c.G * alpha + under.G * (1 - alpha)),
        (byte)Math.Round(c.B * alpha + under.B * (1 - alpha)));
}
