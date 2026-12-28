using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace DuplexScanPDF.Shell.UI.Branding;

/// <summary>The colours of the mark: leaf body, folded corner, main vein.</summary>
public readonly record struct LeafPalette(Color Body, Color Fold, Color Vein);

/// <summary>The Leaf mark, second version (D63; S4_0B_BRANDING_SPEC appendix A.1): a leaf leaning to the upper right
/// whose tip is cut off and folded back like the corner of a page (leaf = page), with one main vein, drawn in a
/// 120 x 120 design box. Small sizes drop detail: at 32 px or less the vein is thicker, at 16 px or less only the
/// leaf and its fold are drawn. Three palettes: light and dark pages inside the app, and the exe / window icon, which
/// must read on light and dark taskbars alike.</summary>
public static class LeafMark
{
    public const double Design = 120;

    public static readonly LeafPalette Light = new(Color.Parse("#426D28"), Color.Parse("#C0DD97"), Color.Parse("#EAF3DE"));
    public static readonly LeafPalette Dark = new(Color.Parse("#A8D588"), Color.Parse("#36552C"), Color.Parse("#36552C"));
    public static readonly LeafPalette Icon = new(Color.Parse("#639922"), Color.Parse("#C0DD97"), Color.Parse("#EAF3DE"));
    /// <summary>S4.3c1 (D88 A): the built-in export watermark, the Tk version's light brand blue (#80B7ED).</summary>
    public static readonly LeafPalette Watermark = new(Color.Parse("#80B7ED"), Color.Parse("#B9D7F5"), Color.Parse("#DCEBFA"));

    public static LeafPalette For(ThemeVariant? theme) => theme == ThemeVariant.Dark ? Dark : Light;

    /// <summary>The leaf body (tip cut along the fold line), the folded corner, and the main vein (a quadratic curve).</summary>
    public static readonly Geometry Body = Geometry.Parse("M18,97 C10,55 36,23 80,14 L103,37 C101,80 67,109 18,97 Z");
    public static readonly Geometry Fold = Geometry.Parse("M80,14 L103,37 L78,40 Z");
    public static readonly Point VeinStart = new(27, 89), VeinControl = new(49, 70), VeinEnd = new(69, 49);
    /// <summary>Where the leaf touches the page in the animation (the top-right corner of the page and the fold).</summary>
    public static readonly Point Corner = new(103, 14);
    /// <summary>The middle of the mark's outline, the turning point while it falls.</summary>
    public static readonly Point Centre = new(57, 58);

    /// <summary>Vein pen width in design units for a mark seen at <paramref name="pixelSize"/>, 0 = no vein.</summary>
    public static double VeinWidth(double pixelSize) => pixelSize <= 16 ? 0 : pixelSize <= 32 ? 9 : 6;

    /// <summary>Draws the mark into <paramref name="box"/> (kept square, centred) in the icon palette.</summary>
    public static void Draw(DrawingContext ctx, Rect box, double pixelSize) => Draw(ctx, box, pixelSize, Icon);

    /// <summary>Draws the mark into <paramref name="box"/> (kept square, centred). <paramref name="pixelSize"/> picks
    /// the detail level (the size the mark will be seen at, in device pixels).</summary>
    public static void Draw(DrawingContext ctx, Rect box, double pixelSize, LeafPalette palette)
    {
        double side = Math.Min(box.Width, box.Height);
        double scale = side / Design;
        var origin = new Point(box.X + (box.Width - side) / 2, box.Y + (box.Height - side) / 2);
        using (ctx.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(origin.X, origin.Y)))
        {
            ctx.DrawGeometry(new SolidColorBrush(palette.Body), null, Body);
            ctx.DrawGeometry(new SolidColorBrush(palette.Fold), null, Fold);
            double w = VeinWidth(pixelSize);
            if (w > 0) DrawVein(ctx, palette.Vein, w, 1);
        }
    }

    /// <summary>The main vein from the stem up to <paramref name="fraction"/> of its length (design coordinates).</summary>
    public static void DrawVein(DrawingContext ctx, Color colour, double width, double fraction)
    {
        if (fraction <= 0) return;
        var pen = new Pen(new SolidColorBrush(colour), width, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(VeinStart, false);
            int steps = Math.Max(2, (int)Math.Ceiling(24 * Math.Min(1, fraction)));
            for (int i = 1; i <= steps; i++)
            {
                double u = Math.Min(1, fraction) * i / steps;
                c.LineTo(QuadPoint(u));
            }
            c.EndFigure(false);
        }
        ctx.DrawGeometry(null, pen, g);
    }

    private static Point QuadPoint(double u)
    {
        double a = (1 - u) * (1 - u), b = 2 * (1 - u) * u, c = u * u;
        return new Point(a * VeinStart.X + b * VeinControl.X + c * VeinEnd.X, a * VeinStart.Y + b * VeinControl.Y + c * VeinEnd.Y);
    }
}

/// <summary>A control that shows the Leaf mark at its own size (window header, about), in the colours of the current
/// light or dark theme.</summary>
public sealed class LeafMarkView : Control
{
    public LeafMarkView() => ActualThemeVariantChanged += (_, _) => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        double scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        LeafMark.Draw(context, new Rect(Bounds.Size), Math.Min(Bounds.Width, Bounds.Height) * scaling, LeafMark.For(ActualThemeVariant));
    }
}
