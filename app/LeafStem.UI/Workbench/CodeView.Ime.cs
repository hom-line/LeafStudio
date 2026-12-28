using Avalonia;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using AvaloniaEdit.Rendering;

namespace LeafStem.UI.Workbench;

// S6.83k (K5 A): ComposingText and CodeInput moved to Leaf.Design/Code/CodeIme.cs, for the notes' code boxes too.

internal sealed partial class CodeView
{
    private ComposingText _composing = null!;
    private CodeInput _input = null!;

    /// <summary>For the tests: the link the input method gets, and what it is composing ("" nothing).</summary>
    internal CodeInput Input => _input;
    internal string ComposingNow => _composing.Text;
    internal bool Composing => _composing.Text.Length > 0;

    private void InstallIme()
    {
        _composing = new ComposingText();
        _area.TextView.ElementGenerators.Add(_composing);
        _input = new CodeInput(_area, Compose);
        // after the component's own handler: when written in, this link; read only, none
        _area.AddHandler(TextInputMethodClientRequestedEvent, (_, e) => e.Client = _area.Editing && !_passive ? _input : null, handledEventsToo: true);
        _area.Caret.PositionChanged += (_, _) =>
        {
            _input.Moved();
            if (Composing && _composing.Set(_composing.Text, _area.Caret.Offset)) _area.TextView.Redraw();
        };
    }

    private void Compose(string? text)
    {
        text ??= "";
        if (!_area.Editing || _editor.Document is null) text = "";
        bool was = Composing;
        if (!_composing.Set(text, _area.Caret.Offset)) return;
        if (text.Length > 0 && !was)
        {
            // M2 A: nothing opens over it while it is composed
            _completing++;
            _completion?.Close();
            HideHover();
            _area.Caret.Hide();
        }
        else if (text.Length == 0 && _area.IsKeyboardFocusWithin) _area.Caret.Show();
        _area.TextView.Redraw();
        _input.Moved();
    }

    /// <summary>Another tab, read only: what was composed goes from the screen, and the input method stops.</summary>
    private void StopComposing()
    {
        if (!Composing) return;
        Compose(null);
        _input.Stop();
    }
}
