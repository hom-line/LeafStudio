using Avalonia;
using Avalonia.Media;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>S4.10 R4 (spec 3.2, D130 A): ⑥'s light mode in one icon - a sheet that shows what the mode does to a page.
/// <list type="bullet">
/// <item>Auto: the sheet with a small "A" at the top right.</item>
/// <item>Enhance text: a bright diagonal streak across the sheet and darker text lines.</item>
/// <item>Original colours: the sheet with its text lines and a soft shadow at the bottom left, as photographed.</item>
/// <item>Gray: the sheet in three grey bands.</item>
/// <item>Black and white: the sheet half black, half white.</item>
/// </list>
/// A change cross-fades in 0.2 s (none when interface animations are off).</summary>
public sealed class LightModeIcon : StateIcon
{
    public const double Seconds = 0.2;
    public static readonly LightMode[] Modes = [LightMode.Auto, LightMode.Enhance, LightMode.Original, LightMode.Gray, LightMode.BlackWhite, LightMode.Clear];
    private LightMode _mode = LightMode.Auto, _was = LightMode.Auto;

    public LightModeIcon() => StateChanged(false);

    public LightMode Mode => _mode;
    public override double Duration => Seconds;

    public void SetState(LightMode mode, bool animate = true)
    {
        if (mode == _mode) return;
        _was = _mode;
        _mode = mode;
        StateChanged(animate);
    }

    public static string Key(LightMode mode) => mode switch
    {
        LightMode.Enhance => "enhance",
        LightMode.Original => "original",
        LightMode.Gray => "gray",
        LightMode.BlackWhite => "bw",
        LightMode.Clear => "clear",
        _ => "auto",
    };

    public override string Describe(bool english) => Describe(_mode, english);

    public static string Describe(LightMode mode, bool english)
    {
        string lang = ShellText.Lang(english);
        return string.Format(ShellText.Get(lang, "lighticon.describe"), ShellText.Get(lang, "restore.light." + Key(mode)));
    }

    protected override void DrawFrame(DrawingContext ctx, double t, double width)
    {
        if (t < 1 && _was != _mode)
            using (ctx.PushOpacity(1 - t)) Draw(ctx, _was, width);
        using (ctx.PushOpacity(t < 1 && _was != _mode ? t : 1)) Draw(ctx, _mode, width);
    }

    private void Draw(DrawingContext ctx, LightMode mode, double width)
    {
        var ink = Foreground ?? Brushes.Black;
        var pen = Stroke(ink, width);
        var sheet = new Rect(3.5, 3.5, 13, 17);
        var outline = SheetGeometry(sheet);
        switch (mode)
        {
            case LightMode.Gray:
                using (ctx.PushGeometryClip(outline))
                {
                    var c = (ink as ISolidColorBrush)?.Color ?? Colors.Black;
                    for (int i = 0; i < 3; i++)
                        ctx.DrawRectangle(new SolidColorBrush(c, 0.18 + 0.22 * i), null, new Rect(sheet.X, sheet.Y + i * sheet.Height / 3, sheet.Width, sheet.Height / 3 + 0.2));
                }
                break;
            case LightMode.BlackWhite:
                using (ctx.PushGeometryClip(outline))
                    ctx.DrawRectangle(ink, null, new Rect(sheet.X, sheet.Y, sheet.Width / 2, sheet.Height));
                break;
            case LightMode.Original:
                using (ctx.PushGeometryClip(outline))
                {
                    var c = (ink as ISolidColorBrush)?.Color ?? Colors.Black;
                    var shadow = new RadialGradientBrush
                    {
                        Center = new RelativePoint(0, 1, RelativeUnit.Relative),
                        GradientOrigin = new RelativePoint(0, 1, RelativeUnit.Relative),
                        RadiusX = new RelativeScalar(1, RelativeUnit.Relative), RadiusY = new RelativeScalar(1, RelativeUnit.Relative),
                        GradientStops = { new GradientStop(Color.FromArgb(110, c.R, c.G, c.B), 0), new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1) },
                    };
                    ctx.DrawRectangle(shadow, null, sheet);
                }
                TextLines(ctx, Stroke(ink, width * 0.8), sheet, 0.7);
                break;
            case LightMode.Enhance:
                using (ctx.PushGeometryClip(outline))
                    ctx.DrawLine(new Pen(Accent ?? ink, 3.2, lineCap: PenLineCap.Round), new Point(sheet.X - 2, sheet.Bottom - 2), new Point(sheet.Right + 2, sheet.Y + 2));
                TextLines(ctx, Stroke(ink, width), sheet, 1);
                break;
            case LightMode.Clear:
                TextLines(ctx, Stroke(ink, width), sheet, 1);
                var accent = Stroke(Accent ?? ink, width);
                ctx.DrawLine(accent, new Point(17, 5), new Point(22, 5));
                ctx.DrawLine(accent, new Point(19.5, 2.5), new Point(19.5, 7.5));
                break;
            default:
                TextLines(ctx, Stroke(ink, width * 0.8), sheet, 0.7);
                // a small "A" at the top right, in the accent colour
                var a = Stroke(Accent ?? ink, width);
                var g = new StreamGeometry();
                using (var s = g.Open())
                {
                    s.BeginFigure(new Point(16.5, 9.5), false); s.LineTo(new Point(19, 2.5)); s.LineTo(new Point(21.5, 9.5)); s.EndFigure(false);
                    s.BeginFigure(new Point(17.4, 7.2), false); s.LineTo(new Point(20.6, 7.2)); s.EndFigure(false);
                }
                ctx.DrawGeometry(null, a, g);
                break;
        }
        ctx.DrawGeometry(null, pen, outline);
    }

    private static void TextLines(DrawingContext ctx, Pen pen, Rect sheet, double opacity)
    {
        using (ctx.PushOpacity(opacity))
            for (int i = 0; i < 3; i++)
            {
                double y = sheet.Y + 7 + i * 3.4;
                ctx.DrawLine(pen, new Point(sheet.X + 3, y), new Point(sheet.Right - (i == 2 ? 6 : 3), y));
            }
    }

    private static Geometry SheetGeometry(Rect r) => Geometry.Parse(FormattableString.Invariant(
        $"M{r.X + 1},{r.Y} H{r.Right - 3.5} L{r.Right},{r.Y + 3.5} V{r.Bottom - 1} Q{r.Right},{r.Bottom} {r.Right - 1},{r.Bottom} H{r.X + 1} Q{r.X},{r.Bottom} {r.X},{r.Bottom - 1} V{r.Y + 1} Q{r.X},{r.Y} {r.X + 1},{r.Y} Z"));
}
