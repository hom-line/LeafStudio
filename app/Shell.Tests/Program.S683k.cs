extern alias leafcore;

using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.UI.Controls;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Notes.UI.Views;
using DuplexScanPDF.Shell.UI;
using LeafStem.UI.Controls;
using LeafStem.UI.Workbench;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.83k (K1-K8 all A, the user 2026-12-26): code in notes, coloured as in the workbench. Only the tests'
/// own temp folders are written.</summary>
internal static partial class Program
{
    /// <summary>T806 (K3 A): a note's text cut at ``` lines comes back character for character; the language word,
    /// changing it, `inline code`.</summary>
    private static void T806CodeFences()
    {
        string[] texts =
        [
            "", "plain", "a\n```python\nprint(1)\n```\nb", "```\n```", "```js\nx\n", "  ```c#  title\ny\n  ```", "a\r\n```\r\nb\r\n```\r\n",
            "```\n```\n```\n```", "x\n````md\n```\ninner\n```\n````\nz", "a\n\n```sql\n\nselect 1\n\n```\n\n", "``` not closed\nstill code",
        ];
        foreach (string t in texts) Eq(t, CodeFences.Join(CodeFences.Split(t)), "the same text back: " + t.Replace("\n", "\\n"));
        var parts = CodeFences.Split("a\n```python\nprint(1)\n```\nb");
        Eq("False,True,False", string.Join(",", parts.Select(p => p.IsCode)), "text, code, text");
        Eq("python", parts[1].Tag, "the language word");
        Eq("print(1)", parts[1].Body, "the code");
        Eq("c#", CodeFences.TagOf("  ```c#  title"), "the first word only");
        Eq("  ```rust", CodeFences.WithTag("  ```c#  title", "rust"), "another language, same indent");
        Eq("````", CodeFences.WithTag("````py", ""), "no language");
        Eq(1, CodeFences.Split("````md\n```\ninner\n```\n````").Count(p => p.IsCode), "a shorter fence inside is code");
        Eq("a|x|b|y|", string.Join("|", CodeFences.Inline("a`x`b`y`").Select(p => p.Text)) + "|", "inline pieces");
        Eq("False,True,False,True", string.Join(",", CodeFences.Inline("a`x`b`y`").Select(p => p.Code)), "which are code");
        Eq(1, CodeFences.Inline("no ``` here").Count(), "``` is not inline code");
    }

    /// <summary>T807 (K1, K2 A): the shared language rules: the written word first (also its other names), then the
    /// text's features if at least 50% sure; detection off: only what is written. Leaf.Blocks' CodeLanguage gives the
    /// same answers as before (it forwards).</summary>
    private static void T807CodeLanguage()
    {
        var r = CodeBoxLanguage.Resolve("python", "x = 1", true);
        True(r.Definition.Language == SyntaxLanguage.Python && !r.Auto && r.Shown == "Python", "written: Python");
        Eq(SyntaxLanguage.CSharp, CodeBoxLanguage.Resolve("c#", "", true).Definition.Language, "c# is C#");
        Eq(SyntaxLanguage.JavaScript, CodeBoxLanguage.Resolve("js", "", false).Definition.Language, "js, detection off: still JavaScript");
        r = CodeBoxLanguage.Resolve("cobol", "MOVE A TO B.", true);
        True(r.Definition.Language == SyntaxLanguage.Plain && r.Shown == "cobol", "a word not known: plain, the word shown");
        r = CodeBoxLanguage.Resolve("", "using System;\nnamespace A { public class B { } }", true);
        True(r.Definition.Language == SyntaxLanguage.CSharp && r.Auto, "guessed: C# (auto)");
        r = CodeBoxLanguage.Resolve("", "using System;\nnamespace A { public class B { } }", false);
        Eq(SyntaxLanguage.Plain, r.Definition.Language, "detection off: plain");
        Eq(SyntaxLanguage.Plain, CodeBoxLanguage.Resolve("", "hello there", true).Definition.Language, "not sure: plain");
        Eq(SyntaxLanguage.Cpp, CodeBoxLanguage.ById("c")!.Language, "c is coloured as C / C++");
        Eq(20, CodeBoxLanguage.Choices.Count, "20 languages in the list");
        var old = leafcore::Leaf.Blocks.CodeLanguage.Detect("def f():\n    return 1\n");
        var now = CodeGuesser.Detect("def f():\n    return 1\n");
        True(old.Language == now.Language && (int)old.Source == (int)now.Source && old.Confidence == now.Confidence, "Leaf.Blocks forwards: " + old);
        Eq("plaintext", leafcore::Leaf.Blocks.CodeLanguage.PlainText, "the plain word");
        var spans = CodeBoxLanguage.Spans("def f():\n    return 1\n", CodeBoxLanguage.ById("python")!);
        True(spans.In(0, 3).Any(s => s.Kind is SyntaxTokenKind.Keyword or SyntaxTokenKind.ControlKeyword), "def is coloured");
        string tooLong = string.Join("\n", Enumerable.Repeat("x = 1", 2001));
        Eq(0, CodeBoxLanguage.Spans(tooLong, CodeBoxLanguage.ById("python")!).In(0, tooLong.Length).Count(), "past 2,000 lines: plain");
    }

    private static (Window Window, ShellViewModel Vm, MainView Main, AllNotesViewModel Notes, string Root) OpenNotes683k(string tag, string title, string flow)
    {
        string root = NewDir(tag);
        SaveNote(root, title, flow);
        string shell = NewDir(tag + "-shell");
        new ShellSettings { DataDirectory = shell }.SaveLanguageChoice("zh-TW");
        var (window, vm, view) = Open(Services(NotesEnv([root], out _), shell));
        vm.Prefs.Animations = ShellSettings.AnimationsOff;
        vm.Prefs.Theme = ShellSettings.ThemeLight;
        vm.Navigate("notes");
        var notes = vm.Notes!;
        Pump(() => !notes.IsLoading && notes.Entries.Count == 1, 10);
        var main = view.CurrentPage as MainView ?? view.CurrentPage!.GetVisualDescendants().OfType<MainView>().First();
        notes.OpenCardCommand.Execute(notes.VisibleCards.First());
        Pump(() => notes.Detail is { Loading: false }, 10);
        Pump(() => main.GetVisualDescendants().OfType<FlowTextView>().Any(), 5);
        return (window, vm, main, notes, root);
    }

    /// <summary>T808 (K3, K4 A): reading a note: the code between ``` is a coloured box (the workbench's colours),
    /// its language at the top right, 複製 copies the code; `inline code` is in a fixed-width font; text without code
    /// is one text block as before.</summary>
    private static void T808NoteCodeReading()
    {
        string flow = "開頭 `x = 1` 說明\n```python\ndef f():\n    return 1\n```\n結尾";
        var (window, vm, main, notes, _) = OpenNotes683k("t808", "Code note", flow);
        try
        {
            var view = main.GetVisualDescendants().OfType<FlowTextView>().First();
            var box = view.Boxes.Single();
            Eq("Python", box.LanguageText, "the language at the top right");
            Eq("def f():\n    return 1", box.Body, "the code");
            True(box.Editor.IsReadOnly && !box.Editor.ShowLineNumbers, "reading: no line numbers, not written in");
            var keyword = box.Colours.In(0, 3).FirstOrDefault();
            True(keyword.Kind is SyntaxTokenKind.Keyword or SyntaxTokenKind.ControlKeyword, "def is coloured");
            Eq(EditorColours.For(ThemeVariant.Light)[keyword.Kind], EditorColours.For(box.ActualThemeVariant)[keyword.Kind], "the workbench's colours");
            string copied = "";
            box.CopyText = t => { copied = t; return Task.CompletedTask; };
            Click(box.GetVisualDescendants().OfType<Button>().First(b => b.Name == CodeBox.CopyName));
            Pump(() => copied.Length > 0, 3);
            Eq(box.Body, copied, "複製 copies the code");
            var texts = view.Children.OfType<TextBlock>().ToList();
            Eq(2, texts.Count, "the text before and after");
            var runs = texts[0].Inlines!.OfType<Avalonia.Controls.Documents.Run>().ToList();
            True(runs.Any(r => r.Text == "x = 1" && r.FontFamily.ToString().Contains("Consolas", StringComparison.Ordinal)), "inline code in a fixed-width font");
            var plain = new FlowTextView { Text = "沒有程式碼" };
            Eq(1, plain.Children.Count, "plain text: one block");
            Eq("沒有程式碼", ((TextBlock)plain.Children[0]).Text, "as before");
        }
        finally { window.Close(); }
    }

    /// <summary>T809 (K5, K6 A): writing: a page with ``` shows text pieces and code boxes (line numbers); writing in
    /// a box and picking its language go back into the page's text between the same lines; ``` then Enter makes a
    /// box; Backspace in an empty box takes it away; saved, the file has the text exactly.</summary>
    private static void T809NoteCodeEditing()
    {
        string flow = "前面\n```\nx = 1\n```\n後面";
        var (window, vm, main, notes, _) = OpenNotes683k("t809", "Edit note", flow);
        try
        {
            var detail = notes.Detail!;
            detail.EditCommand.Execute(null);
            Pump(() => detail.IsEditing && !detail.IsEditLoading && detail.EditPages.Count == 1, 10);
            var page = detail.EditPages[0];
            Eq("EditPageViewModel,CodeSegmentViewModel,EditPageViewModel", string.Join(",", page.Segments.Select(s => s.GetType().Name)), "text, code, text");
            Pump(() => main.GetVisualDescendants().OfType<CodeSegmentHost>().Any(h => h.Box is not null), 5);
            var host = main.GetVisualDescendants().OfType<CodeSegmentHost>().First();
            var box = host.Box!;
            True(box.IsEditing && box.Editor.ShowLineNumbers && !box.Editor.IsReadOnly, "writing: line numbers");
            box.Body = "x = 2\ny = 3";
            Pump(() => true);
            Eq("前面\n```\nx = 2\ny = 3\n```\n後面", page.Text, "the box's text in the page");
            box.SetTag("python");
            Pump(() => true);
            Eq("前面\n```python\nx = 2\ny = 3\n```\n後面", page.Text, "the language written after ```");
            True(box.LanguageText == "Python" && !box.LanguageGuessed, "picked: Python");
            var piece = (EditPageViewModel)page.Segments[2];
            piece.Text = "後面\n```js";
            piece.Text = "後面\n```js\n";
            Pump(() => true);
            Eq(2, page.Segments.OfType<CodeSegmentViewModel>().Count(), "``` and Enter made a box");
            Eq("前面\n```python\nx = 2\ny = 3\n```\n後面\n```js\n\n```\n", page.Text, "closed, an empty line after");
            var made = page.Segments.OfType<CodeSegmentViewModel>().Last();
            made.Remove!();
            Pump(() => true);
            Eq(1, page.Segments.OfType<CodeSegmentViewModel>().Count(), "Backspace: the box went");
            Eq("前面\n```python\nx = 2\ny = 3\n```\n後面\n", page.Text, "the text around it joined");
            // a page without ```: typing ``` and Enter in its one box
            var lone = new EditPageViewModel(1, "", "abc", _ => [], _ => { });
            Eq(false, lone.IsSegmented, "no code: the page itself");
            lone.Text = "abc\n```";
            lone.Text = "abc\n```\n";
            True(lone.IsSegmented && lone.Segments.OfType<CodeSegmentViewModel>().Count() == 1, "a box came");
            Eq("abc\n```\n\n```\n", lone.Text, "closed");
            Wait(detail.SaveAsync(false));          // the page opens again as a new detail
            Pump(() => notes.Detail is { IsViewing: true, Loading: false } d && d != detail, 10);
            var entry = notes.Entries.Single(e => e.Title == "Edit note");
            Eq("前面\n```python\nx = 2\ny = 3\n```\n後面\n", FlowTextEditor.Read(entry).FlowTexts[0], "saved exactly");
        }
        finally { window.Close(); }
    }

    /// <summary>T810 (K7 A): 設定 → 外觀 → 程式碼顏色: a colour picked is kept in the settings file and used at once by
    /// the workbench's colour table (so by notes and project notes); 恢復預設; detection off is kept and plain boxes stay plain.</summary>
    private static void T810CodeColourSettings()
    {
        var (window, vm, view) = OpenR1();
        try
        {
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => true);
            var page = view.CurrentPage!;
            var expander = page.GetVisualDescendants().OfType<Expander>().Single(e => e.Name == ShellView.CodeColourNames.Expander);
            expander.IsExpanded = true;
            Pump(() => true);
            string before = EditorColours.Current("string", false);
            var swatch = page.GetVisualDescendants().OfType<Button>().Single(b => b.Name == ShellView.CodeColourNames.Swatch("string", false));
            True(vm.Prefs.SetCodeColour("string", false, "#123456"), "a colour");
            Eq("#123456", EditorColours.Current("string", false), "used");
            Eq("#123456", ((ISolidColorBrush)EditorColours.For(ThemeVariant.Light)[SyntaxTokenKind.MatlabString]).Color.ToString().Replace("#ff", "#", StringComparison.OrdinalIgnoreCase).ToUpperInvariant(), "for every kind of the group");
            Eq("#123456", new ShellSettings { DataDirectory = _r1Shell }.LoadCodeColours()["light.string"], "kept in the settings file");
            Pump(() => true);
            True(AutomationName(swatch).EndsWith("#123456", StringComparison.Ordinal), "the swatch shows it: " + AutomationName(swatch));
            False(vm.Prefs.SetCodeColour("string", false, "blue-ish"), "not a colour");
            Click(page.GetVisualDescendants().OfType<Button>().Single(b => b.Name == ShellView.CodeColourNames.Reset));
            Pump(() => true);
            Eq(before, EditorColours.Current("string", false), "恢復預設");
            Eq(0, new ShellSettings { DataDirectory = _r1Shell }.LoadCodeColours().Count, "nothing kept");
            vm.Prefs.CodeAutoDetect = false;
            False(new ShellSettings { DataDirectory = _r1Shell }.LoadCodeAutoDetect(), "detection off is kept");
            var box = new CodeBox("using System;\nnamespace A { public class B { } }", "", false, k => k, () => vm.Prefs.CodeAutoDetect);
            Eq(SyntaxLanguage.Plain, box.Language.Language, "off: a box with no language stays plain");
            vm.Prefs.CodeAutoDetect = true;
            box = new CodeBox("using System;\nnamespace A { public class B { } }", "", false, k => k, () => vm.Prefs.CodeAutoDetect);
            True(box.Language.Language == SyntaxLanguage.CSharp && box.LanguageGuessed, "on: guessed");
        }
        finally { vm.Prefs.ResetCodeColours(); vm.Prefs.CodeAutoDetect = true; CloseR1(window, vm); }
    }

    private static string AutomationName(Control c) => Avalonia.Automation.AutomationProperties.GetName(c) ?? "";

    /// <summary>T811 (K4 A, GUI pause): a note with 2,000 lines of code opens and scrolls without the screen stopping
    /// for 1.5 s (the box shows 480 px and scrolls inside).</summary>
    private static void T811LongCode()
    {
        string code = string.Join("\n", Enumerable.Range(1, 2000).Select(i => $"def f{i}(x):\n    return x + {i}  # line {i}"));
        double was = _maxUiSlice;
        _maxUiSlice = 0;
        var sw = Stopwatch.StartNew();
        var (window, vm, main, notes, _) = OpenNotes683k("t811", "Long code", "```python\n" + code + "\n```");
        try
        {
            var box = main.GetVisualDescendants().OfType<FlowTextView>().First().Boxes.Single();
            True(box.Bounds.Height <= 520, "the box is not 4,000 lines tall: " + box.Bounds.Height);
            for (int i = 0; i < 20; i++) { box.Editor.ScrollToVerticalOffset(i * 2000); Pump(() => true); }
            True(_maxUiSlice < 1.5, $"longest UI slice {_maxUiSlice:0.000} s (limit 1.5 s)");
            Console.WriteLine($"  T811 opened and scrolled in {sw.Elapsed.TotalSeconds:0.00} s, longest UI slice {_maxUiSlice:0.000} s");
        }
        finally { window.Close(); _maxUiSlice = Math.Max(was, _maxUiSlice); }
    }
}
