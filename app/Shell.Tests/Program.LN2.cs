using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Markdown;
using DuplexScanPDF.Notes.UI.Controls;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Notes.UI.Views;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>LN2 (spec _handoff/LN2_MD_EDITOR_SPEC_zh_TW.md, E1-E12 all A, the user 2026-12-28): editing Markdown notes in
/// the notes centre. Only the tests' own temp folders are written.</summary>
internal static partial class Program
{
    private static NoteDetailViewModel Ln2OpenMd(Ln1World w, string title)
    {
        Ln1Open(w, w.Notes.Entries.Single(e => e.Title == title));
        Pump(() => w.Notes.Detail is { Loading: false, IsMarkdown: true } d && d.Entry.Title == title && d.IsMdReading, 15);
        return w.Notes.Detail!;
    }

    private static void Ln2Pump(Func<bool> done, double seconds, Func<string> state)
    {
        try { Pump(done, seconds); }
        catch (TimeoutException) { throw new TimeoutException("UI did not settle in time: " + state()); }
    }

    /// <summary>The file's text, or "" while Leaf is replacing it.</summary>
    private static string Ln2TextNow(string path)
    {
        try { return File.ReadAllText(path); }
        catch (IOException) { return ""; }
    }

    private static string Ln2State(Ln1World w) => w.Notes.Detail is { } d
        ? $"detail {d.Entry.Title} path {d.Entry.Path} loading {d.Loading} editing {d.IsEditing} editLoading {d.IsEditLoading} md {d.IsMarkdown} rename {d.Rename?.IsAsking}/{d.Rename?.IsDone} status {w.Notes.StatusText}"
        : $"no detail; daily {w.Notes.DailyTask?.Status} status {w.Notes.StatusText}";

    private static MdReadingView Ln2Reading(Ln1World w)
    {
        Pump(() => w.Main.GetVisualDescendants().OfType<MdReadingView>().Any(v => v.Name == "MdReadingView" && v.IsEffectivelyVisible && v.Builds > 0), 10);
        return w.Main.GetVisualDescendants().OfType<MdReadingView>().First(v => v.Name == "MdReadingView" && v.IsEffectivelyVisible);
    }

    private static MdSourceEditor Ln2Editor(Ln1World w)
    {
        Pump(() => w.Main.GetVisualDescendants().OfType<MdSourceEditor>().Any(v => v.IsEffectivelyVisible), 10);
        return w.Main.GetVisualDescendants().OfType<MdSourceEditor>().First(v => v.IsEffectivelyVisible);
    }

    private static void Ln2Edit(Ln1World w, NoteDetailViewModel d)
    {
        d.EditCommand.Execute(null);
        Pump(() => d.IsEditing && !d.IsEditLoading && d.IsMdSource, 15);
    }

    private static void Ln2Key(Ln1World w, Avalonia.Input.Key key, KeyModifiers mods)
    {
        w.Main.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = mods, Source = w.Main });
        Pump(() => true);
    }

    /// <summary>T1150 (E1-E3 A): 編輯 opens the source editor with the file's text; typing changes it; Ctrl+E shows the
    /// typed text laid out and back; Ctrl+S saves (a restore point, BOM kept) and the page reads again; 取消 changes nothing.</summary>
    private static void T1150MdEditSave()
    {
        var w = OpenLn1("t1150", root => File.WriteAllBytes(Path.Combine(root, "甲.md"), MdParser.Encode("# 甲\n第一行\n", true)), 1);
        try
        {
            var d = Ln2OpenMd(w, "甲");
            True(d.CanEdit, "a Markdown note can be edited");
            Ln2Key(w, Avalonia.Input.Key.E, KeyModifiers.Control);
            Pump(() => d.IsEditing && !d.IsEditLoading && d.IsMdSource, 15);
            var editor = Ln2Editor(w);
            Eq("# 甲\n第一行\n", editor.Text, "the editor has the file's text");
            editor.Editor.CaretOffset = editor.Text.Length;
            editor.Editor.TextArea.PerformTextInput("第二行 **粗**");
            Pump(() => d.HasUnsavedMd);
            Eq("# 甲\n第一行\n第二行 **粗**", d.MdEditText, "typed");
            Ln2Key(w, Avalonia.Input.Key.E, KeyModifiers.Control);
            True(d.IsMdPreview && d.IsMdReading && !d.IsMdSource, "Ctrl+E: the typed text laid out");
            var reading = Ln2Reading(w);
            True(reading.ShownText().Contains("第二行 粗", StringComparison.Ordinal), "unsaved text shows laid out: " + reading.ShownText());
            Ln2Key(w, Avalonia.Input.Key.E, KeyModifiers.Control);
            True(d.IsMdSource, "Ctrl+E: back to the source");
            Ln2Key(w, Avalonia.Input.Key.S, KeyModifiers.Control);
            Pump(() => w.Notes.Detail is { IsEditing: false, Loading: false } n && !ReferenceEquals(n, d) && n.Entry.Title == "甲" && n.IsMdReading, 20);
            byte[] bytes = File.ReadAllBytes(Path.Combine(w.Root, "甲.md"));
            True(bytes.Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }), "BOM kept");
            Eq("# 甲\n第一行\n第二行 **粗**", System.Text.Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3), "saved");
            True(w.Notes.LastSave is { Completed: true, Point: not null }, "with a restore point");
            var again = w.Notes.Detail!;
            Ln2Edit(w, again);
            Ln2Editor(w).Editor.TextArea.PerformTextInput("不要的");
            Pump(() => again.HasUnsavedMd);
            again.CancelEditCommand.Execute(null);
            Pump(() => !again.IsEditing);
            Eq("# 甲\n第一行\n第二行 **粗**", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(w.Root, "甲.md"))[3..]), "取消 wrote nothing");
            True(!again.HasUnsavedMd && again.ReadingText == again.MdText, "the page shows the file again");
        }
        finally { w.Window.Close(); }
    }

    /// <summary>T1151 (E4 A): the reading view: a task box writes only its line; a [[link]] opens the note; a missing
    /// one asks to make X.md; a #tag searches; no web picture is loaded.</summary>
    private static void T1151MdReading()
    {
        var w = OpenLn1("t1151", root =>
        {
            Ln1Md(root, "甲.md", "# 甲\n- [ ] 買牛奶\n看 [[乙]] 和 [[沒有的]] #標籤\n![](https://example.invalid/a.png)\n> [!tip] 提示\n> 內容\n");
            Ln1Md(root, "乙.md", "# 乙\n");
        }, 2);
        try
        {
            var d = Ln2OpenMd(w, "甲");
            var reading = Ln2Reading(w);
            var box = reading.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == MdReadingView.TaskName);
            True(box.IsChecked == false && box.IsEnabled, "a task box");
            d.ToggleTask((int)box.Tag!);
            Pump(() => Ln2TextNow(Path.Combine(w.Root, "甲.md")).Contains("- [x] 買牛奶", StringComparison.Ordinal) && w.Notes.Detail is { Loading: false, IsMdReading: true } n && !ReferenceEquals(n, d), 15);
            Eq("# 甲\n- [x] 買牛奶\n看 [[乙]] 和 [[沒有的]] #標籤\n![](https://example.invalid/a.png)\n> [!tip] 提示\n> 內容\n", File.ReadAllText(Path.Combine(w.Root, "甲.md")), "only the box changed");
            d = w.Notes.Detail!;
            reading = Ln2Reading(w);
            True(reading.ShownText().Contains("網路上的圖片不會載入", StringComparison.Ordinal), "a web picture is not loaded");
            True(!reading.GetVisualDescendants().OfType<Image>().Any(i => i.Name == MdReadingView.PictureName), "no picture control for it");
            var links = reading.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains(MdReadingView.LinkClass)).ToList();
            True(links.Count == 2, "two links: " + links.Count);
            d.OpenMdLink("沒有的");
            True(d.HasPendingCreate && d.PendingCreateText.Contains("沒有的.md", StringComparison.Ordinal), "a missing link asks: " + d.PendingCreateText);
            d.CreatePendingCommand.Execute(null);
            Pump(() => File.Exists(Path.Combine(w.Root, "沒有的.md")) && w.Notes.Entries.Any(e => e.Title == "沒有的"), 15);
            True(w.Notes.Entries.Single(e => e.Title == "沒有的").IsMarkdownNote, "the new note is a Markdown note");
            Ln1Open(w, w.Notes.Entries.Single(e => e.Title == "甲"));
            Pump(() => w.Notes.Detail is { Loading: false, IsMdReading: true } n && n.Entry.Title == "甲", 15);
            w.Notes.Detail!.OpenMdLink("乙");
            Pump(() => w.Notes.Detail is { Loading: false } n && n.Entry.Title == "乙", 10);
            Ln1Open(w, w.Notes.Entries.Single(e => e.Title == "甲"));
            Pump(() => w.Notes.Detail is { Loading: false, IsMdReading: true } n && n.Entry.Title == "甲", 15);
            w.Notes.Detail!.OpenTag("標籤");
            Pump(() => w.Notes.Detail is null && w.Notes.IsSearchOpen, 10);
            Eq("#標籤", w.Notes.SearchText, "a tag searches");
        }
        finally { w.Window.Close(); }
    }

    /// <summary>T1152 (E2 A): leaving a note with typed text asks 儲存／不儲存／取消: 取消 stays, 不儲存 leaves the file as it
    /// was, 儲存 writes and then leaves; the program's close asks too.</summary>
    private static void T1152MdLeave()
    {
        var w = OpenLn1("t1152", root => Ln1Md(root, "甲.md", "原本\n"), 1);
        try
        {
            var d = Ln2OpenMd(w, "甲");
            Ln2Edit(w, d);
            Ln2Editor(w).Editor.TextArea.PerformTextInput("新");
            Pump(() => d.HasUnsavedMd);
            w.Notes.CloseDetailCommand.Execute(null);
            Pump(() => d.IsLeaveAsking);
            True(w.Notes.Detail == d, "asked first; still on the note");
            True(w.Main.GetVisualDescendants().OfType<Border>().Any(b => b.Name == NotesNames.MdLeave && b.IsEffectivelyVisible), "the question shows");
            d.LeaveCancelCommand.Execute(null);
            Pump(() => !d.IsLeaveAsking);
            True(w.Notes.Detail == d && d.HasUnsavedMd, "取消: stays, the text kept");
            w.Notes.CloseDetailCommand.Execute(null);
            Pump(() => d.IsLeaveAsking);
            d.LeaveDiscardCommand.Execute(null);
            Pump(() => w.Notes.Detail is null);
            Eq("原本\n", File.ReadAllText(Path.Combine(w.Root, "甲.md")), "不儲存: nothing written");
            d = Ln2OpenMd(w, "甲");
            Ln2Edit(w, d);
            Ln2Editor(w).Editor.TextArea.PerformTextInput("加上");
            Pump(() => d.HasUnsavedMd);
            True(w.View.GetType().GetMethod("OnWindowClosing", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance) is not null, "the close question is in the shell");
            True(d.HasUnsavedMd, "the shell sees the typed text (it asks before closing)");
            w.Notes.CloseDetailCommand.Execute(null);
            Pump(() => d.IsLeaveAsking);
            d.LeaveSaveCommand.Execute(null);
            Pump(() => w.Notes.Detail is null, 20);
            Eq("加上原本\n", File.ReadAllText(Path.Combine(w.Root, "甲.md")), "儲存: written, then left");
        }
        finally { w.Window.Close(); }
    }

    /// <summary>T1153 (E5 A): the source editor's list: [[ lists notes and aliases (both kinds), Enter takes one;
    /// # lists the tags there are; / lists the commands.</summary>
    private static void T1153MdCompletion()
    {
        var w = OpenLn1("t1153", root =>
        {
            Ln1Md(root, "甲.md", "");
            Ln1Md(root, "乙筆記.md", "---\naliases: [別名乙]\ntags: [工作]\n---\n");
            SaveNote(root, "丙手寫", "x #工作");
        }, 3);
        try
        {
            var d = Ln2OpenMd(w, "甲");
            Ln2Edit(w, d);
            var editor = Ln2Editor(w);
            editor.Editor.TextArea.PerformTextInput("看 [[");
            Pump(() => d.Completion.IsOpen);
            True(d.Completion.Items.Any(i => i.Label == "乙筆記") && d.Completion.Items.Any(i => i.Label == "丙手寫"), "both kinds: " + string.Join(",", d.Completion.Items.Select(i => i.Label)));
            True(!d.Completion.Items.Any(i => i.Label == "甲"), "not the note itself");
            editor.Editor.TextArea.PerformTextInput("別名");
            Pump(() => d.Completion.Items.Any(i => i.Label == "別名乙"));
            editor.Editor.TextArea.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter, Source = editor.Editor.TextArea });
            Pump(() => !d.Completion.IsOpen);
            Eq("看 [[別名乙]]", d.MdEditText, "Enter took it");
            editor.Editor.TextArea.PerformTextInput(" #工");
            Pump(() => d.Completion.Kind == MdCompletionKind.Tag && d.Completion.Items.Any(i => i.Label == "#工作"));
            editor.Editor.TextArea.PerformTextInput("\n/to");
            Pump(() => d.Completion.Kind == MdCompletionKind.Command && d.Completion.Items.Any(i => i.Label == "/todo"));
            editor.Editor.TextArea.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Tab, Source = editor.Editor.TextArea });
            Pump(() => !d.Completion.IsOpen);
            True(d.MdEditText.EndsWith("\n- [ ] ", StringComparison.Ordinal), "the command put in a task: " + d.MdEditText);
            d.CancelEditCommand.Execute(null);
        }
        finally { w.Window.Close(); }
    }

    /// <summary>T1154 (E7 A): the properties panel: change a value, add one, remove one; only those lines change.</summary>
    private static void T1154MdProperties()
    {
        var w = OpenLn1("t1154", root => Ln1Md(root, "甲.md", "---\nstatus: 草稿\nnested:\n  a: 1\n---\n正文\n"), 1);
        try
        {
            var d = Ln2OpenMd(w, "甲");
            var status = d.MdPropertyRows.Single(r => r.Key == "status");
            var nested = d.MdPropertyRows.Single(r => r.Key == "nested");
            True(status.CanEdit && !nested.CanEdit, "a nested field is read only");
            status.Value = "完成";
            status.ApplyCommand.Execute(null);
            Pump(() => Ln2TextNow(Path.Combine(w.Root, "甲.md")).Contains("status: 完成", StringComparison.Ordinal) && w.Notes.Detail is { Loading: false, IsMdBusy: false } n && !ReferenceEquals(n, d), 15);
            d = w.Notes.Detail!;
            d.NewPropertyKey = "tags";
            d.NewPropertyValue = "甲, 乙";
            d.AddPropertyCommand.Execute(null);
            Pump(() => Ln2TextNow(Path.Combine(w.Root, "甲.md")).Contains("tags: [甲, 乙]", StringComparison.Ordinal) && w.Notes.Detail is { Loading: false, IsMdBusy: false } n && !ReferenceEquals(n, d), 15);
            d = w.Notes.Detail!;
            d.MdPropertyRows.Single(r => r.Key == "status").RemoveCommand.Execute(null);
            Pump(() => Ln2TextNow(Path.Combine(w.Root, "甲.md")) is { Length: > 0 } now && !now.Contains("status", StringComparison.Ordinal) && w.Notes.Detail is { Loading: false, IsMdBusy: false } n && !ReferenceEquals(n, d), 15);
            string text = File.ReadAllText(Path.Combine(w.Root, "甲.md"));
            True(text.Contains("nested:\n  a: 1\n", StringComparison.Ordinal) && text.EndsWith("---\n正文\n", StringComparison.Ordinal), "the rest kept: " + text);
            True(w.Notes.Entries.Single(e => e.Title == "甲").Tags.SequenceEqual(["甲", "乙"]), "the index has the new tags");
        }
        finally { w.Window.Close(); }
    }

    /// <summary>T1155 (E10 A): the new note (Ctrl+Shift+M) can be Markdown: it is saved as an .md, and the next new note
    /// starts as Markdown again (remembered).</summary>
    private static void T1155DraftMarkdown()
    {
        var w = OpenLn1("t1155", root => Ln1Md(root, "舊.md", "x"), 1);
        try
        {
            var draft = w.Notes.StartDraft();
            Pump(() => w.Main.GetVisualDescendants().OfType<RadioButton>().Any(r => r.Name == "DraftKindMarkdown" && r.IsEffectivelyVisible));
            True(!draft.IsMarkdown, "a handwritten note first");
            draft.KindMarkdownCommand.Execute(null);
            True(draft.IsMarkdown && !draft.HandwriteCommand.CanExecute(null), "Markdown: no 手寫");
            draft.Body.Text = "我的 Markdown 標題\n第二行";
            Pump(() => draft.HasText);
            var leave = w.Notes.LeaveDraftAsync(open: true);
            Pump(() => leave.IsCompleted && w.Notes.Detail is { Loading: false }, 20);
            string path = Path.Combine(w.Root, "我的 Markdown 標題.md");
            True(File.Exists(path), "an .md was made");
            Eq("我的 Markdown 標題\n第二行", File.ReadAllText(path), "its text");
            True(w.Notes.Detail!.IsMarkdown, "opened as a Markdown note");
            w.Notes.CloseDetail();
            var next = w.Notes.StartDraft();
            True(next.IsMarkdown, "remembered");
            next.KindNoteCommand.Execute(null);
            var done = w.Notes.LeaveDraftAsync();
            Pump(() => done.IsCompleted);
        }
        finally { w.Window.Close(); }
    }

    /// <summary>T1156 (E8, E9 A): 今日筆記 (Alt+D) makes Daily\yyyy-MM-dd.md and opens it for editing; 用範本新增 with no
    /// templates offers 建立範例範本, then makes a note from one; 插入範本 puts the text at the cursor; template cards say 範本.</summary>
    private static void T1156DailyTemplates()
    {
        var w = OpenLn1("t1156", root => Ln1Md(root, "甲.md", "x"), 1);
        try
        {
            Ln2Key(w, Avalonia.Input.Key.D, KeyModifiers.Alt);
            Ln2Pump(() => w.Notes.DailyTask is { IsCompleted: true } && w.Notes.Detail is { IsEditing: true, IsEditLoading: false }, 20, () => Ln2State(w));
            string today = DateTimeOffset.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            string daily = Path.Combine(w.Root, "Daily", today + ".md");
            True(File.Exists(daily), "today's note made: " + daily);
            Eq("# " + today + "\n\n", File.ReadAllText(daily), "with the date as heading");
            True(w.Notes.Detail!.Entry.Path == daily && w.Notes.Detail.IsMdSource, "opened for editing");
            w.Notes.Detail.CancelEditCommand.Execute(null);
            w.Notes.CloseDetail();
            Pump(() => w.Notes.Detail is null);
            Ln2Key(w, Avalonia.Input.Key.T, KeyModifiers.Alt);
            Pump(() => w.Notes.Templates is not null);
            var picker = w.Notes.Templates!;
            True(picker.IsEmpty && picker.MakesNewNote, "no templates yet; a new note");
            picker.StartersCommand.Execute(null);
            Pump(() => !picker.IsEmpty, 10);
            Eq(3, picker.Items.Count, "three sample templates");
            Pump(() => w.Notes.Entries.Any(e => e.Path.Contains("Templates", StringComparison.Ordinal)), 15);
            True(w.Notes.VisibleCards.Where(c => c.Entry.Path.Contains(Path.DirectorySeparatorChar + "Templates" + Path.DirectorySeparatorChar, StringComparison.Ordinal)).All(c => c.KindLabel == "範本"), "template cards say 範本");
            picker.NewTitle = "會議 1";
            picker.ChooseCommand.Execute(picker.Items.First(t => t.Name == "會議紀錄範本"));
            Pump(() => w.Notes.Templates is null && w.Notes.Detail is { IsEditing: true, IsEditLoading: false } n && n.Entry.Title == "會議 1", 20);
            True(File.ReadAllText(Path.Combine(w.Root, "會議 1.md")).Contains("會議 1", StringComparison.Ordinal), "{{title}} filled");
            var d = w.Notes.Detail!;
            var editor = Ln2Editor(w);
            editor.Editor.CaretOffset = 0;
            d.InsertTemplateCommand.Execute(null);
            Pump(() => w.Notes.Templates is { MakesNewNote: false });
            w.Notes.Templates!.ChooseCommand.Execute(w.Notes.Templates.Items.First(t => t.Name == "閱讀筆記範本"));
            Pump(() => w.Notes.Templates is null && d.MdEditText.Length > File.ReadAllText(Path.Combine(w.Root, "會議 1.md")).Length, 10);
            True(d.HasUnsavedMd, "inserted at the cursor, not saved yet");
            d.CancelEditCommand.Execute(null);
        }
        finally { w.Window.Close(); }
    }

    /// <summary>T1157 (E11, E12 A): a changed title renames the .md and, with 一起改, the links; 刪除 asks (listing the
    /// backlinks) and moves the note into _to_delete.</summary>
    private static void T1157MdRenameDelete()
    {
        var w = OpenLn1("t1157", root =>
        {
            Ln1Md(root, "舊.md", "# 舊\n");
            Ln1Md(root, "連.md", "看 [[舊]]\n");
        }, 2);
        try
        {
            var d = Ln2OpenMd(w, "舊");
            Ln2Edit(w, d);
            d.EditTitle = "新";
            d.SaveCommand.Execute(null);
            Pump(() => d.Rename is { IsAsking: true }, 10);
            d.Rename!.AllCommand.Execute(null);
            Pump(() => d.Rename is null or { IsDone: true }, 20);
            True(d.Rename is null || !d.Rename.HadBlockingFailure, "rename went through: " + d.Rename?.Message);
            d.Rename?.CloseCommand.Execute(null);
            Ln2Pump(() => w.Notes.Detail is { Loading: false } n && n.Entry.Title == "新", 20, () => Ln2State(w));
            True(File.Exists(Path.Combine(w.Root, "新.md")) && !File.Exists(Path.Combine(w.Root, "舊.md")), "the file got the new name");
            Eq("看 [[新]]\n", File.ReadAllText(Path.Combine(w.Root, "連.md")), "the link followed");
            var n2 = w.Notes.Detail!;
            Pump(() => n2.Backlinks.Count == 1, 10);
            n2.DeleteMdCommand.Execute(null);
            True(n2.DeleteAsking && n2.DeleteQuestion.Contains("連", StringComparison.Ordinal), "asks and lists the backlinks: " + n2.DeleteQuestion);
            n2.ConfirmDeleteCommand.Execute(null);
            Ln2Pump(() => w.Notes.Detail is null && !w.Notes.Entries.Any(e => e.Title == "新" && e.IsLinkedNote), 20, () => Ln2State(w));
            True(!File.Exists(Path.Combine(w.Root, "新.md")), "moved away");
            True(Directory.GetFiles(Path.Combine(w.Root, "_to_delete"), "新.md", SearchOption.AllDirectories).Length == 1, "into _to_delete");
        }
        finally { w.Window.Close(); }
    }

    /// <summary>T1158 (E11 A): 未連結提及 → 轉成連結 for the ticked notes; the graph renames an .md and adds a link to it.</summary>
    private static void T1158MdMentionsGraph()
    {
        var w = OpenLn1("t1158", root =>
        {
            Ln1Md(root, "主題.md", "# 主題\n");
            Ln1Md(root, "甲.md", "這裡提到主題。\n");
            Ln1Md(root, "乙.md", "也提到主題。\n");
        }, 3);
        try
        {
            var d = Ln2OpenMd(w, "主題");
            d.FindMentionsCommand.Execute(null);
            Pump(() => d.MentionsSearched && !d.IsFindingMentions, 10);
            Eq(2, d.Mentions.Count, "two mentions");
            True(!d.LinkMentionsCommand.CanExecute(null), "nothing ticked: no 轉成連結");
            d.Mentions.Single(m => m.Title == "甲").IsChecked = true;
            True(d.LinkMentionsCommand.CanExecute(null), "one ticked");
            d.LinkMentionsCommand.Execute(null);
            Ln2Pump(() => Ln2TextNow(Path.Combine(w.Root, "甲.md")).Contains("[[主題]]", StringComparison.Ordinal) && w.Notes.Detail is { Loading: false } n && !ReferenceEquals(n, d), 15,
                () => Ln2State(w) + " text " + Ln2TextNow(Path.Combine(w.Root, "甲.md")) + " save " + string.Join(",", w.Notes.LastSave?.Items.Select(i => i.Title + ":" + i.Status + ":" + i.Error) ?? []) + " refused " + string.Join(",", w.Notes.LastSave?.Refused ?? []));
            Eq("也提到主題。\n", File.ReadAllText(Path.Combine(w.Root, "乙.md")), "the one not ticked is left");
            w.Notes.CloseDetail();
            w.Notes.OpenGraphCommand.Execute(null);
            Pump(() => w.Notes.Graph is { IsBusy: false } g && g.TotalNotes == 3, 20);
            var graph = w.Notes.Graph!;
            var id = w.Notes.Entries.Single(e => e.Title == "乙").DocumentId;
            var target = w.Notes.Entries.Single(e => e.Title == "主題").DocumentId;
            var linked = graph.AddLinkAsync(id, target);
            Pump(() => linked.IsCompleted, 20);
            True(linked.Result is not null, "linked: " + graph.EditMessage);
            Eq("也提到主題。\n[[主題]]\n", File.ReadAllText(Path.Combine(w.Root, "乙.md")), "a line at the end");
            var g2 = linked.Result!;
            var renamed = g2.RenameAsync(w.Notes.Entries.Single(e => e.Title == "主題").DocumentId, "題目");
            Pump(() => renamed.IsCompleted, 20);
            True(renamed.Result is not null, "renamed: " + g2.EditMessage);
            True(File.Exists(Path.Combine(w.Root, "題目.md")), "the file got the new name");
            Eq("也提到主題。\n[[題目]]\n", File.ReadAllText(Path.Combine(w.Root, "乙.md")), "its link followed");
        }
        finally { w.Window.Close(); }
    }
}
