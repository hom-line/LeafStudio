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

/// <summary>S6.61 T599-T611 (spec _handoff/S6_61_WORKBENCH_SPEC_zh_TW.md, G1-G8 A): 工作台, for reading only.</summary>
internal static partial class Program
{
    private static (Window Window, ShellViewModel Vm, ShellView View) S661Shell(string? stem, List<string>? outside = null, Func<Task<string?>>? folder = null, Func<Task<string?>>? file = null, string? chat = null,
        Func<DuplexScanPDF.Notes.Engine.IPdfEngine?>? pdf = null, Func<DuplexScanPDF.Shell.UI.HomeChat.IChatRuntime?>? runtime = null)
    {
        var s = Services(NotesEnv([], out _), NewDir("s661-shell"), openInSystem: p => (outside ?? []).Add(p));
        return Open(new ShellServices
        {
            Records = s.Records, OpenInSystem = s.OpenInSystem, Notes = s.Notes, Camera = s.Camera, RestoreCameraTempRoot = s.RestoreCameraTempRoot, Settings = s.Settings,
            LocateAlgo = s.LocateAlgo, AlgoSessionBase = s.AlgoSessionBase, AlgoStartDelay = null, HandwritingUserData = s.HandwritingUserData, CreateNotes = s.CreateNotes,
            EngineStatus = s.EngineStatus, TempRoot = NewDir("s661-temp"), StemData = stem, PickWorkbenchFolder = folder, PickWorkbenchFile = file, ChatData = chat,
            WorkbenchEngine = pdf ?? (() => null),          // S6.81: none unless the test gives one (never the installed one)
            ChatRuntime = runtime is null ? null : _ => runtime(), ChatModels = runtime is null ? null : NewDir("s661-models"),          // S6.83o: a fake model only
        });
    }

    private static WorkbenchPage S661Page(ShellViewModel vm, ShellView view)
    {
        vm.Navigate(ShellViewModel.WorkbenchKey);
        Pump(() => true);
        return (WorkbenchPage)view.CurrentPage!;
    }

    private static void S661Do(WorkbenchViewModel w, Task task)
    {
        Pump(() => task.IsCompleted && w.Working == 0, 60);
        Pump(() => true);
        task.GetAwaiter().GetResult();
    }

    private static string S661Rows(WorkbenchViewModel w) => string.Join(" ", w.Rows.Select(r => new string('.', r.Depth) + r.Entry.Name));
    private static string S661Tabs(WorkbenchViewModel w) => string.Join(" ", w.Tabs.Select(t => (ReferenceEquals(t, w.Active) ? "*" : "") + t.FileName));

    /// <summary>T599 (spec 4): each language's tokens are the whole text again; the colours of a whole file are at the right places; nothing
    /// in a file can stop the program (deep nesting); a long file is also coloured.</summary>
    private static void T599Colours()
    {
        var samples = new Dictionary<string, string>
        {
            ["a.cs"] = "// 註解\r\n[Fact]\npublic int X => $\"a{b:N0}\" + @\"c\\\" + 'q'; /* 兩\n行 */ #if X\n", ["a.py"] = "@d\ndef f(x: int):\n\tr = f\"{x!r} {{}} {x}\"\n\t'''多\n行'''\n# c",
            ["a.m"] = "%% 標題\nx = A' * [1 2]'; disp('中文')\n%{\nblock\n%}\n", ["a.js"] = "const a = `x${b + `y${c}`}z`; // 尾\n", ["a.ts"] = "interface A<T> { b: string }",
            ["a.json"] = "{\"鍵\": [1, true, null, \"值\", \"a\\\"b: c\\\\\"]}\n", ["a.xml"] = "<!-- 註 --><a b='1' c=\"2\">文字</a>", ["a.html"] = "<div class=x>甲<br/></div>", ["a.css"] = ".a{color:#fff;/*x*/}",
            ["a.md"] = "# 標題\n\n**粗** `code`\n```cs\nint x;\n```\n- 項", ["a.yml"] = "a: \nb:   \n- c: 'd' # e\n  f: 1", ["a.toml"] = "[a]\nb = 1 # c\n", ["a.ps1"] = "$a = \"b $c\"; Get-Item # d",
            ["a.sh"] = "#!/bin/sh\necho \"$A ${B}\" # c\n", ["a.sql"] = "SELECT 1 -- 註\nFROM t", ["a.rs"] = "fn main() { let x = r\"a\"; }", ["a.go"] = "func a() { b := `c` }", ["a.java"] = "@A class B { char c = 'd'; }",
            ["a.kt"] = "val a = \"$b ${c}\"", ["a.cpp"] = "#include <a>\nint main() { return 'a'; }", ["a.txt"] = "純文字 plain", ["a.axaml"] = "<Grid x:Name=\"a\"/>",
        };
        var brushes = EditorColours.For(ThemeVariant.Light);
        foreach (var (name, asWritten) in samples)
        {
            string text = asWritten.Replace("\r\n", "\n");
            var result = LightweightSyntaxHighlighter.Tokenize(text, name);
            Eq(text, string.Concat(result.Tokens.Select(t => t.Text)), name + ": the tokens are the text");
            var spans = LightweightSyntaxHighlighter.Spans(text, name).In(0, text.Length).ToList();
            int at = 0;
            foreach (var token in result.Tokens)
            {
                if (brushes.ContainsKey(token.Kind) && token.Text.Trim().Length > 0)
                    True(spans.Any(s => s.Start <= at && s.End >= at + token.Text.Length && s.Kind == token.Kind), $"{name}: {token.Kind} <{token.Text}> is at {at}");
                at += token.Text.Length;
            }
            True(spans.Zip(spans.Skip(1)).All(p => p.First.End <= p.Second.Start), name + ": in order");
            True(name == "a.txt" || spans.Count > 0, name + " has colours");
            string crlf = text.Replace("\n", "\r\n");
            string Parts(string of, IEnumerable<(int Start, int End, SyntaxTokenKind Kind)> all) => string.Join("|", all.Select(s => s.Kind + of[s.Start..s.End].Replace("\r", "")));
            Eq(Parts(text, spans), Parts(crlf, LightweightSyntaxHighlighter.Spans(crlf, name).In(0, crlf.Length)), name + ": the same with CRLF");
        }
        string deep = "x = `" + string.Concat(Enumerable.Repeat("${`", 20_000));
        _ = LightweightSyntaxHighlighter.Spans(deep, "a.js").Count;
        _ = LightweightSyntaxHighlighter.Spans("f\"" + string.Concat(Enumerable.Repeat("{f'", 20_000)), "a.py").Count;
        string many = string.Concat(Enumerable.Range(0, 5000).Select(i => "int a" + i + " = 1; // c\n"));
        True(LightweightSyntaxHighlighter.Spans(many, "a.cs").In(many.Length - 20, many.Length).Any(s => s.Kind == SyntaxTokenKind.Comment), "the end of a long file is coloured");
        foreach (var kind in Enum.GetValues<SyntaxTokenKind>().Where(k => k != SyntaxTokenKind.Plain)) True(brushes.ContainsKey(kind), kind + " has a colour");
    }

    /// <summary>T600 (G5 A; spec 4): encodings, line ends, sizes; a file another program writes or locks; what is no text.</summary>
    private static void T600Files()
    {
        string folder = NewDir("s661-files");
        WorkbenchFile Read(string name, byte[]? bytes)
        {
            string path = Path.Combine(folder, name);
            if (bytes is not null) File.WriteAllBytes(path, bytes);
            return Task.Run(() => WorkbenchFile.ReadAsync(path)).GetAwaiter().GetResult();
        }
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        const string text = "中文\r\nabc\r\n";
        foreach (var (name, encoding) in new (string, Encoding)[]
                 { ("UTF-8", new UTF8Encoding(false)), ("UTF-8 BOM", new UTF8Encoding(true)), ("UTF-16 LE", Encoding.Unicode), ("UTF-16 BE", Encoding.BigEndianUnicode), ("Big5", Encoding.GetEncoding(950)) })
        {
            var file = Read(name + ".txt", [.. encoding.GetPreamble(), .. encoding.GetBytes(text)]);
            Eq((FileLook.Full, text, name, "CRLF"), (file.Look, file.Text, file.Encoding, file.LineEnds), name);
        }
        Eq(("a\nb", "LF"), (Read("lf.txt", "a\nb"u8.ToArray()).Text, Read("lf.txt", null).LineEnds), "LF");
        Eq("mixed", Read("mix.txt", "a\nb\r\nc"u8.ToArray()).LineEnds, "mixed");
        Eq(("", "", FileLook.Full), (Read("empty.txt", []).Text, Read("empty.txt", null).LineEnds, Read("empty.txt", null).Look), "an empty file");
        Eq(("?", FileLook.Full), (Read("odd.txt", [0x41, 0xFF, 0x0A, 0xFF]).Encoding, Read("odd.txt", null).Look), "an unknown encoding is still shown");
        Eq((FileLook.NotText, null), (Read("bin.dat", [1, 0, 2, 0, 0]).Look, Read("bin.dat", null).Text), "bytes are no text");
        Eq(FileLook.NotText, Read("a.PDF", "%PDF"u8.ToArray()).Look, "a PDF");
        Eq(FileLook.Missing, Read("none.txt", null).Look, "no file");
        Eq(FileLook.ManyLines, Read("lines.txt", Encoding.ASCII.GetBytes(new string('\n', WorkbenchFile.LinesLimit))).Look, "so many lines that memory would run out");
        Eq(FileLook.LongLine, Read("long.txt", Encoding.ASCII.GetBytes(new string('a', WorkbenchFile.LineLimit + 1))).Look, "one very long line");
        byte[] big = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("0123456789abcde\n", (int)(WorkbenchFile.FullLimit / 16) + 1)));
        Eq(FileLook.Plain, Read("big.cs", big).Look, "over 5 MB: only text");
        Eq(FileLook.Full, Read("edge.cs", big[..(int)WorkbenchFile.FullLimit]).Look, "5 MB: everything");
        using (var huge = File.Create(Path.Combine(folder, "huge.txt"))) huge.SetLength(WorkbenchFile.PlainLimit + 1);
        var tooLarge = Read("huge.txt", null);
        Eq((FileLook.TooLarge, null), (tooLarge.Look, tooLarge.Text), "over 50 MB is not read");
        string shared = Path.Combine(folder, "shared.txt");
        using (var held = new FileStream(shared, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            held.Write("x"u8);
            held.Flush();
            Eq("x", Read("shared.txt", null).Text, "while another program writes it");
        }
        using (new FileStream(shared, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Eq(FileLook.Unreadable, Read("shared.txt", null).Look, "locked");
    }

    /// <summary>T601 (spec 4): folders that are not shown, links that go round, 10,000 files in one folder, 快速開檔's order.</summary>
    private static void T601Folders()
    {
        string root = NewDir("s661-tree");
        foreach (string f in new[] { "a10.cs", "a2.cs", "src\\MainWindow.cs", "src\\deep\\main.txt", "bin\\x.dll", ".git\\HEAD", "node_modules\\m.js", "obj\\o.txt" }) S621Write(Path.Combine(root, f));
        Junction258(root, Path.Combine(root, "src", "loop"));
        string Names(bool all) => string.Join(" ", FolderReader.Read(root, all)!.Select(e => e.Name));
        Eq("src a2.cs a10.cs", Names(false), "the usual ones");
        Eq(".git bin node_modules obj src a2.cs a10.cs", Names(true), "全部顯示");
        var loop = FolderReader.Read(Path.Combine(root, "src"), false)!.Single(e => e.Name == "loop");
        Eq((true, true), (loop.IsFolder, loop.IsLink), "a link is marked");
        Eq(null, FolderReader.Read(Path.Combine(root, "nothing"), false), "a folder that cannot be read");
        var index = FileIndex.Build(root, false);
        Eq((4, 0, false), (index.Files.Count, index.Unreadable, index.Cut), "the files, once each");
        Eq("MainWindow.cs", Path.GetFileName(index.Find("mw", [])[0]), "the first letters of the words");
        Eq("main.txt", Path.GetFileName(index.Find("deep/main", [])[0]), "a folder in the question");
        Eq(0, index.Find("zzz", []).Count, "nothing");
        Eq("a10.cs", Path.GetFileName(index.Find("", [Path.Combine(root, "a10.cs"), @"C:\other\x.cs"])[0]), "no question: the last opened ones of this folder");
        var cut = FileIndex.Build(root, false, limit: 2);
        Eq((2, true), (cut.Files.Count, cut.Cut), "a limit, and it says so");
        Eq((4, false), (FileIndex.Build(root, false, limit: 4).Files.Count, FileIndex.Build(root, false, limit: 4).Cut), "just the limit");
        File.Delete(Path.Combine(root, "a10.cs"));
        Eq(0, FileIndex.Build(root, false).Find("", [Path.Combine(root, "a10.cs")]).Count(f => f.EndsWith("a10.cs")), "one that was deleted is not offered");
        Eq(@"C:\top\x.txt", new FileIndex(@"C:\", [@"C:\top\x.txt"], 0, false).Find("top/x", []).Single(), "a whole drive");
        Directory.Delete(Path.Combine(root, "src", "loop"));
    }

    /// <summary>T602 (spec 4): the colours of words can be read in light and dark: at least 4.5 to 1 on the card and behind a selection.</summary>
    private static void T602Contrast()
    {
        var bad = new List<string>();
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            Color Of(string token) => LeafColors.For(theme)[token];
            foreach (var (kind, brush) in EditorColours.For(theme))
                foreach (string back in new[] { "Card", "AccentSoft" })
                    if (LeafColors.Contrast(((ISolidColorBrush)brush).Color, Of(back)) is < 4.5 and var c) bad.Add($"{theme} {kind} on {back} {c:0.00}");
        }
        Eq("", string.Join("; ", bad), "contrast");
    }

    /// <summary>T603 (spec 3, 4): the bar; nothing is made until the page is opened; folder, tree, keys, tabs, status, the last folders.</summary>
    private static void T603Page()
    {
        string root = NewDir("s661-open"), stem = Path.Combine(NewDir("s661-data"), "stem"), second = NewDir("s661-second");
        S621Write(Path.Combine(root, "src", "a.cs"), "class A\r\n{\r\n    int x = 1;\r\n}\r\n");
        S621Write(Path.Combine(root, "src", "b.py"), "print(1)\n");
        S621Write(Path.Combine(root, "read.md"), "# 標題\n\n文字 [連結](https://example.com)\n");
        S621Write(Path.Combine(second, "z.txt"), "z");
        string next = root;
        var (window, vm, view) = S661Shell(stem, folder: () => Task.FromResult<string?>(next));
        try
        {
            Eq("home workspace workbench", string.Join(" ", vm.Bar.Take(3).Select(b => b.Key)), "after 工作區");
            True(vm.Workbench is null, "made when it is opened");
            var page = S661Page(vm, view);
            var w = vm.Workbench!;
            True(!Directory.Exists(stem), "opening the page alone makes no folder");
            True(S621Has(page, WN.Welcome) && !S621Has(page, TreePane.TreeName), "the first page");
            True(page.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == vm.T("workbench.about")), "it says what 檔案總管 and 工作台 are for");
            S621Click(page, WN.WelcomeFolder);
            S661Do(w, Task.CompletedTask);
            Eq((root, "src read.md"), (w.Root, S661Rows(w)), "the folder");
            True(File.Exists(Path.Combine(stem, "workbench.json")), "now it remembers the folder");
            True(!S621Has(page, WN.Welcome) && S621Has(page, TreePane.TreeName), "the tree");

            var tree = Named<ListBox>(page, TreePane.TreeName);
            tree.SelectedIndex = 0;
            S621Key(tree, Avalonia.Input.Key.Right);
            S661Do(w, Task.CompletedTask);
            Eq("src .a.cs .b.py read.md", S661Rows(w), "→ opens a folder");
            S621Key(tree, Avalonia.Input.Key.Right);
            Eq(1, tree.SelectedIndex, "→ again goes in");
            S621Key(tree, Avalonia.Input.Key.Enter);
            S661Do(w, Task.CompletedTask);
            Eq("*a.cs", S661Tabs(w), "Enter opens the file");
            True(page.Code.IsEffectivelyVisible && page.Code.Editor.IsReadOnly && page.Code.Editor.Text.StartsWith("class A", StringComparison.Ordinal), "its text, only to read");
            // S6.75 (user 2026-12-22): only what is shown, and the analysis says why there is no language server (L1 A)
            string Status() => string.Join("|", Named<Border>(page, WN.Status).GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text));
            Eq("第 1 行，第 1 欄|C#|UTF-8   CRLF|31 B|允許執行程式關著，使用內建分析", Status(), "the status line");
            page.Code.Editor.CaretOffset = 10;
            Pump(() => true);
            True(Status().StartsWith("第 2 行，第 2 欄", StringComparison.Ordinal), "the place follows: " + Status());
            S621Key(tree, Avalonia.Input.Key.Left);
            Eq(0, tree.SelectedIndex, "← goes to the folder");
            S621Key(tree, Avalonia.Input.Key.Left);
            Eq("src read.md", S661Rows(w), "and closes it");

            S661Do(w, w.OpenFile(Path.Combine(root, "read.md")));
            S661Do(w, w.OpenFile(Path.Combine(root, "src", "b.py")));
            S661Do(w, w.OpenFile(Path.Combine(root, "SRC", "A.cs")));
            Eq("*a.cs read.md b.py", S661Tabs(w), "one tab for a file");
            Eq(10, page.Code.Editor.CaretOffset, "where the cursor was");
            S621Key(page, Avalonia.Input.Key.Tab, KeyModifiers.Control);
            Eq("a.cs *read.md b.py", S661Tabs(w), "Ctrl+Tab");
            S621Click(page, WN.Preview);
            True(S621Has(page, WN.PreviewText) && !page.Code.IsEffectivelyVisible, "the preview");
            True(Named<Control>(page, WN.PreviewText).GetVisualDescendants().OfType<TextBlock>().Any(t => (t.Text ?? t.Inlines?.Text ?? "").Contains("標題", StringComparison.Ordinal)), "has the heading");
            S621Click(page, WN.Preview);
            True(page.Code.IsEffectivelyVisible, "and back");
            S621Key(page, Avalonia.Input.Key.W, KeyModifiers.Control);
            Eq("a.cs *b.py", S661Tabs(w), "Ctrl+W closes it, the next one is shown");

            // another folder: the files of the first are closed; both are remembered
            next = second;
            S661Do(w, w.OpenFolder(second));
            Eq(("z.txt", "", $"{second}|{root}"), (S661Rows(w), S661Tabs(w), string.Join("|", w.Settings.Recent)), "the second folder");
            for (int i = 0; i < 12; i++) w.Settings.Opened(Path.Combine(root, "r" + i));
            Eq(10, new WorkbenchSettings(stem).Recent.Count, "ten at most, also after the next start");
            w.Settings.ClearRecent();
            Eq(0, new WorkbenchSettings(stem).Recent.Count, "cleared");
            w.CloseFolder();
            Pump(() => true);
            True(S621Has(page, WN.Welcome) && w.Root is null, "closed");
            S661Do(w, w.OpenFolder(Path.Combine(root, "nothing")));
            True(w.Root is null && Named<TextBlock>(page, WN.Message).Text!.Contains("讀不到", StringComparison.Ordinal), "a folder that is not there is said");
            Eq("stem", string.Join(" ", Directory.GetFileSystemEntries(Path.GetDirectoryName(stem)!).Select(Path.GetFileName)), "nothing beside its folder");
            Eq("workbench.json", string.Join(" ", Directory.GetFileSystemEntries(stem).Select(Path.GetFileName)), "and only this in it");
        }
        finally { Close(window, vm); }
        var (window2, vm2, view2) = S661Shell(stem);
        try { True(S661Page(vm2, view2) is { } p && vm2.Workbench!.Root is null && S621Has(p, WN.Welcome), "no folder opens by itself"); }
        finally { Close(window2, vm2); }
    }

    /// <summary>T604 (spec 6): 10,000 files in one folder and 100,000 lines in a file; typing in the middle of them (the editor of S6.62).</summary>
    private static void T604Large()
    {
        string root = NewDir("s661-large");
        for (int i = 0; i < 10_000; i++) File.WriteAllText(Path.Combine(root, $"f{i:00000}.txt"), "");
        string code = Path.Combine(root, "a.cs");
        File.WriteAllText(code, "class A\n{\n" + string.Concat(Enumerable.Range(0, 99_996).Select(i => i % 10 == 0 ? "    void M" + i + "() {\n" : i % 10 == 9 ? "    }\n" : "        int value = " + i + ";   // 註\n")) + "}\n");
        True(new FileInfo(code).Length <= WorkbenchFile.FullLimit, "within 5 MB");
        var (window, vm, view) = S661Shell(null);
        try
        {
            var page = S661Page(vm, view);
            var w = vm.Workbench!;
            double before = _maxUiSlice;
            _maxUiSlice = 0;
            S661Do(w, w.OpenFolder(root));
            Eq(10_001, w.Rows.Count, "all files");
            var tree = Named<ListBox>(page, TreePane.TreeName);
            int made = tree.GetVisualDescendants().OfType<ListBoxItem>().Count();
            True(made is > 5 and < 200, made + " rows are made, not all");
            tree.ScrollIntoView(9_999);
            Pump(() => tree.ContainerFromIndex(9_999) is not null);
            S661Do(w, w.OpenFile(code));
            True(w.Active!.Document!.LineCount >= 99_999 && w.Active.Colours.Count > 100_000 && w.Active.Folds.Count > 9_000, $"{w.Active.Document.LineCount} lines, {w.Active.Colours.Count} colours, {w.Active.Folds.Count} foldings");
            page.Code.Editor.ScrollToLine(50_000);
            Pump(() => true);
            Measurements["s661_open_slice_s"] = Math.Round(_maxUiSlice, 3);
            True(_maxUiSlice < 1.5, $"the longest pause while opening: {_maxUiSlice:0.000} s");
            var editor = page.Code.Editor;
            editor.IsReadOnly = false;          // only here
            editor.CaretOffset = editor.Document.GetLineByNumber(50_000).Offset;
            var times = new List<double>();
            for (int i = 0; i < 60; i++)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                editor.TextArea.PerformTextInput("x");
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                times.Add(watch.Elapsed.TotalMilliseconds);
            }
            Eq(new string('x', 60), editor.Document.GetText(editor.CaretOffset - 60, 60), "it was typed");
            times.Sort();
            Measurements["s661_type_median_ms"] = Math.Round(times[30], 1);
            Measurements["s661_type_longest_ms"] = Math.Round(times[^1], 1);
            True(times[30] < 50, $"typing: {times[30]:0.0} ms in the middle");
            _maxUiSlice = Math.Max(Math.Max(before, _maxUiSlice), times[^1] / 1000);
            True(_maxUiSlice < 1.5, "no long pause");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T605 (spec 3): 尋找 in the file: count, next, previous, case, whole word, an expression that is wrong, what is folded, Esc.</summary>
    private static void T605Find()
    {
        string root = NewDir("s661-find"), path = Path.Combine(root, "a.cs");
        S621Write(path, "class Cat\n{\n    void cat()\n    {\n        category();\n    }\n}\n");
        var (window, vm, view) = S661Shell(null);
        try
        {
            var page = S661Page(vm, view);
            var w = vm.Workbench!;
            S661Do(w, w.OpenFolder(root));
            S661Do(w, w.OpenFile(path));
            var fold = page.Code.Folding!.AllFoldings.First(f => w.Active!.Document!.GetLineByOffset(f.StartOffset).LineNumber is 3 or 4);
            fold.IsFolded = true;
            S621Key(page.Code.Editor, Avalonia.Input.Key.F, KeyModifiers.Control);
            var box = Named<TextBox>(page, FindBar.BoxName);
            var count = Named<TextBlock>(page, FindBar.CountName);
            True(box.IsFocused && box.IsEffectivelyVisible, "Ctrl+F");
            void Type(string text)
            {
                box.Text = text;
                Pump(() => !page.Find.Searching);
                Pump(() => true);
            }
            Type("cat");
            Eq(("1 / 3", "Cat"), (count.Text, page.Code.Editor.SelectedText), "three, the first is shown");
            S621Key(box, Avalonia.Input.Key.Enter);
            S621Key(box, Avalonia.Input.Key.Enter);
            Eq(("3 / 3", false), (count.Text, fold.IsFolded), "what is folded is opened");
            S621Key(box, Avalonia.Input.Key.Enter);
            Eq("1 / 3", count.Text, "round");
            S621Key(box, Avalonia.Input.Key.Enter, KeyModifiers.Shift);
            Eq("3 / 3", count.Text, "back");
            Named<Avalonia.Controls.Primitives.ToggleButton>(page, FindBar.CaseName).IsChecked = true;
            Pump(() => !page.Find.Searching);
            Eq("2", count.Text, "the case counts");
            Named<Avalonia.Controls.Primitives.ToggleButton>(page, FindBar.WordName).IsChecked = true;
            Pump(() => !page.Find.Searching);
            Eq("1", count.Text, "whole words");
            Named<Avalonia.Controls.Primitives.ToggleButton>(page, FindBar.RegexName).IsChecked = true;
            Type("(");
            Eq(vm.T("workbench.find.bad"), count.Text, "an expression that is wrong is said");
            Type("(?=.)|$");
            Eq((vm.T("workbench.find.none"), 0), (count.Text, page.Find.Matches.Count), "a rule that only finds empty places");
            Type("zzz");
            Eq(vm.T("workbench.find.none"), count.Text, "nothing");
            S621Key(box, Avalonia.Input.Key.Escape);
            True(!S621Has(page, FindBar.BoxName) && page.Find.Matches.Count == 0, "Esc");
            string many = Path.Combine(root, "many.txt");
            S621Write(many, string.Concat(Enumerable.Repeat("aa\n", 30_000)));
            Named<Avalonia.Controls.Primitives.ToggleButton>(page, FindBar.RegexName).IsChecked = false;
            string little = Path.Combine(root, "little.txt");
            S621Write(little, "x");
            S661Do(w, w.OpenFile(little));
            S661Do(w, w.OpenFile(many));
            S621Key(page.Code.Editor, Avalonia.Input.Key.F, KeyModifiers.Control);
            Named<Avalonia.Controls.Primitives.ToggleButton>(page, FindBar.RegexName).IsChecked = false;
            Named<Avalonia.Controls.Primitives.ToggleButton>(page, FindBar.WordName).IsChecked = false;
            Type("a");
            Eq((FindBar.Most, true), (page.Find.Matches.Count, count.Text!.EndsWith('+')), "a limit, and it says so");
            page.Find.Step(-1);
            page.Find.Step(-1);
            w.Select(w.Tabs.First(t => t.FileName == "little.txt"));
            page.Find.Step(1);          // before the search in the other file has ended
            Pump(() => !page.Find.Searching);
            Eq((0, "x"), (page.Find.Matches.Count, page.Code.Editor.Text), "places of one file are not used in another");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T606 (spec 3): Ctrl+P on every page; without a folder it says so; arrows, Enter, Esc.</summary>
    private static void T606QuickOpen()
    {
        string root = NewDir("s661-quick");
        S621Write(Path.Combine(root, "src", "MainWindow.cs"), "a");
        S621Write(Path.Combine(root, "src", "main.py"), "b");
        S621Write(Path.Combine(root, "bin", "main.dll"));
        var (window, vm, view) = S661Shell(null);
        try
        {
            S621Key(view.CurrentPage!, Avalonia.Input.Key.P, KeyModifiers.Control);
            var page = (WorkbenchPage)view.CurrentPage!;
            var w = vm.Workbench!;
            Eq((vm.T("workbench.quick.nofolder"), false), (Named<TextBlock>(page, WN.Message).Text, S621Has(page, QuickOpenPanel.BoxName)), "no folder");
            S661Do(w, w.OpenFolder(root));
            foreach (var n in vm.Nav)
            {
                vm.Navigate(n.Key);
                Pump(() => true);
                S621Key(view.CurrentPage!, Avalonia.Input.Key.P, KeyModifiers.Control);
                page = (WorkbenchPage)view.CurrentPage!;
                True(S621Has(page, QuickOpenPanel.BoxName) && Named<TextBox>(page, QuickOpenPanel.BoxName).IsFocused, "Ctrl+P on " + n.Key);
                S621Key(Named<TextBox>(page, QuickOpenPanel.BoxName), Avalonia.Input.Key.Escape);
                True(!S621Has(page, QuickOpenPanel.BoxName), "Esc");
            }
            page.OpenQuick();
            Pump(() => !page.Quick.Busy);
            var list = Named<ListBox>(page, QuickOpenPanel.ListName);
            var box = Named<TextBox>(page, QuickOpenPanel.BoxName);
            Pump(() => list.ItemCount == 2);          // not the one in bin
            box.Text = "main";
            Pump(() => list.ItemCount == 2 && list.SelectedIndex == 0);
            S621Key(box, Avalonia.Input.Key.Down);
            string chosen = (string)list.SelectedItem!;
            S621Key(box, Avalonia.Input.Key.Enter);
            S661Do(w, Task.CompletedTask);
            Eq((chosen, false), (w.Active!.FullPath, S621Has(page, QuickOpenPanel.BoxName)), "the second one opens");
            page.OpenQuick();
            box.Text = "main.py";
            S621Key(box, Avalonia.Input.Key.Enter);          // faster than the answer
            Pump(() => w.Active!.FileName == "main.py" && w.Working == 0);
            True(page.Code.Editor.TextArea.IsKeyboardFocusWithin, "the cursor is in the file");
            page.OpenQuick();
            page.Code.FocusText();
            S621Key(page.Code.Editor.TextArea, Avalonia.Input.Key.Escape);
            True(!S621Has(page, QuickOpenPanel.BoxName), "Esc from outside of it");
            page.OpenQuick();
            box.Text = "nothing like it";
            Pump(() => list.ItemCount == 0 && Named<TextBlock>(page, QuickOpenPanel.NoteName).Text == vm.T("workbench.quick.none"));
        }
        finally { Close(window, vm); }
    }

    /// <summary>T607 (spec 4): what other programs do is shown: a changed file, a new one, one that was deleted and came back.</summary>
    private static void T607Outside()
    {
        string root = NewDir("s661-watch"), path = Path.Combine(root, "a.txt");
        S621Write(path, "one");
        var (window, vm, view) = S661Shell(null);
        try
        {
            var page = S661Page(vm, view);
            var w = vm.Workbench!;
            S661Do(w, w.OpenFolder(root));
            S661Do(w, w.OpenFile(path));
            Thread.Sleep(300);          // the watcher starts beside the interface
            File.WriteAllText(path, "two, longer");
            Pump(() => page.Code.Editor.Text == "two, longer", 20);
            // the same size and time: only Windows' notice tells
            var time = File.GetLastWriteTimeUtc(path);
            File.WriteAllText(path, "TWO, LONGER");
            File.SetLastWriteTimeUtc(path, time);
            Pump(() => page.Code.Editor.Text == "TWO, LONGER", 20);
            using (var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                held.SetLength(3);
                held.Flush();
                File.WriteAllText(Path.Combine(root, "x.tmp"), "");
                Pump(() => w.Active!.Old || w.Working > 0, 20);
                S661Do(w, w.CheckFiles());
                True(w.Active!.Old && Named<TextBlock>(page, WN.Notice).Text!.Contains(vm.T("workbench.old"), StringComparison.Ordinal), "changed but locked: it says so");
            }
            S661Do(w, w.CheckFiles());
            Eq(("TWO", false), (page.Code.Editor.Text, w.Active!.Old), "read when it is free again");
            File.Delete(Path.Combine(root, "x.tmp"));
            File.WriteAllText(path, "two, longer");
            Pump(() => page.Code.Editor.Text == "two, longer", 20);
            S621Write(Path.Combine(root, "new.txt"));
            Pump(() => S661Rows(w) == "a.txt new.txt", 20);
            File.Delete(path);
            Pump(() => w.Active!.Gone && S661Rows(w) == "new.txt", 20);
            Eq(("two, longer", true), (page.Code.Editor.Text, Named<TextBlock>(page, WN.Notice).Text!.Contains(vm.T("workbench.gone"), StringComparison.Ordinal)), "what was read stays, and it says so");
            File.WriteAllText(path, "back");
            Pump(() => !w.Active!.Gone && page.Code.Editor.Text == "back", 20);
            // without a notice (another drive): when the window becomes active
            string far = Path.Combine(NewDir("s661-far"), "b.txt");
            S621Write(far, "1");
            S661Do(w, w.OpenFile(far));
            File.WriteAllText(far, "22");
            S661Do(w, w.CheckUnwatched());
            Eq("22", page.Code.Editor.Text, "looked at again");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T608 (G2, G5 A): what cannot be shown says why and opens in Windows, but a program is never started; one file without its
    /// folder; Big5 and 5 MB notes.</summary>
    private static void T608OtherFiles()
    {
        string root = NewDir("s661-other"), far = Path.Combine(NewDir("s661-alone"), "alone.txt");
        foreach (string f in new[] { "a.png", "b.exe" }) S621Write(Path.Combine(root, f));
        S621Write(far, "x");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        File.WriteAllText(Path.Combine(root, "big5.txt"), "繁體中文", Encoding.GetEncoding(950));
        var outside = new List<string>();
        var (window, vm, view) = S661Shell(null, outside, file: () => Task.FromResult<string?>(far));
        try
        {
            var page = S661Page(vm, view);
            var w = vm.Workbench!;
            S661Do(w, w.OpenFile(far));
            True(S621Has(page, WN.FolderOfFile) && Named<TextBlock>(page, WN.Notice).Text == vm.T("workbench.alone"), "a file alone");
            S621Click(page, WN.FolderOfFile);
            S661Do(w, Task.CompletedTask);
            Eq((Path.GetDirectoryName(far), "*alone.txt", false), (w.Root, S661Tabs(w), S621Has(page, WN.FolderOfFile)), "its folder; the tab stays");
            S661Do(w, w.OpenFolder(root));
            S661Do(w, w.OpenFile(Path.Combine(root, "a.png")));
            // S6.80 (user 2026-12-23): a picture is shown by its viewer now, 用系統程式開啟 above it (was: "a picture is not shown yet", WN.Other)
            True(S621Has(page, FileViewerView.ViewName) && !S621Has(page, WN.Other) && !S621Has(page, WN.Status) && !page.Code.IsEffectivelyVisible, "a picture is shown by its viewer");
            S621Click(page, WN.OpenOutside);
            S661Do(w, w.OpenFile(Path.Combine(root, "b.exe")));
            Eq(vm.T("workbench.outside.folder"), Named<LeafButton>(page, WN.OpenOutside).Text, "a program: only its folder");
            S621Click(page, WN.OpenOutside);
            Eq($"{Path.Combine(root, "a.png")}|{root}", string.Join("|", outside), "what Windows was asked to open");
            foreach (string kind in new[] { ".py", ".pyw", ".application", ".lnk", ".html", ".docm", ".ps1", ".unknown", "" })
            {
                string one = Path.Combine(root, "long" + kind);
                File.WriteAllText(one, new string('a', WorkbenchFile.LineLimit + 1));
                S661Do(w, w.OpenFile(one));
                S621Click(page, WN.OpenOutside);
                Eq(root, outside[^1], kind + ": might be run, so only its folder");
            }
            S661Do(w, w.OpenFile(Path.Combine(root, "big5.txt")));
            True(page.Code.Editor.Text == "繁體中文" && Named<Border>(page, WN.Status).GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Big5"), "Big5");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T609: another language makes the page again, the files stay where they were (also foldings); from right to left the text stays
    /// left to right; a screen reader gets the line.</summary>
    private static void T609LanguageAndReader()
    {
        string root = NewDir("s661-lang"), path = Path.Combine(root, "a.cs");
        S621Write(path, "class A\n{\n" + string.Concat(Enumerable.Range(0, 300).Select(i => $"    void M{i}()\n    {{\n    }}\n")) + "}\n");
        var (window, vm, view) = S661Shell(null);
        try
        {
            var page = S661Page(vm, view);
            var w = vm.Workbench!;
            S661Do(w, w.OpenFolder(root));
            S661Do(w, w.OpenFile(path));
            page.Code.Editor.ScrollToLine(400);
            Pump(() => true);
            page.Code.Editor.CaretOffset = w.Active!.Document!.GetLineByNumber(400).Offset;
            page.Code.Folding!.AllFoldings.Last().IsFolded = true;
            Pump(() => true);
            var (caret, y, folded) = (page.Code.Editor.CaretOffset, page.Code.Editor.VerticalOffset, page.Code.Folding.AllFoldings.Count(f => f.IsFolded));
            True(y > 1000, "scrolled");
            foreach (string language in new[] { "en", "ar", "zh-TW" })
            {
                vm.SetLanguage(language);
                Pump(() => true);
                page = (WorkbenchPage)view.CurrentPage!;
                for (int i = 0; i < 20; i++) Pump(() => true);
                True(Math.Abs(page.Code.Editor.VerticalOffset - y) < 2, $"{language}: at {page.Code.Editor.VerticalOffset}, was {y}, kept {w.Active.ScrollY}");
                Eq((caret, folded, "*a.cs"), (page.Code.Editor.CaretOffset, page.Code.Folding!.AllFoldings.Count(f => f.IsFolded), S661Tabs(w)), language + ": as it was");
                Eq(FlowDirection.LeftToRight, page.Code.Editor.TextArea.TextView.FlowDirection, language + ": code runs left to right");
            }
            var peer = ControlAutomationPeer.CreatePeerForElement(page.Code.Editor.TextArea);
            Eq(("a.cs", AutomationControlType.Document, w.Active.Document.GetText(w.Active.Document.GetLineByNumber(400))), (peer.GetName(), peer.GetAutomationControlType(), peer.GetProvider<IValueProvider>()?.Value), "the line is read");
            var nameless = page.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Name is { Length: > 0 } && b.Focusable && b.TemplatedParent is null
                && string.IsNullOrWhiteSpace(AutomationProperties.GetName(b)) && b.Content is not string).Select(b => b.Name);
            Eq("", string.Join(" ", nameless), "every button has a name");
            string? told = null;
            peer.PropertyChanged += (_, e) => told = e.NewValue as string;
            page.Code.Editor.CaretOffset = w.Active.Document.GetLineByNumber(3).Offset;
            Eq("    void M0()", told, "another line is told");
            var first = page.Code.Folding!.AllFoldings.Where(f => w.Active.Document.GetLineByOffset(f.StartOffset).LineNumber is 3 or 4).MaxBy(f => f.StartOffset)!;
            page.Code.Editor.CaretOffset = w.Active.Document.GetLineByNumber(4).Offset;
            S621Key(page.Code.Editor.TextArea, Avalonia.Input.Key.OemOpenBrackets, KeyModifiers.Control | KeyModifiers.Shift);
            True(first.IsFolded, "Ctrl+Shift+[ closes the part");
            S621Key(page.Code.Editor.TextArea, Avalonia.Input.Key.OemCloseBrackets, KeyModifiers.Control | KeyModifiers.Shift);
            True(!first.IsFolded, "Ctrl+Shift+] opens it");
        }
        finally { Close(window, vm); }
    }
}
