using System.Security.Cryptography;
using DuplexScanPDF.Notes.Engine;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.Pdf;

public sealed record PdfNoteResult(bool Ok, string Code, string Message, string? NotePath = null, Guid DocumentId = default, int Pages = 0)
{
    /// <summary>S4.10 R6: <see cref="Message"/> with its text key, for the English interface.</summary>
    public NoteMessage? Text { get; init; }

    public static PdfNoteResult Fail(PdfImportVerdict v) => new(false, v.Code, v.Message, null, default, v.Pages) { Text = v.Text };
}

/// <summary>NC N2: PDF → a NEW .tnote (D2: always a new note; D3: over a limit → refused, nothing written).
/// The note has exactly the shape test_notes R5-K gives an imported PDF (MainWindow.ImportPdfFromVerifiedBytes):
/// one page per PDF page named "PDF n", size = displayed CropBox in WPF units (96/72), one empty layer, and a
/// PdfBackground {AssetId = SHA-256 of the PDF, PageIndex, Geometry = CropBox + /Rotate}; the PDF bytes are the
/// only asset. Every PDF fact comes from the engine (0.9.2+ for the CropBox, NC-D14). The source PDF is only read.
/// Saved with test_notes' own NoteArchive.Save (temp file, verify, non-overwriting move) and read back.</summary>
public static class PdfNoteBuilder
{
    public static PdfNoteResult Create(string pdfPath, string targetFolder, IPdfEngine engine, Func<DateTimeOffset>? now = null)
    {
        if (string.IsNullOrWhiteSpace(targetFolder) || !Path.IsPathFullyQualified(targetFolder))
            return new(false, "E_TARGET", "沒有可以存放新筆記的資料夾。") { Text = NoteMessage.Of("core.new.no_folder", "沒有可以存放新筆記的資料夾。") };
        var verdict = PdfImportPreflight.Check(pdfPath, engine, out var facts);
        if (!verdict.Ok || facts is null) return PdfNoteResult.Fail(verdict);

        byte[] bytes;
        try { bytes = SafeFiles.ReadBounded(pdfPath, PdfImportPreflight.MaxBytes); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { return new(false, "E_PATH", "無法讀取這個 PDF。") { Text = NoteMessage.Of("core.import.unreadable", "無法讀取這個 PDF。") }; }
        string sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if (!sha.Equals(facts.Sha256, StringComparison.OrdinalIgnoreCase))
            return new(false, "E_HASH_MISMATCH", "檔案在檢查時被改動，請稍後再試。") { Text = NoteMessage.Of("core.import.changed", "檔案在檢查時被改動，請稍後再試。") };

        var pages = new List<NotePage>(facts.Pages);
        for (int i = 0; i < facts.Pages; i++)
        {
            var size = facts.PageSizes[i];
            if (size.Crop is not { } c)
                return new(false, "E_ENGINE", "DuplexScanPDF 引擎版本太舊（需要 0.9.2 以上），請到元件中心更新。") { Text = NoteMessage.Of("core.import.engine_old", "DuplexScanPDF 引擎版本太舊（需要 0.9.2 以上），請到元件中心更新。") };
            var geometry = new PdfPageGeometry(c.Left, c.Bottom, c.Width, c.Height, size.Rotation);
            try { geometry.Validate(); }
            catch (InvalidDataException) { return new(false, "E_PAGE_GEOMETRY", $"第 {i + 1} 頁的頁面範圍無效，無法變成筆記。", Pages: facts.Pages) { Text = NoteMessage.Of("core.import.page_box_invalid", $"第 {i + 1} 頁的頁面範圍無效，無法變成筆記。", (i + 1).ToString()) }; }
            double w = geometry.DisplayWidth * (96.0 / 72.0), h = geometry.DisplayHeight * (96.0 / 72.0);
            if (!double.IsFinite(w) || !double.IsFinite(h) || w < 1 || h < 1 || w > PdfImportPreflight.MaxPageWpfUnits || h > PdfImportPreflight.MaxPageWpfUnits)
                return new(false, "E_PAGE_GEOMETRY", $"第 {i + 1} 頁太大（超過 4096 單位），無法變成筆記。", Pages: facts.Pages) { Text = NoteMessage.Of("core.import.page_too_big", $"第 {i + 1} 頁太大（超過 4096 單位），無法變成筆記。", (i + 1).ToString()) };
            pages.Add(new NotePage
            {
                Name = $"PDF {i + 1}", Width = w, Height = h,
                PdfBackground = new PdfBackgroundReference { AssetId = sha, PageIndex = i, Geometry = geometry },
                Layers = [new NoteLayer()],
            });
        }
        string title = Path.GetFileNameWithoutExtension(pdfPath).Trim();
        if (title.Length == 0) title = "新筆記";
        if (title.Length > 200) title = title[..200];
        var doc = new NoteDocument { Title = title, ModifiedUtc = (now ?? (() => DateTimeOffset.UtcNow))().ToUniversalTime(), Pages = pages };
        var assets = new Dictionary<string, byte[]>(StringComparer.Ordinal) { [sha] = bytes };

        for (int attempt = 0; ; attempt++)
        {
            string target;
            try
            {
                Directory.CreateDirectory(targetFolder);
                target = PdfImportPreflight.NewNotePath(targetFolder, pdfPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { return new(false, "E_TARGET", "無法在筆記資料夾建立新檔案。") { Text = NoteMessage.Of("core.new.cannot_create", "無法在筆記資料夾建立新檔案。") }; }
            try
            {
                NoteArchive.Save(doc, target, assets);
            }
            catch (IOException) when (File.Exists(target) && attempt < 3)
            {
                continue;                     // the name was taken in the meantime: pick the next "(n)"
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            { return new(false, "E_WRITE", "新筆記沒有存成功，沒有留下檔案。") { Text = NoteMessage.Of("core.new.not_saved", "新筆記沒有存成功，沒有留下檔案。") }; }
            try
            {
                var loaded = NoteArchive.Load(target);
                if (loaded.Document.Id != doc.Id || loaded.Document.Pages.Count != pages.Count || !loaded.Assets.ContainsKey(sha))
                    return new(false, "E_VERIFY", "新筆記存好後讀回不一致，請不要使用這個檔案：" + Path.GetFileName(target), target) { Text = NoteMessage.Of("core.import.verify_mismatch", "新筆記存好後讀回不一致，請不要使用這個檔案：" + Path.GetFileName(target), Path.GetFileName(target)) };
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException)
            { return new(false, "E_VERIFY", "新筆記存好後讀不回來，請不要使用這個檔案：" + Path.GetFileName(target), target) { Text = NoteMessage.Of("core.import.verify_unreadable", "新筆記存好後讀不回來，請不要使用這個檔案：" + Path.GetFileName(target), Path.GetFileName(target)) }; }
            return new(true, "OK", $"已建立新筆記「{Path.GetFileName(target)}」（{pages.Count} 頁），原 PDF 沒有改動。", target, doc.Id, pages.Count) { Text = NoteMessage.Of("core.import.created", $"已建立新筆記「{Path.GetFileName(target)}」（{pages.Count} 頁），原 PDF 沒有改動。", Path.GetFileName(target), pages.Count.ToString()) };
        }
    }
}

/// <summary>NC-D6: the folders the "匯入 PDF" list shows (besides 瀏覽…). pdf_sources.json in the notes data folder,
/// at most 64 KiB and 16 folders; a broken file counts as empty.</summary>
public static class PdfSourceFolders
{
    public const long MaxBytes = 64 * 1024;
    public const int MaxFolders = 16;

    private sealed class FileModel
    {
        public int Version { get; set; } = 1;
        public List<string> Folders { get; set; } = [];
    }

    public static IReadOnlyList<string> Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return [];
            var parsed = System.Text.Json.JsonSerializer.Deserialize<FileModel>(SafeFiles.ReadBounded(path, MaxBytes));
            return parsed is { Version: 1, Folders: not null } && Normalize(parsed.Folders) is { } ok ? ok : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        { return []; }
    }

    public static void Save(string path, IEnumerable<string> folders)
    {
        var ok = Normalize(folders) ?? throw new InvalidDataException("Invalid, duplicate or too many folders.");
        byte[] bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new FileModel { Folders = [.. ok] },
            new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        if (bytes.Length > MaxBytes) throw new InvalidDataException("Folder list too large.");
        SafeFiles.WriteAtomic(path, s => s.Write(bytes));
    }

    public static IReadOnlyList<string>? Normalize(IEnumerable<string> folders)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string f in folders)
        {
            if (string.IsNullOrWhiteSpace(f) || f.Length > 1000 || !Path.IsPathFullyQualified(f)) return null;
            string full = Path.GetFullPath(f).TrimEnd(Path.DirectorySeparatorChar);
            if (full.Length == 0 || !seen.Add(full)) return null;
            list.Add(full);
        }
        return list.Count <= MaxFolders ? list : null;
    }
}
