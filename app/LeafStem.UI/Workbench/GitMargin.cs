using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using LeafStem.Engine.Git;

namespace LeafStem.UI.Workbench;

/// <summary>S6.73: 4px beside the line numbers: green added, blue changed, red where lines were taken out. Of the saved file (G3 A). A click
/// on a mark shows the block (G4 A).</summary>
internal sealed class GitMargin : AbstractMargin
{
    public const double Wide = 4, Gap = 2;
    private readonly Func<IReadOnlyList<GitLineDiffHunk>> _hunks;
    private readonly Func<string, IBrush?> _brush;

    public event Action<GitLineDiffHunk, Rect>? Chosen;

    public GitMargin(Func<IReadOnlyList<GitLineDiffHunk>> hunks, Func<string, IBrush?> brush)
    {
        (_hunks, _brush) = (hunks, brush);
        Cursor = new Cursor(StandardCursorType.Hand);
        ClipToBounds = true;
    }

    protected override Size MeasureOverride(Size availableSize) => new(Wide + Gap * 2, 0);

    protected override void OnTextViewChanged(TextView? oldTextView, TextView? newTextView)
    {
        if (oldTextView is not null) oldTextView.VisualLinesChanged -= Redraw;
        base.OnTextViewChanged(oldTextView, newTextView);
        if (newTextView is not null) newTextView.VisualLinesChanged += Redraw;
        InvalidateVisual();
    }

    private void Redraw(object? sender, EventArgs e) => InvalidateVisual();

    /// <summary>Where each mark is now, in this margin: for the drawing, the clicks and the tests.</summary>
    internal IEnumerable<(GitLineDiffHunk Hunk, Rect Place)> Places()
    {
        if (TextView is not { VisualLinesValid: true } view || view.Document is not { } document) yield break;
        double scroll = view.VerticalOffset;
        foreach (var hunk in _hunks())
        {
            if (hunk.Kind == GitLineDiffKind.Deleted)
            {
                int after = Math.Clamp(hunk.NewStartLine, 0, document.LineCount);
                double y = after == 0 ? 0 : view.GetVisualTopByDocumentLine(after) + LineHeight(view, after);
                yield return (hunk, new Rect(Gap, y - scroll - 3, Wide + 2, 6));
                continue;
            }
            int first = Math.Clamp(hunk.StartLine, 1, document.LineCount), last = Math.Clamp(hunk.EndLine, first, document.LineCount);
            double top = view.GetVisualTopByDocumentLine(first), bottom = view.GetVisualTopByDocumentLine(last) + LineHeight(view, last);
            yield return (hunk, new Rect(Gap, top - scroll, Wide, Math.Max(2, bottom - top)));
        }
    }

    private static double LineHeight(TextView view, int line) =>
        view.GetVisualLine(line) is { } shown ? shown.Height : view.DefaultLineHeight;

    public override void Render(DrawingContext context)
    {
        double height = Bounds.Height;
        foreach (var (hunk, place) in Places())
        {
            if (place.Bottom < 0 || place.Top > height) continue;
            var brush = _brush(hunk.Kind switch { GitLineDiffKind.Added => "Success", GitLineDiffKind.Modified => "Info", _ => "Danger" }) ?? Brushes.Gray;
            if (hunk.Kind == GitLineDiffKind.Deleted)
            {
                var y = place.Center.Y;
                var geometry = new PolylineGeometry([new Point(Gap, y - 3), new Point(Gap + Wide + 2, y), new Point(Gap, y + 3)], true);
                context.DrawGeometry(brush, null, geometry);
            }
            else context.FillRectangle(brush, place);
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        double y = e.GetPosition(this).Y;
        foreach (var (hunk, place) in Places())
        {
            if (y < place.Top - 2 || y > place.Bottom + 2) continue;
            e.Handled = true;
            Chosen?.Invoke(hunk, place);
            return;
        }
    }
}
