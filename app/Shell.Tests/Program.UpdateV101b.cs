using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.HomeChat;
using DuplexScanPDF.Shell.UI.Update;
using DuplexScanPDF.Update;
using LeafStem.UI.Workbench;
using UN = DuplexScanPDF.Shell.UI.ShellView.UpdateNames;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>V1.0.1 update screens, part 2 (spec _handoff/UPDATE_V101_SPEC_zh_TW.md, U1 and U5 A, the user 2026-12-28). Nothing goes
/// out: the fake handlers of S6.83p and V1.0.0 answer; every folder is the test's own; LeafUpdate is not run (recorded).</summary>
internal static partial class Program
{
    private static Button? V101Getting(ShellView view) => view.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == UN.Getting && b.IsVisible);

    private static Border? V101Count(ShellView view) => view.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == UN.Count && b.IsVisible);

    private static string V101CountText(ShellView view) => Named<TextBlock>(V101Count(view)!, UN.CountText).Text ?? "";

    /// <summary>The shell over the V1.0.0 release page, its package held at half until the test lets it go.</summary>
    private static (S683pWorld World, V100Held Held) V101Downloading(byte[] sent, int size)
    {
        var r = new V100Release();
        r.Release.File = new byte[size];
        new Random(1154).NextBytes(r.Release.File);
        var held = new V100Held(sent.Length == 0 ? r.Release.File : sent, size / 2);
        r.PackageContent = () => new StreamContent(held);
        var net = new S648Handler((u, _) => r.Answer(u));
        var s = Services(NotesEnv([], out _), NewDir("v101-shell"));
        var (window, vm, view) = Open(new ShellServices
        {
            Records = s.Records, OpenInSystem = s.OpenInSystem, Notes = s.Notes, Camera = s.Camera, RestoreCameraTempRoot = s.RestoreCameraTempRoot, Settings = s.Settings,
            LocateAlgo = s.LocateAlgo, AlgoSessionBase = s.AlgoSessionBase, AlgoStartDelay = null, HandwritingUserData = s.HandwritingUserData, CreateNotes = s.CreateNotes,
            EngineStatus = s.EngineStatus, TempRoot = NewDir("v101-temp"),
            UpdateData = NewDir("v101-getting"), UpdateWeb = () => new WebAccess(net), UpdateClock = () => DateTimeOffset.Now, UpdateKey = r.Release.Public,
            UpdateDefaultUrl = AppInfo.UpdateUrl, UpdateStartDelay = null, UpdateLookEvery = TimeSpan.FromMilliseconds(50),
        });
        return (new S683pWorld(window, vm, view, net, new S683pClock(), r.Release, ""), held);
    }

    /// <summary>T1174 (U1 A): while a version downloads, a small mark with a ring is at the bottom left of the window; its tooltip (and
    /// name) says 「正在下載 1.1.0：50%」; a click opens 設定 › 自動更新; it goes when the download is done, and when it fails.</summary>
    private static void T1174UpdateGettingMark()
    {
        var (w, held) = V101Downloading([], 3 << 20);
        try
        {
            w.Vm.Navigate(ShellViewModel.Home);
            Eq(null, V101Getting(w.View), "nothing downloads: no mark");
            var check = w.Up.Check();
            Pump(() => V101Getting(w.View) is { } m && ToolTip.GetTip(m) as string == "正在下載 1.1.0：50%", 20);
            var mark = V101Getting(w.View)!;
            Eq("正在下載 1.1.0：50%", AutomationProperties.GetName(mark), "its name");
            Eq(50, ((ShellView.DownloadRing)mark.Content!).Percent, "the ring is half full");
            var foot = (StackPanel)mark.Parent!;
            True(ReferenceEquals(foot.Children[0], mark) && Grid.GetRow(foot) == 3 && foot.HorizontalAlignment == Avalonia.Layout.HorizontalAlignment.Stretch,
                "first in the line at the bottom: the bottom left");
            Click(mark);
            Pump(() => w.View.GetVisualDescendants().Any(c => c.Name == UN.Card), 5);
            Eq(ShellViewModel.SettingsKey, w.Vm.CurrentKey, "設定");
            False(check.IsCompleted, "still downloading");
            held.Go.SetResult();
            Eq("update.found", S683pDo(check).Key, "done");
            Pump(() => V101Getting(w.View) is null, 5);
            Eq(null, w.Up.Downloading, "done: the mark went");
        }
        finally { Close(w.Window, w.Vm); }

        var shortFile = new byte[(3 << 20) - 4];
        var (f, cut) = V101Downloading(shortFile, 3 << 20);
        try
        {
            var check = f.Up.Check();
            Pump(() => V101Getting(f.View) is not null, 20);
            cut.Go.SetResult();
            True(S683pDo(check).Key.StartsWith("update.problem", StringComparison.Ordinal), "the download fails");
            Pump(() => V101Getting(f.View) is null, 5);
        }
        finally { Close(f.Window, f.Vm); }
    }

    /// <summary>T1175 (U5 A): 目前工作完成後更新 with no work going on: it is 關閉後安裝 at once (the card is answered); 「10 秒後更新」
    /// counts down (here 3 short seconds) with 取消; at the end the window closes the usual way, installs and starts again.</summary>
    private static void T1175UpdateAfterWorkNow()
    {
        var w = S683qOpen();
        bool closed = false;
        try
        {
            Eq(10, w.View.UpdateCountFrom, "10 seconds");
            w.View.UpdateCountFrom = 3;
            w.View.UpdateTickMs = 150;
            w.Up.SetDelay(0);
            S683qFound(w);
            w.View.ShowUpdateDue();
            Pump(() => V101Due(w) is not null, 5);
            Click(Named<Button>(V101Due(w)!, UN.DueOnClose));
            Pump(() => V101Due(w) is null && V101Count(w.View) is not null, 5);
            True(w.Up.InstallOnClose, "關閉後安裝 from now on");
            Eq(null, w.Up.Unanswered, "answered");
            True(V101CountText(w.View) is "3 秒後更新到 V1.0.1。" or "2 秒後更新到 V1.0.1。", "counts down: " + V101CountText(w.View));
            Eq("取消", ((LeafButton)Named<Button>(V101Count(w.View)!, UN.CountCancel)).Text, "取消");
            Pump(() => !w.Window.IsVisible, 10);
            closed = true;
            var r = w.Launched.Single();
            Eq((UpdateRequest.InstallMode, true), (r.Mode, r.Restart), "installed and started again");
        }
        finally
        {
            if (closed) { w.Vm.Dispose(); Pump(() => true); }
            else Close(w.Window, w.Vm);
        }
    }

    /// <summary>T1176 (U5 A): while work goes on nothing counts (「目前的工作完成後，會更新到 x.y.z。」); when it ends, 「10 秒後更新」; work
    /// begun again stops the count until it ends; 取消 leaves 關閉後安裝 (said), and nothing is installed while Leaf stays open; the
    /// work that counts: what the pages already had as busy, and a running 工作台 command, notebook cell or save.</summary>
    private static void T1176UpdateAfterWorkWaits()
    {
        var w = S683qOpen();
        try
        {
            w.View.UpdateCountFrom = 4;
            w.View.UpdateTickMs = 200;
            bool busy = true;
            w.Vm.MoreWork = () => busy;
            True(w.Vm.WorkRuns(), "work goes on");
            w.Up.SetDelay(0);
            S683qFound(w);
            w.View.ShowUpdateDue();
            Pump(() => V101Due(w) is not null, 5);
            Click(Named<Button>(V101Due(w)!, UN.DueOnClose));
            Pump(() => w.View.ToastText == "目前的工作完成後，會更新到 V1.0.1。", 5);
            True(w.Up.InstallOnClose, "關閉後安裝 meanwhile");
            var until = DateTime.UtcNow.AddMilliseconds(700);
            Pump(() => DateTime.UtcNow > until, 5);
            Eq(null, V101Count(w.View), "no count while it works");
            busy = false;
            Pump(() => V101Count(w.View) is not null, 5);
            busy = true;
            Pump(() => V101Count(w.View) is null, 5);
            True(w.Window.IsVisible, "work again: it waits");
            busy = false;
            Pump(() => V101Count(w.View) is not null, 5);
            Click(Named<Button>(V101Count(w.View)!, UN.CountCancel));
            Pump(() => V101Count(w.View) is null && w.View.ToastText == "會在你關閉 Leaf 後安裝 V1.0.1。", 5);
            until = DateTime.UtcNow.AddMilliseconds(1200);
            Pump(() => DateTime.UtcNow > until, 5);
            True(w.Window.IsVisible && w.Up.InstallOnClose, "取消: stays open, 關閉後安裝");
            Eq(0, w.Launched.Count, "nothing installed");
            Eq(null, V101Due(w), "no card again");
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T1177 (U5 A): what is not saved is saved first: a 工作台 file changed is written, then Leaf installs and starts again;
    /// one that cannot be saved (read only) installs nothing, says why, and stays 關閉後安裝.</summary>
    private static void T1177UpdateAfterWorkSaves()
    {
        string root = NewDir("v101-save");
        File.WriteAllText(Path.Combine(root, "a.txt"), "one\n");
        string stem = Path.Combine(NewDir("v101-stem"), "stem");
        var w = S683qOpen(stem: stem);
        bool closed = false;
        try
        {
            var b = V101Bench(w, root);
            S662Edit(b, "a.txt");
            S662Type(b, "two ", 0);
            True(w.Vm.Workbench!.HasUnsaved, "a change not saved");
            False(w.Vm.WorkRuns(), "nothing runs");
            w.View.UpdateCountFrom = 1;
            w.View.UpdateTickMs = 100;
            w.Up.SetDelay(0);
            S683qFound(w);
            w.View.ShowUpdateDue();
            Pump(() => V101Due(w) is not null, 5);
            Click(Named<Button>(V101Due(w)!, UN.DueOnClose));
            Pump(() => !w.Window.IsVisible, 10);
            closed = true;
            Eq("two one\n", File.ReadAllText(Path.Combine(root, "a.txt")), "saved first");
            var r = w.Launched.Single();
            Eq((UpdateRequest.InstallMode, true), (r.Mode, r.Restart), "then installed and started again");
        }
        finally
        {
            if (closed) { w.Vm.Dispose(); Pump(() => true); }
            else { w.Vm.Dispose(); w.Window.Close(); Pump(() => true); }
        }

        string kept = NewDir("v101-readonly");
        string file = Path.Combine(kept, "b.txt");
        File.WriteAllText(file, "one\n");
        var x = S683qOpen(stem: Path.Combine(NewDir("v101-stem"), "stem"));
        try
        {
            var b = V101Bench(x, kept);
            S662Edit(b, "b.txt");
            S662Type(b, "two ", 0);
            File.SetAttributes(file, FileAttributes.ReadOnly);
            x.View.UpdateCountFrom = 1;
            x.View.UpdateTickMs = 100;
            x.Up.SetDelay(0);
            S683qFound(x);
            x.View.ShowUpdateDue();
            Pump(() => V101Due(x) is not null, 5);
            Click(Named<Button>(V101Due(x)!, UN.DueOnClose));
            Pump(() => x.View.ToastText == "工作台的檔案存不了，所以沒有更新。關閉 Leaf 時會安裝。", 10);
            True(x.Window.IsVisible && x.Up.InstallOnClose, "stays open, 關閉後安裝");
            Eq(0, x.Launched.Count, "nothing installed");
            Eq("one\n", File.ReadAllText(file), "the file as it was");
        }
        finally
        {
            File.SetAttributes(file, FileAttributes.Normal);
            x.Vm.Dispose();
            x.Window.Close();
            Pump(() => true);
        }
    }

    /// <summary>The 工作台 of an update shell, on a folder.</summary>
    private static S662Bench V101Bench(S683qShell w, string root)
    {
        var page = S661Page(w.Vm, w.View);
        var bench = w.Vm.Workbench!;
        bench.KeepPause = TimeSpan.FromMilliseconds(300);
        S661Do(bench, bench.OpenFolder(root));
        return new S662Bench(w.Window, w.Vm, w.View, page, bench, root, "");
    }
}
