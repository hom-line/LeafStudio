using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using LeafStem.Orchestrator.Search;
using LeafStem.UI.Controls;

namespace LeafStem.UI.Workbench;

// S6.83k (K1 A): EditorColours and SpanColourizer moved to Leaf.Design/Code/EditorColours.cs (same namespace).

/// <summary>Draws a box behind what 尋找 found, on the lines on the screen.</summary>
internal sealed class FoundMarks(Func<IBrush?> back, Func<IBrush?> border) : IBackgroundRenderer
{
    public IReadOnlyList<MatchSpan> Matches { get; set; } = [];
    public KnownLayer Layer => KnownLayer.Selection;

    public void Draw(TextView view, DrawingContext drawing)
    {
        if (Matches.Count == 0 || !view.VisualLinesValid || view.VisualLines.Count == 0) return;
        int from = view.VisualLines[0].FirstDocumentLine.Offset, to = view.VisualLines[^1].LastDocumentLine.EndOffset;
        var pen = border() is { } brush ? new Pen(brush) : null;
        for (int i = FirstAt(from); i < Matches.Count && Matches[i].StartIndex < to; i++)
        {
            var found = new BackgroundGeometryBuilder { CornerRadius = 2, AlignToWholePixels = true };
            found.AddSegment(view, new TextSegment { StartOffset = Matches[i].StartIndex, Length = Matches[i].Length });
            if (found.CreateGeometry() is { } shape) drawing.DrawGeometry(back(), pen, shape);
        }
    }

    /// <summary>The first match that ends after the place.</summary>
    internal int FirstAt(int offset)
    {
        int low = 0, high = Matches.Count;
        while (low < high)
        {
            int mid = (low + high) / 2;
            if (Matches[mid].StartIndex + Matches[mid].Length <= offset) low = mid + 1;
            else high = mid;
        }
        return low;
    }
}
