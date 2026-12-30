// LN3 tests: 待辦、表格、狀態看板 (spec _handoff/LN3_TASKS_LEAFBASE_SPEC_zh_TW.md, T1-T11 all A). Every file is made
// here, in the test's own temp folder.
using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Knowledge;
using DuplexScanPDF.Notes.Markdown;

namespace DuplexScanPDF.Notes.Tests;

internal static partial class Program
{
    private static void RunKnowledge()
    {
        Run("md-tasks-parse", MdTasksParse);
        Run("md-tasks-filter", MdTasksFilter);
        Run("md-task-stale", MdTaskStale);
        Run("md-task-append", MdTaskAppend);
        Run("md-status-set", MdStatusSet);
        Run("leafbase-rows", LeafbaseRowsTest);
    }

    private static List<MdFacts> FactsOf(string root) => new MdFactsCache().Update(NotesIndexer.Refresh([root], null).Entries).ToList();

    /// <summary>T2 A: the ways to write a task, due dates, priorities and tags; not in the frontmatter, code or _to_delete.</summary>
    private static void MdTasksParse()
    {
        string root = NewDir("md-tasks");
        WriteMd(root, "甲.md", string.Join("\n",
            "---", "tags: [專案]", "todo: \"- [ ] 不是\"", "---",
            "- [ ] 一般",
            "* [x] 做完了 ✅",
            "+ [ ] 星號 ⏫ 📅 2026-12-31",
            "1. [ ] 數字 @due(2027-01-02) #p2",
            "  - [ ] 縮排 🔽 #家",
            "- [ ] 壞日期 📅 2026-13-40",
            "- [ ]    ",
            "```", "- [ ] 程式碼裡", "```",
            "- 不是待辦 [ ]", ""));
        WriteMd(Path.Combine(root, "子"), "乙.md", "- [ ] 子資料夾 #p1\n");
        WriteMd(Path.Combine(root, "_to_delete"), "丙.md", "- [ ] 丟掉的\n");
        var facts = FactsOf(root);
        var tasks = facts.SelectMany(f => f.Tasks).ToList();
        Eq(7, tasks.Count, "tasks found: " + string.Join(" | ", tasks.Select(t => t.CleanText)));
        var a = facts.Single(f => f.Entry.Title == "甲");
        Eq("/", a.Folder, "root folder");
        Eq(4, a.Tasks[0].Line, "document line from 0");
        Eq("- [ ] 一般", a.Tasks[0].RawLine, "the line as written");
        True(a.Tasks[1].Done && !a.Tasks[0].Done, "done");
        var star = a.Tasks.Single(t => t.CleanText == "星號");
        Eq(TaskPriority.High, star.Priority, "⏫ high");
        Eq(new DateOnly(2026, 12, 31), star.Due, "📅 due");
        var num = a.Tasks.Single(t => t.CleanText.StartsWith("數字", StringComparison.Ordinal));
        Eq(TaskPriority.Medium, num.Priority, "#p2 medium");
        Eq(new DateOnly(2027, 1, 2), num.Due, "@due()");
        var nested = a.Tasks.Single(t => t.CleanText.StartsWith("縮排", StringComparison.Ordinal));
        Eq(TaskPriority.Low, nested.Priority, "🔽 low");
        True(nested.Tags.Contains("家") && nested.Tags.Contains("專案"), "line tag and note tag: " + string.Join(",", nested.Tags));
        Eq<DateOnly?>(null, a.Tasks.Single(t => t.CleanText.StartsWith("壞日期", StringComparison.Ordinal)).Due, "an impossible date is no date");
        var b = facts.Single(f => f.Entry.Title == "乙");
        Eq("子", b.Folder, "sub folder");
        Eq(TaskPriority.High, b.Tasks.Single().Priority, "#p1 high");
        Eq(7, a.TasksTotal, "the note's count has the empty task too (as the card); the list does not");
        Eq("- [ ] 買牛奶 ⏫ 📅 2026-12-31", MdTasks.NewLine("買牛奶\n", TaskPriority.High, new DateOnly(2026, 12, 31)), "quick add line");
        Eq("- [ ] 寫信", MdTasks.NewLine("  寫信 ", TaskPriority.None, null), "plain quick add line");
        // the cache reads only changed notes
        var cache = new MdFactsCache();
        var entries = NotesIndexer.Refresh([root], null).Entries;
        cache.Update(entries);
        Eq(2, cache.LastRead, "first update reads every note");
        cache.Update(entries);
        Eq(0, cache.LastRead, "same notes: nothing read");
        WriteMd(root, "甲.md", "- [ ] 改了\n");
        cache.Update(NotesIndexer.Refresh([root], entries).Entries);
        Eq(1, cache.LastRead, "one note changed: one read");
    }

    /// <summary>T3 A: five filters, folder and search; order: not done, priority, due date, name.</summary>
    private static void MdTasksFilter()
    {
        string root = NewDir("md-tasks-filter");
        WriteMd(root, "a.md", "- [ ] 逾期 📅 2026-12-01\n- [ ] 今天 📅 2026-12-29\n- [ ] 高 ⏫\n- [x] 完成\n- [ ] 明天 📅 2026-12-30\n- [ ] 沒日期\n");
        WriteMd(Path.Combine(root, "工作"), "b.md", "- [ ] 工作 #會議\n");
        var today = new DateOnly(2026, 12, 29);
        var tasks = FactsOf(root).SelectMany(f => f.Tasks).ToList();
        var c = TaskFilters.Count(tasks, today);
        Eq(new TaskCounts(6, 1, 1, 1, 1), c, "counts");
        string Names(IEnumerable<MdTaskItem> list) => string.Join(",", list.Select(t => t.CleanText));
        Eq("高,逾期,今天,明天,沒日期,工作 #會議", Names(TaskFilters.Apply(tasks, TaskFilter.Open, null, null, today)), "order");
        Eq("今天", Names(TaskFilters.Apply(tasks, TaskFilter.Today, null, null, today)), "today");
        Eq("逾期", Names(TaskFilters.Apply(tasks, TaskFilter.Overdue, null, null, today)), "overdue");
        Eq("高", Names(TaskFilters.Apply(tasks, TaskFilter.High, null, null, today)), "high");
        Eq("完成", Names(TaskFilters.Apply(tasks, TaskFilter.Done, null, null, today)), "done");
        Eq("工作 #會議", Names(TaskFilters.Apply(tasks, TaskFilter.Open, "工作", null, today)), "folder");
        Eq("工作 #會議", Names(TaskFilters.Apply(tasks, TaskFilter.Open, null, "#會議", today)), "search a tag");
        Eq("工作 #會議", Names(TaskFilters.Apply(tasks, TaskFilter.Open, null, "b", today)), "search the note's name");
        Eq("/,工作", string.Join(",", TaskFilters.Folders(tasks)), "folders");
    }

    /// <summary>A task tick checks the line is still the task the list showed; changed elsewhere: skipped.</summary>
    private static void MdTaskStale()
    {
        string root = NewDir("md-task-stale");
        string a = WriteMd(root, "甲.md", "- [ ] 一\n- [ ] 二\n");
        var store = new RestorePointStore(NewDir("md-task-stale-restore"));
        var facts = FactsOf(root).Single();
        var two = facts.Tasks[1];
        var ok = MdNoteWriter.Apply(store, "t", [MdEdits.ToggleTaskJob(facts.Entry, two.Line, two.RawLine)]);
        True(ok.Completed && ok.Written == 1, "ticked: " + string.Join(",", ok.Items.Select(i => i.Status + i.Error)));
        Eq("- [ ] 一\n- [x] 二\n", File.ReadAllText(a), "only that box");
        // the list still shows the old line: the tick is refused, the file stays
        var entry = MdEntry(root, "甲");
        var stale = MdNoteWriter.Apply(store, "t", [MdEdits.ToggleTaskJob(entry, 1, "- [ ] 另一行")]);
        True(stale.Items.Single().Status == "FAILED" && stale.Items.Single().Error!.Contains(MdEdits.TaskMoved, StringComparison.Ordinal), "moved line refused: " + stale.Items.Single().Error);
        Eq("- [ ] 一\n- [x] 二\n", File.ReadAllText(a), "not written");
        // changed by another program since the scan: skipped
        File.WriteAllText(a, "- [ ] 別人改的\n", Utf8NoBomMd);
        var skip = MdNoteWriter.Apply(store, "t", [MdEdits.ToggleTaskJob(entry, 0, "- [ ] 一")]);
        Eq("SKIPPED_CONFLICT", skip.Items.Single().Status, "changed elsewhere");
        Eq("- [ ] 別人改的\n", File.ReadAllText(a), "the other text stays");
    }

    /// <summary>T5 A: 快速新增 adds one line at the end (the file's line break, BOM kept); today's note made first.</summary>
    private static void MdTaskAppend()
    {
        Eq("a\nb\n", MdEdits.AppendLine("a\n", "b"), "after the last break");
        Eq("a\nb\n", MdEdits.AppendLine("a", "b"), "a break added first");
        Eq("a\r\nb\r\n", MdEdits.AppendLine("a\r\n", "b"), "CRLF file");
        Eq("b\n", MdEdits.AppendLine("", "b"), "empty file");
        Throws<ArgumentException>(() => MdEdits.AppendLine("a", "b\nc"), "one line only");
        True(!MdEdits.OnlyLineAppended("a\n", "x\nb\n", "b"), "other text changed: refused");
        string root = NewDir("md-task-append");
        var now = new DateTimeOffset(2026, 12, 29, 9, 0, 0, TimeSpan.FromHours(8));
        var (path, created, problem) = MdTemplates.OpenOrCreateDaily(root, now, System.Globalization.CultureInfo.InvariantCulture);
        True(path is not null && created && problem is null, "today's note made");
        var store = new RestorePointStore(NewDir("md-task-append-restore"));
        string line = MdTasks.NewLine("買牛奶", TaskPriority.High, new DateOnly(2026, 12, 31));
        var entry = NotesIndexer.Refresh([root], null).Entries.Single(e => e.IsMarkdownNote);
        byte[] before = File.ReadAllBytes(path!);
        var r = MdNoteWriter.Apply(store, "add", [MdEdits.AppendLineJob(entry, line)]);
        True(r.Completed && r.Written == 1, "appended: " + string.Join(",", r.Items.Select(i => i.Status + i.Error)));
        byte[] after = File.ReadAllBytes(path!);
        True(after.AsSpan(0, before.Length).SequenceEqual(before), "the old bytes stay");
        True(File.ReadAllText(path!).EndsWith(line + "\n", StringComparison.Ordinal), "the line is last");
        var task = FactsOf(root).Single().Tasks.Single();
        Eq("買牛奶", task.CleanText, "read back as a task");
        // a CRLF file with a BOM
        string b = WriteMd(root, "乙.md", "# 乙\r\n", bom: true);
        var bEntry = NotesIndexer.Refresh([root], null).Entries.Single(e => e.Path == b);
        MdNoteWriter.Apply(store, "add", [MdEdits.AppendLineJob(bEntry, "- [ ] x")]);
        byte[] bb = File.ReadAllBytes(b);
        True(bb[0] == 0xEF && bb[1] == 0xBB && bb[2] == 0xBF, "BOM kept");
        Eq("# 乙\r\n- [ ] x\r\n", System.Text.Encoding.UTF8.GetString(bb, 3, bb.Length - 3), "CRLF kept");
    }

    /// <summary>T7, T9 A: status set on its line only; added when missing; removed for 未分類; a nested status is refused.</summary>
    private static void MdStatusSet()
    {
        string root = NewDir("md-status");
        string a = WriteMd(root, "甲.md", "---\ntitle: 甲\nstatus: idea   # 註解\ntags: [x]\n---\n本文 status: no\n");
        string b = WriteMd(root, "乙.md", "---\ntitle: 乙\n---\n本文\n");
        string c = WriteMd(root, "丙.md", "本文\n");
        string d = WriteMd(root, "丁.md", "---\nstatus:\n  a: b\n---\n本文\n");
        var store = new RestorePointStore(NewDir("md-status-restore"));
        NoteIndexEntry E(string p) => NotesIndexer.Refresh([root], null).Entries.Single(e => e.Path == p);
        var r1 = MdNoteWriter.Apply(store, "s", [MdEdits.SetStatusJob(E(a), "done")]);
        True(r1.Written == 1, "a written");
        string at = File.ReadAllText(a);
        True(at.StartsWith("---\ntitle: 甲\nstatus: ", StringComparison.Ordinal) && at.EndsWith("\ntags: [x]\n---\n本文 status: no\n", StringComparison.Ordinal), "only the status line: " + at);
        Eq("done", MdParser.Parse(at).Frontmatter.Get("status"), "status now done");
        MdNoteWriter.Apply(store, "s", [MdEdits.SetStatusJob(E(b), "in-progress")]);
        Eq("---\ntitle: 乙\nstatus: in-progress\n---\n本文\n", File.ReadAllText(b), "added before the closing ---");
        MdNoteWriter.Apply(store, "s", [MdEdits.SetStatusJob(E(c), "active")]);
        Eq("---\nstatus: active\n---\n本文\n", File.ReadAllText(c), "a frontmatter added");
        MdNoteWriter.Apply(store, "s", [MdEdits.SetStatusJob(E(b), "")]);
        Eq("---\ntitle: 乙\n---\n本文\n", File.ReadAllText(b), "未分類 removes the key");
        var none = MdNoteWriter.Apply(store, "s", [MdEdits.SetStatusJob(E(b), "")]);
        True(none.Completed && none.Written == 0, "nothing to remove: nothing written");
        var nested = MdNoteWriter.Apply(store, "s", [MdEdits.SetStatusJob(E(d), "done")]);
        Eq("FAILED", nested.Items.Single().Status, "nested status refused");
        Eq("---\nstatus:\n  a: b\n---\n本文\n", File.ReadAllText(d), "nested file unchanged");
        True(!FactsOf(root).Single(f => f.Entry.Path == d).StatusEditable, "a nested status cannot be edited on screen");
        var made = MdNoteFiles.Create(root, "新任務", Leafbase.NewNoteText("新任務", "active", "#專案", new DateOnly(2026, 12, 29)));
        True(made.Ok, "new note in a column: " + made.Message);
        var doc = MdParser.Load(made.Path!);
        Eq("active", doc.Frontmatter.Get("status"), "new note status");
        Eq("2026-12-29", doc.Frontmatter.Get("created"), "new note created");
        True(doc.Tags.Contains("專案"), "new note tag");
        var noStatus = MdParser.Parse(Leafbase.NewNoteText("x", "", null, new DateOnly(2026, 12, 29)));
        True(noStatus.Frontmatter.Field("status") is null && noStatus.Frontmatter.Field("tags") is null, "未分類 and no tag filter: no keys");
    }

    /// <summary>T6, T8 A: row values, frontmatter keys, filters, sort, board columns (extra statuses before 未分類).</summary>
    private static void LeafbaseRowsTest()
    {
        string root = NewDir("leafbase");
        WriteMd(root, "甲.md", "---\nstatus: active\npriority: 2\ntags: [工作]\n---\n[[乙]] 一二三\n- [x] a\n- [ ] b\n");
        WriteMd(root, "乙.md", "---\nstatus: Done\nowner: 我\n---\n乙\n");
        WriteMd(Path.Combine(root, "子"), "丙.md", "---\nstatus: waiting\n---\n[[乙]]\n");
        WriteMd(root, "丁.md", "沒有屬性\n");
        var entries = NotesIndexer.Refresh([root], null).Entries;
        var facts = new MdFactsCache().Update(entries);
        var rows = Leafbase.Rows(facts, entries);
        var a = rows.Single(r => r.Title == "甲");
        Eq("active", a.Status, "status");
        Eq("2", a.Field("priority"), "a field");
        Eq("工作", a.Field("tags"), "a list field");
        Eq(1, a.Facts.TasksDone, "tasks done");
        Eq(2, a.Facts.TasksTotal, "tasks");
        True(a.Facts.Words >= 3, "words");
        Eq(2, rows.Single(r => r.Title == "乙").Backlinks, "backlinks from two notes");
        Eq("status", Leafbase.FieldKeys(facts)[0], "most used key first");
        True(Leafbase.FieldKeys(facts).Contains("owner"), "every key");
        Eq("丙", Leafbase.Filter(rows, "子", null, null).Single().Title, "folder filter");
        Eq("甲", Leafbase.Filter(rows, null, "#工作", null).Single().Title, "tag filter");
        Eq("丙", Leafbase.Filter(rows, null, null, "wait").Single().Title, "search the status");
        Eq("丁,甲,乙,丙", string.Join(",", Leafbase.Sort(rows, LeafbaseSort.Status, true).Select(r => r.Title)), "sort by status");
        Eq("乙", Leafbase.Sort(rows, LeafbaseSort.Backlinks, false)[0].Title, "sort by backlinks");
        var cols = Leafbase.Columns(rows);
        Eq("idea,active,in-progress,done,waiting,", string.Join(",", cols.Select(c => c.Status)), "columns");
        Eq("乙", cols.Single(c => c.Status == "done").Rows.Single().Title, "another case joins its column");
        Eq("丁", cols.Last().Rows.Single().Title, "未分類");
    }
}
