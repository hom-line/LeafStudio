using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Workspace.Tests;

/// <summary>S6.37 WS105-WS107 (spec _handoff/S6_37_CHAT_FILES_SPEC_zh_TW.md, Y1-Y5 A): what Leaf Chat asks to do in project folders.</summary>
internal static partial class Program
{
    private static string Disk(string folder) => string.Join("|", Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
        .Select(p => Path.GetRelativePath(folder, p) + (File.Exists(p) ? "=" + File.ReadAllText(p) : "\\")));

    /// <summary>WS105: what is refused, and that checking changes nothing.</summary>
    private static void WS105ChatPlan()
    {
        var (s, p, root, folder) = FilesWorld();
        using var _s = s;
        foreach (string f in new[] { "a.txt", "b.txt", "sub\\c.txt", "src.txt", "hidden.txt", ".leaf-x.part", "no", "x\u202Etxt.pdf" }) Write(Path.Combine(folder, f), "text");
        File.SetAttributes(Path.Combine(folder, "hidden.txt"), FileAttributes.Hidden);
        Ok(s.RegisterSource(p.Id, root.Id, "src.txt"), "a source");
        // S6.37, after agy's review: what is in a hidden folder, Windows' short names, Leaf's own names
        Write(Path.Combine(folder, "secret", "deep", "k.txt"), "k");
        File.SetAttributes(Path.Combine(folder, "secret"), FileAttributes.Directory | FileAttributes.Hidden);
        Write(Path.Combine(folder, "old.tmp"), "old");
        Write(Path.Combine(folder, "a~1.txt"), "a real name");
        Write(Path.Combine(folder, "sub", "important source.txt"), "i");
        Ok(s.RegisterSource(p.Id, root.Id, "sub\\important source.txt"), "another source");
        bool shorts = File.Exists(Path.Combine(folder, "sub", "IMPORT~1.TXT"));
        Console.WriteLine("    short names on this drive: " + shorts);
        string outside = NewDir("outside");
        Write(Path.Combine(outside, "o.txt"), "o");
        Junction(Path.Combine(folder, "link"), outside);
        string closed = NewDir("closed");
        Write(Path.Combine(closed, "r.txt"), "r");
        var readOnly = Ok(s.AddFolder(p.Id, closed), "a read-only folder");
        var q = Ok(s.CreateProject(Ok(s.CreateWorkspace("W2"), "w2").Id, null, "Q"), "Q");
        var other = Ok(s.AddFolder(q.Id, NewDir("other")), "Q's folder");
        Ok(s.FileOps.SetRootAccess(other.Id, RootAccess.ReadWrite), "writable");
        string before = Disk(folder);
        int recorded = Ops(s, p.Id).Count;
        ChatFileAsk Ren(string path, string name) => new(ChatFileOp.Rename, root.Id, path, name);
        ChatFileAsk Mov(string path, string to, RootId? target = null) => new(ChatFileOp.Move, root.Id, path, TargetRoot: target, TargetFolder: to);
        ChatFileAsk New(string path) => new(ChatFileOp.CreateFolder, root.Id, path);
        foreach (var (ask, error, what) in new (ChatFileAsk, LeafError, string)[]
                 {
                     (Ren("a.txt", "a.exe"), LeafErrors.FileNameInvalid, "another extension"), (Ren("a.txt", "a"), LeafErrors.FileNameInvalid, "no extension"), (Ren("no", "no.bat"), LeafErrors.FileNameInvalid, "a first extension"),
                     (Ren("a.txt", "CON.txt"), LeafErrors.FileNameInvalid, "a device"), (Ren("a.txt", "x\\y.txt"), LeafErrors.FileNameInvalid, "a path"), (Ren("a.txt", "a:b.txt"), LeafErrors.FileNameInvalid, "a stream"),
                     (Ren("a.txt", "a\u200b.txt"), LeafErrors.FileNameInvalid, "not seen"), (Ren("a.txt", "e\u0301.txt"), LeafErrors.FileNameInvalid, "not NFC"), (Ren("a.txt", "a.txt"), LeafErrors.FileExists, "the same"),
                     (Ren("x\u202Etxt.pdf", "x.pdf"), LeafErrors.FileNameInvalid, "a turned name"), (Ren("sub", "sub2"), LeafErrors.FieldType, "a whole folder"), (Ren("gone.txt", "g.txt"), LeafErrors.FileChanged, "gone"),
                     (Ren("src.txt", "s.txt"), LeafErrors.SourceInUse, "a source"), (Mov("src.txt", "sub"), LeafErrors.SourceInUse, "a source moved"), (Mov("hidden.txt", "sub"), LeafErrors.RegistryAccessDenied, "hidden"),
                     (Mov(".leaf-x.part", "sub"), LeafErrors.RegistryAccessDenied, "Leaf's own"), (Mov("..\\a.txt", "sub"), LeafErrors.SourceOutsideRoot, ".."), (Mov("C:\\a.txt", "sub"), LeafErrors.SourceOutsideRoot, "a drive"),
                     (Mov("a.txt", ".."), LeafErrors.SourceOutsideRoot, "to .."), (Mov("a.txt", "nowhere"), LeafErrors.SourceOutsideRoot, "no such folder"), (Mov("a.txt", "link"), LeafErrors.RootReparsePoint, "into a link"),
                     (Mov("link\\o.txt", "sub"), LeafErrors.RootReparsePoint, "out of a link"), (Mov("a.txt", "", readOnly.Id), LeafErrors.RootReadOnly, "to a read-only folder"), (Mov("a.txt", "", other.Id), LeafErrors.RegistryNotFound, "another project"),
                     (new ChatFileAsk(ChatFileOp.Copy, readOnly.Id, "r.txt", TargetRoot: root.Id, TargetFolder: ""), LeafErrors.RootReadOnly, "from a read-only folder"),
                     (new ChatFileAsk(ChatFileOp.Move, root.Id, "a.txt", "b2.txt", TargetFolder: "sub"), LeafErrors.FieldType, "moved and renamed"), (New("x.{ED7BA470-8E54-465E-825C-99712043E01C}"), LeafErrors.FileNameInvalid, "a special folder"),
                     (New("q\\r"), LeafErrors.SourceOutsideRoot, "no folder above"), (Ren("a.txt", "z.txt") with { Length = 99 }, LeafErrors.FileChanged, "another size"),
                     (Ren("a.txt", "z.txt") with { Modified = DateTimeOffset.UnixEpoch }, LeafErrors.FileChanged, "another time"), (Mov("a.txt", ""), LeafErrors.FileExists, "where it is"),
                     (Mov("secret\\deep\\k.txt", ""), LeafErrors.RegistryAccessDenied, "in a hidden folder"), (Mov("a.txt", "secret\\deep"), LeafErrors.RegistryAccessDenied, "into a hidden folder"),
                     (Ren("old.tmp", ".leaf-0123456789abcdef0123456789abcdef.tmp"), LeafErrors.FileNameInvalid, "a name Leaf cleans away"), (New(".LEAF-x"), LeafErrors.FileNameInvalid, "Leaf's own name"),
                     (Ren("sub\\IMPORT~1.TXT", "z.txt"), shorts ? LeafErrors.FileNameInvalid : LeafErrors.FileChanged, "a short name"),
                 })
            Code(error, s.ChatFiles.Plan(p.Id, [ask]), what);
        Code(LeafErrors.FileChanged, s.ChatFiles.Plan(p.Id, [Ren("a.txt", "z.txt"), Mov("A.TXT", "sub")]), "one file twice");
        Code(LeafErrors.ListTooLong, s.ChatFiles.Plan(p.Id, [.. Enumerable.Range(0, 101).Select(i => New("n" + i))]), "101");
        Code(LeafErrors.ListTooLong, s.ChatFiles.Plan(p.Id, []), "none");
        string big = Path.Combine(folder, "big.bin");
        using (var f = new FileStream(big, FileMode.CreateNew)) f.SetLength(ChatFiles.MaxCopyBytes + 1);
        Code(LeafErrors.ListTooLong, s.ChatFiles.Plan(p.Id, [new ChatFileAsk(ChatFileOp.Copy, root.Id, "big.bin", TargetFolder: "sub")]), "more than 1 GB");
        File.Delete(big);
        var plan = Ok(s.ChatFiles.Plan(p.Id, [New("new"), Mov("a.txt", "new"), Ren("b.txt", "B.txt"), New("sub")]), "a good one");
        True(!plan[0].Taken && !plan[1].Taken && !plan[2].Taken && plan[3].Taken && plan[1].To == Path.Combine(folder, "new", "a.txt") && plan[1].From == Path.Combine(folder, "a.txt"), "what the person sees");
        Eq(before, Disk(folder), "nothing changed");
        Eq(recorded, Ops(s, p.Id).Count, "nothing recorded");

        Code(LeafErrors.RegistryAccessDenied, s.ChatFiles.List(p.Id, root.Id, "secret"), "a hidden folder");
        Code(LeafErrors.RegistryAccessDenied, s.ChatFiles.List(p.Id, root.Id, "secret\\deep"), "below a hidden folder");
        True(Ok(s.ChatFiles.Plan(p.Id, [Ren("a~1.txt", "b~2.txt")]), "a real name with ~") is [{ Taken: false }], "is fine");
        Eq("a.txt,a~1.txt,b.txt,no,old.tmp,src.txt,sub", string.Join(",", Ok(s.ChatFiles.List(p.Id, root.Id, ""), "the names").Entries.Select(e => e.Name).Order(StringComparer.Ordinal)), "nothing hidden, no link, no turned name");
        Code(LeafErrors.RootReadOnly, s.ChatFiles.List(p.Id, readOnly.Id, ""), "not in a read-only folder");
        Code(LeafErrors.RegistryNotFound, s.ChatFiles.List(p.Id, other.Id, ""), "nor another project's");
    }

    /// <summary>WS106: done as shown; what changed meanwhile is left; 停止 in the middle; 復原.</summary>
    private static void WS106ChatCarry()
    {
        var (s, p, root, folder) = FilesWorld();
        using var _s = s;
        foreach (string f in new[] { "a.txt", "b.txt", "c.txt", "d.txt", "e.txt", "sub\\taken.txt", "taken.txt" }) Write(Path.Combine(folder, f), f);
        var plan = Ok(s.ChatFiles.Plan(p.Id,
        [
            new ChatFileAsk(ChatFileOp.CreateFolder, root.Id, "new"), new ChatFileAsk(ChatFileOp.Move, root.Id, "a.txt", TargetFolder: "new"), new ChatFileAsk(ChatFileOp.Rename, root.Id, "b.txt", "乙.txt"),
            new ChatFileAsk(ChatFileOp.Copy, root.Id, "c.txt", TargetFolder: "new"), new ChatFileAsk(ChatFileOp.Move, root.Id, "taken.txt", TargetFolder: "sub"), new ChatFileAsk(ChatFileOp.Rename, root.Id, "d.txt", "丁.txt"),
            new ChatFileAsk(ChatFileOp.Rename, root.Id, "e.txt", "戊.txt"),
        ]), "plan");
        File.WriteAllText(Path.Combine(folder, "d.txt"), "changed after it was shown");
        File.Delete(Path.Combine(folder, "sub", "taken.txt"));                       // free again, but the person saw 會跳過
        File.WriteAllText(Path.Combine(folder, "戊.txt"), "came meanwhile");
        var done = s.ChatFiles.Carry(plan, () => true);
        Eq("Done,Done,Done,Done,Skipped,Failed,Skipped", string.Join(",", done.Select(d => d.Outcome)), "one after the other");
        Eq(LeafErrors.FileChanged.Code, done[5].Failure!.Code, "the changed one");
        True(File.ReadAllText(Path.Combine(folder, "new", "a.txt")) == "a.txt" && File.Exists(Path.Combine(folder, "乙.txt")) && File.Exists(Path.Combine(folder, "c.txt")) && File.Exists(Path.Combine(folder, "new", "c.txt"))
             && File.Exists(Path.Combine(folder, "taken.txt")) && File.ReadAllText(Path.Combine(folder, "戊.txt")) == "came meanwhile", "the disk");

        File.WriteAllText(Path.Combine(folder, "b.txt"), "a new b");                // the old place is taken
        var back = s.ChatFiles.PutBack(plan, done);
        Eq(",Done,Skipped,,,,", string.Join(",", back.Select(b => b?.Outcome.ToString())), "back, or left where it is");
        True(File.ReadAllText(Path.Combine(folder, "a.txt")) == "a.txt" && File.ReadAllText(Path.Combine(folder, "b.txt")) == "a new b" && File.Exists(Path.Combine(folder, "乙.txt")) && File.Exists(Path.Combine(folder, "new", "c.txt")), "nothing deleted or overwritten");

        plan = Ok(s.ChatFiles.Plan(p.Id, [new ChatFileAsk(ChatFileOp.Rename, root.Id, "a.txt", "1.txt"), new ChatFileAsk(ChatFileOp.Rename, root.Id, "c.txt", "2.txt")]), "two");
        int asked = 0;
        done = s.ChatFiles.Carry(plan, () => asked++ == 0);
        True(done[0].Outcome == ItemOutcome.Done && done[1].Outcome == ItemOutcome.Failed && File.Exists(Path.Combine(folder, "c.txt")), "停止 in the middle");
        File.WriteAllText(Path.Combine(folder, "1.txt"), "changed by the person");
        Eq(LeafErrors.FileChanged.Code, s.ChatFiles.PutBack(plan, done)[0]!.Failure!.Code, "a file changed since stays");

        plan = Ok(s.ChatFiles.Plan(p.Id, [new ChatFileAsk(ChatFileOp.Rename, root.Id, "c.txt", "3.txt")]), "one");
        Ok(s.FileOps.SetRootAccess(root.Id, RootAccess.Read), "改回唯讀");
        Eq(LeafErrors.RootReadOnly.Code, s.ChatFiles.Carry(plan, () => true)[0].Failure!.Code, "the folder was closed meanwhile");
        True(File.Exists(Path.Combine(folder, "c.txt")), "still there");
    }

    /// <summary>WS107: an export is checked first; without the worker it is refused; a note that changed is not exported.</summary>
    private static void WS107ChatExport()
    {
        var (s, p, root, folder) = FilesWorld();
        using var _s = s;
        var note = Ok(s.Notes.Create(p.Id, "會議", [NoteEditing.Paragraph(null, "內容")]), "note");
        Code(LeafErrors.ToolUnavailable, s.ChatFiles.PlanExport(p.Id, note.Id, "markdown", root.Id, ""), "the worker is off");
        Ok(s.Worker.Enable(p.Id), "worker");
        Code(LeafErrors.FieldType, s.ChatFiles.PlanExport(p.Id, note.Id, "pdf", root.Id, ""), "no such format");
        Code(LeafErrors.ArtifactFormat, s.ChatFiles.PlanExport(p.Id, note.Id, "xlsx", root.Id, ""), "no table");
        Code(LeafErrors.SourceOutsideRoot, s.ChatFiles.PlanExport(p.Id, note.Id, "markdown", root.Id, ".."), "outside");
        Code(LeafErrors.SourceOutsideRoot, s.ChatFiles.PlanExport(p.Id, note.Id, "markdown", root.Id, "nowhere"), "no such folder");
        var export = Ok(s.ChatFiles.PlanExport(p.Id, note.Id, "markdown", root.Id, ""), "plan");
        Eq(Path.Combine(folder, "會議.md"), export.To, "where");
        var run = Ok(s.ChatFiles.StartExport(export), "start");
        True(s.ChatFiles.FinishExport(export, run.Id) is { Ok: true, Value: null }, "nothing yet");
        Code(LeafErrors.RevisionConflict, s.ChatFiles.StartExport(export with { Revision = 2 }), "another version");
        Ok(s.Worker.Disable(p.Id), "switched off");
        Code(LeafErrors.ToolUnavailable, s.ChatFiles.FinishExport(export, run.Id), "not waited for");
        Code(LeafErrors.ToolUnavailable, s.ChatFiles.StartExport(export), "nor started");
        Eq(0, Directory.GetFileSystemEntries(folder).Length, "nothing in the folder");
        Ok(s.FileOps.SetRootAccess(root.Id, RootAccess.Read), "read-only");
        Code(LeafErrors.RootReadOnly, s.ChatFiles.PlanExport(p.Id, note.Id, "markdown", root.Id, ""), "a read-only folder");
    }
}
