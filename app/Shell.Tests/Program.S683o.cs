using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DuplexScanPDF.Notes.UI.Controls;
using DuplexScanPDF.Notes.UI.Views;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.HomeChat;
using LeafStem.UI.Workbench;
using FN = DuplexScanPDF.Shell.UI.HomeChat.FloatingChatPanel.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.83o (spec _handoff/S6_83n_FLOATING_CHAT_SPEC_zh_TW.md, P6 and P8 A, the user 2026-12-26): 問 Leaf Chat in the
/// right-click menus, and 插入 an answer where the person was writing. A fake model only; only the tests' own temp folders.</summary>
internal static partial class Program
{
    private static MenuItem S683oItem(MenuFlyout menu, string name) => menu.Items.OfType<MenuItem>().Single(i => i.Name == name);

    private static void S683oClick(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    /// <summary>A note's text box: a new note, its text typed, the caret at its end.</summary>
    private static WikiLinkTextBox S683oNoteBox(S683lWorld w, string text)
    {
        Click(S683lNamed<Button>(w.Main, NotesNames.NewQuick));
        Pump(() => w.Notes.IsDraftOpen && w.Window.FocusManager?.GetFocusedElement() is WikiLinkTextBox b && b.FindAncestorOfType<DraftNoteView>() is not null, 5);
        var box = (WikiLinkTextBox)w.Window.FocusManager!.GetFocusedElement()!;
        box.Text = text;
        box.CaretIndex = text.Length;
        Pump(() => true);
        return box;
    }

    /// <summary>T827 (P6 A): the code's right-click menu has 問 Leaf Chat: the floating chat opens with what is selected on a card
    /// (named by its lines) and the caret in its box; asked again while it is open, the new selection is added, nothing sent.</summary>
    private static void T827AskFromCode()
    {
        string root = NewDir("t827");
        File.WriteAllText(Path.Combine(root, "a.txt"), "一\n二\n三\n四\n");
        var b = S662Open(root);
        try
        {
            S661Do(b.W, b.W.OpenFile(b.Path("a.txt")));
            Pump(() => b.Editor.Document?.Text.Length > 0, 5);
            var menu = (MenuFlyout)b.Editor.ContextFlyout!;
            var ask = S683oItem(menu, CodeView.AskChatName);
            Eq("問 Leaf Chat", ask.Header as string, "its words");
            b.Editor.Select(2, 4);
            S683oClick(ask);
            Pump(() => b.View.FloatingChat is { IsVisible: true } && b.Vm.HomeChat.Pending.Count == 1, 5);
            var chat = b.Vm.HomeChat;
            Eq("a.txt 第 2～3 行", chat.Pending[0].Name, "the lines chosen");
            Eq("二\n三\n", chat.Pending[0].Text, "what is selected");
            Pump(() => b.Window.FocusManager?.GetFocusedElement() is TextBox t && t.Name == FN.Input, 5);
            b.Editor.Select(6, 2);
            S683oClick(ask);
            Pump(() => chat.Pending.Count == 2, 5);
            Eq("a.txt 第 4 行", chat.Pending[1].Name, "the new selection added");
            S683oClick(ask);
            Pump(() => true);
            Eq(2, chat.Pending.Count, "not twice");
            Eq(0, chat.Lines.Count, "nothing asked before 送出");
        }
        finally { Close(b.Window, b.Vm); }
    }

    /// <summary>T828 (P6 A): a note's text has its own right-click menu, the usual six and then 問 Leaf Chat: what is selected
    /// goes on a card named by the note, all its text when nothing is selected.</summary>
    private static void T828AskFromNote()
    {
        var w = OpenNotes683l("t828");
        try
        {
            var box = S683oNoteBox(w, "甲乙丙");
            box.SelectionStart = 0;
            box.SelectionEnd = 2;
            box.RaiseEvent(new ContextRequestedEventArgs());
            var menu = (MenuFlyout)box.ContextFlyout!;
            Eq(7, menu.Items.OfType<MenuItem>().Count(), "復原 取消復原 剪下 複製 貼上 全選, then 問 Leaf Chat");
            Eq("復原", menu.Items.OfType<MenuItem>().First().Header as string, "the usual ones first");
            S683oClick(S683oItem(menu, ShellView.AskTextName));
            var chat = w.Vm.HomeChat;
            Pump(() => w.View.FloatingChat is { IsVisible: true } && chat.Pending.Count == 1, 5);
            string title = w.Notes.Draft!.Title;
            Eq(title + " 選取的文字", chat.Pending[0].Name, "named by the note");
            Eq("甲乙", chat.Pending[0].Text, "what is selected");
            box.SelectionStart = box.SelectionEnd = 3;
            box.RaiseEvent(new ContextRequestedEventArgs());
            True(ReferenceEquals(menu, box.ContextFlyout), "the same menu");
            S683oClick(S683oItem(menu, ShellView.AskTextName));
            Pump(() => chat.Pending.Count == 2, 5);
            Eq(title + " 的全文", chat.Pending[1].Name, "nothing selected: all of it");
            Eq("甲乙丙", chat.Pending[1].Text, "all its text");
            Eq(0, chat.Lines.Count, "nothing asked before 送出");
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T829 (P8 A): an answer's 插入 (and a code block's own 插入, only its code) goes where the caret was in the workbench,
    /// as typed (復原 takes it back); with a selection it asks 取代選取 or 插在後面; a file not being edited is 唯讀 and only says so.</summary>
    private static void T829InsertInCode()
    {
        string root = NewDir("t829");
        File.WriteAllText(Path.Combine(root, "a.py"), "x = 0\n");
        var model = new S642Model { Wait = 5, Part = i => i == 0 ? "答案：\n\n```python\nprint(1)\n```\n" : null };
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var b = S662Open(root, runtime: () => runtime);
        try
        {
            S662Edit(b, "a.py");
            Pump(() => b.Editor.Document?.Text.Length > 0, 5);
            b.Editor.TextArea.Focus();
            b.Editor.Select(0, 0);
            b.View.ShowFloatingChat();
            var f = b.View.FloatingChat!;
            var chat = b.Vm.HomeChat;
            Pump(() => chat.Pending.Count == 1, 5);
            chat.Unattach(0);
            S683nAsk(f, "寫一行");
            Pump(() => !chat.Answering && chat.Lines.Count == 2 && f.GetVisualDescendants().Any(c => c.Name == MarkdownView.InsertName), 10);
            S683nClick(f, MarkdownView.InsertName);
            Pump(() => b.Editor.Document.Text == "print(1)x = 0\n", 5);
            True(b.Editor.CanUndo, "as typed");
            b.Editor.Undo();
            Eq("x = 0\n", b.Editor.Document.Text, "復原 takes it back");

            b.Editor.Select(0, 1);
            var put = f.GetVisualDescendants().OfType<Button>().Single(c => c.Name == FN.Insert(1));
            put.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => f.InsertChoice is not null, 5);
            Eq("x = 0\n", b.Editor.Document.Text, "nothing yet: it asks");
            S683oClick(S683oItem(f.InsertChoice!, FN.InsertAfter));
            Pump(() => b.Editor.Document.Text.StartsWith("x答案：", StringComparison.Ordinal), 5);
            True(b.Editor.Document.Text.Contains("print(1)", StringComparison.Ordinal), "the whole answer");
            b.Editor.Undo();
            b.Editor.Select(0, 1);
            Eq("ask", f.Insert("y"), "a selection: asked");
            Eq(null, f.Insert("y", replace: true), "取代選取");
            Eq("y = 0\n", b.Editor.Document.Text, "the selection replaced");
            b.Editor.Undo();
            Pump(() => !b.W.Active!.Dirty, 5);          // nothing left to save: 唯讀 asks nothing

            S661Do(b.W, b.W.SetEditing(b.W.Active!, false));
            Pump(() => b.Editor.IsReadOnly, 5);
            Eq("readonly", f.Insert("z"), "唯讀");
            Eq("x = 0\n", b.Editor.Document.Text, "nothing changed");
            True(f.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "這裡是唯讀，只能複製。"), "it says so");
        }
        finally { Close(b.Window, b.Vm); }
    }

    /// <summary>T830 (P8 A): 插入 in a note's text: at the caret, after the selection when asked; before anything was written in
    /// (or once it is no longer shown) there is nowhere to put it, and the chat says where to click.</summary>
    private static void T830InsertInNote()
    {
        var w = OpenNotes683l("t830");
        try
        {
            w.Vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => true);
            w.View.ShowFloatingChat();
            var f = w.View.FloatingChat!;
            Eq("none", f.Insert("丙"), "nowhere yet");
            True(f.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "先在工作台或筆記裡點一下要插入的位置。"), "where to click");
            w.Vm.Navigate("notes");
            Pump(() => w.Vm.CurrentKey == "notes", 5);
            var box = S683oNoteBox(w, "甲乙");
            Eq(null, f.Insert("丙"), "put");
            Eq("甲乙丙", box.Text, "at the caret");
            box.SelectionStart = 0;
            box.SelectionEnd = 1;
            Eq("ask", f.Insert("丁"), "a selection: asked");
            Eq(null, f.Insert("丁", replace: false), "插在後面");
            Eq("甲丁乙丙", box.Text, "after the selection");
            var toast = w.View.GetVisualDescendants().OfType<DuplexScanPDF.Shell.UI.Design.FadeToast>().First(t => t.Name == "ShellToast");
            Pump(() => toast.Text == "已插入", 5);
            w.Vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => w.Vm.CurrentKey == ShellViewModel.SettingsKey && !w.Notes.IsDraftOpen, 10);          // leaving saves the new note
            Eq("none", f.Insert("戊"), $"no longer shown: nowhere (shown {box.IsEffectivelyVisible}, in a window {TopLevel.GetTopLevel(box) is not null})");
            Pump(() => w.Notes.Entries.Count == 5, 10);
            True(w.Notes.Entries.Any(e => e.PreviewText == "甲丁乙丙"), "saved as it was put, nothing more: " + string.Join(" | ", w.Notes.Entries.Select(e => e.Title + ": " + e.PreviewText)));
        }
        finally { Close(w.Window, w.Vm); }
    }
}
