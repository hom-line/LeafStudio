using System.Text;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using LeafStem.Engine.CodeIntel;
using LeafStem.Engine.Processes;
using LeafStem.UI.Controls;
using LeafStem.UI.Workbench;
using WN = LeafStem.UI.Workbench.WorkbenchPage.Names;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    /// <summary>T610 (G7 A; spec 4): Leaf Chat gets only the page's name; no tool, bridge or chat code knows the workbench; files are never
    /// written; no program is started.</summary>
    private static void T610NothingLeaves()
    {
        string root = NewDir("s661-safe"), path = Path.Combine(root, "secret.py");
        S621Write(path, "token = 'do-not-leak'\n");
        string sha = Sha(path);
        var written = File.GetLastWriteTimeUtc(path);
        var (window, vm, view) = S661Shell(null);
        try
        {
            var page = S661Page(vm, view);
            var w = vm.Workbench!;
            S661Do(w, w.OpenFolder(root));
            S661Do(w, w.OpenFile(path));
            page.Code.Editor.TextArea.PerformTextInput("x");
            S621Key(page.Code.Editor.TextArea, Avalonia.Input.Key.Delete);
            S621Key(page.Code.Editor.TextArea, Avalonia.Input.Key.S, KeyModifiers.Control);
            Eq("token = 'do-not-leak'\n", page.Code.Editor.Text, "typing changes nothing");
            vm.Navigate(ShellViewModel.Home);
            var given = vm.PageAttachment()!;
            Eq((vm.T("nav.workbench"), "page", ""), (given.Name, given.Kind, given.Text), "only the page's name");
            True(!StemProcess.Allowed && StemProcess.Running.Count == 0, "programs stay turned off");
        }
        finally { Close(window, vm); }
        Eq((sha, written), (Sha(path), File.GetLastWriteTimeUtc(path)), "the file is as it was");
        Eq(1, Directory.GetFileSystemEntries(root).Length, "nothing beside it");
        string ui = Path.Combine(_repo, "app", "Dsp.UI");
        var who = Directory.EnumerateFiles(Path.Combine(_repo, "app"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains("\\obj\\") && !f.Contains("\\bin\\") && !f.Contains(".Tests\\") && !f.Contains("\\LeafStem.") && File.ReadAllText(f) is var t && (t.Contains("LeafStem.") || t.Contains("Workbench")))
            .Select(f => Path.GetRelativePath(Path.Combine(_repo, "app"), f).Replace('\\', '/')).Order(StringComparer.Ordinal);
        // S6.83k (K1 A; the user 2026-12-26 chose 「Allow the shared parts」): the colouring shared with notes and project notes
        // (Leaf.Syntax, Leaf.Design/Code) is a shared part; any other file that knows the workbench is still named one by one
        static bool Shared(string f) => f.StartsWith("Leaf.Syntax/", StringComparison.Ordinal) || f.StartsWith("Leaf.Design/Code/", StringComparison.Ordinal);
        // S6.LH5-LH7 (user 2026-12-28 chose 「加進清單」 after the full suite): Leaf Chat's 工作台 tools, turn card, evaluation and
        // commands name the 工作台 (they read its folder, propose, put back what the person agreed to; they never save by themselves,
        // which T622 checks); the eleven Leaf Chat files are named here one by one like the rest.
        Eq("Dsp.UI/Chat/ShellChatWorkbench.cs Dsp.UI/HomeChat/ChatEval.cs Dsp.UI/HomeChat/ChatModel.cs Dsp.UI/HomeChat/ChatPrefs.cs Dsp.UI/HomeChat/ChatWorkbench.cs Dsp.UI/HomeChat/HomeChatSheets.cs Dsp.UI/HomeChat/HomeChatView.Tools.cs Dsp.UI/HomeChat/HomeChatViewModel.Commands.cs Dsp.UI/HomeChat/HomeChatViewModel.Eval.cs Dsp.UI/HomeChat/HomeChatViewModel.Workbench.cs Dsp.UI/HomeChat/HomeChatViewModel.cs "
         + "Dsp.UI/Projects/NoteEditorView.cs Dsp.UI/ShellServices.cs Dsp.UI/ShellView.CodeColours.cs Dsp.UI/ShellView.cs Dsp.UI/ShellViewModel.cs Leaf.Blocks/CodeLanguage.cs Leaf.Design/LeafGlyphs.cs Leaf.Design/UiPrefs.cs",
            string.Join(" ", who.Where(f => !f.StartsWith("Dsp.Core/", StringComparison.Ordinal) && !Shared(f))), "who knows the workbench");
    }

    /// <summary>T611: folding of 100,000 lines of braces and of Python does not take long, also when the text is made to be slow.</summary>
    private static void T611FoldingTime()
    {
        foreach (var (name, text) in new[]
                 {
                     (".cs", string.Concat(Enumerable.Repeat("{\n", 50_000)) + string.Concat(Enumerable.Repeat("}\n", 50_000))),
                     (".py", string.Concat(Enumerable.Range(0, 100_000).Select(i => i % 5 == 0 ? "def f():\n" : "    x = 1\n"))),
                     (".py", string.Concat(Enumerable.Range(0, 2_000).Select(i => new string(' ', i) + "if x:\n"))),
                     (".md", string.Concat(Enumerable.Repeat("# a\ntext\n", 50_000))),
                 })
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var folds = Task.Run(() => CodeFoldingEngine.ComputeFoldableRegions(text, name)).GetAwaiter().GetResult();
            True(name == ".md" || folds.Count > 1_000, $"{name}: {folds.Count} foldings");
            True(watch.Elapsed.TotalSeconds < 20, $"{name}: {folds.Count} foldings in {watch.Elapsed.TotalSeconds:0.0} s");
        }
    }

    /// <summary>--workbench-shots: pictures of the page, light, dark, from right to left, narrow; to look at.</summary>
    private static void WorkbenchShots(string folder)
    {
        string root = NewDir("workbench-demo");
        S621Write(Path.Combine(root, "src", "Program.cs"), "using System;\n\n// 中文註解\nnamespace Demo;\n\npublic static class Program\n{\n    [STAThread]\n    public static int Main(string[] args)\n    {\n        string name = $\"Leaf {args.Length}\";\n        for (int i = 0; i < 42; i++)\n        {\n            Console.WriteLine(name);\n        }\n        return 0;\n    }\n}\n");
        S621Write(Path.Combine(root, "src", "data.json"), "{\"a\": 1}\n");
        S621Write(Path.Combine(root, "README.md"), "# 說明\n\n這是**範例**。\n\n- 一\n- 二\n\n```py\nprint(1)\n```\n");
        S621Write(Path.Combine(root, "photo.png"));
        var (window, vm, view) = S661Shell(null);
        void Shot(string name)
        {
            for (int i = 0; i < 3; i++) Pump(() => true);
            using var frame = window.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(folder, name + ".png"), PngBitmapEncoderOptions.Default);
        }
        var page = S661Page(vm, view);
        var w = vm.Workbench!;
        Shot("1-welcome");
        S661Do(w, w.OpenFolder(root));
        S661Do(w, w.Toggle(w.Rows[0]));
        S661Do(w, w.OpenFile(Path.Combine(root, "README.md")));
        S661Do(w, w.OpenFile(Path.Combine(root, "src", "Program.cs")));
        S621Key(page.Code.Editor, Avalonia.Input.Key.F, KeyModifiers.Control);
        Named<TextBox>(page, FindBar.BoxName).Text = "name";
        Pump(() => !page.Find.Searching);
        Shot("2-code-light");
        Avalonia.Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        Shot("3-code-dark");
        page.Find.Close();
        page.OpenQuick();
        Pump(() => !page.Quick.Busy);
        Shot("4-quick-dark");
        page.Quick.Close();
        Avalonia.Application.Current.RequestedThemeVariant = ThemeVariant.Light;
        w.Select(w.Tabs.First(t => t.IsMarkdown));
        w.SetPreview(w.Active!, true);
        Shot("5-preview");
        S661Do(w, w.OpenFile(Path.Combine(root, "photo.png")));
        Shot("6-picture");
        w.Select(w.Tabs.First(t => t.FileName == "Program.cs"));
        vm.SetLanguage("ar");
        Shot("7-arabic");
        vm.SetLanguage("en");
        window.Width = 640;
        Shot("8-narrow-english");
        Close(window, vm);
    }
}
