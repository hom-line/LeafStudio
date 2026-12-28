using Avalonia;
using Avalonia.Media;
using DuplexScanPDF.Shell.UI.Collection;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>S4.10 R3 (spec 2, D123 A): ①'s order in one icon.
/// <list type="bullet">
/// <item>Duplex reverse scan: two sheets, a U-turn arrow under them from the second back to the first (the back sides
/// come in reverse).</item>
/// <item>Direct name order: one sheet with a straight arrow down.</item>
/// <item>Odd page count allowed: a small single sheet at the bottom right.</item>
/// </list>
/// Changing the order draws the new arrow in 0.35 s while the sheets cross-fade; turning odd pages on or off slides the
/// small sheet in or fades it out in 0.2 s. Animations follow the interface-animation switch (StateIcon).</summary>
public sealed class OrderStateIcon : StateIcon
{
    public const double OrderSeconds = 0.35, OddSeconds = 0.2;
    private CollectionOrder _order = CollectionOrder.Duplex, _wasOrder = CollectionOrder.Duplex;
    private bool _odd, _wasOdd;
    private double _duration = OrderSeconds;

    public OrderStateIcon() => StateChanged(false);

    public CollectionOrder Order => _order;
    public bool AllowOdd => _odd;
    public override double Duration => _duration;

    /// <summary>Shows <paramref name="order"/> and <paramref name="allowOdd"/>; a change animates once unless
    /// <paramref name="animate"/> is false (a page rebuilt from the view model shows its state without playing).</summary>
    public void SetState(CollectionOrder order, bool allowOdd, bool animate = true)
    {
        if (order == _order && allowOdd == _odd) return;
        _duration = order != _order ? OrderSeconds : OddSeconds;
        _wasOrder = _order;
        _wasOdd = _odd;
        _order = order;
        _odd = allowOdd;
        StateChanged(animate);
    }

    public override string Describe(bool english) => Describe(_order, _odd, english);

    public static string Describe(CollectionOrder order, bool allowOdd, bool english)
    {
        string lang = global::DuplexScanPDF.Dsp.ShellText.Lang(english);
        string T(string key) => global::DuplexScanPDF.Dsp.ShellText.Get(lang, key);
        return T(order == CollectionOrder.Duplex ? "collection.order.duplex" : "collection.order.direct")
            + T("punct.comma") + T(allowOdd ? "ordericon.odd_on" : "ordericon.odd_off");
    }

    protected override void DrawFrame(DrawingContext ctx, double t, double width)
    {
        var pen = Stroke(Foreground, width);
        var accent = Stroke(Accent, width);
        bool orderChanged = _wasOrder != _order;
        // sheets: the old layout fades out while the new one fades in (only when the order changed)
        double newSheets = orderChanged ? t : 1;
        if (orderChanged && newSheets < 0.99)
            using (ctx.PushOpacity(1 - newSheets)) Sheets(ctx, pen, _wasOrder);
        using (ctx.PushOpacity(newSheets)) Sheets(ctx, pen, _order);
        // the arrow of the new order is drawn from its start to its end
        Arrow(ctx, accent, _order, orderChanged ? t : 1);
        // the small odd sheet slides in from the right, or fades out
        double odd = Lerp(_wasOdd ? 1 : 0, _odd ? 1 : 0, _wasOdd != _odd ? t : 1);
        if (odd > 0.01)
            using (ctx.PushOpacity(odd))
                ctx.DrawGeometry(null, pen, Sheet(17 + 3 * (1 - odd), 14, 5.5, 7));
    }

    private static void Sheets(DrawingContext ctx, Pen pen, CollectionOrder order)
    {
        if (order == CollectionOrder.Duplex)
        {
            ctx.DrawGeometry(null, pen, Sheet(2, 2, 7.5, 10));
            ctx.DrawGeometry(null, pen, Sheet(11, 2, 7.5, 10));
        }
        else
        {
            ctx.DrawGeometry(null, pen, Sheet(4.5, 3, 10, 13));
        }
    }

    /// <summary>The arrow as a polyline (so it can be drawn up to a fraction) plus its head at the end point.</summary>
    private static void Arrow(DrawingContext ctx, Pen pen, CollectionOrder order, double upTo)
    {
        var points = order == CollectionOrder.Duplex ? UTurn() : [new Point(9.5, 6.5), new Point(9.5, 12.5)];
        double total = 0;
        for (int i = 1; i < points.Count; i++) total += Distance(points[i - 1], points[i]);
        double left = total * Math.Clamp(upTo, 0, 1);
        var g = new StreamGeometry();
        Point end = points[0], before = points[0];
        using (var s = g.Open())
        {
            s.BeginFigure(points[0], false);
            for (int i = 1; i < points.Count && left > 0; i++)
            {
                double d = Distance(points[i - 1], points[i]);
                var p = d <= left ? points[i] : points[i - 1] + (points[i] - points[i - 1]) * (left / d);
                s.LineTo(p);
                before = points[i - 1];
                end = p;
                left -= d;
            }
            s.EndFigure(false);
        }
        ctx.DrawGeometry(null, pen, g);
        if (upTo < 0.999 || Distance(before, end) < 0.01) return;
        // head: two short strokes back from the end along the last direction
        var dir = (end - before) / Distance(before, end);
        var normal = new Vector(-dir.Y, dir.X);
        var h = new StreamGeometry();
        using (var s = h.Open())
        {
            s.BeginFigure(end - dir * 2.2 + normal * 2.2, false);
            s.LineTo(end);
            s.LineTo(end - dir * 2.2 - normal * 2.2);
            s.EndFigure(false);
        }
        ctx.DrawGeometry(null, pen, h);
    }

    /// <summary>A U turn under the sheets, from the second back to the first: the back sides come in reverse.</summary>
    private static List<Point> UTurn()
    {
        var points = new List<Point> { new(14.75, 13.5), new(14.75, 15.5) };
        for (int i = 1; i < 12; i++)
        {
            double a = Math.PI * i / 12;
            points.Add(new Point(10.5 + 4.25 * Math.Cos(a), 15.5 + 4.25 * Math.Sin(a)));
        }
        points.Add(new Point(6.25, 15.5));
        points.Add(new Point(6.25, 13.5));
        return points;
    }

    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static Geometry Sheet(double x, double y, double w, double h)
    {
        double fold = Math.Min(3, w / 3);
        return Geometry.Parse(FormattableString.Invariant(
            $"M{x + 1},{y} H{x + w - fold} L{x + w},{y + fold} V{y + h - 1} Q{x + w},{y + h} {x + w - 1},{y + h} H{x + 1} Q{x},{y + h} {x},{y + h - 1} V{y + 1} Q{x},{y} {x + 1},{y} Z"));
    }
}
