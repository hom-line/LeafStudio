using Avalonia;
using Avalonia.Media;
using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>How a list of notes is shown (S4.10 R5 spec 4.1, D138 A).</summary>
public enum NotesLayout { Cards, List }

/// <summary>How a list of notes is sorted (S4.10 R5 spec 4.1).</summary>
public enum NotesOrder { Modified, Title }

/// <summary>S4.10 R5 (spec 4.1, D138 A): the notes centre's view in one icon.
/// <list type="bullet">
/// <item>Cards: four small squares; list: three bars. A change morphs the squares into the bars (and back).</item>
/// <item>Sorted by date modified: a small clock at the bottom right; by title: a small "A". A change cross-fades it.</item>
/// </list>
/// A change takes 0.2 s (none when interface animations are off).</summary>
public sealed class ViewStateIcon : StateIcon
{
    public const double Seconds = 0.2;
    private NotesLayout _layout = NotesLayout.Cards, _wasLayout = NotesLayout.Cards;
    private NotesOrder _order = NotesOrder.Modified, _wasOrder = NotesOrder.Modified;

    // cards: a 2 x 2 grid in the top left; list: three bars (the fourth square folds into the third bar)
    private static readonly Rect[] CardRects = [new(2, 2, 5, 5), new(9, 2, 5, 5), new(2, 9, 5, 5), new(9, 9, 5, 5)];
    private static readonly Rect[] ListRects = [new(2, 3, 19, 2.6), new(2, 8.7, 19, 2.6), new(2, 14.4, 11, 2.6), new(2, 14.4, 11, 2.6)];

    public ViewStateIcon() => StateChanged(false);

    public NotesLayout Layout => _layout;
    public NotesOrder Order => _order;
    public override double Duration => Seconds;

    public void SetState(NotesLayout layout, NotesOrder order, bool animate = true)
    {
        if (layout == _layout && order == _order) return;
        _wasLayout = _layout;
        _wasOrder = _order;
        _layout = layout;
        _order = order;
        StateChanged(animate);
    }

    public override string Describe(bool english) => Describe(_layout, _order, english);

    public static string Describe(NotesLayout layout, NotesOrder order, bool english)
    {
        string lang = ShellText.Lang(english);
        return string.Format(ShellText.Get(lang, "viewicon.describe"),
            ShellText.Get(lang, layout == NotesLayout.List ? "viewicon.list" : "viewicon.cards"),
            ShellText.Get(lang, order == NotesOrder.Title ? "viewicon.sort.title" : "viewicon.sort.modified"));
    }

    protected override void DrawFrame(DrawingContext ctx, double t, double width)
    {
        var ink = Foreground ?? Brushes.Black;
        // squares <-> bars
        double from = _wasLayout == NotesLayout.List ? 1 : 0, to = _layout == NotesLayout.List ? 1 : 0;
        double k = Lerp(from, to, t);
        for (int i = 0; i < 4; i++)
        {
            Rect a = CardRects[i], b = ListRects[i];
            var r = new Rect(Lerp(a.X, b.X, k), Lerp(a.Y, b.Y, k), Lerp(a.Width, b.Width, k), Lerp(a.Height, b.Height, k));
            ctx.DrawRectangle(ink, null, r, Lerp(1.4, 1.3, k), Lerp(1.4, 1.3, k));
        }
        // the sort badge, cross-faded
        if (t < 1 && _wasOrder != _order)
            using (ctx.PushOpacity(1 - t)) Badge(ctx, _wasOrder, width);
        using (ctx.PushOpacity(t < 1 && _wasOrder != _order ? t : 1)) Badge(ctx, _order, width);
    }

    private void Badge(DrawingContext ctx, NotesOrder order, double width)
    {
        var pen = Stroke(Accent ?? Foreground, width);
        var centre = new Point(19, 19);
        if (order == NotesOrder.Modified)
        {
            ctx.DrawEllipse(null, pen, centre, 3.3, 3.3);
            ctx.DrawLine(pen, centre, new Point(19, 17.1));
            ctx.DrawLine(pen, centre, new Point(20.4, 19.8));
            return;
        }
        var g = new StreamGeometry();
        using (var s = g.Open())
        {
            s.BeginFigure(new Point(16.6, 22.3), false); s.LineTo(new Point(19, 15.7)); s.LineTo(new Point(21.4, 22.3)); s.EndFigure(false);
            s.BeginFigure(new Point(17.5, 20), false); s.LineTo(new Point(20.5, 20)); s.EndFigure(false);
        }
        ctx.DrawGeometry(null, pen, g);
    }
}
