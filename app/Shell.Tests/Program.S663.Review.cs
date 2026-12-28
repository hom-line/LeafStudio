using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Search;
using LeafStem.UI.Controls;
using LeafStem.UI.Workbench;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.63 T639: what the review of Codex found.</summary>
internal static partial class Program
{
    private static void T639Review()
    {
        string root = NewDir("s663-review");
        S621Write(Path.Combine(root, "a.js"), "function a() {\nlet x = `one\n  two {  \n`;\n/* {\n * b\n */\ny();\n}\n");
        S621Write(Path.Combine(root, "a.cs"), "class A\n{\nstring s = @\"one\n  two  \n\";\n}\n");
        S621Write(Path.Combine(root, "a.go"), "func a() {\nx := `one\n  two\n`\n}\n");
        S621Write(Path.Combine(root, "deep.js"), string.Concat(Enumerable.Repeat("{\n", 20_000)));
        S621Write(Path.Combine(root, "deep.cs"), string.Concat(Enumerable.Range(0, 30_000).Select(i => "class A" + i + " {\n")));
        S621Write(Path.Combine(root, "b.py"), "def a():\n    pass\n");
        S621Write(Path.Combine(root, "c.txt"), "Xneedle and needle\n" + new string('y', 3_000) + "\n");
        var b = S662Open(root);
        try
        {
            string Offered() => string.Join(" ", b.Vm.Actions.All.Where(a => a.Place == b.Vm.CurrentKey && a.IsOffered).Select(a => a.Id)) + " ";
            // 1: the home page
            b.Vm.Navigate(ShellViewModel.Home);
            Pump(() => true);
            True(Offered().Contains("home.new ", StringComparison.Ordinal) && Offered().Contains("home.find ", StringComparison.Ordinal), "the home page has its commands: " + Offered());
            True(b.Vm.Actions.Run("home.side") , "and they work");
            // 20
            b.Vm.Navigate(ShellViewModel.ExplorerKey);
            Pump(() => true);
            True(!Offered().Contains("explorer.back ", StringComparison.Ordinal), "nowhere to go back to");
            b.Vm.Navigate(ShellViewModel.WorkbenchKey);
            Pump(() => true);

            // 5, 6: 自動縮排
            void Indented(string name, string wanted)
            {
                S662Edit(b, name);
                b.Editor.SelectAll();
                b.Page.Code.IndentAgain();
                Eq(wanted, b.Editor.Text, name);
                b.Editor.Undo();
            }
            Indented("a.js", "function a() {\n    let x = `one\n  two {  \n`;\n    /* {\n * b\n */\n    y();\n}\n");
            Indented("a.cs", "class A\n{\n    string s = @\"one\n  two  \n\";\n}\n");
            Indented("a.go", "func a() {\n    x := `one\n  two\n`\n}\n");
            foreach (var (name, text) in new[]
            {
                ("raw.cs", "{\nvar a = \"\"\"\n  x {\n  \"\"\";\nvar b = \"/*\"; // it's\nc();\n}\n"), ("raw.java", "{\nvar a = \"\"\"\n  x {\n  \"\"\";\nvar b = '\"';\nc();\n}\n"),
                ("raw.rs", "{\nlet a = r#\"one\n  \"two {\n\"#;\nlet b: &'a str = \"x\n  y\";\nc();\n}\n"), ("crlf.js", "{\nlet a = '/*';\nlet b = \"x\\\r\n  y {\";\nlet c = 'x\\\r\n  y';\nc();\n}\n"), ("raw.css", "{\na: url(http://x); /* x\n  y */\n}\n"),
                ("raw8.cpp", "{\nauto a = u8R\"(one\n  two\n)\";\nauto b = LR\"(one\n  two\n)\";\nc();\n}\n"), ("raw.cpp", "{\nauto a = R\"z(one\n  )\" two {\n)z\";\nint b = 1;\nc();\n}\n"),
            })
            {
                S621Write(b.Path(name), text);
                // the lines with a ; after the text, and the ones that only go on, are told apart by what they begin with
                var lines = text.Split('\n');
                string[] moved = ["var ", "let ", "auto ", "int ", "c()", "a: "];
                Indented(name, string.Join("\n", lines.Select(l => moved.Any(m => l.StartsWith(m, StringComparison.Ordinal)) ? "    " + l : l)));
            }
            S662Edit(b, "deep.js");
            b.Editor.SelectAll();
            b.Page.Code.IndentAgain();
            True(b.Editor.Text.Length < 5_000_000, "very deep: " + b.Editor.Text.Length);
            b.Editor.Undo();
            b.Editor.Document.Insert(0, new string(' ', 100_000) + "x\n");
            b.Editor.Select(b.Editor.Document.GetLineByNumber(2).Offset, b.Editor.Document.TextLength - b.Editor.Document.GetLineByNumber(2).Offset);
            string wide = b.Editor.Text;
            b.Page.Code.IndentAgain();
            True(b.Editor.Text == wide, "far to the right: nothing is done instead of gigabytes");
            while (b.Editor.CanUndo) b.Editor.Undo();
            // 7
            True(Outline.Read("deep.cs", SyntaxLanguage.CSharp, File.ReadAllText(b.Path("deep.cs")))!.Count > 100, "very deep classes do not end the program");

            // 3: under the history
            var tab = S662Edit(b, "b.py");
            b.W.Compare(new WorkbenchCompare(tab, "", "", History: true));
            Pump(() => true);
            foreach (string no in new[] { "cut", "paste", "duplicate", "comment", "expand", "fold" }) True(!Offered().Contains("workbench." + no + " ", StringComparison.Ordinal), no + " not under the history");
            b.Page.Find.Open(true);
            True(!b.Page.Find.CanReplace(), "取代 not either");
            b.Page.Find.Close();
            b.W.Compare(null);
            Pump(() => true);
            // 4: 快速開檔 is still there, but the person is in the text
            b.Page.OpenQuick();
            True(b.Page.Quick.IsVisible, "快速開檔");
            b.Editor.CaretOffset = 0;
            S662Press(b, PhysicalKey.D, RawInputModifiers.Control);
            Eq((false, "def a():\ndef a():\n    pass\n"), (b.Page.Quick.IsVisible, b.Editor.Text), "Ctrl+D never deletes the line");
            b.Editor.Undo();
            // 19: a box of columns
            b.Editor.TextArea.Selection = new AvaloniaEdit.Editing.RectangleSelection(b.Editor.TextArea, new(1, 1), new(2, 3));
            True(b.Page.Code.Boxed && !Offered().Contains("workbench.duplicate ", StringComparison.Ordinal) && !Offered().Contains("workbench.comment ", StringComparison.Ordinal), "not for a box");
            S662Press(b, PhysicalKey.D, RawInputModifiers.Control);
            Eq("def a():\n    pass\n", b.Editor.Text, "nothing is changed");
            b.Editor.Select(0, 0);
            // 21
            b.Editor.Select(5, 0);
            b.Page.Code.Expand();
            True(b.Page.Code.CanShrink, "there is a way back");
            var (start, length) = (b.Editor.SelectionStart, b.Editor.SelectionLength);
            S661Do(b.W, b.W.OpenFile(b.Path("c.txt")));
            b.Editor.Select(start, length);
            True(!b.Page.Code.CanShrink, "not in another file");

            // 10, 11, 12: 大綱
            var pane = b.Page.OutlineOf;
            S661Do(b.W, b.W.OpenFile(b.Path("b.py")));
            b.Page.ShowPane(WorkbenchPane.Outline);
            Pump(() => !pane.Busy && pane.Rows.Count == 1);
            b.Page.ShowPane(WorkbenchPane.Files);
            S662Type(b, "def z():\n    pass\n", 0);
            b.Page.ShowPane(WorkbenchPane.Outline);
            b.Page.ShowPane(WorkbenchPane.Files);
            b.Page.ShowPane(WorkbenchPane.Outline);
            Pump(() => !pane.Busy && pane.Rows.Count == 2);
            while (b.Editor.CanUndo) b.Editor.Undo();
            S661Do(b.W, Task.CompletedTask);
            foreach (var t in b.W.Tabs.ToList()) S661Do(b.W, b.W.Close(t));
            Pump(() => !pane.Busy);
            Eq(0, pane.Rows.Count, "no file: no 大綱");
            b.Page.ShowPane(WorkbenchPane.Files);

            // 13, 14: places
            Eq(0, new FolderHit("", 1, 1, "needle", "", "", "").Nearest("needle and needle") ?? -1, "one letter before it went");
            var rows = new List<SearchRow>();
            S663Search(root, "y+", new(UseRegex: true), "c.txt", rows);
            var longOne = rows[1].Hit!;
            Eq((3_000, 0), (longOne.LengthAt(File.ReadAllText(b.Path("c.txt")), longOne.Offset), longOne.LengthAt(new string('y', 1_000) + new string('z', 3_000), 0)), "all of it, or only the place");
            Eq(6, new FolderHit("", 5, 1, "abc", "", "", "").Nearest("xxxabcabc") ?? -1, "the nearer one");
            Eq((3_000, 1_000), (rows[1].Hit!.Length, rows[1].Hit!.Found.Length), "a long one is selected whole");
            // 15, 16, 17
            b.W.SearchFolder(new FolderQuestion("(", new(UseRegex: true), ""));
            True(b.W.Search.Bad, "a mistake");
            b.W.Search.Folder(null);
            True(!b.W.Search.Bad, "goes with the folder");
            b.Page.ShowPane(WorkbenchPane.Search);
            var box = Named<TextBox>(b.Page.SearchOf, SearchPane.BoxName);
            box.Text = "needle";
            Pump(() => b.W.Search is { Busy: false, Count.Places: 2 });
            box.Text = "n";
            Pump(() => b.W.Search.Rows.Count == 0);
            box.Text = "needle";
            Pump(() => b.W.Search is { Busy: false, Count.Places: 2 });

            // 2: a question comes while something lies over the page
            tab = S662Edit(b, "b.py");
            S662Type(b, "x", 0);
            S663Key(b.Window, Avalonia.Input.Key.F1);
            b.Window.Close();
            Pump(() => b.W.Asking is not null);
            Pump(() => true);
            True(b.View.OpenCard is null, "the question is not covered");
            S663Key(b.Window, Avalonia.Input.Key.K, KeyModifiers.Control);
            S663Key(b.Window, Avalonia.Input.Key.P, CtrlShift);
            True(b.View.OpenCard is null && !b.Vm.Search.IsOpen, "and stays so");
            S662Answer(b, 2);
            Pump(() => b.W.Asking is null);
            S663Commands(b);
            _ = b.W.Close(tab);
            Pump(() => b.W.Asking is not null && b.View.OpenCard is null);
            S662Answer(b, 1);
            S662Idle(b);

            // 9: AltGr writes letters
            b.Vm.Navigate(ShellViewModel.ExplorerKey);
            Pump(() => true);
            foreach (var key in new[] { Avalonia.Input.Key.L, Avalonia.Input.Key.F, Avalonia.Input.Key.N })
            {
                var e = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift };
                b.View.CurrentPage!.RaiseEvent(e);
                True(!e.Handled, "AltGr+" + key);
            }
            b.Vm.Navigate(ShellViewModel.Home);
            Pump(() => true);
            var f = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.F, KeyModifiers = KeyModifiers.Control | KeyModifiers.Alt };
            b.View.CurrentPage!.RaiseEvent(f);
            True(!f.Handled, "AltGr+F on the home page");
        }
        finally { S662Close(b); }
    }
}
