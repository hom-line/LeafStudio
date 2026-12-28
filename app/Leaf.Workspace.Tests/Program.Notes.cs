using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Workspace.Tests;

/// <summary>S6.11 WS25-WS34 (spec _handoff/S6_11_NOTE_EDITOR_SPEC_zh_TW.md 4.3): the block note editor's service.</summary>
internal static partial class Program
{
    /// <summary>A service with workspace W, project P and a read-only folder of P (images are only read).</summary>
    private static (WorkspaceService S, ProjectInfo P, RootInfo Root, string Folder, string Base) NotesWorld()
    {
        var (s, b, _) = Open();
        var w = Ok(s.CreateWorkspace("W"), "workspace");
        var p = Ok(s.CreateProject(w.Id, null, "P"), "P");
        string folder = NewDir("pictures");
        var root = Ok(s.AddFolder(p.Id, folder), "add the folder");
        return (s, p, root, folder, b);
    }

    private static readonly byte[] PngHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static byte[] FakePng(int extra) => [.. PngHeader, .. Enumerable.Range(0, extra).Select(i => (byte)(i * 7))];

    private static string DocJson(IEnumerable<NoteBlock> blocks) => DocumentJson.Write(new BlockDocument(blocks.ToList()));

    private static NoteBlock Marked(string text, int end) => NoteBlock.Of("paragraph", new JsonObject
    {
        ["text"] = text,
        ["marks"] = new JsonArray(new JsonObject { ["start"] = 0L, ["end"] = (long)end, ["kind"] = "bold" }),
    });

    /// <summary>Every block kind the page edits, and a picture.</summary>
    private static List<NoteBlock> AllEdited(ArtifactId? picture)
    {
        var list = new List<NoteBlock>
        {
            NoteEditing.Heading(null, "標題", 2),
            NoteEditing.Paragraph(null, "第一段，含中文。"),
            NoteEditing.List(null, ordered: true, "一\n\n二\r\n三"),
            NoteEditing.Quote(null, "引用的話", "某本書"),
            NoteEditing.Code(null, "print('hi')", "python"),
            NoteEditing.Table(null, ["名稱", "數量"], [["蘋果", "3"], ["香蕉", "5"]]),
        };
        if (picture is { } a) list.Add(NoteEditing.Image(a, "一張圖"));
        return list;
    }

    // ------------------------------------------------------------------ WS25 open and create (E5 A)

    private static void WS25Create()
    {
        var (s, p, _, _, _) = NotesWorld();
        using var _s = s;
        var note = Ok(s.Notes.Create(p.Id, "新筆記"), "新增筆記");
        Eq(Lifecycle.Temp, note.Lifecycle, "a new note is temp");
        Eq(TheClock.GetUtcNow().AddDays(NoteEditing.TempDays), note.ExpiresAt, "ending in 30 days");
        Eq(30, NoteEditing.TempDays, "30 days");
        Eq(1, note.Revision, "version 1");
        Eq(1, note.Document.Blocks.Count, "one block");
        Eq("paragraph", note.Document.Blocks[0].Kind, "an empty paragraph");
        Eq("", NoteEditing.Text(note.Document.Blocks[0], "text"), "empty");
        Eq(NoteLock.None, NoteEditing.LockOf(note), "it can be edited");
        var open = Ok(s.Notes.Open(note.Id), "打開");
        Eq(DocJson(note.Document.Blocks), DocJson(open.Document.Blocks), "the same blocks");
        True(Ok(s.Content(p.Id), "content").Notes.Any(n => n.Id == note.Id), "listed in the project");
        Code(LeafErrors.NameInvalid, s.Notes.Create(p.Id, " "), "a title is needed");
        Code(LeafErrors.RegistryNotFound, s.Notes.Create(LeafIds.New<ProjectId>(), "x"), "no such project");

        // Someone else's note is not there for the local person.
        using var seed = new Seed(s);
        var bobs = Ok(seed.Reg.CreateWorkspace(Bob, "Bob's"), "bob's workspace");
        var bp = Ok(seed.Reg.CreateProject(Bob, bobs.Id, null, "B"), "bob's project");
        var hidden = Ok(seed.Notes.CreateNote(Bob, bp.Id, "secret", Lifecycle.Pinned, new BlockDocument([NoteEditing.Paragraph(null, "x")])), "bob's note");
        Code(LeafErrors.RegistryNotFound, s.Notes.Open(hidden.Id), "another person's note is not found");
        Code(LeafErrors.RegistryNotFound, s.Notes.Save(hidden.Id, 1, [NoteEditing.Paragraph(null, "mine")]), "nor saved");
        Code(LeafErrors.RegistryNotFound, s.Notes.Create(bp.Id, "x"), "nor made in their project");
        Eq(1, Ok(seed.Notes.GetNote(Bob, hidden.Id), "bob's").Revision, "bob's note unchanged");

        // What the page edits and what it only shows (E1, E5 A).
        var info = note with { Lifecycle = Lifecycle.Cache };
        Eq(NoteLock.Kind, NoteEditing.LockOf(info), "a cache note is only shown");
        Eq(NoteLock.Kind, NoteEditing.LockOf(note with { Lifecycle = Lifecycle.TaskMemory }), "task memory is only shown");
        Eq(NoteLock.Kind, NoteEditing.LockOf(note with { Lifecycle = Lifecycle.Evidence }), "evidence is only shown");
        foreach (var l in new[] { Lifecycle.Pinned, Lifecycle.ProjectKnowledge, Lifecycle.Temp, Lifecycle.GeneratedDraft })
            Eq(NoteLock.None, NoteEditing.LockOf(note with { Lifecycle = l }), l + " is edited");
        Eq(NoteLock.Archived, NoteEditing.LockOf(note with { Lifecycle = Lifecycle.Pinned, Archived = true }), "an archived note is only shown");
    }

    // ------------------------------------------------------------------ WS26 save, close, open again (E4 A, NOTE-01)

    private static void WS26Save()
    {
        var (s, p, root, folder, b) = NotesWorld();
        byte[] png = FakePng(300);
        File.WriteAllBytes(Path.Combine(folder, "圖.png"), png);
        var note = Ok(s.Notes.Create(p.Id, "存關重開"), "create");
        var picture = Ok(s.Notes.InsertImage(p.Id, root.Id, Entry(s, root.Id, "圖.png")), "插入圖片");
        var blocks = AllEdited(picture.Id);
        var saved = Ok(s.Notes.Save(note.Id, note.Revision, blocks, "my edit"), "儲存");
        Eq(2, saved.Revision, "a new version");
        string json = DocJson(blocks);
        Eq(json, DocJson(saved.Document.Blocks), "saved as given");
        Eq("一,二,三", string.Join(",", ((JsonArray)saved.Document.Blocks[2].Data["items"]!).Select(n => n!.GetValue<string>())), "one item per line, blank lines dropped");
        Eq("my edit", Ok(s.Notes.History(note.Id), "history")[^1].Reason, "the reason is kept");
        Eq(2, Ok(s.Notes.Save(note.Id, 2, blocks), "save the same again").Revision, "the same content is no new version");
        Code(LeafErrors.BlockInvalid, s.Notes.Save(note.Id, 2, [NoteEditing.Heading(null, "", 1)]), "an empty heading is refused");
        Eq(2, Ok(s.Notes.Open(note.Id), "open").Revision, "nothing saved by the refusal");
        s.Dispose();

        // Close the service and open it again on the same folder: the same note, block for block.
        using var again = Ok(WorkspaceService.Open(b, NewDir("temp"), TheClock), "open again");
        var back = Ok(again.Notes.Open(note.Id), "the note after reopening");
        Eq(json, DocJson(back.Document.Blocks), "text, list, table and picture the same after reopening");
        Eq(png.Length, Ok(again.Notes.ReadImage(picture.Id), "the picture").Length, "and the picture reads back");
        True(Ok(again.Notes.ReadImage(picture.Id), "the picture").SequenceEqual(png), "byte for byte");
    }

    // ------------------------------------------------------------------ WS27 conflict (E4 A)

    private static void WS27Conflict()
    {
        var (s, p, _, _, _) = NotesWorld();
        using var _s = s;
        using var seed = new Seed(s);
        var note = Ok(s.Notes.Create(p.Id, "衝突"), "create");
        // Someone else saves first (another window, an agent with edit, a sync).
        var theirs = Ok(seed.Notes.SaveRevision(Me, note.Id, 1, new BlockDocument([NoteEditing.Paragraph(note.Document.Blocks[0], "他們的版本")])), "theirs");
        Eq(2, theirs.Revision, "they made version 2");
        var mine = new List<NoteBlock> { NoteEditing.Paragraph(note.Document.Blocks[0], "我的版本") };
        Code(LeafErrors.RevisionConflict, s.Notes.Save(note.Id, 1, mine), "my save from version 1 is refused");
        var now = Ok(s.Notes.Open(note.Id), "open");
        Eq(2, now.Revision, "still version 2");
        Eq("他們的版本", NoteEditing.Text(now.Document.Blocks[0], "text"), "their text kept: nothing overwritten");
        Eq(ChangeKind.Changed, Ok(s.Notes.Compare(note.Id, 1, 2), "what they changed").Single().Kind, "the page can show which block they changed");
        // 另存成新筆記: mine is kept as another note; theirs is untouched.
        var copy = Ok(s.Notes.Create(p.Id, "衝突（我的版本）", mine), "另存成新筆記");
        Eq(Lifecycle.Temp, copy.Lifecycle, "a temp note");
        Eq("我的版本", NoteEditing.Text(copy.Document.Blocks[0], "text"), "with my text");
        True(copy.Document.Blocks[0].Id != mine[0].Id, "its blocks get new IDs");
        Eq(2, Ok(s.Notes.Open(note.Id), "open").Revision, "the first note unchanged");
        // 載入最新版: from version 2 my save works.
        Eq(3, Ok(s.Notes.Save(note.Id, 2, mine), "save on the newest").Revision, "version 3");
        Code(LeafErrors.RevisionConflict, s.Notes.Save(note.Id, 9, mine), "a version from the future is refused too");
    }

    // ------------------------------------------------------------------ WS28 blocks the page does not edit are kept (E1, E3 A)

    private static void WS28Kept()
    {
        var (s, p, _, _, _) = NotesWorld();
        using var _s = s;
        using var seed = new Seed(s);
        var formula = NoteBlock.Of("formula", new JsonObject { ["latex"] = "E=mc^2" });
        var graph = NoteBlock.Of("graph", new JsonObject
        {
            ["layout"] = "flowchart",
            ["nodes"] = new JsonArray(new JsonObject { ["id"] = "a", ["label"] = "開始" }),
            ["edges"] = new JsonArray(),
        });
        Eq(null, BlockKinds.Validate(graph), "a valid graph");
        var big = NoteEditing.Table(null, Enumerable.Range(1, 51).Select(i => "c" + i).ToList(), [(IReadOnlyList<string>)Enumerable.Repeat("x", 51).ToList()]);
        var tall = NoteEditing.Table(null, ["a"], Enumerable.Range(0, 501).Select(i => (IReadOnlyList<string>)new[] { i.ToString() }).ToList());
        var fits = NoteEditing.Table(null, ["a"], Enumerable.Range(0, 500).Select(i => (IReadOnlyList<string>)new[] { i.ToString() }).ToList());
        var note = Ok(seed.Notes.CreateNote(Me, p.Id, "kept", Lifecycle.Pinned, new BlockDocument([NoteEditing.Paragraph(null, "x"), formula, graph, big, tall])), "create");

        // A later Leaf's blocks: a kind and a version this one does not know (written as S6.5 BC4 does).
        Guid g1 = Guid.CreateVersion7(), g2 = Guid.CreateVersion7();
        string future = "{\"block_id\":\"" + g1.ToString("D") + "\",\"kind\":\"timeline\",\"schema_version\":1,\"data\":{\"events\":[1,2]},\"provenance_refs\":[]}";
        string newer = "{\"block_id\":\"" + g2.ToString("D") + "\",\"kind\":\"paragraph\",\"schema_version\":2,\"data\":{\"text\":\"v2\",\"style\":\"x\"},\"provenance_refs\":[],\"extra\":true}";
        string known = string.Join(",", note.Document.Blocks.Select(DocumentJson.BlockJson));
        string json = "{\"schema\":\"leaf.note/1\",\"blocks\":[" + known + "," + future + "," + newer + "]}";
        seed.Reg.Connection.Execute("INSERT INTO note_revisions (id, note_id, number, document_json, document_sha256, author_id, author_type, reason, created_at) " +
            "VALUES (?, ?, 2, ?, ?, 'local-user', 'user', 'future', ?)", Guid.CreateVersion7().ToString("D"), LeafIds.Format(note.Id), json, DocumentJson.Sha256(json),
            ProjectRegistry.StampOf(TheClock.Now));
        seed.Reg.Connection.Execute("UPDATE notes SET revision = 2 WHERE id = ?", LeafIds.Format(note.Id));

        var open = Ok(s.Notes.Open(note.Id), "open");
        var list = open.Document.Blocks;
        Eq(7, list.Count, "seven blocks");
        Eq("True,False,False,False,False,False,False", string.Join(",", list.Select(NoteEditing.CanEdit)), "only the paragraph is edited here");
        True(NoteEditing.CanEdit(fits), "a 500-row table is edited");
        Eq(2, list.Count(x => x.IsUnknown), "two unknown blocks");

        // The page changes the paragraph and moves the formula down; every other block goes back as it came.
        var edited = new List<NoteBlock> { NoteEditing.Paragraph(list[0], "changed"), list[2], list[1], list[3], list[4], list[5], list[6] };
        var saved = Ok(s.Notes.Save(note.Id, 2, edited), "save around them");
        string stored = seed.Reg.Connection.Scalar("SELECT document_json FROM note_revisions WHERE note_id = ? AND number = 3", LeafIds.Format(note.Id))!;
        True(stored.Contains(future, StringComparison.Ordinal) && stored.Contains(newer, StringComparison.Ordinal), "the unknown blocks are stored byte for byte");
        foreach (int i in new[] { 1, 2, 3, 4 })
            True(stored.Contains(DocumentJson.BlockJson(list[i]), StringComparison.Ordinal), "a shown-only block is stored as it was: " + list[i].Kind);
        Eq(501, ((JsonArray)saved.Document.Blocks[4].Data["rows"]!).Count, "the big table is whole (not cut to what the page shows)");
        Eq(ChangeKind.Changed, Ok(s.Notes.Compare(note.Id, 2, 3), "compare").First(c => c.BlockId == list[0].Id).Kind, "the paragraph changed");
        True(Ok(s.Notes.Compare(note.Id, 2, 3), "compare").All(c => c.BlockId == list[0].Id || c.Kind == ChangeKind.Moved), "the others only moved");
    }

    // ------------------------------------------------------------------ WS29 the blocks the page makes (E3 A)

    private static void WS29Blocks()
    {
        var bold = Marked("bold text", 4);
        Eq(null, BlockKinds.Validate(bold), "a paragraph with formatting");
        True(ReferenceEquals(bold, NoteEditing.Paragraph(bold, "bold text")), "the same text: the same block, formatting kept");
        True(!NoteEditing.LosesMarks(bold, "bold text"), "nothing lost");
        True(NoteEditing.LosesMarks(bold, "other text"), "changed text loses the formatting (the page says so first)");
        var plain = NoteEditing.Paragraph(bold, "other text");
        Eq(bold.Id, plain.Id, "the same block ID");
        True(plain.Data["marks"] is null, "no formatting");
        Eq(null, BlockKinds.Validate(plain), "valid");
        True(!NoteEditing.LosesMarks(NoteEditing.Paragraph(null, "x"), "y"), "no formatting, nothing to lose");

        var withSource = new NoteBlock(Guid.CreateVersion7(), "paragraph", 1, new JsonObject { ["text"] = "a" }, ["source:" + Guid.CreateVersion7().ToString("D")]);
        Eq(withSource.ProvenanceRefs![0], NoteEditing.Paragraph(withSource, "b").ProvenanceRefs![0], "where it came from is kept");
        var asHeading = NoteEditing.Heading(withSource, "h", 9);
        True(asHeading.Id != withSource.Id, "another kind is a new block");
        Eq(6, asHeading.Data["level"]!.GetValue<long>(), "levels 1-6");
        Eq(1, NoteEditing.Heading(null, "h", 0).Data["level"]!.GetValue<long>(), "levels 1-6 (low)");

        var list = NoteEditing.List(null, false, "\n \n");
        Eq(1, ((JsonArray)list.Data["items"]!).Count, "an empty list keeps one item");
        Eq(null, BlockKinds.Validate(list), "valid");
        Eq(null, NoteEditing.Quote(null, "q", "  ").Data["cite"], "no source given, no cite");

        var code = NoteEditing.Code(null, "SELECT 1", " SQL ");
        Eq("sql", code.Data["language"]!.GetValue<string>(), "the language picked by hand");
        True(NoteEditing.Code(null, "x", null).Data["language"] is null, "none picked: the page shows the guess");
        var named = new NoteBlock(Guid.CreateVersion7(), "code", 1, new JsonObject { ["text"] = "x", ["filename"] = "a.py" });
        Eq("a.py", NoteEditing.Code(named, "y", "python").Data["filename"]!.GetValue<string>(), "the file name is kept");

        var typed = new NoteBlock(Guid.CreateVersion7(), "table", 1, new JsonObject
        {
            ["columns"] = new JsonArray(new JsonObject { ["name"] = "n", ["type"] = "number" }, new JsonObject { ["name"] = "t" }),
            ["rows"] = new JsonArray(),
        });
        var t2 = NoteEditing.Table(typed, ["數", "字"], [["1"], ["2", "b", "extra"]]);
        Eq("number", t2.Data["columns"]![0]!["type"]!.GetValue<string>(), "column types kept by position");
        Eq("[[\"1\",\"\"],[\"2\",\"b\"]]", t2.Data["rows"]!.ToJsonString(), "rows as wide as the columns");
        Eq(null, BlockKinds.Validate(t2), "valid");
        True(NoteEditing.Table(typed, ["a", "b", "c"], []).Data["columns"]![0]!["type"] is null, "another column count: no types");
        Eq("paragraph,heading,list,quote,code,table", string.Join(",", NoteEditing.EditableKinds), "the edited kinds");

        // The formatting kept or dropped is what is stored.
        var (s, p, _, _, _) = NotesWorld();
        using var _s = s;
        using var seed = new Seed(s);
        var keep = Marked("keep me", 4);
        var lose = Marked("lose me", 4);
        var note = Ok(seed.Notes.CreateNote(Me, p.Id, "marks", Lifecycle.Temp, new BlockDocument([keep, lose]), TheClock.GetUtcNow().AddDays(5)), "create");
        var saved = Ok(s.Notes.Save(note.Id, 1, [NoteEditing.Paragraph(keep, "keep me"), NoteEditing.Paragraph(lose, "lost it")]), "save");
        True(saved.Document.Blocks[0].Data["marks"] is JsonArray { Count: 1 }, "unchanged text: formatting stored");
        True(saved.Document.Blocks[1].Data["marks"] is null, "changed text: no formatting stored");
    }

    // ------------------------------------------------------------------ WS30 pinned and temp (E5 A)

    private static void WS30Pin()
    {
        var (s, p, _, _, _) = NotesWorld();
        using var _s = s;
        using var seed = new Seed(s);
        seed.GrantWorker(p.Id);
        var note = Ok(s.Notes.Create(p.Id, "固定"), "create");
        var pinned = Ok(s.Notes.Pin(note.Id), "固定");
        Eq(Lifecycle.Pinned, pinned.Lifecycle, "pinned");
        Eq(null, pinned.ExpiresAt, "no end date");
        Ok(s.Notes.Save(note.Id, pinned.Revision, [NoteEditing.Paragraph(null, "the person edits a pinned note")]), "a person edits it");
        Code(LeafErrors.NoteLifecycleDenied, seed.Notes.SetLifecycle(Worker, note.Id, Lifecycle.Temp, TheClock.GetUtcNow().AddDays(1)), "an agent cannot unpin it");
        Code(LeafErrors.NoteLifecycleDenied, seed.Notes.SaveRevision(Worker, note.Id, 2, new BlockDocument([NoteEditing.Paragraph(null, "agent")])), "nor save over it");
        var temp = Ok(s.Notes.Unpin(note.Id), "改回暫存");
        Eq(Lifecycle.Temp, temp.Lifecycle, "temp again");
        Eq(TheClock.GetUtcNow().AddDays(30), temp.ExpiresAt, "30 days from now");
        // An AI draft: shown as one, edited, and 固定 is the person's approval; an agent cannot promote it.
        var draft = Ok(seed.Notes.CreateNote(Worker, p.Id, "草稿", Lifecycle.GeneratedDraft, new BlockDocument([NoteEditing.Paragraph(null, "AI")]), null, "model-x"), "an AI draft");
        Eq("model-x", Ok(s.Notes.Open(draft.Id), "open").GeneratedBy, "who made it is shown");
        Eq(NoteLock.None, NoteEditing.LockOf(draft), "editable");
        Code(LeafErrors.NoteLifecycleDenied, seed.Notes.SetLifecycle(Worker, draft.Id, Lifecycle.Pinned), "the agent cannot pin its own draft");
        Eq(Lifecycle.Pinned, Ok(s.Notes.Pin(draft.Id), "the person pins it").Lifecycle, "approved");
        Code(LeafErrors.RegistryNotFound, s.Notes.Pin(LeafIds.New<NoteId>()), "no such note");
    }

    // ------------------------------------------------------------------ WS31 history and restore (E6 A)

    private static void WS31History()
    {
        var (s, p, _, _, _) = NotesWorld();
        using var _s = s;
        var note = Ok(s.Notes.Create(p.Id, "歷史"), "create");
        var first = note.Document.Blocks[0];
        Ok(s.Notes.Save(note.Id, 1, [NoteEditing.Paragraph(first, "二")], "second"), "v2");
        var v3 = Ok(s.Notes.Save(note.Id, 2, [NoteEditing.Paragraph(first, "三"), NoteEditing.Quote(null, "加的", null)], "third"), "v3");
        var history = Ok(s.Notes.History(note.Id), "歷史");
        Eq("1,2,3", string.Join(",", history.Select(h => h.Number)), "every version");
        Eq("created,second,third", string.Join(",", history.Select(h => h.Reason)), "with the reasons");
        True(history.All(h => h.AuthorId == "local-user"), "who");
        Eq("二", NoteEditing.Text(Ok(s.Notes.Revision(note.Id, 2), "version 2").Blocks[0], "text"), "an old version reads back");
        var changes = Ok(s.Notes.Compare(note.Id, 2, 3), "compare");
        Eq("Added,Changed", string.Join(",", changes.Select(c => c.Kind).Order()), "what differs from the current one");
        var restored = Ok(s.Notes.Restore(note.Id, 2, v3.Revision), "還原成這個版本");
        Eq(4, restored.Revision, "a new version");
        Eq("二", NoteEditing.Text(restored.Document.Blocks[0], "text"), "with version 2's content");
        Eq(1, restored.Document.Blocks.Count, "the added block is gone from the new version");
        Eq(4, Ok(s.Notes.History(note.Id), "history").Count, "no version removed");
        Eq(2, Ok(s.Notes.Revision(note.Id, 3), "version 3").Blocks.Count, "version 3 still there");
        Code(LeafErrors.RevisionConflict, s.Notes.Restore(note.Id, 1, 3), "a restore from an old version is refused");
    }

    // ------------------------------------------------------------------ WS32 proposals (E6 A, NOTE-05)

    private static void WS32Proposals()
    {
        var (s, p, _, _, _) = NotesWorld();
        using var _s = s;
        using var seed = new Seed(s);
        seed.GrantWorker(p.Id);
        var note = Ok(s.Notes.Create(p.Id, "提案"), "create");
        note = Ok(s.Notes.Save(note.Id, 1, [NoteEditing.Paragraph(note.Document.Blocks[0], "原文")]), "the original");
        note = Ok(s.Notes.Pin(note.Id), "pinned");
        var one = Ok(seed.Notes.Propose(Worker, note.Id, note.Revision, new BlockDocument([NoteEditing.Paragraph(note.Document.Blocks[0], "AI 的修改")])), "a proposal");
        var two = Ok(seed.Notes.Propose(Worker, note.Id, note.Revision, new BlockDocument([NoteEditing.Paragraph(note.Document.Blocks[0], "另一個")])), "another");
        var open = Ok(s.Notes.Proposals(note.Id), "提案");
        Eq(2, open.Count, "two waiting");
        Eq("worker-1", open[0].ProposedBy, "who proposed");
        Eq("原文", NoteEditing.Text(Ok(s.Notes.Open(note.Id), "open").Document.Blocks[0], "text"), "the pinned note is unchanged by proposals (the original can be compared)");
        Eq("AI 的修改", NoteEditing.Text(open[0].Document.Blocks[0], "text"), "the proposal's content");
        Code(LeafErrors.NoteLifecycleDenied, seed.Notes.AcceptProposal(Worker, one.Id), "an agent cannot accept");
        var after = Ok(s.Notes.Accept(one.Id), "接受");
        Eq(note.Revision + 1, after.Revision, "a new version");
        Eq("AI 的修改", NoteEditing.Text(after.Document.Blocks[0], "text"), "with the proposal");
        var last = Ok(s.Notes.History(note.Id), "history")[^1];
        Eq("worker-1", last.ProposedBy, "the proposer is recorded");
        Eq("local-user", last.AuthorId, "the person is the author");
        Eq("原文", NoteEditing.Text(Ok(s.Notes.Revision(note.Id, note.Revision), "the original").Blocks[0], "text"), "the original version is kept");
        Code(LeafErrors.RevisionConflict, s.Notes.Accept(two.Id), "the other was based on the old version: refused, still open");
        Eq(1, Ok(s.Notes.Proposals(note.Id), "proposals").Count, "one still waiting");
        Eq(ProposalState.Rejected, Ok(s.Notes.Reject(two.Id), "拒絕").State, "rejected");
        Eq(0, Ok(s.Notes.Proposals(note.Id), "proposals").Count, "none waiting");
        Code(LeafErrors.ProposalState, s.Notes.Reject(two.Id), "decided once");
        Eq(after.Revision, Ok(s.Notes.Open(note.Id), "open").Revision, "rejecting changes nothing");
    }

    // ------------------------------------------------------------------ WS33 pictures (E7 A)

    private static void WS33Images()
    {
        var (s, p, root, folder, b) = NotesWorld();
        using var _s = s;
        byte[] png = FakePng(1000);
        string file = Path.Combine(folder, "photo.PNG");
        File.WriteAllBytes(file, png);
        var stamp = File.GetLastWriteTimeUtc(file);
        var entry = Entry(s, root.Id, "photo.PNG");
        var art = Ok(s.Notes.InsertImage(p.Id, root.Id, entry), "插入圖片");
        Eq(Sha(file), art.Sha256, "the artifact is the file, byte for byte");
        Eq(p.Id, art.ProjectId, "in this project");
        Eq(ArtifactState.Ready, art.State, "ready");
        Eq("image/png", art.MediaType, "an image");
        True(png.SequenceEqual(File.ReadAllBytes(file)) && File.GetLastWriteTimeUtc(file) == stamp, "the file is only read");
        Eq(RootAccess.Read, Ok(s.Content(p.Id), "content").Roots.Single().Access, "a read-only folder is enough");
        var block = NoteEditing.Image(art.Id, "照片");
        Eq(null, BlockKinds.Validate(block), "a valid picture block");
        True(block.Data.ToJsonString().Length < 200, "the note holds a reference, not the picture");
        True(Ok(s.Notes.ReadImage(art.Id), "read").SequenceEqual(png), "the picture reads back");

        // Refused: not a picture, too big, changed since listed, another project's folder, a folder.
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "text");
        Code(LeafErrors.ArtifactFormat, s.Notes.InsertImage(p.Id, root.Id, Entry(s, root.Id, "notes.txt")), "a text file", "not_an_image");
        File.WriteAllBytes(Path.Combine(folder, "photo.dat"), png);
        Code(LeafErrors.ArtifactFormat, s.Notes.InsertImage(p.Id, root.Id, Entry(s, root.Id, "photo.dat")), "a picture's bytes under another extension", "not_an_image");
        File.WriteAllText(Path.Combine(folder, "fake.png"), "not a picture");
        Code(LeafErrors.ArtifactFormat, s.Notes.InsertImage(p.Id, root.Id, Entry(s, root.Id, "fake.png")), "a .png that is not one", "not_an_image");
        using (var f = new FileStream(Path.Combine(folder, "huge.png"), FileMode.CreateNew)) { f.Write(PngHeader); f.SetLength(FileOps.MaxImageBytes + 1); }
        Code(LeafErrors.ArtifactFormat, s.Notes.InsertImage(p.Id, root.Id, Entry(s, root.Id, "huge.png")), "over 20 MB", "too_large");
        File.WriteAllBytes(Path.Combine(folder, "edge.png"), [.. PngHeader, .. new byte[FileOps.MaxImageBytes - PngHeader.Length]]);
        Ok(s.Notes.InsertImage(p.Id, root.Id, Entry(s, root.Id, "edge.png")), "exactly 20 MB is fine");
        var listed = Entry(s, root.Id, "photo.PNG");
        File.AppendAllText(file, "x");
        Code(LeafErrors.FileChanged, s.Notes.InsertImage(p.Id, root.Id, listed), "changed after listing");
        Directory.CreateDirectory(Path.Combine(folder, "sub"));
        Code(LeafErrors.FieldMissing, s.Notes.InsertImage(p.Id, root.Id, Entry(s, root.Id, "sub")), "a folder");
        var w = Ok(s.Tree(), "tree")[0].Workspace;
        var q = Ok(s.CreateProject(w.Id, null, "Q"), "Q");
        Code(LeafErrors.WorkspaceMismatch, s.Notes.InsertImage(q.Id, root.Id, Entry(s, root.Id, "edge.png")), "P's folder into Q's note");
        int artifacts = Ok(s.Content(p.Id), "content").Artifacts.Count;
        Eq(2, artifacts, "only the two good pictures became artifacts");

        // The stored picture changed on disk: HASH_MISMATCH, never a wrong picture.
        string blob = Directory.EnumerateFiles(b, "*", SearchOption.AllDirectories).First(x => Path.GetFileName(x).Contains(art.Sha256, StringComparison.OrdinalIgnoreCase));
        File.SetAttributes(blob, FileAttributes.Normal);
        File.WriteAllBytes(blob, FakePng(1000).Reverse().ToArray());
        Code(LeafErrors.HashMismatch, s.Notes.ReadImage(art.Id), "a changed blob is refused");
        Code(LeafErrors.RegistryNotFound, s.Notes.ReadImage(LeafIds.New<ArtifactId>()), "no such artifact");
    }

    // ------------------------------------------------------------------ WS34 source scan

    private static void WS34Source()
    {
        string dir = Path.Combine(_repo, "app", "Leaf.Workspace");
        string notes = File.ReadAllText(Path.Combine(dir, "NoteEditing.cs"));
        foreach (string word in new[] { "File" + ".Write", "File" + ".Delete", "File" + ".Move", "Directory" + ".", "FileMode" + ".", "FileAccess" + ".Write",
                     "Lifecycle" + ".Cache", ".Propose" + "(", ".PurgeCache" + "(", ".ArchiveExpired" + "(", "ExportCopy" + "(" })
            True(!notes.Contains(word, StringComparison.Ordinal), "the note editor writes no file and makes no cache, proposal or purge (" + word + ")");
        Eq(1, Regex.Matches(notes, @"FileOps\.ReadAll\(").Count, "it reads the picture once, through FileOps");
        Eq(1, Regex.Matches(notes, @"FileOps\.Item\(").Count, "after FileOps' checks (inside the folder, no link, as listed)");
        True(notes.Contains("ResolveRootFor(Me, root, Permission.Read)", StringComparison.Ordinal), "the folder is checked again");
        True(notes.Contains("Notes.SetLifecycle(Me, note, Lifecycle.Pinned)", StringComparison.Ordinal), "固定 is the person's");
        // The service shows the editor as a property: no new command on WorkspaceService itself (WS10).
        True(typeof(WorkspaceService).GetProperty("Notes")?.PropertyType == typeof(NoteEditing), "WorkspaceService.Notes");
        True(typeof(NoteEditing).GetConstructors().Length == 0, "made only by the service");
    }
}
