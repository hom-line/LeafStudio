using System.Text;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using LeafStem.Engine.CodeIntel;
using LeafStem.UI.Controls;

namespace LeafStem.UI.Workbench;

/// <summary>S6.63: what the actions do with the text. Each changes it in one step, so that one 復原 takes it back, and the line ends stay as they are.</summary>
internal sealed partial class CodeView
{
    /// <summary>More than this around the cursor is not looked at when the selection grows: the window must not wait for it.</summary>
    private const int Around = 30_000;
    private readonly Stack<(int Start, int Length)> _smaller = new();
    private (int Start, int Length)? _grown;
    private ITextSourceVersion? _grownIn;

    /// <summary>A box of columns is selected; what works on lines does not fit it.</summary>
    public bool Boxed => _area.Selection is AvaloniaEdit.Editing.RectangleSelection;
    private bool SameText => _grownIn is { } was && _editor.Document.Version is { } now && was.BelongsToSameDocumentAs(now) && was.CompareAge(now) == 0;

    /// <summary>Selects and shows a place, also in a text that was opened only just now.</summary>
    public void GoTo(int start, int length)
    {
        _place = null;          // not where the reader was before
        Reveal(start, length);
        var (document, version) = (_editor.Document, _editor.Document.Version);
        Dispatcher.UIThread.Post(() =>          // the lines have their height only after the layout
        {
            if (ReferenceEquals(document, _editor.Document) && version.CompareAge(document.Version) == 0 && (_editor.SelectionStart, _editor.SelectionLength) == (start, length)) Reveal(start, length);
        }, DispatcherPriority.Background);
    }

    public bool CanFold(bool close) => _folding?.AllFoldings.Any(f => f.IsFolded != close) == true;

    public void FoldAll(bool close)
    {
        if (_folding is null) return;
        foreach (var fold in _folding.AllFoldings) fold.IsFolded = close;
        if (close && _folding.GetFoldingsContaining(_editor.CaretOffset).MinBy(f => f.StartOffset) is { } outer) _editor.CaretOffset = outer.StartOffset;
        _area.Caret.BringCaretToView();
    }

    // ------------------------------------------------------------------ 擴大選取
    public bool CanShrink => _smaller.Count > 0 && !Boxed && SameText && _grown == (_editor.SelectionStart, _editor.SelectionLength);

    public void Expand()
    {
        if (Boxed) return;
        var document = _editor.Document;
        var now = (Start: _editor.SelectionStart, Length: _editor.SelectionLength);
        if (_grown != now || !SameText) _smaller.Clear();
        int from = document.GetLineByOffset(Math.Max(0, now.Start - Around)).Offset, to = document.GetLineByOffset(Math.Min(document.TextLength, now.Start + now.Length + Around)).EndOffset;
        (int Start, int Length) next = (0, document.TextLength);
        if (to - from < 4 * Around)
        {
            string text = document.GetText(from, to - from);
            var span = SmartSelectionEngine.ExpandOnce(text, now.Start - from, now.Length, Path.GetExtension(_tab?.FullPath));
            if (span.Length > now.Length && span.Length < text.Length) next = (from + span.Start, span.Length);
        }
        if (next.Length <= now.Length) return;
        _smaller.Push(now);
        (_grown, _grownIn) = (next, document.Version);
        _editor.Select(next.Start, next.Length);
    }

    public void Shrink()
    {
        if (!CanShrink) return;
        var before = _smaller.Pop();
        _grown = before;
        _editor.Select(before.Start, before.Length);
    }

    // ------------------------------------------------------------------ lines
    /// <summary>The lines of the selection; the last one not when only its start is in it.</summary>
    private (DocumentLine First, DocumentLine Last) Lines()
    {
        var document = _editor.Document;
        int end = _editor.SelectionStart + _editor.SelectionLength;
        var (first, last) = (document.GetLineByOffset(_editor.SelectionStart), document.GetLineByOffset(end));
        if (last != first && last.Offset == end && last.PreviousLine is { } before) last = before;
        return (first, last);
    }

    /// <summary>Makes each of the lines anew, in one step. A null: nothing is changed at all.</summary>
    private void Change(DocumentLine first, DocumentLine last, Func<DocumentLine, string, string?> made)
    {
        var document = _editor.Document;
        bool selected = _editor.SelectionLength > 0;
        var here = document.GetLineByOffset(_editor.CaretOffset);
        int caretLine = here.LineNumber, fromEnd = here.EndOffset - _editor.CaretOffset, start = first.Offset;
        string all = document.GetText(start, last.EndOffset - start);
        var text = new StringBuilder(all.Length + 64);
        for (var line = first; line is not null && line.LineNumber <= last.LineNumber; line = line.NextLine)
        {
            if (made(line, all.Substring(line.Offset - start, line.Length)) is not { } one || text.Length + (long)one.Length > 3L * WorkbenchFile.FullLimit) return;
            text.Append(one);
            if (line.LineNumber < last.LineNumber) text.Append(all, line.EndOffset - start, line.DelimiterLength);
        }
        string now = text.ToString();
        if (now == all) return;
        document.Replace(start, all.Length, now);
        if (selected) _editor.Select(start, now.Length);
        else
        {
            var line = document.GetLineByNumber(caretLine);
            _editor.CaretOffset = Math.Max(line.Offset, line.EndOffset - fromEnd);
        }
    }

    private static string Indentation(string line) => line[..(line.Length - line.TrimStart(' ', '\t').Length)];

    private string? CommentSign => _tab?.Language is { Language: not (SyntaxLanguage.Plain or SyntaxLanguage.Html or SyntaxLanguage.XmlAxaml or SyntaxLanguage.Css or SyntaxLanguage.Json or SyntaxLanguage.Markdown) } language
        ? language.LineCommentPrefix : null;
    public bool CanComment => CommentSign is not null && !Boxed;

    /// <summary>The lines become comments; when all of them are, they stop being it. Empty lines stay.</summary>
    public void SwitchComment()
    {
        if (!_area.Editing || Boxed || CommentSign is not { } sign) return;
        var (first, last) = Lines();
        var document = _editor.Document;
        string? shared = null;
        bool all = true;
        for (var line = first; line is not null && line.LineNumber <= last.LineNumber; line = line.NextLine)
        {
            string text = document.GetText(line);
            if (string.IsNullOrWhiteSpace(text)) continue;
            string own = Indentation(text);
            all &= text.AsSpan(own.Length).StartsWith(sign, StringComparison.Ordinal);
            shared = shared is null ? own : shared[..shared.AsSpan().CommonPrefixLength(own)];
        }
        if (shared is null) return;
        Change(first, last, (_, text) =>
        {
            if (string.IsNullOrWhiteSpace(text)) return text;
            if (!all) return text.Insert(shared.Length, sign + " ");
            int at = Indentation(text).Length, length = sign.Length;
            if (at + length < text.Length && text[at + length] == ' ') length++;
            return text.Remove(at, length);
        });
    }

    /// <summary>The line, or the lines of the selection, once more below; the cursor goes to the new ones.</summary>
    public void Duplicate()
    {
        if (!_area.Editing || Boxed) return;
        var document = _editor.Document;
        var (first, last) = Lines();
        string text = document.GetText(first.Offset, last.EndOffset - first.Offset);
        string end = last.DelimiterLength > 0 ? document.GetText(last.EndOffset, last.DelimiterLength) : TextUtilities.GetNewLineFromDocument(document, last.LineNumber);
        int start = _editor.SelectionStart, length = _editor.SelectionLength, caret = _editor.CaretOffset, by = text.Length + end.Length;
        document.Insert(last.EndOffset, end + text);
        if (length > 0) _editor.Select(start + by, length);
        else _editor.CaretOffset = caret + by;
        _area.Caret.BringCaretToView();
    }

    /// <summary>Only where brackets say how deep a line is: in Python, for example, the indentation itself is the meaning.</summary>
    public bool CanIndentAgain => _editor.SelectionLength > 0 && !Boxed && _tab?.Language.Language is SyntaxLanguage.CSharp or SyntaxLanguage.Cpp or SyntaxLanguage.TypeScript or SyntaxLanguage.JavaScript
        or SyntaxLanguage.Java or SyntaxLanguage.Kotlin or SyntaxLanguage.Go or SyntaxLanguage.Rust or SyntaxLanguage.Css or SyntaxLanguage.Json;

    /// <summary>Deeper lines are not moved further: very many open brackets would make a text of gigabytes.</summary>
    private const int Deepest = 50;

    /// <summary>The selected lines are indented by the brackets at their starts and ends, beginning with the line before them. Lines that begin
    /// in a text or comment stay: there the spaces are a part of it.</summary>
    public void IndentAgain()
    {
        if (!_area.Editing || !CanIndentAgain) return;
        var (first, last) = Lines();
        var document = _editor.Document;
        string unit = _editor.Options.IndentationString;
        var before = first.PreviousLine;
        while (before is not null && string.IsNullOrWhiteSpace(document.GetText(before))) before = before.PreviousLine;
        string above = before is null ? "" : document.GetText(before), own = Indentation(above);
        if (LongTexts.In(document.Text, _tab!.Language.Language) is not { } inside) return;
        bool Within(int place)
        {
            int at = inside.BinarySearch((place, -1));          // the first that begins here or later
            return (at < 0 ? ~at : at) is > 0 and var next && inside[next - 1].End > place;
        }
        int depth = before is not null && Opens(above) && !Within(before.EndOffset) ? 1 : 0;
        Change(first, last, (line, text) =>
        {
            if (line.Offset > 0 && Within(line.Offset)) return text;
            string words = text.TrimStart(' ', '\t');
            if (words.Length == 0) return "";
            if (words[0] is '}' or ']' or ')' && --depth < 0)
            {
                own = own.EndsWith(unit, StringComparison.Ordinal) ? own[..^unit.Length] : "";
                depth = 0;
            }
            string made = own + string.Concat(Enumerable.Repeat(unit, Math.Min(depth, Deepest))) + words;
            if (Opens(words) && !Within(line.EndOffset)) depth++;
            return made;
        });

        static bool Opens(string line) => line.AsSpan().TrimEnd() is [.., '{' or '[' or '('];
    }
}
