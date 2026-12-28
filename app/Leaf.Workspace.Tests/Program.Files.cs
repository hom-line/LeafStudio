using System.Text;
using System.Text.RegularExpressions;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Workspace.Tests;

/// <summary>S6.10 WS13-WS24 (spec _handoff/S6_10_WORKSPACE_FILES_SPEC_zh_TW.md 4.4): writing in project folders, the
/// preview, the search box and the file operation record.</summary>
internal static partial class Program
{
    /// <summary>A service with workspace W, project P and a folder of P (writable unless asked otherwise).</summary>
    private static (WorkspaceService S, ProjectInfo P, RootInfo Root, string Folder) FilesWorld(bool writable = true)
    {
        var (s, _, _) = Open();
        var w = Ok(s.CreateWorkspace("W"), "workspace");
        var p = Ok(s.CreateProject(w.Id, null, "P"), "P");
        string folder = NewDir("files");
        var root = Ok(s.AddFolder(p.Id, folder), "add the folder");
        if (writable) root = Ok(s.FileOps.SetRootAccess(root.Id, RootAccess.ReadWrite), "make it writable");
        return (s, p, root, folder);
    }

    /// <summary>The listed entry of <paramref name="relative"/> (as the page would have it).</summary>
    private static FileEntry Entry(WorkspaceService s, RootId root, string relative)
    {
        string parent = Path.GetDirectoryName(relative) ?? "";
        return Ok(s.Files(root, parent), "list " + parent).Entries.Single(e => string.Equals(e.RelativePath, relative, StringComparison.OrdinalIgnoreCase));
    }

    private static List<FileOperationInfo> Ops(WorkspaceService s, ProjectId p) => Ok(s.FileOps.Recent(p), "record").ToList();

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    // ------------------------------------------------------------------ WS13 folder access (X2 A)

    private static void WS13Access()
    {
        var (s, p, root, folder) = FilesWorld(writable: false);
        using var _s = s;
        Write(Path.Combine(folder, "a.txt"), "a");
        Eq(RootAccess.Read, root.Access, "added read-only");
        var a = Entry(s, root.Id, "a.txt");
        Code(LeafErrors.RootReadOnly, s.FileOps.CreateFolder(root.Id, "", "new"), "no folder in a read-only folder");
        Code(LeafErrors.RootReadOnly, s.FileOps.Rename(root.Id, a, "b.txt"), "no rename");
        Code(LeafErrors.RootReadOnly, s.FileOps.Copy(root.Id, [a], root.Id, "", ConflictChoice.Ask), "no copy into it");
        Code(LeafErrors.RootReadOnly, s.FileOps.Move(root.Id, [a], root.Id, "", ConflictChoice.Ask), "no move into it");
        Eq("a.txt", string.Join(",", Directory.GetFileSystemEntries(folder).Select(Path.GetFileName)), "nothing changed");
        Eq(0, Ops(s, p.Id).Count, "refused before anything: nothing recorded");

        var rw = Ok(s.FileOps.SetRootAccess(root.Id, RootAccess.ReadWrite), "改成可以寫入");
        Eq(RootAccess.ReadWrite, rw.Access, "writable");
        Eq(RootAccess.ReadWrite, Ok(s.Content(p.Id), "content").Roots.Single().Access, "the page sees it");
        Ok(s.FileOps.CreateFolder(root.Id, "", "new"), "now a folder can be made");
        Ok(s.FileOps.SetRootAccess(root.Id, RootAccess.Read), "改回唯讀");
        Code(LeafErrors.RootReadOnly, s.FileOps.CreateFolder(root.Id, "", "new2"), "read-only again");
        Eq("root_access,mkdir,root_access", string.Join(",", Ops(s, p.Id).Select(o => o.Action)), "recorded, newest first (the refusals before were not)");

        // Someone else's project where the local person is only an editor or a viewer.
        using var seed = new Seed(s);
        var bob = ActorContext.Create("bob", ActorType.User).Value;
        var bw = Ok(seed.Reg.CreateWorkspace(bob, "bob 的"), "bob's workspace");
        var bp = Ok(seed.Reg.CreateProject(bob, bw.Id, null, "bob 的專案"), "bob's project");
        Ok(seed.Reg.AddMember(bob, bp.Id, "local-user", MemberRole.Editor), "the local person is an editor");
        string shared = NewDir("shared");
        var broot = Ok(s.AddFolder(bp.Id, shared), "an editor adds a folder");
        Code(LeafErrors.RegistryAccessDenied, s.FileOps.SetRootAccess(broot.Id, RootAccess.ReadWrite), "an editor cannot make it writable (Manage)");
        Ok(seed.Reg.SetRootAccess(bob, broot.Id, RootAccess.ReadWrite), "the owner makes it writable");
        Ok(s.FileOps.CreateFolder(broot.Id, "", "from-editor"), "an editor writes in a writable folder");
        Ok(seed.Reg.AddMember(bob, bp.Id, "local-user", MemberRole.Viewer), "now only a viewer");
        Code(LeafErrors.RegistryAccessDenied, s.FileOps.CreateFolder(broot.Id, "", "from-viewer"), "a viewer cannot write (Edit)");
        True(!Directory.Exists(Path.Combine(shared, "from-viewer")), "nothing made");
        Ok(seed.Reg.RemoveMember(bob, bp.Id, "local-user"), "not a member any more");
        Code(LeafErrors.RegistryNotFound, s.FileOps.CreateFolder(broot.Id, "", "x"), "a stranger: not found");
        Code(LeafErrors.RegistryNotFound, s.FileOps.SetRootAccess(broot.Id, RootAccess.Read), "a stranger cannot change it");
    }

    // ------------------------------------------------------------------ WS14 新資料夾 and names (X4 A)

    private static void WS14Folder()
    {
        var (s, p, root, folder) = FilesWorld();
        using var _s = s;
        Eq("docs", Ok(s.FileOps.CreateFolder(root.Id, "", "docs"), "a folder"), "its relative path");
        Eq("docs\\內頁", Ok(s.FileOps.CreateFolder(root.Id, "docs", "內頁"), "a folder inside it"), "inside");
        True(Directory.Exists(Path.Combine(folder, "docs", "內頁")), "made on disk");
        Code(LeafErrors.FileExists, s.FileOps.CreateFolder(root.Id, "", "docs"), "the same name again");
        Code(LeafErrors.FileExists, s.FileOps.CreateFolder(root.Id, "", "DOCS"), "the same name in other letters");
        Write(Path.Combine(folder, "a.txt"), "a");
        Code(LeafErrors.FileExists, s.FileOps.CreateFolder(root.Id, "", "a.txt"), "a file of that name");
        foreach (var bad in new[] { "", " ", "CON", "nul", "nul.txt", "LPT1", "a<b", "a>b", "a:b", "a\"b", "a/b", "a\\b", "a|b", "a?b", "a*b", "end.", "end ", " start",
                     ".", "..", new string('長', 201), "tab\tx" })
            Code(LeafErrors.FileNameInvalid, s.FileOps.CreateFolder(root.Id, "", bad), "bad name [" + bad + "]");
        Ok(s.FileOps.CreateFolder(root.Id, "", new string('長', 200)), "200 characters is allowed");
        Code(LeafErrors.SourceOutsideRoot, s.FileOps.CreateFolder(root.Id, "..", "up"), "not above the folder");
        Code(LeafErrors.SourceOutsideRoot, s.FileOps.CreateFolder(root.Id, "missing", "x"), "a parent that is not there");
        Code(LeafErrors.SourceOutsideRoot, s.FileOps.CreateFolder(root.Id, "a.txt", "x"), "a file as the parent");
        string outside = NewDir("outside");
        Junction(Path.Combine(folder, "link"), outside);
        Code(LeafErrors.RootReparsePoint, s.FileOps.CreateFolder(root.Id, "link", "x"), "not through a junction");
        Eq(0, Directory.GetFileSystemEntries(outside).Length, "nothing made through the junction");
        var ops = Ops(s, p.Id).Where(o => o.Action == "mkdir").ToList();
        Eq(3, ops.Count(o => o.Result == "ok"), "three folders made, three rows ok");
        True(ops.Any(o => o.Result == LeafErrors.FileNameInvalid.Code) && ops.Any(o => o.Result == LeafErrors.FileExists.Code) && ops.Any(o => o.Result == LeafErrors.RootReparsePoint.Code),
            "the refusals are recorded with their codes");
    }

    // ------------------------------------------------------------------ WS15 改名 (X4, X5 A)

    private static void WS15Rename()
    {
        var (s, p, root, folder) = FilesWorld();
        using var _s = s;
        Write(Path.Combine(folder, "a.txt"), "a");
        Write(Path.Combine(folder, "b.txt"), "b");
        Write(Path.Combine(folder, "src", "s.pdf"), "%PDF-1.4 s");
        Write(Path.Combine(folder, "plain", "p.txt"), "p");
        Eq("c.txt", Ok(s.FileOps.Rename(root.Id, Entry(s, root.Id, "a.txt"), "c.txt"), "rename"), "its new path");
        True(File.Exists(Path.Combine(folder, "c.txt")) && !File.Exists(Path.Combine(folder, "a.txt")), "renamed on disk");
        Code(LeafErrors.FileExists, s.FileOps.Rename(root.Id, Entry(s, root.Id, "c.txt"), "b.txt"), "not over another file");
        Eq("b", File.ReadAllText(Path.Combine(folder, "b.txt")), "the other file is untouched");
        Eq("C.TXT", Ok(s.FileOps.Rename(root.Id, Entry(s, root.Id, "c.txt"), "C.TXT"), "only the case"), "the case can change");
        True(Directory.GetFiles(folder).Any(f => Path.GetFileName(f) == "C.TXT"), "the new case on disk");
        Code(LeafErrors.FileNameInvalid, s.FileOps.Rename(root.Id, Entry(s, root.Id, "b.txt"), "x?.txt"), "a bad name");
        Code(LeafErrors.FileNameInvalid, s.FileOps.Rename(root.Id, Entry(s, root.Id, "b.txt"), "AUX.txt"), "a device name");
        Eq("plain2", Ok(s.FileOps.Rename(root.Id, Entry(s, root.Id, "plain"), "plain2"), "a folder"), "a folder is renamed");

        var listed = Entry(s, root.Id, "b.txt");
        File.AppendAllText(Path.Combine(folder, "b.txt"), " changed");
        Code(LeafErrors.FileChanged, s.FileOps.Rename(root.Id, listed, "d.txt"), "changed after listing");
        True(File.Exists(Path.Combine(folder, "b.txt")), "not renamed");

        Ok(s.RegisterSource(p.Id, root.Id, "src\\s.pdf"), "a source");
        Code(LeafErrors.SourceInUse, s.FileOps.Rename(root.Id, Entry(s, root.Id, "src\\s.pdf"), "t.pdf"), "a source is not renamed");
        Code(LeafErrors.SourceInUse, s.FileOps.Rename(root.Id, Entry(s, root.Id, "src"), "src2"), "nor the folder that holds it");
        True(File.Exists(Path.Combine(folder, "src", "s.pdf")), "the source is where it was");
        Code(LeafErrors.SourceOutsideRoot, s.FileOps.Rename(root.Id, new FileEntry("x", "..\\x", false, 0, default), "y"), "not outside the folder");
        Eq(1, Ops(s, p.Id).Count(o => o.Action == "rename" && o.Result == LeafErrors.SourceInUse.Code && o.Path == "src\\s.pdf"), "the refusal is recorded");
        var ok = Ops(s, p.Id).First(o => o.Action == "rename" && o.Path == "a.txt");
        Eq("c.txt", ok.TargetPath, "the record has the new name");
    }

    // ------------------------------------------------------------------ WS16 複製到… (X3, X4 A)

    private static void WS16Copy()
    {
        var (s, p, root, folder) = FilesWorld();
        using var _s = s;
        var bytes = new byte[300_000];
        new Random(16).NextBytes(bytes);
        File.WriteAllBytes(Path.Combine(folder, "data.bin"), bytes);
        File.SetLastWriteTimeUtc(Path.Combine(folder, "data.bin"), new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        Directory.CreateDirectory(Path.Combine(folder, "out"));
        var data = Entry(s, root.Id, "data.bin");
        var r = Ok(s.FileOps.Copy(root.Id, [data], root.Id, "out", ConflictChoice.Ask), "copy");
        Eq(1, r.Done, "one done");
        Eq("out\\data.bin", r.Items[0].NewRelativePath, "its new path");
        Eq(Sha(Path.Combine(folder, "data.bin")), Sha(Path.Combine(folder, "out", "data.bin")), "the same bytes");
        Eq(File.GetLastWriteTimeUtc(Path.Combine(folder, "data.bin")), File.GetLastWriteTimeUtc(Path.Combine(folder, "out", "data.bin")), "the same modified time");
        var op = Ops(s, p.Id).First(o => o.Action == "copy");
        Eq(Sha(Path.Combine(folder, "data.bin")), op.Sha256, "the record has the SHA-256");
        Eq("ok", op.Result, "ok");
        True(!Directory.EnumerateFiles(folder, "*.tmp", SearchOption.AllDirectories).Any(), "no temporary file left");

        // not over an existing file: ask, skip, keep both
        File.WriteAllText(Path.Combine(folder, "out", "data.bin"), "other");
        var ask = Ok(s.FileOps.Copy(root.Id, [data], root.Id, "out", ConflictChoice.Ask), "ask");
        Eq(ItemOutcome.Failed, ask.Items[0].Outcome, "asks");
        Eq(LeafErrors.FileExists, ask.Items[0].Failure!.Error, "file exists");
        Eq("other", File.ReadAllText(Path.Combine(folder, "out", "data.bin")), "never overwritten");
        Eq(1, Ok(s.FileOps.Copy(root.Id, [data], root.Id, "out", ConflictChoice.Skip), "skip").Skipped, "跳過");
        var both = Ok(s.FileOps.Copy(root.Id, [data], root.Id, "out", ConflictChoice.KeepBoth), "keep both");
        Eq("out\\data (2).bin", both.Items[0].NewRelativePath, "保留兩個 adds (2)");
        Eq("out\\data (3).bin", Ok(s.FileOps.Copy(root.Id, [data], root.Id, "out", ConflictChoice.KeepBoth), "again").Items[0].NewRelativePath, "then (3)");
        Eq("other", File.ReadAllText(Path.Combine(folder, "out", "data.bin")), "still not overwritten");

        // a folder: file by file, its links skipped, never into itself
        Write(Path.Combine(folder, "tree", "a.txt"), "a");
        Write(Path.Combine(folder, "tree", "deep", "b.txt"), "b");
        string outside = NewDir("outside");
        Write(Path.Combine(outside, "secret.txt"), "s");
        Junction(Path.Combine(folder, "tree", "link"), outside);
        var tree = Entry(s, root.Id, "tree");
        var t = Ok(s.FileOps.Copy(root.Id, [tree], root.Id, "out", ConflictChoice.Ask), "copy a folder");
        Eq(ItemOutcome.Done, t.Items[0].Outcome, "the folder is copied");
        Eq(1, t.LinksSkipped, "its link is skipped and counted");
        Eq("b", File.ReadAllText(Path.Combine(folder, "out", "tree", "deep", "b.txt")), "deep files too");
        True(!Directory.Exists(Path.Combine(folder, "out", "tree", "link")) && !File.Exists(Path.Combine(folder, "out", "tree", "secret.txt")), "the link is not followed");
        Eq("links_skipped=1", Ops(s, p.Id).First(o => o.Action == "copy" && o.Path == "tree").Detail, "recorded");
        var into = Ok(s.FileOps.Copy(root.Id, [Entry(s, root.Id, "tree")], root.Id, "tree\\deep", ConflictChoice.Ask), "into itself");
        Eq(LeafErrors.SourceOutsideRoot, into.Items[0].Failure!.Error, "a folder is not copied into itself");
        Eq("into_itself", into.Items[0].Failure!.Detail, "into_itself");

        // a source may be copied; the copy is not a source
        Write(Path.Combine(folder, "s.pdf"), "%PDF-1.4 s");
        Ok(s.RegisterSource(p.Id, root.Id, "s.pdf"), "a source");
        Eq(1, Ok(s.FileOps.Copy(root.Id, [Entry(s, root.Id, "s.pdf")], root.Id, "out", ConflictChoice.Ask), "copy a source").Done, "a source can be copied");
        Eq(1, Ok(s.Content(p.Id), "content").Sources.Count, "the copy is not registered");

        // only between folders of the same project, into a writable one
        var w = Ok(s.CreateWorkspace("W2"), "workspace 2");
        var q = Ok(s.CreateProject(w.Id, null, "Q"), "Q");
        var qroot = Ok(s.FileOps.SetRootAccess(Ok(s.AddFolder(q.Id, NewDir("q")), "Q's folder").Id, RootAccess.ReadWrite), "Q writable");
        Code(LeafErrors.WorkspaceMismatch, s.FileOps.Copy(root.Id, [data], qroot.Id, "", ConflictChoice.Ask), "not into another project's folder");
        var second = Ok(s.AddFolder(p.Id, NewDir("second")), "P's second folder, read-only");
        Code(LeafErrors.RootReadOnly, s.FileOps.Copy(root.Id, [data], second.Id, "", ConflictChoice.Ask), "not into a read-only folder");
        Ok(s.FileOps.SetRootAccess(second.Id, RootAccess.ReadWrite), "make it writable");
        Eq(1, Ok(s.FileOps.Copy(root.Id, [data], second.Id, "", ConflictChoice.Ask), "into the second folder").Done, "between two folders of P");
        Eq(Sha(Path.Combine(folder, "data.bin")), Sha(Path.Combine(second.Path, "data.bin")), "the same bytes there");

        // a read-only source folder can be copied from
        Ok(s.FileOps.SetRootAccess(root.Id, RootAccess.Read), "the first folder read-only");
        Eq(1, Ok(s.FileOps.Copy(root.Id, [data], second.Id, "", ConflictChoice.KeepBoth), "from a read-only folder").Done, "copying from it is reading");

        // Leaf's own half-written copies: hidden, and removed after a day (writable folders only)
        Ok(s.FileOps.SetRootAccess(root.Id, RootAccess.ReadWrite), "writable again");
        string old = Path.Combine(folder, ".leaf-" + new string('a', 32) + ".tmp"), fresh = Path.Combine(folder, ".leaf-" + new string('b', 32) + ".tmp");
        string userTmp = Path.Combine(folder, ".leaf-mine.tmp");
        foreach (var f in new[] { old, fresh, userTmp }) File.WriteAllText(f, "half");
        File.SetLastWriteTimeUtc(old, TheClock.GetUtcNow().UtcDateTime.AddDays(-2));
        File.SetLastWriteTimeUtc(userTmp, TheClock.GetUtcNow().UtcDateTime.AddDays(-2));
        File.SetLastWriteTimeUtc(fresh, TheClock.GetUtcNow().UtcDateTime.AddHours(-1));
        var names = Ok(s.Files(root.Id), "list").Entries.Select(e => e.Name).ToList();
        True(!names.Contains(Path.GetFileName(old)) && !names.Contains(Path.GetFileName(fresh)), "Leaf's temporary files are not listed");
        True(names.Contains(".leaf-mine.tmp"), "a file of the user's with a similar name is listed");
        True(!File.Exists(old) && File.Exists(fresh) && File.Exists(userTmp), "only Leaf's own, older than a day, was removed");
        string old2 = Path.Combine(second.Path, ".leaf-" + new string('c', 32) + ".tmp");
        File.WriteAllText(old2, "half");
        File.SetLastWriteTimeUtc(old2, TheClock.GetUtcNow().UtcDateTime.AddDays(-2));
        Ok(s.FileOps.SetRootAccess(second.Id, RootAccess.Read), "second read-only");
        Ok(s.Files(second.Id), "list the read-only folder");
        True(File.Exists(old2), "nothing removed in a read-only folder");
    }

    // ------------------------------------------------------------------ WS17 搬移到… (X3, X5 A)

    private static void WS17Move()
    {
        var (s, p, root, folder) = FilesWorld();
        using var _s = s;
        Write(Path.Combine(folder, "a.txt"), "a");
        Write(Path.Combine(folder, "dir", "in.txt"), "in");
        Write(Path.Combine(folder, "src", "s.pdf"), "%PDF-1.4 s");
        Directory.CreateDirectory(Path.Combine(folder, "to"));
        string aSha = Sha(Path.Combine(folder, "a.txt"));
        var r = Ok(s.FileOps.Move(root.Id, [Entry(s, root.Id, "a.txt"), Entry(s, root.Id, "dir")], root.Id, "to", ConflictChoice.Ask), "move two");
        Eq(2, r.Done, "both moved");
        Eq("to\\a.txt,to\\dir", string.Join(",", r.Items.Select(i => i.NewRelativePath)), "their new paths");
        True(!File.Exists(Path.Combine(folder, "a.txt")) && File.Exists(Path.Combine(folder, "to", "a.txt")), "the file moved");
        Eq(aSha, Sha(Path.Combine(folder, "to", "a.txt")), "the same bytes");
        Eq("in", File.ReadAllText(Path.Combine(folder, "to", "dir", "in.txt")), "the folder moved with its files");

        Ok(s.RegisterSource(p.Id, root.Id, "src\\s.pdf"), "a source");
        var src = Ok(s.FileOps.Move(root.Id, [Entry(s, root.Id, "src\\s.pdf")], root.Id, "to", ConflictChoice.Ask), "move a source");
        Eq(LeafErrors.SourceInUse, src.Items[0].Failure!.Error, "a source is not moved");
        Eq(LeafErrors.SourceInUse, Ok(s.FileOps.Move(root.Id, [Entry(s, root.Id, "src")], root.Id, "to", ConflictChoice.Ask), "its folder").Items[0].Failure!.Error,
            "nor its folder");
        True(File.Exists(Path.Combine(folder, "src", "s.pdf")), "the source stayed");

        var into = Ok(s.FileOps.Move(root.Id, [Entry(s, root.Id, "to")], root.Id, "to\\dir", ConflictChoice.Ask), "into itself");
        Eq("into_itself", into.Items[0].Failure!.Detail, "a folder is not moved into itself");
        Eq("into_itself", Ok(s.FileOps.Move(root.Id, [Entry(s, root.Id, "to")], root.Id, "to", ConflictChoice.Ask), "onto itself").Items[0].Failure!.Detail, "nor onto itself");

        Write(Path.Combine(folder, "a.txt"), "second a");
        var a2 = Entry(s, root.Id, "a.txt");
        Eq(LeafErrors.FileExists, Ok(s.FileOps.Move(root.Id, [a2], root.Id, "to", ConflictChoice.Ask), "same name").Items[0].Failure!.Error, "asks");
        Eq("a", File.ReadAllText(Path.Combine(folder, "to", "a.txt")), "never overwritten");
        Eq(1, Ok(s.FileOps.Move(root.Id, [a2], root.Id, "to", ConflictChoice.Skip), "skip").Skipped, "跳過");
        True(File.Exists(Path.Combine(folder, "a.txt")), "skipped: still there");
        Eq("to\\a (2).txt", Ok(s.FileOps.Move(root.Id, [a2], root.Id, "to", ConflictChoice.KeepBoth), "keep both").Items[0].NewRelativePath, "保留兩個");
        Eq("second a", File.ReadAllText(Path.Combine(folder, "to", "a (2).txt")), "moved under the new name");

        // between two folders of the same project (the same drive here)
        var second = Ok(s.FileOps.SetRootAccess(Ok(s.AddFolder(p.Id, NewDir("second")), "second").Id, RootAccess.ReadWrite), "second writable");
        Eq(1, Ok(s.FileOps.Move(root.Id, [Entry(s, root.Id, "to\\a.txt")], second.Id, "", ConflictChoice.Ask), "to the second folder").Done, "moved across folders");
        True(File.Exists(Path.Combine(second.Path, "a.txt")), "there");
        Code(LeafErrors.RootReadOnly, s.FileOps.Move(root.Id, [Entry(s, root.Id, "to\\a (2).txt")], Ok(s.AddFolder(p.Id, NewDir("ro")), "ro").Id, "", ConflictChoice.Ask),
            "not into a read-only folder");
        // the source folder must be writable too: moving takes the file away from it
        Ok(s.FileOps.SetRootAccess(root.Id, RootAccess.Read), "first read-only");
        Code(LeafErrors.RootReadOnly, s.FileOps.Move(root.Id, [Entry(s, root.Id, "to\\a (2).txt")], second.Id, "", ConflictChoice.Ask), "not out of a read-only folder");
        True(File.Exists(Path.Combine(folder, "to", "a (2).txt")), "still there");
        var moves = Ops(s, p.Id).Where(o => o.Action == "move").ToList();
        True(moves.Any(o => o.Result == "ok" && o.TargetRootId == second.Id && o.TargetPath == "a.txt"), "the record has the target folder and path");
        True(moves.Any(o => o.Result == "skipped") && moves.Any(o => o.Result == LeafErrors.SourceInUse.Code), "skips and refusals are recorded");
    }

    // ------------------------------------------------------------------ WS18 links (X4 A, 20.1)

    private static void WS18Links()
    {
        var (s, p, root, folder) = FilesWorld();
        using var _s = s;
        string outside = NewDir("outside");
        Write(Path.Combine(outside, "secret.txt"), "s");
        Write(Path.Combine(folder, "a.txt"), "a");
        Junction(Path.Combine(folder, "link"), outside);
        var secret = new FileEntry("secret.txt", "link\\secret.txt", false, 1, new DateTimeOffset(File.GetLastWriteTimeUtc(Path.Combine(outside, "secret.txt")), TimeSpan.Zero));
        var link = new FileEntry("link", "link", true, 0, default);
        Code(LeafErrors.RootReparsePoint, s.FileOps.Rename(root.Id, secret, "x.txt"), "no rename through a junction");
        Code(LeafErrors.RootReparsePoint, s.FileOps.Rename(root.Id, link, "y"), "the junction itself is not renamed");
        Eq(LeafErrors.RootReparsePoint, Ok(s.FileOps.Copy(root.Id, [secret], root.Id, "", ConflictChoice.Ask), "copy through").Items[0].Failure!.Error, "no copy through it");
        Eq(LeafErrors.RootReparsePoint, Ok(s.FileOps.Move(root.Id, [link], root.Id, "", ConflictChoice.Ask), "move it").Items[0].Failure!.Error, "the junction is not moved");
        Code(LeafErrors.RootReparsePoint, s.FileOps.Copy(root.Id, [Entry(s, root.Id, "a.txt")], root.Id, "link", ConflictChoice.Ask), "no copy into it");
        Code(LeafErrors.RootReparsePoint, s.FileOps.Move(root.Id, [Entry(s, root.Id, "a.txt")], root.Id, "link", ConflictChoice.Ask), "no move into it");
        Code(LeafErrors.RootReparsePoint, s.FileOps.Preview(root.Id, secret), "no preview through it");
        Eq("secret.txt", string.Join(",", Directory.GetFileSystemEntries(outside).Select(Path.GetFileName)), "the outside folder is untouched");
        True(Directory.Exists(Path.Combine(folder, "link")) && File.Exists(Path.Combine(folder, "a.txt")), "nothing moved");

        // the project folder itself replaced by a junction after it was registered
        string later = NewDir("later");
        var lroot = Ok(s.FileOps.SetRootAccess(Ok(s.AddFolder(p.Id, later), "later").Id, RootAccess.ReadWrite), "later writable");
        Directory.Delete(later);
        Junction(later, outside);
        Code(LeafErrors.RootReparsePoint, s.FileOps.CreateFolder(lroot.Id, "", "x"), "a project folder that became a junction is refused");
        Directory.Delete(later);
        Eq(1, Directory.GetFileSystemEntries(outside).Length, "still untouched");
    }

    // ------------------------------------------------------------------ WS19 batches (X3 A)

    private static void WS19Batch()
    {
        var (s, p, root, folder) = FilesWorld();
        using var _s = s;
        for (int i = 0; i < 3; i++) Write(Path.Combine(folder, "f" + i + ".txt"), "f" + i);
        Directory.CreateDirectory(Path.Combine(folder, "to"));
        var items = new[] { Entry(s, root.Id, "f0.txt"), Entry(s, root.Id, "f1.txt"), Entry(s, root.Id, "f2.txt") };
        File.AppendAllText(Path.Combine(folder, "f1.txt"), " changed");
        var r = Ok(s.FileOps.Move(root.Id, items, root.Id, "to", ConflictChoice.Ask), "a batch");
        Eq("Done,Failed,Done", string.Join(",", r.Items.Select(i => i.Outcome)), "one failing does not stop the others");
        Eq(LeafErrors.FileChanged, r.Items[1].Failure!.Error, "the changed one");
        True(File.Exists(Path.Combine(folder, "f1.txt")) && File.Exists(Path.Combine(folder, "to", "f0.txt")) && File.Exists(Path.Combine(folder, "to", "f2.txt")), "on disk");
        Eq(3, Ops(s, p.Id).Count(o => o.Action == "move"), "one row per item");

        var copy = Ok(s.FileOps.Copy(root.Id, [Entry(s, root.Id, "to\\f0.txt"), items[0]], root.Id, "", ConflictChoice.Ask), "a copy batch");
        Eq("Done,Failed", string.Join(",", copy.Items.Select(i => i.Outcome)), "the item already moved away is FILE_CHANGED, the other copied");
        Eq(LeafErrors.FileChanged, copy.Items[1].Failure!.Error, "gone after listing");

        var many = Enumerable.Range(0, FileOps.MaxBatch + 1).Select(i => new FileEntry("x" + i, "x" + i, false, 0, default)).ToList();
        Code(LeafErrors.ListTooLong, s.FileOps.Copy(root.Id, many, root.Id, "", ConflictChoice.Ask), "more than 500 items");
        Code(LeafErrors.ListTooLong, s.FileOps.Move(root.Id, many, root.Id, "", ConflictChoice.Ask), "more than 500 items to move");
        Code(LeafErrors.FieldMissing, s.FileOps.Copy(root.Id, [], root.Id, "", ConflictChoice.Ask), "no items");
        int before = Ops(s, p.Id).Count;
        Ok(s.FileOps.Move(root.Id, many.Take(FileOps.MaxBatch).ToList(), root.Id, "to", ConflictChoice.Ask), "500 items are allowed");
        Eq(before + FileOps.MaxBatch, Ok(s.FileOps.Recent(p.Id, 1000), "record").Count, "each recorded (all missing: FILE_CHANGED)");
    }

    // ------------------------------------------------------------------ WS20 changed outside Leaf (X4 A)

    private static void WS20External()
    {
        var (s, _, root, folder) = FilesWorld();
        using var _s = s;
        string file = Path.Combine(folder, "a.txt");
        Write(file, "a");
        Directory.CreateDirectory(Path.Combine(folder, "to"));
        var listed = Entry(s, root.Id, "a.txt");
        File.WriteAllText(file, "b");                              // same size, newer time
        File.SetLastWriteTimeUtc(file, listed.Modified.UtcDateTime.AddSeconds(5));
        Code(LeafErrors.FileChanged, s.FileOps.Rename(root.Id, listed, "b.txt"), "rename: changed outside Leaf");
        Eq(LeafErrors.FileChanged, Ok(s.FileOps.Copy(root.Id, [listed], root.Id, "to", ConflictChoice.Ask), "copy").Items[0].Failure!.Error, "copy");
        Eq(LeafErrors.FileChanged, Ok(s.FileOps.Move(root.Id, [listed], root.Id, "to", ConflictChoice.Ask), "move").Items[0].Failure!.Error, "move");
        Code(LeafErrors.FileChanged, s.FileOps.Preview(root.Id, listed), "preview");
        var again = Entry(s, root.Id, "a.txt");
        Eq("b.txt", Ok(s.FileOps.Rename(root.Id, again, "b.txt"), "after listing again"), "listed again, it works");
        File.Delete(Path.Combine(folder, "b.txt"));
        Code(LeafErrors.FileChanged, s.FileOps.Rename(root.Id, again with { RelativePath = "b.txt", Name = "b.txt" }, "c.txt"), "a file deleted outside Leaf");
        Write(Path.Combine(folder, "d"), "now a file");
        Code(LeafErrors.FileChanged, s.FileOps.Rename(root.Id, new FileEntry("d", "d", true, 0, default), "e"), "a folder that is now a file");
        True(!Directory.EnumerateFiles(folder, "*.tmp", SearchOption.AllDirectories).Any(), "no temporary file left by the refused copy");
    }

    // ------------------------------------------------------------------ WS21 預覽 (X6 A)

    private static void WS21Preview()
    {
        var (s, p, root, folder) = FilesWorld(writable: false);
        using var _s = s;
        Write(Path.Combine(folder, "note.md"), "# 標題\n中文內容\n");
        var md = Ok(s.FileOps.Preview(root.Id, Entry(s, root.Id, "note.md")), "markdown");
        Eq(PreviewKind.Text, md.Kind, "text");
        Eq("# 標題\n中文內容\n", md.Text, "UTF-8 text");
        True(!md.Truncated, "whole");
        Eq(Path.Combine(folder, "note.md"), md.FullPath, "its full path (用系統程式開啟)");

        Write(Path.Combine(folder, "lines.log"), string.Join("\n", Enumerable.Range(1, 2500).Select(i => "line " + i)));
        var lines = Ok(s.FileOps.Preview(root.Id, Entry(s, root.Id, "lines.log")), "many lines");
        Eq(FileOps.MaxTextLines, lines.Text!.Split('\n').Length, "at most 2000 lines");
        True(lines.Truncated, "marked cut");

        // longer than 256 KB, cut in the middle of a three-byte character
        string big = "ab" + new string('字', FileOps.MaxTextBytes / 3 + 10);     // 2 + 3n bytes: 256 KB ends inside a character
        File.WriteAllText(Path.Combine(folder, "big.txt"), big, new UTF8Encoding(false));
        var cut = Ok(s.FileOps.Preview(root.Id, Entry(s, root.Id, "big.txt")), "a big text");
        Eq(PreviewKind.Text, cut.Kind, "still text");
        True(cut.Truncated && Encoding.UTF8.GetByteCount(cut.Text!) <= FileOps.MaxTextBytes, "at most 256 KB");
        True(cut.Text!.EndsWith('字') && !cut.Text.Contains('�'), "no character cut in two");

        File.WriteAllBytes(Path.Combine(folder, "big5.txt"), [0xA4, 0xA4, 0xA4, 0xE5]);   // 中文 in Big5
        var b5 = Ok(s.FileOps.Preview(root.Id, Entry(s, root.Id, "big5.txt")), "not UTF-8");
        Eq(PreviewKind.Info, b5.Kind, "not previewed");
        Eq("not_utf8", b5.Reason, "無法預覽");
        File.WriteAllBytes(Path.Combine(folder, "zero.txt"), [0x61, 0x00, 0x62]);
        Eq("not_utf8", Ok(s.FileOps.Preview(root.Id, Entry(s, root.Id, "zero.txt")), "a NUL").Reason, "a binary file is not text");

        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
        File.WriteAllBytes(Path.Combine(folder, "pic.png"), png);
        var image = Ok(s.FileOps.Preview(root.Id, Entry(s, root.Id, "pic.png")), "an image");
        Eq(PreviewKind.Image, image.Kind, "image");
        Eq(Convert.ToHexString(png), Convert.ToHexString(image.Image!), "its bytes (the page scales it)");
        File.WriteAllText(Path.Combine(folder, "fake.jpg"), "not a jpeg");
        Eq("format", Ok(s.FileOps.Preview(root.Id, Entry(s, root.Id, "fake.jpg")), "a fake image").Reason, "the signature is checked");
        using (var fs = new FileStream(Path.Combine(folder, "huge.png"), FileMode.Create)) fs.SetLength(FileOps.MaxImageBytes + 1);
        Eq("too_large", Ok(s.FileOps.Preview(root.Id, Entry(s, root.Id, "huge.png")), "a huge image").Reason, "over 20 MB");
        Write(Path.Combine(folder, "doc.pdf"), "%PDF-1.4");
        var pdf = Ok(s.FileOps.Preview(root.Id, Entry(s, root.Id, "doc.pdf")), "a PDF");
        Eq(PreviewKind.Info, pdf.Kind, "only the facts");
        Eq("other_type", pdf.Reason, "other type");
        Eq(8L, pdf.Length, "its size");
        Directory.CreateDirectory(Path.Combine(folder, "sub"));
        Code(LeafErrors.SourceOutsideRoot, s.FileOps.Preview(root.Id, Entry(s, root.Id, "sub")), "a folder has no preview");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Code(LeafErrors.SourceUnstable, s.FileOps.Preview(root.Id, Entry(s, root.Id, "big.txt"), cancelled.Token), "a cancelled preview stops", "cancelled");
        Eq(0, Ops(s, p.Id).Count, "a preview records nothing");
    }

    // ------------------------------------------------------------------ WS22 搜尋 (X7 A)

    private static void WS22Search()
    {
        var (s, _, _) = Open();
        using (s)
        {
            var w = Ok(s.CreateWorkspace("W"), "workspace");
            var p = Ok(s.CreateProject(w.Id, null, "P"), "P");
            var q = Ok(s.CreateProject(w.Id, null, "Q"), "Q");
            using var seed = new Seed(s);
            Ok(seed.Notes.CreateNote(Me, p.Id, "葉子筆記", Lifecycle.Pinned, new BlockDocument([])), "a note in P");
            seed.Text(q.Id, "葉子-q.txt", "in Q");                                    // artifacts are found by their file name
            for (int i = 0; i < 25; i++) seed.Text(p.Id, "共同字-" + i + ".txt", "number " + i);
            var hits = Ok(s.Search.Find(p.Id, "葉子"), "search P");
            Eq(1, hits.Total, "only P's");
            Eq(p.Id, hits.Hits[0].ProjectId, "the hit is in P");
            Eq(0, Ok(s.Search.Find(q.Id, "共同字"), "search Q").Total, "Q does not see P's");
            var first = Ok(s.Search.Find(p.Id, "共同字"), "page 1");
            Eq(25, first.Total, "25 in all");
            Eq(ProjectSearch.PageSize, first.Hits.Count, "20 a page");
            Eq(5, Ok(s.Search.Find(p.Id, "共同字", 20), "page 2").Hits.Count, "the next page");
            Code(LeafErrors.SearchQueryInvalid, s.Search.Find(p.Id, ""), "an empty query");
            var bob = ActorContext.Create("bob", ActorType.User).Value;
            var bw = Ok(seed.Reg.CreateWorkspace(bob, "bob 的"), "bob's workspace");
            var bp = Ok(seed.Reg.CreateProject(bob, bw.Id, null, "bob 的專案"), "bob's project");
            Code(LeafErrors.RegistryNotFound, s.Search.Find(bp.Id, "葉子"), "someone else's project cannot be searched");
        }

        // an empty index is rebuilt once
        var (s2, b2, t2) = Open();
        ProjectId pid;
        using (var seed = new Seed(s2))
        {
            var w = Ok(s2.CreateWorkspace("W"), "workspace");
            pid = Ok(s2.CreateProject(w.Id, null, "P"), "P").Id;
            seed.Text(pid, "重建測試.txt", "x");
            Ok(s2.Search.Find(pid, "重建測試"), "indexed");
            seed.Reg.Connection.Execute("DELETE FROM search_fts");
            seed.Reg.Connection.Execute("DELETE FROM search_docs");
        }
        s2.Dispose();
        using var s3 = Ok(WorkspaceService.Open(b2, t2, TheClock), "open again");
        Eq(1, Ok(s3.Search.Find(pid, "重建測試"), "after emptying").Total, "found again (its search_state still said indexed: only a rebuild adds it back)");
        True(s3.Search.Rebuilt, "the empty index was rebuilt");
    }

    // ------------------------------------------------------------------ WS23 the record (X9 A)

    private static void WS23Record()
    {
        var (s, p, root, folder) = FilesWorld();
        string db = s.DatabasePath;
        using (s)
        {
            Write(Path.Combine(folder, "a.txt"), "a");
            Ok(s.FileOps.CreateFolder(root.Id, "", "to"), "mkdir");
            Ok(s.FileOps.Rename(root.Id, Entry(s, root.Id, "a.txt"), "b.txt"), "rename");
            Ok(s.FileOps.Copy(root.Id, [Entry(s, root.Id, "b.txt")], root.Id, "to", ConflictChoice.Ask), "copy");
            Ok(s.FileOps.Move(root.Id, [Entry(s, root.Id, "b.txt")], root.Id, "", ConflictChoice.KeepBoth), "move to the same folder: skipped");
            var ops = Ops(s, p.Id);
            Eq("move,copy,rename,mkdir,root_access", string.Join(",", ops.Select(o => o.Action)), "every action, newest first");
            Eq("skipped,ok,ok,ok,ok", string.Join(",", ops.Select(o => o.Result)), "their results");
            True(ops.All(o => o.ActorId == "local-user" && o.ProjectId == p.Id && o.RootId == root.Id), "who and where");
            Eq("to\\b.txt", ops[1].TargetPath, "copy target");
            Eq(root.Id, ops[1].TargetRootId, "copy target folder");
            Eq(2, Ok(s.FileOps.Recent(p.Id, 2), "two").Count, "the newest n");
            Code(LeafErrors.ListTooLong, s.FileOps.Recent(p.Id, 0), "a bad limit");
        }
        using var raw = new Sqlite(db, create: false);
        foreach (string sql in new[] { "UPDATE file_operations SET result = 'ok'", "UPDATE file_operations SET path = 'x'", "DELETE FROM file_operations" })
        {
            bool refused = false;
            try { raw.Execute(sql); }
            catch (SqliteError) { refused = true; }
            True(refused, "refused: " + sql);
        }
        Eq("5", raw.Scalar("SELECT count(*) FROM file_operations"), "all five rows kept");
    }

    // ------------------------------------------------------------------ WS24 source scan (X3 A: no delete, no overwrite)

    private static void WS24Source()
    {
        string dir = Path.Combine(_repo, "app", "Leaf.Workspace");
        string ops = File.ReadAllText(Path.Combine(dir, "FileOps.cs"));
        string all = string.Join("\n", Directory.EnumerateFiles(dir, "*.cs").Select(File.ReadAllText));
        foreach (string word in new[] { "Directory" + ".Delete", "File" + ".Replace", "File" + ".Copy(", "Recycle", "FileSystem" + ".Delete", "overwrite: " + "true", "FileMode" + ".Truncate",
                     "FileMode" + ".Append", "FileMode" + ".OpenOrCreate", "Move" + "FileEx" })
            True(!all.Contains(word, StringComparison.Ordinal), "never deletes or overwrites (" + word + ")");
        Eq(1, Regex.Matches(all, @"File\.Delete\(").Count, "one File.Delete in all of Leaf.Workspace");
        True(Regex.IsMatch(ops, @"internal static void RemoveTemp\(string path\)\s*\{\s*if \(!IsTempName\(Path\.GetFileName\(path\)\)\) return;\s*try \{ File\.Delete\(path\); \}"),
            "and it is RemoveTemp's, behind the temporary-name check");
        var moves = Regex.Matches(ops, @"File\.Move\([^;]*\);").Select(m => m.Value).ToList();
        True(moves.Count >= 3 && moves.All(m => m.Contains("overwrite: false", StringComparison.Ordinal)), "every File.Move says overwrite: false");
        Eq(1, Regex.Matches(ops, @"FileMode\.CreateNew").Count, "the temporary file is made new, never over another");
        True(!Regex.IsMatch(ops, @"FileMode\.Create\b"), "no FileMode.Create in FileOps");
        True(!FileOps.IsTempName(".leaf-mine.tmp") && !FileOps.IsTempName("x.tmp") && FileOps.IsTempName(".leaf-" + new string('0', 32) + ".tmp"), "the temporary name is Leaf's own");
        True(!ops.Contains("Delete(", StringComparison.Ordinal) || Regex.Matches(ops, @"Delete\(").Count == 1, "no other delete in FileOps");
    }
}
