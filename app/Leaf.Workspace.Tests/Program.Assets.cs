using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Workspace;

namespace Leaf.Workspace.Tests;

/// <summary>VW0a part 2 (spec _handoff/VW0_EXPLORER_BASE_SPEC_zh_TW.md 2, 4, 6; W1, W2, W4, W5, W8 A): file IDs, references and
/// the wider file_operations.</summary>
internal static partial class Program
{
    private static FileAssetInfo AssetAt(WorkspaceService s, ProjectId p, string full) =>
        Ok(s.FileOps.Assets(p), "assets").Single(a => string.Equals(a.FullPath, full, StringComparison.OrdinalIgnoreCase));

    private static string Kinds(WorkspaceService s, Guid asset) => string.Join(",", Ok(s.FileOps.AssetEvents(asset), "events").Select(e => e.Kind + ":" + e.By));

    /// <summary>WS131 (W1 A): every file and folder of the project's folders gets an ID, with Windows' file number on NTFS; a
    /// second build adds nothing; at the limit the folders not gone into are counted. Nothing is written to the folder.</summary>
    private static void WS131BuildAssets()
    {
        var (s, p, _, folder) = FilesWorld();
        using var _s = s;
        Directory.CreateDirectory(Path.Combine(folder, "docs", "內頁"));
        Write(Path.Combine(folder, "a.txt"), "a");
        Write(Path.Combine(folder, "docs", "b.txt"), "bb");
        Write(Path.Combine(folder, "docs", "內頁", "c.txt"), "ccc");
        string before = string.Join("|", Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories).Order());
        True(!s.FileOps.HasAssets(p.Id), "none before");
        var built = Ok(s.FileOps.BuildAssets(p.Id), "build");
        Eq((5, 0, false), (built.Added, built.Known, built.Cut), "two folders and three files");
        True(s.FileOps.HasAssets(p.Id), "built");
        var b = AssetAt(s, p.Id, Path.Combine(folder, "docs", "b.txt"));
        Eq(("docs\\b.txt", false, 2L, "ok"), (b.RelPath, b.Folder, b.Length, b.State), "the file's place, size and state");
        True(b.Volume is { Length: 8 } && b.Index is { Length: 16 }, "Windows' file number on this NTFS drive");
        Eq((string?)null, b.Sha256, "with a file number no SHA-256 is needed");
        Eq("found:scan", Kinds(s, b.Id), "found by the build");
        True(AssetAt(s, p.Id, Path.Combine(folder, "docs")).Folder, "a folder has an ID too");
        var again = Ok(s.FileOps.BuildAssets(p.Id), "again");
        Eq((0, 5), (again.Added, again.Known), "a second build keeps the IDs");
        Eq(b.Id, AssetAt(s, p.Id, Path.Combine(folder, "docs", "b.txt")).Id, "the same ID");
        Eq(before, string.Join("|", Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories).Order()), "nothing written to the folder");

        var (s2, p2, _, folder2) = FilesWorld();
        using var _s2 = s2;
        for (int i = 0; i < 3; i++) Directory.CreateDirectory(Path.Combine(folder2, "d" + i, "inner"));
        var cut = Ok(s2.FileOps.BuildAssets(p2.Id, max: 4), "at most 4");
        True(cut.Cut && cut.Added == 4 && cut.NotDone >= 2, "the limit: 4 built, the rest of the folders counted (" + cut.NotDone + ")");
    }

    /// <summary>WS132 (W2 step 1): what Leaf itself changes is followed directly, said to no one: 改名 and 搬移 keep the ID
    /// (a folder's files move with it), a new file or folder gets one, 刪除 is 找不到.</summary>
    private static void WS132LeafChanges()
    {
        var (s, p, _, folder) = FilesWorld();
        using var _s = s;
        Directory.CreateDirectory(Path.Combine(folder, "docs"));
        Write(Path.Combine(folder, "docs", "b.txt"), "b");
        Write(Path.Combine(folder, "a.txt"), "a");
        Ok(s.FileOps.BuildAssets(p.Id), "build");
        var a = AssetAt(s, p.Id, Path.Combine(folder, "a.txt"));
        File.Move(Path.Combine(folder, "a.txt"), Path.Combine(folder, "A2.txt"));
        True(s.FileOps.RecordFromExplorer("rename", Path.Combine(folder, "a.txt"), Path.Combine(folder, "A2.txt"), "ok"), "renamed");
        Eq(a.Id, AssetAt(s, p.Id, Path.Combine(folder, "A2.txt")).Id, "the same ID after 改名");
        File.Move(Path.Combine(folder, "A2.txt"), Path.Combine(folder, "docs", "A2.txt"));
        True(s.FileOps.RecordFromExplorer("move", Path.Combine(folder, "A2.txt"), Path.Combine(folder, "docs", "A2.txt"), "ok"), "moved");
        Eq("found:scan,renamed:leaf,moved:leaf", Kinds(s, a.Id), "what happened, by Leaf");
        var b = AssetAt(s, p.Id, Path.Combine(folder, "docs", "b.txt"));
        Directory.Move(Path.Combine(folder, "docs"), Path.Combine(folder, "文件"));
        True(s.FileOps.RecordFromExplorer("rename", Path.Combine(folder, "docs"), Path.Combine(folder, "文件"), "ok"), "a folder renamed");
        Eq((b.Id, "文件\\b.txt"), (AssetAt(s, p.Id, Path.Combine(folder, "文件", "b.txt")).Id, AssetAt(s, p.Id, Path.Combine(folder, "文件", "b.txt")).RelPath), "its files move with it");
        Write(Path.Combine(folder, "new.txt"), "n");
        True(s.FileOps.RecordFromExplorer("newfile", Path.Combine(folder, "new.txt"), Path.Combine(folder, "new.txt"), "ok"), "a new file");
        Eq("found:leaf", Kinds(s, AssetAt(s, p.Id, Path.Combine(folder, "new.txt")).Id), "it gets an ID");
        File.Delete(Path.Combine(folder, "new.txt"));
        True(s.FileOps.RecordFromExplorer("delete", Path.Combine(folder, "new.txt"), null, "ok"), "deleted");
        Eq("missing", AssetAt(s, p.Id, Path.Combine(folder, "new.txt")).State, "a deleted file is 找不到");
        Write(Path.Combine(folder, "failed.txt"), "f");
        True(s.FileOps.RecordFromExplorer("newfile", Path.Combine(folder, "failed.txt"), Path.Combine(folder, "failed.txt"), LeafErrors.FileExists.Code), "failed");
        True(Ok(s.FileOps.Assets(p.Id), "assets").All(x => !x.FullPath.EndsWith("failed.txt", StringComparison.Ordinal)), "a change that failed is not followed");
    }

    /// <summary>WS133 (W2 steps 2, 3, 5): outside Leaf. A rename the watcher saw is followed by its old name; a file moved to
    /// another folder is the same one by Windows' file number; a folder moved takes its files and is said once; moved out of
    /// the project folders: 找不到.</summary>
    private static void WS133WatcherChanges()
    {
        var (s, p, _, folder) = FilesWorld();
        using var _s = s;
        Directory.CreateDirectory(Path.Combine(folder, "in"));
        Directory.CreateDirectory(Path.Combine(folder, "box"));
        Write(Path.Combine(folder, "a.txt"), "a");
        Write(Path.Combine(folder, "box", "x.txt"), "x");
        Ok(s.FileOps.BuildAssets(p.Id), "build");
        var a = AssetAt(s, p.Id, Path.Combine(folder, "a.txt"));
        string b = Path.Combine(folder, "b.txt");
        File.Move(Path.Combine(folder, "a.txt"), b);
        var said = Ok(s.FileOps.FollowWatcher(p.Id, [new AssetChange("renamed", b, false, Path.Combine(folder, "a.txt"))]), "renamed");
        Eq((a.Id, Path.Combine(folder, "a.txt"), b), (said.Single().Asset, said.Single().OldPath, said.Single().NewPath), "found again, and said");
        Eq(a.Id, AssetAt(s, p.Id, b).Id, "the same ID");
        string inside = Path.Combine(folder, "in", "b.txt");
        File.Move(b, inside);
        said = Ok(s.FileOps.FollowWatcher(p.Id, [new AssetChange("deleted", b, false), new AssetChange("created", inside, false)]), "moved");
        Eq((a.Id, inside), (said.Single().Asset, AssetAt(s, p.Id, inside).FullPath), "the same file by its file number");
        Eq("found:scan,renamed:watcher,missing:watcher,moved:watcher", Kinds(s, a.Id), "what happened, seen by the watcher");
        var x = AssetAt(s, p.Id, Path.Combine(folder, "box", "x.txt"));
        var box = AssetAt(s, p.Id, Path.Combine(folder, "box"));
        string moved = Path.Combine(folder, "in", "box");
        Directory.Move(Path.Combine(folder, "box"), moved);
        said = Ok(s.FileOps.FollowWatcher(p.Id, [
            new AssetChange("deleted", Path.Combine(folder, "box"), true), new AssetChange("deleted", Path.Combine(folder, "box", "x.txt"), false),
            new AssetChange("created", moved, true), new AssetChange("created", Path.Combine(moved, "x.txt"), false)]), "a folder moved");
        Eq(box.Id, said.Single().Asset, "said once, for the folder");
        Eq((x.Id, "ok"), (AssetAt(s, p.Id, Path.Combine(moved, "x.txt")).Id, AssetAt(s, p.Id, Path.Combine(moved, "x.txt")).State), "its file came with it");
        string outside = Path.Combine(NewDir("away"), "b.txt");
        File.Move(inside, outside);
        said = Ok(s.FileOps.FollowWatcher(p.Id, [new AssetChange("deleted", inside, false)]), "moved out");
        Eq(0, said.Count, "nothing said");
        Eq("missing", AssetAt(s, p.Id, inside).State, "moved out of the project: 找不到");
        Write(Path.Combine(folder, "fresh.txt"), "f");
        Ok(s.FileOps.FollowWatcher(p.Id, [new AssetChange("created", Path.Combine(folder, "fresh.txt"), false)]), "a new one");
        Eq("found:watcher", Kinds(s, AssetAt(s, p.Id, Path.Combine(folder, "fresh.txt")).Id), "a new file gets an ID");

        var (s2, p2, _, folder2) = FilesWorld();
        using var _s2 = s2;
        Write(Path.Combine(folder2, "q.txt"), "q");
        Eq(0, Ok(s2.FileOps.FollowWatcher(p2.Id, [new AssetChange("created", Path.Combine(folder2, "q.txt"), false)]), "not built").Count, "before the build");
        True(!s2.FileOps.HasAssets(p2.Id), "nothing followed before the IDs are built");
    }

    /// <summary>WS134 (W2 step 4): without Windows' file numbers (a FAT memory stick) a file that went and came back is the same
    /// one when its size, time and SHA-256 are; the same size and time with other content is not.</summary>
    private static void WS134NoFileNumber()
    {
        FileIdentity.Pretend = _ => null;
        try
        {
            var (s, p, _, folder) = FilesWorld();
            using var _s = s;
            Directory.CreateDirectory(Path.Combine(folder, "in"));
            Write(Path.Combine(folder, "a.txt"), "alpha");
            Write(Path.Combine(folder, "c.txt"), "gamma");
            Ok(s.FileOps.BuildAssets(p.Id), "build");
            var a = AssetAt(s, p.Id, Path.Combine(folder, "a.txt"));
            True(a.Index is null && a.Sha256 is { Length: 64 }, "no file number: the SHA-256 is kept");
            string to = Path.Combine(folder, "in", "a.txt");
            File.Move(Path.Combine(folder, "a.txt"), to);
            var said = Ok(s.FileOps.FollowWatcher(p.Id, [new AssetChange("deleted", Path.Combine(folder, "a.txt"), false), new AssetChange("created", to, false)]), "moved");
            Eq(a.Id, said.Single().Asset, "the same by size, time and SHA-256");
            var c = AssetAt(s, p.Id, Path.Combine(folder, "c.txt"));
            var when = File.GetLastWriteTimeUtc(Path.Combine(folder, "c.txt"));
            File.Delete(Path.Combine(folder, "c.txt"));
            string other = Path.Combine(folder, "in", "c.txt");
            Write(other, "GAMMA");
            File.SetLastWriteTimeUtc(other, when);
            said = Ok(s.FileOps.FollowWatcher(p.Id, [new AssetChange("deleted", Path.Combine(folder, "c.txt"), false), new AssetChange("created", other, false)]), "other content");
            Eq(0, said.Count, "not the same file");
            Eq("missing", AssetAt(s, p.Id, Path.Combine(folder, "c.txt")).State, "the old one stays 找不到");
            True(AssetAt(s, p.Id, other).Id != c.Id, "the new one is a file of its own");
        }
        finally { FileIdentity.Pretend = null; }
    }

    /// <summary>WS135 (W2 A 不是這個): the file found again goes back to where it was as 找不到; what is at the new place is a file
    /// of its own. Only a file found again by the watcher can be undone.</summary>
    private static void WS135NotThis()
    {
        var (s, p, _, folder) = FilesWorld();
        using var _s = s;
        Directory.CreateDirectory(Path.Combine(folder, "in"));
        Write(Path.Combine(folder, "a.txt"), "a");
        Ok(s.FileOps.BuildAssets(p.Id), "build");
        var a = AssetAt(s, p.Id, Path.Combine(folder, "a.txt"));
        Code(LeafErrors.RegistryNotFound, s.FileOps.NotThis(a.Id), "nothing to undo yet");
        string to = Path.Combine(folder, "in", "a.txt");
        File.Move(Path.Combine(folder, "a.txt"), to);
        Ok(s.FileOps.FollowWatcher(p.Id, [new AssetChange("deleted", Path.Combine(folder, "a.txt"), false), new AssetChange("created", to, false)]), "moved");
        var back = Ok(s.FileOps.NotThis(a.Id), "不是這個");
        Eq((a.Id, Path.Combine(folder, "a.txt"), "missing"), (back.Id, back.FullPath, back.State), "back where it was, 找不到");
        var fresh = AssetAt(s, p.Id, to);
        True(fresh.Id != a.Id && fresh.State == "ok", "the file at the new place is one of its own");
        Eq("found:leaf", Kinds(s, fresh.Id), "found, by Leaf");
        True(File.Exists(to), "the file itself is not touched");
        Code(LeafErrors.RegistryNotFound, s.FileOps.NotThis(Guid.NewGuid()), "an unknown ID");
    }

    /// <summary>WS136 (W4, W5 A): a reference is a file outside the project folders, kept by its full path. Changed: changed
    /// until 知道了; gone: missing; back as it was: ok. Inside the project folders, or where the caller's rule says no: refused.</summary>
    private static void WS136References()
    {
        var (s, p, _, folder) = FilesWorld();
        using var _s = s;
        string outside = NewDir("references");
        string file = Path.Combine(outside, "圖.txt");
        Write(file, "one");
        var r = Ok(s.FileOps.AddReference(p.Id, file), "a reference");
        Eq((true, file, "ok"), (r.IsReference, r.FullPath, r.State), "kept by its full path");
        Eq(r.Id, Ok(s.FileOps.AddReference(p.Id, file), "again").Id, "the same file once");
        Write(Path.Combine(folder, "in.txt"), "i");
        Code(LeafErrors.RootInvalid, s.FileOps.AddReference(p.Id, Path.Combine(folder, "in.txt")), "inside the project folders", "inside_project");
        Code(LeafErrors.RootInvalid, s.FileOps.AddReference(p.Id, file, _ => "ai.pick.leaf"), "the caller's rule", "ai.pick.leaf");
        Code(LeafErrors.RootInvalid, s.FileOps.AddReference(p.Id, "relative.txt"), "not a full path");
        Eq(0, Ok(s.FileOps.CheckReferences(p.Id), "check").Count, "as it was");
        Write(file, "two, longer");
        var changed = Ok(s.FileOps.CheckReferences(p.Id), "changed").Single();
        Eq((r.Id, "changed"), (changed.Id, changed.State), "● 原件已更新");
        Eq("changed", Ok(s.FileOps.CheckReferences(p.Id), "still").Single().State, "until 知道了");
        Eq("ok", Ok(s.FileOps.KnowChange(r.Id), "知道了").State, "知道了");
        Eq(0, Ok(s.FileOps.CheckReferences(p.Id), "after").Count, "ok again");
        string keep = file + ".kept";
        File.Move(file, keep);
        Eq("missing", Ok(s.FileOps.CheckReferences(p.Id), "gone").Single().State, "gone: 找不到");
        File.Move(keep, file);
        Eq(0, Ok(s.FileOps.CheckReferences(p.Id), "back").Count, "back as it was: ok");
        Eq("found:leaf,changed:scan,found:leaf,missing:scan,found:scan", Kinds(s, r.Id), "what happened");
        True(Ok(s.FileOps.Assets(p.Id), "assets").Count(a => a.IsReference) == 1, "one reference");
    }

    /// <summary>WS137 (W8 A): 新檔案, 刪除, 永久刪除 and 復原 are rows of the project's file_operations; 復原 says what it turned back.</summary>
    private static void WS137RecordsMore()
    {
        var (s, p, _, folder) = FilesWorld();
        using var _s = s;
        True(s.FileOps.RecordFromExplorer("newfile", Path.Combine(folder, "n.txt"), Path.Combine(folder, "n.txt"), "ok"), "newfile");
        True(s.FileOps.RecordFromExplorer("delete_forever", Path.Combine(folder, "n.txt"), null, "ok"), "delete_forever");
        True(s.FileOps.RecordFromExplorer("restore", Path.Combine(folder, "b.txt"), Path.Combine(folder, "a.txt"), "ok", undid: "rename"), "restore");
        True(s.FileOps.RecordFromExplorer("restore", Path.Combine(folder, "c.txt"), null, "ok", by: "canvas", undid: "delete"), "restore on the canvas");
        True(s.FileOps.RecordFromExplorer("restore", Path.Combine(folder, "d.txt"), null, "ok", undid: "Bad Word!"), "a strange word");
        True(!s.FileOps.RecordFromExplorer("format", Path.Combine(folder, "d.txt"), null, "ok"), "an action that does not exist");
        var ops = Ops(s, p.Id).Take(5).ToList();
        Eq("restore,restore,restore,delete_forever,newfile", string.Join(",", ops.Select(o => o.Action)), "newest first");
        Eq("explorer,canvas:delete,explorer:rename", string.Join(",", ops.Take(3).Select(o => o.Detail)), "復原 says what it turned back; a strange word is left out");
        Eq("a.txt", ops[2].TargetPath, "where it went back to");
    }
}
