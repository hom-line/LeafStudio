extern alias leafcore;

using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Explorer;
using leafcore::Leaf.Workspace;
using EN = DuplexScanPDF.Shell.UI.Explorer.ExplorerPage.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>VW0a part 2 (spec _handoff/VW0_EXPLORER_BASE_SPEC_zh_TW.md, W1, W2, W4, W5, W7, W8 A): what the file IDs show in the
/// 檔案總管. Finding files again is tested in Leaf.Workspace.Tests WS131-WS137, version 13 in Leaf.Registry.Tests R17.</summary>
internal static partial class Program
{
    /// <summary>A clock whose timers run only when told.</summary>
    private sealed class VW0aClock : TimeProvider
    {
        public readonly List<(TimerCallback Run, TimeSpan Due, TimeSpan Every, bool Gone)> Timers = [];
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            lock (Timers) Timers.Add((callback, dueTime, period, false));
            return new Timer(this, Timers.Count - 1);
        }
        public void Tick() { lock (Timers) foreach (var t in Timers.Where(t => !t.Gone).ToList()) t.Run(null); }
        private sealed class Timer(VW0aClock clock, int index) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { lock (clock.Timers) clock.Timers[index] = clock.Timers[index] with { Gone = true }; }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    private static List<FileAssetInfo> VW0aAssets(string leaf, Guid project)
    {
        using var s = WorkspaceService.Open(leaf, NewDir("vw0a2-temp")).Value;
        return s.FileOps.Assets(leafcore::Leaf.Contracts.ProjectId.FromGuid(project)).Value.ToList();
    }

    /// <summary>T1061 (W1, W2 A): in a project's 檔案 tab, 建立檔案 ID gives every file an ID. A file renamed outside Leaf is said
    /// in the line that fades away, 「a.txt」被移動過，已更新位置，現在叫「b.txt」, with 不是這個; 不是這個 makes the old one 找不到 and the
    /// new one a file of its own. A rename made in Leaf says nothing.</summary>
    private static void T1061FoundToast()
    {
        string leaf = NewDir("vw0a2-leaf"), folder = NewDir("vw0a2-files");
        S621Write(Path.Combine(folder, "a.txt"), "a");
        S621Write(Path.Combine(folder, "c.txt"), "c");
        var (window, vm, page, pvm, seed, p) = S610Open(leaf, folder, writable: true);
        try
        {
            var files = pvm.Files;
            Pump(() => files.WatchingProject, 30);
            var build = files.BuildFileIds();
            S628Settle(page);
            Pump(() => build.IsCompleted, 30);
            Eq("這個專案有 2 個檔案 ID", files.Message, "built: " + files.Message);
            var a = VW0aAssets(leaf, p.Id.Value).Single(x => x.RelPath == "a.txt");
            var toast = page.GetVisualDescendants().OfType<FadeToast>().Single(t => t.Name == EN.Toast);

            S610SelectFiles(page, "c.txt");
            files.StartRename();
            var renamed = files.Rename("d.txt");
            Pump(() => renamed.IsCompleted && files.Working == 0, 30);
            Pump(() => VW0aAssets(leaf, p.Id.Value).Any(x => x.RelPath == "d.txt"), 10);
            var waited = System.Diagnostics.Stopwatch.StartNew();
            Pump(() => waited.ElapsedMilliseconds > 1500, 5);
            True(toast.ActionText is null && files.Found is null, "a rename made in Leaf says nothing: " + toast.Text);

            File.Move(Path.Combine(folder, "a.txt"), Path.Combine(folder, "b.txt"));
            try { Pump(() => toast.ActionText is not null, 20); }
            catch (TimeoutException)
            {
                throw new InvalidOperationException("not said: " + string.Join(" | ", VW0aAssets(leaf, p.Id.Value).Select(x => x.RelPath + ":" + x.State))
                    + "; message " + files.Message + "; watching " + files.WatchingProject);
            }
            Eq("「a.txt」被移動過，已更新位置，現在叫「b.txt」", toast.Text, "said");
            Eq("不是這個", toast.ActionText, "with 不是這個");
            Eq(a.Id, VW0aAssets(leaf, p.Id.Value).Single(x => x.RelPath == "b.txt").Id, "the same ID at the new name");
            MouseClick(window, toast.ActionButton);
            Pump(() => files.Message?.StartsWith("已取消", StringComparison.Ordinal) == true, 20);
            Eq("已取消。「a.txt」標成找不到", files.Message, "undone");
            var now = VW0aAssets(leaf, p.Id.Value);
            Eq(("a.txt", "missing"), (now.Single(x => x.Id == a.Id).RelPath, now.Single(x => x.Id == a.Id).State), "back where it was, 找不到");
            True(now.Single(x => x.RelPath == "b.txt").Id != a.Id, "b.txt is a file of its own");
            True(File.Exists(Path.Combine(folder, "b.txt")), "the file is not touched");
        }
        finally { seed.Dispose(); Close(window, vm); }
    }

    /// <summary>T1062 (W2 A): the line that fades away can have a button. It runs once and the line goes; a line shown after it
    /// has none; with the button it stays longer (8 s).</summary>
    private static void T1062ToastButton()
    {
        var window = new Window { Width = 600, Height = 300 };
        var toast = new FadeToast("T", null);
        window.Content = new Panel { Children = { toast } };
        window.Show();
        try
        {
            int ran = 0;
            toast.Show("移動過", "不是這個", () => ran++);
            Pump(() => toast.IsVisible);
            Eq(("移動過", "不是這個"), (toast.Text, toast.ActionText), "the text and its button");
            True(FadeToast.ActionMs > FadeToast.ErrorMs, "a line with a button stays longer");
            MouseClick(window, toast.ActionButton);
            Pump(() => !toast.IsVisible);
            Eq(1, ran, "ran once");
            toast.Show("已複製");
            Pump(() => toast.IsVisible);
            Eq((string?)null, toast.ActionText, "a line after it has no button");
            True(!toast.ActionButton.IsVisible, "hidden");
            Eq(1, ran, "and nothing ran again");
        }
        finally { window.Close(); }
    }

    /// <summary>T1063 (W4, W5 A): references are checked when asked and every 5 minutes while asked, not after; 原件已更新 and
    /// 找不到 come back from the check. Leaf Studio's own folders, %APPDATA%, %LOCALAPPDATA%, Windows' folder, a whole drive and
    /// the user folder are refused.</summary>
    private static void T1063ReferenceChecks()
    {
        string leaf = Path.Combine(NewDir("vw0a2-ref-leaf"), "Leaf"), folder = NewDir("vw0a2-ref-files"), outside = NewDir("vw0a2-ref-outside");
        string file = Path.Combine(outside, "圖.txt");
        S621Write(file, "one");
        Guid project;
        using (var s = WorkspaceService.Open(leaf, NewDir("vw0a2-temp")).Value)
        {
            var w = s.CreateWorkspace("W").Value;
            var p = s.CreateProject(w.Id, null, "P").Value;
            True(s.AddFolder(p.Id, folder).Ok, "a project folder");
            project = p.Id.Value;
        }
        var clock = new VW0aClock();
        using var projects = new ExplorerProjects(leaf, NewDir("vw0a2-temp"));
        using var keeper = new FileIdKeeper(projects, null, _ => null, clock);
        var told = new List<string>();
        keeper.ReferencesChecked += (_, list) => { lock (told) told.Add(string.Join(",", list.Select(x => x.State))); };
        var added = keeper.AddReference(project, file);
        Pump(() => added.IsCompleted);
        True(added.Result is { Ok: true }, "a reference");
        using (var open = keeper.CheckReferencesWhileOpen(project))
        {
            Pump(() => told.Count == 1);
            Eq("", told[0], "checked when asked: as it was");
            Eq((FileIdKeeper.ReferenceEvery, FileIdKeeper.ReferenceEvery), (clock.Timers[0].Due, clock.Timers[0].Every), "then every 5 minutes");
            S621Write(file, "two, longer");
            clock.Tick();
            Pump(() => told.Count == 2);
            Eq("changed", told[1], "原件已更新");
            File.Delete(file);
            clock.Tick();
            Pump(() => told.Count == 3);
            Eq("missing", told[2], "找不到");
        }
        clock.Tick();
        var after = System.Diagnostics.Stopwatch.StartNew();
        Pump(() => after.ElapsedMilliseconds > 500, 5);
        Eq(3, told.Count, "not after it was closed");

        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (var (path, why) in new[]
        {
            (Path.Combine(DataFolders.AppData(), "x.txt"), "ai.pick.leaf"), (Path.Combine(DataFolders.LocalAppData(), "y.txt"), "ai.pick.leaf"),
            (Path.Combine(DataFolders.KnownAppData(), "x.txt"), "ai.pick.leaf"), (Path.Combine(DataFolders.KnownLocalAppData(), "y.txt"), "ai.pick.leaf"),
            (Path.Combine(windows, "notepad.exe"), "ai.pick.leaf"), (Path.GetPathRoot(windows)!, "ai.pick.big"),
            (Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "ai.pick.big"), ("relative.txt", "ai.pick.bad"),
        })
            Eq(why, FileIdKeeper.WhyNot(path), "refused: " + path);
        Eq((string?)null, FileIdKeeper.WhyNot(Path.Combine(Path.GetPathRoot(windows)!, "Projects", "a.psd")), "a folder of the person's own");
    }

    /// <summary>T1064 (W1, W7, W8 A): 建立檔案 ID is a command only in test and acceptance kits. 最近的檔案操作 shows a delete once
    /// (from the project's record, no longer also from the 檔案總管's), 復原 (here of a 改名) as 復原, and 「（在畫布）」 for what
    /// the 畫布 did.</summary>
    private static void T1064KitCommandAndRecord()
    {
        string leaf = NewDir("vw0a2-kit-leaf"), folder = NewDir("vw0a2-kit-files");
        S621Write(Path.Combine(folder, "a.txt"), "a");
        S621Write(Path.Combine(folder, "c.txt"), "c");
        string? kitBefore = Environment.GetEnvironmentVariable(DataFolders.KitVariable);
        Environment.SetEnvironmentVariable(DataFolders.KitVariable, null);
        var (window, vm, page, pvm, seed, p) = S610Open(leaf, folder, writable: true, bin: new S621Bin(NewDir("vw0a2-bin")));
        try { True(!vm.Actions.All.Any(a => a.Id == "projects.ids.build"), "not a command of the program"); }
        finally { seed.Dispose(); Close(window, vm); }
        Environment.SetEnvironmentVariable(DataFolders.KitVariable, NewDir("vw0a2-kit"));
        (window, vm, page, pvm, seed, p) = S610Open(NewDir("vw0a2-kit-leaf"), folder, writable: true, bin: new S621Bin(NewDir("vw0a2-bin")));
        try
        {
            var build = vm.Actions.All.Single(a => a.Id == "projects.ids.build");
            True(build.IsOffered, "in a kit, with a project open");
            Eq("建立檔案 ID（測試用）", build.Title, "its name");

            S610SelectFiles(page, "a.txt");
            S628Act(page, "delete");
            S628Act(page, "delete_yes");
            S628Settle(page);
            Pump(() => !File.Exists(Path.Combine(folder, "a.txt")));
            S610SelectFiles(page, "c.txt");
            pvm.Files.StartRename();
            var renamed = pvm.Files.Rename("d.txt");
            Pump(() => renamed.IsCompleted && pvm.Files.Working == 0);
            var undo = pvm.Files.Undo();
            Pump(() => undo.IsCompleted && pvm.Files.Working == 0);
            True(File.Exists(Path.Combine(folder, "c.txt")) && !File.Exists(Path.Combine(folder, "d.txt")), "復原: " + pvm.Files.Message);
            S624Await(pvm, pvm.Refresh());
            Pump(() => pvm.Operations.Count(o => o.Action == "restore") == 1, 10);
            var ops = pvm.Operations;
            Eq(1, ops.Count(o => o.Action == "delete" && o.Path == "a.txt"), "the delete once: " + string.Join(",", ops.Select(o => o.Action)));
            Eq("explorer:rename", ops.Single(o => o.Action == "restore").Detail, "復原 says what it turned back");
            Eq("復原", ShellText.Get(ShellText.Zh, "projects.op.restore"), "shown as 復原");
            Eq("（在畫布）", ShellText.Get(ShellText.Zh, "projects.op.by.canvas"), "and 在畫布 for the 畫布");
        }
        finally
        {
            seed.Dispose();
            Close(window, vm);
            Environment.SetEnvironmentVariable(DataFolders.KitVariable, kitBefore);
        }
    }
}
