using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>S4.10 R1 spec 1.2: the home page's only ornament, a faint leaf vein (one curved midrib and four side veins)
/// in the lower right corner, accent colour at 6 % opacity. Drawn once per layout; it never animates.</summary>
public sealed class LeafVein : Control
{
    public const double Alpha = 0.06;

    public override void Render(DrawingContext context)
    {
        var b = Bounds;
        if (b.Width < 200 || b.Height < 200) return;
        double s = Math.Min(Math.Min(b.Width, b.Height) * 0.55, 420);
        double x0 = b.Width - s * 1.05, y0 = b.Height - s * 1.02;
        var colour = this.TryFindResource(LeafColors.Key("Accent"), ActualThemeVariant, out object? v) && v is ISolidColorBrush brush ? brush.Color : Colors.Teal;
        var pen = new Pen(new SolidColorBrush(colour, Alpha), Math.Max(2, s / 70), lineCap: PenLineCap.Round);
        Point P(double x, double y) => new(x0 + x * s, y0 + y * s);
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(P(0.08, 0.95), false);
            c.CubicBezierTo(P(0.35, 0.75), P(0.55, 0.45), P(0.95, 0.08));
            c.EndFigure(false);
            foreach (var (t, side) in new[] { (0.30, 1.0), (0.45, -1.0), (0.60, 1.0), (0.75, -1.0) })
            {
                var start = P(0.08 + 0.87 * t, 0.95 - 0.87 * t);
                c.BeginFigure(start, false);
                var end = side > 0 ? P(0.08 + 0.87 * t + 0.22, 0.95 - 0.87 * t + 0.02) : P(0.08 + 0.87 * t - 0.02, 0.95 - 0.87 * t - 0.22);
                var ctrl = side > 0 ? P(0.08 + 0.87 * t + 0.10, 0.95 - 0.87 * t - 0.05) : P(0.08 + 0.87 * t + 0.05, 0.95 - 0.87 * t - 0.10);
                c.QuadraticBezierTo(ctrl, end);
                c.EndFigure(false);
            }
        }
        context.DrawGeometry(null, pen, g);
    }
}
