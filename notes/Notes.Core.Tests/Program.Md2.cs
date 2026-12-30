// LN2 tests: editing Markdown notes (spec _handoff/LN2_MD_EDITOR_SPEC_zh_TW.md, E1-E12 all A). Every file is made here,
// in the test's own temp folder.
using System.Globalization;
using System.Text;
using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Links;
using DuplexScanPDF.Notes.Markdown;

namespace DuplexScanPDF.Notes.Tests;

internal static partial class Program
{
    private static void RunMarkdownEdit()
    {
        Run("md-save-whole", MdSaveWhole);
        Run("md-create", MdCreate);
        Run("md-task-toggle", MdTaskToggle);
        Run("md-properties-edit", MdPropertiesEdit);
        Run("md-templates", MdTemplatesTest);
        Run("md-daily", MdDaily);
        Run("md-attachments", MdAttachmentsTest);
        Run("md-rename-self", MdRenameSelf);
        Run("md-mentions-link", MdMentionsLink);
        Run("md-delete-move", MdDeleteMove);
        Run("md-blocks", MdBlocksTest);
    }

    private static NoteIndexEntry MdEntry(string root, string title) => NotesIndexer.Refresh([root], null).Entries.Single(e => e.Title == title && e.IsMarkdownNote);

    /// <summary>E2 A: 儲存 writes the whole typed text (BOM and CRLF kept, a restore point, read back); a file changed
    /// elsewhere is left as it is and the typed text goes into a copy beside it.</summary>
    private static void MdSaveWhole()
    {
        string root = NewDir("md-save");
        string a = WriteMd(root, "甲.md", "---\r\ntags: [x]\r\n---\r\n第一行\r\n", bom: true);
        var store = new RestorePointStore(NewDir("md-save-restore"));
        var r = MdNoteFiles.SaveText(store, MdEntry(root, "甲"), "---\ntags: [x]\n---\n第一行\n第二行\n");
        True(r.Completed && r.Written == 1, "written: " + string.Join(",", r.Items.Select(i => i.Status + i.Error)));
        byte[] now = File.ReadAllBytes(a);
        True(now.Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }), "BOM kept");
        Eq("---\r\ntags: [x]\r\n---\r\n第一行\r\n第二行\r\n", Encoding.UTF8.GetString(now, 3, now.Length - 3), "a lone LF becomes CRLF in a CRLF file");
        True(store.List().Count == 1, "one restore point");
        // unchanged text: nothing written
        var same = MdNoteFiles.SaveText(store, MdEntry(root, "甲"), Encoding.UTF8.GetString(now, 3, now.Length - 3));
        True(same.Completed && same.Written == 0, "same text: nothing written");
        // changed elsewhere since the scan: a conflict copy, the file untouched
        var old = MdEntry(root, "甲");
        File.WriteAllText(a, "別的程式改的\n", Utf8NoBomMd);
        var c = MdNoteFiles.SaveText(store, old, "我打的字\n");
        var item = c.Items.Single();
        Eq("SAVED_AS_CONFLICT_COPY", item.Status, "conflict copy");
        Eq("別的程式改的\n", File.ReadAllText(a), "the other program's text stays");
        True(item.ConflictCopyPath is { } copy && File.Exists(copy) && File.ReadAllText(copy).Contains("我打的字", StringComparison.Ordinal), "the typed text is in the copy");
    }

    /// <summary>E10 A: a new .md (UTF-8, no BOM, LF); an existing name is never written over; a title with file characters is made usable.</summary>
    private static void MdCreate()
    {
        string root = NewDir("md-create");
        var r = MdNoteFiles.Create(root, "新的筆記", "第一行\r\n第二行");
        True(r.Ok && r.Path is { } p && File.Exists(p), "made: " + r.Message);
        byte[] bytes = File.ReadAllBytes(r.Path!);
        True(bytes.Length < 3 || !(bytes[0] == 0xEF && bytes[1] == 0xBB), "no BOM");
        Eq("第一行\n第二行", Encoding.UTF8.GetString(bytes), "LF");
        Eq(NotesIndexer.MarkdownId(r.Path!), r.DocumentId, "the .md id from its path");
        var again = MdNoteFiles.Create(root, "新的筆記", "別的");
        True(!again.Ok && again.Text?.Key == "core.md.exists", "an existing name is refused");
        Eq("第一行\n第二行", File.ReadAllText(r.Path!), "not written over");
        Eq("甲 乙 丙", MdNoteFiles.FileTitle("甲/乙:[丙]"), "file characters and [ ] become spaces");
        Eq(120, MdNoteFiles.FileTitle(new string('字', 300)).Length, "at most 120 characters");
        var bad = MdNoteFiles.Create(root, "", "x");
        True(!bad.Ok, "an empty title is refused");
    }

    /// <summary>E4 A: a task box: only that line changes; anything else is refused.</summary>
    private static void MdTaskToggle()
    {
        string root = NewDir("md-task");
        string text = "---\ntitle: t\n---\n- [ ] 一\n  1. [x] 二\n- 不是待辦 [ ]\n";
        string a = WriteMd(root, "t.md", text);
        Eq(false, MdEdits.TaskState(text, 3), "line 3 open");
        Eq(true, MdEdits.TaskState(text, 4), "line 4 done");
        Eq(null, MdEdits.TaskState(text, 5), "line 5 is no task");
        Eq("---\ntitle: t\n---\n- [x] 一\n  1. [x] 二\n- 不是待辦 [ ]\n", MdEdits.ToggleTask(text, 3), "ticked");
        Eq("---\ntitle: t\n---\n- [ ] 一\n  1. [ ] 二\n- 不是待辦 [ ]\n", MdEdits.ToggleTask(text, 4), "unticked");
        Eq(null, MdEdits.ToggleTask(text, 5), "not a task: nothing");
        True(!MdEdits.OnlyTaskToggled(text, text.Replace("一", "壹", StringComparison.Ordinal).Replace("[ ] 壹", "[x] 壹", StringComparison.Ordinal), 3), "other text changed: refused");
        var store = new RestorePointStore(NewDir("md-task-restore"));
        var r = MdNoteWriter.Apply(store, "task", [MdEdits.ToggleTaskJob(NotesIndexer.Refresh([root], null).Entries.Single(), 3)]);
        True(r.Completed && r.Written == 1, "written");
        Eq("---\ntitle: t\n---\n- [x] 一\n  1. [x] 二\n- 不是待辦 [ ]\n", File.ReadAllText(a), "only the box changed");
    }

    /// <summary>E7 A: a property changes, is added or removed; only those lines change; nested fields are refused.</summary>
    private static void MdPropertiesEdit()
    {
        string root = NewDir("md-props");
        string text = "---\ntitle: 甲\ntags:\n  - a\n  - b\nnested:\n  x: 1\n---\n正文\n";
        string a = WriteMd(root, "甲.md", text);
        var store = new RestorePointStore(NewDir("md-props-restore"));
        var r1 = MdNoteWriter.Apply(store, "p", [MdEdits.SetListJob(MdEntry(root, "甲"), "tags", ["a", "c d"])]);
        True(r1.Completed && r1.Written == 1, "list set");
        Eq("---\ntitle: 甲\ntags: [a, c d]\nnested:\n  x: 1\n---\n正文\n", File.ReadAllText(a), "the list's lines became one line");
        var r2 = MdNoteWriter.Apply(store, "p", [MdEdits.SetFieldJob(MdEntry(root, "甲"), "status", "草稿: 一")]);
        True(r2.Completed && r2.Written == 1, "field added");
        string now = File.ReadAllText(a);
        True(now.EndsWith("---\n正文\n", StringComparison.Ordinal) && now.Contains("status:", StringComparison.Ordinal), "added inside the frontmatter: " + now);
        Eq("草稿: 一", MdParser.Parse(now).Frontmatter.Get("status"), "a value with a colon reads back the same");
        var r3 = MdNoteWriter.Apply(store, "p", [MdEdits.RemoveFieldJob(MdEntry(root, "甲"), "status")]);
        True(r3.Completed && r3.Written == 1, "removed");
        Eq("---\ntitle: 甲\ntags: [a, c d]\nnested:\n  x: 1\n---\n正文\n", File.ReadAllText(a), "back as it was");
        var r4 = MdNoteWriter.Apply(store, "p", [MdEdits.SetFieldJob(MdEntry(root, "甲"), "nested", "2")]);
        True(r4.Items.Single().Status == "FAILED" && r4.Items.Single().Error!.Contains("MD_FIELD_NOT_SIMPLE", StringComparison.Ordinal), "a nested field is not changed, and says why");
        Eq("---\ntitle: 甲\ntags: [a, c d]\nnested:\n  x: 1\n---\n正文\n", File.ReadAllText(a), "file unchanged");
        // a note with no frontmatter gets one
        string b = WriteMd(root, "乙.md", "只有正文\n");
        var r5 = MdNoteWriter.Apply(store, "p", [MdEdits.SetListJob(MdEntry(root, "乙"), "tags", ["新"])]);
        True(r5.Completed && r5.Written == 1, "frontmatter made");
        Eq("新", MdParser.Parse(File.ReadAllText(b)).Frontmatter.List("tags").Single(), "tag reads back");
        True(File.ReadAllText(b).EndsWith("只有正文\n", StringComparison.Ordinal), "body kept");
    }

    /// <summary>E9 A: Templates\*.md listed; variables filled; the starter templates are Leaf's own and never overwrite.</summary>
    private static void MdTemplatesTest()
    {
        string root = NewDir("md-tpl");
        Eq(0, MdTemplates.List(root).Count, "no folder: none");
        var made = MdTemplates.CreateStarters(root, english: false);
        Eq(3, made.Count, "three starters");
        True(MdTemplates.List(root).Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).SequenceEqual(MdTemplates.Starters(false).Select(s => s.Name).OrderBy(n => n, StringComparer.Ordinal)), "listed");
        File.WriteAllText(Path.Combine(MdTemplates.FolderOf(root), MdTemplates.DailyTemplate + ".md"), "我的 {{date}}", Utf8NoBomMd);
        Eq(0, MdTemplates.CreateStarters(root, english: false).Count, "existing ones are not overwritten");
        Eq("我的 {{date}}", File.ReadAllText(Path.Combine(MdTemplates.FolderOf(root), MdTemplates.DailyTemplate + ".md")), "the person's own text stays");
        var now = new DateTimeOffset(2026, 12, 28, 9, 5, 0, TimeSpan.FromHours(8));
        Eq("# 甲 2026-12-28 09:05 Monday", MdTemplates.Expand("# {{title}} {{date}} {{time}} {{weekday}}", "甲", now, CultureInfo.InvariantCulture), "variables");
        True(MdTemplates.IsTemplate(Path.Combine(root, "Templates", "x.md"), [root]) && !MdTemplates.IsTemplate(Path.Combine(root, "x.md"), [root]), "Templates\\ only");
        File.WriteAllBytes(Path.Combine(MdTemplates.FolderOf(root), "big.md"), new byte[1024 * 1024 + 1]);
        Eq(null, MdTemplates.Read(Path.Combine(MdTemplates.FolderOf(root), "big.md")), "over 1 MB: not read");
    }

    /// <summary>E8 A: today's note is Daily\yyyy-MM-dd.md, from the daily template (else just the date); opening again makes nothing.</summary>
    private static void MdDaily()
    {
        string root = NewDir("md-daily");
        var now = new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.FromHours(8));
        var (p1, made1, _) = MdTemplates.OpenOrCreateDaily(root, now, CultureInfo.InvariantCulture);
        True(made1 && p1 == Path.Combine(root, "Daily", "2026-12-28.md"), "made: " + p1);
        Eq("# 2026-12-28\n\n", File.ReadAllText(p1!), "no template: the date as heading");
        File.WriteAllText(p1!, "我寫的", Utf8NoBomMd);
        var (p2, made2, _) = MdTemplates.OpenOrCreateDaily(root, now, CultureInfo.InvariantCulture);
        True(!made2 && p2 == p1 && File.ReadAllText(p1!) == "我寫的", "opening again keeps it");
        Directory.CreateDirectory(MdTemplates.FolderOf(root));
        File.WriteAllText(Path.Combine(MdTemplates.FolderOf(root), MdTemplates.DailyTemplate + ".md"), "# {{date}} {{weekday}}\n- [ ] ", Utf8NoBomMd);
        var (p3, made3, _) = MdTemplates.OpenOrCreateDaily(root, now.AddDays(1), CultureInfo.InvariantCulture);
        True(made3, "next day made");
        Eq("# 2026-12-29 Tuesday\n- [ ] ", File.ReadAllText(p3!), "from the template");
    }

    /// <summary>E6 A: pictures go into &lt;root&gt;\Attachments\ (Pasted image yyyyMMddHHmmss.png, -2 when taken); only
    /// png/jpg/gif/webp/bmp up to 20 MB; a drop copies; Resolve never leaves the folder or loads from the web.</summary>
    private static void MdAttachmentsTest()
    {
        string root = NewDir("md-att");
        var now = new DateTimeOffset(2026, 12, 28, 9, 5, 7, TimeSpan.Zero);
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];
        var s1 = MdAttachments.SaveBytes(root, png, ".png", now);
        True(s1.Ok && Path.GetFileName(s1.Path) == "Pasted image " + now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + ".png", "name: " + s1.Path);
        Eq("![[" + Path.GetFileName(s1.Path) + "]]", s1.Embed, "embed");
        var s2 = MdAttachments.SaveBytes(root, png, ".png", now);
        True(s2.Ok && Path.GetFileNameWithoutExtension(s2.Path)!.EndsWith("-2", StringComparison.Ordinal), "a taken name gets -2: " + s2.Path);
        True(File.ReadAllBytes(s1.Path!).SequenceEqual(png), "bytes as given");
        Eq("core.md.image_kind", MdAttachments.SaveBytes(root, png, ".exe", now).Problem?.Key, "only pictures");
        string src = Path.Combine(NewDir("md-att-src"), "照片.jpg");
        File.WriteAllBytes(src, [1, 2, 3]);
        var c = MdAttachments.CopyFile(root, src);
        True(c.Ok && File.Exists(src) && File.Exists(c.Path!), "a drop copies (the original stays)");
        string big = Path.Combine(NewDir("md-att-big"), "big.png");
        using (var f = File.Create(big)) f.SetLength(MdAttachments.MaxBytes + 1);
        Eq("core.md.image_size", MdAttachments.CopyFile(root, big).Problem?.Key, "over 20 MB refused");
        string note = WriteMd(root, "sub/n.md", "x");
        Eq(Path.GetFullPath(s1.Path!), MdAttachments.Resolve(root, note, Path.GetFileName(s1.Path!)), "found in Attachments");
        Eq(null, MdAttachments.Resolve(root, note, "https://example.invalid/a.png"), "web address: never");
        Eq(null, MdAttachments.Resolve(root, note, "../../../Windows/win.ini"), "outside the folder: never");
    }

    /// <summary>E11 A: renaming an .md: the file gets the new name, links in .md and .tnote notes follow, one restore
    /// point; restoring puts the links back and UndoName the name.</summary>
    private static void MdRenameSelf()
    {
        string root = NewDir("md-rename-self");
        string self = WriteMd(root, "舊.md", "# 舊\n內容\n");
        string other = WriteMd(root, "連.md", "看 [[舊]] 和 [[舊|別名]]\n");
        string tnote = Save(root, Note("手寫", "連到 [[舊]]"), "手寫");
        var entries = NotesIndexer.Refresh([root], null).Entries;
        var me = entries.Single(e => e.Title == "舊");
        var plan = RenamePlanner.Plan(entries, me.DocumentId, "新");
        True(plan.CanApply && plan.Notes.Count == 2, "plan: " + string.Join(",", plan.Problems) + " notes " + plan.Notes.Count);
        var store = new RestorePointStore(NewDir("md-rename-self-restore"));
        var r = MdRenameApplier.Apply(store, plan, entries, me, "# 舊\n改過的內容\n");
        True(r.Result.Completed, "done: " + string.Join(",", r.Result.Items.Select(i => i.Status + i.Error)));
        string moved = Path.Combine(root, "新.md");
        True(!File.Exists(self) && File.Exists(moved) && r.NewPath == moved, "renamed");
        Eq("# 舊\n改過的內容\n", File.ReadAllText(moved), "own text saved too");
        Eq("看 [[新]] 和 [[新|別名]]\n", File.ReadAllText(other), ".md links follow");
        True(NotesIndexer.Refresh([root], null).Entries.Single(e => e.Path == tnote).Links.Any(l => l.Target == "新"), ".tnote links follow");
        Eq(1, store.List().Count, "one restore point");
        var results = store.Restore(RestorePointStore.Open(store.List().Single()));
        True(MdRenameApplier.UndoName(r), "name back");
        True(File.Exists(self) && !File.Exists(moved), "the old name is back");
        Eq("# 舊\n內容\n", File.ReadAllText(self), "the old text is back: " + string.Join(",", results.Select(x => x.Status)));
        Eq("看 [[舊]] 和 [[舊|別名]]\n", File.ReadAllText(other), "links put back");
    }

    /// <summary>E11 A: 轉成連結: the first unlinked mention in each ticked note becomes [[title]] (one restore point);
    /// code and existing links are not touched.</summary>
    private static void MdMentionsLink()
    {
        string root = NewDir("md-mentions");
        WriteMd(root, "主題.md", "# 主題\n");
        string a = WriteMd(root, "甲.md", "`主題` 在程式碼，這裡主題要改，後面主題不改\n");
        string t = Save(root, Note("乙", "提到主題一次"), "乙");
        var entries = NotesIndexer.Refresh([root], null).Entries;
        var target = entries.Single(e => e.Title == "主題");
        var found = UnlinkedMentions.Find(LinkGraph.Build(entries), entries, target);
        True(found.Select(m => m.Source.Title).OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(["乙", "甲"]), "two notes mention it: " + string.Join(",", found.Select(m => m.Source.Title)));
        var store = new RestorePointStore(NewDir("md-mentions-restore"));
        var r = MentionLinks.Apply(store, "主題", found);
        True(r.Completed && r.Written == 2, "both: " + string.Join(",", r.Items.Select(i => i.Status + i.Error)));
        Eq("`主題` 在程式碼，這裡[[主題]]要改，後面主題不改\n", File.ReadAllText(a), "only the first plain mention");
        True(NotesIndexer.Refresh([root], null).Entries.Single(e => e.Path == t).Links.Any(l => l.Target == "主題"), ".tnote linked too");
        Eq(1, store.List().Count, "one restore point");
    }

    /// <summary>E12 A: 刪除 moves the note into &lt;root&gt;\_to_delete\yyyyMMdd-HHmmss\ (keeping its folders); nothing is erased.</summary>
    private static void MdDeleteMove()
    {
        string root = NewDir("md-delete");
        string a = WriteMd(root, "子/甲.md", "要搬走的\n");
        var now = new DateTime(2026, 12, 28, 9, 5, 7);
        var (path, problem) = MdNoteFiles.MoveToDeleted(MdEntry(root, "甲"), root, now);
        True(problem is null && path is not null, "moved: " + problem?.Key);
        Eq(Path.Combine(root, "_to_delete", "20261228-090507", "子", "甲.md"), path, "under _to_delete with its folder");
        True(!File.Exists(a) && File.ReadAllText(path!) == "要搬走的\n", "moved, not erased");
        string b = WriteMd(root, "子/甲.md", "第二次\n");
        var (path2, _) = MdNoteFiles.MoveToDeleted(MdEntry(root, "甲"), root, now);
        True(path2 is not null && path2 != path && File.Exists(path) && File.Exists(path2!), "the same second again: a new folder, nothing written over");
        True(!File.Exists(b), "second moved too");
        True(!NotesIndexer.Refresh([root], null).Entries.Any(e => e.Title == "甲" && e.IsMarkdownNote), "_to_delete is not listed as notes");
    }

    /// <summary>E4 A: the reading view's blocks: headings, lists with tasks, quotes and callouts, code, tables, embeds, inline marks.</summary>
    private static void MdBlocksTest()
    {
        string text = "---\ntags: [x]\n---\n# 標題\n段落 **粗** *斜* ~~刪~~ ==亮== `碼` [[連結|顯示]] #標籤\n- [ ] 待辦\n1. 第一\n> [!warning] 小心\n> 內容\n> 引用\n\n```cs\nvar a = 1;\n```\n| a | b |\n| --- | --- |\n| 1 | 2 |\n---\n![[圖.png|300]]\n![[別篇]]\n";
        var blocks = MdBlocks.Parse(text);
        True(blocks.Select(b => b.Kind).SequenceEqual([MdBlockKind.Heading, MdBlockKind.Paragraph, MdBlockKind.ListItem, MdBlockKind.ListItem, MdBlockKind.Callout,
            MdBlockKind.Code, MdBlockKind.Table, MdBlockKind.Rule, MdBlockKind.Embed, MdBlockKind.Embed]), "kinds: " + string.Join(",", blocks.Select(b => b.Kind)));
        Eq(3, blocks[0].Line, "lines count from the top of the file (frontmatter included)");
        Eq(false, blocks[2].Task, "a task");
        Eq(5, blocks[2].Line, "task line");
        Eq("warning", blocks[4].CalloutKind, "callout kind");
        Eq("cs", blocks[5].Language, "code language");
        True(blocks[6].Rows.Count == 2 && blocks[6].Rows[0].SequenceEqual(["a", "b"]) && blocks[6].Rows[1].SequenceEqual(["1", "2"]), "table: head and one row");
        var spans = MdBlocks.Inline(blocks[1].Text);
        True(new[] { MdSpanKind.Bold, MdSpanKind.Italic, MdSpanKind.Strike, MdSpanKind.Highlight, MdSpanKind.Code, MdSpanKind.WikiLink, MdSpanKind.Tag }.All(k => spans.Any(s => s.Kind == k)),
            "inline kinds: " + string.Join(",", spans.Select(s => s.Kind)));
        var link = spans.Single(s => s.Kind == MdSpanKind.WikiLink);
        True(link.Text == "顯示" && link.Target == "連結", "link shows its alias");
        var picture = MdBlocks.Inline("![[" + blocks[8].Text + "]]").Single();
        True(picture.Kind == MdSpanKind.Image && MdBlocks.Width(picture) == 300, "picture with width");
        True(MdBlocks.Parse(new string('字', 5000), 100).Count == 1, "a limit stops reading");
    }
}
