extern alias leafcore;

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace DuplexScanPDF.Shell.UI.AiPrograms;

/// <summary>S6.82c (spec 7): Leaf Studio.exe --aimanager-selftest &lt;result.json&gt; in a test kit's folders: the real windows, driven: the
/// button on the bar, the small window (允許 cannot be pressed at once; 取消 opens nothing; 允許 is saved), the AI task manager with this
/// computer's processes, its size, 較少詳細資料, nothing read while minimized, one window only, closed and opened again at its
/// size, the small window on the screen while Leaf Studio is minimized. S6.83: the small window for a project (唯讀 first, 允許 not at
/// once) and the projects window of a program. Only numbers are written, no program's name.</summary>
internal static class AiManagerSelfTest
{
    public const int Steps = 13;

    public static async void Start(ShellView view, Window main, ShellViewModel vm, string resultPath)
    {
        var steps = new JsonArray();
        var clock = Stopwatch.StartNew();
        double last = 0, gap = 0, stepGap = 0;
        // when each step began and each pause over 0.3 s (S6.83: to find where a pause is)
        var timeline = new JsonArray();
        void Mark(string what) => timeline.Add(Math.Round(clock.Elapsed.TotalSeconds, 2) + " " + what);
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, (_, _) =>
        {
            double now = clock.Elapsed.TotalSeconds;
            gap = Math.Max(gap, now - last);
            stepGap = Math.Max(stepGap, now - last);
            if (now - last > 0.3) timeline.Add(Math.Round(last, 2) + " pause " + Math.Round(now - last, 2));
            last = now;
        });
        timer.Start();
        string error = "";
        // each step's longest pause too
        void Step(string name, bool pass, string detail = "")
        {
            steps.Add(new JsonObject { ["step"] = name, ["pass"] = pass, ["detail"] = detail, ["max_ui_gap_s"] = Math.Round(stepGap, 3) });
            Mark("done: " + name);
            stepGap = 0;
        }
        async Task<bool> Until(Func<bool> done, double seconds = 10)
        {
            var limit = Stopwatch.StartNew();
            while (!done())
            {
                if (limit.Elapsed.TotalSeconds > seconds) return false;
                await Task.Delay(50);
            }
            return true;
        }
        Window? small = null;
        Action<AiAllowAnswer>? answer = null;
        void Seen(Window w, Action<AiAllowAnswer> a) => (small, answer) = (w, a);
        static T? Find<T>(Visual root, string name) where T : Control => root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name);
        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        AiAllowDialog.Opened += Seen;
        try
        {
            await Until(() => main.IsVisible && Find<Button>(view, AiManagerIcon.Button) is { IsEffectivelyVisible: true }, 20);
            Mark("the window is up");
            // what the program did while it started is not this test's
            await Task.Delay(1500);
            // S6.83c: from now; the time of the last tick too, or the first pause counted from the start (2.12 s on 2026-12-24)
            last = clock.Elapsed.TotalSeconds;
            gap = stepGap = 0;
            var button = Find<Button>(view, AiManagerIcon.Button);
            Step("the button on the bar", button is { IsEffectivelyVisible: true });
            Mark("press the button");
            Click(button!);
            await Until(() => small is { IsVisible: true });
            Mark("the small window is up");
            var yes = Find<Button>(small!, AiAllowDialog.Yes)!;
            bool early = yes.IsEnabled;
            Click(yes);
            await Until(() => yes.IsEnabled, 5);
            Mark("允許 may be pressed");
            Click(yes);          // no key and no mouse: another program's press
            await Task.Delay(100);
            Step("允許 not at once, not by another program", !early && small!.IsVisible && !vm.Ai!.ManagerOn);
            answer!(AiAllowAnswer.No);
            await Until(() => !small!.IsVisible);
            Step("取消 opens nothing", !vm.Ai!.ManagerOn && view.AiManager is null);
            small = null;
            Click(button!);
            await Until(() => small is { IsVisible: true });
            answer!(AiAllowAnswer.Yes);
            await Until(() => view.AiManager is { IsVisible: true });
            var w = view.AiManager!;
            Step("允許 opens it and is saved", vm.Ai.ManagerOn && vm.Services.Settings.LoadAiManager());
            bool rows = await Until(() => w.Rows is not null && w.Looks >= 2 && w.Rows.Rows.Any(r => r.Program.Id == AiManagerWindow.LeafModel), 20);
            Step("the programs are listed", rows, w.Rows is { } all ? all.Rows.Count + " rows, " + all.Rows.Count(r => r.Program.Count > 0) + " running, "
                + all.Rows.Count(r => r.Group == AiManagerGroup.Cli) + " CLI, CPU known for " + all.Rows.Count(r => r.Program.Cpu is not null) : "none");
            (w.Width, w.Height) = (900, 600);
            Step("resized", await Until(() => Math.Abs(w.ClientSize.Width - 900) < 3 && Math.Abs(w.ClientSize.Height - 600) < 3), w.ClientSize.ToString());
            Click(Find<Button>(w, AiManagerWindow.Names.Compact)!);
            await Task.Delay(100);
            bool compact = w.Compact && Find<Button>(w, AiManagerWindow.Names.Sort("cpu")) is not { IsEffectivelyVisible: true };
            Click(Find<Button>(w, AiManagerWindow.Names.Compact)!);
            await Task.Delay(100);
            Step("較少詳細資料 and back", compact && !w.Compact && Find<Button>(w, AiManagerWindow.Names.Sort("cpu")) is { IsEffectivelyVisible: true });
            w.WindowState = WindowState.Minimized;
            await Task.Delay(500);
            int looks = w.Looks;
            await Task.Delay(4500);
            bool still = w.Looks == looks;
            Click(button!);
            bool back = await Until(() => w.WindowState == WindowState.Normal && w.Looks > looks, 8);
            Step("nothing read while minimized; the button brings the same one back", still && back && ReferenceEquals(view.AiManager, w));
            w.Close();
            await Until(() => view.AiManager is null);
            looks = w.Looks;
            Click(button!);
            await Until(() => view.AiManager is { IsVisible: true });
            var second = view.AiManager!;
            await Task.Delay(300);
            Step("opened again at its size", !ReferenceEquals(second, w) && w.Looks == looks && Math.Abs(second.ClientSize.Width - 900) < 3 && Math.Abs(second.ClientSize.Height - 600) < 3, second.ClientSize.ToString());
            Step("one window", (Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Windows.OfType<AiManagerWindow>().Count() == 1);
            second.Close();
            // S6.83: the small window for a project, as a program's leaf_request_project brings it up
            small = null;
            // a window opened right after another closed: about 1 s of the window's thread on this computer (S6.83 report); a person waits longer
            await Task.Delay(1000);
            var project = AiAllowDialog.AskProject(main, "Self test", "Project", true, vm.T, vm.Prefs, false, CancellationToken.None);
            await Until(() => small is { IsVisible: true });
            bool readFirst = small is { } p && Find<ComboBox>(p, AiAllowDialog.Access) is { SelectedIndex: 0, IsEffectivelyVisible: true } && Find<Button>(p, AiAllowDialog.Yes) is { IsEnabled: false };
            answer!(AiAllowAnswer.No);
            await Until(() => project.IsCompleted);
            Step("the small window for a project: 唯讀 first, 允許 not at once", readFirst && project.Result.Answer == AiAllowAnswer.No);
            await Task.Delay(1000);
            Window? projects = null;
            void Listed(Window lw) => projects = lw;
            AiProjectsDialog.Opened += Listed;
            try
            {
                var listing = AiProjectsDialog.Show(main, vm.Ai, new leafcore::Leaf.Bridge.AiPairing(Guid.NewGuid(), "Self test", leafcore::Leaf.Bridge.AiScope.None, DateTimeOffset.UtcNow, null),
                    vm.T, vm.Prefs, false);
                bool loaded = await Until(() => projects is { IsVisible: true } lw && Find<StackPanel>(lw, AiProjectsDialog.List) is { IsEnabled: true, Children.Count: > 0 });
                if (projects is { } open && Find<Button>(open, AiProjectsDialog.Close) is { } done) Click(done);
                Step("the projects window of a program", loaded && await Until(() => listing.IsCompleted, 5),
                    projects is { } lw2 && Find<StackPanel>(lw2, AiProjectsDialog.List) is { } l ? l.Children.Count + " lines" : "none");
            }
            finally { AiProjectsDialog.Opened -= Listed; }
            await Task.Delay(1000);
            small = null;
            main.WindowState = WindowState.Minimized;
            await Until(() => main.WindowState == WindowState.Minimized);
            var ring = vm.Ai.Ring("Self test", ask: true);
            await Until(() => small is { IsVisible: true });
            await Task.Delay(300);
            // where its buttons really are on the screen, not only where the window says it is
            var at = small is { } s && Find<Button>(s, AiAllowDialog.Yes) is { IsEffectivelyVisible: true } allow ? allow.PointToScreen(new Point(5, 5)) : new PixelPoint(-99999, 0);
            string where = small?.Position + " / " + at;
            bool onScreen = small!.WindowState == WindowState.Normal && small.Screens.All.Any(m => m.WorkingArea.Contains(at) && m.WorkingArea.Contains(small.Position)) && at.X > 100 && at.Y > 100;
            answer!(AiAllowAnswer.No);
            await Until(() => !small!.IsVisible);
            Step("a program's request is on the screen while Leaf Studio is minimized", ring == leafcore::Leaf.Bridge.AiBellAnswer.Waiting && onScreen && !vm.Ai.On, where);
        }
        catch (Exception e) { error = e.GetType().Name + ": " + e.Message; }
        finally
        {
            AiAllowDialog.Opened -= Seen;
            timer.Stop();
        }
        bool ok = error.Length == 0 && steps.Count == Steps && steps.All(s => (bool?)s!["pass"] == true) && gap < 1.5;
        File.WriteAllText(resultPath, new JsonObject { ["ok"] = ok, ["steps"] = steps, ["max_ui_gap_s"] = Math.Round(gap, 3), ["error"] = error, ["timeline"] = timeline }
            .ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        (Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Shutdown();
    }
}
