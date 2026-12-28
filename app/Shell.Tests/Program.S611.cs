extern alias leafcore;

using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Projects;
using leafcore::Leaf.Blocks;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Registry;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.11 T333-T342 (spec _handoff/S6_11_NOTE_EDITOR_SPEC_zh_TW.md): the block note editor in the 專案 page's 筆記
/// tab, in the real shell (headless), on a database and folders in temporary folders.</summary>
internal static partial class Program
{
    private sealed record S611World(Window Window, ShellViewModel Vm, ProjectsPage Page, ProjectsViewModel Pvm, S69Seed Seed, ProjectInfo P,
        NoteEditorView Editor, NoteStore Notes);

    /// <summary>Project P with <paramref name="folder"/> added (read-only), the 筆記 tab shown.</summary>
    private static S611World S611Open(string? folder = null)
    {
        string leaf = NewDir("s611-leaf");
        folder ??= NewDir("s611-files");
        var (window, vm, page, pvm, seed, p) = S610Open(leaf, folder, writable: false);
        Named<RadioButton>(page, ProjectsPage.Names.TabNotes).IsChecked = true;
        Pump(() => !pvm.Busy && pvm.Tab == 2);
        Pump(() => !pvm.Busy);
        return new S611World(window, vm, page, pvm, seed, p, page.Editor, NoteStore.Create(seed.Reg, seed.Art, seed.Tasks).Value);
    }

    private static void S611Close(S611World w)
    {
        Close(w.Window, w.Vm);
        w.Seed.Dispose();
    }

    private static NoteInfo S611New(S611World w, string title)
    {
        S610Type(w.Page, ProjectsPage.Names.NoteTitle, title);
        S69Click(w.Page, ProjectsPage.Names.NewNote);
        Pump(() => !w.Pvm.Busy);
        return w.Pvm.OpenNote!;
    }

    /// <summary>Picks a note in the page's list by its title.</summary>
    private static void S611Pick(S611World w, string title)
    {
        int i = w.Pvm.Content!.Notes.ToList().FindIndex(n => n.Title == title);
        True(i >= 0, title + " is listed");
        S69Select(w.Page, ProjectsPage.Names.Notes, i);
    }

    private static void S611Type(S611World w, string name, string text)
    {
        // S6.83k (K8 A): a code block's text is the workbench's editor
        if (w.Page.GetVisualDescendants().OfType<LeafStem.UI.Workbench.CodeBox>().FirstOrDefault(c => c.Name == name) is { } code) code.Body = text;
        else Named<TextBox>(w.Page, name).Text = text;
        Pump(() => !w.Pvm.Busy);
    }

    /// <summary>S6.83k (K8 A, the user 2026-12-26 「測試改成從清單選」): picks a code block's language from its list.</summary>
    private static void S611PickLanguage(S611World w, string name, string tag)
    {
        Named<LeafStem.UI.Workbench.CodeBox>(w.Page, name).SetTag(tag);
        Pump(() => !w.Pvm.Busy);
    }

    /// <summary>Chooses the item tagged <paramref name="tag"/> in one of the editor's menus (加…, 複製為…).</summary>
    private static void S611Menu(S611World w, string name, object tag)
    {
        var menu = Named<ComboBox>(w.Page, name);
        menu.IsDropDownOpen = true;
        Pump(() => menu.ItemsSource is not null, 5);
        menu.SelectedItem = menu.ItemsSource!.Cast<ComboBoxItem>().First(i => Equals(i.Tag, tag));
        menu.IsDropDownOpen = false;
        Pump(() => !w.Pvm.Busy);
        Pump(() => !w.Pvm.Busy);
    }

    /// <summary>Chooses the first picture in the 插入圖片 list (the list is read again whenever the folder changes).</summary>
    private static void S611PickImage(S611World w)
    {
        var list = Named<ListBox>(w.Page, NoteEditorView.Names.ImageList);
        Pump(() => !w.Pvm.Busy && list.ItemCount == 1, 10);
        list.SelectedIndex = 0;
        Pump(() => !w.Pvm.Busy && list.SelectedItem is FileEntry, 10);
    }

    private static string S611Row(int i, string part) => NoteEditorView.Names.Block(i) + part;

    private static NoteInfo S611Stored(S611World w, NoteId id) => w.Notes.GetNote(S69Me, id).Value;

    private static string S611Kinds(NoteInfo n) => string.Join(",", n.Document.Blocks.Select(b => b.Kind));

    private static string S611Message(S611World w) => S69Text(w.Page, ProjectsPage.Names.Message);

    private static string S611Strings(JsonNode? array) => string.Join("|", (array?.AsArray() ?? []).Select(x => x?.GetValue<string>() ?? ""));

    // ------------------------------------------------------------------ T333 新增筆記 and opening one (E2, E5 A)

    private static void T333NoteOpen()
    {
        var w = S611Open();
        try
        {
            True(Named<Control>(w.Page, NoteEditorView.Names.None).IsVisible, "no note open: the page says to pick one");
            S69Click(w.Page, ProjectsPage.Names.NewNote);
            Eq(w.Vm.T("projects.need.note_title"), S611Message(w), "a title is needed");
            Eq(null, w.Pvm.OpenNote, "nothing made");
            var note = S611New(w, "第一篇");
            Eq(w.Vm.T("projects.done.note"), S611Message(w), "the page says so");
            Eq(Lifecycle.Temp, note.Lifecycle, "a new note is temp");
            True(note.ExpiresAt is { } end && Math.Abs((end - DateTimeOffset.UtcNow - TimeSpan.FromDays(NoteEditing.TempDays)).TotalHours) < 1, "ending in 30 days");
            Eq("paragraph", S611Kinds(note), "one empty paragraph");
            Eq("第一篇", S611Stored(w, note.Id).Title, "stored");
            True(!Named<Control>(w.Page, NoteEditorView.Names.None).IsVisible, "the editor is shown");
            Eq(0, Named<ListBox>(w.Page, ProjectsPage.Names.Notes).SelectedIndex, "selected in the list");
            string head = S69Text(w.Page, NoteEditorView.Names.Head);
            True(head.StartsWith("第一篇", StringComparison.Ordinal) && head.Contains(w.Vm.T("projects.note.life.temp"), StringComparison.Ordinal), "the head: " + head);
            True(!Named<Button>(w.Page, NoteEditorView.Names.Save).IsEffectivelyEnabled, "nothing to save yet");
            True(!Named<TextBox>(w.Page, S611Row(0, "Text")).IsReadOnly, "the paragraph can be typed in");

            // a kind only shown (快取): opened read-only, says why
            var cache = w.Notes.CreateNote(S69Me, w.P.Id, "快取筆記", Lifecycle.Cache, new BlockDocument([NoteEditing.Paragraph(null, "快取內容")])).Value;
            S69Click(w.Page, ProjectsPage.Names.NewNote);   // the title box is empty again: refused, the list is read again
            Eq(w.Vm.T("projects.need.note_title"), S611Message(w), "the title box was cleared after 新增");
            S610Type(w.Page, ProjectsPage.Names.NoteTitle, "第二篇");
            S69Click(w.Page, ProjectsPage.Names.NewNote);
            S611Pick(w, "快取筆記");
            Eq(cache.Id, w.Pvm.OpenNote!.Id, "opened from the list");
            Eq(NoteLock.Kind, w.Pvm.NoteLock, "a cache note is not edited");
            True(Named<Control>(w.Page, NoteEditorView.Names.Lock).IsVisible, "the page says so");
            Eq(w.Vm.T("projects.note.lock.kind"), S69Text(w.Page, NoteEditorView.Names.Lock), "in its words");
            True(Named<TextBox>(w.Page, S611Row(0, "Text")).IsReadOnly, "read-only text");
            True(!Named<Control>(w.Page, NoteEditorView.Names.AddFirst).IsVisible && !Named<Control>(w.Page, S611Row(0, "Remove")).IsVisible, "no add or remove");
            S611Pick(w, "第一篇");
            Eq(NoteLock.None, w.Pvm.NoteLock, "back to the temp note");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T334 typing, 儲存, Ctrl+S, formatting (E3, E4 A)

    private static void T334NoteSave()
    {
        var w = S611Open();
        try
        {
            var note = S611New(w, "存檔");
            S611Type(w, S611Row(0, "Text"), "你好");
            True(w.Pvm.NoteDirty, "未儲存");
            True(S69Text(w.Page, NoteEditorView.Names.Head).EndsWith(w.Vm.T("projects.note.unsaved"), StringComparison.Ordinal), "the head says 未儲存");
            Eq(1, S611Stored(w, note.Id).Revision, "nothing saved by typing (no autosave)");
            True(Named<Button>(w.Page, NoteEditorView.Names.Undo).IsEffectivelyEnabled, "復原 is on");
            S69Click(w.Page, NoteEditorView.Names.Save);
            Eq(w.Vm.T("projects.done.note_saved"), S611Message(w), "儲存 says so");
            var stored = S611Stored(w, note.Id);
            Eq(2, stored.Revision, "a new version");
            Eq("你好", NoteEditing.Text(stored.Document.Blocks[0], "text"), "the text stored");
            Eq(note.Document.Blocks[0].Id, stored.Document.Blocks[0].Id, "the same block");
            True(!w.Pvm.NoteDirty && !Named<Button>(w.Page, NoteEditorView.Names.Save).IsEffectivelyEnabled, "nothing unsaved");

            S611Type(w, S611Row(0, "Text"), "你好嗎");
            var box = Named<TextBox>(w.Page, S611Row(0, "Text"));
            box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.S, KeyModifiers = KeyModifiers.Control, Source = box });
            Pump(() => !w.Pvm.Busy && !w.Pvm.NoteDirty, 10);
            Eq(3, S611Stored(w, note.Id).Revision, "Ctrl+S saves");
            Eq("你好嗎", NoteEditing.Text(S611Stored(w, note.Id).Document.Blocks[0], "text"), "the text");

            // formatting: kept while the text is the same; dropped only after the page asks
            var marked = NoteBlock.Of("paragraph", new JsonObject
            {
                ["text"] = "粗體字",
                ["marks"] = new JsonArray(new JsonObject { ["start"] = 0L, ["end"] = 2L, ["kind"] = "bold" }),
            });
            var keep = NoteBlock.Of("paragraph", new JsonObject
            {
                ["text"] = "不動",
                ["marks"] = new JsonArray(new JsonObject { ["start"] = 0L, ["end"] = 1L, ["kind"] = "bold" }),
            });
            var m = w.Notes.CreateNote(S69Me, w.P.Id, "格式", Lifecycle.Temp, new BlockDocument([marked, keep]), DateTimeOffset.UtcNow.AddDays(5)).Value;
            Pump(() => true);
            S611New(w, "另一篇");          // reads the list again
            S611Pick(w, "格式");
            Eq(m.Id, w.Pvm.OpenNote!.Id, "opened");
            S611Type(w, S611Row(0, "Text"), "粗體字改了");
            S69Click(w.Page, NoteEditorView.Names.Save);
            Eq(NoteAsk.MarksLost, w.Pvm.Ask, "儲存 asks first");
            Eq(string.Format(CultureInfo.InvariantCulture, w.Vm.T("projects.note.marks.text"), "1"), S69Text(w.Page, NoteEditorView.Names.AskText), "which block");
            True(Named<Control>(w.Page, NoteEditorView.Names.MarksSave).IsVisible && Named<Control>(w.Page, NoteEditorView.Names.MarksCancel).IsVisible, "two answers");
            Eq(1, S611Stored(w, m.Id).Revision, "nothing saved yet");
            S69Click(w.Page, NoteEditorView.Names.MarksCancel);
            Eq(NoteAsk.None, w.Pvm.Ask, "先不要儲存");
            Eq(1, S611Stored(w, m.Id).Revision, "still nothing saved");
            True(w.Pvm.NoteDirty, "the change is kept");
            S69Click(w.Page, NoteEditorView.Names.Save);
            Eq(NoteAsk.MarksLost, w.Pvm.Ask, "asks again");
            S69Click(w.Page, NoteEditorView.Names.MarksSave);
            var after = S611Stored(w, m.Id);
            Eq(2, after.Revision, "saved after 拿掉格式並儲存");
            True(after.Document.Blocks[0].Data["marks"] is null, "the changed paragraph has no formatting");
            True(after.Document.Blocks[1].Data["marks"] is JsonArray { Count: 1 }, "the unchanged one keeps it");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T335 adding, moving, removing, 復原, long notes (E1, E3 A)

    private static void T335NoteBlocks()
    {
        var w = S611Open();
        try
        {
            var note = S611New(w, "區塊");
            S611Menu(w, NoteEditorView.Names.AddFirst, "heading");
            Eq("heading,paragraph", string.Join(",", w.Pvm.NoteBlocks.Select(b => b.Kind)), "a heading at the top");
            Eq(2, w.Pvm.NoteBlocks[0].Level, "level 2 at first");
            S611Type(w, S611Row(0, "Text"), "標題一");
            Named<ComboBox>(w.Page, S611Row(0, "Level")).SelectedIndex = 0;
            Pump(() => true);
            Eq(1, w.Pvm.NoteBlocks[0].Level, "level 1 picked");
            S611Menu(w, S611Row(1, "Add"), "list");
            S611Type(w, S611Row(2, "Text"), "甲\n乙\n\n丙");
            Named<CheckBox>(w.Page, S611Row(2, "Ordered")).IsChecked = true;
            Pump(() => true);
            S611Menu(w, S611Row(1, "Add"), "quote");
            S611Type(w, S611Row(2, "Text"), "名言");
            S611Type(w, S611Row(2, "Cite"), "某人");
            S611Menu(w, S611Row(3, "Add"), "code");
            S611Type(w, S611Row(4, "Text"), "def f():\n    return 1\n");
            // S6.83k (K8 A, the user 2026-12-26): the language is shown on the box and picked from its list (was: a 「猜是…」 line and a box to type in)
            var codeBox = Named<LeafStem.UI.Workbench.CodeBox>(w.Page, S611Row(4, "Text"));
            True(codeBox.LanguageText.Length > 0 && codeBox.LanguageGuessed, "the guessed language is shown: " + codeBox.LanguageText);
            S611PickLanguage(w, S611Row(4, "Text"), "python");
            codeBox = Named<LeafStem.UI.Workbench.CodeBox>(w.Page, S611Row(4, "Text"));
            True(codeBox.LanguageText == "Python" && !codeBox.LanguageGuessed && w.Pvm.NoteBlocks[4].Language == "python", "a language picked: not guessed, kept");
            Eq("heading,paragraph,quote,list,code", string.Join(",", w.Pvm.NoteBlocks.Select(b => b.Kind)), "added where asked");
            S69Click(w.Page, S611Row(1, "Remove"));
            Eq("heading,quote,list,code", string.Join(",", w.Pvm.NoteBlocks.Select(b => b.Kind)), "刪除區塊");
            True(!Named<Button>(w.Page, S611Row(0, "Up")).IsEffectivelyEnabled && !Named<Button>(w.Page, S611Row(3, "Down")).IsEffectivelyEnabled, "no 上移 at the top, no 下移 at the end");
            S69Click(w.Page, S611Row(2, "Up"));
            Eq("heading,list,quote,code", string.Join(",", w.Pvm.NoteBlocks.Select(b => b.Kind)), "上移");
            S69Click(w.Page, NoteEditorView.Names.Undo);
            Eq("heading,quote,list,code", string.Join(",", w.Pvm.NoteBlocks.Select(b => b.Kind)), "復原");
            True(Named<Button>(w.Page, NoteEditorView.Names.Redo).IsEffectivelyEnabled, "重做 is on");
            S69Click(w.Page, NoteEditorView.Names.Redo);
            Eq("heading,list,quote,code", string.Join(",", w.Pvm.NoteBlocks.Select(b => b.Kind)), "重做");

            // the rows' accessible names are told apart (T190)
            var names = w.Editor.GetLogicalDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible)
                .Select(AutomationProperties.GetName).Where(n => !string.IsNullOrEmpty(n)).ToList();
            var twice = names.GroupBy(n => n).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            Eq("", string.Join(" / ", twice), "no two controls share an accessible name");

            S69Click(w.Page, NoteEditorView.Names.Save);
            var stored = S611Stored(w, note.Id);
            Eq("heading,list,quote,code", S611Kinds(stored), "stored in this order");
            var blocks = stored.Document.Blocks;
            Eq("標題一", NoteEditing.Text(blocks[0], "text"), "the heading");
            Eq("1", blocks[0].Data["level"]!.ToJsonString(), "level 1");
            Eq("甲|乙|丙", S611Strings(blocks[1].Data["items"]), "one item a line, the empty line dropped");
            Eq(true, blocks[1].Data["ordered"]!.GetValue<bool>(), "numbered");
            Eq("名言", NoteEditing.Text(blocks[2], "text"), "the quote");
            Eq("某人", NoteEditing.Text(blocks[2], "cite"), "its source");
            Eq("python", NoteEditing.Text(blocks[3], "language"), "the language, lower case");

            // 復原 keeps 100 steps
            for (int i = 0; i < ProjectsViewModel.MaxUndo + 5; i++) w.Pvm.AddBlock(-1, "paragraph");
            int undone = 0;
            while (w.Pvm.CanUndo) { w.Pvm.Undo(); undone++; }
            Eq(ProjectsViewModel.MaxUndo, undone, "at most 100 steps");
            Pump(() => true);

            // a long note: the first 200 rows are built, the rest on scrolling
            var many = Enumerable.Range(0, 450).Select(i => NoteEditing.Paragraph(null, "第 " + i.ToString(CultureInfo.InvariantCulture) + " 段")).ToList();
            w.Notes.CreateNote(S69Me, w.P.Id, "長筆記", Lifecycle.Temp, new BlockDocument(many), DateTimeOffset.UtcNow.AddDays(5));
            S69Click(w.Page, NoteEditorView.Names.Save);
            S611New(w, "讀清單");
            S611Pick(w, "長筆記");
            Eq(450, w.Pvm.NoteBlocks.Count, "every block is kept");
            Eq(NoteEditorView.Batch, w.Editor.BuiltRows, "200 rows built at first");
            True(Named<Border>(w.Page, NoteEditorView.Names.Block(NoteEditorView.EagerCommands - 1)).GetVisualDescendants().OfType<Button>().Any(),
                "the first 40 rows have their commands");
            var later = Named<Border>(w.Page, NoteEditorView.Names.Block(150));
            True(!later.GetVisualDescendants().OfType<Button>().Any(), "a later row: not yet");
            True(later.Focus(), "focus moves to the row");
            Pump(() => true);
            True(Named<Button>(later, S611Row(150, "Up")).IsEffectivelyEnabled, "its commands come with the focus");
            S69Click(w.Page, S611Row(150, "Down"));
            Eq("第 150 段", w.Pvm.NoteBlocks[151].Text, "and work");
            w.Editor.ShowAll();
            Pump(() => true);
            Eq(450, w.Editor.BuiltRows, "the rest when scrolled");
            Eq("第 449 段", Named<TextBox>(w.Page, S611Row(449, "Text")).Text, "the last row");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T336 tables and 複製 (E3, E8 A)

    private static void T336NoteTable()
    {
        var w = S611Open();
        var copied = new List<string>();
        try
        {
            w.Pvm.CopyText = s => { copied.Add(s); return Task.CompletedTask; };
            var note = S611New(w, "表格");
            S611Menu(w, S611Row(0, "Add"), "table");
            Eq("A|B", string.Join("|", w.Pvm.NoteBlocks[1].Columns), "a new table: two columns");
            S611Type(w, S611Row(1, "Col0"), "名稱");
            S611Type(w, S611Row(1, "Col1"), "數量");
            S611Type(w, S611Row(1, "Cell0_0"), "蘋果");
            S611Type(w, S611Row(1, "Cell0_1"), "3");
            S69Click(w.Page, S611Row(1, "AddRow"));
            S611Type(w, S611Row(1, "Cell1_0"), "梨");
            S611Type(w, S611Row(1, "Cell1_1"), "5");
            S69Click(w.Page, S611Row(1, "AddCol"));
            Eq(3, w.Pvm.NoteBlocks[1].Columns.Count, "加一欄");
            S69Click(w.Page, S611Row(1, "RemoveCol"));
            Eq(2, w.Pvm.NoteBlocks[1].Columns.Count, "刪最後一欄");
            S69Click(w.Page, S611Row(1, "Copy"));
            Eq(w.Vm.T("projects.done.copied"), S611Message(w), "複製 says so");
            Eq(BlockCopy.CopyAs(w.Pvm.NoteBlocks[1].ToBlock(), CopyFormat.Tsv).Value, copied[^1], "a table copies as TSV");
            True(copied[^1].Contains("名稱\t數量", StringComparison.Ordinal) && copied[^1].Contains("梨\t5", StringComparison.Ordinal), "with tabs: " + copied[^1]);
            S611Menu(w, S611Row(1, "CopyAs"), CopyFormat.Markdown);
            Eq(BlockCopy.CopyAs(w.Pvm.NoteBlocks[1].ToBlock(), CopyFormat.Markdown).Value, copied[^1], "複製為… Markdown");
            True(copied[^1].Contains('|'), "a Markdown table");
            S611Type(w, S611Row(0, "Text"), "段落文字");
            S69Click(w.Page, S611Row(0, "Copy"));
            Eq("段落文字", copied[^1], "a paragraph copies as its text");
            S69Click(w.Page, NoteEditorView.Names.Save);
            var t = S611Stored(w, note.Id).Document.Blocks[1];
            Eq("table", t.Kind, "the table stored");
            Eq("名稱|數量", string.Join("|", t.Data["columns"]!.AsArray().Select(c => c!["name"]!.GetValue<string>())), "its columns");
            Eq("蘋果|3", S611Strings(t.Data["rows"]![0]), "row 1");
            Eq("梨|5", S611Strings(t.Data["rows"]![1]), "row 2");

            // a bigger table is edited as text; one over 50 columns is only shown, and kept as it was
            var cols30 = Enumerable.Range(0, 30).Select(c => "c" + c.ToString(CultureInfo.InvariantCulture)).ToList();
            var big = NoteEditing.Table(null, cols30, Enumerable.Range(0, 40).Select(r => (IReadOnlyList<string>)cols30.Select(c => c + "-" + r.ToString(CultureInfo.InvariantCulture)).ToList()).ToList());
            var cols60 = Enumerable.Range(0, 60).Select(c => "w" + c.ToString(CultureInfo.InvariantCulture)).ToList();
            var wide = NoteEditing.Table(null, cols60, [cols60.Select(c => c + "!").ToList()]);
            var tables = w.Notes.CreateNote(S69Me, w.P.Id, "大表格", Lifecycle.Temp, new BlockDocument([big, wide]), DateTimeOffset.UtcNow.AddDays(5)).Value;
            S611New(w, "讀清單");
            S611Pick(w, "大表格");
            var tsv = Named<TextBox>(w.Page, S611Row(0, "Tsv"));
            True(tsv.Text!.StartsWith("c0\tc1\t", StringComparison.Ordinal), "1200 cells: tab-separated text");
            S611Type(w, S611Row(0, "Tsv"), tsv.Text.Replace("c5-7", "改過", StringComparison.Ordinal));
            True(S69Text(w.Page, S611Row(1, "Text")).Contains(w.Vm.T("projects.note.table.big"), StringComparison.Ordinal), "60 columns: shown only");
            S69Click(w.Page, NoteEditorView.Names.Save);
            var saved = S611Stored(w, tables.Id).Document.Blocks;
            Eq("改過", saved[0].Data["rows"]![7]![5]!.GetValue<string>(), "the text edit is stored in its cell");
            Eq(40, saved[0].Data["rows"]!.AsArray().Count, "every row kept");
            Eq(DocumentJson.BlockJson(wide), DocumentJson.BlockJson(saved[1]), "the shown-only table is unchanged");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T337 插入圖片 (E7 A)

    private static void T337NoteImage()
    {
        string folder = NewDir("s611-files");
        var bitmap = new Avalonia.Media.Imaging.WriteableBitmap(new Avalonia.PixelSize(1200, 600), new Avalonia.Vector(96, 96), Avalonia.Platform.PixelFormat.Bgra8888,
            Avalonia.Platform.AlphaFormat.Premul);
        string png = Path.Combine(folder, "wide.png");
#pragma warning disable CS0618   // the PNG encoder's older overload: only to make a test image
        bitmap.Save(png);
#pragma warning restore CS0618
        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
        byte[] original = File.ReadAllBytes(png);
        var w = S611Open(folder);
        byte[]? picture = null;
        try
        {
            w.Pvm.CopyImage = b => { picture = b; return Task.CompletedTask; };
            var note = S611New(w, "圖片");
            S611Menu(w, NoteEditorView.Names.AddFirst, "image");
            Eq(-1, w.Pvm.InsertingImageAt, "插入圖片 at the top");
            True(Named<Control>(w.Page, NoteEditorView.Names.ImagePanel).IsVisible, "the pictures are listed");
            Eq(1, Named<ListBox>(w.Page, NoteEditorView.Names.ImageList).ItemCount, "only the picture, not the text file");
            S69Click(w.Page, NoteEditorView.Names.ImageCancel);
            True(!Named<Control>(w.Page, NoteEditorView.Names.ImagePanel).IsVisible && w.Pvm.NoteBlocks.Count == 1, "不插入圖片");
            S611Menu(w, NoteEditorView.Names.AddFirst, "image");
            S611PickImage(w);
            S69Click(w.Page, NoteEditorView.Names.ImageGo);
            Pump(() => w.Pvm.InsertingImageAt is null && !w.Pvm.Busy && S611Message(w) == w.Vm.T("projects.done.image"), 10);
            Eq(w.Vm.T("projects.done.image"), S611Message(w), "the page says so");
            Eq("image,paragraph", string.Join(",", w.Pvm.NoteBlocks.Select(b => b.Kind)), "a picture block at the top");
            Eq("wide", NoteEditing.Text(w.Pvm.NoteBlocks[0].Original!, "alt"), "no description typed: the file name");
            Pump(() => w.Pvm.NoteBlocks[0].Picture is not null, 10);
            Eq(ProjectsViewModel.PreviewWidth, w.Pvm.NoteBlocks[0].Picture!.PixelSize.Width, "shown 512 px wide");
            True(Named<Image>(w.Page, S611Row(0, "Picture")).Source is not null, "the picture is shown");
            Eq(Convert.ToHexString(original), Convert.ToHexString(File.ReadAllBytes(png)), "the file itself is not changed");
            S611Menu(w, S611Row(0, "Add"), "image");
            S611PickImage(w);
            S610Type(w.Page, NoteEditorView.Names.ImageAlt, "寬的圖");
            S69Click(w.Page, NoteEditorView.Names.ImageGo);
            Pump(() => w.Pvm.InsertingImageAt is null && !w.Pvm.Busy, 10);
            Eq("寬的圖", NoteEditing.Text(w.Pvm.NoteBlocks[1].Original!, "alt"), "the description typed");
            S69Click(w.Page, NoteEditorView.Names.Save);
            var stored = S611Stored(w, note.Id).Document.Blocks;
            Eq("image,image,paragraph", string.Join(",", stored.Select(b => b.Kind)), "stored");
            True(NoteEditing.Text(stored[0], "artifact_ref").StartsWith("artifact:", StringComparison.Ordinal), "as an artifact of the project");
            S69Click(w.Page, S611Row(0, "Copy"));
            Pump(() => picture is not null, 10);
            Eq(Convert.ToHexString(original), Convert.ToHexString(picture!), "a picture copies as the picture");
            Eq(w.Vm.T("projects.done.copied"), S611Message(w), "and says so");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T338 a conflict: 載入最新版 or 另存成新筆記 (E4 A)

    private static void T338NoteConflict()
    {
        var w = S611Open();
        try
        {
            var note = S611New(w, "衝突");
            S611Type(w, S611Row(0, "Text"), "我的");
            var other = w.Notes.SaveRevision(S69Me, note.Id, 1, new BlockDocument([NoteEditing.Paragraph(note.Document.Blocks[0], "別人的")]), "elsewhere").Value;
            S69Click(w.Page, NoteEditorView.Names.Save);
            Eq(NoteAsk.Conflict, w.Pvm.Ask, "儲存 from an old version: a conflict");
            Eq(other.Revision, w.Pvm.ConflictRevision, "the newer version");
            Eq(1, w.Pvm.ConflictChanges.Count, "one block changed there");
            True(S69Text(w.Page, NoteEditorView.Names.AskText).Contains(w.Vm.T("projects.note.change.changed"), StringComparison.Ordinal), "the page lists it");
            True(Named<Control>(w.Page, NoteEditorView.Names.ConflictReload).IsVisible && Named<Control>(w.Page, NoteEditorView.Names.ConflictCopy).IsVisible, "two answers");
            Eq("別人的", NoteEditing.Text(S611Stored(w, note.Id).Document.Blocks[0], "text"), "nothing overwritten");
            S69Click(w.Page, NoteEditorView.Names.ConflictCopy);
            Eq(w.Vm.T("projects.done.note_copy"), S611Message(w), "另存成新筆記");
            var copy = w.Pvm.OpenNote!;
            True(copy.Id != note.Id, "another note");
            Eq(string.Format(CultureInfo.InvariantCulture, w.Vm.T("projects.note.copy_title"), "衝突"), copy.Title, "its title");
            Eq("我的", NoteEditing.Text(S611Stored(w, copy.Id).Document.Blocks[0], "text"), "with my version");
            Eq("別人的", NoteEditing.Text(S611Stored(w, note.Id).Document.Blocks[0], "text"), "the other is as it was");
            True(!w.Pvm.NoteDirty && w.Pvm.Ask == NoteAsk.None, "nothing unsaved");

            S611Pick(w, "衝突");
            S611Type(w, S611Row(0, "Text"), "再改");
            w.Notes.SaveRevision(S69Me, note.Id, other.Revision, new BlockDocument([NoteEditing.Paragraph(other.Document.Blocks[0], "別人的二")]), "elsewhere");
            S69Click(w.Page, NoteEditorView.Names.Save);
            Eq(NoteAsk.Conflict, w.Pvm.Ask, "again");
            S69Click(w.Page, NoteEditorView.Names.ConflictReload);
            Eq(w.Vm.T("projects.done.note_reloaded"), S611Message(w), "載入最新版");
            Eq("別人的二", Named<TextBox>(w.Page, S611Row(0, "Text")).Text, "the newest is shown");
            Eq(3, w.Pvm.OpenNote!.Revision, "the newest version");
            True(!w.Pvm.NoteDirty, "my change dropped");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T339 unsaved changes: 儲存／放棄／取消, closing Leaf (E4 A)

    private static void T339NoteUnsaved()
    {
        var w = S611Open();
        try
        {
            var a = S611New(w, "甲篇");
            var b = S611New(w, "乙篇");
            S611Pick(w, "甲篇");
            S611Type(w, S611Row(0, "Text"), "甲的修改");
            S611Pick(w, "乙篇");
            Eq(NoteAsk.Unsaved, w.Pvm.Ask, "another note: asks first");
            Eq(a.Id, w.Pvm.OpenNote!.Id, "still on 甲篇");
            Eq(w.Vm.T("projects.note.ask.unsaved"), S69Text(w.Page, NoteEditorView.Names.AskText), "the question");
            S69Click(w.Page, NoteEditorView.Names.AskStay);
            True(w.Pvm.Ask == NoteAsk.None && w.Pvm.OpenNote!.Id == a.Id && w.Pvm.NoteDirty, "留在這篇筆記: nothing lost");
            Eq(w.Pvm.Content!.Notes.ToList().FindIndex(n => n.Id == a.Id), Named<ListBox>(w.Page, ProjectsPage.Names.Notes).SelectedIndex, "the list shows 甲篇 again");
            S611Pick(w, "乙篇");
            S69Click(w.Page, NoteEditorView.Names.AskDiscard);
            Eq(b.Id, w.Pvm.OpenNote!.Id, "放棄修改: 乙篇 opened");
            Eq("", NoteEditing.Text(S611Stored(w, a.Id).Document.Blocks[0], "text"), "甲篇 unchanged");
            S611Pick(w, "甲篇");
            S611Type(w, S611Row(0, "Text"), "存起來");
            S611Pick(w, "乙篇");
            S69Click(w.Page, NoteEditorView.Names.AskSave);
            Eq(b.Id, w.Pvm.OpenNote!.Id, "儲存後繼續: 乙篇 opened");
            Eq("存起來", NoteEditing.Text(S611Stored(w, a.Id).Document.Blocks[0], "text"), "甲篇 saved first");

            // closing Leaf with an unsaved block note asks; 取消 keeps the window and the change
            S611Type(w, S611Row(0, "Text"), "沒存");
            var shell = (ShellView)w.Window.Content!;
            var asked = new List<string>();
            shell.ConfirmClose = q => { asked.Add(q); return Task.FromResult(false); };
            w.Window.Close();
            Pump(() => asked.Count == 1, 5);
            Pump(() => true);
            Eq(w.Vm.T("projects.note.leave"), asked[0], "closing asks");
            True(w.Window.IsVisible && w.Pvm.NoteDirty, "cancelled: still open, the change kept");
            S69Click(w.Page, NoteEditorView.Names.Save);
            True(!w.Pvm.NoteDirty, "saved: closing would not ask");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T340 固定 and 改回暫存 (E5 A)

    private static void T340NotePin()
    {
        var w = S611Open();
        try
        {
            var note = S611New(w, "固定");
            True(Named<Control>(w.Page, NoteEditorView.Names.Pin).IsVisible && !Named<Control>(w.Page, NoteEditorView.Names.Unpin).IsVisible, "a temp note: 固定");
            S611Type(w, S611Row(0, "Text"), "改");
            True(!Named<Button>(w.Page, NoteEditorView.Names.Pin).IsEffectivelyEnabled, "not with unsaved changes");
            S69Click(w.Page, NoteEditorView.Names.Save);
            S69Click(w.Page, NoteEditorView.Names.Pin);
            Eq(w.Vm.T("projects.done.pinned"), S611Message(w), "the page says so");
            var pinned = S611Stored(w, note.Id);
            Eq(Lifecycle.Pinned, pinned.Lifecycle, "pinned");
            Eq(null, pinned.ExpiresAt, "no end");
            True(S69Text(w.Page, NoteEditorView.Names.Head).Contains(w.Vm.T("projects.note.life.pinned"), StringComparison.Ordinal), "the head says 固定");
            True(Named<Control>(w.Page, NoteEditorView.Names.Unpin).IsVisible && !Named<Control>(w.Page, NoteEditorView.Names.Pin).IsVisible, "now 改回暫存");
            S69Click(w.Page, NoteEditorView.Names.Unpin);
            Eq(w.Vm.T("projects.done.unpinned"), S611Message(w), "the page says so");
            var temp = S611Stored(w, note.Id);
            Eq(Lifecycle.Temp, temp.Lifecycle, "temp again");
            True(temp.ExpiresAt is { } end && Math.Abs((end - DateTimeOffset.UtcNow - TimeSpan.FromDays(NoteEditing.TempDays)).TotalHours) < 1, "30 days from now");
            True(S69Text(w.Page, NoteEditorView.Names.Head).Contains(w.Vm.T("projects.note.life.temp"), StringComparison.Ordinal), "the head says 暫存");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T341 歷史 and 還原 (E6 A)

    private static void T341NoteHistory()
    {
        var w = S611Open();
        try
        {
            var note = S611New(w, "歷史");
            S611Type(w, S611Row(0, "Text"), "二");
            S69Click(w.Page, NoteEditorView.Names.Save);
            S611Type(w, S611Row(0, "Text"), "三");
            S69Click(w.Page, NoteEditorView.Names.Save);
            S69Click(w.Page, NoteEditorView.Names.History);
            True(Named<Control>(w.Page, NoteEditorView.Names.SidePanel).IsVisible, "歷史 is shown");
            Eq(3, Named<ListBox>(w.Page, NoteEditorView.Names.SideList).ItemCount, "three versions");
            True(!Named<Control>(w.Page, NoteEditorView.Names.Restore).IsVisible, "nothing chosen: no 還原");
            Named<ListBox>(w.Page, NoteEditorView.Names.SideList).SelectedIndex = w.Pvm.NoteHistory!.ToList().FindIndex(r => r.Number == 2);
            Pump(() => w.Pvm.ViewingRevision == 2 && !w.Pvm.Busy, 10);
            True(S69Text(w.Page, NoteEditorView.Names.SideView).Contains("● ", StringComparison.Ordinal), "the block that differs is marked");
            True(S69Text(w.Page, NoteEditorView.Names.SideView).Contains("二", StringComparison.Ordinal), "version 2 is shown");
            S69Click(w.Page, NoteEditorView.Names.Restore);
            Eq(w.Vm.T("projects.done.restored"), S611Message(w), "還原 says so");
            var stored = S611Stored(w, note.Id);
            Eq(4, stored.Revision, "a new version");
            Eq("二", NoteEditing.Text(stored.Document.Blocks[0], "text"), "with version 2's content");
            Eq(4, w.Notes.ListRevisions(S69Me, note.Id).Value.Count, "no version removed");
            Eq("二", Named<TextBox>(w.Page, S611Row(0, "Text")).Text, "the editor shows it");
            True(!Named<Control>(w.Page, NoteEditorView.Names.SidePanel).IsVisible, "the history closed");
            S69Click(w.Page, NoteEditorView.Names.History);
            S69Click(w.Page, NoteEditorView.Names.CloseSide);
            True(!Named<Control>(w.Page, NoteEditorView.Names.SidePanel).IsVisible, "關閉歷史和提案");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T342 提案: accepted or rejected by a person (E6 A)

    private static void T342NoteProposals()
    {
        var w = S611Open();
        try
        {
            var note = S611New(w, "提案");
            S611Type(w, S611Row(0, "Text"), "原文");
            S69Click(w.Page, NoteEditorView.Names.Save);
            S69Click(w.Page, NoteEditorView.Names.Pin);
            var now = w.Pvm.OpenNote!;
            w.Notes.Propose(S69Worker, note.Id, now.Revision, new BlockDocument([NoteEditing.Paragraph(now.Document.Blocks[0], "AI 的修改")]));
            w.Notes.Propose(S69Worker, note.Id, now.Revision, new BlockDocument([NoteEditing.Paragraph(now.Document.Blocks[0], "另一個")]));
            S69Click(w.Page, NoteEditorView.Names.Proposals);
            Eq(2, Named<ListBox>(w.Page, NoteEditorView.Names.SideList).ItemCount, "two waiting");
            Eq("原文", Named<TextBox>(w.Page, S611Row(0, "Text")).Text, "the note is unchanged by proposals");
            Named<ListBox>(w.Page, NoteEditorView.Names.SideList).SelectedIndex = w.Pvm.NoteProposals!.ToList().FindIndex(p => NoteEditing.Text(p.Document.Blocks[0], "text") == "AI 的修改");
            Pump(() => w.Pvm.ViewingProposal is not null);
            True(S69Text(w.Page, NoteEditorView.Names.SideView).Contains("● ", StringComparison.Ordinal), "the changed block is marked");
            True(Named<Control>(w.Page, NoteEditorView.Names.Accept).IsVisible && Named<Control>(w.Page, NoteEditorView.Names.RejectProposal).IsVisible, "接受 and 拒絕");
            S69Click(w.Page, NoteEditorView.Names.Accept);
            Eq(w.Vm.T("projects.done.accepted"), S611Message(w), "接受 says so");
            var stored = S611Stored(w, note.Id);
            Eq(now.Revision + 1, stored.Revision, "a new version");
            Eq("AI 的修改", NoteEditing.Text(stored.Document.Blocks[0], "text"), "with the proposal");
            var last = w.Notes.ListRevisions(S69Me, note.Id).Value[^1];
            Eq("worker-1", last.ProposedBy, "who proposed is recorded");
            Eq("local-user", last.AuthorId, "the person is the author");
            Eq("AI 的修改", Named<TextBox>(w.Page, S611Row(0, "Text")).Text, "the editor shows it");
            S69Click(w.Page, NoteEditorView.Names.Proposals);
            Eq(1, Named<ListBox>(w.Page, NoteEditorView.Names.SideList).ItemCount, "one still waiting");
            Named<ListBox>(w.Page, NoteEditorView.Names.SideList).SelectedIndex = 0;
            Pump(() => w.Pvm.ViewingProposal is not null);
            S69Click(w.Page, NoteEditorView.Names.RejectProposal);
            Eq(w.Vm.T("projects.done.rejected_proposal"), S611Message(w), "拒絕 says so");
            Eq(0, w.Pvm.NoteProposals!.Count, "none waiting");
            Eq(w.Vm.T("projects.note.proposals.none"), AutomationProperties.GetName(Named<ListBox>(w.Page, NoteEditorView.Names.SideList).ItemsSource!.Cast<ListBoxItem>().Single()),
                "the page says so");
            Eq(stored.Revision, S611Stored(w, note.Id).Revision, "rejecting changes nothing");
        }
        finally { S611Close(w); }
    }
}
