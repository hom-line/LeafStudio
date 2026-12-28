using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Tools;

namespace Leaf.Workspace.Tests;

internal static partial class Program
{
    private static (string Text, XElement Root) ExportPart(byte[] bytes, string path)
    {
        using var input = new MemoryStream(bytes, writable: false);
        using var zip = new ZipArchive(input, ZipArchiveMode.Read);
        using var reader = new StreamReader(zip.GetEntry(path)!.Open());
        string text = reader.ReadToEnd();
        return (text, XElement.Parse(text, LoadOptions.PreserveWhitespace));
    }

    private static NoteBlock ExportHeading(int level, string text) =>
        NoteBlock.Of("heading", new JsonObject { ["level"] = level, ["text"] = text });

    private static NoteBlock ExportParagraph(string text) => NoteBlock.Of("paragraph", new JsonObject { ["text"] = text });

    private static NoteBlock ExportList(bool ordered, params string[] items) =>
        NoteBlock.Of("list", new JsonObject
        {
            ["ordered"] = ordered,
            ["items"] = new JsonArray([.. items.Select(item => JsonValue.Create(item))]),
        });

    private static NoteBlock ExportTable(string[] columns, params string[][] rows) =>
        NoteBlock.Of("table", new JsonObject
        {
            ["columns"] = new JsonArray([.. columns.Select(name => new JsonObject { ["name"] = name })]),
            ["rows"] = new JsonArray([.. rows.Select(row => new JsonArray([.. row.Select(cell => JsonValue.Create(cell))]))]),
        });

    private static void WS81ExportDocxRoundtrip()
    {
        byte[] png = Ok(OfficeImport.Docx(OfficeSample("sample.docx")), "sample PNG").Images.Single().Bytes;
        var pngId = Guid.NewGuid();
        var webpId = Guid.NewGuid();
        NoteBlock Image(string kind, Guid id, string alt) =>
            NoteBlock.Of(kind, new JsonObject { ["artifact_ref"] = "artifact:" + id, ["alt"] = alt });
        var unknown = Ok(DocumentJson.Read("""
            {"schema":"leaf.note/1","blocks":[{"block_id":"b176f524-b2f6-49af-9fdc-7a57fdc8d9c0",
              "kind":"future","schema_version":1,"data":{},"provenance_refs":[]}]}
            """), "unknown block source").Blocks.Single();
        True(unknown.IsUnknown, "unknown block fixture");
        var graph = NoteBlock.Of("graph", new JsonObject
        {
            ["layout"] = "flowchart",
            ["nodes"] = new JsonArray(new JsonObject { ["id"] = "a", ["label"] = "開始" }),
            ["edges"] = new JsonArray(),
        });
        var document = new BlockDocument([
            ExportHeading(1, "章"), ExportHeading(2, "節"), ExportHeading(3, "小節"),
            ExportParagraph("第一行\n第二行\t縮排"),
            ExportList(true, "第一步", "第二步"), ExportList(true, "再從一開始"), ExportList(false, "甲", "乙"),
            NoteBlock.Of("quote", new JsonObject { ["text"] = "引用", ["cite"] = "出處" }),
            NoteBlock.Of("code", new JsonObject { ["text"] = "let a = 1;\n  a++;" }),
            ExportTable(["品名", "數量"], ["紙\n白", "5"], ["筆", ""]),
            Image("image", pngId, "原始 PNG"), Image("image", webpId, "網頁圖"),
            Image("svg", Guid.NewGuid(), "向量圖"),
            NoteBlock.Of("formula", new JsonObject { ["latex"] = @"\frac{x}{y}" }),
            graph,
            NoteBlock.Of("audio", new JsonObject { ["artifact_ref"] = "artifact:" + Guid.NewGuid() }),
            unknown,
        ]);
        var output = Ok(OfficeExport.Docx(document, "文件標題", new Dictionary<Guid, ExportImage>
        {
            [pngId] = new("image/png", png),
            [webpId] = new("image/webp", "RIFF0000WEBP"u8.ToArray()),
        }, null), "export Word");

        var result = Ok(OfficeImport.Docx(output.Bytes), "reimport Word");
        OfficeKinds(result, "heading", "heading", "heading", "heading", "paragraph", "list", "list", "list",
            "paragraph", "paragraph", "paragraph", "table", "image", "paragraph", "paragraph", "paragraph",
            "paragraph", "paragraph", "paragraph");
        OfficeText(result.Blocks[0], "文件標題");
        for (int i = 1; i <= 3; i++)
        {
            OfficeText(result.Blocks[i], document.Blocks[i - 1].Data["text"]!.GetValue<string>());
            Eq(i, result.Blocks[i].Data["level"]!.GetValue<int>(), "heading level");
        }
        OfficeText(result.Blocks[4], "第一行\n第二行\t縮排");
        OfficeList(result.Blocks[5], true, "第一步", "第二步");
        OfficeList(result.Blocks[6], true, "再從一開始");
        OfficeList(result.Blocks[7], false, "甲", "乙");
        OfficeText(result.Blocks[8], "引用\n— 出處");
        OfficeText(result.Blocks[9], "let a = 1;");
        OfficeText(result.Blocks[10], "  a++;");
        OfficeTable(result.Blocks[11], ["品名", "數量"], ["紙\n白", "5"], ["筆", ""]);
        var image = result.Images.Single();
        Eq("image/png", image.MediaType, "reimported image type");
        Eq("原始 PNG", image.Alt, "reimported alt");
        True(png.SequenceEqual(image.Bytes), "PNG bytes");
        OfficeText(result.Blocks[13], "〔圖片：網頁圖〕");
        OfficeText(result.Blocks[14], "〔SVG 圖：向量圖〕");
        OfficeText(result.Blocks[15], @"\frac{x}{y}");
        OfficeText(result.Blocks[16], Ok(BlockCopy.CopyAs(graph, CopyFormat.Mermaid), "graph text"));
        OfficeText(result.Blocks[17], "〔音訊〕");
        OfficeText(result.Blocks[18], "〔未知區塊〕");
        Eq(4, output.Notes.Count, "export note count");
        foreach (var (code, count) in new[] { ("images_as_text", 2), ("formulas_as_text", 1),
                     ("graphs_as_text", 1), ("blocks_as_text", 2) })
            Eq(count, output.Notes.Single(note => note.Code == code).Count, code);

        var (_, body) = ExportPart(output.Bytes, "word/document.xml");
        XNamespace word = OfficeWordNs;
        True(!body.Descendants(word + "fldSimple").Any() && !body.Descendants(word + "instrText").Any(), "no fields");
        True(!ExportPart(output.Bytes, "[Content_Types].xml").Text.Contains("macroEnabled", StringComparison.Ordinal), "no macros");
        var numbering = ExportPart(output.Bytes, "word/numbering.xml").Root;
        var nums = numbering.Elements(word + "num").ToArray();
        Eq(3, nums.Length, "unique list instances");
        Eq(3, nums.Select(num => (string?)num.Attribute(word + "numId")).Distinct().Count(), "independent numbering IDs");
        True(nums.Take(2).All(num => (string?)num.Descendants(word + "startOverride").Single().Attribute(word + "val") == "1"),
            "both ordered lists restart at 1");
    }

    private static void WS82ExportDocxLinksAndText()
    {
        var id = Guid.NewGuid();
        var block = ExportParagraph("連結：別篇 < & \u0001文字 😀");
        block.Data["marks"] = new JsonArray(new JsonObject
        {
            ["kind"] = "note", ["start"] = 3L, ["end"] = 5L, ["note_id"] = id.ToString("D"),
        });
        var document = new BlockDocument([block]);
        var images = new Dictionary<Guid, ExportImage>();
        string? Resolve(Guid note) => note == id ? "別篇" : null;
        var bytes = Ok(OfficeExport.Docx(document, "標題", images, Resolve), "export linked Word").Bytes;
        var external = ExportPart(bytes, "word/_rels/document.xml.rels").Root.Elements()
            .Single(rel => (string?)rel.Attribute("TargetMode") == "External");
        Eq("別篇.docx", (string?)external.Attribute("Target"), "relative link");
        True(((string)external.Attribute("Type")!).EndsWith("/hyperlink", StringComparison.Ordinal), "hyperlink relationship");
        XNamespace word = OfficeWordNs;
        var part = ExportPart(bytes, "word/document.xml");
        Eq("別篇", part.Root.Descendants(word + "hyperlink").Single().Value, "linked label");
        True(part.Text.Contains("&lt; &amp;", StringComparison.Ordinal) && !part.Text.Contains('\u0001'), "XML text encoding");
        OfficeText(Ok(OfficeImport.Docx(bytes), "reimport linked Word").Blocks[1], "連結：別篇 < & 文字 😀");
        True(bytes.SequenceEqual(Ok(OfficeExport.Docx(document, "標題", images, Resolve), "repeat Word").Bytes), "deterministic Word");
        foreach (string? rejected in new[] { null, "../別篇", @"\\host\share\別篇", "https://host/別篇" })
        {
            var plain = Ok(OfficeExport.Docx(document, "標題", images, _ => rejected), "export unlinked Word").Bytes;
            True(!ExportPart(plain, "word/document.xml").Root.Descendants(word + "hyperlink").Any(), "plain text");
            True(!ExportPart(plain, "word/_rels/document.xml.rels").Root.Elements()
                .Any(rel => rel.Attribute("TargetMode") is not null), "no external relationship");
            OfficeText(Ok(OfficeImport.Docx(plain), "reimport unlinked Word").Blocks[1], "連結：別篇 < & 文字 😀");
        }
        Code(LeafErrors.FieldMissing, OfficeExport.Docx(null!, "", images, null), "null Word document", "document");
    }

    private static void WS83ExportXlsxRoundtrip()
    {
        string[] columns = ["數字", "編號", "含逗號", "日期", "算式", "科學記號", "空格"];
        string[] row = ["-12.5", "007", "1,000", "2026-12-03", "=1+1", "1e5", ""];
        var table = ExportTable(columns, row);
        var document = new BlockDocument([
            ExportHeading(1, "庫存"), table, ExportHeading(2, "附表"), ExportTable(["名稱"], ["紙"]),
        ]);
        var bytes = Ok(OfficeExport.Xlsx(document), "export Excel").Bytes;
        True(Ok(OfficeImport.XlsxSheets(bytes), "read sheet names").SequenceEqual(new[] { "庫存", "附表" }), "sheet order and names");
        OfficeTable(Ok(OfficeImport.Xlsx(bytes, 0), "reimport first sheet").Blocks.Single(), columns, row);
        OfficeTable(Ok(OfficeImport.Xlsx(bytes, 1), "reimport second sheet").Blocks.Single(), ["名稱"], ["紙"]);
        var sheet = ExportPart(bytes, "xl/worksheets/sheet1.xml").Root;
        var ns = sheet.Name.Namespace;
        True(!sheet.Descendants(ns + "f").Any(), "formula input stays text");
        Eq("1", (string?)sheet.Descendants(ns + "pane").Single().Attribute("ySplit"), "frozen header");
        XElement Cell(string address) => sheet.Descendants(ns + "c").Single(c => (string?)c.Attribute("r") == address);
        Eq("1", (string?)Cell("A1").Attribute("s"), "bold header style");
        Eq("-12.5", (string?)Cell("A2").Element(ns + "v"), "numeric storage");
        Eq("2", (string?)Cell("D2").Attribute("s"), "date style");
        Eq("inlineStr", (string?)Cell("E2").Attribute("t"), "literal formula cell");
        True(!sheet.Descendants(ns + "c").Any(c => (string?)c.Attribute("r") == "G2"), "empty cell omitted");

        string longName = new('長', 40);
        var names = new BlockDocument([table, ExportHeading(2, "'[]:*?/\\" + longName + "'"), table, table,
            ExportHeading(1, "[]:*?/\\"), table, ExportHeading(1, "ABC"), table, ExportHeading(1, "abc"), table]);
        var namesBytes = Ok(OfficeExport.Xlsx(names), "export sheet names").Bytes;
        True(Ok(OfficeImport.XlsxSheets(namesBytes), "reimport sheet names").SequenceEqual(new[]
        {
            "表格 1", longName[..31], longName[..27] + " (2)", "表格 4", "ABC", "abc (2)",
        }), "fallback, sanitized, truncated and unique names");
        Code(LeafErrors.ArtifactFormat, OfficeExport.Xlsx(new BlockDocument([ExportParagraph("無表格")])), "no tables", "no_tables");
        Code(LeafErrors.FieldMissing, OfficeExport.Xlsx(null!), "null Excel document", "document");
        True(bytes.SequenceEqual(Ok(OfficeExport.Xlsx(document), "repeat Excel").Bytes), "deterministic Excel");
    }

    private static void WS84ExportSourceScan()
    {
        string source = File.ReadAllText(Path.Combine(_repo, "app", "Leaf.Tools", "OfficeExport.cs"));
        foreach (string token in new[] { "File.", "Directory.", "FileStream", "Process", "Http", "Socket", "Thread(",
                     "Task.Run", "Timer", "http:", "https:", "fldSimple", "instrText", "vbaProject" })
            True(!source.Contains(token, StringComparison.Ordinal), "Office export source contains " + token);
    }
}
