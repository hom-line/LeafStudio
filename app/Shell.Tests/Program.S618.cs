extern alias leafcore;

using Avalonia.Controls;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Projects;
using leafcore::Leaf.Registry;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.18 T395-T400 (spec _handoff/S6_18_OFFICE_EXPORT_SPEC_zh_TW.md V1, V4, V8 A): 匯出… as Word and Excel in the
/// 專案 page's note editor, done by the page's local worker, read back with S6.17's OfficeImport.</summary>
internal static partial class Program
{
    /// <summary>An approved extraction put into a new note, a read_write folder registered, 匯出… open.</summary>
    private static (S614World W, string Out) S618Open()
    {
        var w = S614Open();
        S614Approved(w);
        S614Insert(w);
        string outDir = NewDir("s618-out");
        w.Seed.Reg.RegisterRoot(S69Me, w.P.Id, outDir, RootAccess.ReadWrite);
        S69Click(w.Page, ExtractPanels.Names.Export);
        Pump(() => w.Pvm.ExtractAsking == ExtractAsk.Export);
        return (w, outDir);
    }

    private static ComboBoxItem S618Format(S614World w, string format) =>
        Named<ComboBox>(w.Page, ExtractPanels.Names.ExportFormat).Items.Cast<ComboBoxItem>().Single(i => (string)i.Tag! == format);

    private static string S618Export(S614World w, string format)
    {
        Named<ComboBox>(w.Page, ExtractPanels.Names.ExportFormat).SelectedItem = S618Format(w, format);
        S69Click(w.Page, ExtractPanels.Names.ExportGo);
        Pump(() => w.Pvm.Exported?.FullPath is { } p && p.EndsWith("." + format, StringComparison.Ordinal), 60);
        return w.Pvm.Exported!.FullPath!;
    }

    // ------------------------------------------------------------------ T395 the formats (V1, V8 A)

    private static void T395ExportFormats()
    {
        var (w, _) = S618Open();
        try
        {
            var names = Named<ComboBox>(w.Page, ExtractPanels.Names.ExportFormat).Items.Cast<ComboBoxItem>().Select(i => (string)i.Tag!).ToList();
            Eq("markdown,html,plain,docx,xlsx", string.Join(",", names), "Word and Excel are offered");
            Eq(ShellText.Get(ShellText.Zh, "projects.export.format.docx"), S618Format(w, "docx").Content as string, "named in words");
        }
        finally { S614Close(w); }
    }

    // ------------------------------------------------------------------ T396 Word (V3 A)

    private static void T396ExportWord()
    {
        var (w, outDir) = S618Open();
        try
        {
            string file = S618Export(w, "docx");
            Eq(outDir, Path.GetDirectoryName(file), "in the chosen folder");
            Eq("report.docx", Path.GetFileName(file), "named after the note");
            var back = OfficeImport.Docx(File.ReadAllBytes(file));
            True(back.Ok, "a Word file that reads back: " + back.Failure);
            True(back.Value.Blocks.Any(b => b.Kind == "heading" && NoteEditing.Text(b, "text") == "第 1 頁"), "the page heading");
            True(back.Value.Blocks.Any(b => b.Kind == "paragraph" && NoteEditing.Text(b, "text").Contains("Leaf page one", StringComparison.Ordinal)), "the text");
            Eq(w.Pvm.Exported!.Sha256, Sha(file).ToLowerInvariant(), "the file is the artifact (ART-03)");
        }
        finally { S614Close(w); }
    }

    // ------------------------------------------------------------------ T397 Excel without a table (V4, V8 A)

    private static void T397ExportExcelNeedsTable()
    {
        var (w, _) = S618Open();
        try
        {
            True(!S618Format(w, "xlsx").IsEnabled, "Excel cannot be chosen: the note has no table");
            True(Named<Control>(w.Page, ExtractPanels.Names.ExportExcelWhy).IsVisible, "says why");
            Eq(ShellText.Get(ShellText.Zh, "projects.export.no_tables"), S69Text(w.Page, ExtractPanels.Names.ExportExcelWhy), "the words");
        }
        finally { S614Close(w); }
    }

    // ------------------------------------------------------------------ T398 Excel with a table (V4 A)

    private static void T398ExportExcel()
    {
        var w = S614Open();
        try
        {
            S614Approved(w);
            S614Insert(w);
            w.Pvm.AddBlock(-1, "table");
            Pump(() => !w.Pvm.Busy);
            w.Pvm.NoteBlocks[0].Columns = ["品名", "數量"];
            w.Pvm.NoteBlocks[0].Cells = [["筆", "2"], ["紙, A4", "500"]];
            w.Pvm.Touched(w.Pvm.NoteBlocks[0]);
            S69Click(w.Page, NoteEditorView.Names.Save);
            Pump(() => !w.Pvm.NoteDirty && !w.Pvm.Busy);
            w.Seed.Reg.RegisterRoot(S69Me, w.P.Id, NewDir("s618-xlsx"), RootAccess.ReadWrite);
            S69Click(w.Page, ExtractPanels.Names.Export);
            Pump(() => w.Pvm.ExtractAsking == ExtractAsk.Export);
            True(S618Format(w, "xlsx").IsEnabled, "Excel can be chosen now");
            True(!Named<Control>(w.Page, ExtractPanels.Names.ExportExcelWhy).IsVisible, "no reason shown");
            string file = S618Export(w, "xlsx");
            byte[] bytes = File.ReadAllBytes(file);
            Eq(1, OfficeImport.XlsxSheets(bytes).Value.Count, "one sheet for the one table");
            var table = OfficeImport.Xlsx(bytes, 0).Value.Blocks.Single();
            Eq("紙, A4", table.Data["rows"]![1]![0]!.GetValue<string>(), "the cells");
            Eq("500", table.Data["rows"]![1]![1]!.GetValue<string>(), "a number reads back");
        }
        finally { S614Close(w); }
    }

    // ------------------------------------------------------------------ T399 a second export is a new file

    private static void T399ExportNewFile()
    {
        var (w, outDir) = S618Open();
        try
        {
            string first = S618Export(w, "docx");
            string sha = Sha(first);
            S69Click(w.Page, ExtractPanels.Names.Export);
            Pump(() => w.Pvm.ExtractAsking == ExtractAsk.Export);
            Named<ComboBox>(w.Page, ExtractPanels.Names.ExportFormat).SelectedItem = S618Format(w, "docx");
            S69Click(w.Page, ExtractPanels.Names.ExportGo);
            Pump(() => w.Pvm.Exported?.FullPath is { } p && p != first && p.EndsWith(".docx", StringComparison.Ordinal), 60);
            Eq("report (2).docx", Path.GetFileName(w.Pvm.Exported!.FullPath!), "a new file next to the first");
            Eq(sha, Sha(first), "the first is untouched");
            Eq(sha, Sha(w.Pvm.Exported.FullPath!), "the same note gives the same Word file");
            Eq(2, Directory.GetFiles(outDir).Length, "two files");
        }
        finally { S614Close(w); }
    }

    // ------------------------------------------------------------------ T400 English, and the source scan

    private static void T400ExportEnglishAndSource()
    {
        foreach (string key in new[] { "projects.export.format.docx", "projects.export.format.xlsx", "projects.export.no_tables" })
        {
            string zh = ShellText.Get(ShellText.Zh, key), en = ShellText.Get(ShellText.En, key);
            True(zh != key && en != key && zh != en, "both languages: " + key);
        }
        string ui = File.ReadAllText(Path.Combine(_repo, "app", "Dsp.UI", "Projects", "ExtractPanels.cs"));
        foreach (string word in new[] { "File.Write", "File.Delete", "FileStream", "ZipArchive", "Http" + "Client", "Process" + ".Start" })
            True(!ui.Contains(word, StringComparison.Ordinal), "the page writes no file itself (" + word + ")");
    }
}
