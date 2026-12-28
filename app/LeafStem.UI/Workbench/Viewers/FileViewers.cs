using System.Globalization;
using System.IO.Compression;
using System.Text;
using Avalonia.Media.Imaging;
using LeafStem.Engine.Binary;
using LeafStem.Engine.Office;
using LeafStem.Engine.Scientific;

namespace LeafStem.UI.Workbench;

/// <summary>S6.80 (spec _handoff/S6_80_VIEWERS_SPEC_zh_TW.md, V1 and F1-F5 A): how a file that is no text is looked at in the 工作台.
/// Only reading, always.</summary>
public enum ViewerKind { None, Hex, Gguf, Zip, Mat, Office, Image, Pdf, Media }

/// <summary>A part of what a viewer shows as text: a sheet, a variable, a slide; its text can be selected and copied (F5 A).</summary>
public sealed record ViewerPart(string Title, string Text);

public sealed record ViewerParts(IReadOnlyList<ViewerPart> Parts, string? Note);

public sealed record ZipItem(string Name, long Size, long Packed, DateTimeOffset When, bool Folder)
{
    /// <summary>Where it is in the .zip's list and in the .zip (two may have one name).</summary>
    public int Index { get; init; }
    public long Central { get; init; }
    public long Local { get; init; }
    /// <summary>0 stored, 8 deflated; others are not taken out.</summary>
    public int Method { get; init; }
    /// <summary>It has a password.</summary>
    public bool Locked { get; init; }
}

public sealed record ZipListing(IReadOnlyList<ZipItem> Items, int Total);

public sealed record ViewerImage(Bitmap Bitmap, int Width, int Height, string Format);

/// <summary>Why a file cannot be shown by its viewer: a key of the text, and what to fill in.</summary>
public sealed class ViewerProblem(string key, params object[] values) : Exception(key)
{
    public string Key { get; } = key;
    public object[] Values { get; } = values;
}

public static class FileViewers
{
    // F4 A: larger, and only Hex shows it (one piece at a time)
    public const long MatLimit = 200L << 20, OfficeLimit = 100L << 20, ImageLimit = 100L << 20;
    public const long PixelLimit = 100_000_000;
    public const int ZipItemsLimit = 100_000, MatRows = 100, MatColumns = 30;
    /// <summary>V1 A: one file taken out of a .zip: at most 1 GB, and at most 100 times what it took in the .zip.</summary>
    public const long ZipOutLimit = 1L << 30, ZipRatio = 100;
    /// <summary>The largest side of a picture as it is kept to be drawn (a larger one is drawn smaller, its size stays known).</summary>
    public const int ImageSide = 8192;

    public static ViewerKind KindOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".gguf" => ViewerKind.Gguf,
        ".zip" => ViewerKind.Zip,
        ".mat" => ViewerKind.Mat,
        ".docx" or ".docm" or ".xlsx" or ".xlsm" or ".pptx" or ".pptm" or ".vsdx" => ViewerKind.Office,
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".ico" => ViewerKind.Image,
        ".pdf" => ViewerKind.Pdf,          // S6.81
        ".mp4" or ".webm" or ".mp3" or ".wav" or ".m4a" or ".ogg" or ".mkv" or ".avi" or ".flac" or ".mov" or ".wmv" => ViewerKind.Media,
        _ => ViewerKind.None,
    };

    /// <summary>S6.81 (M1 A): what the web view plays; the other sound and video files are said to be not playable here.</summary>
    public static bool Playable(string path) => Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".webm" or ".mp3" or ".wav" or ".m4a" or ".ogg";

    /// <summary>S6.81: the engine copies a PDF before it reads it, at most 1 GB.</summary>
    public const long PdfLimit = 1L << 30;

    /// <summary>The largest file of the kind that is read whole; null: no limit.</summary>
    public static long? LimitOf(ViewerKind kind) => kind switch
    {
        ViewerKind.Mat => MatLimit,
        ViewerKind.Office => OfficeLimit,
        ViewerKind.Image => ImageLimit,
        ViewerKind.Pdf => PdfLimit,
        _ => null,
    };

    // ------------------------------------------------------------------ .gguf
    public static ViewerParts Gguf(string path, Func<string, string> t)
    {
        var report = GgufMetadataReader.ReadHeader(path);
        if (!report.IsValidGguf) throw new ViewerProblem("workbench.view.bad", report.ErrorMessage ?? "GGUF");
        var head = new List<IReadOnlyList<string>>
        {
            Row(t("workbench.gguf.name"), report.ModelName),
            Row(t("workbench.gguf.arch"), report.Architecture),
            Row(t("workbench.gguf.quant"), report.QuantizationLabel),
            Row(t("workbench.gguf.version"), report.Version.ToString(CultureInfo.InvariantCulture)),
            Row(t("workbench.gguf.tensors"), report.TensorCount.ToString("N0", CultureInfo.InvariantCulture)),
            Row(t("workbench.gguf.context"), Number(report.ContextLength)),
            Row(t("workbench.gguf.layers"), Number(report.BlockCount)),
            Row(t("workbench.gguf.embedding"), Number(report.EmbeddingLength)),
            Row(t("workbench.gguf.heads"), Number(report.AttentionHeadCount) + " / " + Number(report.AttentionHeadCountKv)),
        };
        var text = new StringBuilder(Table(head)).Append('\n');
        text.Append(t("workbench.gguf.meta")).Append('\n').Append(Table(report.MetadataEntries.Select(e => Row(e.Key, e.ValueType, e.DisplayValue))));
        text.Append('\n').Append(t("workbench.gguf.tensorlist")).Append('\n')
            .Append(Table(report.Tensors.Select(x => Row(x.Index.ToString(CultureInfo.InvariantCulture), x.Name, x.ShapeLabel, x.TensorType))));
        string? note = report.TensorCount > (ulong)report.Tensors.Count ? string.Format(CultureInfo.InvariantCulture, t("workbench.gguf.more"), report.Tensors.Count) : null;
        return new([new(report.ModelName, text.ToString())], note);

        static string Number(long? n) => n?.ToString("N0", CultureInfo.InvariantCulture) ?? "—";
    }

    // ------------------------------------------------------------------ .zip
    public static ZipListing Zip(string path, CancellationToken cancel = default)
    {
        try { return ZipReader.List(path, cancel); }
        catch (Exception e) when (e is InvalidDataException or IOException or NotSupportedException or ArgumentException) { throw new ViewerProblem("workbench.view.bad", e.Message); }
    }

    /// <summary>Why one item may not be taken out (V1 A), or null. Its name is only its last part; the folders in the .zip are not made.</summary>
    public static string? ZipRefusal(ZipItem item)
    {
        if (item.Folder) return "workbench.zip.folder";
        string name = item.Name.Replace('\\', '/');
        if (name.StartsWith('/') || name.Contains(':') || name.Split('/').Any(p => p is ".." or "."))
            return "workbench.zip.unsafe";
        string last = name[(name.LastIndexOf('/') + 1)..];
        if (last.Length == 0 || last.Trim().Length == 0 || last.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || last.TrimEnd().EndsWith('.')
            || Reserved(last)) return "workbench.zip.unsafe";
        if (item.Size > ZipOutLimit) return "workbench.zip.toolarge";
        if (item.Size > item.Packed * ZipRatio) return "workbench.zip.bomb";          // codex680 #8: small ones too, as V1 A says
        return null;
    }

    /// <summary>CON, NUL, COM1, LPT1… (with any ending) are devices of Windows, not files.</summary>
    private static bool Reserved(string name)
    {
        string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && stem[3] is >= '0' and <= '9' or '¹' or '²' or '³';
    }

    public static string ZipFileName(ZipItem item)
    {
        string name = item.Name.Replace('\\', '/');
        return name[(name.LastIndexOf('/') + 1)..].Trim();
    }

    // ------------------------------------------------------------------ .mat
    public static ViewerParts Mat(string path, Func<string, string> t)
    {
        MatFileParseResult mat;
        try
        {
            using var file = WorkbenchFile.OpenShared(path);
            if (file.Length > MatLimit) throw new ViewerProblem("workbench.view.toolarge", Size(MatLimit));
            var bytes = new byte[file.Length];
            file.ReadExactly(bytes);
            mat = MatlabMatFileParser.ParseBytes(path, bytes);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException or OverflowException or FormatException or NotSupportedException or EndOfStreamException)
        {
            throw new ViewerProblem("workbench.view.bad", e.Message);
        }
        if (!mat.IsV73Hdf5 && mat.Variables.Count == 0 && mat.WarningMessage is { } wrong) throw new ViewerProblem("workbench.view.bad", wrong);
        var parts = mat.Variables.Select(v => new ViewerPart($"{v.Name}  {v.DimensionsLabel} {v.ArrayClass}", MatText(v, t))).ToList();
        if (parts.Count == 0) parts.Add(new(t("workbench.mat.none"), mat.WarningMessage ?? mat.HeaderDescription));
        string? note = mat.IsV73Hdf5 ? t("workbench.mat.v73") : null;
        return new(parts, note);
    }

    private static string MatText(MatVariableInfo v, Func<string, string> t)
    {
        var text = new StringBuilder();
        text.Append(v.Name).Append("  ").Append(v.DimensionsLabel).Append("  ").Append(v.ArrayClass).Append('\n').Append(v.SummaryText).Append('\n');
        if (v.MinValue is { } min) text.Append(string.Format(CultureInfo.InvariantCulture, "min {0:G6}   max {1:G6}   mean {2:G6}   NaN {3}\n", min, v.MaxValue, v.MeanValue, v.NanCount));
        if (v.CharText is { } chars) text.Append('\n').Append(chars).Append('\n');
        if (v.StructFieldNames is { Count: > 0 } fields) text.Append('\n').Append(t("workbench.mat.fields")).Append(' ').Append(string.Join(", ", fields)).Append('\n');
        if (v.NumericPreviewGrid is { } grid)
        {
            int rows = Math.Min(grid.GetLength(0), MatRows), cols = Math.Min(grid.GetLength(1), MatColumns);
            var table = new List<IReadOnlyList<string>> { Enumerable.Range(0, cols + 1).Select(c => c == 0 ? "" : c.ToString(CultureInfo.InvariantCulture)).ToList() };
            for (int r = 0; r < rows; r++)
                table.Add(Enumerable.Range(0, cols + 1).Select(c => c == 0 ? (r + 1).ToString(CultureInfo.InvariantCulture) : grid[r, c - 1].ToString("G6", CultureInfo.InvariantCulture)).ToList());
            text.Append('\n').Append(Table(table));
            int allRows = v.Dimensions.Length > 0 ? v.Dimensions[0] : rows, allCols = v.Dimensions.Length > 1 ? v.Dimensions[1] : cols;
            if (allRows > rows || allCols > cols) text.Append(string.Format(CultureInfo.InvariantCulture, t("workbench.mat.cut"), rows, cols)).Append('\n');
        }
        if (v.Children is { Count: > 0 } children)
            foreach (var child in children.Take(50)) text.Append('\n').Append(MatText(child, t));
        return text.ToString();
    }

    // ------------------------------------------------------------------ Office
    public static ViewerParts Office(string path, Func<string, string> t)
    {
        long size = new FileInfo(path).Length;
        if (size > OfficeLimit) throw new ViewerProblem("workbench.view.toolarge", Size(OfficeLimit));
        string ext = Path.GetExtension(path).ToLowerInvariant();
        try
        {
            switch (ext)
            {
                case ".xlsx" or ".xlsm":
                {
                    var book = OpenXmlDocumentReader.ReadXlsx(path);
                    if (book.ErrorMessage is { } wrong && book.Sheets.Count == 0) throw new ViewerProblem("workbench.view.bad", wrong);
                    var parts = book.Sheets.Select(s => new ViewerPart(s.Name, Table(new[] { s.ColumnHeaders }.Concat(s.Rows), 40)
                        + (s.IsTruncated ? "\n" + string.Format(CultureInfo.InvariantCulture, t("workbench.office.rows"), s.Rows.Count, s.TotalRowCount) + "\n" : ""))).ToList();
                    return new(parts.Count > 0 ? parts : [new(Path.GetFileName(path), "")], null);
                }
                case ".pptx" or ".pptm":
                {
                    var deck = OpenXmlDocumentReader.ReadPptx(path);
                    if (deck.ErrorMessage is { } wrong && deck.Slides.Count == 0) throw new ViewerProblem("workbench.view.bad", wrong);
                    var text = new StringBuilder();
                    foreach (var slide in deck.Slides)
                    {
                        text.Append("── ").Append(string.Format(CultureInfo.InvariantCulture, t("workbench.office.slide"), slide.SlideNumber)).Append("  ").Append(slide.Title).Append('\n');
                        foreach (var p in slide.BodyParagraphs) text.Append("  ").Append(p).Append('\n');
                        foreach (var table in slide.Tables) text.Append(Table(table, 40));
                        if (slide.SpeakerNotes.Trim().Length > 0) text.Append(t("workbench.office.notes")).Append(' ').Append(slide.SpeakerNotes.Trim()).Append('\n');
                        text.Append('\n');
                    }
                    return new([new(Path.GetFileName(path), text.ToString())], Pictures(deck.Slides.Sum(s => s.EmbeddedImages.Count), t));
                }
                case ".vsdx":
                {
                    var drawing = OpenXmlDocumentReader.ReadVisio(path);
                    if (drawing.ErrorMessage is { } wrong && drawing.Pages.Count == 0) throw new ViewerProblem("workbench.view.bad", wrong);
                    var parts = drawing.Pages.Select(p => new ViewerPart(p.Name, VisioText(p, t))).ToList();
                    return new(parts.Count > 0 ? parts : [new(Path.GetFileName(path), "")], null);
                }
                default:
                {
                    var doc = OpenXmlDocumentReader.ReadDocx(path);
                    if (doc.ErrorMessage is { } wrong && doc.Blocks.Count == 0) throw new ViewerProblem("workbench.view.bad", wrong);
                    var text = new StringBuilder();
                    foreach (var block in doc.Blocks)
                    {
                        switch (block.Kind)
                        {
                            case WordBlockKind.Heading1: text.Append('\n').Append("# ").Append(block.Text).Append('\n'); break;
                            case WordBlockKind.Heading2: text.Append('\n').Append("## ").Append(block.Text).Append('\n'); break;
                            case WordBlockKind.Heading3: text.Append('\n').Append("### ").Append(block.Text).Append('\n'); break;
                            case WordBlockKind.ListItem: text.Append("  • ").Append(block.Text).Append('\n'); break;
                            case WordBlockKind.Table: text.Append(Table(block.TableRows ?? [], 40)); break;
                            default: text.Append(block.Text).Append('\n'); break;
                        }
                    }
                    return new([new(Path.GetFileName(path), text.ToString().TrimStart('\n'))], Pictures(doc.EmbeddedImages.Count, t));
                }
            }
        }
        catch (Exception e) when (e is InvalidDataException or IOException or System.Xml.XmlException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            throw new ViewerProblem("workbench.view.bad", e.Message);
        }
    }

    private static string? Pictures(int count, Func<string, string> t) => count == 0 ? null : string.Format(CultureInfo.InvariantCulture, t("workbench.office.pictures"), count);

    private static string VisioText(VisioPageModel page, Func<string, string> t)
    {
        var text = new StringBuilder();
        text.Append(page.Name).Append(string.Format(CultureInfo.InvariantCulture, "  {0:0.##} × {1:0.##} in\n\n", page.PageWidthInches, page.PageHeightInches));
        text.Append(t("workbench.office.shapes")).Append('\n')
            .Append(Table(page.Shapes.Where(s => !s.IsConnector).Select(s => Row(s.Id, s.Name, s.Text.Replace('\n', ' '))), 50));
        if (page.Connectors.Count > 0)
            text.Append('\n').Append(t("workbench.office.links")).Append('\n').Append(Table(page.Connectors.Select(c => Row(c.FromShapeId + " → " + c.ToShapeId, c.Label)), 50));
        return text.ToString();
    }

    // ------------------------------------------------------------------ pictures
    /// <summary>Its size without drawing it, from the first bytes; null: not one of the kinds that are shown.</summary>
    public static (int Width, int Height, string Format)? ImageSize(ReadOnlySpan<byte> b)
    {
        static int Be16(ReadOnlySpan<byte> s, int at) => s[at] << 8 | s[at + 1];
        static int Le16(ReadOnlySpan<byte> s, int at) => s[at] | s[at + 1] << 8;
        if (b.Length >= 24 && b[0] == 0x89 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G')
            return ((int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(b[16..]), (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(b[20..]), "PNG");
        if (b.Length >= 10 && b[0] == 'G' && b[1] == 'I' && b[2] == 'F') return (Le16(b, 6), Le16(b, 8), "GIF");
        if (b.Length >= 26 && b[0] == 'B' && b[1] == 'M')
            return (System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(b[18..]), Math.Abs(System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(b[22..])), "BMP");
        if (b.Length >= 30 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P')
        {
            if (b[12] == 'V' && b[13] == 'P' && b[14] == '8' && b[15] == ' ') return (Le16(b, 26) & 0x3FFF, Le16(b, 28) & 0x3FFF, "WebP");
            if (b[12] == 'V' && b[13] == 'P' && b[14] == '8' && b[15] == 'L')
            {
                uint bits = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(b[21..]);
                return ((int)(bits & 0x3FFF) + 1, (int)(bits >> 14 & 0x3FFF) + 1, "WebP");
            }
            if (b[12] == 'V' && b[13] == 'P' && b[14] == '8' && b[15] == 'X')
                return ((b[24] | b[25] << 8 | b[26] << 16) + 1, (b[27] | b[28] << 8 | b[29] << 16) + 1, "WebP");
            return null;
        }
        if (b.Length >= 22 && b[0] == 0 && b[1] == 0 && b[2] == 1 && b[3] == 0) return (b[6] == 0 ? 256 : b[6], b[7] == 0 ? 256 : b[7], "ICO");
        if (b.Length >= 4 && b[0] == 0xFF && b[1] == 0xD8)
        {
            int at = 2;
            while (at + 9 < b.Length)
            {
                if (b[at] != 0xFF) { at++; continue; }
                byte marker = b[at + 1];
                if (marker is 0xD8 or 0x01 || marker is >= 0xD0 and <= 0xD7) { at += 2; continue; }
                if (marker is >= 0xC0 and <= 0xCF && marker is not 0xC4 and not 0xC8 and not 0xCC) return (Be16(b, at + 7), Be16(b, at + 5), "JPEG");
                at += 2 + Be16(b, at + 2);
            }
        }
        return null;
    }

    public static ViewerImage Image(string path)
    {
        byte[] bytes;
        using (var file = WorkbenchFile.OpenShared(path))
        {
            if (file.Length > ImageLimit) throw new ViewerProblem("workbench.view.toolarge", Size(ImageLimit));
            bytes = new byte[file.Length];
            file.ReadExactly(bytes);
        }
        if (ImageSize(bytes) is not var (width, height, format) || width <= 0 || height <= 0) throw new ViewerProblem("workbench.view.bad", Path.GetExtension(path));
        if ((long)width * height > PixelLimit) throw new ViewerProblem("workbench.image.pixels", width, height);
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var bitmap = width >= height && width > ImageSide ? Bitmap.DecodeToWidth(stream, ImageSide)
                : height > ImageSide ? Bitmap.DecodeToHeight(stream, ImageSide) : new Bitmap(stream);
            return new(bitmap, width, height, format);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { throw new ViewerProblem("workbench.view.bad", format); }
    }

    // ------------------------------------------------------------------ text
    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("0.#", CultureInfo.InvariantCulture) + " GB",
        >= 1L << 20 => (bytes / (double)(1L << 20)).ToString("0.#", CultureInfo.InvariantCulture) + " MB",
        >= 1L << 10 => (bytes / (double)(1L << 10)).ToString("0.#", CultureInfo.InvariantCulture) + " KB",
        _ => bytes.ToString(CultureInfo.InvariantCulture) + " B",
    };

    private static IReadOnlyList<string> Row(params string[] cells) => cells;

    /// <summary>Rows as columns of text (a Chinese sign takes two places), each cell at most <paramref name="widest"/> places.</summary>
    public static string Table(IEnumerable<IReadOnlyList<string>> rows, int widest = 80)
    {
        var all = rows.Select(r => r.Select(c => Cut((c ?? "").Replace("\r", "").Replace('\n', ' ').Replace('\t', ' '), widest)).ToList()).ToList();
        if (all.Count == 0) return "";
        int columns = all.Max(r => r.Count);
        var widths = new int[columns];
        foreach (var row in all)
            for (int c = 0; c < row.Count; c++) widths[c] = Math.Max(widths[c], Width(row[c]));
        var text = new StringBuilder();
        foreach (var row in all)
        {
            for (int c = 0; c < row.Count; c++)
            {
                text.Append(row[c]);
                if (c < row.Count - 1) text.Append(' ', widths[c] - Width(row[c]) + 2);
            }
            text.Append('\n');
        }
        return text.ToString();

        static string Cut(string s, int most)
        {
            if (Width(s) <= most) return s;
            var cut = new StringBuilder();
            int w = 0;
            foreach (char ch in s)
            {
                int add = Wide(ch) ? 2 : 1;
                if (w + add > most - 1) break;
                cut.Append(ch);
                w += add;
            }
            return cut.Append('…').ToString();
        }
    }

    private static int Width(string s)
    {
        int w = 0;
        foreach (char ch in s) w += Wide(ch) ? 2 : 1;
        return w;
    }

    private static bool Wide(char ch) => ch is >= '\u1100' and <= '\u115F' or >= '\u2E80' and <= '\uA4CF' or >= '\uAC00' and <= '\uD7A3' or >= '\uF900' and <= '\uFAFF' or >= '\uFE30' and <= '\uFE4F' or >= '\uFF00' and <= '\uFF60' or >= '\uFFE0' and <= '\uFFE6';
}
