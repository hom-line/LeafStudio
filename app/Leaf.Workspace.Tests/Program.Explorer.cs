using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Workspace.Tests;

/// <summary>S6.21 WS95-WS97 (spec _handoff/S6_21_FILE_EXPLORER_SPEC_zh_TW.md E2, E4, E10 A): what the 檔案總管 reads from
/// the project catalog. The 檔案總管 itself (allowed folders, 資源回收筒, 快速存取) is tested in Shell.Tests T415-T424,
/// because Leaf.Workspace never deletes, never touches the 資源回收筒 and never looks up the person's own folders.</summary>
internal static partial class Program
{
    /// <summary>WS95: the project folders the 檔案總管 lists under 專案資料夾: every folder of every project the local
    /// person can see, with its 可以寫入 setting; an archived project's and a stranger's are left out.</summary>
    private static void WS95ExplorerFolders()
    {
        var (s, p, root, folder) = FilesWorld(writable: false);
        using var _s = s;
        var w = Ok(s.Tree(false), "tree")[0].Workspace;
        var q = Ok(s.CreateProject(w.Id, null, "Q"), "Q");
        string qFolder = NewDir("q-files");
        var qRoot = Ok(s.AddFolder(q.Id, qFolder), "Q's folder");
        Ok(s.FileOps.SetRootAccess(qRoot.Id, RootAccess.ReadWrite), "Q's folder writable");
        var all = Ok(s.FileOps.AllFolders(), "all folders");
        Eq("P,Q", string.Join(",", all.Select(f => f.Project)), "both projects, by name");
        Eq(folder, all[0].Path, "P's folder");
        True(!all[0].Writable && all[1].Writable, "the 可以寫入 setting of each");
        Eq(p.Id, all[0].ProjectId, "the project's id (for 搜尋專案內容)");

        var arch = Ok(s.CreateProject(w.Id, null, "Old"), "a project to archive");
        Ok(s.AddFolder(arch.Id, NewDir("old-files")), "its folder");
        Eq(3, Ok(s.FileOps.AllFolders(), "three").Count, "listed while open");
        Ok(s.Archive(arch.Id, arch.Revision), "archive it");
        Eq(2, Ok(s.FileOps.AllFolders(), "two").Count, "an archived project's folders are left out");

        using var seed = new Seed(s);
        var bob = ActorContext.Create("bob", ActorType.User).Value;
        var bw = Ok(seed.Reg.CreateWorkspace(bob, "bob 的"), "bob's workspace");
        var bp = Ok(seed.Reg.CreateProject(bob, bw.Id, null, "bob 的專案"), "bob's project");
        Ok(seed.Reg.RegisterRoot(bob, bp.Id, NewDir("bob-files"), RootAccess.ReadWrite), "bob's folder");
        Eq(2, Ok(s.FileOps.AllFolders(), "still two").Count, "a project the local person is not in is left out");
    }

    /// <summary>WS96: SOURCE_IN_USE for the 檔案總管: a registered source, and a folder holding one, are in use; other
    /// files, and paths that are not full paths, are not.</summary>
    private static void WS96ExplorerInUse()
    {
        var (s, p, root, folder) = FilesWorld();
        using var _s = s;
        Directory.CreateDirectory(Path.Combine(folder, "src"));
        Write(Path.Combine(folder, "src", "s.pdf"), "%PDF-1.4 x");
        Write(Path.Combine(folder, "free.txt"), "free");
        Ok(s.RegisterSource(p.Id, root.Id, @"src\s.pdf"), "a source");
        True(s.FileOps.IsSourceInUse(Path.Combine(folder, "src", "s.pdf")), "the source");
        True(s.FileOps.IsSourceInUse(Path.Combine(folder, "SRC", "S.PDF")), "case ignored");
        True(s.FileOps.IsSourceInUse(Path.Combine(folder, "src")), "the folder holding it");
        True(s.FileOps.IsSourceInUse(folder), "the project folder itself");
        True(!s.FileOps.IsSourceInUse(Path.Combine(folder, "free.txt")), "another file");
        True(!s.FileOps.IsSourceInUse(@"src\s.pdf") && !s.FileOps.IsSourceInUse(""), "not a full path");
    }

    /// <summary>WS97: a change made in the 檔案總管 inside a project folder is one row of file_operations (detail
    /// "explorer"); brought in from outside, the row is the target's; outside every project folder nothing is recorded.
    /// VW0a (W8 A, the user 2026-12-28: 「Yes, change both」): a delete is recorded too (until version 13 the table kept
    /// mkdir, rename, copy, move and root_access only, and a delete was not).</summary>
    private static void WS97ExplorerRecord()
    {
        var (s, p, root, folder) = FilesWorld();
        using var _s = s;
        string outside = NewDir("outside");
        True(s.FileOps.RecordFromExplorer("mkdir", Path.Combine(folder, "新資料夾"), Path.Combine(folder, "新資料夾"), "ok"), "mkdir recorded");
        True(s.FileOps.RecordFromExplorer("move", Path.Combine(folder, "a.txt"), Path.Combine(folder, "sub", "a.txt"), "ok"), "move recorded");
        True(s.FileOps.RecordFromExplorer("copy", Path.Combine(outside, "b.txt"), Path.Combine(folder, "b.txt"), "ok"), "a copy in from outside is recorded");
        True(!s.FileOps.RecordFromExplorer("copy", Path.Combine(outside, "b.txt"), Path.Combine(outside, "c.txt"), "ok"), "outside: nothing");
        True(s.FileOps.RecordFromExplorer("delete", Path.Combine(folder, "a.txt"), null, "ok"), "a delete is recorded (VW0a, W8 A)");
        var all = Ops(s, p.Id);
        Eq("delete", all[0].Action, "the delete is the newest row");
        Eq(("a.txt", "explorer", "ok"), (all[0].Path, all[0].Detail, all[0].Result), "its path, detail and result");
        var ops = all.Skip(1).ToList();
        Eq("copy,move,mkdir,root_access", string.Join(",", ops.Select(o => o.Action)), "three rows, newest first (after making the folder writable)");
        Eq("b.txt", ops[0].Path, "the copy's row is the target's");
        Eq("explorer:from_outside", ops[0].Detail, "and says it came from outside");
        Eq("a.txt", ops[1].Path, "the move's source");
        Eq(@"sub\a.txt", ops[1].TargetPath, "and its target");
        True(ops.Take(3).All(o => o.RootId == root.Id && o.Result == "ok"), "the project folder, ok");
        Eq("explorer", ops[2].Detail, "detail says the 檔案總管 did it");
    }

    /// <summary>WS130 (VW0a, W7 A): a change made on the 專案畫布 says so in detail ("canvas", "canvas:from_outside"); a
    /// word that is not one of the two is written as "explorer"; without one it is "explorer", as before.</summary>
    private static void WS130CanvasRecord()
    {
        var (s, p, _, folder) = FilesWorld();
        using var _s = s;
        string outside = NewDir("outside");
        True(s.FileOps.RecordFromExplorer("mkdir", Path.Combine(folder, "畫布"), Path.Combine(folder, "畫布"), "ok", by: "canvas"), "from the 畫布");
        True(s.FileOps.RecordFromExplorer("copy", Path.Combine(outside, "b.txt"), Path.Combine(folder, "b.txt"), "ok", by: "canvas"), "brought in on the 畫布");
        True(s.FileOps.RecordFromExplorer("mkdir", Path.Combine(folder, "x"), Path.Combine(folder, "x"), "ok", by: "anything"), "another word");
        True(s.FileOps.RecordFromExplorer("mkdir", Path.Combine(folder, "y"), Path.Combine(folder, "y"), "ok"), "none");
        var ops = Ops(s, p.Id);
        Eq("explorer,explorer,canvas:from_outside,canvas", string.Join(",", ops.Take(4).Select(o => o.Detail)), "newest first");
    }
}
