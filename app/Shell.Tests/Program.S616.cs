extern alias leafcore;

using System.Text;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Projects;
using leafcore::Leaf.Blocks;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.16 T379-T386 (spec _handoff/S6_16_FILE_IMPORT_SPEC_zh_TW.md U1-U10): 插入檔案… in the 專案 page's note
/// editor: Markdown, CSV, text, SVG and WebP files of the folder open in 檔案, shown first, then put in.</summary>
internal static partial class Program
{
    private const string S616Svg = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\" height=\"10\"><rect width=\"10\" height=\"10\" fill=\"#3a3\"/></svg>";

    /// <summary>A 1x1 WebP (lossless).</summary>
    private static readonly byte[] S616Webp = Convert.FromBase64String("UklGRhoAAABXRUJQVlA4TA0AAAAvAAAAEAcQERGIiP4HAA==");

    private static string S616Zh(string key) => ShellText.Get(ShellText.Zh, key);

    /// <summary>The editor with a new note open, the folder holding the first-round files listed in 檔案.</summary>
    private static S611World S616Open()
    {
        string folder = NewDir("s616-files");
        File.WriteAllText(Path.Combine(folder, "notes.md"), "# 標題\n\n第一段\n\n- 甲\n- 乙\n\n| a | b |\n|---|---|\n| 1 | 2 |\n");
        File.WriteAllText(Path.Combine(folder, "table.csv"), "品名,數量\n筆,2\n\"紙, A4\",500\n");
        File.WriteAllText(Path.Combine(folder, "plain.txt"), "一\n\n二");
        File.WriteAllBytes(Path.Combine(folder, "big5.txt"), [0xA4, 0xA4, 0xA4, 0xE5]);
        File.WriteAllText(Path.Combine(folder, "ok.svg"), S616Svg);
        File.WriteAllText(Path.Combine(folder, "bad.svg"), "<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>");
        File.WriteAllBytes(Path.Combine(folder, "pic.webp"), S616Webp);
        File.WriteAllText(Path.Combine(folder, "report.odt"), "x");   // S6.17: .docx is offered now; .odt is not
        var w = S611Open(folder);
        S611New(w, "匯入");
        return w;
    }

    /// <summary>插入檔案… after block <paramref name="after"/> (-1 = at the top) and picks <paramref name="name"/>.</summary>
    private static void S616Pick(S611World w, string name, int after = -1)
    {
        S611Menu(w, after < 0 ? NoteEditorView.Names.AddFirst : S611Row(after, "Add"), "file");
        Pump(() => w.Pvm.ImportingAt is not null);
        var list = Named<ListBox>(w.Page, NoteEditorView.Names.ImportList);
        Pump(() => list.ItemCount > 0, 10);
        list.SelectedItem = w.Pvm.ImportFiles.First(f => f.Name == name);
        Pump(() => (w.Pvm.ImportShown?.File.Name == name || w.Pvm.Message.Length > 0) && !w.Pvm.Busy, 10);
    }

    private static void S616Insert(S611World w)
    {
        S69Click(w.Page, NoteEditorView.Names.ImportGo);
        Pump(() => w.Pvm.ImportingAt is null && !w.Pvm.Busy);
    }

    // ------------------------------------------------------------------ T379 the menu and the list (U1, U9 A)

    private static void T379ImportList()
    {
        var w = S616Open();
        try
        {
            S611Menu(w, NoteEditorView.Names.AddFirst, "file");
            True(Named<Control>(w.Page, NoteEditorView.Names.ImportPanel).IsVisible, "插入檔案… lists the files");
            Eq("bad.svg,big5.txt,notes.md,ok.svg,pic.webp,plain.txt,table.csv",
                string.Join(",", w.Pvm.ImportFiles.Select(f => f.Name).Order(StringComparer.Ordinal)), "the first-round files, not the .odt file");
            True(!Named<Button>(w.Page, NoteEditorView.Names.ImportGo).IsEnabled, "nothing to insert before a file is picked");
            S69Click(w.Page, NoteEditorView.Names.ImportCancel);
            True(!Named<Control>(w.Page, NoteEditorView.Names.ImportPanel).IsVisible && w.Pvm.NoteBlocks.Count == 1, "取消 puts nothing in");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T380 Markdown, shown first (U5, U9 A)

    private static void T380ImportMarkdown()
    {
        var w = S616Open();
        try
        {
            S616Pick(w, "notes.md");
            string summary = S69Text(w.Page, NoteEditorView.Names.ImportSummary);
            True(summary.Contains("1 個標題", StringComparison.Ordinal) && summary.Contains("1 個段落", StringComparison.Ordinal)
                 && summary.Contains("1 個清單", StringComparison.Ordinal) && summary.Contains("1 個表格", StringComparison.Ordinal), "what it becomes: " + summary);
            Eq(1, w.Pvm.NoteBlocks.Count, "nothing in before 插入");
            S616Insert(w);
            Eq(string.Format(System.Globalization.CultureInfo.InvariantCulture, S616Zh("projects.done.imported"), 4), w.Pvm.Message, "inserted; saved with 儲存");
            Eq("heading,paragraph,list,table,paragraph", string.Join(",", w.Pvm.NoteBlocks.Select(b => b.Kind)), "at the top, before the empty paragraph");
            True(w.Pvm.NoteDirty, "not saved yet");
            S69Click(w.Page, NoteEditorView.Names.Save);
            Pump(() => !w.Pvm.NoteDirty);
            var stored = S611Stored(w, w.Pvm.OpenNote!.Id);
            Eq("標題", NoteEditing.Text(stored.Document.Blocks[0], "text"), "stored");
            True(stored.Document.Blocks.Take(4).All(b => b.ProvenanceRefs is [var a] && a.StartsWith("artifact:", StringComparison.Ordinal)), "each names the file's artifact");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T381 CSV, copied as TSV (U6 A, NOTE-02)

    private static void T381ImportCsv()
    {
        var w = S616Open();
        string? copied = null;
        try
        {
            w.Pvm.CopyText = t => { copied = t; return Task.CompletedTask; };
            S616Pick(w, "table.csv");
            True(S69Text(w.Page, NoteEditorView.Names.ImportSummary).Contains("1 個表格", StringComparison.Ordinal), "one table");
            S616Insert(w);
            var table = w.Pvm.NoteBlocks[0];
            Eq("table", table.Kind, "a table");
            Eq("品名|數量", string.Join("|", table.Columns), "the header row is the column names");
            Eq("紙, A4", table.Cells[1][0], "a quoted comma stays in its cell");
            S69Click(w.Page, S611Row(0, "Copy"));
            Eq("品名\t數量\r\n筆\t2\r\n紙, A4\t500\r\n", copied, "copied as TSV for Excel");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T382 text, and not UTF-8 (U3, U4 A)

    private static void T382ImportText()
    {
        var w = S616Open();
        try
        {
            S616Pick(w, "big5.txt");
            Eq(null, w.Pvm.ImportShown, "not shown");
            True(S611Message(w).Length > 0, "says why: " + S611Message(w));
            True(!Named<Button>(w.Page, NoteEditorView.Names.ImportGo).IsEnabled, "nothing to insert");
            Named<ListBox>(w.Page, NoteEditorView.Names.ImportList).SelectedItem = w.Pvm.ImportFiles.First(f => f.Name == "plain.txt");
            Pump(() => w.Pvm.ImportShown?.File.Name == "plain.txt" && !w.Pvm.Busy, 10);
            True(S69Text(w.Page, NoteEditorView.Names.ImportSummary).Contains("2 個段落", StringComparison.Ordinal), "two paragraphs");
            S616Insert(w);
            Eq("一|二|", string.Join("|", w.Pvm.NoteBlocks.Select(b => b.Text)), "one paragraph a part");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T383 SVG (U7 A)

    private static void T383ImportSvg()
    {
        var w = S616Open();
        string? copied = null;
        try
        {
            w.Pvm.CopyText = t => { copied = t; return Task.CompletedTask; };
            S616Pick(w, "bad.svg");
            Eq(null, w.Pvm.ImportShown, "an SVG with a script is not put in");
            True(S611Message(w).Length > 0, "says why");
            Named<ListBox>(w.Page, NoteEditorView.Names.ImportList).SelectedItem = w.Pvm.ImportFiles.First(f => f.Name == "ok.svg");
            Pump(() => w.Pvm.ImportShown?.File.Name == "ok.svg" && !w.Pvm.Busy, 10);
            Eq(S616Zh("projects.import.svg"), S69Text(w.Page, NoteEditorView.Names.ImportSummary), "an SVG block, no preview yet");
            True(Named<Control>(w.Page, NoteEditorView.Names.ImportAlt).IsVisible, "with a description");
            Named<TextBox>(w.Page, NoteEditorView.Names.ImportAlt).Text = "綠色方塊";
            S616Insert(w);
            Eq("svg", w.Pvm.NoteBlocks[0].Kind, "an SVG block");
            True(S69Text(w.Page, S611Row(0, "Text")).Contains("綠色方塊", StringComparison.Ordinal), "shows its description");
            // the user agreed to the SVG package (2026-12-02): the picture is drawn (Svg.Skia), green as in the file
            Pump(() => w.Pvm.NoteBlocks[0].Picture is not null || w.Pvm.NoteBlocks[0].PictureError is not null, 10);
            var drawn = w.Pvm.NoteBlocks[0].Picture;
            True(drawn is not null, "the SVG is drawn: " + w.Pvm.NoteBlocks[0].PictureError);
            True(Named<Image>(w.Page, S611Row(0, "Picture")).Source is not null, "and shown");
            using (var copy = new Avalonia.Media.Imaging.WriteableBitmap(drawn!.PixelSize, drawn.Dpi, Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul))
            {
                using var fb = copy.Lock();
                drawn.CopyPixels(new Avalonia.PixelRect(0, 0, drawn.PixelSize.Width, drawn.PixelSize.Height), fb.Address, fb.RowBytes * drawn.PixelSize.Height, fb.RowBytes);
                var px = new byte[4];
                System.Runtime.InteropServices.Marshal.Copy(fb.Address + fb.RowBytes * (drawn.PixelSize.Height / 2) + 4 * (drawn.PixelSize.Width / 2), px, 0, 4);
                True(px[1] > 0x90 && px[0] < 0x60 && px[2] < 0x60, "the middle is green (BGRA " + Convert.ToHexString(px) + ")");
            }
            S611Menu(w, S611Row(0, "CopyAs"), leafcore::Leaf.Blocks.CopyFormat.SvgSource);
            Pump(() => copied is not null, 10);
            Eq(S616Svg, copied, "複製為 SVG 原始碼");
            S69Click(w.Page, NoteEditorView.Names.Save);
            Pump(() => !w.Pvm.NoteDirty);
            Eq("svg", S611Stored(w, w.Pvm.OpenNote!.Id).Document.Blocks[0].Kind, "saved");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T384 WebP (U8 A)

    private static void T384ImportWebp()
    {
        var w = S616Open();
        try
        {
            S616Pick(w, "pic.webp");
            Eq(S616Zh("projects.import.image"), S69Text(w.Page, NoteEditorView.Names.ImportSummary), "a picture");
            S616Insert(w);
            Eq("image", w.Pvm.NoteBlocks[0].Kind, "a picture block");
            Pump(() => w.Pvm.NoteBlocks[0].Picture is not null || w.Pvm.NoteBlocks[0].PictureError is not null, 10);
            True(w.Pvm.NoteBlocks[0].Picture is not null, "the WebP picture is shown: " + w.Pvm.NoteBlocks[0].PictureError);
            S611Menu(w, NoteEditorView.Names.AddFirst, "image");
            True(w.Pvm.ImageFiles.Any(f => f.Name == "pic.webp"), "插入圖片 offers WebP too");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T385 復原 takes it back

    private static void T385ImportUndo()
    {
        var w = S616Open();
        try
        {
            S616Pick(w, "notes.md");
            S616Insert(w);
            Eq(5, w.Pvm.NoteBlocks.Count, "four blocks put in");
            S69Click(w.Page, NoteEditorView.Names.Undo);
            Eq(1, w.Pvm.NoteBlocks.Count, "復原 takes the whole insert back in one step");
            S616Pick(w, "notes.md", after: 0);
            S616Insert(w);
            Eq("paragraph,heading,paragraph,list,table", string.Join(",", w.Pvm.NoteBlocks.Select(b => b.Kind)), "after the chosen block");
        }
        finally { S611Close(w); }
    }

    // ------------------------------------------------------------------ T386 English, and the source scan

    private static void T386EnglishAndSource()
    {
        foreach (string key in new[] { "projects.import.menu", "projects.import.go", "projects.import.will", "projects.import.svg", "projects.import.svg_block",
                     "projects.need.import_folder", "projects.done.imported", "projects.import.note.rows_cut" })
        {
            string zh = ShellText.Get(ShellText.Zh, key), en = ShellText.Get(ShellText.En, key);
            True(zh != key && en != key && zh != en, "both languages: " + key);
        }
        string ui = File.ReadAllText(Path.Combine(_repo, "app", "Dsp.UI", "Projects", "ProjectsViewModel.Import.cs"));
        foreach (string word in new[] { ".Submit(", ".RunNode(", "Http" + "Client", "Process" + ".Start", "File.", "FileStream" })
            True(!ui.Contains(word, StringComparison.Ordinal), "the page reads no file itself (" + word + ")");
        True(ui.Contains("await Call(() => s.Notes.PrepareImport(", StringComparison.Ordinal), "the file is read off the UI thread");
    }
}
