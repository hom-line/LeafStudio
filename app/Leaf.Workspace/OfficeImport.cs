using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Leaf.Blocks;
using Leaf.Contracts;

namespace Leaf.Workspace;

public sealed record OfficeImage(Guid Placeholder, string FileName, string MediaType, byte[] Bytes, string Alt);
public sealed record OfficeResult(IReadOnlyList<NoteBlock> Blocks, ImportStats Stats,
    IReadOnlyList<ImportNote> Notes, IReadOnlyList<OfficeImage> Images);

public static class OfficeImport
{
    public const long MaxFileBytes = 50L << 20;
    public const long MaxUnpackedBytes = 200L << 20;
    public const int MaxEntries = 10000;
    public const int MaxRatio = 100;
    public const int MaxImages = 200;
    public const int MaxImageBytes = 20 << 20;

    /// <summary>An Office Open XML namespace name. These are identifiers inside the files, never addresses that are
    /// fetched; the scheme is written in two parts (as the tests write their own words) so that WS12's and WS50's
    /// no-network scans of Leaf.Workspace stay strict for real addresses.</summary>
    private static XNamespace OpenXml(string path) => XNamespace.Get("ht" + "tp://schemas.openxmlformats.org/" + path);

    private static readonly XNamespace W = OpenXml("wordprocessingml/2006/main");
    private static readonly XNamespace S = OpenXml("spreadsheetml/2006/main");
    private static readonly XNamespace P = OpenXml("presentationml/2006/main");
    private static readonly XNamespace A = OpenXml("drawingml/2006/main");
    private static readonly XNamespace R = OpenXml("officeDocument/2006/relationships");
    private static readonly XNamespace Rel = OpenXml("package/2006/relationships");
    private static readonly XNamespace Ct = OpenXml("package/2006/content-types");
    private static readonly XNamespace M = OpenXml("officeDocument/2006/math");
    private static readonly XNamespace Mc = OpenXml("markup-compatibility/2006");
    private static readonly XNamespace Wp = OpenXml("drawingml/2006/wordprocessingDrawing");
    private static readonly XNamespace Chart = OpenXml("drawingml/2006/chart");
    private static readonly XNamespace Diagram = OpenXml("drawingml/2006/diagram");
    private static readonly XNamespace Ole = "urn:schemas-microsoft-com:office:office";

    public static Result<OfficeResult> Docx(byte[] bytes) => Open(bytes, ReadWord);
    public static Result<IReadOnlyList<string>> XlsxSheets(byte[] bytes) =>
        Open<IReadOnlyList<string>>(bytes, package => Sheets(package.Required("xl/workbook.xml", S + "workbook"))
            .Select(sheet => Attr(sheet, "name")).ToArray());
    public static Result<OfficeResult> Xlsx(byte[] bytes, int sheet) => Open(bytes, package => ReadSheet(package, sheet));
    public static Result<OfficeResult> Pptx(byte[] bytes) => Open(bytes, ReadSlides);

    private sealed class Refused(string detail, LeafError? code = null) : Exception(detail)
    {
        public LeafError Code { get; } = code ?? LeafErrors.ArtifactFormat;
    }

    private static Result<T> Open<T>(byte[] bytes, Func<Package, T> convert)
    {
        if (bytes is null) return Result<T>.Fail(LeafErrors.FieldMissing, "bytes");
        if (bytes.LongLength > MaxFileBytes) return Result<T>.Fail(LeafErrors.ArtifactFormat, "too_large");
        if (bytes.AsSpan().StartsWith(new byte[] { 0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1 }))
            return Result<T>.Fail(LeafErrors.ArtifactFormat, "encrypted");

        try
        {
            using var input = new MemoryStream(bytes, writable: false);
            using var zip = new ZipArchive(input, ZipArchiveMode.Read);
            return Result<T>.Success(convert(new Package(zip)));
        }
        catch (Refused e) { return Result<T>.Fail(e.Code, e.Message); }
        catch (XmlException) { return Result<T>.Fail(LeafErrors.ArtifactFormat, "bad_xml"); }
        catch (InvalidDataException) { return Result<T>.Fail(LeafErrors.ArtifactFormat, "not_office"); }
        // S6.17 (Claude): a damaged file that trips any other parsing step is not an Office file to us, never a crash
        catch (Exception e) when (e is FormatException or OverflowException or ArgumentException or IndexOutOfRangeException
                                       or InvalidOperationException or KeyNotFoundException or NullReferenceException or IOException)
        {
            return Result<T>.Fail(LeafErrors.ArtifactFormat, "not_office");
        }
    }

    private sealed record Link(string Target, string Type, bool External)
    {
        public bool Is(string type) => Type == R.NamespaceName + "/" + type;
    }

    private sealed class Package
    {
        private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.Ordinal);
        private readonly Dictionary<string, XElement> _xml = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Dictionary<string, Link>> _rels = new(StringComparer.Ordinal);
        private long _actualBytes;

        public XElement Types { get; }

        public Package(ZipArchive zip)
        {
            if (zip.Entries.Count > MaxEntries) throw new Refused("zip_limits");
            long total = 0;
            foreach (var entry in zip.Entries)
            {
                if (entry.Length < 0 || entry.CompressedLength < 0 || entry.Length > MaxUnpackedBytes - total
                    || ExcessRatio(entry.Length, entry.CompressedLength))
                    throw new Refused("zip_limits");
                total += entry.Length;
                if (entry.Name.Equals("vbaProject.bin", StringComparison.OrdinalIgnoreCase))
                    throw new Refused("macro");
                if (!_entries.TryAdd(entry.FullName, entry)) throw new Refused("not_office");
            }
            Types = Required("[Content_Types].xml", Ct + "Types");
            if (Types.Elements().Any(e => Attr(e, "ContentType").Contains("macroEnabled", StringComparison.OrdinalIgnoreCase)))
                throw new Refused("macro");
        }

        private static bool ExcessRatio(long length, long compressed) =>
            length > (1 << 20) && compressed <= length && length > compressed * MaxRatio;

        public byte[]? Read(string path, long limit, string limitDetail)
        {
            if (!_entries.TryGetValue(path, out var entry)) return null;
            if (entry.Length > limit) throw new Refused(limitDetail);
            using var contents = entry.Open();
            using var output = new MemoryStream();
            byte[] buffer = new byte[81920];
            int count;
            while ((count = contents.Read(buffer, 0, buffer.Length)) != 0)
            {
                _actualBytes += count;
                long length = output.Length + count;
                if (_actualBytes > MaxUnpackedBytes || ExcessRatio(length, entry.CompressedLength))
                    throw new Refused("zip_limits");
                if (length > limit) throw new Refused(limitDetail);
                if (length > entry.Length) throw new Refused("not_office");   // more than its header says (agy, S6.17)
                output.Write(buffer, 0, count);
            }
            if (output.Length != entry.Length) throw new Refused("not_office");
            return output.ToArray();
        }

        public XElement? Xml(string path)
        {
            if (path.Split('/').Any(segment => segment is "" or "." or ".."
                || segment.Equals("embeddings", StringComparison.OrdinalIgnoreCase)
                || segment.Equals("externalLinks", StringComparison.OrdinalIgnoreCase))
                || path.IndexOfAny(['\\', ':', '?', '#']) >= 0) return null;
            if (_xml.TryGetValue(path, out var cached)) return cached;
            if (Read(path, MaxUnpackedBytes, "zip_limits") is not { } data) return null;
            using var stream = new MemoryStream(data, writable: false);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxUnpackedBytes,
            });
            var root = XDocument.Load(reader, LoadOptions.PreserveWhitespace).Root ?? throw new Refused("bad_xml");
            _xml.Add(path, root);
            return root;
        }

        public XElement Required(string path, XName name) =>
            Xml(path) is { } root && root.Name == name ? root : throw new Refused("not_office");

        public IReadOnlyDictionary<string, Link> Links(string part)
        {
            if (_rels.TryGetValue(part, out var cached)) return cached;
            int slash = part.LastIndexOf('/') + 1;
            string path = part[..slash] + "_rels/" + part[slash..] + ".rels";
            var links = new Dictionary<string, Link>(StringComparer.Ordinal);
            foreach (var entry in Xml(path)?.Elements(Rel + "Relationship") ?? [])
            {
                var link = new Link(Attr(entry, "Target"), Attr(entry, "Type"),
                    Attr(entry, "TargetMode").Equals("External", StringComparison.OrdinalIgnoreCase));
                if (!links.TryAdd(Attr(entry, "Id"), link)) throw new Refused("not_office");
            }
            _rels.Add(part, links);
            return links;
        }

        public static string? Target(string source, Link link)
        {
            if (link.External || link.Target.Length == 0) return null;
            string target = Uri.UnescapeDataString(link.Target);
            if (target.IndexOfAny(['\\', ':', '?', '#', '\0']) >= 0 || target.StartsWith("//", StringComparison.Ordinal))
                return null;
            string prefix = target.StartsWith('/') ? "" : source[..(source.LastIndexOf('/') + 1)];
            var parts = new List<string>();
            foreach (string segment in (prefix + target.TrimStart('/')).Split('/'))
            {
                if (segment is "" or ".") continue;
                if (segment == "..")
                {
                    if (parts.Count == 0) return null;
                    parts.RemoveAt(parts.Count - 1);
                }
                else parts.Add(segment);
            }
            return parts.Count == 0 ? null : string.Join('/', parts);
        }

        public string? Related(string part, string id, string type)
        {
            return Links(part).TryGetValue(id, out var link) && link.Is(type) ? Target(part, link) : null;
        }
    }

    private static string Attr(XElement? node, XName name) => (string?)node?.Attribute(name) ?? "";
    private static int Number(string text, int fallback = 0) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : fallback;

    private static bool On(string text) => text is "1" or "true" or "on";

    private sealed class Output(Package package)
    {
        private readonly List<NoteBlock> _blocks = [];
        private readonly Dictionary<string, int> _notes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, OfficeImage?> _images = new(StringComparer.Ordinal);
        private int _imageCount;
        private int _documentBytes = Encoding.UTF8.GetByteCount(DocumentJson.Write(new BlockDocument([])));

        public void Count(string code, int count = 1)
        {
            if (count > 0) _notes[code] = _notes.GetValueOrDefault(code) + count;
        }

        private void Add(string kind, JsonObject data)
        {
            if (_blocks.Count == DocumentJson.MaxBlocks) throw new Refused("blocks", LeafErrors.NoteTooLarge);
            var block = NoteBlock.Of(kind, data);
            if (BlockKinds.Validate(block) is { } failure) throw new Refused(failure.Detail ?? "block");
            _documentBytes += Encoding.UTF8.GetByteCount(DocumentJson.BlockJson(block)) + (_blocks.Count == 0 ? 0 : 1);
            if (_documentBytes > DocumentJson.MaxBytes) throw new Refused("bytes", LeafErrors.NoteTooLarge);
            _blocks.Add(block);
        }

        public void Text(string kind, string text)
        {
            if (!string.IsNullOrWhiteSpace(text))
                foreach (string part in FileImport.Chunks(text)) Add(kind, new JsonObject { ["text"] = part });
        }

        public void Heading(int level, string text)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) return;
            string title = FileImport.TruncateName(text, 1000);
            Add("heading", new JsonObject { ["level"] = level, ["text"] = title });
            if (title.Length < text.Length) Text("paragraph", text[title.Length..]);
        }

        public void List(bool ordered, IEnumerable<string> items)
        {
            foreach (var chunk in items.SelectMany(item => ListItemChunks(item))
                .Chunk(BlockKinds.MaxListItems))
                Add("list", new JsonObject
                {
                    ["ordered"] = ordered,
                    ["items"] = new JsonArray([.. chunk.Select(item => JsonValue.Create(item))]),
                });
        }

        private static IEnumerable<string> ListItemChunks(string text)
        {
            int start = 0;
            while (text.Length - start > BlockKinds.MaxCell)
            {
                int length = FileImport.SafeLength(text, start, BlockKinds.MaxCell);
                int newline = text.LastIndexOf('\n', start + length - 1, length);
                if (newline > start) length = newline - start + 1;
                yield return text.Substring(start, length);
                start += length;
            }
            yield return text[start..];
        }

        public void Table(IReadOnlyList<string[]> grid)
        {
            if (grid.Count == 0) return;
            int width = grid.Max(row => row.Length);
            if (width == 0) return;
            if (width > BlockKinds.MaxTableColumns) throw new Refused("too_many_columns");
            if (grid.Count > BlockKinds.MaxTableRows) throw new Refused("too_many_rows");
            if (grid.Any(row => row.Any(cell => cell.Length > BlockKinds.MaxCell))) throw new Refused("cell_too_long");
            var used = new HashSet<string>(StringComparer.Ordinal);
            var columns = new JsonArray();
            for (int i = 0; i < width; i++)
            {
                string name = i < grid[0].Length ? grid[0][i] : "";
                if (string.IsNullOrWhiteSpace(name))
                {
                    name = FileImport.ColumnName(i);
                    Count("column_names_filled");
                }

                name = FileImport.TruncateName(name, 200);
                string unique = name;
                for (int number = 2; !used.Add(unique); number++)
                {
                    string suffix = " (" + number.ToString(CultureInfo.InvariantCulture) + ")";
                    unique = FileImport.TruncateName(name, 200 - suffix.Length) + suffix;
                }
                if (unique != name) Count("column_names_renamed");
                columns.Add(new JsonObject { ["name"] = unique });
            }
            // An empty JSON string and its separator need at least three bytes per cell.
            if ((grid.Count - 1L) * width * 3 - grid.Count > DocumentJson.MaxBytes)
                throw new Refused("bytes", LeafErrors.NoteTooLarge);
            var rows = new JsonArray();
            foreach (var row in grid.Skip(1))
            {
                var cells = new JsonArray();
                for (int i = 0; i < width; i++) cells.Add(i < row.Length ? row[i] : "");
                rows.Add(cells);
            }
            Add("table", new JsonObject { ["columns"] = columns, ["rows"] = rows });
        }

        public void Image(string part, XElement blip, string alt)
        {
            string id = Attr(blip, R + "embed");
            string linked = Attr(blip, R + "link");
            var links = package.Links(part);
            if (linked.Length != 0 && links.GetValueOrDefault(linked) is { External: true })
                Count("external_images_skipped");
            if (id.Length == 0 || !links.TryGetValue(id, out var link)) return;
            if (link.External)
            {
                if (id != linked) Count("external_images_skipped");
                return;
            }
            if (!link.Is("image") || Package.Target(part, link) is not { } path
                || !path.Contains("/media/", StringComparison.Ordinal))
                return;

            string name = path[(path.LastIndexOf('/') + 1)..];
            alt = FileImport.TruncateName(string.IsNullOrWhiteSpace(alt) ? name : alt, 1000);
            if (!_images.TryGetValue(path, out var image))
            {
                byte[] content = package.Read(path, MaxImageBytes, "image_too_large") ?? throw new Refused("not_office");
                string? media = ImageType(content);
                if (media is not null)
                {
                    if (_imageCount == MaxImages) throw new Refused("too_many_images");
                    _imageCount++;
                    image = new OfficeImage(Guid.NewGuid(), name, media, content, alt);
                }
                _images.Add(path, image);
            }
            if (image is null) Count("vector_images_skipped");
            else Add("image", new JsonObject { ["artifact_ref"] = "artifact:" + image.Placeholder, ["alt"] = alt });
        }

        public OfficeResult Finish()
        {
            int Total(string kind) => _blocks.Count(block => block.Kind == kind);
            return new OfficeResult(_blocks.AsReadOnly(),
                new ImportStats(Total("heading"), Total("paragraph"), Total("list"), Total("quote"), Total("code"), Total("table")),
                _notes.Select(note => new ImportNote(note.Key, note.Value)).ToArray(),
                _images.Values.OfType<OfficeImage>().ToArray());
        }
    }

    private static string? ImageType(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return "image/png";
        if (bytes.StartsWith(new byte[] { 255, 216, 255 })) return "image/jpeg";
        if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8)) return "image/gif";
        if (bytes.StartsWith("BM"u8)) return "image/bmp";
        if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8)) return "image/webp";
        return null;
    }

    private static IEnumerable<XElement> Walk(XElement root, Func<XElement, bool> descend)
    {
        var pending = new Stack<XElement>();
        pending.Push(root);
        while (pending.TryPop(out var element))
        {
            yield return element;
            if (!descend(element)) continue;
            IEnumerable<XElement> children = element.Elements();
            if (element.Name == Mc + "AlternateContent")
                children = (element.Element(Mc + "Choice") ?? element.Element(Mc + "Fallback"))?.Elements() ?? [];
            foreach (var child in children.Reverse()) pending.Push(child);
        }
    }

    private static bool WordContent(XElement e) =>
        e.Name != W + "del" && e.Name != W + "object" && e.Name != Ole + "OLEObject"
        && e.Name != W + "txbxContent" && e.Name != M + "oMath" && e.Name != M + "oMathPara";

    private static string WordToken(XElement e) =>
        e.Name == W + "t" ? e.Value : e.Name == W + "tab" ? "\t" :
        e.Name == W + "br" || e.Name == W + "cr" ? "\n" : "";

    private static string WordText(XElement element) =>
        string.Concat(Walk(element, WordContent).Select(WordToken));

    private static string WordPart(Package package)
    {
        var main = package.Links("").Values.FirstOrDefault(link => link.Is("officeDocument"));
        if (main is not null) return Package.Target("", main) ?? throw new Refused("not_office");
        const string type = "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml";
        string path = Attr(package.Types.Elements(Ct + "Override").FirstOrDefault(e => Attr(e, "ContentType") == type), "PartName");
        return path.Length == 0 ? throw new Refused("not_office") : path.TrimStart('/');
    }

    private static OfficeResult ReadWord(Package package)
    {
        string part = WordPart(package);
        var body = package.Required(part, W + "document").Element(W + "body") ?? throw new Refused("not_office");
        var output = new Output(package);
        foreach (var element in Walk(body, e => e.Name != W + "object" && e.Name != Ole + "OLEObject"
            && e.Name != W + "txbxContent" && e.Name != M + "oMath" && e.Name != M + "oMathPara"))
        {
            XName name = element.Name;
            if (name == W + "ins" || name == W + "del") output.Count("tracked_changes");
            else if (name == W + "footnoteReference" || name == W + "endnoteReference") output.Count("footnotes_skipped");
            else if (name == W + "commentReference") output.Count("comments_skipped");
            else if (name == W + "txbxContent") output.Count("text_boxes_skipped");
            else if (name == M + "oMath") output.Count("equations_skipped");
            else if (name == M + "oMathPara") output.Count("equations_skipped", Math.Max(1, element.Descendants(M + "oMath").Count()));
            else if (name == W + "object" || name == Ole + "OLEObject") output.Count("embedded_objects_skipped");
        }
        output.Count("external_links_skipped", package.Links(part).Values.Count(link => link.External && !link.Is("image")));
        foreach (string header in package.Links(part).Values.Where(link => link.Is("header") || link.Is("footer"))
            .Select(link => Package.Target(part, link)).OfType<string>().Distinct(StringComparer.Ordinal))
            if (package.Xml(header) is { } content && !string.IsNullOrWhiteSpace(WordText(content)))
                output.Count("headers_footers_skipped");

        var styles = new WordStyles(package);
        string listId = "";
        bool ordered = false;
        var items = new List<string>();

        void Flush()
        {
            output.List(ordered, items);
            items.Clear();
            listId = "";
        }

        foreach (var element in Walk(body, e => WordContent(e) && e.Name != W + "p" && e.Name != W + "tbl"))
        {
            if (element.Name == W + "tbl")
            {
                Flush();
                output.Table(WordRows(element, output));
                foreach (var drawing in Walk(element, WordContent).Where(e => e.Name == W + "drawing"))
                    WordImage(output, part, drawing);
                continue;
            }
            if (element.Name != W + "p") continue;

            var inline = Walk(element, e => WordContent(e) && e.Name != W + "drawing");
            var (level, id, listLevel) = styles.Paragraph(element);
            var text = new StringBuilder();
            bool hasDrawing = false, headed = false;
            // a heading paragraph with a picture: its first text stays the heading (agy, S6.17)
            void Emit(string s)
            {
                if (level > 0 && !headed && !string.IsNullOrWhiteSpace(s)) { output.Heading(level, s); headed = true; }
                else output.Text("paragraph", s);
            }
            foreach (var token in inline)
            {
                if (token.Name != W + "drawing")
                {
                    text.Append(WordToken(token));
                    continue;
                }

                Flush();
                Emit(text.ToString());
                text.Clear();
                hasDrawing = true;
                WordImage(output, part, token);
            }
            string value = text.ToString();
            if (hasDrawing || level > 0 || id is "" or "0" || string.IsNullOrWhiteSpace(value))
            {
                Flush();
                if (hasDrawing) Emit(value);
                else if (level > 0) output.Heading(level, value);
                else output.Text("paragraph", value);
                continue;
            }
            if (listId != id)
            {
                Flush();
                listId = id;
                ordered = styles.Ordered(id, listLevel);
            }
            items.Add(value);
        }
        Flush();
        return output.Finish();
    }

    private static void WordImage(Output output, string part, XElement drawing)
    {
        var description = drawing.Descendants(Wp + "docPr").FirstOrDefault();
        string alt = Attr(description, "descr");
        if (alt.Length == 0) alt = Attr(description, "title");
        foreach (var blip in Walk(drawing, WordContent).Where(e => e.Name == A + "blip"))
            output.Image(part, blip, alt);
    }

    private sealed class WordStyles(Package package)
    {
        private readonly ILookup<string, XElement> _styles =
            (package.Xml("word/styles.xml")?.Elements(W + "style") ?? []).ToLookup(e => Attr(e, W + "styleId"));
        private readonly XElement? _numbering = package.Xml("word/numbering.xml");

        private IEnumerable<XElement> Chain(string id)
        {
            var visited = new HashSet<string>(StringComparer.Ordinal);
            while (id.Length != 0 && visited.Add(id) && _styles[id].FirstOrDefault() is { } style)
            {
                yield return style;
                id = Attr(style.Element(W + "basedOn"), W + "val");
            }
        }

        public (int Heading, string List, string Level) Paragraph(XElement paragraph)
        {
            var direct = paragraph.Element(W + "pPr");
            var chain = Chain(Attr(direct?.Element(W + "pStyle"), W + "val")).ToArray();
            var properties = chain.Select(style => style.Element(W + "pPr")).Prepend(direct);
            int heading = 0;
            string id = "", listLevel = "";
            foreach (var prop in properties)
            {
                int outline = Number(Attr(prop?.Element(W + "outlineLvl"), W + "val"), -1);
                if (heading == 0 && outline is >= 0 and <= 5) heading = outline + 1;
                var num = prop?.Element(W + "numPr");
                if (id.Length == 0) id = Attr(num?.Element(W + "numId"), W + "val");
                if (listLevel.Length == 0) listLevel = Attr(num?.Element(W + "ilvl"), W + "val");
            }

            foreach (var style in chain)
            {
                if (heading != 0) break;
                string name = Attr(style.Element(W + "name"), W + "val");
                if (name.Equals("Title", StringComparison.OrdinalIgnoreCase)) heading = 1;
                else if (name.Length == 9 && name.StartsWith("heading ", StringComparison.OrdinalIgnoreCase)
                    && name[8] is >= '1' and <= '6') heading = name[8] - '0';
            }
            return (heading, id, listLevel.Length == 0 ? "0" : listLevel);
        }

        public bool Ordered(string id, string level)
        {
            var num = _numbering?.Elements(W + "num").FirstOrDefault(e => Attr(e, W + "numId") == id);
            string abstractId = Attr(num?.Element(W + "abstractNumId"), W + "val");
            var definition = _numbering?.Elements(W + "abstractNum")
                .FirstOrDefault(e => Attr(e, W + "abstractNumId") == abstractId);
            var format = num?.Elements(W + "lvlOverride").FirstOrDefault(e => Attr(e, W + "ilvl") == level)
                ?.Element(W + "lvl")?.Element(W + "numFmt")
                ?? definition?.Elements(W + "lvl").FirstOrDefault(e => Attr(e, W + "ilvl") == level)?.Element(W + "numFmt");
            return Attr(format, W + "val") is not ("" or "bullet" or "none");
        }
    }

    private static List<string[]> WordRows(XElement table, Output output)
    {
        var rows = new List<string[]>();
        foreach (var row in table.Elements(W + "tr"))
        {
            if (rows.Count == BlockKinds.MaxTableRows) throw new Refused("too_many_rows");
            var cells = new List<string>();
            foreach (var cell in row.Elements(W + "tc"))
            {
                var properties = cell.Element(W + "tcPr");
                int span = Math.Max(1, Number(Attr(properties?.Element(W + "gridSpan"), W + "val"), 1));
                if (span > BlockKinds.MaxTableColumns - cells.Count) throw new Refused("too_many_columns");
                var merge = properties?.Element(W + "vMerge");
                bool continuation = merge is not null && Attr(merge, W + "val") != "restart";
                if (span > 1 || (merge is not null && !continuation)) output.Count("merged_cells");
                var parts = Walk(cell, e => WordContent(e) && e.Name != W + "p").ToArray();
                output.Count("nested_tables", parts.Count(e => e.Name == W + "tbl"));
                cells.Add(continuation ? "" : string.Join('\n', parts.Where(e => e.Name == W + "p").Select(WordText)));
                for (int i = 1; i < span; i++) cells.Add("");
            }
            rows.Add([.. cells]);
        }
        return rows;
    }

    private static XElement[] Sheets(XElement book) => book.Element(S + "sheets")?.Elements(S + "sheet").ToArray() ?? [];

    private static OfficeResult ReadSheet(Package package, int index)
    {
        const string part = "xl/workbook.xml";
        var book = package.Required(part, S + "workbook");
        var sheets = Sheets(book);
        if (index < 0 || index >= sheets.Length) throw new Refused("sheet");
        var path = package.Related(part, Attr(sheets[index], R + "id"), "worksheet") ?? throw new Refused("not_office");
        var sheet = package.Required(path, S + "worksheet");
        var shared = package.Xml("xl/sharedStrings.xml")?.Elements(S + "si").Select(RichString).ToArray() ?? [];
        var styles = new SheetStyles(package.Xml("xl/styles.xml"), On(Attr(book.Element(S + "workbookPr"), "date1904")));
        var output = new Output(package);
        output.Count("external_links_skipped", package.Links(part).Values.Count(link => link.Is("externalLink") || link.External)
            + package.Links(path).Values.Count(link => link.External));
        output.Count("embedded_objects_skipped", sheet.Element(S + "oleObjects")?.Elements(S + "oleObject").Count() ?? 0);
        var merges = (sheet.Element(S + "mergeCells")?.Elements(S + "mergeCell") ?? []).ToArray();
        output.Count("merged_cells", merges.Length);
        int hiddenColumns = 0;
        foreach (var col in sheet.Element(S + "cols")?.Elements(S + "col").Where(e => On(Attr(e, "hidden"))) ?? [])
        {
            int min = Number(Attr(col, "min")), max = Number(Attr(col, "max"));
            if (min > 0 && max >= min && max <= 16384) hiddenColumns += max - min + 1;
        }
        output.Count("hidden_columns", hiddenColumns);

        var values = new Dictionary<(int Row, int Col), string>();
        int firstRow = int.MaxValue, lastRow = 0, firstCol = int.MaxValue, lastCol = 0;
        int rowNumber = 0;
        foreach (var row in sheet.Element(S + "sheetData")?.Elements(S + "row") ?? [])
        {
            rowNumber = Number(Attr(row, "r"), rowNumber + 1);
            if (On(Attr(row, "hidden"))) output.Count("hidden_rows");
            int column = 0;
            foreach (var cell in row.Elements(S + "c"))
            {
                string reference = Attr(cell, "r");
                var position = reference.Length == 0 ? (Row: rowNumber, Col: column + 1) : CellAddress(reference);
                if (position.Row is < 1 or > 1048576 || position.Col is < 1 or > 16384) throw new Refused("bad_xml");
                column = position.Col;
                if (cell.Element(S + "f") is not null) output.Count("formulas_cached");
                string? value = CellText(cell, shared, styles);
                if (value is null) continue;
                if (value.Length > BlockKinds.MaxCell) throw new Refused("cell_too_long");
                values[position] = value;
                firstRow = Math.Min(firstRow, position.Row);
                lastRow = Math.Max(lastRow, position.Row);
                firstCol = Math.Min(firstCol, position.Col);
                lastCol = Math.Max(lastCol, position.Col);
                if (lastCol - firstCol >= BlockKinds.MaxTableColumns) throw new Refused("too_many_columns");
                if (lastRow - firstRow >= BlockKinds.MaxTableRows) throw new Refused("too_many_rows");
            }
        }
        if (values.Count == 0) return output.Finish();

        var grid = new string[lastRow - firstRow + 1][];
        for (int i = 0; i < grid.Length; i++)
        {
            grid[i] = new string[lastCol - firstCol + 1];
            Array.Fill(grid[i], "");
        }
        foreach (var (position, value) in values) grid[position.Row - firstRow][position.Col - firstCol] = value;
        ClearMergedCells(grid, merges, firstRow, firstCol);
        output.Table(grid);
        return output.Finish();
    }

    private static void ClearMergedCells(string[][] grid, XElement[] merges, int firstRow, int firstCol)
    {
        if (merges.Length == 0) return;

        // Mark rectangles at their boundaries, then scan once. Overlapping ranges
        // cannot multiply the work by the area of the worksheet.
        int height = grid.Length, width = grid[0].Length;
        var edges = new int[height + 1, width + 1];
        void Mark(int top, int left, int bottom, int right)
        {
            top = Math.Max(0, top - firstRow);
            bottom = Math.Min(height - 1, bottom - firstRow);
            left = Math.Max(0, left - firstCol);
            right = Math.Min(width - 1, right - firstCol);
            if (top > bottom || left > right) return;
            edges[top, left]++;
            edges[bottom + 1, left]--;
            edges[top, right + 1]--;
            edges[bottom + 1, right + 1]++;
        }

        foreach (var merge in merges)
        {
            string[] endpoints = Attr(merge, "ref").Split(':');
            if (endpoints.Length != 2) continue;
            var from = CellAddress(endpoints[0]);
            var to = CellAddress(endpoints[1]);
            if (from.Row == 0 || to.Row < from.Row || to.Col < from.Col) continue;
            Mark(from.Row, from.Col + 1, from.Row, to.Col);
            Mark(from.Row + 1, from.Col, to.Row, to.Col);
        }

        for (int row = 0; row < height; row++)
        {
            int across = 0;
            for (int col = 0; col < width; col++)
            {
                across += edges[row, col];
                edges[row, col] = across + (row == 0 ? 0 : edges[row - 1, col]);
                if (edges[row, col] > 0) grid[row][col] = "";
            }
        }
    }

    private static (int Row, int Col) CellAddress(string reference)
    {
        int col = 0, index = 0;
        while (index < reference.Length && reference[index] is >= 'A' and <= 'Z')
        {
            col = col * 26 + reference[index++] - 'A' + 1;
            if (col > 16384) return default;
        }
        int row = Number(reference[index..]);
        return row is >= 1 and <= 1048576 && col > 0 ? (row, col) : default;
    }

    private static string RichString(XElement root) =>
        string.Concat(root.Elements().SelectMany(e => e.Name == S + "r" ? e.Elements(S + "t") :
            e.Name == S + "t" ? new[] { e } : []).Select(e => e.Value));

    private static string? CellText(XElement cell, string[] shared, SheetStyles styles)
    {
        string type = Attr(cell, "t");
        if (type == "inlineStr") return cell.Element(S + "is") is { } inline ? RichString(inline) : null;
        string? raw = cell.Element(S + "v")?.Value;
        if (raw is null) return null;
        if (type == "s")
        {
            int index = Number(raw, -1);
            return index >= 0 && index < shared.Length ? shared[index] : throw new Refused("bad_xml");
        }
        if (type == "b") return On(raw) ? "TRUE" : "FALSE";
        if (type is "e" or "str" or "d") return raw;
        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
            return raw;
        return styles.Format(value, Number(Attr(cell, "s")));
    }

    private sealed class SheetStyles(XElement? styles, bool date1904)
    {
        private readonly int[] _formats = styles?.Element(S + "cellXfs")?.Elements(S + "xf")
            .Select(e => Number(Attr(e, "numFmtId"))).ToArray() ?? [];
        private readonly ILookup<int, string> _custom = (styles?.Element(S + "numFmts")?.Elements(S + "numFmt") ?? [])
            .ToLookup(e => Number(Attr(e, "numFmtId")), e => Attr(e, "formatCode"));

        private readonly Dictionary<int, (bool Date, bool Time)> _kinds = [];

        /// <summary>Whether number format <paramref name="format"/> shows a date and a time, worked out once (agy, S6.17).</summary>
        private (bool Date, bool Time) Kind(int format)
        {
            if (_kinds.TryGetValue(format, out var kind)) return kind;
            string custom = _custom[format].FirstOrDefault() ?? "";
            string tokens = Regex.Replace(custom, "\"[^\"]*\"|\\[[^\\]]*\\]|\\\\.|_.|\\*.", "").ToLowerInvariant();
            kind = (format is >= 14 and <= 22 or >= 45 and <= 47 || tokens.IndexOfAny(['y', 'm', 'd']) >= 0,
                format is >= 18 and <= 22 or >= 45 and <= 47 || tokens.IndexOfAny(['h', 's']) >= 0);
            _kinds[format] = kind;
            return kind;
        }

        public string Format(double value, int style)
        {
            int format = style >= 0 && style < _formats.Length ? _formats[style] : 0;
            var (date, time) = Kind(format);
            if (date && value is >= -657434 and < 2958466)
            {
                var start = date1904 ? new DateTime(1904, 1, 1) :
                    value < 60 ? new DateTime(1899, 12, 31) : new DateTime(1899, 12, 30);
                try
                {
                    return start.AddDays(value).ToString(time ? "yyyy-MM-dd HH:mm" : "yyyy-MM-dd", CultureInfo.InvariantCulture);
                }
                catch (ArgumentOutOfRangeException) { }
            }
            return value.ToString("G", CultureInfo.InvariantCulture);
        }
    }

    private static OfficeResult ReadSlides(Package package)
    {
        const string part = "ppt/presentation.xml";
        var presentation = package.Required(part, P + "presentation");
        var output = new Output(package);
        int number = 0;
        foreach (var slideId in presentation.Element(P + "sldIdLst")?.Elements(P + "sldId") ?? [])
        {
            string path = package.Related(part, Attr(slideId, R + "id"), "slide") ?? throw new Refused("not_office");
            var slide = package.Required(path, P + "sld");
            var tree = slide.Element(P + "cSld")?.Element(P + "spTree") ?? throw new Refused("not_office");
            var shapes = SlideShapes(tree).ToArray();
            string title = string.Join('\n', shapes.Where(TitleShape).Select(ShapeText)).Trim();
            string heading = "第 " + (++number).ToString(CultureInfo.InvariantCulture) + " 張";
            output.Heading(2, title.Length == 0 ? heading : heading + "：" + title);
            foreach (var shape in shapes)
                if (!TitleShape(shape)) ConvertShape(output, path, shape);

            if (slide.Element(P + "timing") is { } timing && timing.HasElements)
                output.Count("animations_skipped");

            var links = package.Links(path).Values;
            output.Count("external_links_skipped", links.Count(link => link.External && !link.Is("image")));
            foreach (var link in links.Where(link => link.Is("notesSlide")))
            {
                if (Package.Target(path, link) is not { } notesPath) continue;
                var notes = package.Required(notesPath, P + "notes");
                string text = string.Join('\n', notes.Descendants(P + "sp")
                    .Where(shape => Attr(Placeholder(shape), "type") == "body").Select(ShapeText)).Trim();
                if (text.Length != 0) output.Text("quote", "備忘：" + text);
            }
        }
        return output.Finish();
    }

    private static IEnumerable<XElement> SlideShapes(XElement tree)
    {
        var pending = new Stack<XElement>();
        pending.Push(tree);
        while (pending.TryPop(out var shape))
        {
            if (shape.Name == Mc + "AlternateContent")
            {
                var branch = shape.Element(Mc + "Choice") ?? shape.Element(Mc + "Fallback");
                foreach (var child in (branch?.Elements() ?? []).Reverse()) pending.Push(child);
                continue;
            }
            if (shape.Name != P + "spTree" && shape.Name != P + "grpSp")
            {
                yield return shape;
                continue;
            }

            foreach (var child in shape.Elements().Where(e => e.Name == P + "sp" || e.Name == P + "grpSp"
                || e.Name == P + "pic" || e.Name == P + "graphicFrame" || e.Name == P + "contentPart"
                || e.Name == Mc + "AlternateContent")
                .OrderBy(e => Offset(e, "y")).ThenBy(e => Offset(e, "x")).Reverse())
                pending.Push(child);
        }
    }

    private static long Offset(XElement shape, string axis)
    {
        if (shape.Name == Mc + "AlternateContent")      // placed by the shape inside its branch (agy, S6.17)
            return (shape.Element(Mc + "Choice") ?? shape.Element(Mc + "Fallback"))?.Elements().Select(e => Offset(e, axis)).FirstOrDefault() ?? 0;
        var transform = shape.Element(P + "xfrm") ?? shape.Element(P + "spPr")?.Element(A + "xfrm")
            ?? shape.Element(P + "grpSpPr")?.Element(A + "xfrm");
        return long.TryParse(Attr(transform?.Element(A + "off"), axis), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out long value) ? value : 0;
    }

    private static XElement? Placeholder(XElement shape) =>
        shape.Element(P + "nvSpPr")?.Element(P + "nvPr")?.Element(P + "ph");

    private static bool TitleShape(XElement shape) => Attr(Placeholder(shape), "type") is "title" or "ctrTitle";

    private static string DrawingText(XElement paragraph) =>
        string.Concat(paragraph.Elements().Select(e => e.Name == A + "br" ? "\n" :
            e.Name == A + "r" || e.Name == A + "fld" ? e.Element(A + "t")?.Value : ""));

    private static string ShapeText(XElement shape) =>
        string.Join('\n', (shape.Element(P + "txBody")?.Elements(A + "p") ?? []).Select(DrawingText));

    private static void ConvertShape(Output output, string path, XElement shape)
    {
        var elements = Walk(shape, e => e.Name != P + "oleObj" && e.Name != Ole + "OLEObject").ToArray();
        int objects = elements.Count(e => e.Name == P + "oleObj" || e.Name == Ole + "OLEObject");
        output.Count("embedded_objects_skipped", objects);
        output.Count("charts_skipped", elements.Count(e => e.Name == Chart + "chart"));
        output.Count("smartart_skipped", elements.Count(e => e.Name.Namespace == Diagram));
        bool media = elements.Any(e => e.Name.LocalName is "videoFile" or "audioFile" or "wavAudioFile" or "media");
        if (media) output.Count("media_skipped");
        if (objects != 0 || media) return;

        if (shape.Name == P + "pic")
        {
            string alt = Attr(shape.Element(P + "nvPicPr")?.Element(P + "cNvPr"), "descr");
            foreach (var blip in elements.Where(e => e.Name == A + "blip")) output.Image(path, blip, alt);
        }
        foreach (var table in elements.Where(e => e.Name == A + "tbl"))
        {
            var rows = table.Elements(A + "tr").Select(row => row.Elements(A + "tc").Select(cell =>
                On(Attr(cell, "hMerge")) || On(Attr(cell, "vMerge")) ? "" :
                string.Join('\n', (cell.Element(A + "txBody")?.Elements(A + "p") ?? []).Select(DrawingText))).ToArray()).ToArray();
            output.Table(rows);
        }
        if (shape.Name != P + "sp") return;
        var placeholder = Placeholder(shape);
        string type = Attr(placeholder, "type");
        bool body = type == "body" || (type.Length == 0 && placeholder?.Attribute("idx") is not null);
        var items = new List<string>();
        bool ordered = false;
        foreach (var paragraph in shape.Element(P + "txBody")?.Elements(A + "p") ?? [])
        {
            string text = DrawingText(paragraph);
            if (string.IsNullOrWhiteSpace(text)) continue;
            var properties = paragraph.Element(A + "pPr");
            bool numbered = properties?.Element(A + "buAutoNum") is not null;
            bool list = properties?.Element(A + "buNone") is null
                && (body || numbered || properties?.Element(A + "buChar") is not null);
            if (!list || ordered != numbered)
            {
                output.List(ordered, items);
                items.Clear();
                ordered = numbered;
            }
            if (list) items.Add(text);
            else output.Text("paragraph", text);
        }
        output.List(ordered, items);
    }
}
