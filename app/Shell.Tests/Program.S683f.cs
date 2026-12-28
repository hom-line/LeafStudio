using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Explorer;
using EP = DuplexScanPDF.Shell.UI.Explorer.ExplorerPage.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.83f (spec _handoff/S6_83f_EXPLORER_MENU_DRAG_SPEC_zh_TW.md, F1-F10 A): menus as Windows has them, Windows' 新增
/// list, 復原, sub menus that turn, the command bar, renaming on the row and dragging.</summary>
internal static partial class Program
{
    /// <summary>A pretend registry for Windows' 新增 list: never the person's.</summary>
    private sealed class S683fRegistry : IShellNewRegistry
    {
        public Dictionary<string, Dictionary<string, object>> Keys { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Templates { get; } = [];
        public IReadOnlyList<string>? List { get; set; }
        public int Reads { get; private set; }

        public void Set(string path, string name, object value)
        {
            if (!Keys.TryGetValue(path, out var v)) Keys[path] = v = new(StringComparer.OrdinalIgnoreCase);
            v[name] = value;
            for (string? p = Path.GetDirectoryName(path); !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
                if (!Keys.ContainsKey(p)) Keys[p] = new(StringComparer.OrdinalIgnoreCase);
        }

        public IReadOnlyList<string> SubKeys(string path)
        {
            Reads++;
            string prefix = path.Length == 0 ? "" : path + "\\";
            return Keys.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && k.Length > prefix.Length && !k[prefix.Length..].Contains('\\'))
                .Select(k => k[prefix.Length..]).ToList();
        }

        public object? Value(string path, string name) => Keys.TryGetValue(path, out var v) && v.TryGetValue(name, out var o) ? o : null;
        public IReadOnlyList<string>? Listed() => List;
        public string? Indirect(string text) => text == "@word.dll,-1" ? "Microsoft Word 文件" : null;
        public IReadOnlyList<string> TemplateFolders() => Templates;
    }

    private static S683fRegistry S683fShellNew(string templates)
    {
        var reg = new S683fRegistry();
        reg.Templates.Add(templates);
        File.WriteAllBytes(Path.Combine(templates, "winword.docx"), [0x50, 0x4B, 3, 4, 9, 9]);
        reg.Set(".docx", "", "Word.Document.12");
        reg.Set(@".docx\Word.Document.12\ShellNew", "FileName", "winword.docx");
        reg.Set("Word.Document.12", "FriendlyTypeName", "@word.dll,-1");
        reg.Set(".bmp", "", "Paint.Picture");
        reg.Set(@".bmp\ShellNew", "NullFile", "");
        reg.Set("Paint.Picture", "", "點陣圖影像");
        reg.Set(".zip", "", "CompressedFolder");
        reg.Set(@".zip\CompressedFolder\ShellNew", "Data", new byte[] { 0x50, 0x4B, 5, 6 });
        reg.Set("CompressedFolder", "", "壓縮的資料夾");
        reg.Set(".contact", "", "contact_wab_auto_file");
        reg.Set(@".contact\ShellNew", "Command", "wab.exe /CreateContact \"%1\"");
        reg.Set("contact_wab_auto_file", "", "連絡人");
        reg.Set(".lnk", "", "lnkfile");
        reg.Set(@".lnk\ShellNew", "Handler", "{ceefea1b-3e29-4ef1-b34c-fec79c4f70af}");
        reg.Set("lnkfile", "", "捷徑");
        reg.Set(".bat", "", "batfile");
        reg.Set(@".bat\ShellNew", "NullFile", "");
        reg.Set("batfile", "", "批次檔");
        reg.Set(".txt", "", "txtfile");
        reg.Set(@".txt\ShellNew", "NullFile", "");
        reg.Set("txtfile", "", "文字文件");
        reg.Set(".gone", "", "gonefile");
        reg.Set(@".gone\ShellNew", "FileName", "no-such-template.gone");
        reg.Set("gonefile", "", "沒有範本");
        return reg;
    }

    private static MenuItem S683fFind(ContextMenu menu, string key) => menu.Items.OfType<MenuItem>()
        .SelectMany(m => new[] { m }.Concat(m.Items.OfType<MenuItem>())).Single(m => m.Name == EP.MenuItem(key));

    /// <summary>T776 (F1, F4, F7 A): the menu of the empty part in Windows' order: 檢視, 排序方式, 重新整理 | 貼上, 復原 | 新增 |
    /// the folder's own | 內容; each with its letter; 檢視 has the four views and 排序方式 the four orders, the one used with a
    /// dot; the item menu has its letters too; Ctrl+Z is 復原.</summary>
    private static void T776MenuOrder()
    {
        var w = S621Make("s683f-order");
        File.WriteAllText(Path.Combine(w.Free, "a.txt"), "x");
        var (vm, _, _, _) = S683eVm(w);
        var page = new ExplorerPage(vm);
        var window = new Window { Width = 1280, Height = 820, Content = page };
        window.Show();
        try
        {
            S621Go(vm, w.Free);
            var menu = page.RightClick(null)!;
            Eq("view{view_icons view_medium view_small view_details*} sort{sort_name* sort_size sort_type sort_date} refresh(F5) | open_workbench pin_here | properties",
                S683eShape(menu), "not allowed to change: no 貼上, 復原 or 新增");
            Eq(ShellText.Get(ShellText.Zh, "explorer.act.view") + "(_V)", S683fFind(menu, "view").Header, "檢視(V)");
            Eq(ShellText.Get(ShellText.Zh, "explorer.act.sort_by") + "(_O)", S683fFind(menu, "sort").Header, "排序方式(O)");
            Eq(ShellText.Get(ShellText.Zh, "explorer.act.refresh") + "(_E)", S683fFind(menu, "refresh").Header, "重新整理(E)");
            Eq(ShellText.Get(ShellText.Zh, "explorer.act.properties") + "(_R)", S683fFind(menu, "properties").Header, "內容(R)");

            S683eAllow(vm);
            vm.Select([S683eItem(vm, "a.txt")]);
            vm.StartRename();
            S683eWait(vm, vm.Rename("b.txt"));
            vm.Select([S683eItem(vm, "b.txt")]);
            vm.Copy();
            menu = page.RightClick(null)!;
            Eq("view{view_icons view_medium view_small view_details*} sort{sort_name* sort_size sort_type sort_date} refresh(F5) | paste(Ctrl+V) undo(Ctrl+Z) | "
                + "new{new_folder new_text new_md new_py new_ipynb} | open_workbench pin_here | properties", S683eShape(menu), "allowed, something copied, something to undo");
            Eq("復原 改名(_U)", S683fFind(menu, "undo").Header, "復原 改名(U)");
            Eq(ShellText.Get(ShellText.Zh, "explorer.act.new") + "(_W)", S683fFind(menu, "new").Header, "新增(W)");
            Eq(ShellText.Get(ShellText.Zh, "explorer.new.folder") + "(_F)", S683fFind(menu, "new_folder").Header, "資料夾(F)");

            S683fFind(menu, "view_medium").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Eq("medium", vm.ViewMode, "中圖示");
            S683fFind(menu, "view_small").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Eq("small", vm.ViewMode, "小圖示");
            menu = page.RightClick(null)!;
            True(S683eShape(menu).Contains("view_small*", StringComparison.Ordinal), "the dot moves: " + S683eShape(menu));
            S683fFind(menu, "sort_type").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Eq(("type", false), (vm.SortBy, vm.SortDescending), "項目類型");
            S683fFind(page.RightClick(null)!, "sort_type").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Eq(("type", true), (vm.SortBy, vm.SortDescending), "the same again: the other way round (F7 A)");
            vm.SetViewMode("details");

            menu = page.RightClick(S683eItem(vm, "b.txt"))!;
            Eq(ShellText.Get(ShellText.Zh, "explorer.act.open") + "(_O)", S683fFind(menu, "open").Header, "開啟(O)");
            Eq(ShellText.Get(ShellText.Zh, "explorer.act.copy_path") + "(_A)", S683fFind(menu, "copy_path").Header, "複製路徑(A)");

            var english = new ExplorerPage(vm, english: true);
            Eq(("_View", "_Sort by", "Paste (_X)", "a__b(_Q)"), (english.Letter("View", 'V'), english.Letter("Sort by", 'S'), english.Letter("Paste", 'X'), page.Letter("a_b", 'Q')),
                "English takes the word's own letter; an underscore stays one");

            S621Key(page, Avalonia.Input.Key.Z, KeyModifiers.Control);
            Pump(() => File.Exists(Path.Combine(w.Free, "a.txt")) && !vm.Loading, 20);
            True(File.Exists(Path.Combine(w.Free, "a.txt")) && !File.Exists(Path.Combine(w.Free, "b.txt")), "Ctrl+Z: the name is back");
            False(vm.CanUndo, "once");
        }
        finally
        {
            window.Close();
            vm.Dispose();
        }
    }

    /// <summary>T777 (F2, F3 A): 新增 ▸ has Windows' kinds after the 檔案總管's own, read from the (pretend) registry: a template,
    /// an empty file and fixed bytes; what would run a program, shortcuts, programs, Leaf's own kinds and a template that is not
    /// there are left out. A new one has Windows' name, its content, a name not taken, and is renamed first.</summary>
    private static void T777ShellNew()
    {
        var w = S621Make("s683f-shellnew");
        string templates = NewDir("s683f-templates");
        var reg = S683fShellNew(templates);
        var kinds = ExplorerShellNew.Kinds(reg);
        Eq(".bmp 點陣圖影像 empty|.docx Microsoft Word 文件 template|.zip 壓縮的資料夾 data", string.Join("|", kinds.OrderBy(k => k.Extension, StringComparer.Ordinal).Select(k => k.Extension + " " + k.Name + " " + k.How)),
            "the three kinds that need no program; no .contact, .lnk, .bat, .txt or a missing template");
        Eq(string.Join(",", kinds.Select(k => k.Name).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)), string.Join(",", kinds.Select(k => k.Name)), "in the order of their names");
        reg.List = [".zip"];
        Eq(".zip", string.Join(",", ExplorerShellNew.Kinds(reg).Select(k => k.Extension)), "Windows' own list of them, when it has one");
        reg.List = null;

        var (vm, _, _, _) = S683eVm(w, shellNew: reg);
        var page = new ExplorerPage(vm);
        var window = new Window { Width = 1280, Height = 820, Content = page };
        window.Show();
        try
        {
            S621Go(vm, w.Free);
            Pump(() => vm.LoadShellNew().IsCompleted);
            Eq(3, vm.ShellNewKinds.Count, "read once, on a pool thread");
            S683eAllow(vm);
            var menu = page.RightClick(null)!;
            string windows = string.Join(" ", vm.ShellNewKinds.Select(k => "new_win" + k.Extension.TrimStart('.')));
            True(S683eShape(menu).Contains("new{new_folder new_text new_md new_py new_ipynb " + windows + "}", StringComparison.Ordinal),
                "after the 檔案總管's own: " + S683eShape(menu));
            var newMenu = S683fFind(menu, "new");
            Eq("Folder|Separator|MenuItem|MenuItem|MenuItem|MenuItem|Separator|MenuItem|MenuItem|MenuItem",
                string.Join("|", newMenu.Items.OfType<Control>().Select((c, i) => i == 0 ? "Folder" : c.GetType().Name)), "資料夾 | Leaf's | Windows'");
            Eq("Microsoft Word 文件", (S683fFind(menu, "new_windocx").Header as string)?.Replace("__", "_"), "Windows' name");

            S683fFind(menu, "new_windocx").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(() => vm.Renaming is not null && !vm.Loading, 20);
            string made = Path.Combine(w.Free, "新增 Microsoft Word 文件.docx");
            True(File.Exists(made), "新增 Microsoft Word 文件.docx");
            Eq(Convert.ToHexString(File.ReadAllBytes(Path.Combine(templates, "winword.docx"))), Convert.ToHexString(File.ReadAllBytes(made)), "the template's bytes");
            Eq("新增 Microsoft Word 文件.docx", vm.Renaming?.Name, "renamed first");
            vm.CancelRename();
            S683eWait(vm, vm.NewShellFile(kinds.Single(k => k.Extension == ".docx")));
            True(File.Exists(Path.Combine(w.Free, "新增 Microsoft Word 文件 (2).docx")), "the name is not taken twice");
            vm.CancelRename();
            S683eWait(vm, vm.NewShellFile(kinds.Single(k => k.Extension == ".zip")));
            Eq("504B0506", Convert.ToHexString(File.ReadAllBytes(Path.Combine(w.Free, "新增 壓縮的資料夾.zip"))), "fixed bytes");
            vm.CancelRename();
            S683eWait(vm, vm.NewShellFile(kinds.Single(k => k.Extension == ".bmp")));
            Eq(0L, new FileInfo(Path.Combine(w.Free, "新增 點陣圖影像.bmp")).Length, "an empty file");
            vm.CancelRename();

            File.Delete(Path.Combine(templates, "winword.docx"));
            S683eWait(vm, vm.NewShellFile(kinds.Single(k => k.Extension == ".docx")));
            True(vm.MessageIsError && !File.Exists(Path.Combine(w.Free, "新增 Microsoft Word 文件 (3).docx")), "a template gone meanwhile: nothing made, said why");
            string log = File.ReadAllText(Path.Combine(w.Data, "operations.jsonl"));
            True(log.Contains("Microsoft Word", StringComparison.Ordinal) && log.Contains("newfile", StringComparison.Ordinal), "in the 檔案總管's log");

            var (plain, _, _, _) = S683eVm(w);
            try
            {
                S621Go(plain, w.Free);
                Pump(() => plain.LoadShellNew().IsCompleted);
                Eq(0, plain.ShellNewKinds.Count, "without the registry: only the 檔案總管's own kinds");
            }
            finally { plain.Dispose(); }
        }
        finally
        {
            window.Close();
            vm.Dispose();
        }
    }

    /// <summary>T778 (F5 A): 復原 turns back the last 改名, 搬移, 新增 and 複製 (what was made goes to the 資源回收筒); not what was
    /// changed after it; 刪除 says to use the 資源回收筒, 永久刪除 that it cannot; with nothing it says so.</summary>
    private static void T778Undo()
    {
        var w = S621Make("s683f-undo");
        File.WriteAllText(Path.Combine(w.Free, "a.txt"), "a");
        Directory.CreateDirectory(Path.Combine(w.Free, "夾"));
        var (vm, _, _, _) = S683eVm(w);
        try
        {
            S621Go(vm, w.Free);
            S683eAllow(vm);
            S683eWait(vm, vm.Undo());
            True(vm.MessageIsError && vm.Message == ShellText.Get(ShellText.Zh, "explorer.undo.nothing"), "nothing to undo: said");

            // 搬移 into the folder and back
            vm.Select([S683eItem(vm, "a.txt")]);
            vm.Cut();
            S683eWait(vm, vm.Go(Path.Combine(w.Free, "夾")));
            S683eWait(vm, vm.Paste());
            True(File.Exists(Path.Combine(w.Free, "夾", "a.txt")), "moved");
            Eq("move", vm.LastChange?.Kind, "remembered");
            S683eWait(vm, vm.Undo());
            True(File.Exists(Path.Combine(w.Free, "a.txt")) && !File.Exists(Path.Combine(w.Free, "夾", "a.txt")), "復原 搬移: back where it was");
            True(vm.Message.Contains('1'), "said: " + vm.Message);

            // 複製: the copy goes to the 資源回收筒
            S621Go(vm, w.Free);
            vm.Select([S683eItem(vm, "a.txt")]);
            vm.Copy();
            S683eWait(vm, vm.Go(Path.Combine(w.Free, "夾")));
            S683eWait(vm, vm.Paste());
            Eq("copy", vm.LastChange?.Kind, "a copy");
            S683eWait(vm, vm.Undo());
            True(!File.Exists(Path.Combine(w.Free, "夾", "a.txt")) && File.Exists(Path.Combine(w.Free, "a.txt")), "復原 複製: the copy is gone, the original stays");
            True(w.Bin.Recycled.Any(r => r.EndsWith(Path.Combine("夾", "a.txt"), StringComparison.OrdinalIgnoreCase)), "to the 資源回收筒, not for good");

            // 新增, changed after: not undone
            S621Go(vm, w.Free);
            S683eWait(vm, vm.NewFile("text"));
            string made = vm.Renaming!.FullPath;
            vm.CancelRename();
            File.WriteAllText(made, "written afterwards");
            S683eWait(vm, vm.Undo());
            True(File.Exists(made) && vm.MessageIsError && vm.Message.Contains(string.Format(ShellText.Get(ShellText.Zh, "explorer.undo.changed"), 1), StringComparison.Ordinal),
                "changed afterwards: kept, said why: " + vm.Message);

            // 新增 untouched: to the 資源回收筒
            S683eWait(vm, vm.NewFolder());
            string folder = vm.Renaming!.FullPath;
            vm.CancelRename();
            S683eWait(vm, vm.Undo());
            False(Directory.Exists(folder), "復原 新增: the new folder is gone");

            // 改名 of a folder
            vm.Select([S683eItem(vm, "夾")]);
            vm.StartRename();
            S683eWait(vm, vm.Rename("資料"));
            S683eWait(vm, vm.Undo());
            True(Directory.Exists(Path.Combine(w.Free, "夾")) && !Directory.Exists(Path.Combine(w.Free, "資料")), "復原 改名");

            // 刪除 and 永久刪除
            vm.Select([S683eItem(vm, "a.txt")]);
            vm.AskDelete();
            S683eWait(vm, vm.ConfirmDelete(true));
            Eq("delete", vm.LastChange?.Kind, "a delete");
            S683eWait(vm, vm.Undo());
            Eq(ShellText.Get(ShellText.Zh, "explorer.undo.recycled"), vm.Message, "刪除: from the 資源回收筒 by hand");
            File.WriteAllText(Path.Combine(w.Free, "b.txt"), "b");
            S683eWait(vm, vm.Refresh());
            vm.Select([S683eItem(vm, "b.txt")]);
            vm.AskForever();
            S683eWait(vm, vm.ConfirmForever(true));
            S683eWait(vm, vm.ConfirmForever(true));
            Eq("forever", vm.LastChange?.Kind, "a permanent delete");
            S683eWait(vm, vm.Undo());
            Eq(ShellText.Get(ShellText.Zh, "explorer.undo.forever"), vm.Message, "永久刪除: cannot come back");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T779 (F6 A): a sub menu with no room on the right opens to the left, with no room below upwards; with room it
    /// opens as before; its size counts its rows.</summary>
    private static void T779SubmenuSide()
    {
        var screen = new PixelRect(0, 0, 1920, 1040);
        var sub = new PixelSize(280, 400);
        Eq((false, false), ExplorerPage.SubmenuSide(new PixelRect(200, 100, 260, 32), sub, screen), "room: right and down");
        Eq((true, false), ExplorerPage.SubmenuSide(new PixelRect(1700, 100, 200, 32), sub, screen), "near the right edge: to the left");
        Eq((false, true), ExplorerPage.SubmenuSide(new PixelRect(200, 900, 260, 32), sub, screen), "near the bottom: upwards");
        Eq((true, true), ExplorerPage.SubmenuSide(new PixelRect(1700, 900, 200, 32), sub, screen), "the corner: both");
        Eq((false, false), ExplorerPage.SubmenuSide(new PixelRect(0, 0, 1900, 32), sub, screen), "no room either side: more room stays right");
        var second = new PixelRect(1920, 0, 1280, 1000);
        Eq((true, false), ExplorerPage.SubmenuSide(new PixelRect(2950, 100, 200, 32), sub, second), "on a second screen, by its own edge");
        var m = new MenuItem();
        m.Items.Add(new MenuItem());
        m.Items.Add(new Separator());
        m.Items.Add(new MenuItem());
        Eq(8 + 32 + 9 + 32.0, ExplorerPage.SubmenuSize(m).Height, "as tall as its rows");
    }

    /// <summary>T780 (Q5 A): dragging says what will happen beside the pointer (搬移, with Ctrl 複製), lights the folder it is over,
    /// says 不能放在這裡 where it cannot go (itself, inside itself, a folder that cannot change), and Esc ends it with nothing
    /// moved. The address's folders and the left pane's are places to drop on.</summary>
    private static void T780Drag()
    {
        var w = S621Make("s683f-drag");
        File.WriteAllText(Path.Combine(w.Free, "a.txt"), "a");
        Directory.CreateDirectory(Path.Combine(w.Free, "報告"));
        Directory.CreateDirectory(Path.Combine(w.Free, "報告", "內"));
        var (vm, _, _, _) = S683eVm(w);
        var page = new ExplorerPage(vm);
        var window = new Window { Width = 1280, Height = 820, Content = page };
        window.Show();
        try
        {
            S621Go(vm, w.Free);
            S683eAllow(vm);
            Pump(() => page.GetVisualDescendants().OfType<Grid>().Any(g => g.Tag is ExplorerItem { Name: "報告" }));
            var row = page.GetVisualDescendants().OfType<Grid>().First(g => g.Tag is ExplorerItem { Name: "報告" });
            var a = S683eItem(vm, "a.txt");
            var folder = S683eItem(vm, "報告");
            Eq("搬移 a.txt 到「報告」", page.DragOverForTest([a], row, ctrl: false), "beside the pointer");
            True(ReferenceEquals(page.DragLit, row), "the folder lights up");
            True(S621Has(page, EP.DragHint), "shown");
            Eq("複製 a.txt 到「報告」", page.DragOverForTest([a], row, ctrl: true), "Ctrl: a copy");
            File.WriteAllText(Path.Combine(w.Free, "b.txt"), "b");
            S683eWait(vm, vm.Refresh());
            Pump(() => page.GetVisualDescendants().OfType<Grid>().Any(g => g.Tag is ExplorerItem { Name: "報告" }));
            row = page.GetVisualDescendants().OfType<Grid>().First(g => g.Tag is ExplorerItem { Name: "報告" });
            Eq("搬移 " + string.Format(ShellText.Get(ShellText.Zh, "explorer.n_items"), 2) + " 到「報告」", page.DragOverForTest([S683eItem(vm, "a.txt"), S683eItem(vm, "b.txt")], row, ctrl: false),
                "two items");
            Eq(ShellText.Get(ShellText.Zh, "explorer.drag.no"), page.DragOverForTest([S683eItem(vm, "a.txt"), S683eItem(vm, "報告")], row, ctrl: false), "itself among them");
            Eq(ShellText.Get(ShellText.Zh, "explorer.drag.no"), page.DragOverForTest([folder], row, ctrl: false), "onto itself: 不能放在這裡");
            Eq(null, page.DragLit, "and nothing lights up");
            Eq(ShellText.Get(ShellText.Zh, "explorer.drag.no"), page.DragHint([folder], Path.Combine(w.Free, "報告", "內"), false), "inside itself");
            Eq(ShellText.Get(ShellText.Zh, "explorer.drag.no"), page.DragHint([a], w.Free, false), "moved to where it is: nothing to do");
            Eq("複製 a.txt 到「" + Path.GetFileName(w.Free) + "」", page.DragHint([a], w.Free, true), "but a copy there is fine (保留兩者)");
            Eq(ShellText.Get(ShellText.Zh, "explorer.drag.no"), page.DragHint([a], w.Me, false), "a folder that cannot change");

            page.DragOverForTest([a], row, ctrl: false);
            S621Key(page, Avalonia.Input.Key.Escape);
            False(page.Dragging, "Esc ends the drag");
            False(S621Has(page, EP.DragHint), "the words go");
            Eq(null, page.DragLit, "the light goes");
            True(File.Exists(Path.Combine(w.Free, "a.txt")), "nothing moved");

            var crumbs = Named<StackPanel>(page, EP.Crumbs).Children.OfType<Button>().Where(b => b.Tag is string).ToList();
            True(crumbs.Count > 0 && crumbs.All(b => string.Equals(page.DropFolderOf(b), (string)b.Tag!, StringComparison.OrdinalIgnoreCase)), "the address's folders take a drop");
            True(Named<StackPanel>(page, EP.Nav).GetVisualDescendants().OfType<Control>().Any(c => page.DropFolderOf(c) is not null), "so does the left pane");
            string under = Path.Combine(w.Free, "20261225_S683f");
            Directory.CreateDirectory(under);
            S621Go(vm, under);
            Pump(() => Named<StackPanel>(page, EP.Crumbs).Children.OfType<Button>().Any(b => b.Tag as string == under));
            var last = Named<StackPanel>(page, EP.Crumbs).Children.OfType<Button>().Last(b => b.Tag is string);
            // a button's words treat "_" as the mark of a letter to press (it vanished from the address): written twice, it shows once
            Eq("20261225__S683f", last.Content as string, "the address keeps an underscore");
        }
        finally
        {
            window.Close();
            vm.Dispose();
        }
    }

    /// <summary>A line of the command bar's ⋯.</summary>
    private static MenuItem S683fMore(ExplorerPage page, string key)
    {
        Pump(() => true);
        return ((MenuFlyout)Named<Button>(page, EP.Action("more")).Flyout!).Items.OfType<MenuItem>().Single(m => m.Name == EP.MenuItem(key));
    }

    private static string S683fCommands(ExplorerPage page)
    {
        Pump(() => true);
        var bar = Named<Border>(page, EP.Commands);
        return !bar.IsEffectivelyVisible ? "" : string.Join(",", bar.GetVisualDescendants().OfType<Button>()
            .Where(b => b.Name is { } n && n.StartsWith(EP.Action(""), StringComparison.Ordinal) && b.IsEffectivelyVisible)
            .Select(b => b.Name![EP.Action("").Length..] + (b.IsEffectivelyEnabled ? "" : "-")));
    }

    /// <summary>T781 (Q7, F4 A): the 檔案總管's page has the command bar under the address: 新增 ▾, 剪下, 複製, 貼上, 改名, 刪除, 排序 ▾,
    /// 檢視 ▾ and ⋯ always there, greyed out when they do not work; the selection's own after them; why changes do not work on
    /// the right; no floating rail. The four views have their sizes.</summary>
    private static void T781CommandBar()
    {
        var w = S621Make("s683f-bar");
        File.WriteAllText(Path.Combine(w.Free, "a.txt"), "a");
        var (vm, _, _, _) = S683eVm(w);
        var page = new ExplorerPage(vm);
        var window = new Window { Width = 1280, Height = 820, Content = page };
        window.Show();
        try
        {
            S621Go(vm, w.Free);
            Eq("new-,cut-,copy-,paste-,rename-,delete-,sort,view,options,more,pin_here,grant", S683fCommands(page), "nothing selected, cannot change: greyed out, not gone");          // S6.83h (H1 A, the user's OK 2026-12-25): 檢視選項 ▾
            False(S621Has(page, EP.Rail), "no floating rail on the 檔案總管's page");
            var notes = Named<Border>(page, EP.Commands).GetVisualDescendants().OfType<Control>().Where(c => c.Name == EP.ReadOnly).ToList();
            True(notes.Count == 1 && notes[0].IsEffectivelyVisible, "why: on the command bar");
            double bar = Named<Control>(page, EP.Commands).TranslatePoint(default, page)!.Value.Y, address = Named<Control>(page, EP.Address).TranslatePoint(default, page)!.Value.Y;
            True(bar > address, "under the address");
            True(notes[0].TranslatePoint(default, page)!.Value.X > Named<Button>(page, EP.Action("more")).TranslatePoint(default, page)!.Value.X, "on the right");

            S683eAllow(vm);
            vm.Select([S683eItem(vm, "a.txt")]);
            Eq("new,cut,copy,paste-,rename,delete,sort,view,options,more,open,copy_path,properties,revoke", S683fCommands(page), "a file selected, allowed");          // S6.83h (H1 A, the user's OK 2026-12-25): 檢視選項 ▾
            S621Click(page, EP.Action("copy"));
            Eq("new,cut,copy,paste,rename,delete,sort,view,options,more,open,copy_path,properties,revoke", S683fCommands(page), "copied: 貼上 works");          // S6.83h (H1 A, the user's OK 2026-12-25): 檢視選項 ▾
            S621Click(page, EP.Action("rename"));
            True(vm.Renaming is not null, "改名 works from the bar");
            vm.CancelRename();

            Eq((92.0, 108.0), (ExplorerPage.CardSizeOf("medium").Width, ExplorerPage.CardSizeOf("medium").Height), "中圖示");
            Eq((220.0, 30.0), (ExplorerPage.CardSizeOf("small").Width, ExplorerPage.CardSizeOf("small").Height), "小圖示");
            foreach (var (mode, width) in new[] { ("icons", ExplorerPage.CardWidth), ("medium", 92.0), ("small", 220.0) })
            {
                vm.SetViewMode(mode);
                Pump(() => page.GetVisualDescendants().OfType<Border>().Any(b => b.Tag is ExplorerItem && b.IsEffectivelyVisible && b.Width == width));
                True(page.GetVisualDescendants().OfType<Border>().Any(b => b.Tag is ExplorerItem && b.Width == width), mode + ": cards of its size");
            }
            vm.SetViewMode("details");
            var store = new ViewModeStore(NewDir("s683f-views"));
            store.Set(w.Free, "small");
            Eq("small", store.For(w.Free), "小圖示 is kept for the folder");
        }
        finally
        {
            window.Close();
            vm.Dispose();
        }
    }

    /// <summary>T782: 改名 puts the name box on the item's own row (and on its card in the 圖示 views), not below the list;
    /// Enter keeps the name, Esc does not; the row looks as before afterwards.</summary>
    private static void T782RenameOnRow()
    {
        var w = S621Make("s683f-rename");
        File.WriteAllText(Path.Combine(w.Free, "a.txt"), "a");
        var (vm, _, _, _) = S683eVm(w);
        var page = new ExplorerPage(vm);
        var window = new Window { Width = 1280, Height = 820, Content = page };
        window.Show();
        try
        {
            S621Go(vm, w.Free);
            S683eAllow(vm);
            vm.Select([S683eItem(vm, "a.txt")]);
            S621Key(page, Avalonia.Input.Key.F2);
            Pump(() => S621Has(page, EP.RenameBox));
            var box = Named<TextBox>(page, EP.RenameBox);
            True(box.FindAncestorOfType<ListBox>()?.Name == EP.List, "on the row of the list");
            False(Named<Control>(page, EP.AskPanel).IsEffectivelyVisible, "not below the list");
            box.Text = "b.txt";
            S621Key(box, Avalonia.Input.Key.Enter);
            Pump(() => File.Exists(Path.Combine(w.Free, "b.txt")) && !vm.Loading, 20);
            True(File.Exists(Path.Combine(w.Free, "b.txt")), "Enter: renamed");
            Pump(() => !S621Has(page, EP.RenameBox));
            True(page.GetVisualDescendants().OfType<Grid>().Where(g => g.Tag is ExplorerItem).All(g => g.Children.All(c => c is not StackPanel { Children.Count: 0 })), "the row as before");

            vm.Select([S683eItem(vm, "b.txt")]);
            vm.StartRename();
            Pump(() => S621Has(page, EP.RenameBox));
            Named<TextBox>(page, EP.RenameBox).Text = "c.txt";
            S621Key(Named<TextBox>(page, EP.RenameBox), Avalonia.Input.Key.Escape);
            Pump(() => vm.Renaming is null);
            True(File.Exists(Path.Combine(w.Free, "b.txt")), "Esc: the name stays");

            vm.SetViewMode("icons");
            Pump(() => page.GetVisualDescendants().OfType<Border>().Any(b => b.Tag is ExplorerItem && b.IsEffectivelyVisible));
            vm.Select([S683eItem(vm, "b.txt")]);
            vm.StartRename();
            Pump(() => S621Has(page, EP.RenameBox));
            True(Named<TextBox>(page, EP.RenameBox).FindAncestorOfType<ListBox>()?.Name == EP.Icons, "on the card in 大圖示");
            S621Click(page, EP.Action("rename_cancel"));
            Pump(() => vm.Renaming is null);
            var card = page.GetVisualDescendants().OfType<Border>().First(b => b.Tag is ExplorerItem { Name: "b.txt" });
            Pump(() => card.Height == ExplorerPage.CardHeight);
            Eq(ExplorerPage.CardHeight, card.Height, "the card's size is back");
        }
        finally
        {
            window.Close();
            vm.Dispose();
        }
    }

    /// <summary>T783 (F8 A): what Leaf Studio puts on Windows' clipboard is handed over whole (the list of files itself, never
    /// "ask me later"), so it is still there to paste in Windows after Leaf Studio closes; the list reads back as written.</summary>
    private static void T783ClipboardStays()
    {
        string source = File.ReadAllText(Path.Combine(_repo, "app", "Dsp.UI", "Explorer", "ExplorerClipboard.cs"));
        True(source.Contains("Put(CfHdrop, DropFiles(paths))", StringComparison.Ordinal), "the file list itself is put there");
        False(System.Text.RegularExpressions.Regex.IsMatch(source, @"SetClipboardData\([^)]*IntPtr\.Zero\)"), "never delayed (it would be gone with Leaf Studio)");
        True(source.Contains("GlobalAlloc(GmemMoveable", StringComparison.Ordinal) && source.Contains("Windows owns the block now", StringComparison.Ordinal), "Windows keeps the block");
        byte[] block = WindowsFileClipboard.DropFiles([@"C:\資料\a.txt", @"D:\b"]);
        Eq(20, BitConverter.ToInt32(block, 0), "the list starts after the head");
        Eq(1, BitConverter.ToInt32(block, 16), "Unicode names");
        Eq("C:\\資料\\a.txt|D:\\b", string.Join("|", System.Text.Encoding.Unicode.GetString(block, 20, block.Length - 20).Split('\0', StringSplitOptions.RemoveEmptyEntries)), "the names as written");
    }
}
