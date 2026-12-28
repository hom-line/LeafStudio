using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Tools;

namespace Leaf.Workspace.Tests;

/// <summary>S6.18 WS85-WS86 (spec V4, V5, V8 A): 匯出… as Word and Excel through the workflow (note-export 1.1.0 with the
/// note's pictures as inputs, then artifact-export), read back with S6.17's OfficeImport.</summary>
internal static partial class Program
{
    /// <summary>Runs an export of <paramref name="note"/> to the end and returns the file.</summary>
    private static string ExportToEnd(WorkspaceService s, Driver driver, ProjectId project, NoteId note, string format, RootInfo rw)
    {
        var run = Ok(s.Extraction.ExportNote(note, format, rw.Id), "export " + format);
        for (int i = 0; i < 3; i++)
        {
            driver.RunAll(project);
            Ok(s.Extraction.Continue(run.Id), "continue");
        }
        var r = Ok(s.Extraction.ExportResult(run.Id), "result");
        Eq("completed", r.Run.State, format + " export completed");
        Eq(r.Sha256, Sha(r.FullPath!), "the file is the artifact (ART-03)");
        return r.FullPath!;
    }

    private static void WS85ExportWord()
    {
        var (s, _) = OpenWithOcr();
        using var service = s;
        var (project, _, _, _) = E2EProject(s);
        string pictures = NewDir("pictures");
        File.WriteAllBytes(Path.Combine(pictures, "dot.png"), TinyPng);
        var picRoot = Ok(s.AddFolder(project, pictures), "picture folder");
        var art = Ok(s.Notes.InsertImage(project, picRoot.Id, Ok(s.Files(picRoot.Id), "list").Entries.Single()), "a picture artifact");
        var other = Ok(s.Notes.Create(project, "附錄", [NoteEditing.Paragraph(null, "附錄內容")]), "a note linked to");
        var report = Ok(s.Notes.Create(project, "報告", [NoteEditing.Heading(null, "標題", 1), NoteEditing.Paragraph(null, "見附錄"),
            NoteEditing.Image(art.Id, "一個點"), NoteEditing.Table(null, ["品名", "數量"], [["筆", "2"]])]), "the report");
        var saved = Ok(s.Notes.Open(report.Id), "open");
        var linked = NoteEditing.WithLinks(saved.Document.Blocks[1], "見附錄", [new TextLink(1, 3, other.Id)]);
        Ok(s.Notes.Save(report.Id, saved.Revision, [saved.Document.Blocks[0], linked, .. saved.Document.Blocks.Skip(2)]), "with a link");

        var rw = Ok(s.AddFolder(project, NewDir("office-out"), RootAccess.ReadWrite), "a read_write folder");
        using var driver = new Driver(s);
        string docx = ExportToEnd(s, driver, project, report.Id, "docx", rw);
        Eq("報告.docx", Path.GetFileName(docx), "named after the note");
        var back = Ok(OfficeImport.Docx(File.ReadAllBytes(docx)), "Word reads back");
        True(back.Blocks.Any(b => b.Kind == "heading" && NoteEditing.Text(b, "text") == "標題"), "the heading");
        Eq(1, back.Images.Count, "the picture went in (V5 A)");
        Eq("image/png", back.Images[0].MediaType, "as the PNG");
        True(back.Blocks.Any(b => b.Kind == "table"), "the table");
        using (var zip = new System.IO.Compression.ZipArchive(File.OpenRead(docx)))
        {
            using var rels = new StreamReader(zip.GetEntry("word/_rels/document.xml.rels")!.Open());
            True(rels.ReadToEnd().Contains("Target=\"附錄.docx\"", StringComparison.Ordinal), "the link points at the other note's Word file");
        }
    }

    private static void WS86ExportExcel()
    {
        var (s, _) = OpenWithOcr();
        using var service = s;
        var (project, _, _, _) = E2EProject(s);
        var rw = Ok(s.AddFolder(project, NewDir("excel-out"), RootAccess.ReadWrite), "a read_write folder");
        var plain = Ok(s.Notes.Create(project, "沒有表", [NoteEditing.Paragraph(null, "x")]), "no table");
        True(!Extraction.HasTable(plain.Document), "no table (V4 A)");
        Code(LeafErrors.ArtifactFormat, s.Extraction.ExportNote(plain.Id, "xlsx", rw.Id), "Excel needs a table", "no_tables");

        var sales = Ok(s.Notes.Create(project, "銷售", [NoteEditing.Heading(null, "十二月", 2),
            NoteEditing.Table(null, ["品名", "數量", "日期"], [["筆", "2", "2026-12-03"], ["紙, A4", "500", "2026-12-04"]]),
            NoteEditing.Heading(null, "公式", 2), NoteEditing.Table(null, ["式子"], [["=1+1"]])]), "two tables");
        using var driver = new Driver(s);
        string xlsx = ExportToEnd(s, driver, project, sales.Id, "xlsx", rw);
        Eq("銷售.xlsx", Path.GetFileName(xlsx), "named after the note");
        byte[] bytes = File.ReadAllBytes(xlsx);
        Eq("十二月,公式", string.Join(",", Ok(OfficeImport.XlsxSheets(bytes), "sheets")), "a sheet a table, named after its heading");
        var first = Ok(OfficeImport.Xlsx(bytes, 0), "sheet 1").Blocks.Single();
        Eq("2026-12-03", first.Data["rows"]![0]![2]!.GetValue<string>(), "the date reads back");
        Eq("紙, A4", first.Data["rows"]![1]![0]!.GetValue<string>(), "a comma stays in its cell");
        Eq("=1+1", Ok(OfficeImport.Xlsx(bytes, 1), "sheet 2").Blocks.Single().Data["rows"]![0]![0]!.GetValue<string>(), "= is text, never a formula");

        // agy's review (S6.18): a date before 1900 stays text; a block that does not pass the checks never crashes a writer
        var old = Ok(OfficeExport.Xlsx(new BlockDocument([NoteEditing.Table(null, ["日期"], [["1899-12-31"], ["1900-01-01"]])])), "old dates");
        var oldRows = Ok(OfficeImport.Xlsx(old.Bytes, 0), "read back").Blocks.Single().Data["rows"]!;
        Eq("1899-12-31", oldRows[0]![0]!.GetValue<string>(), "a date before 1900 is kept as text");
        Eq("1900-01-01", oldRows[1]![0]!.GetValue<string>(), "1900-01-01 is Excel's first date");
        var bad = NoteBlock.Of("heading", new System.Text.Json.Nodes.JsonObject { ["text"] = "no level" });
        True(BlockKinds.Validate(bad) is not null, "(a block that fails the checks)");
        var word = Ok(OfficeExport.Docx(new BlockDocument([bad, NoteEditing.Paragraph(null, "ok")]), "t", new Dictionary<Guid, ExportImage>(), null), "Word with a bad block");
        True(Ok(OfficeImport.Docx(word.Bytes), "read back").Blocks.Any(b => NoteEditing.Text(b, "text") == "ok"), "the rest is written");
        // the S6.18 walk-through: Excel 16 refused a sheet named 「第 3 張：表格」 — it forbids the full-width ：／＼？＊［］ too,
        // and takes names that differ only in width (or case) as the same sheet
        var names = Ok(OfficeExport.Xlsx(new BlockDocument([NoteEditing.Heading(null, "第 3 張：表格", 2), NoteEditing.Table(null, ["a"], [["1"]]),
            NoteEditing.Heading(null, "表１", 2), NoteEditing.Table(null, ["a"], [["1"]]), NoteEditing.Heading(null, "表1", 2), NoteEditing.Table(null, ["a"], [["1"]]),
            NoteEditing.Heading(null, "［Ｈｉｓｔｏｒｙ］", 2), NoteEditing.Table(null, ["a"], [["1"]])])), "headings Excel is strict about");
        Eq("第 3 張表格,表１,表1 (2),Ｈｉｓｔｏｒｙ (2)", string.Join(",", Ok(OfficeImport.XlsxSheets(names.Bytes), "sheets")), "names Excel opens");
        // ... and showed the dates as ######## until the columns had widths
        using (var zip = new System.IO.Compression.ZipArchive(new MemoryStream(bytes)))
        {
            var sheet = System.Xml.Linq.XDocument.Load(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
            var widths = sheet.Descendants().Where(e => e.Name.LocalName == "col").Select(e => double.Parse(e.Attribute("width")!.Value, System.Globalization.CultureInfo.InvariantCulture)).ToList();
            Eq(3, widths.Count, "a width for each column");
            True(widths[2] >= 12, "the date column fits yyyy-mm-dd: " + widths[2]);
        }
        var badTable = NoteBlock.Of("table", new System.Text.Json.Nodes.JsonObject { ["columns"] = new System.Text.Json.Nodes.JsonArray() });
        Code(LeafErrors.ArtifactFormat, OfficeExport.Xlsx(new BlockDocument([badTable])), "a bad table is not a table", "no_tables");
    }
}
