using System.Globalization;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using LeafStem.Core.Models;

namespace LeafStem.UI.Workbench;

/// <summary>S6.74 (T5 A): before the line numbers, a mark at each test: ○ not run, ✓ passed, ✗ failed (◌ running, ⊘ skipped). A click runs
/// that one test. Where the text is being written, the marks follow it (the page finds them in the text again).</summary>
internal sealed class TestMargin : AbstractMargin
{
    public const double Wide = 16;
    private readonly Func<IReadOnlyList<DiscoveredTestCase>> _tests;
    private readonly Func<string, IBrush?> _brush;

    public event Action<DiscoveredTestCase>? Chosen;

    public TestMargin(Func<IReadOnlyList<DiscoveredTestCase>> tests, Func<string, IBrush?> brush)
    {
        (_tests, _brush) = (tests, brush);
        Cursor = new Cursor(StandardCursorType.Hand);
        ClipToBounds = true;
    }

    protected override Size MeasureOverride(Size availableSize) => new(_tests().Count > 0 ? Wide : 0, 0);

    protected override void OnTextViewChanged(TextView? oldTextView, TextView? newTextView)
    {
        if (oldTextView is not null) oldTextView.VisualLinesChanged -= Redraw;
        base.OnTextViewChanged(oldTextView, newTextView);
        if (newTextView is not null) newTextView.VisualLinesChanged += Redraw;
        InvalidateVisual();
    }

    private void Redraw(object? sender, EventArgs e) => InvalidateVisual();

    /// <summary>Drawn again, and as wide as it must be (none: no room taken).</summary>
    public void Again()
    {
        InvalidateMeasure();
        InvalidateVisual();
    }

    /// <summary>Where each mark is now (only the lines shown): for the drawing, the clicks and the tests.</summary>
    internal IEnumerable<(DiscoveredTestCase Test, Rect Place)> Places()
    {
        if (TextView is not { VisualLinesValid: true } view || view.Document is not { } document) yield break;
        double scroll = view.VerticalOffset;
        var seen = new HashSet<int>();
        // copilot674b #10: only the lines on the screen are looked at
        if (view.VisualLines is not { Count: > 0 } shownLines) yield break;
        int first = shownLines[0].FirstDocumentLine.LineNumber, last = shownLines[^1].LastDocumentLine.LineNumber;
        foreach (var test in _tests())
        {
            if (test.Line < first || test.Line > last || test.Line > document.LineCount || !seen.Add(test.Line)) continue;
            if (view.GetVisualLine(test.Line) is not { } shown) continue;          // folded away or not on the screen
            yield return (test, new Rect(0, shown.VisualTop - scroll, Wide, shown.Height));
        }
    }

    public override void Render(DrawingContext context)
    {
        var face = new Typeface(FontFamily.Default);
        foreach (var (test, place) in Places())
        {
            var text = new FormattedText(TestPane.Glyph(test.Status), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, Math.Min(13, place.Height * 0.8),
                _brush(TestPane.Colour(test.Status) is "Muted" ? "Accent" : TestPane.Colour(test.Status)) ?? Brushes.Gray);
            context.DrawText(text, new Point(place.X + (Wide - text.Width) / 2, place.Y + (place.Height - text.Height) / 2));
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        double y = e.GetPosition(this).Y;
        foreach (var (test, place) in Places())
        {
            if (y < place.Top || y > place.Bottom) continue;
            e.Handled = true;
            Chosen?.Invoke(test);
            return;
        }
    }
}
