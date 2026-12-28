extern alias leafcore;

using Avalonia.Controls;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Projects;
using leafcore::Leaf.Blocks;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.17 T387-T394 (spec _handoff/S6_17_OFFICE_IMPORT_SPEC_zh_TW.md O1-O9): 插入檔案… with the Word, Excel and
/// PowerPoint files Office 16 made (tests/fixtures/office), in the 專案 page's note editor.</summary>
internal static partial class Program
{
    private static string S617Zh(string key) => ShellText.Get(ShellText.Zh, key);

    /// <summary>The editor with a new note open; the folder in 檔案 holds the three Office test files and a .docm.</summary>
    private static S611World S617Open()
    {
        string folder = NewDir("s617-files");
        foreach (string name in new[] { "sample.docx", "sample.xlsx", "sample.pptx" })
            File.Copy(Path.Combine(_repo, "tests", "fixtures", "office", name), Path.Combine(folder, name));
        File.Copy(Path.Combine(_repo, "tests", "fixtures", "office", "sample.docx"), Path.Combine(folder, "macro.docm"));
        var w = S611Open(folder);
        S611New(w, "Office");
        return w;
    }

    private static string S617Summary(S611World w) => S69Text(w.Page, NoteEditorView.Names.ImportSummary);

    // ------------------------------------------------------------------ T387 the list (O1, O6 A)

    private static void T387OfficeList()
    {
        var w = S617Open();
        try
        {
            S611Menu(w, NoteEditorView.Names.AddFirst, "file");
            Eq("sample.docx,sample.pptx,sample.xlsx", string.Join(",", w.Pvm.ImportFiles.Select(f => f.Name).Order(StringComparer.Ordinal)),
                "Word, Excel and PowerPoint are offered; the macro-enabled .docm is not");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T388 Word (O3, O8 A)

    private static void T388OfficeWord()
    {
        var w = S617Open();
        try
        {
            S616Pick(w, "sample.docx");
            string summary = S617Summary(w);
            True(summary.Contains("1 張圖片", StringComparison.Ordinal) && summary.Contains("1 個表格", StringComparison.Ordinal), "pictures and the table: " + summary);
            True(summary.Contains(S617Zh("projects.import.note.equations_skipped").Split('{')[0], StringComparison.Ordinal), "the equation is said not converted: " + summary);
            True(!Named<Control>(w.Page, NoteEditorView.Names.ImportSheet).IsVisible, "no sheet choice for Word");
            S616Insert(w);
            True(w.Pvm.NoteBlocks.Any(b => b.Kind == "heading" && b.Text == "報告標題"), "the heading");
            int picture = w.Pvm.NoteBlocks.FindIndex(b => b.Kind == "image");
            True(picture >= 0, "a picture block");
            Pump(() => w.Pvm.NoteBlocks[picture].Picture is not null || w.Pvm.NoteBlocks[picture].PictureError is not null, 10);
            True(w.Pvm.NoteBlocks[picture].Picture is not null, "the Word picture is shown: " + w.Pvm.NoteBlocks[picture].PictureError);
            S69Click(w.Page, NoteEditorView.Names.Save);
            Pump(() => !w.Pvm.NoteDirty);
            True(S611Stored(w, w.Pvm.OpenNote!.Id).Document.Blocks.Any(b => b.Kind == "table"), "saved with the table");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T389 Excel and its sheets (O4, O8 A)

    private static void T389OfficeExcel()
    {
        var w = S617Open();
        string? copied = null;
        try
        {
            w.Pvm.CopyText = t => { copied = t; return Task.CompletedTask; };
            S616Pick(w, "sample.xlsx");
            var sheet = Named<ComboBox>(w.Page, NoteEditorView.Names.ImportSheet);
            True(sheet.IsVisible, "a sheet choice");
            Eq(2, sheet.ItemCount, "two sheets");
            Eq(0, sheet.SelectedIndex, "the first");
            True(S617Summary(w).Contains(S617Zh("projects.import.note.formulas_cached").Split('{')[0], StringComparison.Ordinal), "formulas are said cached");
            sheet.SelectedIndex = 1;
            Pump(() => w.Pvm.ImportShown is { Sheet: 1 } && !w.Pvm.Busy, 10);
            S616Insert(w);
            var table = w.Pvm.NoteBlocks[0];
            Eq("table", table.Kind, "the second sheet's table");
            Eq("名稱|說明", string.Join("|", table.Columns), "its header");
            S69Click(w.Page, S611Row(0, "Copy"));
            Eq("名稱\t說明\r\n甲\t第二個工作表\r\n", copied, "copied as TSV for Excel");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T390 PowerPoint (O5 A)

    private static void T390OfficePowerPoint()
    {
        var w = S617Open();
        try
        {
            S616Pick(w, "sample.pptx");
            True(S617Summary(w).Contains("1 張圖片", StringComparison.Ordinal), "its picture");
            S616Insert(w);
            var headings = w.Pvm.NoteBlocks.Where(b => b.Kind == "heading").Select(b => b.Text).ToList();
            Eq(4, headings.Count, "a heading a slide");
            True(headings[0].StartsWith("第 1 張", StringComparison.Ordinal) && headings[0].Contains("簡報標題", StringComparison.Ordinal), "slide 1: " + headings[0]);
            True(w.Pvm.NoteBlocks.Any(b => b.Kind == "quote" && b.Text.Contains("記得說明顏色", StringComparison.Ordinal)), "the speaker notes as a quote");
            True(w.Pvm.NoteBlocks.Any(b => b.Kind == "table"), "the slide table");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T391 the file and its pictures are artifacts (O3 A)

    private static void T391OfficeArtifacts()
    {
        var w = S617Open();
        try
        {
            S616Pick(w, "sample.docx");
            S616Insert(w);
            Pump(() => w.Pvm.Content?.Artifacts.Count == 2 && !w.Pvm.Busy, 10);
            var names = w.Pvm.Content!.Artifacts.Select(a => a.MediaType).Order(StringComparer.Ordinal).ToList();
            Eq("application/vnd.openxmlformats-officedocument.wordprocessingml.document,image/png", string.Join(",", names), "the Word file and its picture");
            True(w.Pvm.HasProvenance(0), "the blocks have 來源");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T392 復原 takes the whole file back

    private static void T392OfficeUndo()
    {
        var w = S617Open();
        try
        {
            S616Pick(w, "sample.pptx");
            S616Insert(w);
            True(w.Pvm.NoteBlocks.Count > 5, "the slides are in");
            S69Click(w.Page, NoteEditorView.Names.Undo);
            Eq(1, w.Pvm.NoteBlocks.Count, "one 復原 step");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T393 a sheet change reads again, a bad file says why

    private static void T393OfficeSheetAndBad()
    {
        string folder = NewDir("s617-bad");
        File.WriteAllBytes(Path.Combine(folder, "locked.docx"), [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0, 0, 0]);
        File.WriteAllText(Path.Combine(folder, "notzip.xlsx"), "not a zip");
        var w = S611Open(folder);
        try
        {
            S611New(w, "Bad");
            S616Pick(w, "locked.docx");
            Eq(null, w.Pvm.ImportShown, "a password-protected file is not shown");
            True(S611Message(w).Length > 0, "says why: " + S611Message(w));
            Named<ListBox>(w.Page, NoteEditorView.Names.ImportList).SelectedItem = w.Pvm.ImportFiles.First(f => f.Name == "notzip.xlsx");
            Pump(() => !w.Pvm.Busy, 10);
            Eq(null, w.Pvm.ImportShown, "not an Office file");
            True(!Named<Button>(w.Page, NoteEditorView.Names.ImportGo).IsEnabled, "nothing to insert");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T394 English, and the source scan

    private static void T394OfficeEnglishAndSource()
    {
        foreach (string key in new[] { "projects.import.images", "projects.import.sheet", "projects.import.empty_sheet", "projects.import.note.tracked_changes",
                     "projects.import.note.equations_skipped", "projects.import.note.formulas_cached", "projects.import.note.charts_skipped", "projects.import.note.vector_images_skipped" })
        {
            string zh = ShellText.Get(ShellText.Zh, key), en = ShellText.Get(ShellText.En, key);
            True(zh != key && en != key && zh != en, "both languages: " + key);
        }
        string ui = File.ReadAllText(Path.Combine(_repo, "app", "Dsp.UI", "Projects", "ProjectsViewModel.Import.cs"));
        foreach (string word in new[] { "Http" + "Client", "Process" + ".Start", "File.", "FileStream", "ZipFile", "ZipArchive" })
            True(!ui.Contains(word, StringComparison.Ordinal), "the page opens no file itself (" + word + ")");
        True(ui.Contains("await Call(() => s.Notes.PrepareImport(", StringComparison.Ordinal), "the file is read off the UI thread");
    }
}
