using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Leaf.Blocks;
using Leaf.Contracts;

namespace Leaf.Workspace.Tests;

internal static partial class Program
{
    private const string OfficeWordNs = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string OfficeDrawingNs = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private const string OfficeRelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string OfficeMainType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml";
    private const string OfficeContentNs = "http://schemas.openxmlformats.org/package/2006/content-types";

    private static byte[] OfficeSample(string name)
    {
        string folder = Path.Combine(_repo, "tests", "fixtures", "office");
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "MANIFEST.json")));
        byte[] bytes = File.ReadAllBytes(Path.Combine(folder, name));
        Eq(manifest.RootElement.GetProperty("files").GetProperty(name).GetString(),
            Convert.ToHexStringLower(SHA256.HashData(bytes)), name + " SHA-256");
        return bytes;
    }

    private static void OfficeKinds(OfficeResult result, params string[] expected)
    {
        True(expected.SequenceEqual(result.Blocks.Select(block => block.Kind)), "block order");
        True(result.Blocks.All(block => BlockKinds.Validate(block) is null), "valid blocks");
    }

    private static void OfficeText(NoteBlock block, string expected) =>
        Eq(expected, block.Data["text"]!.GetValue<string>(), block.Kind + " text");

    private static void OfficeList(NoteBlock block, bool ordered, params string[] items)
    {
        Eq(ordered, block.Data["ordered"]!.GetValue<bool>(), "list order");
        True(items.SequenceEqual(block.Data["items"]!.AsArray().Select(item => item!.GetValue<string>())), "list items");
    }

    private static void OfficeTable(NoteBlock block, string[] columns, params string[][] rows)
    {
        True(columns.SequenceEqual(block.Data["columns"]!.AsArray().Select(column => column!["name"]!.GetValue<string>())),
            "table columns");
        var data = block.Data["rows"]!.AsArray();
        Eq(rows.Length, data.Count, "table rows");
        for (int i = 0; i < rows.Length; i++)
            True(rows[i].SequenceEqual(data[i]!.AsArray().Select(cell => cell!.GetValue<string>())), "table row " + i);
    }

    private static void OfficeNotes(OfficeResult result, params (string Code, int Count)[] expected)
    {
        Eq(expected.Length, result.Notes.Count, "note count");
        foreach (var (code, count) in expected)
            Eq(count, result.Notes.Single(note => note.Code == code).Count, code);
    }

    private static void OfficePng(OfficeResult result, int blockIndex)
    {
        var image = result.Images.Single();
        Eq("image/png", image.MediaType, "embedded PNG");
        True(image.Bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }), "PNG signature");
        Eq("綠藍測試圖", image.Alt, "image alt");
        Eq(image.Alt, result.Blocks[blockIndex].Data["alt"]!.GetValue<string>(), "image block alt");
        Eq("artifact:" + image.Placeholder, result.Blocks[blockIndex].Data["artifact_ref"]!.GetValue<string>(), "image placeholder");
    }

    private static void WS71OfficeDocxSample()
    {
        var result = Ok(OfficeImport.Docx(OfficeSample("sample.docx")), "Office Word");
        OfficeKinds(result, "heading", "paragraph", "heading", "list", "list", "paragraph", "table", "image", "paragraph", "paragraph");
        OfficeText(result.Blocks[0], "報告標題");
        Eq(1, result.Blocks[0].Data["level"]!.GetValue<int>(), "heading 1");
        OfficeText(result.Blocks[1], "第一段文字。");
        OfficeText(result.Blocks[2], "小節");
        Eq(2, result.Blocks[2].Data["level"]!.GetValue<int>(), "heading 2");
        OfficeList(result.Blocks[3], false, "甲項", "乙項", "丙項");
        OfficeList(result.Blocks[4], true, "第一步", "第二步");
        OfficeText(result.Blocks[5], "表格前的段落。");
        OfficeTable(result.Blocks[6], ["品名", "數量", "備註"], ["筆", "2", "藍色\nA4"], ["紙", "500", ""]);
        OfficePng(result, 7);
        OfficeText(result.Blocks[8], "有註腳的句子。");
        OfficeText(result.Blocks[9], "文字。新增的文字。");
        OfficeNotes(result, ("merged_cells", 1), ("footnotes_skipped", 1), ("equations_skipped", 1), ("tracked_changes", 2));
        Eq(new ImportStats(2, 4, 2, 0, 0, 1), result.Stats, "Word stats");
    }

    private static void WS72OfficeXlsxSample()
    {
        byte[] bytes = OfficeSample("sample.xlsx");
        True(new[] { "資料", "第二頁" }.SequenceEqual(Ok(OfficeImport.XlsxSheets(bytes), "sheet names")), "sheet order");
        var first = Ok(OfficeImport.Xlsx(bytes, 0), "first worksheet");
        OfficeKinds(first, "table");
        OfficeTable(first.Blocks[0], ["品名", "數量", "單價", "日期", "小計"],
            ["筆", "2", "15", "2026-12-01", "30"], ["紙, A4", "500", "0.5", "2026-12-02", "250"],
            ["墨水", "3", "120", "2026-12-03", "360"], ["合計", "", "", "", "640"]);
        OfficeNotes(first, ("formulas_cached", 7), ("merged_cells", 1), ("hidden_columns", 1));
        var second = Ok(OfficeImport.Xlsx(bytes, 1), "second worksheet");
        OfficeKinds(second, "table");
        OfficeTable(second.Blocks[0], ["名稱", "說明"], ["甲", "第二個工作表"]);
        OfficeNotes(second);
        Code(LeafErrors.ArtifactFormat, OfficeImport.Xlsx(bytes, 2), "past last sheet", "sheet");
        Code(LeafErrors.ArtifactFormat, OfficeImport.Xlsx(bytes, -1), "negative sheet", "sheet");
    }

    private static void WS73OfficePptxSample()
    {
        var result = Ok(OfficeImport.Pptx(OfficeSample("sample.pptx")), "Office PowerPoint");
        OfficeKinds(result, "heading", "paragraph", "heading", "list", "heading", "table", "heading", "image", "quote");
        string[] headings = ["第 1 張：簡報標題", "第 2 張：重點", "第 3 張：表格", "第 4 張：圖片"];
        var titles = result.Blocks.Where(block => block.Kind == "heading").ToArray();
        for (int i = 0; i < headings.Length; i++)
        {
            OfficeText(titles[i], headings[i]);
            Eq(2, titles[i].Data["level"]!.GetValue<int>(), "slide heading level");
        }
        OfficeText(result.Blocks[1], "副標題文字");
        OfficeList(result.Blocks[3], false, "第一點", "第二點", "第三點");
        OfficeTable(result.Blocks[5], ["項目", "數字"], ["甲", "1"], ["乙", "2"]);
        OfficePng(result, 7);
        OfficeText(result.Blocks[8], "備忘：講者備忘：記得說明顏色。");
    }

    private static string WordDocument(string body) =>
        $"""
        <w:document xmlns:w="{OfficeWordNs}" xmlns:a="{OfficeDrawingNs}" xmlns:r="{OfficeRelNs}"
          xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
          xmlns:wp="http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing">
          <w:body>{body}</w:body>
        </w:document>
        """;

    private static string WordTypes(string mainType = OfficeMainType) =>
        $"""<Types xmlns="{OfficeContentNs}"><Override PartName="/word/document.xml" ContentType="{mainType}"/></Types>""";

    private static string OfficeRelationships(string links) =>
        $"""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">{links}</Relationships>""";

    private static string OfficeLink(string id, string type, string target, bool external = false)
    {
        string mode = external ? """ TargetMode="External" """ : "";
        return $"""<Relationship Id="{id}" Type="{OfficeRelNs}/{type}" Target="{target}"{mode}/>""";
    }

    private static byte[] OfficeZip(Action<ZipArchive> fill)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true)) fill(zip);
        return output.ToArray();
    }

    private static void OfficeEntry(ZipArchive zip, string path, byte[] data, CompressionLevel compression = CompressionLevel.NoCompression)
    {
        using var entry = zip.CreateEntry(path, compression).Open();
        entry.Write(data);
    }

    private static void OfficeXml(ZipArchive zip, string path, string xml) => OfficeEntry(zip, path, Encoding.UTF8.GetBytes(xml));

    private static byte[] WordZip(string body, Action<ZipArchive>? extra = null) => OfficeZip(zip =>
    {
        OfficeXml(zip, "[Content_Types].xml", WordTypes());
        OfficeXml(zip, "word/document.xml", WordDocument(body));
        extra?.Invoke(zip);
    });

    private static void WS74OfficeDocxEdge()
    {
        const string body = """
            <w:p><w:pPr><w:pStyle w:val="Child"/></w:pPr><w:r><w:t>Inherited</w:t></w:r></w:p>
            <w:p><w:pPr><w:outlineLvl w:val="4"/></w:pPr><w:r><w:t>Outlined</w:t></w:r></w:p>
            <w:p><w:pPr><w:numPr><w:numId w:val="1"/></w:numPr></w:pPr><w:r><w:t>One</w:t></w:r></w:p>
            <w:p><w:pPr><w:pStyle w:val="Numbered"/></w:pPr><w:r><w:t>Two</w:t></w:r></w:p>
            <w:tbl>
              <w:tr><w:tc><w:p><w:r><w:t>Name</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>Name</w:t></w:r></w:p></w:tc><w:tc><w:p/></w:tc></w:tr>
              <w:tr><w:tc><w:tcPr><w:gridSpan w:val="2"/></w:tcPr><w:p><w:r><w:t>Outer</w:t></w:r></w:p>
                <w:tbl><w:tr><w:tc><w:p><w:r><w:t>Inner</w:t></w:r></w:p></w:tc></w:tr></w:tbl></w:tc>
                <w:tc><w:p><w:r><w:t>Last</w:t></w:r></w:p></w:tc></w:tr>
            </w:tbl>
            <w:p><w:r><w:t>Before</w:t><w:tab/><w:t>tab</w:t><w:br/><w:t>line</w:t></w:r>
              <w:r><w:drawing><a:blip r:link="ext"/></w:drawing></w:r>
              <w:r><w:drawing><a:blip r:embed="emf"/></w:drawing></w:r>
              <w:r><w:t>After</w:t><w:commentReference w:id="1"/></w:r>
              <w:r><w:object><w:t>Embedded text</w:t></w:object></w:r>
              <mc:AlternateContent>
                <mc:Choice Requires="w"><w:txbxContent><w:p><w:r><w:t>Box</w:t></w:r></w:p></w:txbxContent></mc:Choice>
                <mc:Fallback><w:txbxContent><w:p><w:r><w:t>Duplicate</w:t></w:r></w:p></w:txbxContent></mc:Fallback>
              </mc:AlternateContent>
            </w:p>
            """;
        var result = Ok(OfficeImport.Docx(WordZip(body, zip =>
        {
            OfficeXml(zip, "word/styles.xml", $"""
                <w:styles xmlns:w="{OfficeWordNs}">
                  <w:style w:styleId="Heading2"><w:name w:val="heading 2"/></w:style>
                  <w:style w:styleId="Child"><w:basedOn w:val="Heading2"/></w:style>
                  <w:style w:styleId="Numbered"><w:pPr><w:numPr><w:numId w:val="2"/></w:numPr></w:pPr></w:style>
                </w:styles>
                """);
            OfficeXml(zip, "word/numbering.xml", $"""
                <w:numbering xmlns:w="{OfficeWordNs}">
                  <w:abstractNum w:abstractNumId="1"><w:lvl w:ilvl="0"><w:numFmt w:val="bullet"/></w:lvl></w:abstractNum>
                  <w:abstractNum w:abstractNumId="2"><w:lvl w:ilvl="0"><w:numFmt w:val="decimal"/></w:lvl></w:abstractNum>
                  <w:num w:numId="1"><w:abstractNumId w:val="1"/></w:num>
                  <w:num w:numId="2"><w:abstractNumId w:val="2"/></w:num>
                </w:numbering>
                """);
            OfficeXml(zip, "word/_rels/document.xml.rels", OfficeRelationships(
                OfficeLink("ext", "image", "https://example.invalid/external.png", external: true) +
                OfficeLink("emf", "image", "media/test.emf") +
                OfficeLink("header", "header", "header1.xml") + OfficeLink("footer", "footer", "footer1.xml")));
            OfficeXml(zip, "word/header1.xml", $"""<w:hdr xmlns:w="{OfficeWordNs}"><w:p><w:r><w:t>Header</w:t></w:r></w:p></w:hdr>""");
            OfficeXml(zip, "word/footer1.xml", $"""<w:ftr xmlns:w="{OfficeWordNs}"><w:p/></w:ftr>""");
            OfficeEntry(zip, "word/media/test.emf", new byte[88]);
            OfficeXml(zip, "../../word/document.xml", "ignored traversal entry");
        })), "Word edge cases");

        OfficeKinds(result, "heading", "heading", "list", "list", "table", "paragraph", "paragraph");
        OfficeText(result.Blocks[0], "Inherited");
        Eq(2, result.Blocks[0].Data["level"]!.GetValue<int>(), "inherited heading");
        OfficeText(result.Blocks[1], "Outlined");
        Eq(5, result.Blocks[1].Data["level"]!.GetValue<int>(), "outline heading");
        OfficeList(result.Blocks[2], false, "One");
        OfficeList(result.Blocks[3], true, "Two");
        OfficeTable(result.Blocks[4], ["Name", "Name (2)", "C"], ["Outer\nInner", "", "Last"]);
        OfficeText(result.Blocks[5], "Before\ttab\nline");
        OfficeText(result.Blocks[6], "After");
        Eq(0, result.Images.Count, "skipped images");
        OfficeNotes(result, ("merged_cells", 1), ("nested_tables", 1), ("external_images_skipped", 1),
            ("vector_images_skipped", 1), ("text_boxes_skipped", 1), ("headers_footers_skipped", 1),
            ("comments_skipped", 1), ("embedded_objects_skipped", 1), ("column_names_renamed", 1), ("column_names_filled", 1));
    }

    private static void OfficeRejected(byte[] bytes, string detail) =>
        Code(LeafErrors.ArtifactFormat, OfficeImport.Docx(bytes), detail, detail);

    private static void WS75OfficeRefused()
    {
        OfficeRejected("not a ZIP"u8.ToArray(), "not_office");
        OfficeRejected(WordZip("")[..^15], "not_office");
        OfficeRejected([0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1], "encrypted");
        OfficeRejected(WordZip("", zip => OfficeEntry(zip, "word/vbaProject.bin", [])), "macro");
        OfficeRejected(OfficeZip(zip => OfficeXml(zip, "[Content_Types].xml",
            WordTypes("application/vnd.ms-word.document.macroEnabled.main+xml"))), "macro");
        OfficeRejected(WordZip("", zip => OfficeEntry(zip, "expanded", new byte[(1 << 20) + 1], CompressionLevel.Optimal)),
            "zip_limits");
        OfficeRejected(OfficeZip(zip =>
        {
            for (int i = 0; i <= OfficeImport.MaxEntries; i++) zip.CreateEntry(i.ToString(CultureInfo.InvariantCulture));
        }), "zip_limits");

        // Raise only declared sizes. The total guard must reject before any entry is opened.
        byte[] total = OfficeZip(zip =>
        {
            OfficeXml(zip, "[Content_Types].xml", WordTypes());
            for (int i = 0; i < 5; i++) OfficeEntry(zip, "padding" + i, [42]);
        });
        int directory = BinaryPrimitives.ReadInt32LittleEndian(total.AsSpan(total.Length - 6));
        int position = directory;
        for (int i = 0; i < 6; i++)
        {
            var entry = total.AsSpan(position);
            if (i > 0)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(entry[20..], 1U << 20);
                BinaryPrimitives.WriteUInt32LittleEndian(entry[24..], 41U << 20);
            }
            position += 46 + BinaryPrimitives.ReadUInt16LittleEndian(entry[28..])
                + BinaryPrimitives.ReadUInt16LittleEndian(entry[30..]) + BinaryPrimitives.ReadUInt16LittleEndian(entry[32..]);
        }
        OfficeRejected(total, "zip_limits");

        foreach (string xml in new[] { "<!DOCTYPE document []>" + WordDocument(""), "<broken>" })
            OfficeRejected(OfficeZip(zip =>
            {
                OfficeXml(zip, "[Content_Types].xml", WordTypes());
                OfficeXml(zip, "word/document.xml", xml);
            }), "bad_xml");
        OfficeRejected(OfficeZip(zip => OfficeXml(zip, "[Content_Types].xml", WordTypes())), "not_office");
        OfficeRejected(new byte[OfficeImport.MaxFileBytes + 1], "too_large");
        Code(LeafErrors.FieldMissing, OfficeImport.Docx(null!), "null bytes", "bytes");
    }

    private static string OfficeRepeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    private static void WS76OfficeLimits()
    {
        const string cell = "<w:tc><w:p/></w:tc>";
        OfficeRejected(WordZip("<w:tbl><w:tr>" + OfficeRepeat(cell, 201) + "</w:tr></w:tbl>"), "too_many_columns");
        OfficeRejected(WordZip("<w:tbl>" + OfficeRepeat("<w:tr>" + cell + "</w:tr>", 10001) + "</w:tbl>"), "too_many_rows");
        OfficeRejected(WordZip("<w:tbl><w:tr><w:tc><w:p><w:r><w:t>" + new string('字', 10001)
            + "</w:t></w:r></w:p></w:tc></w:tr></w:tbl>"), "cell_too_long");

        byte[] png = [137, 80, 78, 71, 13, 10, 26, 10];
        string Drawing(int i) => $"""<w:p><w:r><w:drawing><a:blip r:embed="p{i}"/></w:drawing></w:r></w:p>""";
        byte[] Pictures(int count, byte[] data) => WordZip(string.Concat(Enumerable.Range(0, count).Select(Drawing)), zip =>
        {
            var links = new StringBuilder();
            for (int i = 0; i < count; i++)
            {
                links.Append(OfficeLink("p" + i, "image", "media/p" + i + ".png"));
                OfficeEntry(zip, "word/media/p" + i + ".png", data);
            }
            OfficeXml(zip, "word/_rels/document.xml.rels", OfficeRelationships(links.ToString()));
        });

        OfficeRejected(Pictures(OfficeImport.MaxImages + 1, png), "too_many_images");
        var oversize = new byte[OfficeImport.MaxImageBytes + 1];
        png.CopyTo(oversize, 0);
        OfficeRejected(Pictures(1, oversize), "image_too_large");
        var duplicate = Ok(OfficeImport.Docx(WordZip(Drawing(0) + Drawing(0), zip =>
        {
            OfficeXml(zip, "word/_rels/document.xml.rels", OfficeRelationships(OfficeLink("p0", "image", "media/p0.png")));
            OfficeEntry(zip, "word/media/p0.png", png);
        })), "same image twice");
        OfficeKinds(duplicate, "image", "image");
        Eq(1, duplicate.Images.Count, "deduplicated image");
        True(JsonNode.DeepEquals(duplicate.Blocks[0].Data["artifact_ref"], duplicate.Blocks[1].Data["artifact_ref"]),
            "same placeholder");

        Code(LeafErrors.NoteTooLarge, OfficeImport.Docx(WordZip(OfficeRepeat("<w:p><w:r><w:t>段</w:t></w:r></w:p>", 5001))),
            "5001 paragraphs", "blocks");
        Code(LeafErrors.NoteTooLarge, OfficeImport.Docx(WordZip("<w:p><w:r><w:t>" + new string('字', 180000)
            + "</w:t></w:r></w:p>")), "note JSON exceeds byte limit", "bytes");
    }

    private static void WS77OfficeSourceScan()
    {
        string source = File.ReadAllText(Path.Combine(_repo, "app", "Leaf.Workspace", "OfficeImport.cs"));
        foreach (string token in new[] { "File.", "Directory.", "FileStream", "ExtractToDirectory", "Process",
            "Http", "Socket", "Thread(", "Task.Run", "Timer", "Locked(", "DtdProcessing.Parse", "new XmlUrlResolver" })
            True(!Regex.IsMatch(source, @"\b" + Regex.Escape(token)), "no " + token);
        True(source.Contains("DtdProcessing.Prohibit", StringComparison.Ordinal), "DTD is prohibited");
        True(source.Contains("XmlResolver = null", StringComparison.Ordinal), "no XML resolver");
        True(source.Contains("MaxCharactersInDocument", StringComparison.Ordinal), "bounded XML");
    }
}
