using System.Text;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Workspace.Tests;

/// <summary>S6.16 WS68-WS70 (spec U2, U7-U9 A): 插入檔案… on the page's service: a file of a project folder read, shown
/// as blocks, then made an artifact named by the blocks; SVG checked safe; WebP pictures; nothing written but the artifact.</summary>
internal static partial class Program
{
    /// <summary>A 1x1 WebP (lossless).</summary>
    private static readonly byte[] TinyWebp = Convert.FromBase64String("UklGRhoAAABXRUJQVlA4TA0AAAAvAAAAEAcQERGIiP4HAA==");

    private const string SafeSvg = "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\" height=\"10\"><rect width=\"10\" height=\"10\" fill=\"#3a3\"/></svg>";

    /// <summary>A project with a read-only folder holding the given files.</summary>
    private static (ProjectId Project, RootInfo Root, string Folder) ImportProject(WorkspaceService s, params (string Name, byte[] Bytes)[] files)
    {
        var w = Ok(s.CreateWorkspace("Import"), "workspace");
        var p = Ok(s.CreateProject(w.Id, null, "P"), "project");
        string folder = NewDir("import-files");
        foreach (var (name, bytes) in files) File.WriteAllBytes(Path.Combine(folder, name), bytes);
        var root = Ok(s.AddFolder(p.Id, folder), "folder");
        return (p.Id, root, folder);
    }

    private static FileEntry Listed(WorkspaceService s, RootInfo root, string name) =>
        Ok(s.Files(root.Id), "list").Entries.Single(e => e.Name == name);

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    private static void WS68ImportText()
    {
        var (s, _, _) = Open();
        using var service = s;
        var (project, root, folder) = ImportProject(s,
            ("notes.md", Utf8("# Title\n\nSome text\n\n- a\n- b\n")), ("table.csv", Utf8("name,qty\npen,2\n")), ("plain.txt", Utf8("one\n\ntwo")),
            ("big5.txt", [0xA4, 0xA4, 0xA4, 0xE5]), ("report.odt", Utf8("x")));
        string md = Path.Combine(folder, "notes.md"), sha = Sha(md);

        var shown = Ok(s.Notes.PrepareImport(project, root.Id, Listed(s, root, "notes.md")), "prepare Markdown");
        Eq(ImportKind.Markdown, shown.Kind, "Markdown");
        Eq("heading,paragraph,list", string.Join(",", shown.Blocks.Select(b => b.Kind)), "its blocks");
        Eq(1, shown.Stats.Headings, "one heading");
        Eq(0, Ok(s.Content(project), "nothing stored yet").Artifacts.Count, "preparing stores nothing (U9 A)");

        var blocks = Ok(s.Notes.CommitImport(shown), "insert");
        var art = Ok(s.Content(project), "after").Artifacts.Single();
        Eq(sha, art.Sha256, "the artifact is the file's bytes");
        Eq("text/markdown", art.MediaType, "as Markdown");
        True(blocks.All(b => b.ProvenanceRefs!.SequenceEqual(["artifact:" + LeafIds.Format(art.Id)])), "every block names the artifact (U2 A)");
        Eq(sha, Sha(md), "the file was only read");

        var source = Ok(s.RegisterSource(project, root.Id, "table.csv"), "a registered file");
        var table = Ok(s.Notes.CommitImport(Ok(s.Notes.PrepareImport(project, root.Id, Listed(s, root, "table.csv")), "prepare CSV")), "insert CSV").Single();
        Eq("table", table.Kind, "one table");
        True(table.ProvenanceRefs!.Contains("source:" + LeafIds.Format(source.Id)), "and the source it is registered as");
        var note = Ok(s.Notes.Create(project, "Imported", [.. blocks, table]), "the blocks save in a note");
        Eq(4, note.Document.Blocks.Count, "four blocks");

        Eq(2, Ok(s.Notes.PrepareImport(project, root.Id, Listed(s, root, "plain.txt")), "text").Stats.Paragraphs, "two paragraphs");
        Code(LeafErrors.ArtifactFormat, s.Notes.PrepareImport(project, root.Id, Listed(s, root, "big5.txt")), "not UTF-8 (U3 A)", "not_utf8");
        Code(LeafErrors.ArtifactFormat, s.Notes.PrepareImport(project, root.Id, Listed(s, root, "report.odt")), "not a supported format (S6.17: .docx is now supported)", "unsupported");
        var listed = Listed(s, root, "plain.txt");
        File.AppendAllText(Path.Combine(folder, "plain.txt"), "\n\nthree");
        Code(LeafErrors.FileChanged, s.Notes.PrepareImport(project, root.Id, listed), "changed since it was listed", "item");
    }

    private static void WS69ImportSvgWebp()
    {
        var (s, _, _) = Open();
        using var service = s;
        var (project, root, _) = ImportProject(s, ("ok.svg", Utf8(SafeSvg)),
            ("bad.svg", Utf8("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>")),
            ("link.svg", Utf8("<svg xmlns=\"http://www.w3.org/2000/svg\"><image href=\"https://example.invalid/x.png\"/></svg>")),
            ("pic.webp", TinyWebp), ("fake.webp", Utf8("not a picture")));

        var svg = Ok(s.Notes.CommitImport(Ok(s.Notes.PrepareImport(project, root.Id, Listed(s, root, "ok.svg")), "prepare SVG"), "a green square"), "insert SVG").Single();
        Eq("svg", svg.Kind, "an SVG block (U7 A)");
        Eq("a green square", NoteEditing.Text(svg, "alt"), "with its description");
        Ok(s.Notes.Create(project, "With SVG", [svg]), "it saves (checked again on save)");
        Eq(SafeSvg, Ok(s.Notes.SvgSource(svg), "source"), "複製為 SVG 原始碼");
        Code(LeafErrors.BlockInvalid, s.Notes.PrepareImport(project, root.Id, Listed(s, root, "bad.svg")), "a script is refused", "svg.element");
        Code(LeafErrors.BlockInvalid, s.Notes.PrepareImport(project, root.Id, Listed(s, root, "link.svg")), "a link out is refused", "svg.link");

        var pic = Ok(s.Notes.PrepareImport(project, root.Id, Listed(s, root, "pic.webp")), "WebP (U8 A)");
        Eq(ImportKind.Image, pic.Kind, "a picture");
        var block = Ok(s.Notes.CommitImport(pic), "insert WebP").Single();
        Eq("image", block.Kind, "a picture block");
        Eq("pic", NoteEditing.Text(block, "alt"), "described by its file name when none is given");
        Code(LeafErrors.ArtifactFormat, s.Notes.PrepareImport(project, root.Id, Listed(s, root, "fake.webp")), "not a picture", "not_an_image");
        Eq(PreviewKind.Image, Ok(s.FileOps.Preview(root.Id, Listed(s, root, "pic.webp")), "preview").Kind, "檔案 shows WebP too");
    }

    private static void WS70ImportLimitsAndSource()
    {
        var (s, _, _) = Open();
        using var service = s;
        var (project, root, folder) = ImportProject(s, ("big.txt", new byte[FileImport.MaxTextBytes + 1]), ("big.svg", new byte[NoteStore.MaxSvgBytes + 1]));
        Code(LeafErrors.ArtifactFormat, s.Notes.PrepareImport(project, root.Id, Listed(s, root, "big.txt")), "text over 2 MiB (U9 A)", "too_large");
        Code(LeafErrors.ArtifactFormat, s.Notes.PrepareImport(project, root.Id, Listed(s, root, "big.svg")), "SVG over 4 MiB", "too_large");
        Eq(2, Directory.GetFiles(folder).Length, "nothing was written to the folder");

        // long code, quotes and lists are split like long paragraphs (Codex's ask, settled by Claude)
        string longCode = "```cs\n" + string.Join("\n", Enumerable.Repeat(new string('x', 99), 1500)) + "\n```\n";
        var longResult = Ok(FileImport.Markdown(longCode), "150000 characters of code");
        Eq(2, longResult.Stats.Code, "two code blocks");
        True(longResult.Blocks.All(b => NoteEditing.Text(b, "language") == "cs"), "each keeps the language");
        var list = Ok(FileImport.Markdown(string.Join("\n", Enumerable.Range(0, 1500).Select(i => "- item " + i))), "1500 items");
        Eq(2, list.Stats.Lists, "two lists (1000 items a list)");
        var quote = Ok(FileImport.Markdown(string.Join("\n", Enumerable.Repeat("> " + new string('q', 99), 1500))), "a long quote");
        Eq(2, quote.Stats.Quotes, "two quotes");

        // agy's review (S6.16): a rule under a line with | is no table; ```a``` is text; a bad language is dropped;
        // # C# keeps its #; nothing given is an error, not a crash
        Eq("paragraph", string.Join(",", Ok(FileImport.Markdown("a | b\n---"), "rule").Blocks.Select(b => b.Kind)), "a | b over --- is not a table");
        var inline = Ok(FileImport.Markdown("```inline```\n\nnext paragraph"), "inline backticks");
        Eq("paragraph,paragraph", string.Join(",", inline.Blocks.Select(b => b.Kind)), "```inline``` opens no code block");
        var data = Ok(FileImport.Markdown("```data:text\nhi\n```"), "a language that looks like content");
        Eq("hi", NoteEditing.Text(data.Blocks.Single(), "text"), "the code is kept");
        Eq("", NoteEditing.Text(data.Blocks.Single(), "language"), "without the language");
        Eq("C#", NoteEditing.Text(Ok(FileImport.Markdown("# C#"), "C#").Blocks.Single(), "text"), "# C# keeps its #");
        Eq("Title", NoteEditing.Text(Ok(FileImport.Markdown("## Title ##"), "closing").Blocks.Single(), "text"), "a closing ## after a space goes");
        Code(LeafErrors.FieldMissing, FileImport.Markdown(null!), "no text");
        Code(LeafErrors.FieldMissing, FileImport.Csv(null!), "no CSV");
        Code(LeafErrors.FieldMissing, FileImport.Decode(null!), "no bytes");
        // the user, 2026-12-02 (幫我修改): "Data: ..." and separator lines are text now (BC19)
        Eq(2, Ok(FileImport.Text("Data: 2026\n\n" + new string('-', 600)), "Data: and a long rule").Stats.Paragraphs, "both import");

        string code = File.ReadAllText(Path.Combine(_repo, "app", "Leaf.Workspace", "NoteEditing.cs"));
        int start = code.IndexOf("插入檔案… (S6.16", StringComparison.Ordinal), end = code.IndexOf("public Result<string> SvgSource", StringComparison.Ordinal);
        True(start > 0 && end > start, "the import code is found");
        string part = code[start..end];
        foreach (string word in new[] { "File.Write", "File.Delete", "File.Move", "File.Copy", "FileMode.Create", "FileAccess.Write", "Process", "Http", ".Submit(", "Task.Run" })
            True(!part.Contains(word, StringComparison.Ordinal), "插入檔案 only reads the file (" + word + ")");
    }
}
