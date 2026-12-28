using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.CodeCompletion;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using DuplexScanPDF.Shell.UI.Design;

namespace LeafStem.UI.Workbench;

/// <summary>S6.75 (L6 A): a wavy line under each problem: red for an error, yellow for a warning, the accent for the others.</summary>
internal sealed class ProblemMarks(Func<IReadOnlyList<WorkbenchProblem>> problems, Func<string, IBrush?> brush) : IBackgroundRenderer
{
    public KnownLayer Layer => KnownLayer.Selection;

    public void Draw(TextView view, DrawingContext drawing)
    {
        var all = problems();
        if (all.Count == 0 || !view.VisualLinesValid || view.VisualLines.Count == 0 || view.Document is not { } document) return;
        int first = view.VisualLines[0].FirstDocumentLine.LineNumber - 1, last = view.VisualLines[^1].LastDocumentLine.LineNumber - 1;
        foreach (var problem in all)
        {
            if (problem.EndLine0 < first) continue;
            if (problem.Line0 > last) break;
            var (start, end) = CodeView.Span(document, problem);
            if (end <= start) end = Math.Min(document.TextLength, start + 1);
            if (end <= start) continue;
            var pen = new Pen(brush(problem.Severity switch { 1 => "Danger", 2 => "Warn", _ => "Accent" }), 1);
            foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(view, new TextSegment { StartOffset = start, EndOffset = end }))
            {
                var wave = new StreamGeometry();
                using (var line = wave.Open())
                {
                    double y = rect.Bottom - 1.5, x = rect.Left;
                    line.BeginFigure(new Point(x, y), false);
                    for (bool up = true; x < rect.Right; up = !up)
                    {
                        x = Math.Min(rect.Right, x + 2);
                        line.LineTo(new Point(x, up ? y - 1.5 : y));
                    }
                    line.EndFigure(false);
                }
                drawing.DrawGeometry(null, pen, wave);
            }
        }
    }
}

/// <summary>One word of the completion list.</summary>
internal sealed class CompletionWord(WorkbenchCompletion word) : ICompletionData
{
    public Avalonia.Media.IImage? Image => null;
    public string Text => word.Label;
    public object Content => word.Label;
    public object? Description => word.Detail.Length > 0 ? word.Detail : null;
    public double Priority => 0;
    public void Complete(TextArea textArea, ISegment completionSegment, EventArgs insertionRequestEventArgs) =>
        textArea.Document.Replace(completionSegment, word.Insert);
}

internal sealed partial class CodeView
{
    private ProblemMarks? _problemMarks;
    private CompletionWindow? _completion;
    private int _hovering, _completing;

    /// <summary>S6.75: the problems of the tab shown; the page says which.</summary>
    public Func<DocumentTab?, IReadOnlyList<WorkbenchProblem>> ProblemsFor { get; set; } = _ => [];
    /// <summary>What to show for a place (0-based line, UTF-16 column): the server's words or the built-in line; null: nothing.</summary>
    public Func<DocumentTab, int, int, Task<string?>>? HoverFor { get; set; }
    /// <summary>The words that may come at a place.</summary>
    public Func<DocumentTab, int, int, Task<IReadOnlyList<WorkbenchCompletion>>>? CompletionFor { get; set; }

    /// <summary>For the tests: the completion list while it is open.</summary>
    internal CompletionWindow? Completion => _completion;
    /// <summary>For the tests: what the hover shows now ("" none).</summary>
    internal string HoverText { get; private set; } = "";

    /// <summary>The offsets of a problem in this text (its line and column may be past the end after typing).</summary>
    internal static (int Start, int End) Span(TextDocument document, WorkbenchProblem problem)
    {
        int Offset(int line0, int column0)
        {
            if (line0 >= document.LineCount) return document.TextLength;
            var line = document.GetLineByNumber(line0 + 1);
            return line.Offset + Math.Clamp(column0, 0, line.Length);
        }
        return (Offset(problem.Line0, problem.Column0), Offset(problem.EndLine0, problem.EndColumn0));
    }

    private void InstallLsp()
    {
        _problemMarks = new ProblemMarks(() => ProblemsFor(_tab), Brush);
        _area.TextView.BackgroundRenderers.Add(_problemMarks);
        _editor.AddHandler(TextEditor.PointerHoverEvent, (_, e) => _ = Hover(e), handledEventsToo: true);
        _editor.AddHandler(TextEditor.PointerHoverStoppedEvent, (_, _) => HideHover(), handledEventsToo: true);
        _area.TextEntered += (_, e) =>
        {
            if (e.Text == "." && _area.Editing) _ = Complete();          // L4 A
        };
    }

    public void RedrawProblems() => _area.TextView.InvalidateLayer(KnownLayer.Selection);

    /// <summary>The problem at an offset, if any.</summary>
    internal WorkbenchProblem? ProblemAt(int offset) =>
        _editor.Document is { } document ? ProblemsFor(_tab).FirstOrDefault(p => Span(document, p) is var (s, e) && s <= offset && offset <= Math.Max(e, s + 1)) : null;

    private async Task Hover(PointerEventArgs e)
    {
        int mine = ++_hovering;
        if (Composing) return;          // M2 A
        if (_tab is not { Document: not null } tab || !ReferenceEquals(_editor.Document, tab.Document)) return;
        var view = _area.TextView;
        if (view.GetPositionFloor(e.GetPosition(view) + view.ScrollOffset) is not { } place) return;
        int offset = _editor.Document.GetOffset(place.Location);
        var parts = new List<string>();
        if (ProblemAt(offset) is { } problem) parts.Add(problem.Message);
        if (HoverFor is { } ask && await ask(tab, place.Line - 1, place.Column - 1) is { Length: > 0 } said) parts.Add(Plain(said));
        if (mine != _hovering || parts.Count == 0 || Composing) return;
        ShowHover(string.Join("\n\n", parts));
    }

    /// <summary>Markdown's fences out: the words stay.</summary>
    private static string Plain(string said) => string.Join("\n", said.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Where(l => !l.TrimStart().StartsWith("```", StringComparison.Ordinal))).Trim();

    private void ShowHover(string text)
    {
        HoverText = text;
        var tip = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 560, FontFamily = Font, FlowDirection = FlowDirection.LeftToRight };
        ToolTip.SetTip(_area.TextView, tip);
        ToolTip.SetIsOpen(_area.TextView, true);
    }

    private void HideHover()
    {
        _hovering++;
        HoverText = "";
        ToolTip.SetIsOpen(_area.TextView, false);
        ToolTip.SetTip(_area.TextView, null);
    }

    /// <summary>Ctrl+I, or after a ".": the words that may come, over the word that is being written.</summary>
    public async Task Complete()
    {
        int mine = ++_completing;
        if (Composing || CompletionFor is not { } ask || _tab is not { Document: not null } tab || !_area.Editing || !ReferenceEquals(_editor.Document, tab.Document)) return;
        int caret = _editor.CaretOffset;
        var document = _editor.Document;
        int start = caret;
        while (start > 0 && (char.IsLetterOrDigit(document.GetCharAt(start - 1)) || document.GetCharAt(start - 1) == '_')) start--;
        var place = document.GetLocation(caret);
        int line = place.Line;
        var words = await ask(tab, place.Line - 1, place.Column - 1);
        if (mine != _completing || Composing || words.Count == 0 || !ReferenceEquals(_editor.Document, document) || _editor.CaretOffset < start || !_area.IsKeyboardFocusWithin) return;
        // codex675 #17: still writing the same word, on the same line, and still allowed to
        if (!_area.Editing || start > document.TextLength || document.GetLocation(start).Line != line || document.GetLocation(_editor.CaretOffset).Line != line) return;
        for (int k = start; k < _editor.CaretOffset; k++)
            if (!(char.IsLetterOrDigit(document.GetCharAt(k)) || document.GetCharAt(k) == '_')) return;
        _completion?.Close();
        var window = new CompletionWindow(_area) { StartOffset = start, EndOffset = _editor.CaretOffset, CloseWhenCaretAtBeginning = true, MinWidth = 220 };
        foreach (var word in words) window.CompletionList.CompletionData.Add(new CompletionWord(word));
        window.Closed += (_, _) => { if (ReferenceEquals(_completion, window)) _completion = null; };
        _completion = window;
        // the popup is outside the page, whose styles have the component's theme: it gets its own
        window.Styles.Add(new Avalonia.Markup.Xaml.Styling.StyleInclude(new Uri("avares://LeafStem.UI/")) { Source = new Uri("avares://AvaloniaEdit/Themes/Fluent/AvaloniaEdit.xaml") });
        // the list was made (and styled) with the window, before that theme was there
        if (window.CompletionList.Theme is null && window.CompletionList.TryFindResource(typeof(CompletionList), out object? theme) && theme is Avalonia.Styling.ControlTheme own)
            window.CompletionList.Theme = own;
        window.Show();
        // laid out now: until its list is made, a key that moves the cursor would make the component fail (CompletionList.SelectItemFiltering)
        if (TopLevel.GetTopLevel(window.CompletionList) is { } host) host.UpdateLayout();
        window.CompletionList.ApplyTemplate();
        if (window.CompletionList.ListBox is null)
        {
            window.Close();
            return;
        }
        window.CompletionList.SelectItem(_editor.CaretOffset > start ? document.GetText(start, _editor.CaretOffset - start) : "");
        window.CompletionList.SelectedItem ??= window.CompletionList.CompletionData.FirstOrDefault();          // Enter takes the first
    }

    /// <summary>Another tab, another column: what was shown for the old text goes.</summary>
    private void ForgetLsp()
    {
        StopComposing();
        _completing++;
        _completion?.Close();
        HideHover();
    }
}
