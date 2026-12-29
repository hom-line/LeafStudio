using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI.Explorer;
using EP = DuplexScanPDF.Shell.UI.Explorer.ExplorerPage.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>V1.0.0 X3 and X4 (spec _handoff/V100_X3X4_SPEC_zh_TW.md, the user 2026-12-29 「全部 A」).</summary>
internal static partial class Program
{
    private static Grid V100Row(ExplorerPage page, string name)
    {
        Pump(() => page.GetVisualDescendants().OfType<Grid>().Any(g => g.Tag is ExplorerItem i && i.Name == name));
        return page.GetVisualDescendants().OfType<Grid>().First(g => g.Tag is ExplorerItem i && i.Name == name);
    }

    /// <summary>T1300 (X3 A): a drag held over a folder it can go into opens it after 700 ms and goes on inside it; not before,
    /// not over a folder it cannot go into, not once Esc ends it; another folder starts the wait again; the address's folders
    /// and the left pane's open too; opening moves nothing. With a real mouse: held over 報告 it opens, the drag goes on to
    /// 內 inside it, and the drop there moves the file.</summary>
    private static void T1300SpringFolders()
    {
        var w = S621Make("v100-spring");
        File.WriteAllText(Path.Combine(w.Free, "a.txt"), "a");
        string report = Path.Combine(w.Free, "報告"), inner = Path.Combine(report, "內"), other = Path.Combine(w.Free, "其他");
        Directory.CreateDirectory(inner);
        Directory.CreateDirectory(other);
        var (vm, _, _, _) = S683eVm(w);
        var page = new ExplorerPage(vm);
        var window = new Window { Width = 1280, Height = 820, Content = page };
        window.Show();
        try
        {
            S621Go(vm, w.Free);
            S683eAllow(vm);
            var a = S683eItem(vm, "a.txt");
            Eq(700.0, ExplorerPage.SpringDelay.TotalMilliseconds, "700 ms (X3-1 A)");

            page.SpringOverForTest([a], V100Row(page, "報告"), ctrl: false);
            Eq(report, page.SpringPending, "held over 報告: it waits to open 報告");
            Eq(ExplorerPage.SpringDelay, page.SpringInterval, "for 700 ms");
            Eq(w.Free, vm.Folder, "not open before the wait is over");
            page.SpringOverForTest([a], V100Row(page, "其他"), ctrl: false);
            Eq(other, page.SpringPending, "another folder: the wait is for that one");
            page.SpringOverForTest([S683eItem(vm, "報告")], V100Row(page, "報告"), ctrl: false);
            Eq(null, page.SpringPending, "a folder it cannot go into (itself) never opens");
            page.SpringOverForTest([a], V100Row(page, "報告"), ctrl: false);
            S621Key(page, Avalonia.Input.Key.Escape);
            Eq(null, page.SpringPending, "Esc: nothing waits");
            False(page.Dragging, "and the drag is over");
            Eq(w.Free, vm.Folder, "still here");

            page.SpringOverForTest([a], V100Row(page, "報告"), ctrl: false);
            page.SpringElapseForTest();
            Pump(() => vm.Folder == report && !vm.Loading);
            Eq(report, vm.Folder, "the wait is over: 報告 is open");
            True(page.Dragging, "and the drag goes on");
            Eq(null, page.DragLit, "the light went with the old row");
            True(vm.CanBack, "返回 goes to where it began");
            True(File.Exists(Path.Combine(w.Free, "a.txt")) && !File.Exists(Path.Combine(report, "a.txt")), "opening moved nothing");
            page.SpringOverForTest([a], V100Row(page, "內"), ctrl: false);
            page.SpringElapseForTest();
            Pump(() => vm.Folder == inner && !vm.Loading);
            Eq(inner, vm.Folder, "and on, one folder deeper");

            var crumb = Named<StackPanel>(page, EP.Crumbs).Children.OfType<Button>().First(b => string.Equals(b.Tag as string, w.Free, StringComparison.OrdinalIgnoreCase));
            page.SpringOverForTest([a], crumb, ctrl: false);
            Eq(null, page.SpringPending, "the address's folder it is in already: a move there does nothing, so it does not open");
            page.SpringOverForTest([a], crumb, ctrl: true);
            Eq(w.Free, page.SpringPending, "with Ctrl (a copy) it opens");
            page.SpringElapseForTest();
            Pump(() => vm.Folder == w.Free && !vm.Loading);
            Eq(w.Free, vm.Folder, "the address's folders open (X3-2 A)");
            var left = Named<StackPanel>(page, EP.Nav).GetVisualDescendants().OfType<Control>()
                .First(c => page.DropFolderOf(c) is { } f && !string.Equals(f, w.Free, StringComparison.OrdinalIgnoreCase) && page.CanDropOn([a], f, true));
            page.SpringOverForTest([a], left, ctrl: true);
            Eq(page.DropFolderOf(left), page.SpringPending, "so do the left pane's (X3-2 A)");
            page.CancelDrag();
            Eq(null, page.SpringPending, "the drag over: nothing waits");
            S621Go(vm, w.Free);

            // a real mouse, with real waiting: the row it was pressed on goes away, the drag goes on all the same
            Pump(() => true);
            var name = V100Row(page, "a.txt").GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "a.txt");
            var on = name.TranslatePoint(new Point(4, name.Bounds.Height / 2), window)!.Value;          // a press on a name drags (S6.83g)
            var row = V100Row(page, "報告");
            var over = row.TranslatePoint(new Point(row.Bounds.Width / 3, row.Bounds.Height / 2), window)!.Value;
            window.MouseDown(on, MouseButton.Left);
            window.MouseMove(new Point(on.X, on.Y + 20));
            window.MouseMove(over);
            Pump(() => true);
            True(page.Dragging, "a real drag");
            Eq(report, page.SpringPending, "held over 報告");
            Pump(() => vm.Folder == report && !vm.Loading, 10);
            Eq(report, vm.Folder, "it opened by itself");
            var into = V100Row(page, "內");
            var at = into.TranslatePoint(new Point(into.Bounds.Width / 3, into.Bounds.Height / 2), window)!.Value;
            window.MouseMove(new Point(at.X, at.Y - 2));
            window.MouseMove(at);
            Pump(() => true);
            True(page.Dragging && ReferenceEquals(page.DragLit, into), "the drag goes on in the opened folder: 內 lights up");
            window.MouseUp(at, MouseButton.Left);
            Pump(() => File.Exists(Path.Combine(inner, "a.txt")) && vm.Working == 0, 20);
            True(File.Exists(Path.Combine(inner, "a.txt")) && !File.Exists(Path.Combine(w.Free, "a.txt")), "dropped on 內: moved there");
            False(page.Dragging, "and the drag is over");
        }
        finally
        {
            window.Close();
            vm.Dispose();
        }
    }

    /// <summary>T1301 (X4 A): each drive of 本機 has a thin bar under its name, used of all; only numbers when the pointer rests
    /// on it ("312 GB / 430 GB"); the warning colour below 10 % free; read away from the screen, and the left pane is there
    /// before a slow drive answers; a drive that does not answer has no bar and its row stays; the real reading agrees with
    /// DriveInfo.</summary>
    private static void T1301DriveSpace()
    {
        const long G = 1L << 30;
        var w = S621Make("v100-space");
        Eq("312 GB / 430 GB", ExplorerPage.SpaceText((430 * G, 118 * G)), "numbers only (X4-2 A)");
        True(ExplorerPage.SpaceLow((1000 * G, 99 * G)) && !ExplorerPage.SpaceLow((1000 * G, 100 * G)), "below 10 % free is low (X4-3 A)");

        var (vm, _, _, _) = S683eVm(w);
        var drives = vm.Drives.Select(d => d.Root).ToList();
        True(drives.Count > 0, "this machine has a drive to show");
        vm.SpaceWait = TimeSpan.FromSeconds(30);          // the test holds the drives back itself
        using var gate = new ManualResetEventSlim(false);
        var onScreen = new List<bool>();
        vm.ReadSpace = root =>
        {
            lock (onScreen) onScreen.Add(Dispatcher.UIThread.CheckAccess());
            gate.Wait(TimeSpan.FromSeconds(20));
            int i = drives.IndexOf(root);
            return i == 0 ? (430 * G, 118 * G) : i == 1 ? (1000 * G, 50 * G) : null;
        };
        var page = new ExplorerPage(vm);
        var window = new Window { Width = 1280, Height = 820, Content = page };
        window.Show();
        try
        {
            S621Go(vm, w.Free);
            Border Bar(int i) => page.GetVisualDescendants().OfType<Border>().First(b => b.Name == ExplorerPage.SpaceNames.Bar(i));
            Button Row(int i) => page.GetVisualDescendants().OfType<Button>().First(b => b.Name == EP.NavRow("drive", i));
            Pump(() => page.GetVisualDescendants().OfType<Border>().Count(b => b.Name is { } n && n.EndsWith("_Space", StringComparison.Ordinal)) == drives.Count);
            True(Enumerable.Range(0, drives.Count).All(i => Row(i).IsVisible && !Bar(i).IsVisible), "the left pane is there while the drives have not answered (X4-4 A)");
            gate.Set();
            Wait(vm.SpaceReadsForTest, 20);
            Pump(() => Bar(0).IsVisible);
            lock (onScreen) True(onScreen.Count > 0 && onScreen.All(x => !x), "the drives are read away from the screen's thread");
            Eq("312 GB / 430 GB", ToolTip.GetTip(Row(0)) as string, "the numbers when the pointer rests on it");
            Pump(() => Bar(0).Bounds.Width > 0);
            True(Bar(0).Bounds.Width >= Row(0).Bounds.Width / 2, $"the bar spans the row, not only the name (bar {Bar(0).Bounds.Width:0}, row {Row(0).Bounds.Width:0})");
            var fill = (Border)((Grid)Bar(0).Child!).Children[0];
            Eq("Accent", fill.Tag, "room left: the usual colour");
            Eq(312.0, ((Grid)Bar(0).Child!).ColumnDefinitions[0].Width.Value / G, "the used part is as long as what is used");
            if (drives.Count > 1)
            {
                Eq("Warn", ((Border)((Grid)Bar(1).Child!).Children[0]).Tag, "5 % free: the warning colour (X4-3 A)");
                Eq("950 GB / 1000 GB", ToolTip.GetTip(Row(1)) as string, "its numbers");
            }
            for (int i = 2; i < drives.Count; i++)
            {
                False(Bar(i).IsVisible, "a drive that does not answer has no bar");
                True(Row(i).IsVisible, "but its row stays");
            }
        }
        finally
        {
            window.Close();
            vm.Dispose();
        }

        // the real reading, of the drive the test's folder is on
        var (real, _, _, _) = S683eVm(w);
        string root = Path.GetPathRoot(w.Free)!;
        try
        {
            var t = real.SpaceRead(root);
            Wait(t, 20);
            True(t.Result is not null, "the test's drive answers");
            var d = new DriveInfo(root);
            Eq(d.TotalSize, t.Result!.Value.Total, "all: as DriveInfo has it");
            True(t.Result.Value.Free > 0 && t.Result.Value.Free <= d.TotalSize, "free: within the drive");
            True(ExplorerPage.SpaceText(t.Result.Value).EndsWith(" / " + ExplorerLister.Size(d.TotalSize), StringComparison.Ordinal), "shown of all");
        }
        finally { real.Dispose(); }
    }
}
