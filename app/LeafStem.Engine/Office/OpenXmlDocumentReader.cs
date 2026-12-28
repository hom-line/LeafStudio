// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace LeafStem.Engine.Office;

public enum WordBlockKind
{
    Heading1,
    Heading2,
    Heading3,
    Paragraph,
    ListItem,
    Table
}

public sealed record WordHeadingItem(int Level, string Text);

public sealed record EmbeddedMediaAsset(string FileName, string Extension, byte[] Bytes);

public sealed record WordContentBlock(
    WordBlockKind Kind,
    string Text,
    bool IsBold,
    bool IsItalic,
    IReadOnlyList<IReadOnlyList<string>>? TableRows = null);

public sealed record WordDocumentModel(
    string FilePath,
    string Title,
    IReadOnlyList<WordHeadingItem> OutlineHeadings,
    IReadOnlyList<WordContentBlock> Blocks,
    IReadOnlyList<EmbeddedMediaAsset> EmbeddedImages,
    string PlainText,
    string? ErrorMessage = null)
{
    public string BuildAiSummary(int maxChars = 2400)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"[Word 文件唯讀摘要] {Path.GetFileName(FilePath)}");
        sb.AppendLine($"標題：{Title} | 大綱章節：{OutlineHeadings.Count} | 區塊數：{Blocks.Count} | 內嵌圖片：{EmbeddedImages.Count}");
        if (OutlineHeadings.Count > 0)
        {
            sb.AppendLine("大綱：");
            foreach (var h in OutlineHeadings.Take(20))
            {
                sb.AppendLine($"{new string(' ', Math.Max(0, h.Level - 1) * 2)}- {h.Text}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("內容節錄：");
        string excerpt = PlainText.Length > maxChars ? PlainText[..maxChars] + "\n…（已截斷）" : PlainText;
        sb.AppendLine(excerpt);
        return sb.ToString().TrimEnd();
    }
}

public sealed record SpreadsheetSheet(
    string Name,
    IReadOnlyList<string> ColumnHeaders,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    int TotalRowCount,
    int TotalColumnCount,
    bool IsTruncated);

public sealed record SpreadsheetModel(
    string FilePath,
    string FormatLabel,
    IReadOnlyList<SpreadsheetSheet> Sheets,
    string? ErrorMessage = null)
{
    public string BuildAiSummary(int maxPreviewRows = 12)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"[{FormatLabel} 唯讀摘要] {Path.GetFileName(FilePath)} | 工作表數：{Sheets.Count}");
        foreach (var sheet in Sheets.Take(6))
        {
            sb.AppendLine($"- 工作表「{sheet.Name}」：{sheet.TotalRowCount} 列 × {sheet.TotalColumnCount} 欄{(sheet.IsTruncated ? "（預覽前 2,000 列）" : string.Empty)}");
            int count = Math.Min(maxPreviewRows, sheet.Rows.Count);
            for (int r = 0; r < count; r++)
            {
                var row = sheet.Rows[r];
                string joined = string.Join(" | ", row.Take(12).Select(c => c.Replace('\n', ' ')));
                sb.AppendLine($"  R{r + 1}: {joined}");
            }
        }

        return sb.ToString().TrimEnd();
    }
}

public sealed record PresentationSlide(
    int SlideNumber,
    string Title,
    IReadOnlyList<string> BodyParagraphs,
    IReadOnlyList<IReadOnlyList<IReadOnlyList<string>>> Tables,
    string SpeakerNotes,
    IReadOnlyList<EmbeddedMediaAsset> EmbeddedImages);

public sealed record PresentationModel(
    string FilePath,
    IReadOnlyList<PresentationSlide> Slides,
    string? ErrorMessage = null)
{
    public string BuildAiSummary(int maxSlides = 20)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"[PowerPoint 唯讀摘要] {Path.GetFileName(FilePath)} | 投影片數：{Slides.Count}");
        foreach (var slide in Slides.Take(maxSlides))
        {
            sb.AppendLine($"--- Slide {slide.SlideNumber}: {slide.Title} ---");
            foreach (var p in slide.BodyParagraphs.Take(8))
            {
                sb.AppendLine($"  • {p}");
            }

            if (slide.Tables.Count > 0)
            {
                sb.AppendLine($"  [包含 {slide.Tables.Count} 個表格]");
            }

            if (!string.IsNullOrWhiteSpace(slide.SpeakerNotes))
            {
                string notes = slide.SpeakerNotes.Length > 240 ? slide.SpeakerNotes[..240] + "…" : slide.SpeakerNotes;
                sb.AppendLine($"  備忘錄：{notes}");
            }
        }

        return sb.ToString().TrimEnd();
    }
}

public sealed record VisioShapeModel(
    string Id,
    string Name,
    string Text,
    double PinX,
    double PinY,
    double Width,
    double Height,
    string? FillHex,
    bool IsConnector,
    double? BeginX = null,
    double? BeginY = null,
    double? EndX = null,
    double? EndY = null);

public sealed record VisioConnectorModel(
    string ConnectorShapeId,
    string FromShapeId,
    string ToShapeId,
    string Label);

public sealed record VisioPageModel(
    int PageNumber,
    string Name,
    double PageWidthInches,
    double PageHeightInches,
    IReadOnlyList<VisioShapeModel> Shapes,
    IReadOnlyList<VisioConnectorModel> Connectors);

public sealed record VisioDocumentModel(
    string FilePath,
    bool IsLegacyBinaryVsd,
    IReadOnlyList<VisioPageModel> Pages,
    string? ErrorMessage = null)
{
    public string BuildAiSummary()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"[Visio 圖表唯讀摘要] {Path.GetFileName(FilePath)}");
        if (IsLegacyBinaryVsd)
        {
            sb.AppendLine("格式：舊版二進位 .vsd（建議使用系統 Visio 開啟或轉存為 .vsdx）");
            return sb.ToString().TrimEnd();
        }

        sb.AppendLine($"總頁數：{Pages.Count}");
        foreach (var page in Pages.Take(10))
        {
            var nodes = page.Shapes.Where(s => !s.IsConnector).ToList();
            sb.AppendLine($"--- 頁面 {page.PageNumber}: {page.Name} ({page.PageWidthInches:F1}\" × {page.PageHeightInches:F1}\") | 節點：{nodes.Count} | 連線：{page.Connectors.Count} ---");
            var shapeMap = nodes.ToDictionary(n => n.Id, n => string.IsNullOrWhiteSpace(n.Text) ? $"Shape#{n.Id}" : n.Text.Replace('\n', ' '));
            foreach (var n in nodes.Take(30))
            {
                string label = string.IsNullOrWhiteSpace(n.Text) ? n.Name : n.Text.Replace('\n', ' ');
                sb.AppendLine($"  • [{n.Id}] {label}");
            }

            if (page.Connectors.Count > 0)
            {
                sb.AppendLine("  拓撲連線：");
                foreach (var c in page.Connectors.Take(30))
                {
                    string from = shapeMap.TryGetValue(c.FromShapeId, out var fn) ? fn : $"#{c.FromShapeId}";
                    string to = shapeMap.TryGetValue(c.ToShapeId, out var tn) ? tn : $"#{c.ToShapeId}";
                    string edge = string.IsNullOrWhiteSpace(c.Label) ? "→" : $"--({c.Label})-->";
                    sb.AppendLine($"    {from} {edge} {to}");
                }
            }
        }

        return sb.ToString().TrimEnd();
    }
}

/// <summary>
/// Pure C# zero-dependency OpenXML (.docx / .xlsx / .pptx / .vsdx) and RFC-4180 CSV/TSV reader
/// built strictly on .NET ZipArchive and System.Xml.Linq with Zip-bomb size caps.
/// </summary>
public static class OpenXmlDocumentReader
{
    private const long MaxSingleEntryBytes = 32L * 1024 * 1024;
    private const long MaxTotalDecompressedBytes = 64L * 1024 * 1024;
    private const long MaxMediaAssetBytes = 8L * 1024 * 1024;

    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/presentationml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PkgRel = "http://schemas.openxmlformats.org/package/2006/relationships";

    // ────────────────────────── Visio (.vsdx / .vsd) ──────────────────────────

    public static Task<VisioDocumentModel> ReadVisioAsync(string filePath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ReadVisio(filePath);
        }, cancellationToken);
    }

    public static VisioDocumentModel ReadVisio(string filePath)
    {
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext == ".vsd")
        {
            return new VisioDocumentModel(
                filePath,
                IsLegacyBinaryVsd: true,
                Pages: Array.Empty<VisioPageModel>(),
                ErrorMessage: "舊版二進位 Visio 格式（.vsd），請使用系統 Visio 開啟或轉存為 .vsdx 以於 Leaf Stem 內建畫布預覽。");
        }

        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

            long budget = MaxTotalDecompressedBytes;
            var pageDefs = ResolveVisioPages(archive, ref budget);
            var pages = new List<VisioPageModel>();

            int pageNumber = 1;
            foreach (var (pageName, pagePath) in pageDefs)
            {
                var entry = FindEntryIgnoreCase(archive, pagePath);
                if (entry is null) continue;

                XDocument pageDoc = ReadXmlEntrySafe(entry, ref budget);
                pages.Add(ParseVisioPage(pageNumber, pageName, pageDoc));
                pageNumber++;
            }

            if (pages.Count == 0)
            {
                return new VisioDocumentModel(filePath, false, Array.Empty<VisioPageModel>(),
                    "找不到 Visio 頁面資料（visio/pages/page*.xml）。");
            }

            return new VisioDocumentModel(filePath, false, pages);
        }
        catch (Exception ex)
        {
            return new VisioDocumentModel(filePath, false, Array.Empty<VisioPageModel>(),
                $"無法解析 .vsdx：{ex.Message}");
        }
    }

    private static List<(string Name, string EntryPath)> ResolveVisioPages(ZipArchive archive, ref long budget)
    {
        var result = new List<(string, string)>();
        var pagesEntry = FindEntryIgnoreCase(archive, "visio/pages/pages.xml");
        if (pagesEntry is not null)
        {
            var rels = ReadRelationshipTargets(archive, "visio/pages/_rels/pages.xml.rels", "visio/pages/", ref budget);
            XDocument doc = ReadXmlEntrySafe(pagesEntry, ref budget);
            int idx = 1;
            foreach (var pageEl in doc.Descendants().Where(e => e.Name.LocalName == "Page"))
            {
                string name = pageEl.Attribute("NameU")?.Value
                              ?? pageEl.Attribute("Name")?.Value
                              ?? $"Page-{idx}";
                var relEl = pageEl.Elements().FirstOrDefault(e => e.Name.LocalName == "Rel");
                string? rId = relEl?.Attribute(R + "id")?.Value
                              ?? relEl?.Attributes().FirstOrDefault(a => a.Name.LocalName == "id")?.Value;
                string target = (rId is not null && rels.TryGetValue(rId, out string? mapped))
                    ? mapped
                    : $"visio/pages/page{idx}.xml";
                result.Add((name, target));
                idx++;
            }
        }

        if (result.Count == 0)
        {
            var fallback = archive.Entries
                .Where(e => e.FullName.StartsWith("visio/pages/page", StringComparison.OrdinalIgnoreCase) &&
                            e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) &&
                            !e.FullName.EndsWith("pages.xml", StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => ExtractTrailingNumber(e.FullName))
                .ToList();
            for (int i = 0; i < fallback.Count; i++)
            {
                result.Add(($"Page-{i + 1}", fallback[i].FullName));
            }
        }

        return result;
    }

    private static VisioPageModel ParseVisioPage(int pageNumber, string pageName, XDocument doc)
    {
        double pageWidth = 11.0;
        double pageHeight = 8.5;

        var pageSheet = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "PageSheet");
        if (pageSheet is not null)
        {
            if (TryReadVisioCellDouble(pageSheet, "PageWidth", out double pw) && pw > 0) pageWidth = pw;
            if (TryReadVisioCellDouble(pageSheet, "PageHeight", out double ph) && ph > 0) pageHeight = ph;
        }

        var shapes = new List<VisioShapeModel>();
        var shapesRoot = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Shapes");
        if (shapesRoot is not null)
        {
            foreach (var sh in shapesRoot.Elements().Where(e => e.Name.LocalName == "Shape"))
            {
                string id = sh.Attribute("ID")?.Value ?? string.Empty;
                if (string.IsNullOrEmpty(id)) continue;

                string name = sh.Attribute("NameU")?.Value ?? sh.Attribute("Name")?.Value ?? $"Shape {id}";
                TryReadVisioCellDouble(sh, "PinX", out double pinX);
                TryReadVisioCellDouble(sh, "PinY", out double pinY);
                TryReadVisioCellDouble(sh, "Width", out double width);
                TryReadVisioCellDouble(sh, "Height", out double height);

                bool hasBeginX = TryReadVisioCellDouble(sh, "BeginX", out double bx);
                bool hasBeginY = TryReadVisioCellDouble(sh, "BeginY", out double by);
                bool hasEndX = TryReadVisioCellDouble(sh, "EndX", out double ex);
                bool hasEndY = TryReadVisioCellDouble(sh, "EndY", out double ey);
                bool isConnector = hasBeginX && hasEndX && (hasBeginY || hasEndY);

                string? fillHex = TryReadVisioCellString(sh, "FillForegnd");
                if (!string.IsNullOrWhiteSpace(fillHex) && !fillHex.StartsWith('#'))
                {
                    fillHex = null;
                }

                var textEl = sh.Elements().FirstOrDefault(e => e.Name.LocalName == "Text");
                string text = textEl is not null ? textEl.Value.Trim() : string.Empty;

                if (width <= 0 && !isConnector) width = 1.4;
                if (height <= 0 && !isConnector) height = 0.7;

                shapes.Add(new VisioShapeModel(
                    id, name, text, pinX, pinY, width, height, fillHex, isConnector,
                    hasBeginX ? bx : null,
                    hasBeginY ? by : null,
                    hasEndX ? ex : null,
                    hasEndY ? ey : null));
            }
        }

        // Parse <Connects> topology
        var connectorEndpoints = new Dictionary<string, (string? BeginTo, string? EndTo)>(StringComparer.OrdinalIgnoreCase);
        foreach (var conn in doc.Descendants().Where(e => e.Name.LocalName == "Connect"))
        {
            string? fromSheet = conn.Attribute("FromSheet")?.Value;
            string? fromCell = conn.Attribute("FromCell")?.Value;
            string? toSheet = conn.Attribute("ToSheet")?.Value;
            if (string.IsNullOrEmpty(fromSheet) || string.IsNullOrEmpty(toSheet)) continue;

            connectorEndpoints.TryGetValue(fromSheet, out var pair);
            if (string.Equals(fromCell, "BeginX", StringComparison.OrdinalIgnoreCase))
            {
                pair.BeginTo = toSheet;
            }
            else if (string.Equals(fromCell, "EndX", StringComparison.OrdinalIgnoreCase))
            {
                pair.EndTo = toSheet;
            }
            else if (pair.BeginTo is null)
            {
                pair.BeginTo = toSheet;
            }
            else if (pair.EndTo is null)
            {
                pair.EndTo = toSheet;
            }

            connectorEndpoints[fromSheet] = pair;
        }

        var shapeById = shapes.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
        var connectors = new List<VisioConnectorModel>();
        foreach (var (connId, pair) in connectorEndpoints)
        {
            if (!string.IsNullOrEmpty(pair.BeginTo) && !string.IsNullOrEmpty(pair.EndTo))
            {
                string label = shapeById.TryGetValue(connId, out var cShape) ? cShape.Text : string.Empty;
                connectors.Add(new VisioConnectorModel(connId, pair.BeginTo, pair.EndTo, label));
            }
        }

        return new VisioPageModel(pageNumber, pageName, pageWidth, pageHeight, shapes, connectors);
    }

    private static bool TryReadVisioCellDouble(XElement container, string cellName, out double value)
    {
        value = 0;
        string? raw = TryReadVisioCellString(container, cellName);
        if (string.IsNullOrWhiteSpace(raw)) return false;
        return double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value);
    }

    private static string? TryReadVisioCellString(XElement container, string cellName)
    {
        var cell = container.Elements()
            .FirstOrDefault(e => e.Name.LocalName == "Cell" &&
                                 string.Equals(e.Attribute("N")?.Value, cellName, StringComparison.OrdinalIgnoreCase));
        return cell?.Attribute("V")?.Value;
    }

    // ────────────────────────── Word (.docx) ──────────────────────────

    public static WordDocumentModel ReadDocx(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

            var docEntry = FindEntryIgnoreCase(archive, "word/document.xml");
            if (docEntry is null)
            {
                return new WordDocumentModel(filePath, Path.GetFileNameWithoutExtension(filePath),
                    Array.Empty<WordHeadingItem>(), Array.Empty<WordContentBlock>(),
                    Array.Empty<EmbeddedMediaAsset>(), string.Empty,
                    "找不到 word/document.xml，檔案可能不是標準 OpenXML Word 文件。");
            }

            long budget = MaxTotalDecompressedBytes;
            XDocument doc = ReadXmlEntrySafe(docEntry, ref budget);
            var body = doc.Root?.Element(W + "body");

            var headings = new List<WordHeadingItem>();
            var blocks = new List<WordContentBlock>();
            var plainText = new StringBuilder();
            string? firstTitle = null;

            if (body is not null)
            {
                foreach (var child in body.Elements())
                {
                    if (child.Name == W + "p")
                    {
                        ParseWordParagraph(child, headings, blocks, plainText, ref firstTitle);
                    }
                    else if (child.Name == W + "tbl")
                    {
                        var rows = ParseWordTable(child);
                        if (rows.Count > 0)
                        {
                            blocks.Add(new WordContentBlock(WordBlockKind.Table, string.Empty, false, false, rows));
                            foreach (var row in rows)
                            {
                                plainText.AppendLine(string.Join("\t", row));
                            }
                            plainText.AppendLine();
                        }
                    }
                }
            }

            var images = ExtractMediaAssets(archive, "word/media/", ref budget);
            string title = !string.IsNullOrWhiteSpace(firstTitle)
                ? firstTitle
                : Path.GetFileNameWithoutExtension(filePath);

            return new WordDocumentModel(
                filePath,
                title,
                headings,
                blocks,
                images,
                plainText.ToString().TrimEnd());
        }
        catch (Exception ex)
        {
            return new WordDocumentModel(filePath, Path.GetFileNameWithoutExtension(filePath),
                Array.Empty<WordHeadingItem>(), Array.Empty<WordContentBlock>(),
                Array.Empty<EmbeddedMediaAsset>(), string.Empty,
                $"無法解析 .docx：{ex.Message}");
        }
    }

    private static void ParseWordParagraph(
        XElement p,
        List<WordHeadingItem> headings,
        List<WordContentBlock> blocks,
        StringBuilder plainText,
        ref string? firstTitle)
    {
        string text = ExtractWordParagraphText(p).Trim();
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var pPr = p.Element(W + "pPr");
        string? styleVal = pPr?.Element(W + "pStyle")?.Attribute(W + "val")?.Value;
        bool isList = pPr?.Element(W + "numPr") is not null;

        WordBlockKind kind = WordBlockKind.Paragraph;
        if (!string.IsNullOrEmpty(styleVal))
        {
            if (styleVal.Equals("Title", StringComparison.OrdinalIgnoreCase) ||
                styleVal.Equals("Heading1", StringComparison.OrdinalIgnoreCase) ||
                styleVal.Equals("1", StringComparison.OrdinalIgnoreCase))
            {
                kind = WordBlockKind.Heading1;
                headings.Add(new WordHeadingItem(1, text));
                firstTitle ??= text;
            }
            else if (styleVal.Equals("Heading2", StringComparison.OrdinalIgnoreCase) ||
                     styleVal.Equals("2", StringComparison.OrdinalIgnoreCase))
            {
                kind = WordBlockKind.Heading2;
                headings.Add(new WordHeadingItem(2, text));
            }
            else if (styleVal.StartsWith("Heading", StringComparison.OrdinalIgnoreCase) ||
                     styleVal.Equals("3", StringComparison.OrdinalIgnoreCase))
            {
                kind = WordBlockKind.Heading3;
                headings.Add(new WordHeadingItem(3, text));
            }
        }

        if (kind == WordBlockKind.Paragraph && isList)
        {
            kind = WordBlockKind.ListItem;
        }

        bool isBold = false;
        bool isItalic = false;
        var runs = p.Elements(W + "r").ToList();
        if (runs.Count > 0)
        {
            int boldCount = 0;
            int italicCount = 0;
            foreach (var r in runs)
            {
                var rPr = r.Element(W + "rPr");
                if (rPr is not null)
                {
                    if (IsOnFlag(rPr.Element(W + "b"))) boldCount++;
                    if (IsOnFlag(rPr.Element(W + "i"))) italicCount++;
                }
            }

            isBold = boldCount > 0 && boldCount >= runs.Count / 2.0;
            isItalic = italicCount > 0 && italicCount >= runs.Count / 2.0;
        }

        blocks.Add(new WordContentBlock(kind, text, isBold, isItalic));
        plainText.AppendLine(kind == WordBlockKind.ListItem ? $"• {text}" : text);
    }

    private static string ExtractWordParagraphText(XElement p)
    {
        var sb = new StringBuilder();
        foreach (var desc in p.Descendants())
        {
            if (desc.Name == W + "t")
            {
                sb.Append(desc.Value);
            }
            else if (desc.Name == W + "tab")
            {
                sb.Append('\t');
            }
            else if (desc.Name == W + "br" || desc.Name == W + "cr")
            {
                sb.Append('\n');
            }
        }

        return sb.ToString();
    }

    private static List<IReadOnlyList<string>> ParseWordTable(XElement tbl)
    {
        var rows = new List<IReadOnlyList<string>>();
        foreach (var tr in tbl.Elements(W + "tr"))
        {
            var cells = new List<string>();
            foreach (var tc in tr.Elements(W + "tc"))
            {
                var cellParts = tc.Elements(W + "p")
                    .Select(ExtractWordParagraphText)
                    .Select(s => s.Trim())
                    .Where(s => !string.IsNullOrEmpty(s));
                cells.Add(string.Join("\n", cellParts));
            }

            if (cells.Count > 0)
            {
                rows.Add(cells);
            }
        }

        return rows;
    }

    private static bool IsOnFlag(XElement? el)
    {
        if (el is null) return false;
        string? val = el.Attribute(W + "val")?.Value;
        return val is null || (!val.Equals("0", StringComparison.OrdinalIgnoreCase) &&
                               !val.Equals("false", StringComparison.OrdinalIgnoreCase));
    }

    // ────────────────────────── Excel (.xlsx) ──────────────────────────

    public static SpreadsheetModel ReadXlsx(string filePath, int maxRows = 2000)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

            long budget = MaxTotalDecompressedBytes;
            var sharedStrings = ReadSharedStrings(archive, ref budget);
            var sheetDefs = ResolveWorkbookSheets(archive, ref budget);

            var sheets = new List<SpreadsheetSheet>();
            foreach (var (name, entryPath) in sheetDefs)
            {
                var sheetEntry = FindEntryIgnoreCase(archive, entryPath);
                if (sheetEntry is null) continue;

                XDocument sheetDoc = ReadXmlEntrySafe(sheetEntry, ref budget);
                sheets.Add(ParseWorksheet(name, sheetDoc, sharedStrings, maxRows));
            }

            if (sheets.Count == 0)
            {
                return new SpreadsheetModel(filePath, "Excel (.xlsx)", Array.Empty<SpreadsheetSheet>(),
                    "找不到工作表資料（xl/worksheets/sheet*.xml）。");
            }

            return new SpreadsheetModel(filePath, "Excel (.xlsx)", sheets);
        }
        catch (Exception ex)
        {
            return new SpreadsheetModel(filePath, "Excel (.xlsx)", Array.Empty<SpreadsheetSheet>(),
                $"無法解析 .xlsx：{ex.Message}");
        }
    }

    private static List<string> ReadSharedStrings(ZipArchive archive, ref long budget)
    {
        var result = new List<string>();
        var entry = FindEntryIgnoreCase(archive, "xl/sharedStrings.xml");
        if (entry is null) return result;

        XDocument doc = ReadXmlEntrySafe(entry, ref budget);
        if (doc.Root is null) return result;

        foreach (var si in doc.Root.Elements(S + "si"))
        {
            var sb = new StringBuilder();
            foreach (var t in si.Descendants(S + "t"))
            {
                sb.Append(t.Value);
            }

            result.Add(sb.ToString());
        }

        return result;
    }

    private static List<(string Name, string EntryPath)> ResolveWorkbookSheets(ZipArchive archive, ref long budget)
    {
        var result = new List<(string, string)>();
        var wbEntry = FindEntryIgnoreCase(archive, "xl/workbook.xml");
        if (wbEntry is not null)
        {
            var relsMap = ReadRelationshipTargets(archive, "xl/_rels/workbook.xml.rels", "xl/", ref budget);
            XDocument wbDoc = ReadXmlEntrySafe(wbEntry, ref budget);
            var sheetsEl = wbDoc.Root?.Element(S + "sheets");
            if (sheetsEl is not null)
            {
                int idx = 1;
                foreach (var sh in sheetsEl.Elements(S + "sheet"))
                {
                    string name = sh.Attribute("name")?.Value ?? $"Sheet{idx}";
                    string? rId = sh.Attribute(R + "id")?.Value;
                    string target = (rId is not null && relsMap.TryGetValue(rId, out string? mapped))
                        ? mapped
                        : $"xl/worksheets/sheet{idx}.xml";
                    result.Add((name, target));
                    idx++;
                }
            }
        }

        if (result.Count == 0)
        {
            var fallback = archive.Entries
                .Where(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase) &&
                            e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => ExtractTrailingNumber(e.FullName))
                .ToList();
            for (int i = 0; i < fallback.Count; i++)
            {
                result.Add(($"Sheet{i + 1}", fallback[i].FullName));
            }
        }

        return result;
    }

    private static SpreadsheetSheet ParseWorksheet(
        string sheetName,
        XDocument doc,
        List<string> sharedStrings,
        int maxRows)
    {
        var sheetData = doc.Root?.Element(S + "sheetData");
        if (sheetData is null)
        {
            return new SpreadsheetSheet(sheetName, Array.Empty<string>(), Array.Empty<IReadOnlyList<string>>(), 0, 0, false);
        }

        var rawRows = new List<List<string>>();
        int totalRows = 0;
        int maxCols = 0;
        bool truncated = false;

        foreach (var rowEl in sheetData.Elements(S + "row"))
        {
            totalRows++;
            if (rawRows.Count >= maxRows)
            {
                truncated = true;
                continue;
            }

            var cells = new List<string>();
            int nextCol = 0;
            foreach (var c in rowEl.Elements(S + "c"))
            {
                string? cellRef = c.Attribute("r")?.Value;
                int colIdx = TryParseColumnIndex(cellRef, out int parsedCol) ? parsedCol : nextCol;
                if (colIdx < 0 || colIdx >= 1024) break;          // S6.80 (codex680 #2): "ZZZZZZ1" would ask for 300 million cells; Excel has 16,384
                while (cells.Count < colIdx) cells.Add(string.Empty);

                string val = ExtractExcelCellValue(c, sharedStrings);
                if (colIdx < cells.Count)
                {
                    cells[colIdx] = val;
                }
                else
                {
                    cells.Add(val);
                }

                nextCol = colIdx + 1;
            }

            if (cells.Count > maxCols) maxCols = cells.Count;
            rawRows.Add(cells);
        }

        // Normalize row widths
        var normalized = new List<IReadOnlyList<string>>(rawRows.Count);
        foreach (var row in rawRows)
        {
            while (row.Count < maxCols)
            {
                row.Add(string.Empty);
            }

            normalized.Add(row);
        }

        var headers = new List<string>(maxCols);
        for (int c = 0; c < maxCols; c++)
        {
            headers.Add(IndexToColumnLetters(c));
        }

        return new SpreadsheetSheet(sheetName, headers, normalized, totalRows, maxCols, truncated);
    }

    private static string ExtractExcelCellValue(XElement cell, List<string> sharedStrings)
    {
        string? cellType = cell.Attribute("t")?.Value;
        if (string.Equals(cellType, "s", StringComparison.OrdinalIgnoreCase))
        {
            string? idxStr = cell.Element(S + "v")?.Value;
            if (int.TryParse(idxStr, out int idx) && idx >= 0 && idx < sharedStrings.Count)
            {
                return sharedStrings[idx];
            }
            return string.Empty;
        }

        if (string.Equals(cellType, "inlineStr", StringComparison.OrdinalIgnoreCase))
        {
            var isEl = cell.Element(S + "is");
            if (isEl is null) return string.Empty;
            var sb = new StringBuilder();
            foreach (var t in isEl.Descendants(S + "t"))
            {
                sb.Append(t.Value);
            }
            return sb.ToString();
        }

        if (string.Equals(cellType, "b", StringComparison.OrdinalIgnoreCase))
        {
            return cell.Element(S + "v")?.Value == "1" ? "TRUE" : "FALSE";
        }

        return cell.Element(S + "v")?.Value ?? string.Empty;
    }

    public static bool TryParseColumnIndex(string? cellRef, out int columnIndex)
    {
        columnIndex = 0;
        if (string.IsNullOrEmpty(cellRef)) return false;

        int i = 0;
        int col = 0;
        while (i < cellRef.Length && char.IsLetter(cellRef[i]))
        {
            char upper = char.ToUpperInvariant(cellRef[i]);
            if (upper < 'A' || upper > 'Z') return false;
            col = col * 26 + (upper - 'A' + 1);
            i++;
        }

        if (i == 0) return false;
        columnIndex = col - 1;
        return true;
    }

    public static string IndexToColumnLetters(int zeroBasedIndex)
    {
        int n = zeroBasedIndex + 1;
        var sb = new StringBuilder();
        while (n > 0)
        {
            int rem = (n - 1) % 26;
            sb.Insert(0, (char)('A' + rem));
            n = (n - 1) / 26;
        }

        return sb.ToString();
    }

    // ────────────────────────── CSV / TSV ──────────────────────────

    public static SpreadsheetModel ReadDelimitedTable(string filePath, int maxRows = 2000)
    {
        try
        {
            char delimiter = Path.GetExtension(filePath).Equals(".tsv", StringComparison.OrdinalIgnoreCase) ? '\t' : ',';
            byte[] rawBytes = File.ReadAllBytes(filePath);
            string text = DecodeTextWithUtf8OrBig5(rawBytes);

            var rows = new List<List<string>>();
            int totalRows = 0;
            int maxCols = 0;
            bool truncated = false;

            foreach (var parsedRow in ParseDelimitedRows(text, delimiter))
            {
                totalRows++;
                if (rows.Count >= maxRows)
                {
                    truncated = true;
                    continue;
                }

                if (parsedRow.Count > maxCols) maxCols = parsedRow.Count;
                rows.Add(parsedRow);
            }

            var normalized = new List<IReadOnlyList<string>>(rows.Count);
            foreach (var r in rows)
            {
                while (r.Count < maxCols) r.Add(string.Empty);
                normalized.Add(r);
            }

            var headers = new List<string>(maxCols);
            for (int c = 0; c < maxCols; c++) headers.Add(IndexToColumnLetters(c));

            string formatLabel = delimiter == '\t' ? "TSV 表格" : "CSV 表格";
            var sheet = new SpreadsheetSheet(Path.GetFileName(filePath), headers, normalized, totalRows, maxCols, truncated);
            return new SpreadsheetModel(filePath, formatLabel, new[] { sheet });
        }
        catch (Exception ex)
        {
            return new SpreadsheetModel(filePath, "CSV/TSV 表格", Array.Empty<SpreadsheetSheet>(),
                $"無法解析表格：{ex.Message}");
        }
    }

    private static string DecodeTextWithUtf8OrBig5(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        try
        {
            var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            return strictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            try
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                return Encoding.GetEncoding(950).GetString(bytes);
            }
            catch
            {
                return Encoding.Latin1.GetString(bytes);
            }
        }
    }

    public static IEnumerable<List<string>> ParseDelimitedRows(string text, char delimiter)
    {
        var currentRow = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;
        int i = 0;

        while (i < text.Length)
        {
            char ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i += 2;
                    }
                    else
                    {
                        inQuotes = false;
                        i++;
                    }
                }
                else
                {
                    field.Append(ch);
                    i++;
                }
            }
            else
            {
                if (ch == '"' && field.Length == 0)
                {
                    inQuotes = true;
                    i++;
                }
                else if (ch == delimiter)
                {
                    currentRow.Add(field.ToString());
                    field.Clear();
                    i++;
                }
                else if (ch == '\r' || ch == '\n')
                {
                    if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                    currentRow.Add(field.ToString());
                    field.Clear();
                    yield return currentRow;
                    currentRow = new List<string>();
                    i++;
                }
                else
                {
                    field.Append(ch);
                    i++;
                }
            }
        }

        if (field.Length > 0 || currentRow.Count > 0)
        {
            currentRow.Add(field.ToString());
            yield return currentRow;
        }
    }

    // ────────────────────────── PowerPoint (.pptx) ──────────────────────────

    public static PresentationModel ReadPptx(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

            long budget = MaxTotalDecompressedBytes;
            var slidePaths = ResolvePresentationSlides(archive, ref budget);
            var slides = new List<PresentationSlide>();

            int slideNumber = 1;
            foreach (string slidePath in slidePaths)
            {
                var slideEntry = FindEntryIgnoreCase(archive, slidePath);
                if (slideEntry is null) continue;

                XDocument slideDoc = ReadXmlEntrySafe(slideEntry, ref budget);
                string slideDir = GetZipDirectory(slidePath);
                string slideFileName = Path.GetFileName(slidePath);
                var rels = ReadRelationshipTargets(archive, $"{slideDir}_rels/{slideFileName}.rels", slideDir, ref budget);

                string? title = null;
                var bodyParagraphs = new List<string>();
                var tables = new List<IReadOnlyList<IReadOnlyList<string>>>();

                foreach (var sp in slideDoc.Descendants(P + "sp"))
                {
                    var phType = sp.Element(P + "nvSpPr")?.Element(P + "nvPr")?.Element(P + "ph")?.Attribute("type")?.Value;
                    bool isTitlePlaceholder = string.Equals(phType, "title", StringComparison.OrdinalIgnoreCase) ||
                                              string.Equals(phType, "ctrTitle", StringComparison.OrdinalIgnoreCase);

                    var paragraphs = ExtractDrawingParagraphs(sp);
                    if (paragraphs.Count == 0) continue;

                    if (isTitlePlaceholder && string.IsNullOrEmpty(title))
                    {
                        title = string.Join(" ", paragraphs);
                    }
                    else
                    {
                        bodyParagraphs.AddRange(paragraphs);
                    }
                }

                foreach (var tbl in slideDoc.Descendants(A + "tbl"))
                {
                    var rows = new List<IReadOnlyList<string>>();
                    foreach (var tr in tbl.Elements(A + "tr"))
                    {
                        var cells = new List<string>();
                        foreach (var tc in tr.Elements(A + "tc"))
                        {
                            cells.Add(string.Join("\n", ExtractDrawingParagraphs(tc)));
                        }
                        if (cells.Count > 0) rows.Add(cells);
                    }
                    if (rows.Count > 0) tables.Add(rows);
                }

                if (string.IsNullOrEmpty(title))
                {
                    if (bodyParagraphs.Count > 0)
                    {
                        title = bodyParagraphs[0];
                        bodyParagraphs.RemoveAt(0);
                    }
                    else
                    {
                        title = $"投影片 {slideNumber}";
                    }
                }

                // Speaker notes
                string speakerNotes = string.Empty;
                string? notesPath = rels.Values.FirstOrDefault(v =>
                    v.Contains("notesSlides/", StringComparison.OrdinalIgnoreCase) &&
                    v.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));
                if (notesPath is not null)
                {
                    var notesEntry = FindEntryIgnoreCase(archive, notesPath);
                    if (notesEntry is not null)
                    {
                        XDocument notesDoc = ReadXmlEntrySafe(notesEntry, ref budget);
                        var noteLines = ExtractDrawingParagraphs(notesDoc.Root)
                            .Where(l => !int.TryParse(l.Trim(), out _))
                            .ToList();
                        speakerNotes = string.Join("\n", noteLines);
                    }
                }

                // Slide embedded images
                var slideImages = new List<EmbeddedMediaAsset>();
                foreach (string target in rels.Values.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!target.Contains("media/", StringComparison.OrdinalIgnoreCase)) continue;
                    string ext = Path.GetExtension(target).ToLowerInvariant();
                    if (!IsPreviewableImageExt(ext)) continue;

                    var mediaEntry = FindEntryIgnoreCase(archive, target);
                    if (mediaEntry is null) continue;

                    byte[]? bytes = ReadMediaEntrySafe(mediaEntry, ref budget);
                    if (bytes is not null)
                    {
                        slideImages.Add(new EmbeddedMediaAsset(Path.GetFileName(target), ext, bytes));
                    }
                }

                slides.Add(new PresentationSlide(slideNumber, title, bodyParagraphs, tables, speakerNotes, slideImages));
                slideNumber++;
            }

            if (slides.Count == 0)
            {
                return new PresentationModel(filePath, Array.Empty<PresentationSlide>(),
                    "找不到投影片資料（ppt/slides/slide*.xml）。");
            }

            return new PresentationModel(filePath, slides);
        }
        catch (Exception ex)
        {
            return new PresentationModel(filePath, Array.Empty<PresentationSlide>(),
                $"無法解析 .pptx：{ex.Message}");
        }
    }

    private static List<string> ResolvePresentationSlides(ZipArchive archive, ref long budget)
    {
        var result = new List<string>();
        var presEntry = FindEntryIgnoreCase(archive, "ppt/presentation.xml");
        if (presEntry is not null)
        {
            var rels = ReadRelationshipTargets(archive, "ppt/_rels/presentation.xml.rels", "ppt/", ref budget);
            XDocument doc = ReadXmlEntrySafe(presEntry, ref budget);
            var sldIdLst = doc.Root?.Element(P + "sldIdLst");
            if (sldIdLst is not null)
            {
                foreach (var sldId in sldIdLst.Elements(P + "sldId"))
                {
                    string? rId = sldId.Attribute(R + "id")?.Value;
                    if (rId is not null && rels.TryGetValue(rId, out string? target))
                    {
                        result.Add(target);
                    }
                }
            }
        }

        if (result.Count == 0)
        {
            result.AddRange(archive.Entries
                .Where(e => e.FullName.StartsWith("ppt/slides/slide", StringComparison.OrdinalIgnoreCase) &&
                            e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => ExtractTrailingNumber(e.FullName))
                .Select(e => e.FullName));
        }

        return result;
    }

    private static List<string> ExtractDrawingParagraphs(XElement? container)
    {
        var list = new List<string>();
        if (container is null) return list;

        foreach (var p in container.Descendants(A + "p"))
        {
            var sb = new StringBuilder();
            foreach (var t in p.Descendants(A + "t"))
            {
                sb.Append(t.Value);
            }

            string line = sb.ToString().Trim();
            if (!string.IsNullOrEmpty(line))
            {
                list.Add(line);
            }
        }

        return list;
    }

    // ────────────────────────── Safe Zip & XML Helpers ──────────────────────────

    private static ZipArchiveEntry? FindEntryIgnoreCase(ZipArchive archive, string normalizedPath)
    {
        string target = normalizedPath.Replace('\\', '/').TrimStart('/');
        return archive.Entries.FirstOrDefault(e =>
            string.Equals(e.FullName.Replace('\\', '/').TrimStart('/'), target, StringComparison.OrdinalIgnoreCase));
    }

    private static Dictionary<string, string> ReadRelationshipTargets(
        ZipArchive archive,
        string relsPath,
        string baseDir,
        ref long budget)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var entry = FindEntryIgnoreCase(archive, relsPath);
        if (entry is null) return map;

        XDocument doc = ReadXmlEntrySafe(entry, ref budget);
        if (doc.Root is null) return map;

        foreach (var rel in doc.Root.Elements(PkgRel + "Relationship"))
        {
            string? id = rel.Attribute("Id")?.Value;
            string? target = rel.Attribute("Target")?.Value;
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(target)) continue;

            map[id] = ResolveZipRelativePath(baseDir, target);
        }

        return map;
    }

    private static string ResolveZipRelativePath(string baseDir, string target)
    {
        string clean = target.Replace('\\', '/');
        if (clean.StartsWith('/'))
        {
            return clean.TrimStart('/');
        }

        var segments = new Stack<string>();
        foreach (string part in (baseDir + clean).Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (segments.Count > 0) segments.Pop();
            }
            else
            {
                segments.Push(part);
            }
        }

        return string.Join("/", segments.Reverse());
    }

    private static string GetZipDirectory(string zipPath)
    {
        int slash = zipPath.LastIndexOf('/');
        return slash >= 0 ? zipPath[..(slash + 1)] : string.Empty;
    }

    private static XDocument ReadXmlEntrySafe(ZipArchiveEntry entry, ref long remainingBudget)
    {
        byte[] bytes = ReadEntryBytesBounded(entry, MaxSingleEntryBytes, ref remainingBudget);
        using var ms = new MemoryStream(bytes, writable: false);
        return XDocument.Load(ms, LoadOptions.None);
    }

    private static List<EmbeddedMediaAsset> ExtractMediaAssets(ZipArchive archive, string prefix, ref long remainingBudget)
    {
        var assets = new List<EmbeddedMediaAsset>();
        foreach (var entry in archive.Entries)
        {
            if (!entry.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            string ext = Path.GetExtension(entry.FullName).ToLowerInvariant();
            if (!IsPreviewableImageExt(ext)) continue;

            byte[]? bytes = ReadMediaEntrySafe(entry, ref remainingBudget);
            if (bytes is not null)
            {
                assets.Add(new EmbeddedMediaAsset(Path.GetFileName(entry.FullName), ext, bytes));
            }
        }

        return assets;
    }

    private static byte[]? ReadMediaEntrySafe(ZipArchiveEntry entry, ref long remainingBudget)
    {
        if (remainingBudget <= 0) return null;
        try
        {
            return ReadEntryBytesBounded(entry, Math.Min(MaxMediaAssetBytes, remainingBudget), ref remainingBudget);
        }
        catch
        {
            return null;
        }
    }

    private static byte[] ReadEntryBytesBounded(ZipArchiveEntry entry, long maxEntryBytes, ref long remainingBudget)
    {
        long cap = Math.Min(maxEntryBytes, remainingBudget);
        if (cap <= 0)
        {
            throw new InvalidDataException("壓縮檔解壓總量超過安全上限（64 MB）。");
        }

        using var stream = entry.Open();
        using var ms = new MemoryStream();
        byte[] buffer = new byte[16384];
        long total = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > cap)
            {
                throw new InvalidDataException($"壓縮項目 {entry.FullName} 超過安全解壓上限。");
            }

            ms.Write(buffer, 0, read);
        }

        remainingBudget -= total;
        return ms.ToArray();
    }

    private static bool IsPreviewableImageExt(string ext) => ext switch
    {
        ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp" or ".gif" => true,
        _ => false
    };

    private static int ExtractTrailingNumber(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        int i = name.Length - 1;
        while (i >= 0 && char.IsDigit(name[i])) i--;
        return int.TryParse(name[(i + 1)..], out int n) ? n : int.MaxValue;
    }

    /// <summary>
    /// 100% read-only ZIP archive directory preview (never extracts to disk).
    /// Enforces Zip-bomb entry count &amp; declared uncompressed size caps.
    /// </summary>
    public static SpreadsheetModel ReadZipArchiveDirectory(string filePath, int maxEntries = 2000)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new SpreadsheetModel(filePath, "ZIP", Array.Empty<SpreadsheetSheet>(), "找不到指定的 ZIP 封存檔。");
        }

        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

            var rows = new List<IReadOnlyList<string>>();
            long totalUncompressed = 0;
            long totalCompressed = 0;
            bool truncated = false;
            int totalEntries = archive.Entries.Count;

            foreach (var entry in archive.Entries.OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase))
            {
                if (rows.Count >= maxEntries)
                {
                    truncated = true;
                    break;
                }

                bool isDir = entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
                long orig = Math.Max(0, entry.Length);
                long comp = Math.Max(0, entry.CompressedLength);
                totalUncompressed += orig;
                totalCompressed += comp;

                // Zip-bomb ratio guard (flag suspicious >100x compression ratio without ever decompressing!)
                string ratio = isDir
                    ? "—"
                    : (orig > 0 ? $"{(100.0 * comp / orig):F0}%" : "0%");
                if (!isDir && comp > 0 && (orig / Math.Max(1L, comp)) > 100 && orig > 10 * 1024 * 1024)
                {
                    ratio += " ⚠";
                }

                rows.Add(
                [
                    entry.FullName,
                    isDir ? "資料夾" : (Path.GetExtension(entry.Name).TrimStart('.').ToUpperInvariant() is { Length: > 0 } ext ? ext : "檔案"),
                    isDir ? "—" : FormatBytesCompact(orig),
                    isDir ? "—" : FormatBytesCompact(comp),
                    ratio,
                    entry.LastWriteTime.LocalDateTime.ToString("yyyy-MM-dd HH:mm")
                ]);
            }

            string summarySheetName = $"封包目錄 ({totalEntries} 项 · {FormatBytesCompact(totalUncompressed)})";
            var sheet = new SpreadsheetSheet(
                Name: summarySheetName,
                ColumnHeaders: ["封包內路徑", "類型", "原始大小", "壓縮大小", "壓縮率", "修改時間"],
                Rows: rows,
                TotalRowCount: totalEntries,
                TotalColumnCount: 6,
                IsTruncated: truncated);

            return new SpreadsheetModel(filePath, $"ZIP 封包唯讀目錄 ({FormatBytesCompact(totalCompressed)} → {FormatBytesCompact(totalUncompressed)})", [sheet]);
        }
        catch (Exception ex)
        {
            return new SpreadsheetModel(filePath, "ZIP", Array.Empty<SpreadsheetSheet>(), $"無法唯讀解析 ZIP 封包目錄：{ex.Message}");
        }
    }

    private static string FormatBytesCompact(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):F2} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
    }
}
