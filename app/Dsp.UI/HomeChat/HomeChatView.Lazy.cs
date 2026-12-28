using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;

namespace DuplexScanPDF.Shell.UI.HomeChat;

// S6.67 (spec 2.5, the user's choice A): a long conversation is drawn in steps. The newest lines come at once; the older ones stand as
// empty boxes of about their height and are drawn from the bottom up, a little at a time, so that the window does not stop.
public sealed partial class HomeChatView
{
    /// <summary>More lines than this not drawn yet: the older ones wait.</summary>
    internal const int DrawnAtOnce = 120;
    /// <summary>The newest lines, always drawn at once.</summary>
    internal const int NewestDrawn = 40;
    private static readonly TimeSpan StepTime = TimeSpan.FromMilliseconds(30), GapTime = TimeSpan.FromMilliseconds(16);

    /// <summary>A line not drawn yet: an empty box of about its height; the line goes into it.</summary>
    private sealed class Waiting(int index, ChatLine line) : Border
    {
        public int Index { get; } = index;
        public ChatLine Line { get; } = line;
    }

    private int _drawing, _shownCount;
    private Guid _shownId;

    /// <summary>Whether <paramref name="box"/> is in the summary's fold (also inside a box it waited in; codex667 #1).</summary>
    private bool InFold(Control box)
    {
        if (_fold?.Content is not Panel old) return false;
        for (Control? c = box; c is not null; c = c.Parent as Control)
            if (old.Children.Contains(c)) return true;
        return false;
    }

    /// <summary>Whether line <paramref name="i"/> waits in this drawing (<paramref name="many"/>: many lines are not drawn yet).</summary>
    private bool Waits(bool many, int i, ChatLine line) =>
        many && i < _vm.Lines.Count - NewestDrawn && !line.Streaming && line.Role is "user" or "assistant";

    private Control WaitingBox(int i, ChatLine line) =>
        new Waiting(i, line) { Height = Math.Max(48, 28 + 24 * (line.Text.Length / 70 + line.Text.Count(c => c == '\n') + 1)) };

    /// <summary>What the list keeps of a box: the line itself once it is drawn.</summary>
    private static Control Own(Control box) => box is Waiting { Child: { } line } ? line : box;

    /// <summary>After the conversation was drawn: the lines still waiting, from the bottom up.</summary>
    private void DrawWaiting()
    {
        int turn = ++_drawing;
        var waiting = _boxes.OfType<Waiting>().Where(w => w.Child is null).Reverse().ToList();
        if (waiting.Count > 0) _ = DrawLater(turn, waiting);
    }

    /// <summary>A few at a time; between them the window answers the mouse and the keys (a short wait, not only a later turn).</summary>
    private async Task DrawLater(int turn, List<Waiting> waiting)
    {
        for (int at = 0; at < waiting.Count && turn == _drawing;)
        {
            await Task.Delay(GapTime);
            if (turn == _drawing) at = DrawSome(waiting, at);
        }
    }

    /// <summary>The first box of the list that reaches the top of the screen.</summary>
    private Control? Anchor()
    {
        var kids = _lines.Children;
        double y = _scroll.Offset.Y;
        int lo = 0, hi = kids.Count - 1, found = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (kids[mid].Bounds.Bottom > y) { found = mid; hi = mid - 1; }
            else lo = mid + 1;
        }
        return found < 0 ? null : kids[found];
    }

    private int DrawSome(List<Waiting> waiting, int from)
    {
        bool end = AtEnd();
        var time = Stopwatch.StartNew();
        int at = from;
        while (at < waiting.Count && (at == from || time.Elapsed < StepTime))
        {
            // a few at a time, each few laid out at once: the time they take is counted
            // S6.68 (review): what is at the top of the screen stays there (side-by-side columns share one row's height)
            var anchor = Anchor();
            double was = anchor?.Bounds.Y ?? 0;
            for (int n = 0; n < 8 && at < waiting.Count; n++, at++) Draw(waiting[at]);
            _lines.UpdateLayout();
            double moved = anchor is null ? 0 : anchor.Bounds.Y - was;
            if (end) _scroll.ScrollToEnd();
            else if (moved != 0) _scroll.Offset = new Vector(_scroll.Offset.X, Math.Max(0, _scroll.Offset.Y + moved));
        }
        return at;
    }

    /// <summary>Draws a waiting line now; its height before, when it was above the screen (the part above then becomes higher).</summary>
    private double? Draw(Waiting w)
    {
        if (w.Child is not null) return null;
        double top = w.TranslatePoint(default, _lines)?.Y ?? double.MaxValue, was = w.Bounds.Height;
        var line = Line(w.Index, w.Line);
        w.Height = double.NaN;
        w.Child = line;
        if (w.Index < _boxes.Count && ReferenceEquals(_boxes[w.Index], w)) _boxes[w.Index] = line;
        return top + was <= _scroll.Offset.Y ? was : null;          // on the screen or below it: nothing above moves
    }

    /// <summary>Line <paramref name="i"/> is drawn (to be shown, found or jumped to).</summary>
    private Control Drawn(int i)
    {
        if (i < 0 || i >= _boxes.Count) return null!;
        if (_boxes[i] is Waiting w)
        {
            Draw(w);
            _lines.UpdateLayout();
        }
        return _boxes[i];
    }

    private bool AtEnd() => _scroll.Offset.Y >= _scroll.Extent.Height - _scroll.Viewport.Height - 2;
}
