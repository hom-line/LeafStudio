using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DuplexScanPDF.Notes.Knowledge;
using DuplexScanPDF.Notes.Markdown;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Notes.UI.Views;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>LN3 (spec _handoff/LN3_TASKS_LEAFBASE_SPEC_zh_TW.md, T1-T11 all A, the user 2026-12-29): 待辦, 表格 and
/// 狀態看板 over the Markdown notes. Only the tests' own temp folders are written.</summary>
internal static partial class Program
{
    private static T Ln3Shown<T>(Ln1World w, string name) where T : Control
    {
        Pump(() => w.Main.GetVisualDescendants().OfType<T>().Any(c => c.Name == name && c.IsEffectivelyVisible), 10);
        return w.Main.GetVisualDescendants().OfType<T>().First(c => c.Name == name && c.IsEffectivelyVisible);
    }

    private static void Ln3Pill(Ln1World w, string name)
    {
        var pill = w.Main.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == name);
        pill.IsChecked = true;
        Pump(() => true);
    }

    private static TasksViewModel Ln3OpenTasks(Ln1World w)
    {
        Ln3Pill(w, KnowledgeNames.ViewTasks);
        Pump(() => w.Notes is { IsTasksOpen: true, Tasks.Reloads: > 0 }, 20);
        Ln3Shown<TasksView>(w, KnowledgeNames.Tasks);
        return w.Notes.Tasks!;
    }

    private static LeafbaseViewModel Ln3OpenTable(Ln1World w)
    {
        Ln3Pill(w, KnowledgeNames.ViewTable);
        Pump(() => w.Notes is { IsLeafbaseOpen: true, Leafbase.Reloads: > 0 }, 20);
        Ln3Shown<LeafbaseView>(w, KnowledgeNames.Leafbase);
        return w.Notes.Leafbase!;
    }

    /// <summary>Waits for a write and its rescan: the view reloaded at least once more.</summary>
    private static void Ln3AfterWrite(Func<int> reloads, int before, Func<Task?> work, string what) =>
        Pump(() => reloads() > before && work() is { IsCompleted: true }, 20);

    private static string Ln3Today => DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>T1159 (T1, T3, T4, T11 A): the 待辦 pill; counts and five filters; folder and search; a tick writes only
    /// its line (a restore point); the note's name opens the editor on that line, back returns to 待辦; the page is
    /// remembered in Leaf's own data, not in the notes folder.</summary>
    private static void T1159TasksView()
    {
        string late = DateTime.Now.AddDays(-3).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var w = OpenLn1("t1159", root =>
        {
            Ln1Md(root, "甲.md", $"# 甲\n- [ ] 寫報告 ⏫\n- [ ] 交作業 📅 {late}\n- [x] 買牛奶\n```\n- [ ] 程式碼\n```\n- [ ] 今天的 📅 {Ln3Today}\n");
            Directory.CreateDirectory(Path.Combine(root, "工作"));
            Ln1Md(Path.Combine(root, "工作"), "乙.md", "- [ ] 開會 #會議\n");
        }, 2);
        try
        {
            var t = Ln3OpenTasks(w);
            True(!w.Notes.IsGridOpen && w.Main.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == KnowledgeNames.ViewTasks).IsChecked == true, "the 待辦 pill is on");
            Eq(new TaskCounts(4, 1, 1, 1, 1), t.Counts, "counts");
            Eq("寫報告,交作業,今天的,開會", string.Join(",", t.Rows.Select(r => r.Text.Split(' ')[0])), "open tasks in order");
            var list = Ln3Shown<ListBox>(w, KnowledgeNames.TasksList);
            Pump(() => list.GetVisualDescendants().OfType<CheckBox>().Count(c => c.Name == KnowledgeNames.TaskCheck) == 4, 10);
            Ln3Shown<RadioButton>(w, KnowledgeNames.TasksFilter(TaskFilter.Overdue)).IsChecked = true;
            Ln3Shown<RadioButton>(w, KnowledgeNames.TasksFilter(TaskFilter.Overdue)).Command!.Execute(TaskFilter.Overdue);
            Pump(() => t.Rows.Count == 1);
            Eq("交作業", t.Rows.Single().Text, "overdue");
            True(t.Rows.Single().IsOverdue, "marked overdue");
            t.SetFilterCommand.Execute(TaskFilter.Done);
            Eq("買牛奶", t.Rows.Single().Text, "done");
            t.SetFilterCommand.Execute(TaskFilter.Open);
            t.Folder = "工作";
            Eq("開會 #會議", t.Rows.Single().Text, "folder");
            t.Folder = null;
            Ln3Shown<TextBox>(w, KnowledgeNames.TasksSearch).Text = "#會議";
            Pump(() => t.Rows.Count == 1);
            Eq("開會 #會議", t.Rows.Single().Text, "search a tag");
            t.Search = "";
            // a tick from the list: only that line, with a restore point
            Pump(() => list.GetVisualDescendants().OfType<CheckBox>().Count(c => c.Name == KnowledgeNames.TaskCheck) == 4, 10);
            var box = list.GetVisualDescendants().OfType<CheckBox>().First(c => c.Name == KnowledgeNames.TaskCheck && c.DataContext is TaskRowViewModel { Text: "寫報告 ⏫" or "寫報告" });
            int before = t.Reloads;
            box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Ln3AfterWrite(() => t.Reloads, before, () => t.LastWork, "tick");
            string a = File.ReadAllText(Path.Combine(w.Root, "甲.md"));
            Eq($"# 甲\n- [x] 寫報告 ⏫\n- [ ] 交作業 📅 {late}\n- [x] 買牛奶\n```\n- [ ] 程式碼\n```\n- [ ] 今天的 📅 {Ln3Today}\n", a, "only that box");
            True(w.Notes.LastSave is { Completed: true, Written: 1, Point: not null }, "with a restore point");
            Pump(() => t.Counts.Done == 2, 10);
            // the note's name: the editor with the cursor on the task's line; back: 待辦 again
            var row = t.Rows.First(r => r.Text == "今天的");
            t.OpenCommand.Execute(row);
            Pump(() => w.Notes.Detail is { IsEditing: true, IsEditLoading: false, IsMdSource: true } d && d.Entry.Title == "甲", 20);
            var editor = Ln2Editor(w);
            Pump(() => editor.Editor.TextArea.Caret.Line == 8, 10);
            Eq(8, editor.Editor.TextArea.Caret.Line, "the cursor on the task's line");
            True(!w.Notes.IsTasksOpen, "the note is on top");
            w.Notes.Detail!.CancelEditCommand.Execute(null);
            Pump(() => w.Notes.Detail is { IsEditing: false });
            w.Notes.CloseDetail();
            Pump(() => w.Notes.IsTasksOpen, 10);
            Ln3Shown<TasksView>(w, KnowledgeNames.Tasks);
            // T11 A: remembered in Leaf's own data folder; nothing written into the notes folder
            True(File.ReadAllText(w.Notes.KnowledgeSettingsPathForTests).Contains("\"Page\":\"tasks\"", StringComparison.Ordinal), "page remembered");
            True(!Directory.EnumerateFiles(w.Root, "*.json", SearchOption.AllDirectories).Any() && !Directory.Exists(Path.Combine(w.Root, ".leafnote")), "nothing in the notes folder");
            Ln3Pill(w, NotesNames.ViewAll);
            Pump(() => w.Notes.IsGridOpen && w.Notes.Tasks is null, 10);
            True(File.ReadAllText(w.Notes.KnowledgeSettingsPathForTests).Contains("\"Page\":\"\"", StringComparison.Ordinal), "全部 remembered");
        }
        finally { w.Window.Close(); }
    }

    /// <summary>T1160 (T5 A): 快速新增 makes today's note and adds the line at its end; a second one adds below; an empty
    /// text is refused.</summary>
    private static void T1160TasksQuickAdd()
    {
        var w = OpenLn1("t1160", root => Ln1Md(root, "甲.md", "# 甲\n"), 1);
        try
        {
            var t = Ln3OpenTasks(w);
            t.AddCommand.Execute(null);
            Eq(NotesTextFor(t, "tasks.add.empty"), t.StatusText, "an empty text is refused");
            var box = Ln3Shown<TextBox>(w, KnowledgeNames.TasksAddBox);
            box.Text = "買牛奶";
            t.NewPriority = 1;
            t.NewDue = new DateTime(2030, 1, 2);
            int before = t.Reloads;
            box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter, Source = box });
            Ln3AfterWrite(() => t.Reloads, before, () => t.LastWork, "add");
            string daily = Path.Combine(w.Root, MdTemplates.DailyFolder, Ln3Today + ".md");
            Pump(() => File.Exists(daily) && t.All.Any(x => x.CleanText == "買牛奶"), 15);
            True(File.ReadAllText(daily).EndsWith("\n- [ ] 買牛奶 ⏫ 📅 2030-01-02\n", StringComparison.Ordinal), "the line at the end: " + File.ReadAllText(daily));
            Eq("", t.NewText, "the box is cleared");
            True(t.StatusText.Contains(Ln3Today, StringComparison.Ordinal), "says where it went: " + t.StatusText);
            string first = File.ReadAllText(daily);
            t.NewText = "寫信";
            before = t.Reloads;
            t.AddCommand.Execute(null);
            Ln3AfterWrite(() => t.Reloads, before, () => t.LastWork, "add 2");
            Eq(first + "- [ ] 寫信\n", File.ReadAllText(daily), "the second line below, the rest unchanged");
            var item = t.All.Single(x => x.CleanText == "買牛奶");
            Eq(TaskPriority.High, item.Priority, "priority read back");
            Eq(new DateOnly(2030, 1, 2), item.Due, "due read back");
            Ln3Pill(w, NotesNames.ViewAll);
        }
        finally { w.Window.Close(); }
    }

    private static string NotesTextFor(NotesViewModelBase vm, string key) => vm.T[key];

    /// <summary>T1161 (T6, T7 A): the 表格: one row per .md (not .tnote), sort by a header, the status menu writes
    /// only the status line and 復原 puts it back; a frontmatter column can be added (shown only) and is remembered.</summary>
    private static void T1161LeafbaseTable()
    {
        var w = OpenLn1("t1161", root =>
        {
            Ln1Md(root, "甲.md", "---\nstatus: idea\npriority: 3\n---\n# 甲\n- [x] a\n- [ ] b\n");
            Ln1Md(root, "乙.md", "---\nstatus: done\n---\n看 [[甲]]\n");
            SaveNote(root, "手寫", "看 [[甲]]");
        }, 3);
        try
        {
            var lb = Ln3OpenTable(w);
            True(lb.IsTable, "the table first");
            Eq(2, lb.Rows.Count, "only the Markdown notes");
            var rows = Ln3Shown<ListBox>(w, KnowledgeNames.LeafbaseRows);
            Ln3Shown<Button>(w, KnowledgeNames.Sort("title")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => true);
            True(lb.Sort == LeafbaseSort.Title, "sorted by title");
            var a = lb.Rows.Single(r => r.Title == "甲");
            Eq("1/2", a.TasksText, "tasks");
            Eq("2", a.BacklinksText, "backlinks from a .md and a .tnote");
            Pump(() => rows.GetVisualDescendants().OfType<ComboBox>().Count(c => c.Name == KnowledgeNames.LeafbaseStatusMenu) == 2, 10);
            var menu = rows.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == KnowledgeNames.LeafbaseStatusMenu && c.DataContext == a);
            True(menu.SelectedItem is StatusChoice { Value: "idea" }, "the menu shows the status");
            int before = lb.Reloads;
            menu.SelectedItem = lb.StatusChoices.Single(s => s.Value == "in-progress");
            Ln3AfterWrite(() => lb.Reloads, before, () => lb.LastWork, "status");
            Eq("---\nstatus: in-progress\npriority: 3\n---\n# 甲\n- [x] a\n- [ ] b\n", File.ReadAllText(Path.Combine(w.Root, "甲.md")), "only the status line");
            True(lb.CanUndo && Ln3Shown<Button>(w, KnowledgeNames.LeafbaseUndo).IsEffectivelyVisible, "復原 offered");
            before = lb.Reloads;
            Ln3Shown<Button>(w, KnowledgeNames.LeafbaseUndo).Command!.Execute(null);
            Ln3AfterWrite(() => lb.Reloads, before, () => lb.LastWork, "undo");
            Eq("---\nstatus: idea\npriority: 3\n---\n# 甲\n- [x] a\n- [ ] b\n", File.ReadAllText(Path.Combine(w.Root, "甲.md")), "復原 put it back");
            True(!lb.CanUndo, "復原 once");
            True(lb.AvailableFields.Contains("priority") && !lb.AvailableFields.Contains("status"), "frontmatter keys to add: " + string.Join(",", lb.AvailableFields));
            lb.ToggleColumn("priority");
            Pump(() => w.Main.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text == "priority" && x.IsEffectivelyVisible), 10);
            Pump(() => rows.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text == "3"), 10);
            True(File.ReadAllText(w.Notes.KnowledgeSettingsPathForTests).Contains("priority", StringComparison.Ordinal), "the column is remembered");
            Ln3Pill(w, NotesNames.ViewAll);
        }
        finally { w.Window.Close(); }
    }

    /// <summary>T1162 (T8, T9 A): the 狀態看板: five columns and a found status before 未分類; one card dropped writes at
    /// once with 復原; Ctrl-chosen cards are listed first and written on 確定; Alt+→ moves the chosen card; a nested
    /// status cannot be moved.</summary>
    private static void T1162LeafbaseBoard()
    {
        var w = OpenLn1("t1162", root =>
        {
            Ln1Md(root, "甲.md", "---\nstatus: idea\n---\n甲\n");
            Ln1Md(root, "乙.md", "---\nstatus: idea\n---\n乙\n");
            Ln1Md(root, "丙.md", "---\nstatus: waiting\n---\n丙\n");
            Ln1Md(root, "丁.md", "丁\n");
            Ln1Md(root, "戊.md", "---\nstatus:\n  a: b\n---\n戊\n");
        }, 5);
        try
        {
            var lb = Ln3OpenTable(w);
            Ln3Shown<RadioButton>(w, KnowledgeNames.LeafbaseBoard).Command!.Execute(null);
            Pump(() => lb.IsBoard);
            var view = Ln3Shown<LeafbaseView>(w, KnowledgeNames.Leafbase);
            Ln3Shown<Border>(w, KnowledgeNames.Column("idea"));
            Eq("idea,active,in-progress,done,waiting,", string.Join(",", lb.Columns.Select(c => c.Status)), "columns");
            Eq(2, lb.Columns.Last().Cards.Count, "未分類 has the note without a status and the nested one");
            // one card: written at once, 復原
            var jia = lb.Columns[0].Cards.Single(c => c.Title == "甲");
            int before = lb.Reloads;
            view.Drop(jia, "active");
            Ln3AfterWrite(() => lb.Reloads, before, () => lb.LastWork, "drop");
            Eq("---\nstatus: active\n---\n甲\n", File.ReadAllText(Path.Combine(w.Root, "甲.md")), "dropped on 進行中");
            True(lb.CanUndo, "復原 offered");
            before = lb.Reloads;
            lb.UndoCommand.Execute(null);
            Ln3AfterWrite(() => lb.Reloads, before, () => lb.LastWork, "undo");
            Eq("---\nstatus: idea\n---\n甲\n", File.ReadAllText(Path.Combine(w.Root, "甲.md")), "復原");
            // several chosen: listed first
            var a2 = lb.Columns[0].Cards.Single(c => c.Title == "甲");
            var b2 = lb.Columns[0].Cards.Single(c => c.Title == "乙");
            lb.Select(a2, add: false);
            lb.Select(b2, add: true);
            Eq(2, lb.SelectedCards.Count, "two chosen");
            view.Drop(a2, "done");
            True(lb.IsAsking && Ln3Shown<Border>(w, KnowledgeNames.LeafbaseAsk).IsEffectivelyVisible, "asks first");
            True(lb.PendingText.Contains("甲", StringComparison.Ordinal) && lb.PendingText.Contains("乙", StringComparison.Ordinal), "lists them: " + lb.PendingText);
            Eq("---\nstatus: idea\n---\n甲\n", File.ReadAllText(Path.Combine(w.Root, "甲.md")), "nothing written before 確定");
            before = lb.Reloads;
            Ln3Shown<Button>(w, KnowledgeNames.LeafbaseAskOk).Command!.Execute(null);
            Ln3AfterWrite(() => lb.Reloads, before, () => lb.LastWork, "confirm");
            Eq("---\nstatus: done\n---\n甲\n", File.ReadAllText(Path.Combine(w.Root, "甲.md")), "甲 done");
            Eq("---\nstatus: done\n---\n乙\n", File.ReadAllText(Path.Combine(w.Root, "乙.md")), "乙 done");
            True(w.Notes.LastSave is { Written: 2, Point: not null }, "one restore point for both");
            // Alt+→ moves the chosen card to the next column
            var bing = lb.Columns.Single(c => c.Status == "waiting").Cards.Single();
            lb.Select(bing, add: false);
            before = lb.Reloads;
            view.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Right, KeyModifiers = KeyModifiers.Alt, Source = view });
            Ln3AfterWrite(() => lb.Reloads, before, () => lb.LastWork, "alt+right");
            Eq("丙\n", File.ReadAllText(Path.Combine(w.Root, "丙.md"))[^2..], "丙 body");
            True(!File.ReadAllText(Path.Combine(w.Root, "丙.md")).Contains("status:", StringComparison.Ordinal), "Alt+→ to 未分類 removes the status");
            // a nested status cannot be moved
            var wu = lb.Columns.Last().Cards.Single(c => c.Title == "戊");
            view.Drop(wu, "done");
            Pump(() => true);
            True(lb.StatusText.Contains("戊", StringComparison.Ordinal) && !lb.IsAsking, "refused: " + lb.StatusText);
            Eq("---\nstatus:\n  a: b\n---\n戊\n", File.ReadAllText(Path.Combine(w.Root, "戊.md")), "the nested status stays");
            True(File.ReadAllText(w.Notes.KnowledgeSettingsPathForTests).Contains("\"Board\":true", StringComparison.Ordinal), "the board is remembered");
            Ln3Pill(w, NotesNames.ViewAll);
        }
        finally { w.Window.Close(); }
    }

    /// <summary>T1163 (T10 A): 新增 in a column makes a .md with that status (and the tag filter), never over another
    /// file, and opens it in the editor.</summary>
    private static void T1163LeafbaseNewInColumn()
    {
        var w = OpenLn1("t1163", root => Ln1Md(root, "甲.md", "---\nstatus: active\ntags: [專案]\n---\n甲\n"), 1);
        try
        {
            var lb = Ln3OpenTable(w);
            lb.ShowBoardCommand.Execute(null);
            lb.TagChoice = "#專案";
            Ln3Shown<Button>(w, KnowledgeNames.New("idea")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => w.Notes.Detail is { IsEditing: true, IsEditLoading: false } d && d.Entry.Title.StartsWith(NotesTextFor(lb, "leafbase.new.title").Split(' ')[0], StringComparison.Ordinal), 20);
            var made = w.Notes.Detail!.Entry.Path;
            var doc = MdParser.Load(made);
            Eq("idea", doc.Frontmatter.Get("status"), "status of the column");
            True(doc.Tags.Contains("專案"), "the tag filter");
            Eq(Ln3Today, doc.Frontmatter.Get("created"), "created");
            w.Notes.Detail!.CancelEditCommand.Execute(null);
            Pump(() => w.Notes.Detail is { IsEditing: false });
            w.Notes.CloseDetail();
            Pump(() => w.Notes.IsLeafbaseOpen && lb.Columns.Single(c => c.Status == "idea").Cards.Count == 1, 15);
            Ln3Pill(w, NotesNames.ViewAll);
        }
        finally { w.Window.Close(); }
    }

    /// <summary>T1164: 1,000 .md notes with 10,000 tasks: 待辦 opens, a filter changes, a tick is written, 表格 and the
    /// 狀態看板 open — the longest UI slice stays under 1.5 s.</summary>
    private static void T1164ThousandTasks()
    {
        double old = _maxUiSlice;
        _maxUiSlice = 0;
        var w = OpenLn1("t1164", root =>
        {
            for (int i = 0; i < 1000; i++)
            {
                var sb = new System.Text.StringBuilder($"---\nstatus: {Leafbase.DefaultStatuses[i % 4]}\ntags: [t{i % 7}]\n---\n# 第 {i} 篇\n");
                for (int k = 0; k < 10; k++) sb.Append(k % 3 == 0 ? "- [x] " : "- [ ] ").Append($"事情 {i}-{k}").Append(k % 4 == 0 ? " ⏫" : "").Append(k % 5 == 0 ? " 📅 2026-12-01" : "").Append('\n');
                Ln1Md(root, $"n{i:000}.md", sb.ToString());
            }
        }, 1000);
        try
        {
            var sw = Stopwatch.StartNew();
            var t = Ln3OpenTasks(w);
            double open = sw.Elapsed.TotalSeconds;
            Eq(10000, t.All.Count, "10,000 tasks");
            t.SetFilterCommand.Execute(TaskFilter.Overdue);
            t.SetFilterCommand.Execute(TaskFilter.Open);
            var row = t.Rows.First();
            int before = t.Reloads;
            t.ToggleCommand.Execute(row);
            Ln3AfterWrite(() => t.Reloads, before, () => t.LastWork, "tick");
            var lb = Ln3OpenTable(w);
            Eq(1000, lb.Rows.Count, "1,000 rows");
            lb.ShowBoardCommand.Execute(null);
            Ln3Shown<Border>(w, KnowledgeNames.Column("done"));
            Pump(() => true);
            double slice = _maxUiSlice;
            Measurements["t1164_tasks_open_s"] = Math.Round(open, 3);
            Measurements["t1164_max_ui_slice_s"] = Math.Round(slice, 3);
            True(slice < 1.5, $"longest UI slice {slice:0.000} s (< 1.5 s)");
            lb.ShowTableCommand.Execute(null);
            Ln3Pill(w, NotesNames.ViewAll);
            _maxUiSlice = Math.Max(old, slice);
        }
        finally { w.Window.Close(); _maxUiSlice = Math.Max(old, _maxUiSlice); }
    }
}
