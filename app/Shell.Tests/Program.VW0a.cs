using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Explorer;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>VW0a (spec _handoff/VW0_EXPLORER_BASE_SPEC_zh_TW.md, W0-W12 A; the parts without the database): one 復原 list
/// of 20 changes for the whole program (W6), the one place where files are changed, with where it was done (W7), and
/// watching a whole project (W3).</summary>
internal static partial class Program
{
    private static ExplorerViewModel VW0aVm(S621World w, ExplorerHistory? history = null, ProjectWatchers? watchers = null) =>
        new(k => ShellText.Get(ShellText.Zh, k), new ExplorerServices
        {
            DataFolder = w.Data, Places = w.Places, RecycleBin = w.Bin, OpenInSystem = _ => { }, History = history, Watchers = watchers,
        });

    private static ExplorerUndo VW0aChange(string kind) => new(kind, []);

    /// <summary>T1030 (W6 A): the list itself. 20 changes at most, the oldest goes; newest first; a new change empties what
    /// 取消復原 would do again, 取消復原 does not; every change of the list is told.</summary>
    private static void T1030HistoryList()
    {
        var h = new ExplorerHistory();
        int told = 0;
        h.Changed += () => told++;
        True(h.Last is null && h.Next is null && h.Count == 0, "empty at first");
        for (int i = 0; i < 25; i++) h.Add(VW0aChange("k" + i));
        Eq(ExplorerHistory.Steps, h.Count, "20 at most");
        Eq(20, ExplorerHistory.Steps, "the spec's 20 steps");
        Eq("k24", h.Last?.Kind, "the newest first");
        var taken = new List<string>();
        while (h.TakeLast() is { } u)
        {
            taken.Add(u.Kind);
            h.AddAgain(u);
        }
        Eq("k24,k23,k22", string.Join(",", taken.Take(3)), "newest first");
        Eq("k5", taken[^1], "the five oldest were dropped");
        Eq(20, h.AgainCount, "each one can be done again");
        Eq("k5", h.Next?.Kind, "取消復原 does the last one undone first");
        h.AddBack(h.TakeNext()!);
        Eq((1, 19), (h.Count, h.AgainCount), "done again: it can be undone again, the rest can still be done again");
        h.Add(VW0aChange("new"));
        Eq((2, 0), (h.Count, h.AgainCount), "a new change: nothing to do again");
        h.ClearAgain();
        True(told >= 25 + 40 + 2, "every change was told: " + told);
        int before = told;
        h.ClearAgain();
        Eq(before, told, "nothing changed: nothing told");
    }

    /// <summary>T1031 (W6 A): in the 檔案總管, 復原 goes back step by step (改名, 改名, 搬移, 新增), 取消復原 does them again in
    /// order; one that was changed afterwards is left alone and said, and the ones before it still go back.</summary>
    private static void T1031UndoManySteps()
    {
        var w = S621Make("vw0a-undo-many");
        string a = Path.Combine(w.Free, "a.txt"), box = Path.Combine(w.Free, "box");
        S621Write(a, "aaa");
        Directory.CreateDirectory(box);
        var vm = VW0aVm(w);
        try
        {
            S621Go(vm, w.Free);
            S683eAllow(vm);
            vm.Select([S683eItem(vm, "a.txt")]);
            vm.StartRename();
            S683eWait(vm, vm.Rename("b.txt"));
            vm.Select([S683eItem(vm, "b.txt")]);
            vm.StartRename();
            S683eWait(vm, vm.Rename("c.txt"));
            vm.Select([S683eItem(vm, "c.txt")]);
            vm.Cut();
            S683eWait(vm, vm.Go(box));
            S683eWait(vm, vm.Paste());
            string inBox = Path.Combine(box, "c.txt");
            True(File.Exists(inBox), "moved");
            S621Go(vm, w.Free);
            S683eWait(vm, vm.NewFolder());
            string made = vm.Renaming!.FullPath;
            vm.CancelRename();
            Eq(4, vm.Changes.History.Count, "four changes remembered");
            Eq(ShellText.Get(ShellText.Zh, "explorer.undo.kind.new"), vm.UndoText.Split(' ')[^1], "the menu names the newest: " + vm.UndoText);

            S683eWait(vm, vm.Undo());
            True(!Directory.Exists(made), "1: the new folder is gone");
            S683eWait(vm, vm.Undo());
            True(File.Exists(Path.Combine(w.Free, "c.txt")) && !File.Exists(inBox), "2: the move is back");
            S683eWait(vm, vm.Undo());
            True(File.Exists(Path.Combine(w.Free, "b.txt")), "3: c.txt is b.txt again");
            S683eWait(vm, vm.Undo());
            True(File.Exists(a) && !File.Exists(Path.Combine(w.Free, "b.txt")), "4: and a.txt again");
            True(!vm.CanUndo && vm.CanRedo, "nothing more to undo; it can all be done again");
            S683eWait(vm, vm.Undo());
            Eq(ShellText.Get(ShellText.Zh, "explorer.undo.nothing"), vm.Message, "said so");

            S683eWait(vm, vm.Redo());
            True(File.Exists(Path.Combine(w.Free, "b.txt")), "取消復原 1: b.txt");
            S683eWait(vm, vm.Redo());
            True(File.Exists(Path.Combine(w.Free, "c.txt")), "取消復原 2: c.txt");
            S683eWait(vm, vm.Redo());
            True(File.Exists(inBox), "取消復原 3: in the box again");
            S683eWait(vm, vm.Redo());
            Eq(vm.T("explorer.redo.recycled"), vm.Message, "取消復原 4: the new folder is in the 資源回收筒: said so");
            Eq(3, vm.Changes.History.Count, "three can be undone again");

            // changed afterwards: left alone, the ones before it still go back
            File.WriteAllText(inBox, "changed meanwhile");
            S683eWait(vm, vm.Undo());
            True(File.Exists(inBox) && vm.MessageIsError, "the move of a changed file is not undone, and it says why: " + vm.Message);
            S683eWait(vm, vm.Undo());
            True(File.Exists(inBox), "the rename before it: c.txt is not where it was renamed (it was not moved back), so it is left alone too");
            Eq(1, vm.Changes.History.Count, "one left");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T1032 (W6 A): two 檔案總管 windows share one list: what one did, the other undoes; its 復原 line follows
    /// at once. A window that has its own list (tests) does not see the other's.</summary>
    private static void T1032HistoryShared()
    {
        var w = S621Make("vw0a-undo-shared");
        string a = Path.Combine(w.Free, "a.txt");
        S621Write(a, "aaa");
        var shared = new ExplorerHistory();
        var one = VW0aVm(w, shared);
        var two = VW0aVm(w, shared);
        var own = VW0aVm(w);
        try
        {
            S621Go(one, w.Free);
            S621Go(two, w.Free);
            S621Go(own, w.Free);
            S683eAllow(one);
            int heard = 0;
            two.Changed += () => heard++;
            one.Select([S683eItem(one, "a.txt")]);
            one.StartRename();
            S683eWait(one, one.Rename("b.txt"));
            Pump(() => two.CanUndo, 5);
            True(two.CanUndo && heard > 0, "the other window can undo it, and was told");
            Eq(one.UndoText, two.UndoText, "the same 復原 line");
            False(own.CanUndo, "a window with its own list: nothing");
            S683eAllow(two);
            S683eWait(two, two.Undo());
            True(File.Exists(a), "undone from the other window");
            Pump(() => !one.CanUndo && one.CanRedo, 5);
            True(!one.CanUndo && one.CanRedo, "the first window follows");
        }
        finally
        {
            one.Dispose();
            two.Dispose();
            own.Dispose();
        }
    }

    /// <summary>T1033 (V21 A, W7 A): the 檔案總管 and the 專案畫布 change files in the one place: the same checks (a folder
    /// that does not allow changes, a registered source, a name that is not allowed are refused for both), the same record;
    /// operations.jsonl says "by": "canvas" for the 畫布; the 檔案總管's lines stay as they were.</summary>
    private static void T1033SharedChanges()
    {
        var w = S621Make("vw0a-shared-changes");
        var grants = new GrantStore(w.Data);
        var inUse = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var changes = new LeafFileChanges(w.Places, grants, null, w.Bin, w.Data);
        string docs = w.Places.Documents;
        S621Write(Path.Combine(docs, "a.txt"), "aaa");

        var explorer = changes.For(null);
        var canvas = changes.For(null, by: LeafFileChanges.ByCanvas);
        Eq(("explorer", "canvas"), (explorer.By, canvas.By), "where each one is from");
        var refused = canvas.CreateFolder(docs, "新資料夾");
        True(!refused.Ok && !Directory.Exists(Path.Combine(docs, "新資料夾")), "the 畫布 too: not before changes are allowed here (" + refused.Code + ")");
        Eq(explorer.CreateFolder(docs, "新資料夾").Code, refused.Code, "the same answer as the 檔案總管");
        grants.Add(docs);
        True(canvas.CreateFolder(docs, "畫布的").Ok, "allowed: made from the 畫布");
        True(explorer.CreateFolder(docs, "總管的").Ok, "and from the 檔案總管");
        Eq(explorer.CreateFolder(docs, "a:b").Code, canvas.CreateFolder(docs, "a:b").Code, "a name that is not allowed: the same answer");

        var lines = File.ReadAllLines(changes.For(null).LogPath).Select(l => JsonNode.Parse(l)!.AsObject()).ToList();
        var mine = lines.Single(l => ((string?)l["path"])?.EndsWith("畫布的", StringComparison.Ordinal) == true || ((string?)l["target"])?.EndsWith("畫布的", StringComparison.Ordinal) == true);
        Eq("canvas", (string?)mine["by"], "the 畫布's line says so");
        True(lines.Where(l => (string?)l["by"] is null).Count() >= 3, "the 檔案總管's lines have no \"by\", as before");
        True(lines.All(l => (string?)l["by"] is null or "canvas"), "nothing else");

        // a registered source is not renamed from either
        var withSource = new ExplorerOps(new ExplorerPolicy(w.Places, grants), w.Bin, w.Data, inUse.Contains) { By = LeafFileChanges.ByCanvas };
        inUse.Add(Path.Combine(docs, "a.txt"));
        var item = ExplorerLister.ItemAt(Path.Combine(docs, "a.txt"))!;
        Eq(ExplorerCodes.SourceInUse, withSource.Rename(item, "b.txt").Code, "SOURCE_IN_USE from the 畫布 too");
    }

    private static List<ProjectChange> VW0aHear(ProjectWatcher watcher, Func<List<ProjectChange>, bool> done, Action act, int seconds = 10)
    {
        var heard = new List<ProjectChange>();
        var gate = new object();
        void On(IReadOnlyList<ProjectChange> c)
        {
            lock (gate) heard.AddRange(c);
        }
        watcher.Changed += On;
        try
        {
            act();
            var limit = System.Diagnostics.Stopwatch.StartNew();
            while (limit.Elapsed.TotalSeconds < seconds)
            {
                lock (gate)
                    if (done(heard)) break;
                Thread.Sleep(20);
            }
            Thread.Sleep(400);          // what came after
            lock (gate) return [.. heard];
        }
        finally { watcher.Changed -= On; }
    }

    private static string VW0aSay(IEnumerable<ProjectChange> changes, string root) =>
        string.Join(" ", changes.Select(c => c.Kind + ":" + Path.GetRelativePath(root, c.Path) + (c.From is { } f ? "<" + Path.GetRelativePath(root, f) : "")));

    /// <summary>T1034 (W3 A): the whole project is watched, subfolders too. Made, written, renamed, moved to another
    /// folder (gone here, made there), a folder brought in (with what is in it), a folder removed (with what was in it).
    /// Many changes close together come in few batches. Nothing is written in the folder.</summary>
    private static void T1034WatchLive()
    {
        string root = NewDir("vw0a-watch");
        Directory.CreateDirectory(Path.Combine(root, "sub", "deep"));
        S621Write(Path.Combine(root, "sub", "deep", "d.txt"), "d");
        string outside = NewDir("vw0a-watch-outside");
        Directory.CreateDirectory(Path.Combine(outside, "brought", "in"));
        S621Write(Path.Combine(outside, "brought", "in", "x.txt"), "x");
        using var watcher = new ProjectWatcher([root]);
        True(watcher.Ready.Wait(TimeSpan.FromSeconds(10)), "looked through");
        Eq(3, watcher.KnownCount, "sub, deep, d.txt");
        Eq(1, watcher.LiveRoots.Count, "watched by Windows");

        string a = Path.Combine(root, "sub", "a.txt");
        var heard = VW0aHear(watcher, h => h.Any(c => c.Kind == "created" && c.Path == a), () => File.WriteAllText(a, "a"));
        True(heard.Any(c => c.Kind == "created" && c.Path == a && !c.Folder), "made in a subfolder: " + VW0aSay(heard, root));

        heard = VW0aHear(watcher, h => h.Any(c => c.Kind == "changed"), () => File.AppendAllText(a, "more"));
        Eq("changed:sub\\a.txt", VW0aSay(heard, root), "written: told once");

        string b = Path.Combine(root, "sub", "b.txt");
        heard = VW0aHear(watcher, h => h.Any(c => c.Kind == "renamed"), () => File.Move(a, b));
        Eq("renamed:sub\\b.txt<sub\\a.txt", VW0aSay(heard, root), "renamed in the same folder: the old name too");

        string moved = Path.Combine(root, "sub", "deep", "b.txt");
        heard = VW0aHear(watcher, h => h.Any(c => c.Kind == "created" && c.Path == moved), () => File.Move(b, moved));
        True(heard.Any(c => c.Kind == "deleted" && c.Path == b) && heard.Any(c => c.Kind == "created" && c.Path == moved),
            "moved to another folder: gone here, made there (found again by its number later): " + VW0aSay(heard, root));

        string brought = Path.Combine(root, "brought");
        heard = VW0aHear(watcher, h => h.Any(c => c.Path.EndsWith("x.txt", StringComparison.Ordinal)), () => Directory.Move(Path.Combine(outside, "brought"), brought));
        Eq("created:brought created:brought\\in created:brought\\in\\x.txt", VW0aSay(heard.OrderBy(c => c.Path.Length), root),
            "a folder brought in: Windows tells only the folder; what is in it is told too");

        string renamedFolder = Path.Combine(root, "帶來的");
        heard = VW0aHear(watcher, h => h.Count(c => c.Kind == "renamed") >= 3, () => Directory.Move(brought, renamedFolder));
        Eq("renamed:帶來的<brought renamed:帶來的\\in<brought\\in renamed:帶來的\\in\\x.txt<brought\\in\\x.txt", VW0aSay(heard.OrderBy(c => c.Path.Length), root),
            "a folder renamed: what is in it has new paths too");

        heard = VW0aHear(watcher, h => h.Count(c => c.Kind == "deleted") >= 3, () => Directory.Delete(renamedFolder, recursive: true));
        True(heard.Count(c => c.Kind == "deleted") == 3 && heard.All(c => c.Kind == "deleted"), "a folder removed, with what was in it: " + VW0aSay(heard, root));

        int batches = 0;
        watcher.Changed += _ => Interlocked.Increment(ref batches);
        heard = VW0aHear(watcher, h => h.Count(c => c.Kind == "created") >= 50, () =>
        {
            for (int i = 0; i < 50; i++) File.WriteAllText(Path.Combine(root, "sub", $"many{i:00}.txt"), "m");
        });
        Eq(50, heard.Count(c => c.Kind == "created"), "fifty made, fifty told");
        True(batches <= 5, "close together: in few batches (" + batches + ")");

        var before = Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList();
        Eq(before.Count, watcher.KnownCount, "everything known, and nothing of its own written in the folder");
    }

    /// <summary>T1035 (W3 A): when Windows loses track (too much at once) the folder is looked through again and compared;
    /// a folder that cannot be watched is looked at from time to time instead. A file that is only online is known by its
    /// name (its size and time are not read: Windows would download it). A link is listed, not followed.</summary>
    private static void T1035WatchLookAgain()
    {
        string root = NewDir("vw0a-watch-again");
        S621Write(Path.Combine(root, "keep.txt"), "k");
        S621Write(Path.Combine(root, "gone.txt"), "g");
        S621Write(Path.Combine(root, "online.txt"), "o");
        File.SetAttributes(Path.Combine(root, "online.txt"), FileAttributes.Offline);
        string target = NewDir("vw0a-watch-link-target");
        S621Write(Path.Combine(target, "far.txt"), "far");
        bool linked = MakeJunction(Path.Combine(root, "link"), target);

        using var live = new ProjectWatcher([root]);
        True(live.Ready.Wait(TimeSpan.FromSeconds(10)), "looked through");
        Eq(linked ? 4 : 3, live.KnownCount, "the link is listed, what it points to is not" + (linked ? "" : " (no link could be made here)"));
        var heard = VW0aHear(live, h => h.Count > 1, () =>
        {
            File.Delete(Path.Combine(root, "gone.txt"));
            File.AppendAllText(Path.Combine(root, "keep.txt"), "more");
            live.LoseForTest(root);
        });
        True(heard.Any(c => c.Kind == "deleted" && c.Path.EndsWith("gone.txt", StringComparison.Ordinal)), "looked again: gone.txt is gone: " + VW0aSay(heard, root));
        True(heard.Any(c => c.Kind == "changed" && c.Path.EndsWith("keep.txt", StringComparison.Ordinal)), "keep.txt was written");
        True(live.LookedAgain >= 1, "looked through again");

        using var polled = new ProjectWatcher([root], new ProjectWatchOptions { Live = false, Poll = TimeSpan.FromHours(1) });
        True(polled.Ready.Wait(TimeSpan.FromSeconds(10)), "looked through");
        Eq((0, 1), (polled.LiveRoots.Count, polled.PolledRoots.Count), "not watched by Windows: looked at from time to time");
        heard = VW0aHear(polled, h => h.Any(c => c.Kind == "created"), () =>
        {
            S621Write(Path.Combine(root, "new.txt"), "n");
            File.SetAttributes(Path.Combine(root, "online.txt"), FileAttributes.Normal);
            File.AppendAllText(Path.Combine(root, "online.txt"), "longer now");
            File.SetAttributes(Path.Combine(root, "online.txt"), FileAttributes.Offline);
            polled.PollForTest();
        });
        Eq("created:new.txt", VW0aSay(heard, root), "a new file found; the online-only one is known by its name only");
        File.SetAttributes(Path.Combine(root, "online.txt"), FileAttributes.Normal);
    }

    private static bool MakeJunction(string link, string target)
    {
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target])
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
            p.WaitForExit(10_000);
            return Directory.Exists(link);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    /// <summary>T1036 (W3 A): one watcher per project while one of its views is open: a second view shares it, it stops when
    /// the last one closes, other folders start it again. The 檔案 tab of a project holds one; the ordinary files view none.</summary>
    private static void T1036WatchWhileOpen()
    {
        string one = NewDir("vw0a-watch-p1"), two = NewDir("vw0a-watch-p2");
        using var watchers = new ProjectWatchers();
        var p = Guid.NewGuid();
        var first = watchers.Open(p, [one]);
        var second = watchers.Open(p, [one + "\\"]);
        Eq(1, watchers.Count, "one watcher for both views");
        var w1 = watchers.Of(p)!;
        first.Dispose();
        first.Dispose();
        Eq(w1, watchers.Of(p), "one view still open: still watched (closing twice counts once)");
        var third = watchers.Open(p, [one, two]);
        True(watchers.Of(p) != w1 && watchers.Of(p)!.Roots.Count == 2, "another folder added: watched again with both");
        second.Dispose();
        Eq(1, watchers.Count, "the third view is still open");
        third.Dispose();
        Eq(0, watchers.Count, "the last view closed: not watched");

        var w = S621Make("vw0a-watch-view");
        var vm = VW0aVm(w, watchers: watchers);
        try
        {
            S621Go(vm, w.Free);
            False(vm.WatchingProject, "the ordinary files view: no project watched");
            var scope = new ExplorerScope(p, "畫布試用", [new ExplorerScopeRoot(Guid.NewGuid(), w.Free, true)], false);
            S683eWait(vm, vm.ShowScope(scope, w.Free));
            True(vm.WatchingProject && watchers.Of(p) is not null, "the project's 檔案 tab: its folders watched");
            S683eWait(vm, vm.ShowScope(scope, w.Free));
            Eq(1, watchers.Count, "shown again: the same one");
            S683eWait(vm, vm.ShowScope(null, w.Free));
            True(!vm.WatchingProject && watchers.Count == 0, "back to the files view: stopped");
            S683eWait(vm, vm.ShowScope(scope, w.Free));
        }
        finally { vm.Dispose(); }
        Eq(0, watchers.Count, "the window closed: stopped");
    }
}
