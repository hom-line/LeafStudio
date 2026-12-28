using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Search;
using LeafStem.Orchestrator.Search;
using LeafStem.UI.Controls;
using LeafStem.UI.Workbench;
using WN = LeafStem.UI.Workbench.WorkbenchPage.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.63 T627-T638 (spec _handoff/S6_61_WORKBENCH_SPEC_zh_TW.md, G5 A): 指令, 快捷鍵, 大綱, 在資料夾裡搜尋.</summary>
internal static partial class Program
{
    private const KeyModifiers CtrlShift = KeyModifiers.Control | KeyModifiers.Shift;

    /// <summary>A key sent to what has the focus, as the window gets it. Was it taken?</summary>
    private static bool S663Key(Window window, Avalonia.Input.Key key, KeyModifiers mods = KeyModifiers.None)
    {
        var target = window.FocusManager?.GetFocusedElement() as InputElement ?? window;
        var e = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = mods, Source = target };
        target.RaiseEvent(e);
        Pump(() => true);
        return e.Handled;
    }

    private static CommandPalette S663Commands(S662Bench b)
    {
        S663Key(b.Window, Avalonia.Input.Key.P, CtrlShift);
        return b.View.OpenCard as CommandPalette ?? throw new InvalidOperationException("no 指令");
    }

    private static void S663Choose(S662Bench b, string title)
    {
        var palette = S663Commands(b);
        Named<TextBox>(palette, CommandPalette.BoxName).Text = title;
        Pump(() => true);
        Eq(title, ((LeafAction)Named<ListBox>(palette, CommandPalette.ListName).SelectedItem!).Title, "the first one");
        S663Key(b.Window, Avalonia.Input.Key.Enter);
        Pump(() => b.View.OpenCard is null && b.W.Working == 0);
    }

    /// <summary>T627 (spec 6): no two actions of a place have the same key, none uses Ctrl+Alt, all keys can be read, and 快捷鍵 (F1) shows just these.</summary>
    private static void T627Keys()
    {
        var b = S662Open(NewDir("s663-keys"));
        try
        {
            var all = b.Vm.Actions.All;
            True(all.Count > 90, all.Count + " actions");
            foreach (var place in all.Select(a => a.Place).Distinct())
            {
                var seen = new Dictionary<(Avalonia.Input.Key, KeyModifiers), string>();
                foreach (var a in all.Where(a => a.Place == place || a.Place == LeafAction.Everywhere))
                    foreach (var key in a.Parsed)
                    {
                        True(!key.With.HasFlag(KeyModifiers.Control | KeyModifiers.Alt), a.Id + ": no Ctrl+Alt (AltGr writes letters)");
                        True(seen.TryAdd(key, a.Id), $"{place}: {a.Id} and {seen.GetValueOrDefault(key)} want {a.KeysText}");
                    }
            }
            foreach (var a in all)
            {
                True(a.Title.Length > 0 && !a.Title.Contains('.') && a.Group.Length > 0, a.Id + " has a name: " + a.Title);
                True(a.Run is not null || a.Keys.Count > 0, a.Id + " is something");
            }
            // S6.72: 執行 and 終端機 are there now (the user agreed 2026-12-21 to drop those three); S6.73 (G6 A, the user agreed 2026-12-21): Git too
            foreach (string page in new[] { ShellViewModel.Home, ShellViewModel.WorkbenchKey })
            {
                b.Vm.Navigate(page);
                Pump(() => true);
                True(S663Key(b.Window, Avalonia.Input.Key.F1), "F1");
                var sheet = (ShortcutSheet)b.View.OpenCard!;
                var rows = Named<StackPanel>(sheet, ShortcutSheet.ListName).Children;
                var shown = rows.OfType<DockPanel>().Select(r => string.Join("|", r.Children.OfType<TextBlock>().Select(t => t.Text))).ToList();
                // S6.83g (G3 A, the user agreed 2026-12-25): and the standard keys the pages take themselves (not among the actions)
                var listed = all.Concat(b.View.SheetActions().Where(x => x.Id.StartsWith("keys.", StringComparison.Ordinal)));
                Eq(12, b.View.SheetActions().Count(x => x.Id.StartsWith("keys.", StringComparison.Ordinal)), "the twelve standard keys");
                Eq(string.Join("\n", listed.Where(a => a.Keys.Count > 0).Select(a => a.KeysText + "|" + a.Title).Order(StringComparer.Ordinal)), string.Join("\n", shown.Order(StringComparer.Ordinal)), "every key of the list, and no other");
                Eq(b.Vm.T("workbench.everywhere") + "|" + b.Vm.Nav.First(n => n.Key == page).Label, string.Join("|", rows.OfType<TextBlock>().Take(2).Select(t => t.Text)), "this page comes first");
                S663Key(b.Window, Avalonia.Input.Key.F1);
                True(b.View.OpenCard is null, "F1 again closes it");
            }
        }
        finally { S662Close(b); }
    }

    /// <summary>T628: 指令 lists only what can be done now, does it after it is closed, gives the focus back, follows the language; nothing under a question.</summary>
    private static void T628Commands()
    {
        string root = NewDir("s663-commands");
        S621Write(Path.Combine(root, "a.cs"), "class A\n{\n}\n");
        S621Write(Path.Combine(root, "b.txt"), "b\n");
        var b = S662Open(root);
        try
        {
            string T(string key) => b.Vm.T(key);
            IReadOnlyList<LeafAction> Offered() => b.Vm.Actions.Find([], b.Vm.CurrentKey);
            bool Has(string key) => Offered().Any(a => a.Place == ShellViewModel.WorkbenchKey && a.Title == T(key));
            True(Has("workbench.open.folder") && Has("workbench.close.folder") && Has("workbench.search") && !Has("workbench.save") && !Has("workbench.find") && !Has("workbench.close"), "no file is open");
            S661Do(b.W, b.W.OpenFile(b.Path("a.cs")));
            True(Has("workbench.find") && Has("workbench.close") && Has("workbench.edit.switch") && !Has("workbench.save") && !Has("workbench.comment") && !Has("workbench.duplicate") && !Has("workbench.paste"), "only read");
            True(!Offered().Any(a => a.Place == ShellViewModel.ExplorerKey || a.Place == ShellViewModel.EditKey), "not what other pages do");
            S663Choose(b, T("workbench.edit.switch"));
            True(b.W.Active!.Editing && b.Editor.TextArea.IsKeyboardFocusWithin, "done, and the cursor is in the text");
            S662Type(b, "x", 0);
            True(Has("workbench.save") && Has("workbench.save.all") && Has("workbench.undo") && Has("workbench.comment"), "now");

            var palette = S663Commands(b);
            var box = Named<TextBox>(palette, CommandPalette.BoxName);
            Pump(() => box.IsKeyboardFocusWithin);
            var list = Named<ListBox>(palette, CommandPalette.ListName);
            True(list.ItemCount > 20 && list.SelectedIndex == 0, "all of them");
            S663Key(b.Window, Avalonia.Input.Key.Down);
            Eq(1, list.SelectedIndex, "↓");
            box.Text = "zzzz";
            Pump(() => true);
            True(list.ItemCount == 0 && Named<TextBlock>(palette, CommandPalette.NothingName).IsVisible, "nothing like that");
            True(S663Key(b.Window, Avalonia.Input.Key.S, KeyModifiers.Control) == false && b.W.Active.Dirty, "the keys of the page do not work under it");
            S663Key(b.Window, Avalonia.Input.Key.Escape);
            True(b.View.OpenCard is null && b.Editor.TextArea.IsKeyboardFocusWithin, "Esc; back in the text");
            Eq("xclass A\n{\n}\n", b.Editor.Text, "nothing was typed into the file");

            S663Choose(b, T("workbench.save"));
            Pump(() => !b.W.Active!.Dirty);
            Eq("xclass A\n{\n}\n", File.ReadAllText(b.Path("a.cs")), "saved");
            S663Choose(b, string.Format(T("workbench.go"), b.Vm.Nav.First(n => n.Key == ShellViewModel.SettingsKey).Label));
            Eq(ShellViewModel.SettingsKey, b.Vm.CurrentKey, "another page");
            True(!Has("workbench.save") && !Has("workbench.open.folder"), "there the workbench does nothing");
            S663Choose(b, T("settings.theme") + "：" + T("settings.theme.dark"));
            Eq(DuplexScanPDF.Dsp.ShellSettings.ThemeDark, b.Vm.Prefs.Theme, "dark");

            S663Commands(b);
            b.Vm.SetLanguage("en");
            Pump(() => true);
            True(b.View.OpenCard is null && b.Vm.Actions.All.Any(a => a.Title == "Duplicate line"), "another language: closed, and made again");
            b.Vm.Navigate(ShellViewModel.WorkbenchKey);
            Pump(() => true);
            S661Do(b.W, b.W.SetEditing(b.W.Active!, true));
            S662Type(b, "y", 0);
            _ = b.W.Close(b.W.Active!);
            Pump(() => b.W.Asking is not null);
            True(!b.Vm.Actions.All.Any(a => a.Place == ShellViewModel.WorkbenchKey && a.IsOffered), "only the question counts");
            True(!b.Vm.Actions.Run("workbench.save") && b.W.Asking is not null, "not from elsewhere either");
            S662Answer(b, 2);
        }
        finally { S662Close(b); }
    }

    /// <summary>T629: the keys of every page are still what they were, the card and the search never lie over each other, and the modes' actions press
    /// the button that is there.</summary>
    private static void T629Everywhere()
    {
        var b = S662Open(NewDir("s663-everywhere"));
        try
        {
            foreach (var page in b.Vm.Nav)
            {
                b.Vm.Navigate(page.Key);
                Pump(() => true);
                S663Commands(b);
                True(S663Key(b.Window, Avalonia.Input.Key.K, KeyModifiers.Control) && b.Vm.Search.IsOpen && b.View.OpenCard is null, page.Key + ": Ctrl+K takes its place");
                S663Key(b.Window, Avalonia.Input.Key.F1);
                S663Key(b.Window, Avalonia.Input.Key.P, CtrlShift);
                True(b.Vm.Search.IsOpen && b.View.OpenCard is null, page.Key + ": one at a time");
                b.Vm.Search.Close();
                Pump(() => true);
                foreach (var a in b.Vm.Actions.Find([], page.Key)) True(a.Place is LeafAction.Everywhere || a.Place == page.Key, page.Key + " offers " + a.Id);
            }
            b.Vm.Navigate(ShellViewModel.CollectionKey);
            Pump(() => true);
            var add = b.Vm.Actions.All.Single(a => a.Id == "collection." + UI.Collection.CollectionPage.Names.AddFiles);
            var button = Named<Button>(b.View, UI.Collection.CollectionPage.Names.AddFiles);
            int pressed = 0;
            button.AddHandler(Button.ClickEvent, (_, e) => { pressed++; e.Handled = true; }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            True(add.IsOffered == (button.IsEffectivelyVisible && button.IsEffectivelyEnabled), "as the button");
            b.Vm.Navigate(ShellViewModel.Home);
            Pump(() => true);
            True(!add.IsOffered && !b.Vm.Actions.Run(add.Id), "not from another page");
            // the modes' names exist
            foreach (var a in b.Vm.Actions.All.Where(a => a.Place == ShellViewModel.CollectionKey))
            {
                b.Vm.Navigate(a.Place);
                Pump(() => true);
                True(b.View.CurrentPage!.GetVisualDescendants().OfType<Button>().Any(x => x.Name == a.Id[(a.Place.Length + 1)..]), a.Id + " is a button of the page");
            }
            // Ctrl+\ of the home page
            b.Vm.Navigate(ShellViewModel.Home);
            Pump(() => true);
            Eq("Ctrl+\\", b.Vm.Actions.All.Single(a => a.Id == "home.side").KeysText, "Ctrl+\\ is still the home page's");
        }
        finally { S662Close(b); }
    }

    /// <summary>T630 (D5 A): Ctrl+K also finds commands, last, and does them.</summary>
    private static void T630InSearch()
    {
        string root = NewDir("s663-k");
        S621Write(Path.Combine(root, "a.cs"), "class A { }\n");
        var b = S662Open(root);
        try
        {
            S661Do(b.W, b.W.OpenFile(b.Path("a.cs")));
            S663Key(b.Window, Avalonia.Input.Key.K, KeyModifiers.Control);
            b.Vm.Search.SetQuery(b.Vm.T("workbench.outline"));
            Pump(() => b.Vm.Search.Done, 20);
            var found = b.Vm.Search.Found[FoundGroup.Commands].Items;
            Eq((1, b.Vm.T("workbench.outline"), FoundKind.Command), (found.Count, found[0].Title, found[0].Kind), "大綱");
            True(found[0].Place.Contains("Alt+7", StringComparison.Ordinal), "with its key");
            var panel = b.View.GetVisualDescendants().OfType<SearchPanel>().Single();
            True(panel.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == b.Vm.T("search.group.commands") || t.Text?.StartsWith(b.Vm.T("search.group.commands"), StringComparison.Ordinal) == true), "a group of its own");
            b.Vm.OpenFound(found[0]);
            b.Vm.Search.Close();
            Pump(() => true);
            True(b.W.Pane == WorkbenchPane.Outline && S621Has(b.Page, OutlinePane.ListName), "done");
            b.Vm.Navigate(ShellViewModel.Home);
            S663Key(b.Window, Avalonia.Input.Key.K, KeyModifiers.Control);
            b.Vm.Search.SetQuery(b.Vm.T("workbench.outline"));
            Pump(() => b.Vm.Search.Done, 20);
            Eq(0, b.Vm.Search.Found[FoundGroup.Commands].Items.Count, "not on a page where it does nothing");
            b.Vm.Search.Close();
        }
        finally { S662Close(b); }
    }

    /// <summary>T631 (spec 6): nothing happens while typing, while an input method chooses words, with AltGr, or with a key of the text in another box.</summary>
    private static void T631NotByAccident()
    {
        string root = NewDir("s663-typing");
        S621Write(Path.Combine(root, "a.cs"), "int a;\nint b;\n");
        var b = S662Open(root);
        try
        {
            var tab = S662Edit(b, "a.cs");
            b.Editor.Focus();
            b.Editor.TextArea.Focus();
            foreach (var a in b.Vm.Actions.All)
                foreach (var (key, with) in a.Parsed)
                {
                    if (with is KeyModifiers.None or KeyModifiers.Shift) True(key is Avalonia.Input.Key.Enter or Avalonia.Input.Key.Delete or >= Avalonia.Input.Key.F1 and <= Avalonia.Input.Key.F24, a.Id + " takes no letter");
                    var ime = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.ImeProcessed, KeyModifiers = with };
                    True(LeafActions.Pressed(b.Vm.Actions.All, ime) is null, a.Id + ": an input method is choosing");
                    var altGr = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = KeyModifiers.Control | KeyModifiers.Alt };
                    True(LeafActions.Pressed(b.Vm.Actions.All, altGr) is null, a.Id + ": AltGr");
                }
            foreach (char c in "[]/\\{}dk7") S662Type(b, c.ToString(), 0);
            Eq("7kd}{\\/][int a;\nint b;\n", b.Editor.Text, "what is typed is written");
            b.Editor.Undo();
            while (b.Editor.CanUndo) b.Editor.Undo();
            // the box of 尋找 has the focus: the text does not change
            S621Key(b.Editor.TextArea, Avalonia.Input.Key.F, KeyModifiers.Control);
            Pump(() => b.Page.Find.IsKeyboardFocusWithin);
            S663Key(b.Window, Avalonia.Input.Key.D, KeyModifiers.Control);
            S663Key(b.Window, Avalonia.Input.Key.OemQuestion, KeyModifiers.Control);
            Eq("int a;\nint b;\n", b.Editor.Text, "Ctrl+D and Ctrl+/ there are not for the text");
            True(!tab.Dirty, "not changed");
            // only reading: Ctrl+D (the component would delete the line) does nothing
            b.Page.Find.Close();
            S661Do(b.W, b.W.SetEditing(tab, false));
            S662Press(b, PhysicalKey.D, RawInputModifiers.Control);
            S662Press(b, PhysicalKey.Slash, RawInputModifiers.Control);
            Eq("int a;\nint b;\n", b.Editor.Text, "唯讀");
        }
        finally { S662Close(b); }
    }

    /// <summary>T632 (G5 A): the keys that change the text: Ctrl+/, Ctrl+D, 自動縮排; each is one step back, and CRLF stays.</summary>
    private static void T632Lines()
    {
        string root = NewDir("s663-lines");
        S621Write(Path.Combine(root, "a.py"), "def a():\r\n    x = 1\r\n\r\n    y = 2");
        S621Write(Path.Combine(root, "a.cs"), "class A\r\n{\r\nvoid M()\r\n{\r\n      if (x) {\r\ny();\r\n}\r\n}\r\n}\r\n");
        S621Write(Path.Combine(root, "a.json"), "{\n\"a\": [\n1\n]\n}\n");
        var b = S662Open(root);
        try
        {
            void Is(string wanted, string what)
            {
                Eq(wanted.Replace("\r", "\\r"), b.Editor.Text.Replace("\r", "\\r"), what);
            }
            S662Edit(b, "a.py");
            string before = b.Editor.Text;
            b.Editor.SelectAll();
            S662Press(b, PhysicalKey.Slash, RawInputModifiers.Control);
            Is("# def a():\r\n#     x = 1\r\n\r\n#     y = 2", "comments, empty lines stay");
            S662Press(b, PhysicalKey.Slash, RawInputModifiers.Control);
            Is(before, "and back");
            b.Editor.Undo();
            b.Editor.Undo();
            Is(before, "one step each");
            True(!b.W.Active!.Dirty, "as saved");
            b.Editor.Select(b.Editor.Document.GetLineByNumber(2).Offset + 6, 0);
            S662Press(b, PhysicalKey.Slash, RawInputModifiers.Control);
            Is("def a():\r\n    # x = 1\r\n\r\n    y = 2", "one line, at its own depth");
            Eq(b.Editor.Document.GetLineByNumber(2).Offset + 8, b.Editor.CaretOffset, "the cursor stays at its letter");
            b.Editor.Undo();
            b.Editor.Select(b.Editor.Text.Length, 0);
            S662Press(b, PhysicalKey.D, RawInputModifiers.Control);
            Is(before + "\r\n    y = 2", "the last line once more, with the file's line end");
            b.Editor.Undo();
            Is(before, "one step");
            b.Editor.Select(0, b.Editor.Document.GetLineByNumber(3).Offset);
            S662Press(b, PhysicalKey.D, RawInputModifiers.Control);
            Is("def a():\r\n    x = 1\r\ndef a():\r\n    x = 1\r\n\r\n    y = 2", "the lines of the selection");
            Eq("def a():\r\n    x = 1\r\n", b.Editor.SelectedText, "the new ones are selected");
            True(!b.Vm.Actions.Find([b.Vm.T("workbench.indent")], b.Vm.CurrentKey).Any(), "Python has no 自動縮排: there it is the meaning");

            S662Edit(b, "a.cs");
            True(!b.Vm.Actions.Find([b.Vm.T("workbench.indent")], b.Vm.CurrentKey).Any(), "nothing is selected");
            b.Editor.SelectAll();
            S663Choose(b, b.Vm.T("workbench.indent"));
            Is("class A\r\n{\r\n    void M()\r\n    {\r\n        if (x) {\r\n            y();\r\n        }\r\n    }\r\n}\r\n", "by the brackets");
            b.Editor.Undo();
            True(!b.W.Active!.Dirty, "one step");
            S662Edit(b, "a.json");
            b.Editor.SelectAll();
            S663Choose(b, b.Vm.T("workbench.indent"));
            Is("{\n    \"a\": [\n        1\n    ]\n}\n", "JSON");
            True(!b.Vm.Actions.Find([b.Vm.T("workbench.comment")], b.Vm.CurrentKey).Any(), "JSON has no comments");
        }
        finally { S662Close(b); }
    }

    /// <summary>T633: Alt+↑ selects more and more, Alt+↓ goes back the same way; 全部收合 and 全部展開.</summary>
    private static void T633Selection()
    {
        string root = NewDir("s663-select");
        S621Write(Path.Combine(root, "a.cs"), "class A\n{\n    void M()\n    {\n        Call(one, two);\n    }\n}\n");
        var b = S662Open(root);
        try
        {
            S661Do(b.W, b.W.OpenFile(b.Path("a.cs")));
            b.Editor.Select(b.Editor.Text.IndexOf("two", StringComparison.Ordinal) + 1, 0);
            var seen = new List<(int, int)> { (b.Editor.SelectionStart, 0) };
            for (int i = 0; i < 30 && b.Editor.SelectionLength < b.Editor.Text.Length; i++)
            {
                S662Press(b, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
                var now = (b.Editor.SelectionStart, b.Editor.SelectionLength);
                True(now.SelectionLength > seen[^1].Item2 && now.SelectionStart <= seen[^1].Item1 && now.SelectionStart + now.SelectionLength >= seen[^1].Item1 + seen[^1].Item2, "more, around it");
                seen.Add(now);
            }
            Eq("two", b.Editor.Text.Substring(seen[1].Item1, seen[1].Item2), "first the word");
            Eq(b.Editor.Text.Length, seen[^1].Item2, "at last everything");
            True(seen.Count > 4, seen.Count + " steps");
            for (int i = seen.Count - 2; i >= 0; i--)
            {
                S662Press(b, PhysicalKey.ArrowDown, RawInputModifiers.Alt);
                Eq(seen[i], (b.Editor.SelectionStart, b.Editor.SelectionLength), "back");
            }
            S662Press(b, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
            b.Editor.Select(0, 2);
            S662Press(b, PhysicalKey.ArrowDown, RawInputModifiers.Alt);
            Eq((0, 2), (b.Editor.SelectionStart, b.Editor.SelectionLength), "another selection has no way back");

            Pump(() => b.Page.Code.Folding!.AllFoldings.Count() > 1);
            S663Choose(b, b.Vm.T("workbench.fold.all"));
            True(b.Page.Code.Folding!.AllFoldings.All(f => f.IsFolded), "all closed");
            True(!b.Vm.Actions.Find([b.Vm.T("workbench.fold.all")], b.Vm.CurrentKey).Any(), "then it is not offered");
            S663Choose(b, b.Vm.T("workbench.unfold.all"));
            True(b.Page.Code.Folding!.AllFoldings.All(f => !f.IsFolded), "all open");
        }
        finally { S662Close(b); }
    }

    /// <summary>T634: 大綱: each language, Markdown, a click, the cursor, typing, a file that was opened alone, another language of the program.</summary>
    private static void T634Outline()
    {
        static string Rows(string name, SyntaxLanguage language, string text) =>
            Outline.Read("C:\\x\\" + name, language, text) is { } rows ? string.Join(" ", rows.Select(r => new string('.', r.Depth) + r.Name + ":" + r.Line)) : "null";
        Eq("A:3 .m:4 top:7", Rows("a.py", SyntaxLanguage.Python, "import os\n\nclass A:\n    def m(self):\n        pass\n\ndef top():\n    pass\n"), "Python");
        Eq(Rows("a.py", SyntaxLanguage.Python, "class A:\n    def m(self):\n        pass\n"), Rows("a.py", SyntaxLanguage.Python, "class A:\r\n    def m(self):\r\n        pass\r\n"), "CRLF");
        Eq(Rows("a.py", SyntaxLanguage.Python, "class A:\n    def m(self):\n        pass\n"), Rows("a.py", SyntaxLanguage.Python, "class A:\r    def m(self):\r        pass\r"), "CR");
        foreach (var (name, language, text, wanted) in new[]
        {
            ("a.cs", SyntaxLanguage.CSharp, "public class Box\n{\n    public int Size()\n    {\n        return 1;\n    }\n}\n", "Box Size"),
            ("a.java", SyntaxLanguage.Java, "public class Box {\n    public int size() {\n        return 1;\n    }\n}\n", "Box size"),
            ("a.js", SyntaxLanguage.JavaScript, "function go() {\n}\nclass Box {\n}\n", "go Box"),
            ("a.ts", SyntaxLanguage.TypeScript, "export function go(): void {\n}\n", "go"),
            ("a.go", SyntaxLanguage.Go, "package a\n\nfunc Go() {\n}\n", "Go"),
            ("a.rs", SyntaxLanguage.Rust, "fn go() {\n}\n", "go"),
            ("a.m", SyntaxLanguage.Matlab, "function y = go(x)\n  y = x;\nend\n", "go"),
        })
        {
            string rows = Rows(name, language, text);
            foreach (string one in wanted.Split(' ')) True(rows.Contains(one + ":", StringComparison.Ordinal), name + " has " + one + ": " + rows);
        }
        Eq("A:1 .B b:3 ..C#:9 D:12", Rows("a.md", SyntaxLanguage.Markdown, "# A\n\n## B b ##\n\n```\n# no\n```\n    # no\n### C#\n#no\n\n# D\n"), "Markdown");
        var parts = Outline.Read("a.md", SyntaxLanguage.Markdown, "# A\n## B\n## C\n# D\n")!;
        Eq("3 2 3", string.Join(" ", parts.Take(3).Select(r => r.EndLine)), "a part goes to the next one");
        Eq("null", Rows("a.txt", SyntaxLanguage.Plain, "x"), "no 大綱 for this");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Outline.Read("a.py", SyntaxLanguage.Python, new string('(', 4_000_000));
        Outline.Read("a.js", SyntaxLanguage.JavaScript, string.Concat(Enumerable.Repeat("function ", 300_000)));
        Outline.Read("a.cs", SyntaxLanguage.CSharp, string.Concat(Enumerable.Repeat("public static class A<T> { ", 100_000)));
        True(watch.Elapsed.TotalSeconds < 10, $"very long lines: {watch.Elapsed.TotalSeconds:0.0} s");

        string root = NewDir("s663-outline");
        S621Write(Path.Combine(root, "a.py"), "class A:\n    def one(self):\n        pass\n\n    def two(self):\n        pass\n");
        S621Write(Path.Combine(root, "b.txt"), "plain\n");
        S621Write(Path.Combine(root, "read.md"), "# T\n\ntext\n\n## U\n");
        var b = S662Open(root);
        try
        {
            S661Do(b.W, b.W.OpenFile(b.Path("a.py")));
            True(S621Has(b.Page, TreePane.TreeName) && !S621Has(b.Page, OutlinePane.ListName), "first the files");
            S621Key(b.Editor.TextArea, Avalonia.Input.Key.D7, KeyModifiers.Alt);
            var pane = b.Page.OutlineOf;
            Pump(() => !pane.Busy && pane.Rows.Count == 3);
            True(S621Has(b.Page, OutlinePane.ListName) && !S621Has(b.Page, TreePane.TreeName), "Alt+7");
            pane.List.SelectedIndex = 2;
            S621Key(pane.List, Avalonia.Input.Key.Enter);
            Eq(("two", 5), (b.Editor.SelectedText, b.Page.Code.Line), "Enter goes there");
            True(b.Editor.TextArea.IsKeyboardFocusWithin, "in the text");
            b.Editor.CaretOffset = b.Editor.Document.GetLineByNumber(3).Offset;
            Pump(() => pane.List.SelectedIndex == 1);
            S661Do(b.W, b.W.SetEditing(b.W.Active!, true));
            S662Type(b, "def zero():\n    pass\n\n\n", 0);
            Pump(() => !pane.Busy && pane.Rows.Count == 4, 10);
            Eq("zero:1 A:5 one:6 two:9", string.Join(" ", pane.Rows.Select(r => r.Name + ":" + r.Line)), "after typing");
            b.Editor.Undo();
            S661Do(b.W, b.W.OpenFile(b.Path("b.txt")));
            Eq((0, b.Vm.T("workbench.outline.none")), (pane.Rows.Count, Named<TextBlock>(pane, OutlinePane.NoteName).Text), "it says that there is none");
            S661Do(b.W, b.W.OpenFile(b.Path("read.md")));
            Pump(() => !pane.Busy && pane.Rows.Count == 2);
            b.W.SetPreview(b.W.Active!, true);
            Pump(() => true);
            pane.List.SelectedIndex = 1;
            S621Key(pane.List, Avalonia.Input.Key.Enter);
            True(!b.W.Active!.Preview && b.Page.Code.Line == 5, "from the 預覽 to the text");
            b.Vm.SetLanguage("en");
            Pump(() => true);
            Pump(() => ((WorkbenchPage)b.View.CurrentPage!).OutlineOf is { Busy: false, Rows.Count: 2 });
            Eq(WorkbenchPane.Outline, b.W.Pane, "another language: still 大綱");
            b.Vm.SetLanguage("zh-TW");
            S661Do(b.W, b.W.CloseFolder());
            Pump(() => true);
            S661Do(b.W, b.W.OpenFile(b.Path("a.py")));
            var page = (WorkbenchPage)b.View.CurrentPage!;
            S621Key(b.Editor.TextArea, Avalonia.Input.Key.D7, KeyModifiers.Alt);
            Pump(() => page.OutlineOf.Rows.Count == 3);
            True(!Named<RadioButton>(page, WN.Pane + WorkbenchPane.Search).IsEnabled, "a file alone has a 大綱, but no folder to search in");
        }
        finally { S662Close(b); }
    }

    private static SearchCount S663Search(string root, string words, FindReplaceOptions? how, string only, List<SearchRow> rows, bool all = false, Dictionary<string, AvaloniaEdit.Document.ITextSource>? typed = null)
    {
        True(DocumentFindReplaceEngine.TryBuildRegex(words, how ?? new(), out var regex, out _), "the rule");
        return FolderSearch.Run(root, all, new FolderQuestion(words, how ?? new(), only), regex!, typed ?? [], (found, _) => rows.AddRange(found), _ => { }, default).GetAwaiter().GetResult();
    }

    /// <summary>T635: 在資料夾裡搜尋, the engine: line numbers with every line end, encodings, what is not looked at and why, a link is not followed, the limits.</summary>
    private static void T635FolderSearch()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string root = NewDir("s663-find"), outside = NewDir("s663-find-out");
        S621Write(Path.Combine(root, "a.cs"), "one\r\nNeedle x\r\n\r\nneedle needle\r\n");
        S621Write(Path.Combine(root, "cr.txt"), "one\rtwo\rneedle\r");
        S621Write(Path.Combine(root, "sub", "b.py"), "# 針 needles\n");
        File.WriteAllBytes(Path.Combine(root, "big5.txt"), Encoding.GetEncoding(950).GetBytes("中文的針在這裡，還有很多中文字\n"));
        S621Write(Path.Combine(root, "bin", "c.cs"), "needle\n");
        File.WriteAllBytes(Path.Combine(root, "x.bin"), [0, 1, 2, 0, 0, 5, .. "needle"u8]);
        File.WriteAllText(Path.Combine(root, "large.txt"), "needle\n" + new string('x', 100) + string.Concat(Enumerable.Repeat("\n" + new string('y', 99), 60_000)));
        S621Write(Path.Combine(outside, "secret.txt"), "needle\n");
        S621Write(Path.Combine(root, "away.txt"), "needle\n");
        File.SetAttributes(Path.Combine(root, "away.txt"), FileAttributes.Offline);
        bool links = true;
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(root, "link"), outside);
            File.CreateSymbolicLink(Path.Combine(root, "link.txt"), Path.Combine(outside, "secret.txt"));
        }
        catch (IOException) { links = false; }          // no right to make links here
        string Hits(List<SearchRow> rows) => string.Join(" ", rows.Where(r => r.Hit is not null).Select(r => Path.GetFileName(r.Path) + ":" + r.Hit!.Line + ":" + r.Hit.Found).Order(StringComparer.Ordinal));
        var rows = new List<SearchRow>();
        var count = S663Search(root, "needle", null, "", rows);
        Eq("a.cs:2:Needle a.cs:4:needle a.cs:4:needle b.py:1:needle cr.txt:3:needle", Hits(rows), "places");
        Eq((4, 5, 1, 1, links ? 2 : 1), (count.Files, count.Places, count.Large, count.NotText, count.Away), "and what was not looked at");
        Eq(3, rows.Count(r => r.Hit is null), "a row for each file");
        Eq("3", rows.First(r => r.Path.EndsWith("a.cs", StringComparison.Ordinal)).Count.ToString(), "with its number");
        rows.Clear();
        S663Search(root, "needle", new(CaseSensitive: true, WholeWord: true), "", rows);
        Eq("a.cs:4:needle a.cs:4:needle cr.txt:3:needle", Hits(rows), "分大小寫, 整個字");
        rows.Clear();
        S663Search(root, "^n\\w+e", new(UseRegex: true), "*.cs; sub/*", rows);
        Eq("a.cs:2:Needle a.cs:4:needle", Hits(rows), "規則運算式, only these files");
        rows.Clear();
        S663Search(root, "針", null, "", rows);
        Eq("b.py:1:針 big5.txt:1:針", Hits(rows), "Big5");
        rows.Clear();
        S663Search(root, "needle", null, "*.cs", rows, all: true);
        Eq("a.cs:2:Needle a.cs:4:needle a.cs:4:needle c.cs:1:needle", Hits(rows), "全部顯示: bin too");
        rows.Clear();
        S663Search(root, "typed", null, "", rows, typed: new(StringComparer.OrdinalIgnoreCase) { [Path.Combine(root, "a.cs")] = new AvaloniaEdit.Document.StringTextSource("is typed") });
        Eq("a.cs:1:typed", Hits(rows), "what is not saved");
        rows.Clear();
        S663Search(root, "e\\r?\\nN", new(UseRegex: true), "a.cs", rows);
        Eq("a.cs:1:e\r\nN", Hits(rows), "over a line end");

        string many = NewDir("s663-many");
        S621Write(Path.Combine(many, "a.txt"), string.Concat(Enumerable.Repeat("x\n", 20_000)));
        S621Write(Path.Combine(many, "long.txt"), new string('a', 150_000) + "😀target😀" + new string('b', 40_000));
        rows.Clear();
        count = S663Search(many, "x", null, "", rows);
        Eq((true, FolderSearch.Most), (count.More, rows.Count(r => r.Hit is not null)), "it stops");
        rows.Clear();
        S663Search(many, "target", null, "", rows);
        var hit = rows[1].Hit!;
        True(hit.Before.Length < 100 && hit.After.Length < 100 && hit.Before.StartsWith('…') && hit.After.EndsWith('…') && hit.Before.EndsWith("😀", StringComparison.Ordinal), "a long line is cut");
        Eq("5 12 0", string.Join(" ", new FolderHit("", 5, 1, "ab", "", "", "").Nearest("....  ab...ab".Replace("  ", ".")) ?? -1, new FolderHit("", 11, 1, "ab", "", "", "").Nearest("............ab") ?? -1, new FolderHit("", 9, 1, "ab", "", "", "").Nearest("ab...") ?? -1), "the nearest place");
        True(new FolderHit("", 9, 1, "ab", "", "", "").Nearest("") is null, "gone");
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        True(DocumentFindReplaceEngine.TryBuildRegex("x", new(), out var r, out _), "");
        var stopped = FolderSearch.Run(many, false, new FolderQuestion("x", new(), ""), r!, new Dictionary<string, AvaloniaEdit.Document.ITextSource>(), (_, _) => { }, _ => { }, stop.Token);
        try { stopped.GetAwaiter().GetResult(); True(false, "stopped"); }
        catch (OperationCanceledException) { }
        Eq("needle\n", File.ReadAllText(Path.Combine(root, "away.txt")), "only read");
    }

    /// <summary>T636: 搜尋 on the page: Ctrl+Shift+F, the results, opening one (also in a file that was changed), the skipped ones below, nothing lost with another language.</summary>
    private static void T636SearchPane()
    {
        string root = NewDir("s663-pane");
        S621Write(Path.Combine(root, "a.txt"), string.Concat(Enumerable.Range(1, 400).Select(i => i == 300 ? "the needle here\n" : "line " + i + "\n")));
        S621Write(Path.Combine(root, "b.txt"), "needle\n");
        File.WriteAllBytes(Path.Combine(root, "x.bin"), [0, 1, 2, 0]);
        var b = S662Open(root);
        try
        {
            S663Key(b.Window, Avalonia.Input.Key.F, CtrlShift);
            var pane = b.Page.SearchOf;
            var box = Named<TextBox>(pane, SearchPane.BoxName);
            Pump(() => box.IsKeyboardFocusWithin);
            box.Text = "needle";
            Pump(() => b.W.Search is { Busy: false, Looked: true }, 20);
            Pump(() => true);
            Eq(4, pane.List.ItemCount, "two files, two places");
            string note = Named<TextBlock>(pane, SearchPane.NoteName).Text!;
            True(note.Contains("不是文字 1", StringComparison.Ordinal) && note.Contains("bin", StringComparison.Ordinal), "what was not looked at: " + note);
            pane.List.SelectedItem = b.W.Search.Rows.Single(r => r.Hit is { Line: 300 });
            S621Key(pane.List, Avalonia.Input.Key.Enter);
            S661Do(b.W, Task.CompletedTask);
            Pump(() => b.Editor.SelectedText == "needle");
            Eq(("a.txt", 300), (b.W.Active!.FileName, b.Page.Code.Line), "opened there");
            for (int i = 0; i < 10; i++) Pump(() => true);
            var view = b.Editor.TextArea.TextView;
            True(view.VisualLines.Any(l => l.FirstDocumentLine.LineNumber <= 300 && l.LastDocumentLine.LineNumber >= 300), "and it can be seen");
            b.Vm.SetLanguage("en");
            Pump(() => true);
            var page = (WorkbenchPage)b.View.CurrentPage!;
            Eq((4, "needle"), (page.SearchOf.List.ItemCount, Named<TextBox>(page.SearchOf, SearchPane.BoxName).Text), "another language: the results stay");
            for (int i = 0; i < 5; i++) { Thread.Sleep(110); Pump(() => true); }
            Eq(4, page.SearchOf.List.ItemCount, "and it did not look again");
            b.Vm.SetLanguage("zh-TW");
            Pump(() => true);
            page = (WorkbenchPage)b.View.CurrentPage!;
            // typed above it: the place moves along
            S661Do(b.W, b.W.SetEditing(b.W.Active!, true));
            S662Type(b, "new\n", 0);
            page.SearchOf.List.SelectedItem = b.W.Search.Rows.Single(r => r.Hit is { Line: 300 });
            S621Key(page.SearchOf.List, Avalonia.Input.Key.Enter);
            S661Do(b.W, Task.CompletedTask);
            Eq(("needle", 301), (b.Editor.SelectedText, page.Code.Line), "the nearest one");
            b.Editor.Document.Replace(b.Editor.SelectionStart, 6, "pin");
            Pump(() => true);
            S621Key(page.SearchOf.List, Avalonia.Input.Key.Enter);
            S661Do(b.W, Task.CompletedTask);
            Pump(() => b.W.Message == b.Vm.T("workbench.search.moved"));
            box = Named<TextBox>(page.SearchOf, SearchPane.BoxName);
            box.Text = "pin";
            S621Key(box, Avalonia.Input.Key.Enter);
            Pump(() => b.W.Search is { Busy: false, Looked: true }, 20);
            Eq(1, b.W.Search.Count.Places, "what is typed and not saved is found");
            Named<CheckBox>(page.SearchOf, SearchPane.RegexName).IsChecked = true;
            box.Text = "(";
            S621Key(box, Avalonia.Input.Key.Enter);
            Eq(b.Vm.T("workbench.find.bad"), Named<TextBlock>(page.SearchOf, SearchPane.NoteName).Text, "a mistake in the rule");
            while (b.Editor.CanUndo) b.Editor.Undo();
            box.Text = "line";
            S621Key(box, Avalonia.Input.Key.Enter);
            S661Do(b.W, b.W.OpenFolder(NewDir("s663-other")));
            Pump(() => true);
            Eq((0, false), (b.W.Search.Rows.Count, b.W.Search.Busy), "another folder: the results of the last one go");
        }
        finally { S662Close(b); }
    }

    /// <summary>T637 (spec 6): 100,000 lines with 大綱 open: typing, 全部收合, 擴大選取; and 5,000 files searched; the window never stops for 1.5 s.</summary>
    private static void T637Speed()
    {
        string root = NewDir("s663-speed");
        File.WriteAllText(Path.Combine(root, "a.cs"), "class A\n{\n" + string.Concat(Enumerable.Range(0, 99_996).Select(i => i % 10 == 0 ? "    void M" + i + "() {\n" : i % 10 == 9 ? "    }\n" : "        int value = " + i + ";\n")) + "}\n");
        for (int i = 0; i < 5_000; i++)
        {
            if (i % 100 == 0) Directory.CreateDirectory(Path.Combine(root, "d" + i / 100));
            File.WriteAllText(Path.Combine(root, "d" + i / 100, i + ".txt"), "some words\nneedle " + i + "\n");
        }
        var running = S663Children();          // the engine, from other tests
        double before = _maxUiSlice;
        _maxUiSlice = 0;
        var b = S662Open(root);
        try
        {
            S662Edit(b, "a.cs");
            b.Page.ShowPane(WorkbenchPane.Outline);
            var pane = b.Page.OutlineOf;
            Pump(() => !pane.Busy && pane.Rows.Count > 1_000, 60);
            Pump(() => b.Page.Code.Folding!.AllFoldings.Count() > 1_000, 60);
            b.Editor.CaretOffset = b.Editor.Document.GetLineByNumber(50_005).EndOffset;
            b.Editor.ScrollToLine(50_000);
            Pump(() => true);
            var times = new List<double>();
            for (int i = 0; i < 60; i++)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                b.Editor.TextArea.PerformTextInput(i % 20 == 19 ? "\n" : "1");
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                times.Add(watch.Elapsed.TotalMilliseconds);
            }
            times.Sort();
            Measurements["s663_type_median_ms"] = Math.Round(times[30], 1);
            Measurements["s663_type_longest_ms"] = Math.Round(times[^1], 1);
            True(times[30] < 50, $"typing with 大綱: {times[30]:0.0} ms in the middle");
            Pump(() => !pane.Busy, 30);
            void Timed(string what, Action run)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                run();
                Measurements["s663_" + what + "_ms"] = Math.Round(watch.Elapsed.TotalMilliseconds, 1);
                True(watch.Elapsed.TotalSeconds < 1.5, what + $": {watch.Elapsed.TotalSeconds:0.00} s");
                Pump(() => true);
            }
            Timed("fold_all", () => b.Page.Code.FoldAll(true));
            Timed("unfold_all", () => b.Page.Code.FoldAll(false));
            b.Editor.CaretOffset = b.Editor.Document.GetLineByNumber(50_005).Offset + 10;
            for (int i = 0; i < 12; i++) Timed("expand", () => b.Page.Code.Expand());
            b.Editor.SelectAll();
            Timed("comment", () => b.Page.Code.SwitchComment());
            Timed("uncomment", () => b.Page.Code.SwitchComment());
            b.Editor.Select(0, b.Editor.Document.TextLength);
            Timed("indent", () => b.Page.Code.IndentAgain());
            Timed("duplicate", () => b.Page.Code.Duplicate());
            while (b.Editor.CanUndo) b.Editor.Undo();
            b.Page.ShowPane(WorkbenchPane.Search);
            var looking = System.Diagnostics.Stopwatch.StartNew();
            b.W.SearchFolder(new FolderQuestion("needle", new(), ""));
            Pump(() => !b.W.Search.Busy, 60);
            Measurements["s663_search_5000_files_s"] = Math.Round(looking.Elapsed.TotalSeconds, 2);
            Eq(5_000, b.W.Search.Count.Places, "all of them");
            Measurements["s663_longest_pause_s"] = Math.Round(_maxUiSlice, 3);
            True(_maxUiSlice < 1.5, $"longest pause {_maxUiSlice:0.00} s");
            Eq("", string.Join(" ", S663Children().Except(running)), "no program was started");
        }
        finally
        {
            _maxUiSlice = Math.Max(before, _maxUiSlice);
            S662Close(b);
        }
    }

    /// <summary>The programs that this one started and that still run.</summary>
    private static List<string> S663Children()
    {
        int me = Environment.ProcessId;
        using var find = new System.Diagnostics.Process
        {
            StartInfo = new("powershell.exe", $"-NoProfile -Command \"Get-CimInstance Win32_Process -Filter 'ParentProcessId={me}' | Where-Object Name -notin 'powershell.exe','conhost.exe' | ForEach-Object {{ $_.Name + ':' + $_.ProcessId }}\"") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true },
        };
        find.Start();
        string all = find.StandardOutput.ReadToEnd();
        find.WaitForExit();
        return [.. all.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
    }

    /// <summary>T638: the AI gets no way to these actions (one of them saves files), and the new files are small.</summary>
    private static void T638Safe()
    {
        string app = Path.Combine(_repo, "app");
        var chat = new[] { "Dsp.UI/Chat", "Dsp.UI/HomeChat", "Leaf.Tools", "Leaf.Agents", "Leaf.Bridge", "Leaf.Mcp" }.Select(f => Path.Combine(app, f)).Where(Directory.Exists)
            .SelectMany(f => Directory.GetFiles(f, "*.cs", SearchOption.AllDirectories)).Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)).ToList();
        True(chat.Count > 20, chat.Count + " files");
        foreach (string file in chat)
            True(!System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(file), @"\bLeafActions?\b|\.Actions\.(Run|All|Find)|FolderSearch|SearchFolder"), file + " has no way to the actions");
        foreach (string file in new[] { "Leaf.Design/LeafActions.cs", "Dsp.UI/ShellView.Actions.cs", "Dsp.UI/Search/ActionPanels.cs" }.Select(f => Path.Combine(app, f)).Concat(Directory.GetFiles(Path.Combine(app, "LeafStem.UI", "Workbench"), "*.cs")))
        {
            string text = File.ReadAllText(file);
            True(text.Count(c => c == '\n') <= 600, file + " is not too long");
            True(!text.Contains("Process.Start", StringComparison.Ordinal) && !text.Contains("Http" + "Client", StringComparison.Ordinal), file + " starts and loads nothing");
        }
        foreach (string file in new[] { "FolderSearch.cs", "Outline.cs", "SearchPane.cs" })
            True(!System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(Path.Combine(app, "LeafStem.UI", "Workbench", file)), @"File\.(Write|Delete|Move|Copy|Create)|HumanWorkspace"), file + " only reads");
    }

    private static void S663Shots(string dir)
    {
        string root = NewDir("s663-shots");
        S621Write(Path.Combine(root, "src", "main.py"), "import os\n\n\nclass Scanner:\n    def open(self, name):\n        print(\"你好\", name)\n\n    def close(self):\n        pass\n\n\ndef run(name):\n    Scanner().open(name)\n\n\nif __name__ == \"__main__\":\n    run(\"Leaf\")\n");
        S621Write(Path.Combine(root, "README.md"), "# Leaf\n\nopen the scanner\n");
        S621Write(Path.Combine(root, "src", "helper.cs"), "class Helper\n{\n    void Open() { }\n}\n");
        File.WriteAllBytes(Path.Combine(root, "x.bin"), [0, 1, 2, 0]);
        var b = S662Open(root);
        try
        {
            void Shot(string name)
            {
                for (int i = 0; i < 4; i++) Pump(() => true);
                using var frame = b.Window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
                frame.Save(Path.Combine(dir, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            (b.Window.Width, b.Window.Height) = (1280, 800);
            S661Do(b.W, b.W.OpenFile(b.Path(@"src\main.py")));
            void All(string t)
            {
                var page = (WorkbenchPage)b.View.CurrentPage!;
                page.ShowPane(WorkbenchPane.Outline);
                Pump(() => !page.OutlineOf.Busy);
                Shot(t + "-outline");
                page.ShowPane(WorkbenchPane.Search);
                Named<TextBox>(page.SearchOf, SearchPane.BoxName).Text = "open";
                Pump(() => b.W.Search is { Busy: false, Looked: true }, 10);
                Shot(t + "-search");
                S663Commands(b);
                Shot(t + "-commands");
                S663Key(b.Window, Avalonia.Input.Key.F1);
                Shot(t + "-shortcuts");
                S663Key(b.Window, Avalonia.Input.Key.Escape);
                S663Key(b.Window, Avalonia.Input.Key.K, KeyModifiers.Control);
                b.Vm.Search.SetQuery(b.Vm.T("workbench.files")[..1]);
                Pump(() => b.Vm.Search.Done, 20);
                Shot(t + "-ctrl-k");
                b.Vm.Search.Close();
            }
            b.Window.RequestedThemeVariant = ThemeVariant.Light;
            All("light");
            b.Window.RequestedThemeVariant = ThemeVariant.Dark;
            All("dark");
            b.Vm.SetLanguage("en");
            All("dark-en");
            b.Vm.SetLanguage("ar");
            All("dark-ar");
        }
        finally { S662Close(b); }
    }
}
