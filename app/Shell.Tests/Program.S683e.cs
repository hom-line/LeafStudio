using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Explorer;
using EP = DuplexScanPDF.Shell.UI.Explorer.ExplorerPage.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.83e (spec _handoff/S6_83e_EXPLORER_MODERN_SPEC_zh_TW.md, Q1-Q9 A): the 檔案總管's double click, 新增 and right-click menus.</summary>
internal static partial class Program
{
    private static (ExplorerViewModel Vm, List<string> Bench, List<string> System, List<string> Folders) S683eVm(S621World w, bool bench = true, TimeProvider? clock = null,
        IShellNewRegistry? shellNew = null)
    {
        List<string> inBench = [], inSystem = [], folders = [];
        var vm = new ExplorerViewModel(k => ShellText.Get(ShellText.Zh, k), new ExplorerServices
        {
            DataFolder = w.Data, Places = w.Places, RecycleBin = w.Bin, OpenInSystem = inSystem.Add,
            OpenInEditor = bench ? inBench.Add : null, OpenFolderInEditor = bench ? folders.Add : null,
            EditorViews = p => Path.GetExtension(p) is ".pdf" or ".png" or ".mp4",
            Clock = clock ?? TimeProvider.System, ShellNew = shellNew,
        });
        return (vm, inBench, inSystem, folders);
    }

    /// <summary>S6.83e (Q1 A, the user's OK 2026-12-24): T314, T330 and T441 opened a .txt or a PDF with Windows; it now opens in the
    /// 工作台. Waits for its tab, checks Windows got nothing, and goes back to <paramref name="back"/>.</summary>
    private static void S683eInBench(ShellViewModel vm, string path, List<string> windows, string back)
    {
        Pump(() => vm.CurrentKey == ShellViewModel.WorkbenchKey && vm.Workbench?.Active?.FullPath is { } p
            && string.Equals(p, path, StringComparison.OrdinalIgnoreCase), 20);
        Eq(0, windows.Count, "Windows opens nothing");
        vm.Navigate(back);
        Pump(() => vm.CurrentKey == back);
    }

    private static void S683eWait(ExplorerViewModel vm, Task task) => Pump(() => task.IsCompleted && !vm.Loading, 20);

    private static ExplorerItem S683eItem(ExplorerViewModel vm, string name) =>
        vm.Items.FirstOrDefault(i => i.Name == name) ?? throw new InvalidOperationException("no " + name + " in " + string.Join(",", vm.Items.Select(i => i.Name)));

    /// <summary>T769 (Q1 A): a double click shows text, code, a Notebook and what the 工作台's viewers show in the 工作台; anything
    /// else opens in Windows; a program is still asked about; 用 Windows 預設程式開啟 is there only for a file the 工作台 takes.</summary>
    private static void T769DoubleClick()
    {
        var w = S621Make("s683e-open");
        foreach (var f in new[] { "a.md", "b.py", "c.ipynb", "d.pdf", "e.png", "f.mp4", "g.zip", "h.docx", "i.bat", "j.json", "k.tif" })
            File.WriteAllText(Path.Combine(w.Free, f), "x");
        Eq(true, ExplorerKinds.OpensInEditor(@"C:\x\README", null) == false, "no extension: Windows");
        Eq(false, ExplorerKinds.OpensInEditor(@"C:\x\a.js", null), "a script is a program (E9 A)");
        Eq(true, ExplorerKinds.OpensInEditor(@"C:\x\A.MD", null), "the case of the extension does not matter");
        var (vm, bench, system, _) = S683eVm(w);
        try
        {
            S621Go(vm, w.Free);
            foreach (var f in new[] { "a.md", "b.py", "c.ipynb", "d.pdf", "e.png", "f.mp4", "g.zip", "h.docx", "i.bat", "j.json", "k.tif" })
                S683eWait(vm, vm.Open(S683eItem(vm, f)));
            Eq("a.md,b.py,c.ipynb,d.pdf,e.png,f.mp4,j.json", string.Join(",", bench.Select(Path.GetFileName)), "in the 工作台");
            Eq("g.zip,h.docx,k.tif", string.Join(",", system.Select(Path.GetFileName)), "in Windows");
            Eq("i.bat", vm.AskingRun?.Name, "a program is asked about first");
            vm.ConfirmRun(false);
            True(vm.Quick.Recent.Any(r => r.Path.EndsWith("a.md", StringComparison.OrdinalIgnoreCase)), "noted in 最近");

            vm.Select([S683eItem(vm, "a.md")]);
            True(vm.CanOpenInWindows, "a.md: 用 Windows 預設程式開啟 is there");
            vm.OpenInWindows();
            Eq("a.md", Path.GetFileName(system[^1]), "and opens it in Windows");
            vm.Select([S683eItem(vm, "g.zip")]);
            False(vm.CanOpenInWindows, "g.zip: a double click already does");
        }
        finally { vm.Dispose(); }

        var (alone, bench2, system2, _) = S683eVm(w, bench: false);
        try
        {
            S621Go(alone, w.Free);
            S683eWait(alone, alone.Open(S683eItem(alone, "a.md")));
            Eq(0, bench2.Count, "without a 工作台 nothing goes there");
            Eq("a.md", Path.GetFileName(system2.Single()), "it opens in Windows");
            alone.Select([S683eItem(alone, "a.md")]);
            False(alone.CanOpenInWindows, "and there is no second item for it");
        }
        finally { alone.Dispose(); }
    }

    /// <summary>T770 (Q2-Q4 A): 新增 makes each kind with a name not taken, then it is renamed; Enter opens it in the 工作台; Esc keeps
    /// the name and opens nothing; the Notebook is a real one; nothing is made where changes are not allowed.</summary>
    private static void T770NewFile()
    {
        var w = S621Make("s683e-new");
        var (vm, bench, _, _) = S683eVm(w);
        try
        {
            S621Go(vm, w.Free);
            vm.AskGrant();
            vm.ConfirmGrant(true);
            True(vm.CanChange, "changes allowed in the test's folder");
            File.WriteAllText(Path.Combine(w.Free, "新文字文件.txt"), "mine");
            S683eWait(vm, vm.NewFile("text"));
            Eq("新文字文件 (2).txt", vm.Renaming?.Name, "a name not taken, and it is being renamed");
            Eq("mine", File.ReadAllText(Path.Combine(w.Free, "新文字文件.txt")), "the one there is untouched");
            Eq(0L, new FileInfo(Path.Combine(w.Free, "新文字文件 (2).txt")).Length, "empty");
            Eq(0, bench.Count, "not open yet");
            S683eWait(vm, vm.Rename("講義.txt"));
            True(File.Exists(Path.Combine(w.Free, "講義.txt")), "renamed");
            Eq("講義.txt", Path.GetFileName(bench.Single()), "Enter opens it in the 工作台");

            S683eWait(vm, vm.NewFile("md"));
            Eq("新筆記.md", vm.Renaming?.Name, "a Markdown note");
            S683eWait(vm, vm.Rename("新筆記.md"));
            Eq("新筆記.md", Path.GetFileName(bench[^1]), "Enter on the name as it is opens it too");

            S683eWait(vm, vm.NewFile("py"));
            Eq("新程式.py", vm.Renaming?.Name, "a Python file");
            vm.CancelRename();
            Eq(2, bench.Count, "Esc: not opened");
            True(File.Exists(Path.Combine(w.Free, "新程式.py")), "and it stays, with its name");
            vm.Select([S683eItem(vm, "新程式.py")]);
            vm.StartRename();
            S683eWait(vm, vm.Rename("工具.py"));
            Eq(2, bench.Count, "F2 later does not open it");

            S683eWait(vm, vm.NewFile("ipynb"));
            string nb = Path.Combine(w.Free, "新 Notebook.ipynb");
            var doc = new LeafStem.Engine.Notebook.NotebookDocumentService().Parse(File.ReadAllText(nb));
            Eq(1, doc.Cells.Count, "a Notebook with one cell");
            True(System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(nb))!["nbformat"]!.GetValue<int>() == 4, "nbformat 4");
            vm.CancelRename();

            S683eWait(vm, vm.NewFile("exe"));
            False(File.Exists(Path.Combine(w.Free, "新文字文件.exe")), "only the kinds of 新增");
        }
        finally { vm.Dispose(); }

        var (ro, _, _, _) = S683eVm(w);
        try
        {
            S621Go(ro, w.Places.Documents);
            False(ro.CanChange, "Documents: not allowed yet");
            S683eWait(ro, ro.NewFile("text"));
            Eq(0, Directory.GetFiles(w.Places.Documents).Length, "nothing made");
            True(ro.Message.Length > 0, "and it says why");
        }
        finally { ro.Dispose(); }
    }

    private static string S683eShape(ContextMenu menu) => string.Join(" ", menu.Items.OfType<Control>().Select(c => c switch
    {
        Separator => "|",
        StackPanel bar => "[" + string.Join(" ", bar.Children.OfType<Control>().Select(b => b.Name!.Replace(EP.MenuItem(""), ""))) + "]",
        MenuItem m => m.Name!.Replace(EP.MenuItem(""), "") + (m.InputGesture is { } g ? "(" + g + ")" : "")
            + (m.Items.Count > 0 ? "{" + string.Join(" ", m.Items.OfType<MenuItem>().Select(i => i.Name!.Replace(EP.MenuItem(""), "") + (i.IsChecked ? "*" : ""))) + "}" : ""),
        _ => "?",
    }));

    /// <summary>T771 (Q6 A): the right-click menu on an item: the row of buttons, then the groups with their keys; only what works
    /// now; a folder has 新增 ▸, which makes it inside that folder.</summary>
    private static void T771ItemMenu()
    {
        var w = S621Make("s683e-menu");
        File.WriteAllText(Path.Combine(w.Free, "a.md"), "x");
        File.WriteAllText(Path.Combine(w.Free, "b.pdf"), "x");
        Directory.CreateDirectory(Path.Combine(w.Free, "章"));
        var (vm, bench, system, _) = S683eVm(w);
        var page = new ExplorerPage(vm);
        var window = new Window { Width = 1280, Height = 820, Content = page };
        window.Show();
        try
        {
            S621Go(vm, w.Free);
            var menu = page.RightClick(S683eItem(vm, "a.md"))!;
            Eq("[copy] | open(Return) open_system | copy_path{copy_full copy_name copy_quoted copy_folder} properties", S683eShape(menu), "not allowed to change: no 剪下, 改名, 刪除");          // S6.83h (H8 A, the user's OK 2026-12-25): 複製路徑 ▸ four ways
            vm.AskGrant();
            vm.ConfirmGrant(true);
            menu = page.RightClick(S683eItem(vm, "a.md"))!;
            Eq("[cut copy rename delete] | open(Return) open_system | copy_path{copy_full copy_name copy_quoted copy_folder} properties | forever(Shift+Delete)", S683eShape(menu), "a.md");          // S6.83h (H8 A, the user's OK 2026-12-25): 複製路徑 ▸ four ways
            menu = page.RightClick(S683eItem(vm, "b.pdf"))!;
            True(S683eShape(menu).Contains("open_with{with_collection with_repair with_edit with_translate with_report}", StringComparison.Ordinal) == false
                && S683eShape(menu).Contains("open(Return) open_system", StringComparison.Ordinal), "b.pdf: " + S683eShape(menu));
            menu = page.RightClick(S683eItem(vm, "章"))!;
            Eq("[cut copy rename delete] | open(Return) | new{new_folder new_text new_md new_py new_ipynb} | pin | copy_path{copy_full copy_name copy_quoted copy_folder} properties | forever(Shift+Delete)", S683eShape(menu), "a folder");          // S6.83h (H8 A, the user's OK 2026-12-25): 複製路徑 ▸ four ways
            vm.Select([S683eItem(vm, "a.md"), S683eItem(vm, "b.pdf")]);
            menu = page.RightClick(S683eItem(vm, "a.md"))!;
            Eq("[cut copy delete] | copy_path{copy_full copy_name copy_quoted copy_folder} | forever(Shift+Delete)", S683eShape(menu), "two items: no 改名, 開啟 or 內容");          // S6.83h (H8 A, the user's OK 2026-12-25): 複製路徑 ▸ four ways

            // the row's buttons act and close the menu; 新增 ▸ on 章 makes it in 章
            menu = page.RightClick(S683eItem(vm, "章"))!;
            var newMd = menu.Items.OfType<MenuItem>().Single(m => m.Name == EP.MenuItem("new")).Items.OfType<MenuItem>().Single(m => m.Name == EP.MenuItem("new_md"));
            newMd.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(() => vm.Renaming is not null && !vm.Loading, 20);
            Eq(Path.Combine(w.Free, "章", "新筆記.md"), vm.Renaming!.FullPath, "made in 章, which is open now");
            vm.CancelRename();
            menu = page.RightClick(S683eItem(vm, "新筆記.md"))!;
            var copy = menu.Items.OfType<StackPanel>().Single().Children.OfType<Button>().Single(b => b.Name == EP.MenuItem("copy"));
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => true);
            True(vm.CanPaste, "複製 in the row copied it");
            Eq(0, bench.Count + system.Count, "nothing opened");
        }
        finally
        {
            window.Close();
            vm.Dispose();
            Pump(() => true);
        }
    }

    /// <summary>T772 (Q8 A): the right-click menu on the empty part: 新增 ▸, 貼上, 檢視 ▸ and 排序 ▸ with the current choice marked,
    /// 重新整理, 在工作台打開這個資料夾, 釘選 and 內容; the selection is let go; each acts.</summary>
    private static void T772EmptyMenu()
    {
        var w = S621Make("s683e-empty");
        File.WriteAllText(Path.Combine(w.Free, "a.txt"), "x");
        var (vm, _, _, folders) = S683eVm(w);
        var page = new ExplorerPage(vm);
        var window = new Window { Width = 1280, Height = 820, Content = page };
        window.Show();
        try
        {
            S621Go(vm, w.Free);
            var menu = page.RightClick(null)!;
            // S6.83f (F1, F4, F7 A, the user's OK 2026-12-25): Windows' order, four views, 排序方式 as Windows lists it
            Eq("view{view_icons view_medium view_small view_details*} sort{sort_name* sort_size sort_type sort_date} refresh(F5) | open_workbench pin_here | properties", S683eShape(menu),
                "not allowed to change: no 新增 or 貼上");
            vm.AskGrant();
            vm.ConfirmGrant(true);
            vm.Select([S683eItem(vm, "a.txt")]);
            vm.Copy();
            menu = page.RightClick(null)!;
            Eq(0, vm.Selected.Count, "the selection is let go");
            Eq("view{view_icons view_medium view_small view_details*} sort{sort_name* sort_size sort_type sort_date} refresh(F5) | paste(Ctrl+V) | new{new_folder new_text new_md new_py new_ipynb} | open_workbench pin_here | properties",
                S683eShape(menu), "allowed, something copied");
            MenuItem Find(string key) => menu.Items.OfType<MenuItem>().SelectMany(m => new[] { m }.Concat(m.Items.OfType<MenuItem>())).Single(m => m.Name == EP.MenuItem(key));
            Find("view_icons").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Eq("icons", vm.ViewMode, "檢視 ▸ 大圖示");
            Find("sort_size").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Eq("size", vm.SortBy, "排序 ▸ 大小");
            menu = page.RightClick(null)!;
            True(S683eShape(menu).Contains("view_icons*", StringComparison.Ordinal) && S683eShape(menu).Contains("sort_size*", StringComparison.Ordinal), "marked: " + S683eShape(menu));
            Find("open_workbench").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Eq(w.Free, folders.Single(), "在工作台打開這個資料夾");
            Find("pin_here").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            True(vm.Quick.IsPinned(w.Free), "釘選");
            Find("properties").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(() => vm.PropertiesText?.Contains("work", StringComparison.Ordinal) == true, 10);
            Find("paste").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(() => !vm.Loading && vm.AskingConflict is not null || File.Exists(Path.Combine(w.Free, "a - 複製.txt")) || Directory.GetFiles(w.Free).Length > 1, 20);
            True(vm.AskingConflict is not null || Directory.GetFiles(w.Free).Length > 1, "貼上 acts");
            Pump(() => true);
            menu = page.RightClick(null)!;
            False(S683eShape(menu).Contains("pin_here", StringComparison.Ordinal), "pinned: no 釘選 again");
        }
        finally
        {
            window.Close();
            vm.Dispose();
            Pump(() => true);
        }
    }

    private static void S683eAllow(ExplorerViewModel vm)
    {
        vm.AskGrant();
        vm.ConfirmGrant(true);
        True(vm.CanChange, "changes allowed in the test's folder");
    }

    /// <summary>T773 (R2-R4 A): 永久刪除 asks twice; a file and a folder with all in it are gone and the 資源回收筒 got nothing;
    /// 取消 at either step deletes nothing; step 2 shows the names and what is in the folders; its button waits for the count.</summary>
    private static void T773DeleteForever()
    {
        var w = S621Make("s683e-forever");
        File.WriteAllText(Path.Combine(w.Free, "a.txt"), "aaaa");
        Directory.CreateDirectory(Path.Combine(w.Free, "夾", "內"));
        File.WriteAllText(Path.Combine(w.Free, "夾", "b.txt"), "bb");
        File.WriteAllText(Path.Combine(w.Free, "夾", "內", "c.txt"), "c");
        var (vm, _, _, _) = S683eVm(w);
        try
        {
            S621Go(vm, w.Free);
            S683eAllow(vm);
            vm.Select([S683eItem(vm, "a.txt")]);
            vm.AskForever();
            Eq(1, vm.AskingForever?.Step, "step 1");
            Pump(() => vm.ConfirmForever(false).IsCompleted);
            True(vm.AskingForever is null && File.Exists(Path.Combine(w.Free, "a.txt")), "取消 in step 1: nothing");
            vm.AskForever();
            Pump(() => vm.ConfirmForever(true).IsCompleted);
            Eq(2, vm.AskingForever?.Step, "step 2");
            Eq((4L, 1), (vm.AskingForever!.Size!.Value.Bytes, vm.AskingForever.Size.Value.Files), "a file: its size at once");
            Pump(() => vm.ConfirmForever(false).IsCompleted);
            True(vm.AskingForever is null && File.Exists(Path.Combine(w.Free, "a.txt")), "取消 in step 2: nothing");

            vm.Select([S683eItem(vm, "a.txt"), S683eItem(vm, "夾")]);
            vm.AskForever();
            var step2 = vm.ConfirmForever(true);
            Pump(() => step2.IsCompleted && vm.AskingForever?.Size is not null, 10);
            Eq((7L, 3, 2), vm.AskingForever!.Size!.Value, "a.txt and 夾: 3 files, 7 bytes, 2 folders");
            S683eWait(vm, vm.ConfirmForever(true));
            False(File.Exists(Path.Combine(w.Free, "a.txt")) || Directory.Exists(Path.Combine(w.Free, "夾")), "both gone, 夾 with all in it");
            Eq(0, w.Bin.Recycled.Count, "the 資源回收筒 got nothing");
            Eq(string.Format(vm.T("explorer.done.deleted_forever"), 2), vm.Message, "it says so");
            var log = File.ReadAllLines(Path.Combine(w.Data, Directory.GetFiles(w.Data, "*.jsonl", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(w.Data, f)).First()));
            True(log.Count(l => l.Contains("\"delete_forever\"", StringComparison.Ordinal)) == 2, "recorded twice");
            Eq(0, vm.Items.Count, "the list is empty");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T774 (R3 A): Enter goes through step 1 at once; in step 2 it does nothing in the first second, then deletes; Esc lets
    /// go; the page's keys: Shift+Delete asks, Enter is taken by the question, Delete alone still goes to the 資源回收筒.</summary>
    private static void T774EnterWait()
    {
        var w = S621Make("s683e-enter");
        File.WriteAllText(Path.Combine(w.Free, "a.txt"), "a");
        File.WriteAllText(Path.Combine(w.Free, "b.txt"), "b");
        var clock = new S682Clock();
        var (vm, bench, system, _) = S683eVm(w, clock: clock);
        var page = new ExplorerPage(vm);
        var window = new Window { Width = 1280, Height = 820, Content = page };
        window.Show();
        try
        {
            S621Go(vm, w.Free);
            S683eAllow(vm);
            vm.Select([S683eItem(vm, "a.txt")]);
            S621Key(page, Avalonia.Input.Key.Delete, Avalonia.Input.KeyModifiers.Shift);
            Eq(1, vm.AskingForever?.Step, "Shift+Delete asks");
            True(S621Has(page, EP.Action("forever_yes")), "step 1 is shown");
            S621Key(page, Avalonia.Input.Key.Enter);
            Pump(() => vm.AskingForever?.Step == 2);
            True(S621Has(page, EP.Action("forever_final")) && page.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("a.txt", StringComparison.Ordinal) == true
                && t.Text.Contains(vm.T("explorer.ask.forever.final"), StringComparison.Ordinal)), "step 2 names it");
            False(Named<Button>(page, EP.Action("forever_final")).Focusable, "its button takes no focus");
            S621Key(page, Avalonia.Input.Key.Enter);
            Pump(() => true);
            True(File.Exists(Path.Combine(w.Free, "a.txt")) && vm.AskingForever?.Step == 2, "Enter at once in step 2: nothing");
            clock.Now += TimeSpan.FromMilliseconds(999);
            S621Key(page, Avalonia.Input.Key.Enter);
            True(File.Exists(Path.Combine(w.Free, "a.txt")), "still nothing at 0.999 s");
            Eq(0, bench.Count + system.Count, "and Enter did not open the file");
            clock.Now += TimeSpan.FromMilliseconds(2);
            S621Key(page, Avalonia.Input.Key.Enter);
            Pump(() => !File.Exists(Path.Combine(w.Free, "a.txt")) && !vm.Loading, 10);
            Eq(0, w.Bin.Recycled.Count, "deleted for good");

            vm.Select([S683eItem(vm, "b.txt")]);
            S621Key(page, Avalonia.Input.Key.Delete, Avalonia.Input.KeyModifiers.Shift);
            S621Key(page, Avalonia.Input.Key.Escape);
            True(vm.AskingForever is null && File.Exists(Path.Combine(w.Free, "b.txt")), "Esc lets go");
            S621Key(page, Avalonia.Input.Key.Delete);
            True(vm.AskingForever is null && vm.AskingDelete is not null, "Delete alone: the 資源回收筒's question");
            vm.Escape();
        }
        finally
        {
            window.Close();
            vm.Dispose();
            Pump(() => true);
        }
    }

    /// <summary>T775 (R1 A, the rules kept): 永久刪除 is in the right-click menu (last, with Shift+Delete) and the rail only where
    /// changes are allowed; a link is refused and its target stays; a folder that cannot be changed is refused before asking.</summary>
    private static void T775ForeverWhere()
    {
        var w = S621Make("s683e-where");
        File.WriteAllText(Path.Combine(w.Free, "a.txt"), "a");
        string target = NewDir("s683e-target");
        File.WriteAllText(Path.Combine(target, "keep.txt"), "keep");
        Junction258(target, Path.Combine(w.Free, "link"));
        var (vm, _, _, _) = S683eVm(w);
        var page = new ExplorerPage(vm);
        var window = new Window { Width = 1280, Height = 820, Content = page };
        window.Show();
        try
        {
            S621Go(vm, w.Free);
            var menu = page.RightClick(S683eItem(vm, "a.txt"))!;
            False(S683eShape(menu).Contains("forever", StringComparison.Ordinal), "not allowed to change: no 永久刪除");
            // S6.83f (Q7 A, the user's OK 2026-12-25): the command bar's ⋯ has it, greyed out where it does not work (it was: the rail)
            False(S683fMore(page, "forever").IsEnabled, "greyed out in the command bar's ⋯");
            vm.AskForever();
            True(vm.AskingForever is null && vm.Message.Length > 0, "Shift+Delete there says why");
            S683eAllow(vm);
            menu = page.RightClick(S683eItem(vm, "a.txt"))!;
            True(S683eShape(menu).EndsWith("| forever(Shift+Delete)", StringComparison.Ordinal), "last, apart: " + S683eShape(menu));
            Pump(() => S683fMore(page, "forever").IsEnabled);
            True(S683fMore(page, "forever").IsEnabled, "and in the command bar's ⋯");

            vm.Select([S683eItem(vm, "link")]);
            vm.AskForever();
            Pump(() => vm.ConfirmForever(true).IsCompleted);
            S683eWait(vm, vm.ConfirmForever(true));
            True(Directory.Exists(Path.Combine(w.Free, "link")), "a link is refused");
            Eq("keep", File.ReadAllText(Path.Combine(target, "keep.txt")), "its target stays");
            True(vm.Message.Contains(vm.T("explorer.code.link"), StringComparison.Ordinal), "and it says why: " + vm.Message);
        }
        finally
        {
            window.Close();
            vm.Dispose();
            Pump(() => true);
            try { Directory.Delete(Path.Combine(w.Free, "link")); } catch (IOException) { }
        }
    }
}
