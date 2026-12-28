using Avalonia;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using AvaloniaEdit.Rendering;

// S6.83k (K5 A): moved here from LeafStem.UI/Workbench/CodeView.Ime.cs (same namespace); CodeInput takes any TextArea.
namespace LeafStem.UI.Workbench;

/// <summary>S6.75 (M1 A): what the input method is composing, drawn at the cursor and underlined; it is not in the text until it is committed.</summary>
public sealed class ComposingText : VisualLineElementGenerator
{
    public string Text { get; private set; } = "";
    public int Offset { get; private set; } = -1;

    public bool Set(string text, int offset)
    {
        if (Text == text && Offset == offset) return false;
        (Text, Offset) = (text, text.Length == 0 ? -1 : offset);
        return true;
    }

    public override int GetFirstInterestedOffset(int startOffset) => Text.Length > 0 && Offset >= startOffset ? Offset : -1;

    public override VisualLineElement? ConstructElement(int offset)
    {
        if (Text.Length == 0 || offset != Offset) return null;
        return new Composed(Text);
    }

    /// <summary>Takes no text of the document; its letters are underlined.</summary>
    private sealed class Composed(string text) : VisualLineElement(text.Length, 0)
    {
        public override TextRun CreateTextRun(int startVisualColumn, ITextRunConstructionContext context)
        {
            var run = context.GlobalTextRunProperties;
            var under = new GenericTextRunProperties(run.Typeface, run.FontRenderingEmSize, TextDecorations.Underline, run.ForegroundBrush,
                run.BackgroundBrush, run.BaselineAlignment, run.CultureInfo);
            int from = Math.Clamp(startVisualColumn - VisualColumn, 0, text.Length);
            return new TextCharacters(text.AsMemory(from), under);
        }
    }
}

/// <summary>S6.75: the editor's own link to the input method. The component's says it cannot show what is being composed (AvaloniaEdit #524).</summary>
public sealed class CodeInput(AvaloniaEdit.Editing.TextArea area, Action<string?> composing) : TextInputMethodClient
{
    public override Visual TextViewVisual => area.TextView;
    public override bool SupportsPreedit => true;
    public override bool SupportsSurroundingText => true;

    /// <summary>Where the cursor is, in the text view: the candidate window goes below it.</summary>
    public override Rect CursorRectangle
    {
        get
        {
            if (area.Document is null) return default;
            var caret = area.Caret.CalculateCaretRectangle();
            var scroll = area.TextView.ScrollOffset;
            return new Rect(caret.X - scroll.X, caret.Y - scroll.Y, Math.Max(1, caret.Width), caret.Height);
        }
    }

    public override string SurroundingText =>
        area.Document is { } doc && area.Caret.Line <= doc.LineCount && doc.GetLineByNumber(area.Caret.Line) is { } line
            ? doc.GetText(line.Offset, Math.Min(line.Length, 2000)) : "";

    /// <summary>In the cursor's line, from 0; a selection over more lines counts as none.</summary>
    public override TextSelection Selection
    {
        get
        {
            if (area.Document is not { } doc) return new TextSelection(0, 0);
            var line = doc.GetLineByNumber(area.Caret.Line);
            int caret = Math.Clamp(area.Caret.Offset - line.Offset, 0, line.Length);
            if (area.Selection.IsEmpty || area.Selection.SurroundingSegment is not { } segment
                || segment.Offset < line.Offset || segment.EndOffset > line.EndOffset) return new TextSelection(caret, caret);
            return new TextSelection(segment.Offset - line.Offset, segment.EndOffset - line.Offset);
        }
        set { }          // the input method does not move the cursor
    }

    public override void SetPreeditText(string? preeditText) => composing(preeditText);
    public override void SetPreeditText(string? preeditText, int? cursorPos) => composing(preeditText);

    public void Moved()
    {
        RaiseCursorRectangleChanged();
        RaiseSurroundingTextChanged();
        RaiseSelectionChanged();
    }

    /// <summary>The input method stops composing (another tab, read only).</summary>
    public void Stop() => RequestReset();
}

