extern alias leafcore;

using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Projects;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Tasks;

namespace DuplexScanPDF.Shell.Tests;

// S6.32 (D1, N1-N5 A): the state pictures, when they move and when they do not.
internal static partial class Program
{
    private static StatusIcon S632Icon(ProjectsPage page, ProjectsViewModel pvm, TaskInfo t) =>
        Named<Control>(page, ProjectsPage.Names.Row(ProjectsPage.Names.Tasks, S69TaskIndex(pvm, t))).GetVisualDescendants().OfType<StatusIcon>().Single();

    private static List<StatusIcon> S632Moving(Visual root) => root.GetVisualDescendants().OfType<StatusIcon>().Where(i => i.TimerRunning).ToList();

    // ------------------------------------------------------------------ T478 one picture, colour and name per state (N2 A)

    private static void T478StatusIcons()
    {
        foreach (var s in Enum.GetValues<TaskState>())
            Eq(s is TaskState.Running or TaskState.Verifying, WorkStatus.Of(s) == LeafStatus.Working, s + ": only work in progress turns");
        Eq(LeafStatus.Idle, WorkStatus.Of(TaskState.Ready), "ready: not started");
        Eq(LeafStatus.Waiting, WorkStatus.Of(TaskState.Paused), "paused waits");
        Eq(LeafStatus.Blocked, WorkStatus.Of(TaskState.Blocked), "blocked");
        Eq("Success,Danger,Warn,Warn,Accent,Muted,Muted,Muted,Muted", string.Join(",", new[] { LeafStatus.Done, LeafStatus.Failed, LeafStatus.Review, LeafStatus.Blocked,
            LeafStatus.Working, LeafStatus.Idle, LeafStatus.Waiting, LeafStatus.Cancelled, LeafStatus.Superseded }.Select(StatusIcon.Token)), "the colours of the spec");
        Eq("Done,Done,Failed,Failed,Blocked,Blocked,Cancelled,Idle", string.Join(",", new[] { WorkStatus.Node("done"), WorkStatus.Operation("ok"), WorkStatus.Node("failed"),
            WorkStatus.Operation("ACCESS_DENIED"), WorkStatus.Node("stale"), WorkStatus.Node("qa_missing"), WorkStatus.Operation("skipped"), WorkStatus.Node("pending") }), "nodes and file operations");

        var prefs = new UiPrefs(null, () => false) { Animations = ShellSettings.AnimationsOff };
        var icons = Enum.GetValues<LeafStatus>().Select(s => new StatusIcon(s, prefs, size: 48)).ToList();
        var panel = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal };
        panel.Children.AddRange(icons);
        var window = new Window { Width = 600, Height = 100, Content = panel };
        window.Show();
        try
        {
            Pump(() => true);
            foreach (var i in icons) i.Foreground = Brushes.Black;
            Pump(() => true);
            var seen = new Dictionary<string, LeafStatus>(StringComparer.Ordinal);
            foreach (var i in icons)
            {
                using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(48, 48));
                bitmap.Render(i);
                using var png = new MemoryStream();
                bitmap.Save(png, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(png.ToArray()));
                bool same = seen.TryGetValue(hash, out var other);
                True(!same || (other, i.Status) == (LeafStatus.Waiting, LeafStatus.Blocked), $"{i.Status} has its own picture, not that of {other}");
                seen[hash] = i.Status;
            }
            True(icons.All(i => !i.TimerRunning), "animations off: 處理中 does not turn");
        }
        finally { window.Close(); }
    }

    // ------------------------------------------------------------------ T479 a change plays once, only where it happened (N3 A)

    private static void T479StatusChanges()
    {
        string leaf = NewDir("s632-leaf");
        var (window, vm, view) = OpenS69(leaf);
        try
        {
            vm.Prefs.Animations = ShellSettings.AnimationsOn;
            var (page, pvm) = ShowProjects(vm, view);
            using var seed = new S69Seed(leaf);
            var p = S69Project(page, pvm, seed);
            var task = seed.Ready(p.Id, "one");
            var other = seed.Ready(p.Id, "two");
            void Again() => S69Click(page, ProjectsPage.Names.Rename);          // reads the lists again
            Again();
            Eq(LeafStatus.Idle, S632Icon(page, pvm, task).Status, "not started");
            True(S632Moving(page).Count == 0 && S632Icon(page, pvm, task).PlayedFrom is null, "a new row plays nothing");
            Eq("one, " + pvm.StateText(TaskState.Ready), AutomationProperties.GetName(Named<Control>(page, ProjectsPage.Names.Row(ProjectsPage.Names.Tasks, S69TaskIndex(pvm, task)))), "read out with its state");

            void Wait(double seconds) { var watch = Stopwatch.StartNew(); Pump(() => watch.Elapsed.TotalSeconds > seconds); }
            Wait(StatusMemory.OpeningSeconds + 0.1);
            var lease = seed.Claim(task);
            Again();
            var icon = S632Icon(page, pvm, task);
            Eq(LeafStatus.Working, icon.Status, "working");
            Eq<LeafStatus?>(LeafStatus.Idle, icon.PlayedFrom, "played from the state before");
            True(S632Icon(page, pvm, other).PlayedFrom is null, "the other row plays nothing");
            Wait(0.5);
            icon = S632Icon(page, pvm, task);
            True(icon.TimerRunning, "it keeps turning");

            // not seen: not turning
            Named<RadioButton>(page, ProjectsPage.Names.TabNotes).IsChecked = true;
            Pump(() => true);
            window.WindowState = WindowState.Minimized;
            Pump(() => S632Moving(window).Count == 0, 5);
            window.WindowState = WindowState.Normal;
            Pump(() => S632Moving(window).Count == 1, 5);
            page.IsVisible = false;
            Pump(() => S632Moving(window).Count == 0, 5);
            page.IsVisible = true;
            Pump(() => S632Moving(window).Count == 1, 5);
            vm.Prefs.Animations = ShellSettings.AnimationsOff;
            True(S632Moving(window).Count == 0, "switched off: still at once");
            vm.Prefs.Animations = ShellSettings.AnimationsOn;
            Pump(() => S632Moving(page).Count == 1, 5);
            Again();
            Wait(StatusMemory.OpeningSeconds + 0.1);

            seed.Tasks.Move(S69Worker, lease, TaskState.Failed, error: LeafErrors.ToolFailed);
            Again();
            icon = S632Icon(page, pvm, task);
            Eq(LeafStatus.Failed, icon.Status, "failed");
            Eq<LeafStatus?>(LeafStatus.Working, icon.PlayedFrom, "the cross is drawn");
            Pump(() => S632Moving(page).Count == 0, 5);
            Again();
            True(S632Icon(page, pvm, task).PlayedFrom is null && S632Moving(page).Count == 0, "only once");

            // changed while another page was shown: nothing is played when the page comes back
            vm.Navigate(ShellViewModel.Home);
            Pump(() => true);
            seed.Tasks.RequestCancel(S69Me, other.Id);
            (page, pvm) = ShowProjects(vm, view);
            Pump(() => pvm.Work?.Tasks.First(t => t.Id == other.Id).State == TaskState.Cancelled && !pvm.Busy, 10);
            Pump(() => true);
            Eq(LeafStatus.Cancelled, S632Icon(page, pvm, other).Status, "shown as it is now");
            True(S632Icon(page, pvm, other).PlayedFrom is null, "opening a page plays nothing");

            // animations off: the picture just changes
            vm.Prefs.Animations = ShellSettings.AnimationsOff;
            var third = seed.Ready(p.Id, "three");
            Again();
            seed.Claim(third);
            Again();
            icon = S632Icon(page, pvm, third);
            True(icon is { Status: LeafStatus.Working, PlayedFrom: null, InBetweenFrames: 0, TimerRunning: false }, "off: no frame in between, nothing turns");
        }
        finally { Close(window, vm); }
    }

    // ------------------------------------------------------------------ T480 處理中: a check only after a success (N1, N3 A)

    private static void T480BusyMark()
    {
        var prefs = new UiPrefs(null, () => false) { Animations = ShellSettings.AnimationsOn };
        var label = new TextBlock { Text = "處理中" };
        var mark = new BusyMark(prefs, label);
        var window = new Window { Width = 300, Height = 100, Content = new Border { Child = mark } };
        window.Show();
        try
        {
            mark.Set(false, 3);
            True(!mark.IsVisible, "nothing before there is work");
            mark.Set(true, 3);
            Pump(() => true);
            True(mark.IsVisible && label.IsVisible && mark.Icon is { Status: LeafStatus.Working, TimerRunning: true }, "turning beside its words");
            mark.Set(false, 3);
            Pump(() => true);
            True(!mark.IsVisible && S632Moving(window).Count == 0, "failed or stopped: no check, nothing moves");
            mark.Set(true, 3);
            Pump(() => true);
            mark.Set(false, 4);
            var icon = mark.Icon!;
            True(mark.IsVisible && !label.IsVisible && icon.Status == LeafStatus.Done, "done: the check");
            Eq<LeafStatus?>(LeafStatus.Working, icon.PlayedFrom, "drawn once");
            Pump(() => !icon.TimerRunning, 1);
            Pump(() => !mark.IsVisible, 5);
            // the file page learns of the success just after the work ended
            mark.Set(true, 4);
            mark.Set(false, 4);
            mark.Set(false, 5);
            Eq(LeafStatus.Done, mark.Icon!.Status, "a success told a moment later");
            mark.Set(true, 5);
            Eq(LeafStatus.Working, mark.Icon!.Status, "new work at once");
            var watch = Stopwatch.StartNew();
            Pump(() => watch.Elapsed.TotalSeconds > 1.2);
            True(mark.IsVisible, "the old check's end does not hide the new work");
        }
        finally { window.Close(); }

        // the real file page
        string from = NewDir("s632-from"), to = NewDir("s632-to");
        S621Write(Path.Combine(from, "a.txt"));
        var (w, vm, view) = OpenS69(NewDir("s632-leaf"));
        try
        {
            vm.Navigate(ShellViewModel.ExplorerKey);
            Pump(() => true);
            var page = view.GetVisualDescendants().OfType<UI.Explorer.ExplorerPage>().First();
            var files = page.ViewModel;
            files.Grants.Add(to);
            S621Go(files, from);
            S623Pick(files, "a.txt");
            files.Copy();
            S621Go(files, to);
            S623Do(files, files.Paste());
            True(File.Exists(Path.Combine(to, "a.txt")), "copied");
            Eq(1, files.Finished, "one success");
            Eq(LeafStatus.Done, Named<BusyMark>(page, UI.Explorer.ExplorerPage.Names.Working).Icon?.Status, "the page shows the check");
        }
        finally { Close(w, vm); }
    }

    // ------------------------------------------------------------------ T481 pressing a button (N4 A)

    private static void T481IconPress()
    {
        var prefs = new UiPrefs(null, () => false) { Animations = ShellSettings.AnimationsOn };
        var button = new LeafButton(LeafButtonKind.Icon, "復原", "undo", prefs);
        int clicks = 0;
        button.Click += (_, _) => clicks++;
        var window = new Window { Width = 300, Height = 200, Content = new Border { Child = button, Width = 60, Height = 60 } };
        window.Show();
        try
        {
            Pump(() => true);
            var bounds = button.Bounds;
            var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            Avalonia.Headless.HeadlessWindowExtensions.MouseMove(window, at);
            Pump(() => true);
            True(button.IsPointerOver && !button.IconMotion!.TimerRunning && button.IconMotion!.Size == 1, "nothing moves under the pointer");
            Avalonia.Headless.HeadlessWindowExtensions.MouseDown(window, at, Avalonia.Input.MouseButton.Left);
            Pump(() => button.IconMotion!.Size <= IconPress.Smallest, 2);
            Eq(bounds, button.Bounds, "the button keeps its size");
            Avalonia.Headless.HeadlessWindowExtensions.MouseUp(window, at, Avalonia.Input.MouseButton.Left);
            Eq(1, clicks, "the action does not wait");
            Pump(() => !button.IconMotion!.TimerRunning, 2);
            Eq(1.0, button.IconMotion!.Size, "back as it was");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            True(button.IconMotion!.TimerRunning, "the keyboard's press is shown too");
            Pump(() => !button.IconMotion!.TimerRunning, 2);
            button.FadeIcon();
            True(button.IconMotion!.Opacity < 1, "fades in");
            Pump(() => button.IconMotion is { TimerRunning: false, Opacity: 1 }, 2);
            prefs.Animations = ShellSettings.AnimationsOff;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            button.FadeIcon();
            True(button.IconMotion is { TimerRunning: false, Size: 1, Opacity: 1 }, "off: nothing moves");
            Eq(3, clicks, "every press works");
        }
        finally { window.Close(); }

        // 固定 turns into 改回暫存
        var w = S611Open();
        try
        {
            w.Vm.Prefs.Animations = ShellSettings.AnimationsOn;
            S611New(w, "固定");
            var unpin = Named<LeafButton>(w.Page, NoteEditorView.Names.Unpin);
            double lowest = 1;
            Named<Button>(w.Page, NoteEditorView.Names.Pin).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => { lowest = Math.Min(lowest, unpin.IconMotion!.Opacity); return unpin.IsEffectivelyVisible && !w.Pvm.Busy && !unpin.IconMotion.TimerRunning; }, 10);
            True(lowest < 1 && unpin.IconMotion!.Opacity == 1, "its icon fades in");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T482 a hundred running tasks (N5 A)

    private static void T482ManyRunning()
    {
        // the store runs only a few tasks of a project at once: a hundred pictures on one window is more than any page shows
        var prefs = new UiPrefs(null, () => false) { Animations = ShellSettings.AnimationsOn };
        var seen = new WrapPanel { Width = 600 };
        var below = new StackPanel();
        for (int i = 0; i < 100; i++)
        {
            seen.Children.Add(new StatusIcon(LeafStatus.Working, prefs, size: 24));
            below.Children.Add(new StatusIcon(LeafStatus.Working, prefs, size: 24));
        }
        var scroll = new ScrollViewer { Content = new StackPanel { Children = { seen, new Border { Height = 2000 }, below } } };
        var window = new Window { Width = 640, Height = 400, Content = scroll };
        window.Show();
        try
        {
            double longest = 0;
            var all = Stopwatch.StartNew();
            while (all.Elapsed.TotalSeconds < 2)
            {
                var one = Stopwatch.StartNew();
                Pump(() => true);
                longest = Math.Max(longest, one.Elapsed.TotalSeconds);
            }
            Console.WriteLine($"  note: T482 {S632Moving(window).Count} pictures turn, longest pause {longest:0.000}s");
            True(seen.Children.Cast<StatusIcon>().All(i => i.TimerRunning), "those on screen turn");
            True(below.Children.Cast<StatusIcon>().All(i => !i.TimerRunning), "those scrolled away do not");
            True(longest < 1.5, "the window stays responsive");
            scroll.Offset = new Vector(0, 2200);
            Pump(() => seen.Children.Cast<StatusIcon>().All(i => !i.TimerRunning) && below.Children.Cast<StatusIcon>().Any(i => i.TimerRunning), 5);
        }
        finally { window.Close(); }
    }
}
