using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Interactivity;
using AvaloniaEdit.Rendering;
using DuplexScanPDF.Shell.UI.Design;
using LeafStem.UI.Workbench;
using WN = LeafStem.UI.Workbench.WorkbenchPage.Names;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    /// <summary>T698 (spec _handoff/S6_75_IME_SPEC_zh_TW.md, M1 A, M2 A): what the input method composes is drawn at the cursor and underlined,
    /// is not in the text (no "*", no undo, nothing to the server) until committed; the completion list and the hover close while composing;
    /// read only gets no link; another tab ends it; the language-server menu is the button's own.</summary>
    private static void T698Composing()
    {
        string root = S675Folder("s675-ime");
        var b = S672Open(root, allowed: false);
        try
        {
            var page = S673Page(b);
            var view = page.Code;
            S661Do(b.W, b.W.OpenFile(b.Path("a.py")));
            S675Settle(b);
            var area = b.Editor.TextArea;
            InputMethodClient(area, out var none);
            True(none is null, "read only: no link to the input method");

            var tab = S662Edit(b, "a.py");
            S675Settle(b);
            InputMethodClient(area, out var client);
            True(client is CodeInput { SupportsPreedit: true }, "written in: the editor's own link, which shows what is composed");

            string before = tab.Document!.Text;
            int end = before.Length;
            area.Focus();
            Pump(() => area.IsKeyboardFocusWithin);
            S662Type(b, "y", end);
            S662Type(b, ".");          // the "." alone, as a key gives it
            True(S672Until(() => view.Completion is not null, 10), "the list opened after .");

            view.Input.SetPreeditText("ㄋㄧˇ", 3);
            Pump(() => true);
            Eq("ㄋㄧˇ", view.ComposingNow, "composing");
            True(S672Until(() => view.Completion is null, 5), "M2 A: the list closed when composing began");
            Eq(before + "y.", tab.Document.Text, "the text has not got what is composed");
            Eq(end + 2, b.Editor.CaretOffset, "the cursor stays");
            var line = area.TextView.GetOrConstructVisualLine(tab.Document.GetLineByOffset(end + 2));
            var drawn = line.Elements.Where(e => e.DocumentLength == 0 && e.VisualLength > 0).ToList();
            True(drawn.Count == 1 && drawn[0].DocumentLength == 0 && drawn[0].VisualLength > 0, "drawn in the line, at the cursor, taking no text");
            Eq(end + 2 - line.FirstDocumentLine.Offset, line.GetRelativeOffset(drawn[0].VisualColumn), "drawn where the cursor is");
            True(view.Input.CursorRectangle.Height > 0, "the candidate window knows where the cursor is");

            _ = view.Complete();
            Pump(() => true);
            True(view.Completion is null, "M2 A: Ctrl+I opens nothing while composing");

            // committed: the input method ends the composition and sends the text, as typing does
            view.Input.SetPreeditText(null, null);
            area.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = "你" });
            Pump(() => true);
            Eq("", view.ComposingNow, "nothing composed now");
            Eq(before + "y.你", tab.Document.Text, "the committed word is in the text");
            True(tab.Dirty, "and the tab is changed");
            True(!area.TextView.GetOrConstructVisualLine(tab.Document.GetLineByOffset(end)).Elements.Any(e => e.DocumentLength == 0 && e.VisualLength > 0), "nothing drawn any more");
            b.Editor.Undo();
            Pump(() => true);
            Eq(before + "y.", tab.Document.Text, "one undo takes the committed word only");

            // another tab while composing: it goes from the screen
            S621Write(b.Path("b.py"), "z = 1\n");
            view.Input.SetPreeditText("ㄧ", 1);
            Pump(() => true);
            S661Do(b.W, b.W.OpenFile(b.Path("b.py")));
            Pump(() => true);
            Eq("", view.ComposingNow, "another tab: nothing composed");
            Eq("z = 1\n", b.W.Active!.Document!.Text, "and nothing written there");

            // read only while composing
            S662Edit(b, "b.py");
            view.Input.SetPreeditText("ㄧ", 1);
            Pump(() => true);
            S661Do(b.W, b.W.SetEditing(b.W.Active!, false));
            Pump(() => true);
            Eq("", view.ComposingNow, "read only: nothing composed");

            // the language-server menu opens beside its button, upwards: the status bar is at the bottom
            True(Named<Button>(page, WN.LspNote).Flyout is LeafMenuFlyout { Placement: PlacementMode.TopEdgeAlignedLeft }, "the menu belongs to the button and opens upwards from it");
        }
        finally { S672Close(b); }
    }

    private static void InputMethodClient(Interactive area, out TextInputMethodClient? client)
    {
        var asked = new TextInputMethodClientRequestedEventArgs { RoutedEvent = InputElement.TextInputMethodClientRequestedEvent };
        area.RaiseEvent(asked);
        client = asked.Client;
    }
}
