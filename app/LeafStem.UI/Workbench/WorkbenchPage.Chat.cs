using AvaloniaEdit;

namespace LeafStem.UI.Workbench;

/// <summary>S6.83n (P5 A): what the 工作台 shows, for the floating Leaf Chat. <see cref="From"/>/<see cref="To"/>: the lines of what is
/// selected (0 for the whole file); <see cref="Page"/>: the PDF page from 1 (0 for text). Nothing is sent from here: Leaf Chat puts
/// it on a card first, and only 送出 sends it.</summary>
public sealed record ShownText(string File, int From, int To, int Page, string Text);

public sealed partial class WorkbenchPage
{
    /// <summary>S6.83o (P6 A): 問 Leaf Chat was chosen in the text's right-click menu (the selection goes with it, see <see cref="ShownForChat"/>).</summary>
    public event Action? ChatAskRequested
    {
        add { _chatAsk += value; _code.AskChat = _chatAsk is null ? null : () => _chatAsk?.Invoke(); }
        remove { _chatAsk -= value; _code.AskChat = _chatAsk is null ? null : () => _chatAsk?.Invoke(); }
    }

    private Action? _chatAsk;

    /// <summary>The selection of the text shown, else all of it; the PDF page shown (its text read off this thread); else null
    /// (a picture, media, a notebook's cells: only the page's name goes).</summary>
    public async Task<ShownText?> ShownForChat()
    {
        if (_viewer.IsVisible && _viewer.Kind == ViewerKind.Pdf && _viewer.Pdf is { Path: { } pdf } view)
        {
            int page = view.Pages.Current;
            string text = await view.CurrentPageText();
            return new ShownText(Path.GetFileName(pdf), 0, 0, page + 1, text);
        }
        if (!_code.IsVisible || _vm.Active is not { Document: not null } tab) return null;
        TextEditor editor = _code.Editor;
        var doc = editor.Document;
        if (editor.SelectionLength > 0)
        {
            int from = doc.GetLineByOffset(editor.SelectionStart).LineNumber, to = doc.GetLineByOffset(editor.SelectionStart + editor.SelectionLength - 1).LineNumber;          // a selection that ends where a line starts does not take that line
            return new ShownText(tab.FileName, from, to, 0, editor.SelectedText);
        }
        return new ShownText(tab.FileName, 0, 0, 0, doc.Text);
    }
}
