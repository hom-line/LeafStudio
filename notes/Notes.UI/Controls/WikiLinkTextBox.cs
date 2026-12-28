using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using DuplexScanPDF.Notes.UI.ViewModels;

namespace DuplexScanPDF.Notes.UI.Controls;

/// <summary>Text box for a page's continuous text: typing <c>[[</c> opens the page's suggestion list
/// (<see cref="EditPageViewModel"/>); ↑/↓ move, Enter or Tab insert, Esc closes. Plain TextBox otherwise.</summary>
public sealed class WikiLinkTextBox : TextBox
{
    protected override Type StyleKeyOverride => typeof(TextBox);
    private EditPageViewModel? _page;

    /// <summary>S6.58 (L4 A): a note's text keeps left to right in a right-to-left window (a style cannot pick this box
    /// out, its style key is TextBox's).</summary>
    public WikiLinkTextBox() => FlowDirection = Avalonia.Media.FlowDirection.LeftToRight;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_page is not null) _page.CaretRequested -= OnCaret;
        _page = DataContext as EditPageViewModel;
        if (_page is not null) _page.CaretRequested += OnCaret;
        TakePending();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        TakePending();
    }

    /// <summary>S6.83k (K5 A): a text piece made after a code box came or went takes the caret asked for it.</summary>
    private void TakePending()
    {
        if (_page?.PendingCaret is not { } caret || VisualRoot is null) return;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => OnCaret(caret));
    }

    private void OnCaret(int caret)
    {
        if (_page is not null) _page.PendingCaret = null;
        CaretIndex = Math.Clamp(caret, 0, (Text ?? "").Length);
        Focus();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (_page is null) return;
        if (change.Property == TextProperty || change.Property == CaretIndexProperty)
            _page.UpdateCompletion(Text ?? "", CaretIndex);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        // S6.83k (K5 A): ↑ on the first line / ↓ on the last of a text piece go to the code box before / after
        if (_page is { IsPart: true, IsCompletionOpen: false } part && e.KeyModifiers == KeyModifiers.None)
        {
            string t = Text ?? "";
            int caret = Math.Clamp(CaretIndex, 0, t.Length);
            if (e.Key == Key.Up && !t[..caret].Contains('\n')) { part.Leave(true); e.Handled = true; return; }
            if (e.Key == Key.Down && !t[caret..].Contains('\n')) { part.Leave(false); e.Handled = true; return; }
        }
        if (_page is { IsCompletionOpen: true } page)
        {
            switch (e.Key)
            {
                case Key.Down: page.Move(1); e.Handled = true; return;
                case Key.Up: page.Move(-1); e.Handled = true; return;
                case Key.Escape: page.Close(); e.Handled = true; return;
                case Key.Enter:
                case Key.Tab:
                    if (page.Selected is { } item) { page.Accept(item); e.Handled = true; return; }
                    break;
            }
        }
        base.OnKeyDown(e);
    }
}
