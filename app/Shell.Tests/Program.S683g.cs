using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Explorer;
using DuplexScanPDF.Shell.UI.Records;
using LeafStem.UI.Workbench;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.83g (spec _handoff/S6_83g_EXPLORER_WINDOWS_KEYS_SPEC_zh_TW.md, G1-G10 A): Ctrl+N opens more windows, a box drawn with the
/// mouse selects, the standard keys on every page, 取消復原 (Ctrl+Y), and the line that fades away.</summary>
internal static partial class Program
{
    /// <summary>The shell with a pretend PC for the 檔案總管 (never the person's folders) and its own 資源回收筒.</summary>
    private static (Window Window, ShellViewModel Vm, ShellView View, S621World W) S683gShell(string name)
    {
        var w = S621Make(name);
        var s = Services(NotesEnv([], out _), NewDir(name + "-shell"), records: new DuplexScanPDF.Shell.UI.Records.AppRecords(NewDir(name + "-records"), () => 1_700_000_000));
        var (window, vm, view) = Open(new ShellServices
        {
            Records = s.Records, OpenInSystem = s.OpenInSystem, Notes = s.Notes, Camera = s.Camera, RestoreCameraTempRoot = s.RestoreCameraTempRoot,
            Settings = s.Settings, LocateAlgo = s.LocateAlgo, AlgoSessionBase = s.AlgoSessionBase, AlgoStartDelay = null,
            HandwritingUserData = s.HandwritingUserData, CreateNotes = s.CreateNotes, EngineStatus = s.EngineStatus, TempRoot = NewDir(name + "-temp"),
            ExplorerPlaces = w.Places, ExplorerData = w.Data, RecycleBin = w.Bin, StemData = Path.Combine(NewDir(name + "-stem"), "stem"),
            WorkbenchEngine = () => null,          // never the installed PDF engine
        });
        return (window, vm, view, w);
    }

    private static void S683gKey(Window window, PhysicalKey key, RawInputModifiers mods = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, mods);
        if (window.IsVisible) window.KeyReleaseQwerty(key, mods);          // Ctrl+W closed it
        Pump(() => true);
    }

    /// <summary>T784 (G1 A): Ctrl+N opens one more window of the page shown: the 檔案總管 in the same folder (its own way after that), another
    /// 歷史, another 工作台 (as many as wanted, each with its own PDF engine folder, Ctrl+N in it too); a page that can only be one opens a new
    /// 檔案總管 and says why in it; Ctrl+W closes such a window; closing the main window closes them all; F1 lists Ctrl+N.</summary>
    private static void T784NewWindows()
    {
        var (window, vm, view, w) = S683gShell("s683g-windows");
        try
        {
            string sub = Path.Combine(w.Free, "子資料夾");
            Directory.CreateDirectory(sub);
            S621Write(Path.Combine(w.Free, "a.txt"));
            True(vm.Actions.All.Single(a => a.Id == "window.new").Keys.SequenceEqual(["Ctrl+N"]), "快捷鍵 (F1) lists Ctrl+N");

            vm.Navigate(ShellViewModel.ExplorerKey);
            Pump(() => view.CurrentPage is ExplorerPage);
            S621Go(vm.Explorer!, w.Free);
            S683gKey(window, PhysicalKey.N, RawInputModifiers.Control);
            Pump(() => view.OtherWindows.Count == 1 && ShellView.PageOf(view.OtherWindows[0]) is ExplorerPage { IsVisible: true });
            var first = view.OtherWindows[0];
            var other = ((ExplorerPage)ShellView.PageOf(first)!).ViewModel;
            True(!ReferenceEquals(other, vm.Explorer), "a 檔案總管 of its own");
            Pump(() => other.Folder == w.Free && other.Items.Count == 2);
            Eq(w.Free, other.Folder, "in the same folder");
            True(first.Title!.StartsWith(vm.T("window.explorer") + " - ", StringComparison.Ordinal) && first.IsVisible, "its name: " + first.Title);
            S621Go(other, sub);
            Eq((w.Free, sub), (vm.Explorer!.Folder, other.Folder), "each window goes its own way");

            S683gKey(first, PhysicalKey.N, RawInputModifiers.Control);
            Pump(() => view.OtherWindows.Count == 2);
            var second = view.OtherWindows[1];
            var third = ((ExplorerPage)ShellView.PageOf(second)!).ViewModel;
            Pump(() => third.Folder == sub);
            Eq(sub, third.Folder, "Ctrl+N in it: one more in its folder");
            S683gKey(second, PhysicalKey.W, RawInputModifiers.Control);
            Pump(() => view.OtherWindows.Count == 1);
            True(!second.IsVisible && view.OtherWindows[0] == first, "Ctrl+W closes that window only");

            vm.Navigate(ShellViewModel.HistoryKey);
            Pump(() => view.CurrentPage is HistoryPage);
            S683gKey(window, PhysicalKey.N, RawInputModifiers.Control);
            Pump(() => view.OtherWindows.Count == 2);
            True(ShellView.PageOf(view.OtherWindows[1]) is HistoryPage hp && !ReferenceEquals(hp.ViewModel, vm.History), "歷史: another 歷史");
            Eq(vm.T("window.history") + " - " + vm.T("app.title"), view.OtherWindows[1].Title, "its name");

            vm.Navigate(ShellViewModel.WorkbenchKey);
            Pump(() => view.CurrentPage is WorkbenchPage);
            S683gKey(window, PhysicalKey.N, RawInputModifiers.Control);
            Pump(() => view.WorkbenchWindows.Count == 1 && view.WorkbenchWindows[0].IsVisible);
            S683gKey(window, PhysicalKey.N, RawInputModifiers.Control);
            Pump(() => view.WorkbenchWindows.Count == 2);
            var benches = view.WorkbenchWindows.ToList();
            True(benches.Select(b => (int)b.Tag!).SequenceEqual([2, 3]) && !ReferenceEquals(benches[0].Vm, benches[1].Vm), "工作台: more than one, each its own (engine-wb2, engine-wb3)");
            True(benches.All(b => b.Vm.Services.OpenWindow is not null), "each can open more");
            True(ReferenceEquals(benches[0].Vm.Settings, vm.Workbench!.Settings), "one set of last folders");
            S683gKey(benches[1], PhysicalKey.N, RawInputModifiers.Control);
            Pump(() => view.WorkbenchWindows.Count == 3);
            True((int)view.WorkbenchWindows[2].Tag! == 4, "Ctrl+N in a 工作台 window: one more");
            benches[0].Close();
            Pump(() => view.WorkbenchWindows.Count == 2);
            S683gKey(window, PhysicalKey.N, RawInputModifiers.Control);
            Pump(() => view.WorkbenchWindows.Count == 3);
            True(view.WorkbenchWindows.Select(b => (int)b.Tag!).Order().SequenceEqual([2, 3, 4]), "a closed window's number is used again");

            foreach (string only in new[] { ShellViewModel.Home, ShellViewModel.SettingsKey })
            {
                vm.Navigate(only);
                Pump(() => vm.CurrentKey == only);
                int before = view.OtherWindows.Count;
                S683gKey(window, PhysicalKey.N, RawInputModifiers.Control);
                Pump(() => view.OtherWindows.Count == before + 1);
                var made = view.OtherWindows[^1];
                True(ShellView.PageOf(made) is ExplorerPage, only + ": a new 檔案總管");
                Pump(() => ((ExplorerPage)ShellView.PageOf(made)!).ViewModel.Folder == w.Free);
                Eq(string.Format(System.Globalization.CultureInfo.CurrentCulture, vm.T("window.only_one"), vm.CurrentItem.Label), view.ToastOf(made)!.Text, only + ": it says why, in the new window");
            }
        }
        finally
        {
            var all = view.OtherWindows.Concat(view.WorkbenchWindows).ToList();
            Close(window, vm);
            Pump(() => all.All(x => !x.IsVisible));
            True(all.Count > 0 && all.All(x => !x.IsVisible) && view.OtherWindows.Count == 0 && view.WorkbenchWindows.Count == 0, "closing the main window closes them all");
        }
    }

    private static (Window Window, ExplorerViewModel Vm, ExplorerPage Page, S621World W) S683gExplorer(string name, int files)
    {
        var w = S621Make(name);
        for (int i = 0; i < files; i++) S621Write(Path.Combine(w.Free, $"f{i:00}.txt"));
        var (window, vm, page) = S621Open(w);
        S621Go(vm, w.Free);
        Pump(() => vm.Items.Count == files && page.ShownList.GetRealizedContainers().Any(), 30);
        Pump(() => true);
        return (window, vm, page, w);
    }

    private static Rect S683gRow(ExplorerPage page, int index)
    {
        var list = page.ShownList;
        var c = list.GetRealizedContainers().First(x => x.DataContext is ExplorerItem item && item.Name == $"f{index:00}.txt");
        return new Rect(c.TranslatePoint(default, list)!.Value, c.Bounds.Size);
    }

    private static string S683gChosen(ExplorerViewModel vm) => string.Join(" ", vm.Selected.Select(s => Path.GetFileNameWithoutExtension(s.Name)));

    /// <summary>T785 (G2 A): a box drawn on the empty part selects what it touches; Ctrl adds; a click there selects nothing (Ctrl keeps);
    /// in 詳細資料 a box may begin on a row's blank part (a click there chooses the row), never on its name; the box is seen while drawn;
    /// in the icon views it selects cards; beyond the edge the list scrolls; a real mouse does the same.</summary>
    private static void T785Box()
    {
        var (window, vm, page, _) = S683gExplorer("s683g-box", 6);
        try
        {
            var list = page.ShownList;
            Eq(EP683g.List, list.Name, "詳細資料 first");
            var empty = new Point(list.Bounds.Width - 30, list.Bounds.Height - 12);
            var r1 = S683gRow(page, 1);
            True(empty.Y > S683gRow(page, 5).Bottom + 4, "there is room under the rows");
            page.BoxForTest(empty, new Point(r1.X + 40, r1.Center.Y), end: false);
            True(page.Marquee.IsVisible && page.Marquee.Height > r1.Height, "the box is seen while it is drawn");
            page.EndBoxForTest();
            True(!page.Marquee.IsVisible, "and goes");
            Eq("f01 f02 f03 f04 f05", S683gChosen(vm), "what it touched");

            vm.Select([vm.Items[0]]);
            var r4 = S683gRow(page, 4);
            page.BoxForTest(empty, new Point(r4.X + 40, r4.Center.Y), KeyModifiers.Control);
            Eq("f00 f04 f05", S683gChosen(vm), "Ctrl: added");
            page.BoxForTest(empty, empty, KeyModifiers.Control);
            Eq("f00 f04 f05", S683gChosen(vm), "a Ctrl click on the empty part keeps them");
            page.BoxForTest(empty, empty);
            Eq("", S683gChosen(vm), "a click on the empty part selects nothing");

            var r2 = S683gRow(page, 2);
            var blank = new Point(r2.X + r2.Width * 0.45, r2.Center.Y);
            page.BoxForTest(blank, blank);
            Eq("f02", S683gChosen(vm), "a click on a row's blank part chooses the row");
            var r3 = S683gRow(page, 3);
            page.BoxForTest(blank, new Point(blank.X + 20, r3.Center.Y));
            Eq("f02 f03", S683gChosen(vm), "a box may begin there");

            // a real mouse: from the empty part up to the second row
            var at = list.TranslatePoint(empty, window)!.Value;
            var to = list.TranslatePoint(new Point(r1.X + 60, r1.Center.Y), window)!.Value;
            window.MouseDown(at, MouseButton.Left);
            window.MouseMove(new Point(at.X - 10, (at.Y + to.Y) / 2));
            window.MouseMove(to);
            Pump(() => true);
            True(page.Marquee.IsVisible, "the mouse draws it");
            window.MouseUp(to, MouseButton.Left);
            Pump(() => true);
            Eq("f01 f02 f03 f04 f05", S683gChosen(vm), "the mouse's box");
            True(!page.Marquee.IsVisible, "gone when the button comes up");
            // a press on a name drags (no box)
            var name = list.GetRealizedContainers().First(x => x.DataContext is ExplorerItem { Name: "f00.txt" }).GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "f00.txt");
            var onName = name.TranslatePoint(new Point(4, name.Bounds.Height / 2), window)!.Value;
            window.MouseDown(onName, MouseButton.Left);
            window.MouseMove(new Point(onName.X, onName.Y + 60));
            Pump(() => true);
            True(page.Dragging && !page.Marquee.IsVisible, "a press on a name drags it");
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            window.MouseUp(onName, MouseButton.Left);
            Pump(() => true);

            foreach (string mode in new[] { "icons", "medium", "small" })
            {
                vm.SetViewMode(mode);
                Pump(() => page.ShownList.Name == EP683g.Icons && page.ShownList.GetVisualDescendants().OfType<Border>().Where(b => b.Tag is ExplorerItem).Select(b => b.Tag).Distinct().Count() == 6, 30);
                Pump(() => true);
                var cards = page.ShownList.GetVisualDescendants().OfType<Border>().Where(b => b.Tag is ExplorerItem).GroupBy(b => ((ExplorerItem)b.Tag!).Name).ToDictionary(g => g.Key, g => g.First());
                Rect Card(string n) => new(cards[n].TranslatePoint(default, page.ShownList)!.Value, cards[n].Bounds.Size);
                var a = Card("f00.txt");
                var b = Card("f01.txt");
                vm.Select([]);
                page.BoxForTest(new Point(page.ShownList.Bounds.Width - 4, page.ShownList.Bounds.Height - 4), new Point(a.Center.X, a.Center.Y));
                True(vm.Selected.Any(s => s.Name == "f00.txt") && vm.Selected.Any(s => s.Name == "f01.txt") && b.Width > 0, mode + ": a box over cards selects them: " + S683gChosen(vm));
            }
        }
        finally { S621Close(window, vm); }

        var (w2, vm2, page2, _) = S683gExplorer("s683g-box-scroll", 80);
        try
        {
            var list = page2.ShownList;
            var r0 = S683gRow(page2, 0);
            var blank = new Point(r0.X + r0.Width * 0.45, r0.Center.Y);
            page2.BoxForTest(blank, new Point(blank.X, list.Bounds.Height + 40), end: false);
            True(page2.BoxScrolling, "beyond the bottom: it scrolls by itself");
            var sv = list.GetVisualDescendants().OfType<ScrollViewer>().First();
            for (int i = 0; i < 40 && !(sv.Offset.Y > 200 && vm2.Selected.Count > 30); i++)
            {
                page2.ScrollBoxForTest();
                Pump(() => true);
            }
            True(sv.Offset.Y > 200 && vm2.Selected.Count > 30, $"it scrolled ({sv.Offset.Y}) and chose more ({vm2.Selected.Count})");
            True(vm2.Selected[0].Name == "f00.txt", "from the first row on");
            page2.EndBoxForTest();
            True(!page2.BoxScrolling, "and stops with the box");
        }
        finally { S621Close(w2, vm2); }
    }

    /// <summary>T786 (G3 A): the standard keys: 歷史 copies the path (Ctrl+C), removes the record (Del), reads again (F5) and finds (Ctrl+F);
    /// a page without them says so in the line that fades away; in a text box the box keeps its own use; Ctrl+W on the main window says how
    /// to close it; Esc says nothing; the keys are in 快捷鍵 (F1); the notes page reads again and finds.</summary>
    private static void T786StandardKeys()
    {
        var (window, vm, view, w) = S683gShell("s683g-keys");
        try
        {
            string file = Path.Combine(w.Free, "紀錄.pdf");
            S621Write(file);
            vm.Records!.History.Add("export", file, 1, 1, "collection", AppInfo.ProductVersion, 1_700_000_000);
            True(vm.Actions.All.All(a => !a.Id.StartsWith("keys.", StringComparison.Ordinal)), "not among the actions (a key is one action's)");
            foreach (var (key, keys) in StandardKeys.All)
                True(view.SheetActions().Any(a => a.Place == "" && a.Own && a.Keys.SequenceEqual([keys]) && a.Title == vm.T(StandardKeys.TextKey(key))), "快捷鍵 lists " + keys);

            vm.Navigate(ShellViewModel.HistoryKey);
            Pump(() => view.CurrentPage is HistoryPage p && p.ViewModel.Rows.Count == 1);
            var page = (HistoryPage)view.CurrentPage!;
            var copied = new List<string>();
            page.CopyText = text => { copied.Add(text); return Task.CompletedTask; };
            S683gKey(window, PhysicalKey.C, RawInputModifiers.Control);
            Eq(vm.T("history.pick_first"), view.ToastText, "nothing chosen: it says so");
            page.ViewModel.Selected = page.ViewModel.Rows[0];
            Pump(() => true);
            S683gKey(window, PhysicalKey.C, RawInputModifiers.Control);
            Eq(file, copied.SingleOrDefault(), "Ctrl+C: the path");
            Eq(vm.T("history.copied"), view.ToastText, "and says so");
            S683gKey(window, PhysicalKey.F, RawInputModifiers.Control);
            Pump(() => Named<TextBox>(page, HistoryPage.Names.Search).IsFocused);
            True(Named<TextBox>(page, HistoryPage.Names.Search).IsFocused, "Ctrl+F: the search box");
            S683gKey(window, PhysicalKey.Delete);
            Eq(1, page.ViewModel.Rows.Count, "Del in the search box is the box's");
            S683gKey(window, PhysicalKey.A, RawInputModifiers.Control);
            Eq(vm.T("history.copied"), view.ToastText, "Ctrl+A in the box is the box's: nothing said");
            view.Focusable = true;
            view.Focus();
            Pump(() => true);
            vm.Records.History.Add("export", file + ".2", 1, 1, "collection", AppInfo.ProductVersion, 1_700_000_001);
            S683gKey(window, PhysicalKey.F5);
            Pump(() => page.ViewModel.Rows.Count == 2);
            Eq(2, page.ViewModel.Rows.Count, "F5: read again");
            page.ViewModel.Selected = page.ViewModel.Rows.First(r => r.Item.Path == file);
            S683gKey(window, PhysicalKey.Delete);
            Pump(() => page.ViewModel.Rows.Count == 1);
            True(page.ViewModel.Rows.Single().Item.Path != file && File.Exists(file), "Del: the record goes, not the file");
            Eq(vm.T("history.removed"), view.ToastText, "and says so");
            S683gKey(window, PhysicalKey.V, RawInputModifiers.Control);
            Eq(string.Format(System.Globalization.CultureInfo.CurrentCulture, vm.T("keys.not_here"), "Ctrl+V"), view.ToastText, "what the page cannot do: said");
            S683gKey(window, PhysicalKey.W, RawInputModifiers.Control);
            Eq(vm.T("keys.close_main"), view.ToastText, "Ctrl+W on the main window: how to close it");
            True(window.IsVisible, "and it stays");
            view.Toast!.Hide();
            S683gKey(window, PhysicalKey.Escape);
            Eq(null, view.ToastText, "Esc says nothing");

            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => vm.CurrentKey == ShellViewModel.SettingsKey);
            view.Focus();
            S683gKey(window, PhysicalKey.F2);
            Eq(string.Format(System.Globalization.CultureInfo.CurrentCulture, vm.T("keys.not_here"), "F2"), view.ToastText, "設定 has no F2");

            vm.Navigate(ShellViewModel.NotesKey);
            Pump(() => vm.Notes is not null && ReferenceEquals(view.CurrentPage, vm.NotesView));
            view.Toast.Hide();
            vm.Notes!.IsSearchOpen = false;
            view.Focus();
            S683gKey(window, PhysicalKey.F, RawInputModifiers.Control);
            True(vm.Notes.IsSearchOpen, "筆記: Ctrl+F opens its search");
            S683gKey(window, PhysicalKey.F5);
            Eq(null, view.ToastText, "筆記: F5 reads again, nothing said");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T787 (G4 A): 取消復原 (Ctrl+Y) does again what 復原 turned back (a name, a move); after a new change there is nothing to do
    /// again; what 復原 put in the 資源回收筒 is not done again (it says so); what was changed since is left; ⋯ has it.</summary>
    private static void T787Redo()
    {
        var w = S621Make("s683g-redo");
        var (window, vm, page) = S621Open(w);
        try
        {
            string a = Path.Combine(w.Free, "a.txt"), box = Path.Combine(w.Free, "box");
            S621Write(a, "aaa");
            Directory.CreateDirectory(box);
            S621Go(vm, w.Free);
            S683eAllow(vm);
            Pump(() => vm.Items.Count == 2);
            True(!vm.CanRedo, "nothing to do again at first");
            vm.Select([vm.Items.First(i => i.Name == "a.txt")]);
            vm.StartRename();
            S683eWait(vm, vm.Rename("b.txt"));
            string b = Path.Combine(w.Free, "b.txt");
            S683eWait(vm, vm.Undo());
            True(File.Exists(a) && !File.Exists(b) && vm.CanRedo && !vm.CanUndo, "復原: back to a.txt; it can be done again");
            S621Key(page, Avalonia.Input.Key.Y, KeyModifiers.Control);
            Pump(() => File.Exists(b) && vm.Working == 0);
            True(File.Exists(b) && !File.Exists(a) && !vm.CanRedo && vm.CanUndo, "Ctrl+Y: b.txt again, and 復原 can turn it back again");
            Eq(string.Format(System.Globalization.CultureInfo.CurrentCulture, vm.T("explorer.done.redone"), 1), vm.Message, "it says so");
            Eq(vm.Message, page.Toast.Text, "in the line that fades away too");
            S683eWait(vm, vm.Undo());
            True(File.Exists(a), "復原 once more");

            // a move, done again
            vm.Select([vm.Items.First(i => i.Name == "a.txt")]);
            S683eWait(vm, page.DropForTest([vm.Selected[0]], box, copy: false));
            S683eWait(vm, vm.Undo());
            True(File.Exists(a), "the move undone");
            S683eWait(vm, vm.Redo());
            True(File.Exists(Path.Combine(box, "a.txt")) && !File.Exists(a), "and done again");
            S683eWait(vm, vm.Undo());
            True(File.Exists(a), "the move undone again");

            // a new change: nothing to do again
            vm.Select([vm.Items.First(i => i.Name == "a.txt")]);
            vm.StartRename();
            S683eWait(vm, vm.Rename("c.txt"));
            S683eWait(vm, vm.Undo());
            True(vm.CanRedo, "復原 again");
            S683eWait(vm, vm.NewFolder());
            vm.Escape();
            True(!vm.CanRedo, "a new change: nothing to do again");

            // changed since: left alone
            vm.Select([vm.Items.First(i => i.Name == "a.txt")]);
            vm.StartRename();
            S683eWait(vm, vm.Rename("d.txt"));
            S683eWait(vm, vm.Undo());
            File.WriteAllText(a, "changed meanwhile");
            S683eWait(vm, vm.Redo());
            True(File.Exists(a) && !File.Exists(Path.Combine(w.Free, "d.txt")), "changed since: not done again");
            True(vm.MessageIsError, "and it says why");

            // what 復原 put in the 資源回收筒
            vm.Select([vm.Items.First(i => i.Name == "a.txt")]);
            S683eWait(vm, page.DropForTest([vm.Selected[0]], box, copy: true));          // not the clipboard: never the person's
            S683eWait(vm, vm.Undo());
            True(vm.CanRedo, "a copy undone");
            S683eWait(vm, vm.Redo());
            Eq(vm.T("explorer.redo.recycled"), vm.Message, "it is in the 資源回收筒: said so");
            S683eWait(vm, vm.Redo());
            Eq(vm.T("explorer.redo.nothing"), vm.Message, "nothing more");

            True(!S683fMore(page, "redo").IsEnabled, "⋯ has 取消復原, greyed when there is nothing to do again");
        }
        finally { S621Close(window, vm); }
    }

    /// <summary>T788 (G7 A): the line that fades away: about two seconds, then it fades (an opacity change, not a jump); an error stays about five
    /// seconds, in the warning colours, and not while the mouse is on it; with 減少動態效果 nothing fades; the 檔案總管 says 已複製 there; the
    /// shell's own notices fade too.</summary>
    private static void T788Toast()
    {
        bool reduced = false;
        var prefs = new UiPrefs(null, () => reduced);
        var toast = new FadeToast("T", prefs);
        var window = new Window { Width = 600, Height = 400, Content = new Panel { Children = { toast } } };
        window.Show();
        try
        {
            var shown = System.Diagnostics.Stopwatch.StartNew();
            toast.Show("已複製 3 個項目");
            Pump(() => true);
            True(toast.IsVisible && toast.Transitions?.Count == 1 && !toast.IsError && !toast.IsHitTestVisible, "shown; it fades; the mouse goes through it");
            Pump(() => toast.Opacity == 1);
            True(toast.Opacity == 1, "faded in");
            Pump(() => toast.Text is null, 6);
            True(shown.ElapsedMilliseconds is >= FadeToast.ShortMs and < FadeToast.ShortMs + 1500, "gone after about two seconds: " + shown.ElapsedMilliseconds);

            shown.Restart();
            toast.Show("不能貼上", error: true);
            True(toast.IsError && toast.IsHitTestVisible, "an error: in the warning colours, the mouse can rest on it");
            Pump(() => shown.ElapsedMilliseconds > FadeToast.ShortMs + 500);
            Eq("不能貼上", toast.Text, "still there after two seconds");
            Pump(() => toast.Text is null, 8);
            True(shown.ElapsedMilliseconds >= FadeToast.ErrorMs, "an error stays about five seconds: " + shown.ElapsedMilliseconds);

            toast.Show("一", ms: 3000);
            toast.Show("二", ms: 300);
            Pump(() => toast.Text is null, 4);
            Eq(null, toast.Text, "the later one counts");

            reduced = true;
            toast.Show("沒有動畫");
            True(!toast.Fades && toast.Transitions is null, "減少動態效果: no fading");
            Pump(() => toast.Text is null, 4);
        }
        finally { window.Close(); }

        var w = S621Make("s683g-toast");
        var (ew, vm, page) = S621Open(w);
        try
        {
            S621Write(Path.Combine(w.Free, "a.txt"));
            S621Go(vm, w.Free);
            S683eAllow(vm);
            Pump(() => vm.Items.Count == 1);
            vm.Select([vm.Items[0]]);
            vm.StartRename();
            S683eWait(vm, vm.Rename("b.txt"));
            Pump(() => page.Toast.Text is not null);
            Eq(vm.Message, page.Toast.Text, "the 檔案總管 says what it did in it (and keeps it in its line): " + vm.Message);
            True(page.Toast.IsVisible && Named<Border>(page, EP683g.Toast) == page.Toast, "inside the page (also in another window)");
        }
        finally { S621Close(ew, vm); }

        var (sw, svm, view, _) = S683gShell("s683g-toast-shell");
        try
        {
            view.ShowToast("通知", 400);
            Eq("通知", view.ToastText, "the shell's notice");
            True(view.Toast!.Transitions?.Count == 1, "fades too");
            Pump(() => view.ToastText is null, 3);
        }
        finally { Close(sw, svm); }
    }
}

/// <summary>The 檔案總管's names used here.</summary>
internal static class EP683g
{
    public const string List = ExplorerPage.Names.List, Icons = ExplorerPage.Names.Icons, Toast = ExplorerPage.Names.Toast;
}
