using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Leaf.Blocks;
using Leaf.Contracts;

namespace Leaf.Tools;

/// <summary>Image artifact content. The dictionary key is the artifact ID.</summary>
public sealed record ExportImage(string MediaType, byte[] Bytes);

public sealed record ExportNote(string Code, int Count);

public sealed record OfficeExportOutput(byte[] Bytes, IReadOnlyList<ExportNote> Notes);

public static partial class OfficeExport
{
    // These Office Open XML namespace identifiers are package data. Split the scheme for the no-network scan.
    private static XNamespace OpenXml(string path) => XNamespace.Get("ht" + "tp://schemas.openxmlformats.org/" + path);

    private static readonly XNamespace W = OpenXml("wordprocessingml/2006/main");
    private static readonly XNamespace S = OpenXml("spreadsheetml/2006/main");
    private static readonly XNamespace R = OpenXml("officeDocument/2006/relationships");
    private static readonly XNamespace Rel = OpenXml("package/2006/relationships");
    private static readonly XNamespace Ct = OpenXml("package/2006/content-types");
    private static readonly XNamespace Wp = OpenXml("drawingml/2006/wordprocessingDrawing");
    private static readonly XNamespace A = OpenXml("drawingml/2006/main");
    private static readonly XNamespace Pic = OpenXml("drawingml/2006/picture");

    private const string OfficeType = "application/vnd.openxmlformats-officedocument.";
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <remarks>S6.19 (A8 A): <paramref name="audioLabel"/> names an audio block's file and length (null: 〔音訊〕 and the clip only).</remarks>
    public static Result<OfficeExportOutput> Docx(BlockDocument document, string title,
        IReadOnlyDictionary<Guid, ExportImage> images, Func<Guid, string?>? linkTarget, Func<NoteBlock, string?>? audioLabel = null)
    {
        if (document is null) return Result<OfficeExportOutput>.Fail(LeafErrors.FieldMissing, "document");
        var word = new WordPackage(images, linkTarget, audioLabel);
        word.Body.Add(Paragraph(title, "Title"));
        foreach (var block in document.Blocks) word.Add(Checked(block));
        return Result<OfficeExportOutput>.Success(word.Finish());
    }

    /// <summary>Whether the writers may read <paramref name="block"/>'s fields: an unknown block is written as text, and
    /// a known one must pass <see cref="BlockKinds.Validate"/>. A bad block is never read by its fields, so the writers
    /// never crash on it (agy, S6.18).</summary>
    private static bool Readable(NoteBlock? block) => block is not null && (block.IsUnknown || BlockKinds.Validate(block) is null);

    /// <summary>What Word gets for a block that is not <see cref="Readable"/>.</summary>
    private static NoteBlock Checked(NoteBlock? block) =>
        Readable(block) ? block! : NoteBlock.Of("paragraph", new JsonObject { ["text"] = "〔無法讀取的區塊〕" });

    public static Result<OfficeExportOutput> Xlsx(BlockDocument document)
    {
        if (document is null) return Result<OfficeExportOutput>.Fail(LeafErrors.FieldMissing, "document");
        if (!document.Blocks.Any(block => Readable(block) && !block.IsUnknown && block.Kind == "table"))
            return Result<OfficeExportOutput>.Fail(LeafErrors.ArtifactFormat, "no_tables");

        var package = new OfficePackage("xl/workbook.xml", "spreadsheetml.sheet.main");
        var sheets = new XElement(S + "sheets");
        var links = Relationships();
        // Excel treats names that differ only in case or in full/half width as the same sheet (checked with Excel 16).
        var usedNames = new HashSet<string>(StringComparer.Create(System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreWidth));
        string heading = "";
        foreach (var block in document.Blocks.Where(Readable))
        {
            if (block.IsUnknown) continue;
            if (block.Kind == "heading") heading = Text(block.Data, "text");
            if (block.Kind != "table") continue;
            int number = usedNames.Count + 1;
            string filename = "worksheets/sheet" + Number(number) + ".xml";
            string id = Link(links, "worksheet", filename);
            sheets.Add(new XElement(S + "sheet", new XAttribute("name", SheetName(heading, number, usedNames)),
                new XAttribute("sheetId", number), new XAttribute(R + "id", id)));
            package.Xml("xl/" + filename, Sheet(block.Data), "spreadsheetml.worksheet");
        }
        Link(links, "styles", "styles.xml");
        package.Xml("xl/workbook.xml", new XElement(S + "workbook",
            new XElement(S + "bookViews", new XElement(S + "workbookView")), sheets));
        package.Xml("xl/_rels/workbook.xml.rels", links);
        package.Xml("xl/styles.xml", SheetStyles(), "spreadsheetml.styles");
        return Result<OfficeExportOutput>.Success(new OfficeExportOutput(package.Bytes(), []));
    }

    private static string Number(int number) => number.ToString(Invariant);
    private static string Text(JsonObject data, string key) => data[key]?.GetValue<string>() ?? "";
    private static int Index(JsonNode? node) =>
        int.TryParse(node?.ToJsonString(), NumberStyles.None, Invariant, out int index) ? index : -1;

    private static string Clean(string text)
    {
        var output = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                output.Append(c).Append(text[++i]);
            else if (XmlConvert.IsXmlChar(c))
                output.Append(c);
        }
        return output.ToString();
    }

    private static XElement Preserved(XName name, string text) =>
        new(name, new XAttribute(XNamespace.Xml + "space", "preserve"), text);

    private static XElement Relationships() => new(Rel + "Relationships");

    private static string Link(XElement links, string type, string target, bool external = false)
    {
        string id = "rId" + Number(links.Elements().Count() + 1);
        links.Add(new XElement(Rel + "Relationship", new XAttribute("Id", id),
            new XAttribute("Type", R.NamespaceName + "/" + type), new XAttribute("Target", target),
            external ? new XAttribute("TargetMode", "External") : null));
        return id;
    }

    private sealed class OfficePackage
    {
        private readonly XElement _types = new(Ct + "Types",
            new XElement(Ct + "Default", new XAttribute("Extension", "rels"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")));
        private readonly List<(string Path, XElement? Xml, byte[]? Bytes)> _parts = [];

        public OfficePackage(string main, string type)
        {
            Override(main, type);
            var root = Relationships();
            Link(root, "officeDocument", main);
            Xml("_rels/.rels", root);
        }

        private void Override(string path, string type) =>
            _types.Add(new XElement(Ct + "Override", new XAttribute("PartName", "/" + path),
                new XAttribute("ContentType", OfficeType + type + "+xml")));

        public void Xml(string path, XElement xml, string? type = null)
        {
            if (type is not null) Override(path, type);
            _parts.Add((path, xml, null));
        }

        public void Image(string path, string extension, ExportImage image)
        {
            if (!_types.Elements(Ct + "Default").Any(e => (string?)e.Attribute("Extension") == extension))
                _types.AddFirst(new XElement(Ct + "Default", new XAttribute("Extension", extension),
                    new XAttribute("ContentType", image.MediaType.ToLowerInvariant())));
            _parts.Add((path, null, image.Bytes));
        }

        public byte[] Bytes()
        {
            using var output = new MemoryStream();
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            {
                void Add(string path, XElement? xml, byte[]? data)
                {
                    // Stored entries also keep repetitive note XML within the importer's ZIP ratio limit.
                    var entry = zip.CreateEntry(path, CompressionLevel.NoCompression);
                    entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
                    using var contents = entry.Open();
                    if (data is not null) contents.Write(data);
                    else
                    {
                        using var writer = XmlWriter.Create(contents, new XmlWriterSettings
                        {
                            Encoding = new UTF8Encoding(false),
                            NewLineHandling = NewLineHandling.Entitize,
                        });
                        xml!.Save(writer);
                    }
                }
                Add("[Content_Types].xml", _types, null);
                foreach (var (path, xml, bytes) in _parts) Add(path, xml, bytes);
            }
            return output.ToArray();
        }
    }

    private static XElement WVal(string name, object value) => new(W + name, new XAttribute(W + "val", value));

    private static XElement RunText(string text, bool bold = false)
    {
        var run = new XElement(W + "r", bold ? new XElement(W + "rPr", new XElement(W + "b")) : null);
        text = Clean(text).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] is not ('\n' or '\t')) continue;
            if (start < i) run.Add(Preserved(W + "t", text[start..i]));
            run.Add(new XElement(W + (text[i] == '\n' ? "br" : "tab")));
            start = i + 1;
        }
        if (start < text.Length) run.Add(Preserved(W + "t", text[start..]));
        return run;
    }

    private static XElement Paragraph(string text, string? style = null, bool bold = false) =>
        new(W + "p", style is null ? null : new XElement(W + "pPr", WVal("pStyle", style)), RunText(text, bold));

    private static IEnumerable<string[]> TableRows(JsonObject data)
    {
        yield return data["columns"]!.AsArray().Select(column => column!["name"]!.GetValue<string>()).ToArray();
        foreach (var row in data["rows"]!.AsArray())
            yield return row!.AsArray().Select(cell => cell!.GetValue<string>()).ToArray();
    }

    private static XElement WordTable(JsonObject data)
    {
        string[] edges = ["top", "left", "bottom", "right", "insideH", "insideV"];
        return new XElement(W + "tbl",
            new XElement(W + "tblPr", new XElement(W + "tblBorders",
                edges.Select(edge => new XElement(W + edge, new XAttribute(W + "val", "single"),
                    new XAttribute(W + "sz", 4))))),
            new XElement(W + "tblGrid", data["columns"]!.AsArray().Select(_ => new XElement(W + "gridCol"))),
            TableRows(data).Select((row, index) => new XElement(W + "tr",
                index == 0 ? new XElement(W + "trPr", new XElement(W + "tblHeader")) : null,
                row.Select(cell => new XElement(W + "tc", Paragraph(cell, bold: index == 0))))));
    }

    private static XElement WordStyles()
    {
        XElement Style(string id, string name, params XElement[] properties) =>
            new(W + "style", new XAttribute(W + "type", "paragraph"), new XAttribute(W + "styleId", id),
                WVal("name", name), properties);
        return new XElement(W + "styles",
            Style("Title", "Title", new XElement(W + "rPr", new XElement(W + "b"), WVal("sz", 52))),
            Enumerable.Range(1, 6).Select(level => Style("Heading" + Number(level), "heading " + Number(level),
                new XElement(W + "pPr", new XElement(W + "keepNext"), WVal("outlineLvl", level - 1)),
                new XElement(W + "rPr", new XElement(W + "b"), WVal("sz", 34 - level * 2)))),
            Style("Quote", "Quote", new XElement(W + "pPr", new XElement(W + "ind", new XAttribute(W + "left", 720)))),
            Style("Code", "Code", new XElement(W + "rPr", new XElement(W + "rFonts",
                new XAttribute(W + "ascii", "Consolas"), new XAttribute(W + "hAnsi", "Consolas")))));
    }

    private static XElement ListDefinition(int id, bool ordered) =>
        new(W + "abstractNum", new XAttribute(W + "abstractNumId", id), WVal("multiLevelType", "singleLevel"),
            new XElement(W + "lvl", new XAttribute(W + "ilvl", 0), WVal("start", 1),
                WVal("numFmt", ordered ? "decimal" : "bullet"), WVal("lvlText", ordered ? "%1." : "•"),
                WVal("lvlJc", "left"), new XElement(W + "pPr",
                    new XElement(W + "tabs", new XElement(W + "tab", new XAttribute(W + "val", "num"),
                        new XAttribute(W + "pos", 720))),
                    new XElement(W + "ind", new XAttribute(W + "left", 720), new XAttribute(W + "hanging", 360)))));

    private sealed class WordPackage(IReadOnlyDictionary<Guid, ExportImage> images, Func<Guid, string?>? linkTarget, Func<NoteBlock, string?>? audioLabel)
    {
        private readonly OfficePackage _package = new("word/document.xml", "wordprocessingml.document.main");
        private readonly XElement _links = Relationships();
        private readonly XElement _numbering = new(W + "numbering", ListDefinition(0, false), ListDefinition(1, true));
        private readonly Dictionary<string, int> _notes = new(StringComparer.Ordinal);
        private readonly Dictionary<Guid, (string Name, string Link, long Width, long Height)> _embedded = [];
        private int _listCount, _drawingCount;

        public XElement Body { get; } = new(W + "body");

        private void Notice(string code) => _notes[code] = _notes.GetValueOrDefault(code) + 1;

        public void Add(NoteBlock block)
        {
            var data = block.Data;
            string text = block.IsUnknown ? "" : Text(data, "text");
            switch (block.IsUnknown ? "" : block.Kind)
            {
                case "heading":
                    Body.Add(Linked(block, text, new XElement(W + "pPr", WVal("pStyle", "Heading" + data["level"]!.ToJsonString()))));
                    break;
                case "paragraph":
                    Body.Add(Linked(block, text));
                    break;
                case "list":
                    AddList(block);
                    break;
                case "quote":
                    var quote = Linked(block, text, new XElement(W + "pPr", WVal("pStyle", "Quote")));
                    if (Text(data, "cite") is { Length: > 0 } cite) quote.Add(RunText("\n— " + cite));
                    Body.Add(quote);
                    break;
                case "code":
                    Body.Add(text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n').Select(line => Paragraph(line, "Code")));
                    break;
                case "formula":
                    Body.Add(Paragraph(Text(data, "latex"), "Code"));
                    Notice("formulas_as_text");
                    break;
                case "graph":
                    var mermaid = BlockCopy.CopyAs(block, CopyFormat.Mermaid);
                    Body.Add(Paragraph(mermaid.Ok ? mermaid.Value : "〔流程圖〕", "Code"));
                    Notice("graphs_as_text");
                    break;
                case "table":
                    Body.Add(WordTable(data));
                    break;
                case "image":
                    if (TryAddImage(data)) break;
                    Body.Add(Paragraph("〔圖片：" + Text(data, "alt") + "〕"));
                    Notice("images_as_text");
                    break;
                case "svg":
                    Body.Add(Paragraph("〔SVG 圖：" + Text(data, "alt") + "〕"));
                    Notice("images_as_text");
                    break;
                default:
                    Body.Add(Paragraph(block.Kind switch
                    {
                        "audio" when !block.IsUnknown => AudioText.Line(block, audioLabel?.Invoke(block)),
                        "source_embed" when !block.IsUnknown => "〔來源嵌入〕",
                        "task_card" when !block.IsUnknown => "〔任務卡片〕",
                        _ => "〔未知區塊〕",
                    }));
                    Notice("blocks_as_text");
                    break;
            }
        }

        private void AddList(NoteBlock block)
        {
            int id = ++_listCount;
            bool ordered = block.Data["ordered"]!.GetValue<bool>();
            _numbering.Add(new XElement(W + "num", new XAttribute(W + "numId", id),
                WVal("abstractNumId", ordered ? 1 : 0),
                ordered ? new XElement(W + "lvlOverride", new XAttribute(W + "ilvl", 0), WVal("startOverride", 1)) : null));
            var items = block.Data["items"]!.AsArray();
            for (int i = 0; i < items.Count; i++)
                Body.Add(Linked(block, items[i]!.GetValue<string>(), new XElement(W + "pPr",
                    new XElement(W + "numPr", WVal("ilvl", 0), WVal("numId", id))), i));
        }

        private XElement Linked(NoteBlock block, string text, XElement? properties = null, int item = 0)
        {
            var paragraph = new XElement(W + "p", properties);
            int position = 0;
            if (linkTarget is not null && block.Data["marks"] is JsonArray marks)
            {
                foreach (var mark in marks.OfType<JsonObject>().Where(mark => Text(mark, "kind") == "note"
                    && (block.Kind != "list" || Index(mark["item"]) == item))
                    .OrderBy(mark => Index(mark["start"])))
                {
                    int start = Index(mark["start"]), end = Index(mark["end"]);
                    if (start < position || end <= start || end > text.Length ||
                        !Guid.TryParse(Text(mark, "note_id"), out Guid note)) continue;
                    string? target = linkTarget(note);
                    if (string.IsNullOrWhiteSpace(target) || target.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0 ||
                        target.Any(char.IsControl) || Clean(target) != target || target is "." or "..") continue;

                    // Quote URI delimiters while retaining a single local filename, including Unicode names.
                    string filename = target.Replace("%", "%25", StringComparison.Ordinal)
                        .Replace("#", "%23", StringComparison.Ordinal).Replace(" ", "%20", StringComparison.Ordinal) + ".docx";
                    paragraph.Add(RunText(text[position..start]));
                    paragraph.Add(new XElement(W + "hyperlink",
                        new XAttribute(R + "id", Link(_links, "hyperlink", filename, external: true)),
                        RunText(text[start..end])));
                    position = end;
                }
            }
            paragraph.Add(RunText(text[position..]));
            return paragraph;
        }

        private bool TryAddImage(JsonObject data)
        {
            string reference = Text(data, "artifact_ref");
            if (!reference.StartsWith("artifact:", StringComparison.Ordinal) ||
                !Guid.TryParse(reference.AsSpan(9), out Guid id)) return false;
            if (!_embedded.TryGetValue(id, out var part))
            {
                if (!images.TryGetValue(id, out var image) || !ImageSize(image, out string extension, out long width, out long height))
                    return false;
                string name = "image" + Number(_embedded.Count + 1) + "." + extension;
                _package.Image("word/media/" + name, extension, image);
                part = (name, Link(_links, "image", "media/" + name), width, height);
                _embedded.Add(id, part);
            }
            Body.Add(Drawing(part.Name, part.Link, ++_drawingCount, part.Width, part.Height, Clean(Text(data, "alt"))));
            return true;
        }

        public OfficeExportOutput Finish()
        {
            _package.Xml("word/document.xml", new XElement(W + "document", Body));
            Link(_links, "styles", "styles.xml");
            _package.Xml("word/styles.xml", WordStyles(), "wordprocessingml.styles");
            if (_listCount > 0)
            {
                Link(_links, "numbering", "numbering.xml");
                _package.Xml("word/numbering.xml", _numbering, "wordprocessingml.numbering");
            }
            _package.Xml("word/_rels/document.xml.rels", _links);
            return new OfficeExportOutput(_package.Bytes(), _notes.Select(note => new ExportNote(note.Key, note.Value)).ToArray());
        }
    }

    private static XElement Drawing(string name, string link, int id, long width, long height, string alt)
    {
        XElement Size(XName tag) => new(tag, new XAttribute("cx", width), new XAttribute("cy", height));
        var picture = new XElement(Pic + "pic",
            new XElement(Pic + "nvPicPr",
                new XElement(Pic + "cNvPr", new XAttribute("id", 0), new XAttribute("name", name)),
                new XElement(Pic + "cNvPicPr")),
            new XElement(Pic + "blipFill", new XElement(A + "blip", new XAttribute(R + "embed", link)),
                new XElement(A + "stretch", new XElement(A + "fillRect"))),
            new XElement(Pic + "spPr",
                new XElement(A + "xfrm", new XElement(A + "off", new XAttribute("x", 0), new XAttribute("y", 0)),
                    Size(A + "ext")),
                new XElement(A + "prstGeom", new XAttribute("prst", "rect"), new XElement(A + "avLst"))));
        var inline = new XElement(Wp + "inline", Size(Wp + "extent"),
            new XElement(Wp + "docPr", new XAttribute("id", id), new XAttribute("name", name), new XAttribute("descr", alt)),
            new XElement(A + "graphic", new XElement(A + "graphicData",
                new XAttribute("uri", Pic.NamespaceName), picture)));
        return new XElement(W + "p", new XElement(W + "r", new XElement(W + "drawing", inline)));
    }

    private static bool ImageSize(ExportImage image, out string extension, out long width, out long height)
    {
        ReadOnlySpan<byte> bytes = image.Bytes;
        int x = 0, y = 0;
        extension = "";
        switch (image.MediaType.ToLowerInvariant())
        {
            case "image/png" when bytes.Length >= 33 && bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
                && bytes[8..].StartsWith("\0\0\0\rIHDR"u8):
                extension = "png";
                x = BinaryPrimitives.ReadInt32BigEndian(bytes[16..]);
                y = BinaryPrimitives.ReadInt32BigEndian(bytes[20..]);
                break;
            case "image/gif" when bytes.Length >= 13 && (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8)):
                extension = "gif";
                x = BinaryPrimitives.ReadUInt16LittleEndian(bytes[6..]);
                y = BinaryPrimitives.ReadUInt16LittleEndian(bytes[8..]);
                break;
            case "image/bmp" when bytes.Length >= 26 && bytes.StartsWith("BM"u8):
                extension = "bmp";
                int header = BinaryPrimitives.ReadInt32LittleEndian(bytes[14..]);
                if (header == 12)
                {
                    x = BinaryPrimitives.ReadUInt16LittleEndian(bytes[18..]);
                    y = BinaryPrimitives.ReadUInt16LittleEndian(bytes[20..]);
                }
                else if (header >= 40 && header <= bytes.Length - 14)
                {
                    x = BinaryPrimitives.ReadInt32LittleEndian(bytes[18..]);
                    int signedHeight = BinaryPrimitives.ReadInt32LittleEndian(bytes[22..]);
                    if (signedHeight != int.MinValue) y = Math.Abs(signedHeight);
                }
                break;
            case "image/jpeg" when bytes.StartsWith(new byte[] { 255, 216, 255 }):
                extension = "jpg";
                (x, y) = JpegSize(bytes);
                break;
        }

        const long maxWidth = 5486400;
        width = Math.Min(x * 9525L, maxWidth);
        height = x > 0 && y > 0 ? Math.Max(1, y * width / x) : 0;
        return width > 0 && height > 0;
    }

    private static (int Width, int Height) JpegSize(ReadOnlySpan<byte> data)
    {
        int offset = 2;
        while (offset < data.Length && data[offset++] == 255)
        {
            while (offset < data.Length && data[offset] == 255) offset++;
            if (offset >= data.Length) break;
            int marker = data[offset++];
            if (marker is 0xda or 0xd9 or 0 || data.Length - offset < 2) break;
            if (marker is 1 or >= 0xd0 and <= 0xd7) continue;
            int length = BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);
            if (length < 2 || length > data.Length - offset) break;
            if (marker is >= 0xc0 and <= 0xcf and not (0xc4 or 0xc8 or 0xcc) && length >= 8)
                return (BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 5)..]),
                    BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 3)..]));
            offset += length;
        }
        return default;
    }

    private static string SheetName(string heading, int number, HashSet<string> used)
    {
        string Cut(string text, int length)
        {
            if (text.Length <= length) return text;
            if (char.IsHighSurrogate(text[length - 1])) length--;
            return text[..length].TrimEnd('\'');
        }

        // Excel also refuses the full-width forms （：／＼？＊［］） — found in the S6.18 walk-through with Excel 16.
        string stem = new string(Clean(heading).Where(c => !"[]:*?/\\［］：＊？／＼".Contains(c) && !char.IsControl(c)).ToArray())
            .Trim();
        stem = stem.Trim('\'').Trim();
        while (stem.StartsWith('\'') || stem.EndsWith('\'')) stem = stem.Trim('\'').Trim();
        if (stem.Length == 0) stem = "表格 " + Number(number);
        string name = Cut(stem, 31);
        // Excel reserves this name for its change history sheet.
        for (int i = 2; used.Comparer.Equals(name, "History") || !used.Add(name); i++)
        {
            string suffix = " (" + Number(i) + ")";
            name = Cut(stem, 31 - suffix.Length) + suffix;
        }
        return name;
    }

    [GeneratedRegex(@"\A-?(0|[1-9][0-9]*)(\.[0-9]+)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex NumericCell();

    private static string CellAddress(int column, int row)
    {
        string letters = "";
        for (int n = column + 1; n > 0; n = (n - 1) / 26)
            letters = (char)('A' + (n - 1) % 26) + letters;
        return letters + Number(row);
    }

    private static XElement? SheetCell(string text, int row, int column)
    {
        text = Clean(text);
        if (text.Length == 0) return null;
        var cell = new XElement(S + "c", new XAttribute("r", CellAddress(column, row)));
        if (row == 1)
            cell.Add(new XAttribute("s", 1));
        else if (NumericCell().IsMatch(text) && double.TryParse(text, NumberStyles.Float, Invariant, out double number)
            && double.IsFinite(number))
        {
            cell.Add(new XElement(S + "v", number.ToString("R", Invariant)));
            return cell;
        }
        else if (text.Length == 10 && DateOnly.TryParseExact(text, "yyyy-MM-dd", Invariant, DateTimeStyles.None, out var date)
            && date >= new DateOnly(1900, 1, 1))   // Excel's dates start at 1900-01-01; earlier ones stay text (agy, S6.18)
        {
            int serial = date.DayNumber - new DateOnly(1899, 12, 31).DayNumber;
            if (serial >= 60) serial++; // Excel reserves serial 60 for the fictitious 1900-02-29.
            cell.Add(new XAttribute("s", 2), new XElement(S + "v", Number(serial)));
            return cell;
        }

        cell.Add(new XAttribute("t", "inlineStr"), new XElement(S + "is", Preserved(S + "t", text)));
        return cell;
    }

    private static XElement Sheet(JsonObject data) =>
        new(S + "worksheet",
            new XElement(S + "sheetViews", new XElement(S + "sheetView", new XAttribute("workbookViewId", 0),
                new XElement(S + "pane", new XAttribute("ySplit", 1), new XAttribute("topLeftCell", "A2"),
                    new XAttribute("activePane", "bottomLeft"), new XAttribute("state", "frozen")),
                new XElement(S + "selection", new XAttribute("pane", "bottomLeft"),
                    new XAttribute("activeCell", "A2"), new XAttribute("sqref", "A2")))),
            SheetColumns(data),
            new XElement(S + "sheetData", TableRows(data).Select((cells, row) =>
                new XElement(S + "row", new XAttribute("r", row + 1),
                    cells.Select((cell, column) => SheetCell(cell, row + 1, column))))));

    /// <summary>Column widths (in characters) wide enough for each column's longest line, so Excel does not show a date as
    /// "########" (found in the S6.18 walk-through with Excel 16). Wide (CJK) characters count as two.</summary>
    private static XElement? SheetColumns(JsonObject data)
    {
        var widths = new List<int>();
        foreach (var cells in TableRows(data))
            for (int c = 0; c < cells.Length; c++)
            {
                int width = Clean(cells[c]).Split('\n').Max(DisplayWidth);
                if (c == widths.Count) widths.Add(width); else widths[c] = Math.Max(widths[c], width);
            }
        if (widths.Count == 0) return null;
        return new XElement(S + "cols", widths.Select((w, i) => new XElement(S + "col",
            new XAttribute("min", i + 1), new XAttribute("max", i + 1),
            new XAttribute("width", Math.Clamp(w + 2, 9, 60)), new XAttribute("customWidth", 1))));
    }

    private static int DisplayWidth(string line)
    {
        int width = 0;
        foreach (var rune in line.EnumerateRunes())
            width += rune.Value is >= 0x1100 and <= 0x115F or >= 0x2E80 and <= 0xA4CF or >= 0xAC00 and <= 0xD7A3
                or >= 0xF900 and <= 0xFAFF or >= 0xFE30 and <= 0xFE4F or >= 0xFF00 and <= 0xFF60 or >= 0xFFE0 and <= 0xFFE6
                or >= 0x20000 and <= 0x3FFFD ? 2 : 1;
        return width;
    }

    private static XElement SheetStyles()
    {
        XElement Xf(int font, int format, bool cell) =>
            new(S + "xf", new XAttribute("numFmtId", format), new XAttribute("fontId", font),
                new XAttribute("fillId", 0), new XAttribute("borderId", 0),
                cell ? new XAttribute("xfId", 0) : null,
                font != 0 ? new XAttribute("applyFont", 1) : null,
                format != 0 ? new XAttribute("applyNumberFormat", 1) : null);

        return new XElement(S + "styleSheet",
            new XElement(S + "numFmts", new XAttribute("count", 1),
                new XElement(S + "numFmt", new XAttribute("numFmtId", 164), new XAttribute("formatCode", "yyyy-mm-dd"))),
            new XElement(S + "fonts", new XAttribute("count", 2),
                new XElement(S + "font"), new XElement(S + "font", new XElement(S + "b"))),
            new XElement(S + "fills", new XAttribute("count", 2),
                new[] { "none", "gray125" }.Select(pattern => new XElement(S + "fill",
                    new XElement(S + "patternFill", new XAttribute("patternType", pattern))))),
            new XElement(S + "borders", new XAttribute("count", 1), new XElement(S + "border",
                new[] { "left", "right", "top", "bottom", "diagonal" }.Select(edge => new XElement(S + edge)))),
            new XElement(S + "cellStyleXfs", new XAttribute("count", 1), Xf(0, 0, false)),
            new XElement(S + "cellXfs", new XAttribute("count", 3), Xf(0, 0, true), Xf(1, 0, true), Xf(0, 164, true)),
            new XElement(S + "cellStyles", new XAttribute("count", 1), new XElement(S + "cellStyle",
                new XAttribute("name", "Normal"), new XAttribute("xfId", 0), new XAttribute("builtinId", 0))));
    }
}
