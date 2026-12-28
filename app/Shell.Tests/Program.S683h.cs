using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Explorer;
using LeafStem.UI.Workbench;
using EN = DuplexScanPDF.Shell.UI.Explorer.ExplorerPage.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.83h (spec _handoff/S6_83h_EXPLORER_PANES_SPEC_zh_TW.md, H1-H13 A): 檢視選項 ▾, the 詳細資料窗格 and 計算大小, the items'
/// boxes, 副檔名, the left pane that opens, the folders' menus, 複製路徑 in four ways, 在終端機開啟 and 問 AI.</summary>
internal static partial class Program
{
    /// <summary>Clicks <paramref name="item"/> in the command bar's <paramref name="button"/> ▾.</summary>
    private static void S683hBarItem(ExplorerPage page, string button, string item)
    {
        Pump(() => S621Has(page, EN.Action(button)));
        var flyout = (MenuFlyout)Named<Button>(page, EN.Action(button)).Flyout!;
        var line = flyout.Items.OfType<MenuItem>().Single(m => m.Name == EN.MenuItem(item));
        line.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Pump(() => true);
    }

    private static MenuItem S683hBarLine(ExplorerPage page, string button, string item) =>
        ((MenuFlyout)Named<Button>(page, EN.Action(button)).Flyout!).Items.OfType<MenuItem>().Single(m => m.Name == EN.MenuItem(item));

    private static ExplorerViewModel S683hVm(S621World w, ExplorerOptionsStore? options = null, Action<string>? newWindow = null, Action<string>? terminal = null,
        Func<IReadOnlyList<string>, Task<IReadOnlyList<(string, string)>>>? ask = null) =>
        new(k => ShellText.Get(ShellText.Zh, k), new ExplorerServices
        {
            DataFolder = w.Data, Places = w.Places, RecycleBin = w.Bin, OpenInSystem = _ => { }, Options = options,
            OpenInNewWindow = newWindow, OpenTerminalAt = terminal, AskAi = ask,
        });

    private static (Window Window, ExplorerViewModel Vm, ExplorerPage Page) S683hOpen(ExplorerViewModel vm)
    {
        var page = new ExplorerPage(vm);
        var window = new Window { Width = 1280, Height = 820, Content = page };
        window.Show();
        Pump(() => true);
        return (window, vm, page);
    }

    private static void S683hClick(MenuItem m)
    {
        m.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Pump(() => true);
    }

    private static MenuItem S683hIn(ItemsControl menu, string key) =>
        menu.Items.OfType<MenuItem>().SelectMany(m => new[] { m }.Concat(m.Items.OfType<MenuItem>())).Single(m => m.Name == EN.MenuItem(key));

    /// <summary>T789 (H1, H2, H5 A): 檢視選項 ▾ in the command bar with five switches (ticked when on); the row below keeps only the filters;
    /// 預覽窗格 and 詳細資料窗格 are never both on, neither: the list is wider; kept in options.json for every folder and window.</summary>
    private static void T789ViewOptions()
    {
        var w = S621Make("s683h-options");
        S621Write(Path.Combine(w.Free, "a.txt"));
        S621Write(Path.Combine(w.Free, ".secret"));
        File.SetAttributes(Path.Combine(w.Free, ".secret"), FileAttributes.Hidden);
        var store = new ExplorerOptionsStore(w.Data);
        var (window, vm, page) = S683hOpen(S683hVm(w, store));
        var other = S683hVm(w, store);
        try
        {
            S621Go(vm, w.Free);
            S621Go(other, w.Free);
            True(!S621Has(page, EN.ShowHidden) && !S621Has(page, EN.ViewDetails) && !S621Has(page, EN.ViewIcons) && !S621Has(page, EN.PreviewToggle),
                "the row below the command bar keeps only the filters");
            True(S621Has(page, EN.Filter(ExplorerFilter.Pdf)), "the filters stay");
            string Ticks() => string.Join(",", ExplorerOptionsStore.Keys.Where(k => S683hBarLine(page, "options", "opt_" + k).IsChecked));
            Eq("preview,extensions", Ticks(), "at first: 預覽窗格 and 副檔名");
            var preview = Named<Control>(page, EN.Preview);
            var details = Named<Control>(page, EN.Details);
            True(preview.IsVisible && !details.IsVisible, "the preview pane");

            S683hBarItem(page, "options", "opt_details");
            Eq("details,extensions", Ticks(), "詳細資料窗格 turns 預覽窗格 off");
            True(!preview.IsVisible && details.IsVisible && vm.DetailsOpen && !vm.PreviewOpen, "one pane or the other");
            double withPane = page.ShownList.Bounds.Width;
            S683hBarItem(page, "options", "opt_details");
            Pump(() => page.ShownList.Bounds.Width > withPane);
            True(!preview.IsVisible && !details.IsVisible && page.ShownList.Bounds.Width > withPane + 200, "neither: the list is wider");
            S683hBarItem(page, "options", "opt_preview");
            True(preview.IsVisible && !details.IsVisible, "預覽窗格 again");

            Eq(1, vm.Items.Count, "hidden items are not shown");
            S683hBarItem(page, "options", "opt_hidden");
            Pump(() => vm.Items.Count == 2 && other.Items.Count == 2, 20);
            True(vm.ShowHidden && other.ShowHidden, "隱藏的項目: every window follows");
            True(File.ReadAllText(Path.Combine(w.Data, "options.json")).Contains("\"hidden\": true", StringComparison.Ordinal), "kept in options.json");
            S621Go(vm, w.Places.Documents);
            True(vm.ShowHidden, "for every folder");
            var later = new ExplorerOptionsStore(w.Data);
            True(later["hidden"] && later["preview"] && !later["details"], "and the next time Leaf opens");
            S683hBarItem(page, "options", "opt_hidden");
            Pump(() => !other.ShowHidden);
        }
        finally
        {
            other.Dispose();
            S621Close(window, vm);
        }
    }

    /// <summary>T790 (H2, H12 A): the 詳細資料窗格: one item's facts (type, size, modified, created, where); several items' count and size;
    /// nothing chosen: the open folder; 計算大小 for a folder, in the background, can be stopped, kept until the folder changes; 內容 opens it.</summary>
    private static void T790DetailsPane()
    {
        var w = S621Make("s683h-details");
        string sub = Path.Combine(w.Free, "子資料夾");
        Directory.CreateDirectory(sub);
        S621Write(Path.Combine(sub, "x.txt"), new string('x', 3000));
        S621Write(Path.Combine(w.Free, "a.txt"), "aaaa");
        S621Write(Path.Combine(w.Free, "b.txt"), "bb");
        var (window, vm, page) = S683hOpen(S683hVm(w));
        try
        {
            S621Go(vm, w.Free);
            vm.SetOption("details", true);
            Pump(() => Named<Control>(page, EN.Details).IsVisible);
            string Text() => Named<TextBlock>(page, EN.DetailsText).Text ?? "";
            Pump(() => Text().Contains("3", StringComparison.Ordinal));
            True(Text().Contains(string.Format(CultureInfo.CurrentCulture, vm.T("explorer.details.here"), 3), StringComparison.Ordinal), "nothing chosen: the open folder: " + Text());
            vm.Select(vm.Items.Where(i => i.Name == "a.txt"));
            Pump(() => Text().StartsWith("a.txt", StringComparison.Ordinal));
            foreach (string part in new[] { vm.T("explorer.col.type"), vm.T("explorer.col.size"), vm.T("explorer.col.modified"), vm.T("explorer.details.created"), Path.Combine(w.Free, "a.txt") })
                True(Text().Contains(part, StringComparison.Ordinal), "one file: " + part);
            True(!Named<Control>(page, EN.Action("count_size")).IsVisible, "a file has no 計算大小");
            vm.Select(vm.Items.Where(i => i.Name is "a.txt" or "b.txt"));
            Pump(() => Text().StartsWith("2 ", StringComparison.Ordinal));
            Eq(string.Format(CultureInfo.CurrentCulture, vm.T("explorer.details.many"), 2, ExplorerLister.Size(6)), Text(), "two files: how many and how big");

            vm.Select(vm.Items.Where(i => i.Name == "子資料夾"));
            Pump(() => Named<Control>(page, EN.Action("count_size")).IsVisible);
            True(!Text().Contains(vm.T("explorer.props.folder")[..2], StringComparison.Ordinal), "not counted by itself");
            S621Click(page, EN.Action("count_size"));
            Pump(() => !vm.SizeCounting && vm.SizeKnown, 20);
            string counted = string.Format(CultureInfo.CurrentCulture, vm.T("explorer.props.folder"), ExplorerLister.Size(3000), 1, 0);
            Pump(() => Text().Contains(counted, StringComparison.Ordinal));
            True(Text().Contains(counted, StringComparison.Ordinal) && !Named<Control>(page, EN.Action("count_size")).IsVisible, "counted: " + Text());
            vm.Select([]);
            vm.Select(vm.Items.Where(i => i.Name == "子資料夾"));
            Pump(() => Text().Contains(counted, StringComparison.Ordinal));
            True(vm.SizeKnown, "kept while the folder has not changed");
            S621Write(Path.Combine(sub, "y.txt"));
            Directory.SetLastWriteTimeUtc(sub, DateTime.UtcNow.AddMinutes(5));
            S621Go(vm, w.Free);
            vm.Select(vm.Items.Where(i => i.Name == "子資料夾"));
            Pump(() => true);
            True(!vm.SizeKnown && Named<Control>(page, EN.Action("count_size")).IsVisible, "changed: to be counted again");
            var t = vm.CountSize();
            vm.CancelCount();
            Pump(() => t.IsCompleted, 20);
            True(!vm.SizeCounting && !Named<Control>(page, EN.Action("count_cancel")).IsVisible, "停止計算");

            vm.SetOption("preview", true);
            Pump(() => !Named<Control>(page, EN.Details).IsVisible);
            vm.Select(vm.Items.Where(i => i.Name == "a.txt"));
            _ = vm.ShowProperties();
            Pump(() => Named<Control>(page, EN.Details).IsVisible && Text().Contains(Path.Combine(w.Free, "a.txt"), StringComparison.Ordinal));
            True(!Named<Control>(page, EN.Preview).IsVisible, "內容 opens the 詳細資料窗格");
        }
        finally { S621Close(window, vm); }
    }

    /// <summary>T791 (H3 A): 項目核取方塊: a box on every row (and card); a click on one turns only that item on or off; 全選 in the heading;
    /// a box with the real mouse does not draw a box.</summary>
    private static void T791Checks()
    {
        var (window, vm, page, w) = S683gExplorer("s683h-checks", 5);
        try
        {
            True(!page.GetVisualDescendants().OfType<CheckBox>().Any(b => b.Tag is ExplorerItem), "no boxes at first");
            vm.SetOption("checks", true);
            Pump(() => page.GetVisualDescendants().OfType<CheckBox>().Count(b => b.Tag is ExplorerItem) == 5);
            CheckBox Box(int i) => page.GetVisualDescendants().OfType<CheckBox>().First(b => b.IsEffectivelyVisible && b.Tag is ExplorerItem item && item.Name == $"f{i:00}.txt");
            vm.Select(vm.Items.Where(i => i.Name == "f00.txt"));
            Pump(() => Box(0).IsChecked == true);
            Box(2).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => true);
            Eq("f00 f02", S683gChosen(vm), "a box adds only its item");
            Box(0).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => true);
            Eq("f02", S683gChosen(vm), "and takes it out again");
            True(Box(2).IsChecked == true && Box(0).IsChecked == false, "the boxes show it");
            MouseClick(window, Box(4));
            Pump(() => true);
            Eq("f02 f04", S683gChosen(vm), "the real mouse on a box");
            True(!page.Marquee.IsVisible, "no box was drawn");
            var all = Named<CheckBox>(page, EN.CheckAll);
            True(all.IsVisible, "全選 in the heading");
            all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => true);
            Eq(5, vm.Selected.Count, "全選");
            all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => true);
            Eq(0, vm.Selected.Count, "and none again");
            foreach (string mode in new[] { "icons", "medium", "small" })
            {
                vm.SetViewMode(mode);
                Pump(() => page.GetVisualDescendants().OfType<CheckBox>().Count(b => b.Tag is ExplorerItem && b.IsEffectivelyVisible) == 5);
                Box(1).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(() => true);
                Eq("f01", S683gChosen(vm), mode + ": a box on each card");
                vm.Select([]);
                Pump(() => true);
            }
            vm.SetViewMode("details");
            vm.SetOption("checks", false);
            Pump(() => !page.GetVisualDescendants().OfType<CheckBox>().Any(b => b.Tag is ExplorerItem));
            True(!Named<CheckBox>(page, EN.CheckAll).IsVisible, "turned off: no boxes");
        }
        finally { S621Close(window, vm); }
    }

    /// <summary>T792 (H4 A): 副檔名 off: names without it (in the list and on cards), renaming changes only the name before it; shown: a
    /// changed extension is asked about first.</summary>
    private static void T792Extensions()
    {
        var w = S621Make("s683h-ext");
        S621Write(Path.Combine(w.Free, "報告.txt"));
        Directory.CreateDirectory(Path.Combine(w.Free, "v1.2"));
        var (window, vm, page) = S683hOpen(S683hVm(w));
        try
        {
            S621Go(vm, w.Free);
            S683eAllow(vm);
            string Shown() => string.Join(",", page.ShownList.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).Where(t => t is "報告.txt" or "報告" or "v1.2" or "v1"));
            Pump(() => Shown().Length > 0);
            Eq("v1.2,報告.txt", Shown(), "shown at first");
            vm.SetOption("extensions", false);
            Pump(() => Shown() == "v1.2,報告");
            Eq("v1.2,報告", Shown(), "off: 報告 (a folder keeps its whole name)");
            vm.Select(vm.Items.Where(i => i.Name == "報告.txt"));
            vm.StartRename();
            Pump(() => Named<TextBox>(page, EN.RenameBox).IsVisible);
            Eq("報告", Named<TextBox>(page, EN.RenameBox).Text, "the name box: without the extension");
            Named<TextBox>(page, EN.RenameBox).Text = "總結";
            S621Key(Named<TextBox>(page, EN.RenameBox), Avalonia.Input.Key.Enter);
            Pump(() => File.Exists(Path.Combine(w.Free, "總結.txt")), 20);
            True(File.Exists(Path.Combine(w.Free, "總結.txt")) && vm.AskingExtension is null, "the extension is kept, nothing asked");

            vm.SetOption("extensions", true);
            Pump(() => vm.Items.Any(i => i.Name == "總結.txt"));
            vm.Select(vm.Items.Where(i => i.Name == "總結.txt"));
            vm.StartRename();
            Pump(() => true);
            _ = vm.Rename("總結.md");
            Pump(() => S621Has(page, EN.Action("extension_yes")));
            True(vm.AskingExtension is { Name: "總結.md" } && File.Exists(Path.Combine(w.Free, "總結.txt")), "a changed extension: asked first");
            True((Named<Control>(page, EN.AskPanel).GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == string.Format(CultureInfo.CurrentCulture, vm.T("explorer.ask.extension"), "總結.md"))), "in words");
            S621Click(page, EN.Action("extension_no"));
            Pump(() => vm.AskingExtension is null);
            True(File.Exists(Path.Combine(w.Free, "總結.txt")), "取消: not renamed");
            vm.StartRename();
            _ = vm.Rename("總結.md");
            Pump(() => S621Has(page, EN.Action("extension_yes")));
            S621Click(page, EN.Action("extension_yes"));
            Pump(() => File.Exists(Path.Combine(w.Free, "總結.md")), 20);
            True(File.Exists(Path.Combine(w.Free, "總結.md")) && !File.Exists(Path.Combine(w.Free, "總結.txt")), "改副檔名: renamed");
        }
        finally { S621Close(window, vm); }
    }

    /// <summary>T793 (H6 A): the left pane opens: ▸ lists the folders inside (read in the background; a folder with none loses its ▸; hidden
    /// ones only with 隱藏的項目; at most 200, then 顯示更多); the folder open is lit and the way to it opened; → ← ↑ ↓ and Enter.</summary>
    private static void T793Tree()
    {
        var w = S621Make("s683h-tree");
        string docs = w.Places.Documents, a = Path.Combine(docs, "甲"), deep = Path.Combine(a, "乙", "丙"), many = Path.Combine(docs, "很多");
        Directory.CreateDirectory(deep);
        Directory.CreateDirectory(Path.Combine(docs, "空的"));
        Directory.CreateDirectory(Path.Combine(docs, ".藏"));
        File.SetAttributes(Path.Combine(docs, ".藏"), FileAttributes.Directory | FileAttributes.Hidden);
        for (int i = 0; i < 205; i++) Directory.CreateDirectory(Path.Combine(many, $"d{i:000}"));
        var (window, vm, page) = S683hOpen(S683hVm(w));
        try
        {
            var nav = Named<StackPanel>(page, EN.Nav);
            Button? Row(string path) => nav.Children.OfType<Button>().FirstOrDefault(b => b.Tag is string p && p == path && b.Name!.Contains("_own_", StringComparison.Ordinal));
            Button Toggle(string path) => Row(path)!.GetVisualDescendants().OfType<Button>().Single(b => b.Name!.EndsWith("_Expand", StringComparison.Ordinal));
            Pump(() => Row(docs) is not null);
            True(nav.Children.OfType<Button>().Any(b => b.Tag as string == w.Places.Desktop), "the rows are still buttons of the pane");
            Toggle(docs).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => Row(a) is not null && Row(many) is not null, 20);
            True(page.TreeIsOpen(docs) && vm.Folder is null, "▸ opens it; nothing else is opened");
            True(Row(Path.Combine(docs, ".藏")) is null, "a hidden folder: not without 隱藏的項目");
            Pump(() => (string?)Toggle(Path.Combine(docs, "空的")).Content == "", 20);
            True(!Toggle(Path.Combine(docs, "空的")).IsEnabled, "a folder with none inside loses its ▸");
            Toggle(many).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => S621Has(page, EN.More(Row(many)!.Name!)), 20);
            Eq(200, nav.Children.OfType<Button>().Count(b => b.Tag is string p && Path.GetDirectoryName(p) == many), "at most 200 at first");
            S621Click(page, EN.More(Row(many)!.Name!));
            Pump(() => nav.Children.OfType<Button>().Count(b => b.Tag is string p && Path.GetDirectoryName(p) == many) == 205, 20);
            True(!S621Has(page, EN.More(Row(many)!.Name!)), "顯示更多: the rest");
            vm.SetOption("hidden", true);
            Pump(() => Row(Path.Combine(docs, ".藏")) is not null, 20);
            vm.SetOption("hidden", false);
            Pump(() => Row(Path.Combine(docs, ".藏")) is null, 20);

            S621Go(vm, deep);
            Pump(() => Row(deep) is not null, 20);
            True(page.TreeIsOpen(a) && page.TreeIsOpen(Path.Combine(a, "乙")), "the way to the folder open is opened");
            True(Row(deep)!.Background is Avalonia.Media.ISolidColorBrush lit && Row(Path.Combine(docs, "空的"))!.Background is Avalonia.Media.ISolidColorBrush plain
                 && lit.Color != plain.Color, "and it is lit");

            Row(a)!.Focus();
            S621Key(Row(a)!, Avalonia.Input.Key.Left);
            Pump(() => !page.TreeIsOpen(a));
            True(Row(deep) is null, "← closes it");
            S621Key(Row(a)!, Avalonia.Input.Key.Right);
            Pump(() => page.TreeIsOpen(a) && Row(Path.Combine(a, "乙")) is not null, 20);
            S621Key(Row(a)!, Avalonia.Input.Key.Right);
            Pump(() => true);
            True(Row(Path.Combine(a, "乙"))!.IsFocused, "→ again: into it");
            S621Key(Row(Path.Combine(a, "乙"))!, Avalonia.Input.Key.Left);          // 乙 was opened on the way to 丙
            Pump(() => !page.TreeIsOpen(Path.Combine(a, "乙")));
            S621Key(Row(Path.Combine(a, "乙"))!, Avalonia.Input.Key.Left);
            Pump(() => true);
            True(Row(a)!.IsFocused, "← on a closed one: up");
            S621Key(Row(a)!, Avalonia.Input.Key.Down);
            True(Row(Path.Combine(a, "乙"))!.IsFocused, "↓");
            S621Key(Row(Path.Combine(a, "乙"))!, Avalonia.Input.Key.Up);
            True(Row(a)!.IsFocused, "↑");
            S621Key(Row(a)!, Avalonia.Input.Key.Enter);
            Pump(() => vm.Folder == a, 20);
            Eq(a, vm.Folder, "Enter opens it");
        }
        finally { S621Close(window, vm); }
    }

    /// <summary>T794 (H7 A): the left pane's menus: a pinned folder: 開啟, 在新視窗開啟, 取消釘選, 上移, 下移, 內容; a 常用資料夾: 開啟,
    /// 在新視窗開啟, 釘選, 從清單移除, 內容.</summary>
    private static void T794FolderMenus()
    {
        var w = S621Make("s683h-menus");
        var opened = new List<string>();
        var (window, vm, page) = S683hOpen(S683hVm(w, newWindow: opened.Add));
        try
        {
            S621Go(vm, w.Free);
            S621Go(vm, w.Places.Music);
            S621Go(vm, null);
            Pump(() => vm.Quick.Frequent.Count > 0 && S621Has(page, EN.NavRow("frequent", 0)));
            string Shape(ContextMenu m) => string.Join(" ", m.Items.OfType<Control>().Select(c => c is Separator ? "|" : ((MenuItem)c).Name!.Replace("Explorer_Menu_", "", StringComparison.Ordinal) + (c.IsEnabled ? "" : "-")));
            var pinned0 = Named<Button>(page, EN.NavRow("pinned", 0)).ContextMenu!;
            Eq("nav_open nav_window | nav_unpin nav_up- nav_down | nav_properties", Shape(pinned0), "the first pinned folder");
            string first = vm.Quick.Pinned[0], secondPinned = vm.Quick.Pinned[1];
            S683hClick(S683hIn(pinned0, "nav_down"));
            Pump(() => vm.Quick.Pinned[1] == first);
            Eq(secondPinned, vm.Quick.Pinned[0], "下移");
            var frequent = Named<Button>(page, EN.NavRow("frequent", 0));
            string path = (string)frequent.Tag!;
            Eq("nav_open nav_window | nav_pin nav_remove | nav_properties", Shape(frequent.ContextMenu!), "a 常用資料夾");
            S683hClick(S683hIn(frequent.ContextMenu!, "nav_window"));
            Eq(path, opened.Single(), "在新視窗開啟");
            S683hClick(S683hIn(frequent.ContextMenu!, "nav_properties"));
            Pump(() => vm.DetailsOpen && vm.PropertiesText?.Contains(path, StringComparison.Ordinal) == true, 20);
            S683hClick(S683hIn(Named<Button>(page, EN.NavRow("frequent", 0)).ContextMenu!, "nav_pin"));
            Pump(() => vm.Quick.IsPinned(path));
            var pinnedNow = Named<Button>(page, EN.NavRow("pinned", vm.Quick.Pinned.Count - 1));
            S683hClick(S683hIn(pinnedNow.ContextMenu!, "nav_unpin"));
            Pump(() => !vm.Quick.IsPinned(path));
            S683hClick(S683hIn(Named<Button>(page, EN.NavRow("pinned", 0)).ContextMenu!, "nav_open"));
            Pump(() => vm.Folder == vm.Quick.Pinned[0], 20);
            Eq(vm.Quick.Pinned[0], vm.Folder, "開啟");
        }
        finally { S621Close(window, vm); }
    }

    /// <summary>T795 (H8, H9 A): 複製路徑 ▸ 完整路徑, 只有名稱, 加引號的完整路徑, 所在資料夾的路徑 (one a line), Ctrl+Shift+C, said in the line that
    /// fades away; 在新視窗開啟 and 在終端機開啟 for a folder, and 在終端機開啟 on the empty part.</summary>
    private static void T795CopyTerminal()
    {
        var w = S621Make("s683h-copy");
        S621Write(Path.Combine(w.Free, "a.txt"));
        S621Write(Path.Combine(w.Free, "b c.txt"));
        string sub = Path.Combine(w.Free, "子");
        Directory.CreateDirectory(sub);
        var copied = new List<string>();
        var terminals = new List<string>();
        var windows = new List<string>();
        var (window, vm, page) = S683hOpen(S683hVm(w, newWindow: windows.Add, terminal: terminals.Add));
        page.CopyText = t => { copied.Add(t); return Task.CompletedTask; };
        try
        {
            S621Go(vm, w.Free);
            vm.Select(vm.Items.Where(i => !i.IsFolder));
            Pump(() => true);
            var menu = page.MenuFor(onItem: true);
            var copyPath = S683hIn(menu, "copy_path");
            Eq("copy_full copy_name copy_quoted copy_folder", string.Join(" ", copyPath.Items.OfType<MenuItem>().Select(m => m.Name!.Replace("Explorer_Menu_", "", StringComparison.Ordinal))), "four ways");
            Eq("Ctrl+Shift+C", S683hIn(menu, "copy_full").InputGesture?.ToString(), "with its key");
            string a = Path.Combine(w.Free, "a.txt"), bc = Path.Combine(w.Free, "b c.txt"), nl = Environment.NewLine;
            foreach (var (key, want) in new[] { ("copy_full", a + nl + bc), ("copy_name", "a.txt" + nl + "b c.txt"), ("copy_quoted", "\"" + a + "\"" + nl + "\"" + bc + "\""), ("copy_folder", w.Free + nl + w.Free) })
            {
                S683hClick(S683hIn(menu, key));
                Pump(() => copied.Count > 0);
                Eq(want, copied[^1], key);
            }
            Pump(() => page.Toast.Text is not null);
            Eq(vm.T("explorer.done.copied_path"), page.Toast.Text, "已複製路徑");
            copied.Clear();
            page.Focus();
            S621Key(page, Avalonia.Input.Key.C, KeyModifiers.Control | KeyModifiers.Shift);
            Pump(() => copied.Count == 1);
            Eq(a + nl + bc, copied[0], "Ctrl+Shift+C");

            vm.Select(vm.Items.Where(i => i.IsFolder));
            Pump(() => true);
            menu = page.MenuFor(onItem: true);
            S683hClick(S683hIn(menu, "new_window"));
            S683hClick(S683hIn(menu, "terminal"));
            Eq((sub, sub), (windows.Single(), terminals.Single()), "a folder: 在新視窗開啟, 在終端機開啟");
            vm.Select([]);
            Pump(() => true);
            S683hClick(S683hIn(page.MenuFor(onItem: false), "terminal"));
            Eq(w.Free, terminals[^1], "the empty part: 在終端機開啟 here");
        }
        finally { S621Close(window, vm); }
    }

    /// <summary>T796 (H9, H10 A): in the shell, 在終端機開啟 opens the 工作台 with the folder and its terminal; 問 AI attaches the files in
    /// Leaf Chat with a line in its box, nothing sent; a folder alone is not asked about; what could not be attached is said.</summary>
    private static void T796AskAiShell()
    {
        var (window, vm, view, w) = S683gShell("s683h-ask");
        try
        {
            S621Write(Path.Combine(w.Free, "a.txt"), "第一個檔案");
            S621Write(Path.Combine(w.Free, "b.md"), "# 第二個");
            File.WriteAllBytes(Path.Combine(w.Free, "big.txt"), new byte[3 << 20]);
            Directory.CreateDirectory(Path.Combine(w.Free, "子"));
            vm.Navigate(ShellViewModel.ExplorerKey);
            Pump(() => view.CurrentPage is ExplorerPage);
            var files = vm.Explorer!;
            S621Go(files, w.Free);
            files.Select(files.Items.Where(i => i.Name == "子"));
            Pump(() => true);
            var page = (ExplorerPage)view.CurrentPage!;
            True(!page.MenuFor(onItem: true).Items.OfType<MenuItem>().Any(m => m.Name == EN.MenuItem("ask_ai")), "a folder alone: no 問 AI");
            var t = files.AskAi();
            Pump(() => t.IsCompleted);
            Eq(vm.T("explorer.ask_ai.folder"), files.Message, "and if asked: select the files in it");

            files.Select(files.Items.Where(i => i.Name is "a.txt" or "b.md" or "子"));
            Pump(() => true);
            S683hClick(S683hIn(page.MenuFor(onItem: true), "ask_ai"));
            Pump(() => vm.CurrentKey == ShellViewModel.Home && vm.HomeChat.Pending.Count == 2, 20);
            Eq("a.txt,b.md", string.Join(",", vm.HomeChat.Pending.Select(p => p.Name)), "the files are attached (not the folder)");
            True(vm.HomeChat.Pending[0].Text.Contains("第一個檔案", StringComparison.Ordinal), "a text file is read");
            Pump(() => vm.HomeChat.Offered is null || vm.HomeChat.Offered == vm.T("explorer.ask_ai.text"));
            True(vm.HomeChat.Lines.Count == 0, "nothing is sent");
            Eq(string.Format(CultureInfo.CurrentCulture, vm.T("explorer.ask_ai.done"), 2), files.Message, "said");

            vm.Navigate(ShellViewModel.ExplorerKey);
            Pump(() => view.CurrentPage is ExplorerPage);
            files.Select(files.Items.Where(i => i.Name == "big.txt"));
            t = files.AskAi();
            Pump(() => t.IsCompleted, 20);
            True(files.MessageIsError && files.Message.Contains("big.txt", StringComparison.Ordinal) && files.Message.Contains(vm.T("chat.home.attach.toobig"), StringComparison.Ordinal),
                "too big: said why: " + files.Message);
            Eq(ShellViewModel.ExplorerKey, vm.CurrentKey, "nothing attached: Leaf Chat is not opened");

            files.Select([]);
            page = (ExplorerPage)view.CurrentPage!;
            S683hClick(S683hIn(page.MenuFor(onItem: false), "terminal"));
            Pump(() => view.CurrentPage is WorkbenchPage && vm.Workbench?.Root == w.Free, 30);
            True(vm.Workbench!.TerminalOpen, "在終端機開啟: the 工作台 with this folder, its terminal open");
        }
        finally { Close(window, vm); }
    }
}
