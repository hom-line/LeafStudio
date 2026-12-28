using DuplexScanPDF.Notes.Engine;

namespace DuplexScanPDF.Notes.Pdf;

/// <summary>A row of the "匯入 PDF" list (PLAN 3.2): name, date, size; <see cref="QuickVerdict"/> is known
/// without opening the file (only the 16 MiB limit); the full check needs the engine.</summary>
public sealed record PdfCandidate(string Path, string Name, DateTimeOffset ModifiedUtc, long Size, PdfImportVerdict? QuickVerdict);

public sealed record PdfImportVerdict(bool Ok, string Code, string Message, int Pages = 0, string Sha256 = "")
{
    /// <summary>S4.10 R6: <see cref="Message"/> with its text key, for the English interface.</summary>
    public NoteMessage? Text { get; init; }
    public static PdfImportVerdict Pass(int pages, string sha) => new(true, "OK", "可以變成新筆記。", pages, sha) { Text = NoteMessage.Of("core.import.ok", "可以變成新筆記。") };
}

/// <summary>PDF → new note pre-check (D2: always a new note; D3: over the limit → refuse and explain, no
/// splitting). Limits are test_notes' (PdfAdapterContracts.MaxEmbeddedPdfBytes, DocumentValidator.MaxPages,
/// PdfImportLimits.MaxPageWpfUnits) and bridge spec v2; codes are the bridge's E_* codes. Every PDF fact comes
/// from the DuplexScanPDF engine; this class never parses PDF itself.</summary>
public static class PdfImportPreflight
{
    public const long MaxBytes = 16L * 1024 * 1024;
    public const int MaxPages = 100;
    public const double MaxPageWpfUnits = 4096;
    public const int MaxListed = 2000;

    /// <summary>Detailed result of PDF enumeration, containing newest candidates and truncation metadata.</summary>
    /// <param name="UnreadableFolders">Source folders that exist but could not be listed (access denied, I/O error,
    /// or an error part-way through); their files may be missing from <paramref name="Candidates"/>.</param>
    public sealed record PdfListResult(IReadOnlyList<PdfCandidate> Candidates, bool IsTruncated, int TotalFound, int UnreadableFolders = 0);

    /// <summary>Display order: newest first, then name (as before), then full path so equal names in two folders
    /// always come out in the same order. The heap keeps the first items by this order.</summary>
    private static int DisplayCompare(PdfCandidate x, PdfCandidate y)
    {
        int cmp = y.ModifiedUtc.CompareTo(x.ModifiedUtc);
        if (cmp != 0) return cmp;
        cmp = StringComparer.CurrentCultureIgnoreCase.Compare(x.Name, y.Name);
        return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(x.Path, y.Path);
    }

    private sealed class PdfCandidateMinComparer : IComparer<PdfCandidate>
    {
        public static readonly PdfCandidateMinComparer Instance = new();
        public int Compare(PdfCandidate? x, PdfCandidate? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            if (x is null) return -1;
            if (y is null) return 1;
            return DisplayCompare(y, x); // min-heap root = the item shown last
        }
    }

    /// <summary>PDFs directly in the chosen folders (not sub-folders), newest first. No engine call.</summary>
    public static IReadOnlyList<PdfCandidate> List(IEnumerable<string> folders) => ListWithDetails(folders, MaxListed).Candidates;

    /// <summary>Enumerates PDFs with bounded memory, keeping the newest limit items and reporting truncation.</summary>
    public static PdfListResult ListWithDetails(IEnumerable<string> folders, int limit = MaxListed)
    {
        if (limit <= 0) limit = MaxListed;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pq = new PriorityQueue<PdfCandidate, PdfCandidate>(limit, PdfCandidateMinComparer.Instance);
        int totalFound = 0, unreadable = 0;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false, IgnoreInaccessible = false, // non-recursive: only the folder itself can be inaccessible, and that must be reported
            ReturnSpecialDirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden,
        };
        foreach (string folder in folders)
        {
            if (string.IsNullOrWhiteSpace(folder) || !System.IO.Path.IsPathFullyQualified(folder) || !Directory.Exists(folder)) continue;
            IEnumerator<string> files;
            try { files = Directory.EnumerateFiles(folder, "*.pdf", options).GetEnumerator(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { unreadable++; continue; }

            using var folderFiles = files;
            while (true)
            {
                try { if (!files.MoveNext()) break; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { unreadable++; break; }
                string file = files.Current;
                if (!string.Equals(System.IO.Path.GetExtension(file), ".pdf", StringComparison.OrdinalIgnoreCase)) continue;
                string full = System.IO.Path.GetFullPath(file);
                if (!seen.Add(full)) continue;
                var info = new FileInfo(full);
                PdfCandidate candidate;
                try
                {
                    candidate = new PdfCandidate(full, info.Name, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero), info.Length, QuickCheck(info.Length));
                }
                catch (IOException) { continue; }
                totalFound++;

                if (pq.Count < limit)
                {
                    pq.Enqueue(candidate, candidate);
                }
                else
                {
                    var min = pq.Peek();
                    if (PdfCandidateMinComparer.Instance.Compare(candidate, min) > 0)
                    {
                        pq.Dequeue();
                        pq.Enqueue(candidate, candidate);
                    }
                }
            }
        }

        var list = new List<PdfCandidate>(pq.Count);
        while (pq.Count > 0)
        {
            list.Add(pq.Dequeue());
        }
        list.Sort(DisplayCompare);
        return new PdfListResult(list, totalFound > limit, totalFound, unreadable);
    }

    /// <summary>The checks that need no PDF parsing: empty file and the 16 MiB limit. Null = needs the engine.</summary>
    public static PdfImportVerdict? QuickCheck(long size)
    {
        if (size < 8) return new(false, "E_SCHEMA", "這不是有效的 PDF（檔案太小）。") { Text = NoteMessage.Of("core.import.too_small", "這不是有效的 PDF（檔案太小）。") };
        if (size > MaxBytes) return new(false, "E_SIZE_LIMIT", $"超過 16 MiB（{Mib(size)}），無法變成筆記。") { Text = NoteMessage.Of("core.import.size_limit", $"超過 16 MiB（{Mib(size)}），無法變成筆記。", Mib(size)) };
        return null;
    }

    public static PdfImportVerdict Check(string path, IPdfEngine engine) => Check(path, engine, out _);

    /// <summary>As <see cref="Check(string, IPdfEngine)"/>; <paramref name="facts"/> is the engine's answer when it
    /// gave one (N2 builds the new note from it, so the PDF is inspected only once).</summary>
    public static PdfImportVerdict Check(string path, IPdfEngine engine, out PdfFacts? facts)
    {
        facts = null;
        var info = new FileInfo(path);
        if (!info.Exists) return new(false, "E_PATH", "找不到這個檔案。") { Text = NoteMessage.Of("core.import.missing", "找不到這個檔案。") };
        if (QuickCheck(info.Length) is { } quick) return quick;
        try { facts = engine.Inspect(path); }
        catch (EngineException ex) when (ex.Code is "ENGINE_NOT_FOUND" or "ENGINE_FILES_MISSING" or "ENGINE_HASH_MISMATCH"
                                             or "ENGINE_PDFIUM_NOT_REVIEWED" or "ENGINE_INCOMPATIBLE" or "WORKER_START_FAILED")
        { return new(false, "E_ENGINE", "DuplexScanPDF 引擎無法使用，請到元件中心檢查。") { Text = NoteMessage.Of("core.import.engine_unavailable", "DuplexScanPDF 引擎無法使用，請到元件中心檢查。") }; }
        catch (EngineException ex) when (ex.Code is "SOURCE_CHANGED" or "WORK_COPY_CHANGED")
        { return new(false, "E_HASH_MISMATCH", "檔案在檢查時被改動，請稍後再試。") { Text = NoteMessage.Of("core.import.changed", "檔案在檢查時被改動，請稍後再試。") }; }
        catch (EngineException)
        { return new(false, "E_OPEN_FAILED", "無法開啟這個 PDF（可能已損壞）。") { Text = NoteMessage.Of("core.import.open_failed", "無法開啟這個 PDF（可能已損壞）。") }; }
        if (facts.NeedsPassword) return new(false, "E_PASSWORD", "這個 PDF 需要密碼，無法變成筆記。", 0, facts.Sha256) { Text = NoteMessage.Of("core.import.password", "這個 PDF 需要密碼，無法變成筆記。") };
        if (facts.Pages < 1) return new(false, "E_PAGE_LIMIT", "這個 PDF 沒有頁面。", 0, facts.Sha256) { Text = NoteMessage.Of("core.import.no_pages", "這個 PDF 沒有頁面。") };
        if (facts.Pages > MaxPages)
            return new(false, "E_PAGE_LIMIT", $"超過 100 頁（共 {facts.Pages} 頁），無法變成筆記。", facts.Pages, facts.Sha256) { Text = NoteMessage.Of("core.import.page_limit", $"超過 100 頁（共 {facts.Pages} 頁），無法變成筆記。", facts.Pages.ToString()) };
        if (facts.PageSizes.Count != facts.Pages) return new(false, "E_OPEN_FAILED", "無法讀取頁面尺寸。", facts.Pages, facts.Sha256) { Text = NoteMessage.Of("core.import.page_sizes", "無法讀取頁面尺寸。") };
        for (int i = 0; i < facts.PageSizes.Count; i++)
        {
            var s = facts.PageSizes[i];
            double w = s.Width * 96.0 / 72, h = s.Height * 96.0 / 72;
            if (!double.IsFinite(w) || !double.IsFinite(h) || w < 1 || h < 1 || w > MaxPageWpfUnits || h > MaxPageWpfUnits)
                return new(false, "E_PAGE_GEOMETRY", $"第 {i + 1} 頁太大（超過 4096 單位），無法變成筆記。", facts.Pages, facts.Sha256) { Text = NoteMessage.Of("core.import.page_too_big", $"第 {i + 1} 頁太大（超過 4096 單位），無法變成筆記。", (i + 1).ToString()) };
        }
        return PdfImportVerdict.Pass(facts.Pages, facts.Sha256);
    }

    /// <summary>D2 / NC-D9 (recommendation): file name of the new note in the target folder — the PDF's name,
    /// with " (2)", " (3)"… when taken. Never overwrites.</summary>
    public static string NewNotePath(string targetFolder, string pdfPath)
    {
        string stem = System.IO.Path.GetFileNameWithoutExtension(pdfPath).Trim();
        foreach (char c in System.IO.Path.GetInvalidFileNameChars()) stem = stem.Replace(c, '_');
        if (stem.Length == 0) stem = "新筆記";
        if (stem.Length > 120) stem = stem[..120];
        string candidate = System.IO.Path.Combine(targetFolder, stem + ".tnote");
        for (int n = 2; File.Exists(candidate); n++)
        {
            if (n > 9999) throw new IOException("No free note name.");
            candidate = System.IO.Path.Combine(targetFolder, $"{stem} ({n}).tnote");
        }
        return candidate;
    }

    private static string Mib(long bytes) => (bytes / 1024.0 / 1024.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MiB";
}
