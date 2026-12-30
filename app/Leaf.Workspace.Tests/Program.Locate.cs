using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Workspace;

namespace Leaf.Workspace.Tests;

/// <summary>VW0b (spec _handoff/VW0B_PREVIEW_DRAG_SPEC_zh_TW.md 5, W12 A): where a file is, both ways; and the preview's checks.</summary>
internal static partial class Program
{
    /// <summary>WS138 (W12 A): IdOf gives the project and Leaf ID of a file in a project folder (no ID yet: none, the project
    /// still), of a reference, or nothing; PathOf gives where an ID is now, after a rename too; a missing file keeps its last
    /// known place; an unknown ID gives nothing. Only the catalog is read.</summary>
    private static void WS138Locate()
    {
        var (s, p, root, folder) = FilesWorld();
        using var _s = s;
        Write(Path.Combine(folder, "a.txt"), "a");
        var before = s.FileOps.IdOf(Path.Combine(folder, "a.txt"));
        True(before is { Asset: null, Reference: false } && before.Project == p.Id, "in the project, no ID yet");
        Ok(s.FileOps.BuildAssets(p.Id), "build");
        var a = AssetAt(s, p.Id, Path.Combine(folder, "a.txt"));
        var at = s.FileOps.IdOf(Path.Combine(folder, "A.TXT"));
        Eq((p.Id, (Guid?)a.Id, false, "ok"), (at!.Project, at.Asset, at.Reference, at.State), "its project and ID, the case not minding");
        Eq((Path.Combine(folder, "a.txt"), "ok"), (s.FileOps.PathOf(a.Id)!.FullPath, s.FileOps.PathOf(a.Id)!.State), "PathOf");
        File.Move(Path.Combine(folder, "a.txt"), Path.Combine(folder, "b.txt"));
        s.FileOps.RecordFromExplorer("rename", Path.Combine(folder, "a.txt"), Path.Combine(folder, "b.txt"), "ok");
        Eq(Path.Combine(folder, "b.txt"), s.FileOps.PathOf(a.Id)!.FullPath, "after a rename: the same ID, the new place");
        string outside = Path.Combine(NewDir("locate-outside"), "ref.txt");
        Write(outside, "r");
        True(s.FileOps.IdOf(outside) is null, "outside every project: nothing");
        var r = Ok(s.FileOps.AddReference(p.Id, outside), "a reference");
        Eq((p.Id, (Guid?)r.Id, true), (s.FileOps.IdOf(outside)!.Project, s.FileOps.IdOf(outside)!.Asset, s.FileOps.IdOf(outside)!.Reference), "a reference");
        File.Delete(Path.Combine(folder, "b.txt"));
        s.FileOps.RecordFromExplorer("delete", Path.Combine(folder, "b.txt"), null, "ok");
        Eq(("missing", Path.Combine(folder, "b.txt")), (s.FileOps.PathOf(a.Id)!.State, s.FileOps.PathOf(a.Id)!.FullPath), "missing: its last known place");
        True(s.FileOps.PathOf(Guid.NewGuid()) is null, "an unknown ID: nothing");
        True(s.FileOps.IdOf("relative\\a.txt") is null && s.FileOps.IdOf("") is null, "not a full path: nothing");
    }

    /// <summary>WS139 (W9 A): PreviewPath has Preview's checks without reading the file: a listed file gives its full path; one
    /// changed since it was listed, a folder, or a root of another person: refused.</summary>
    private static void WS139PreviewPath()
    {
        var (s, p, root, folder) = FilesWorld(writable: false);
        using var _s = s;
        Write(Path.Combine(folder, "a.png"), "not really a picture");
        var entry = Entry(s, root.Id, "a.png");
        Eq(Path.Combine(folder, "a.png"), Ok(s.FileOps.PreviewPath(root.Id, entry), "listed"), "its full path");
        File.WriteAllText(Path.Combine(folder, "a.png"), "changed since, longer than before");
        True(!s.FileOps.PreviewPath(root.Id, entry).Ok, "changed since it was listed: refused");
        Directory.CreateDirectory(Path.Combine(folder, "sub"));
        True(!s.FileOps.PreviewPath(root.Id, entry with { IsFolder = true }).Ok, "a folder: refused");
        True(!s.FileOps.PreviewPath(new RootId(Guid.NewGuid()), Entry(s, root.Id, "a.png")).Ok, "an unknown root: refused");
    }
}
