using System.IO.Compression;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Workspace.Tests;

/// <summary>S6.17 WS78-WS80 (spec O3-O8 A): 插入檔案… with Word, Excel and PowerPoint files made by Office 16
/// (tests/fixtures/office): the file and each of its pictures become artifacts, the pictures derived from the file;
/// Excel's sheets; refused files.</summary>
internal static partial class Program
{
    private static string OfficeFixture(string name) => Path.Combine(_repo, "tests", "fixtures", "office", name);

    /// <summary>A project whose read-only folder holds copies of the Office test files (and <paramref name="more"/>).</summary>
    private static (ProjectId Project, RootInfo Root, string Folder) OfficeProject(WorkspaceService s, params (string Name, byte[] Bytes)[] more)
    {
        var files = new[] { "sample.docx", "sample.xlsx", "sample.pptx" }.Select(n => (n, File.ReadAllBytes(OfficeFixture(n)))).Concat(more).ToArray();
        return ImportProject(s, files);
    }

    private static void WS78OfficeWordIntoNote()
    {
        var (s, _, _) = Open();
        using var service = s;
        var (project, root, folder) = OfficeProject(s);
        string sha = Sha(Path.Combine(folder, "sample.docx"));
        var shown = Ok(s.Notes.PrepareImport(project, root.Id, Listed(s, root, "sample.docx")), "prepare Word");
        Eq(ImportKind.Word, shown.Kind, "Word");
        Eq(1, shown.Images!.Count, "one picture");
        True(shown.Stats.Headings >= 2 && shown.Stats.Tables == 1 && shown.Stats.Lists >= 2, "headings, lists and the table");
        Eq(0, Ok(s.Content(project), "nothing yet").Artifacts.Count, "preparing stores nothing");

        var blocks = Ok(s.Notes.CommitImport(shown), "insert");
        var arts = Ok(s.Content(project), "after").Artifacts;
        Eq(2, arts.Count, "the file and its picture");
        var doc = arts.Single(a => a.FileName == "sample.docx");
        Eq(sha, doc.Sha256, "the file's bytes");
        var picture = arts.Single(a => a.Id != doc.Id);
        Eq("image/png", picture.MediaType, "the picture is a PNG");
        Eq(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(shown.Images[0].Bytes)), picture.Sha256, "its bytes");
        var image = blocks.Single(b => b.Kind == "image");
        Eq("artifact:" + LeafIds.Format(picture.Id), NoteEditing.Text(image, "artifact_ref"), "the picture block names the stored picture, not the placeholder");
        Eq("綠藍測試圖", NoteEditing.Text(image, "alt"), "with Word's description");
        using (var seed = new Seed(s))
            True(Ok(seed.Art.GetArtifactLineage(Me, picture.Id), "lineage").Any(e => e.Input?.Id == doc.Id), "the picture is derived from the Word file");
        string docRef = "artifact:" + LeafIds.Format(doc.Id);
        True(blocks.All(b => b.ProvenanceRefs!.Contains(docRef)), "every block names the Word file");
        var note = Ok(s.Notes.Create(project, "Word", blocks), "the blocks save in a note");
        Eq(blocks.Count, note.Document.Blocks.Count, "all of them");
        Eq(sha, Sha(Path.Combine(folder, "sample.docx")), "the file was only read");
    }

    private static void WS79OfficeExcelAndPowerPoint()
    {
        var (s, _, _) = Open();
        using var service = s;
        var (project, root, _) = OfficeProject(s);
        var first = Ok(s.Notes.PrepareImport(project, root.Id, Listed(s, root, "sample.xlsx")), "Excel");
        Eq(ImportKind.Excel, first.Kind, "Excel");
        Eq("資料,第二頁", string.Join(",", first.Sheets!), "its sheets");
        Eq(0, first.Sheet, "the first by default");
        Eq("table", first.Blocks.Single().Kind, "one table");
        var second = Ok(s.Notes.PrepareImport(project, root.Id, Listed(s, root, "sample.xlsx"), default, 1), "the second sheet");
        Eq(1, second.Sheet, "sheet 2");
        Eq("名稱", second.Blocks.Single().Data["columns"]![0]!["name"]!.GetValue<string>(), "its header");
        Code(LeafErrors.ArtifactFormat, s.Notes.PrepareImport(project, root.Id, Listed(s, root, "sample.xlsx"), default, 5), "no such sheet", "sheet");

        var slides = Ok(s.Notes.PrepareImport(project, root.Id, Listed(s, root, "sample.pptx")), "PowerPoint");
        Eq(ImportKind.PowerPoint, slides.Kind, "PowerPoint");
        Eq(4, slides.Blocks.Count(b => b.Kind == "heading"), "a heading a slide");
        var blocks = Ok(s.Notes.CommitImport(slides), "insert");
        Eq(1, blocks.Count(b => b.Kind == "image"), "its picture");
        Eq(2, Ok(s.Content(project), "after").Artifacts.Count, "the file and its picture are stored");
        Ok(s.Notes.Create(project, "PowerPoint", blocks), "they save");
    }

    private static void WS80OfficeRefused()
    {
        var (s, _, _) = Open();
        using var service = s;
        byte[] macro;
        using (var m = new MemoryStream())
        {
            using (var zip = new ZipArchive(m, ZipArchiveMode.Create, leaveOpen: true))
                foreach (var e in new ZipArchive(new MemoryStream(File.ReadAllBytes(OfficeFixture("sample.docx")))).Entries)
                {
                    using var from = e.Open();
                    using var to = zip.CreateEntry(e.FullName).Open();
                    from.CopyTo(to);
                }
            using (var zip = new ZipArchive(m, ZipArchiveMode.Update, leaveOpen: true))
                using (var vba = zip.CreateEntry("word/vbaProject.bin").Open()) vba.Write([1, 2, 3]);
            macro = m.ToArray();
        }
        var (project, root, folder) = ImportProject(s, ("macro.docx", macro), ("sample.docm", File.ReadAllBytes(OfficeFixture("sample.docx"))),
            ("old.doc", [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]), ("locked.docx", [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0, 0, 0]));
        using (var big = new FileStream(Path.Combine(folder, "huge.pptx"), FileMode.CreateNew)) big.SetLength(OfficeImport.MaxFileBytes + 1);

        True(!NoteEditing.ImportExtensions.Contains(".docm") && !NoteEditing.ImportExtensions.Contains(".doc"), "macro-enabled and old binary files are not offered (O6 A)");
        Code(LeafErrors.ArtifactFormat, s.Notes.PrepareImport(project, root.Id, Listed(s, root, "sample.docm")), "a .docm", "unsupported");
        Code(LeafErrors.ArtifactFormat, s.Notes.PrepareImport(project, root.Id, Listed(s, root, "old.doc")), "an old .doc", "unsupported");
        Code(LeafErrors.ArtifactFormat, s.Notes.PrepareImport(project, root.Id, Listed(s, root, "macro.docx")), "a macro inside a .docx", "macro");
        Code(LeafErrors.ArtifactFormat, s.Notes.PrepareImport(project, root.Id, Listed(s, root, "locked.docx")), "a password-protected file", "encrypted");
        Code(LeafErrors.ArtifactFormat, s.Notes.PrepareImport(project, root.Id, Listed(s, root, "huge.pptx")), "over 50 MiB (O7 A)", "too_large");
        Eq(0, Ok(s.Content(project), "nothing stored").Artifacts.Count, "a refused file stores nothing");

        // agy's review (S6.17): a ZIP whose headers say a part is small but whose data is 3 MiB is stopped while reading
        byte[] forged;
        using (var m = new MemoryStream())
        {
            using (var zip = new ZipArchive(m, ZipArchiveMode.Create, leaveOpen: true))
                using (var part = zip.CreateEntry("[Content_Types].xml", CompressionLevel.SmallestSize).Open()) part.Write(new byte[3 << 20]);
            forged = m.ToArray();
        }
        void SetSize(int signature, int offset)
        {
            for (int i = 0; i + 4 <= forged.Length; i++)
                if (BitConverter.ToInt32(forged, i) == signature) BitConverter.GetBytes(100).CopyTo(forged, i + offset);
        }
        SetSize(0x04034b50, 22);   // local header: uncompressed size
        SetSize(0x02014b50, 24);   // central directory: uncompressed size
        Code(LeafErrors.ArtifactFormat, OfficeImport.Docx(forged), "a part bigger than its header says is refused");

        // a heading paragraph with a picture keeps its heading; a heading's leading spaces are not a heading of their own
        byte[] Docx(string body)
        {
            using var m = new MemoryStream();
            using (var zip = new ZipArchive(m, ZipArchiveMode.Create, leaveOpen: true))
            {
                void Put(string name, string text) { using var w = new StreamWriter(zip.CreateEntry(name).Open()); w.Write(text); }
                Put("[Content_Types].xml", "<Types xmlns=\"ht" + "tp://schemas.openxmlformats.org/package/2006/content-types\"><Override PartName=\"/word/document.xml\" " +
                    "ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
                Put("word/document.xml", "<w:document xmlns:w=\"ht" + "tp://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>" + body + "</w:body></w:document>");
            }
            return m.ToArray();
        }
        var spaced = Ok(OfficeImport.Docx(Docx("<w:p><w:pPr><w:outlineLvl w:val=\"0\"/></w:pPr><w:r><w:t xml:space=\"preserve\">" + new string(' ', 1200) +
            "標題</w:t></w:r></w:p>")), "a heading with leading spaces");
        Eq("heading:標題", string.Join("|", spaced.Blocks.Select(b => b.Kind + ":" + NoteEditing.Text(b, "text"))), "one heading, trimmed");
    }
}
