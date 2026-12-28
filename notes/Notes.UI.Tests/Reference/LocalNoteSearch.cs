namespace TestNotes.DocumentCore;

/// <summary>On-demand local search. No OCR, cloud, persistent index, or .tnote mutation.</summary>
public sealed record LocalSearchHit(
    Guid DocumentId, string DocumentTitle, string? SourcePath, Guid PageId,
    int PageNumber, Guid? ElementId, string Field, string Preview)
{
    public bool IsFrom(Guid documentId) => DocumentId == documentId;
    public string Display => $"{DocumentTitle} · {(PageNumber > 0 ? $"第 {PageNumber} 頁" : "筆記標題")} · {Field}: {Preview}";
}

public sealed record LocalSearchIssue(string FileName, string Description);
public sealed record LocalSearchReport(
    IReadOnlyList<LocalSearchHit> Hits,
    IReadOnlyList<LocalSearchIssue> Issues,
    int DocumentsRead,
    bool Limited);

public static class LocalNoteSearch
{
    public const int MaxTermLength = 120;
    public const int MaxHits = 200;
    public const int MaxCatalogDocuments = 40;

    public static LocalSearchReport Find(NoteDocument active, string query, string? activePath = null,
        NotebookCatalog? catalog = null, int maxHits = MaxHits, int maxOtherDocuments = MaxCatalogDocuments)
    {
        ArgumentNullException.ThrowIfNull(active);
        DocumentValidator.Validate(active);
        if (query is null || query.Trim().Length is < 1 or > MaxTermLength)
            throw new ArgumentException("搜尋文字需介於 1 到 120 個字元。", nameof(query));
        if (maxHits is < 1 or > MaxHits || maxOtherDocuments is < 0 or > MaxCatalogDocuments)
            throw new ArgumentOutOfRangeException(nameof(maxHits), "Search limits exceeded.");
        if (catalog is not null) NotebookCatalogStore.Validate(catalog);
        string needle = query.Trim();
        var hits = new List<LocalSearchHit>();
        var issues = new List<LocalSearchIssue>();
        int documentsRead = 1;
        bool limited = false;

        void Add(NoteDocument document, string? path)
        {
            void Match(string? text, Guid pageId, int pageNumber, Guid? elementId, string field)
            {
                if (string.IsNullOrEmpty(text)) return;
                int pos = text.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
                if (pos < 0) return;
                if (hits.Count >= maxHits) { limited = true; return; }
                int from = Math.Max(0, pos - 28);
                int until = Math.Min(text.Length, pos + needle.Length + 44);
                string preview = text[from..until].Replace('\r', ' ').Replace('\n', ' ');
                if (from > 0) preview = "…" + preview;
                if (until < text.Length) preview += "…";
                hits.Add(new(document.Id, document.Title, path, pageId, pageNumber, elementId, field, preview));
            }
            Match(document.Title, Guid.Empty, 0, null, "筆記名稱");
            for (int i = 0; i < document.Pages.Count; i++)
            {
                var page = document.Pages[i];
                Match(page.Name, page.Id, i + 1, null, "頁面名稱");
                Match(page.FlowText, page.Id, i + 1, null, "連續文字");
                foreach (string tag in page.Tags ?? Enumerable.Empty<string>())
                    Match(tag, page.Id, i + 1, null, "標籤");
                foreach (var item in page.Layers.Where(l => l.IsVisible)
                    .SelectMany(l => l.Elements).OfType<TextElement>())
                    Match(item.Text, page.Id, i + 1, item.Id, "文字");
            }
        }

        Add(active, activePath);
        if (catalog is not null && hits.Count < maxHits)
        {
            var entries = catalog.Sections.SelectMany(s => s.Entries)
                .Where(e => e.DocumentId != active.Id)
                .OrderBy(e => e.DocumentId).ToArray();
            foreach (var entry in entries.Take(maxOtherDocuments))
            {
                try
                {
                    var other = NoteArchive.Load(entry.FilePath).Document;
                    if (other.Id != entry.DocumentId)
                        throw new InvalidDataException("Notebook index DocumentId mismatch.");
                    documentsRead++;
                    Add(other, entry.FilePath);
                    if (hits.Count >= maxHits) { limited = true; break; }
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
                {
                    issues.Add(new(Path.GetFileName(entry.FilePath), ex.Message));
                }
            }
            if (entries.Length > maxOtherDocuments) limited = true;
        }
        return new(hits.AsReadOnly(), issues.AsReadOnly(), documentsRead, limited);
    }
}
