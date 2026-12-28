using System.Security.Cryptography;
using System.Text.Json;

namespace TestNotes.DocumentCore;

/// <summary>
/// R5-BC: Optional sidecar for page-to-page links and human-reviewed extracted text.
/// It is deliberately NOT part of .tnote, and does not perform OCR inference.
/// </summary>
public sealed class NoteEnrichmentIndex
{
    public int Version { get; set; } = 1;
    public Guid DocumentId { get; set; }
    public Guid Revision { get; set; }
    public List<InternalPageLink> Links { get; set; } = new();
    public List<ReviewedSourceText> TextReviews { get; set; } = new();
}

public sealed class InternalPageLink
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid FromPageId { get; set; }
    public Guid ToPageId { get; set; }
    public string Label { get; set; } = "";
}

public sealed class ReviewedSourceText
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PageId { get; set; }
    /// <summary>PDF background or image asset hash; never arbitrary path.</summary>
    public string AssetId { get; set; } = "";
    public string SourceType { get; set; } = ""; // pdf | image
    public string Text { get; set; } = "";
    public string Provenance { get; set; } = "manual"; // manual | external-ocr
    public bool HumanVerified { get; set; }
    public DateTimeOffset? VerifiedAtUtc { get; set; }
}

public sealed record ReviewedSearchHit(Guid PageId, Guid ReviewId, string Preview);

public static class NoteEnrichmentStore
{
    private const int MaxBytes = 1024 * 1024;
    private static readonly JsonSerializerOptions JsonSettings = new() { WriteIndented = true };

    public static string DefaultPath(Guid documentId)
    {
        if (documentId == Guid.Empty) throw new ArgumentException("Empty DocumentId.", nameof(documentId));
        return Path.Combine(AppDataRoots.Local,
            "test_notes", "enrichment_v1", documentId.ToString("N"), "review.json");
    }

    public static NoteEnrichmentIndex Load(string path, NoteDocument note)
    {
        DocumentValidator.Validate(note);
        if (!File.Exists(path)) return new NoteEnrichmentIndex { DocumentId = note.Id };
        if (new FileInfo(path).Length > MaxBytes) throw new InvalidDataException("Enrichment index too large.");
        NoteEnrichmentIndex index;
        try
        {
            index = JsonSerializer.Deserialize<NoteEnrichmentIndex>(File.ReadAllBytes(path), JsonSettings)
                ?? throw new InvalidDataException("Enrichment index is empty.");
        }
        catch (JsonException ex) { throw new InvalidDataException("Corrupted enrichment index.", ex); }
        Validate(index, note);
        return index;
    }

    public static NoteEnrichmentIndex Save(string path, NoteDocument note, NoteEnrichmentIndex index)
    {
        DocumentValidator.Validate(note);
        Validate(index, note);
        string full = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(full) ?? throw new ArgumentException("Invalid path.",nameof(path));
        Directory.CreateDirectory(directory);
        // A persistent lock *file* is harmless after a crash; only the handle is exclusive.
        using var gate = new FileStream(full + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        NoteEnrichmentIndex current = Load(full, note);
        if (index.Revision != current.Revision)
            throw new IOException("Enrichment was changed in another window: reload first.");
        var next = new NoteEnrichmentIndex {
            Version = 1, DocumentId = note.Id, Revision = Guid.NewGuid(),
            Links = index.Links.Select(x => new InternalPageLink {
                Id = x.Id, FromPageId = x.FromPageId, ToPageId = x.ToPageId, Label = x.Label
            }).ToList(),
            TextReviews = index.TextReviews.Select(x => new ReviewedSourceText {
                Id=x.Id, PageId=x.PageId, AssetId=x.AssetId, SourceType=x.SourceType,
                Text=x.Text, Provenance=x.Provenance, HumanVerified=x.HumanVerified,
                VerifiedAtUtc=x.VerifiedAtUtc
            }).ToList()
        };
        Validate(next,note);
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(next,JsonSettings);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("Enrichment index exceeds limit.");
        var temp = Path.Combine(directory, ".enrich-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(bytes); stream.Flush(flushToDisk:true); }
            var check = Load(temp,note);
            if (check.Revision != next.Revision) throw new InvalidDataException("Staged data verification failed.");
            if (File.Exists(full)) File.Replace(temp, full, full + ".bak");
            else File.Move(temp, full);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return next;
    }

    public static void Validate(NoteEnrichmentIndex index, NoteDocument note)
    {
        DocumentValidator.Validate(note);
        if (index is null || index.Version != 1 || index.DocumentId != note.Id ||
            index.Links is null || index.TextReviews is null ||
            index.Links.Count > 256 || index.TextReviews.Count > 200)
            throw new InvalidDataException("Invalid enrichment identity/version/limits.");
        var pages = note.Pages.ToDictionary(x => x.Id);
        var ids = new HashSet<Guid>();
        foreach (var link in index.Links)
        {
            if (link is null || link.Id == Guid.Empty || !ids.Add(link.Id) ||
                !pages.ContainsKey(link.FromPageId) || !pages.ContainsKey(link.ToPageId) ||
                string.IsNullOrWhiteSpace(link.Label) || link.Label.Length > 80 ||
                link.Label != link.Label.Trim() || link.Label.Any(char.IsControl))
                throw new InvalidDataException("Invalid internal page link.");
        }
        foreach (var item in index.TextReviews)
        {
            if (item is null || item.Id == Guid.Empty || !ids.Add(item.Id) ||
                !pages.TryGetValue(item.PageId, out var page) ||
                item.SourceType is not ("pdf" or "image") ||
                item.Provenance is not ("manual" or "external-ocr") ||
                item.Text is null || item.Text.Length is < 1 or > 10000 ||
                item.Text.Any(x => x == '\0') ||
                (item.HumanVerified != item.VerifiedAtUtc.HasValue))
                throw new InvalidDataException("Invalid reviewed text entry.");
            DocumentValidator.AssetId(item.AssetId);
            bool sourceExists = item.SourceType == "pdf"
                ? page.PdfBackground?.AssetId == item.AssetId
                : page.Layers.SelectMany(l => l.Elements).OfType<ImageElement>()
                    .Any(img => img.AssetId == item.AssetId);
            if (!sourceExists) throw new InvalidDataException("Reviewed text source is missing or stale.");
        }
    }

    public static InternalPageLink AddLink(NoteEnrichmentIndex index, NoteDocument note,
        Guid fromPageId, Guid toPageId, string label)
    {
        var item = new InternalPageLink { FromPageId=fromPageId, ToPageId=toPageId, Label=label?.Trim() ?? "" };
        index.Links.Add(item);
        try { Validate(index,note); } catch { index.Links.Remove(item); throw; }
        return item;
    }

    public static ReviewedSourceText AddText(NoteEnrichmentIndex index, NoteDocument note,
        Guid pageId, string assetId, string sourceType, string text, string provenance = "manual")
    {
        var item = new ReviewedSourceText { PageId=pageId, AssetId=assetId, SourceType=sourceType,
            Text=text ?? "", Provenance=provenance, HumanVerified=false };
        index.TextReviews.Add(item);
        try { Validate(index,note); } catch { index.TextReviews.Remove(item); throw; }
        return item;
    }

    public static void VerifyText(NoteEnrichmentIndex index, NoteDocument note, Guid reviewId)
    {
        var item = index.TextReviews.SingleOrDefault(x => x.Id == reviewId)
            ?? throw new InvalidDataException("Unknown review entry.");
        item.HumanVerified = true;
        item.VerifiedAtUtc = DateTimeOffset.UtcNow;
        Validate(index,note);
    }

    public static IReadOnlyList<ReviewedSearchHit> SearchVerified(NoteEnrichmentIndex index,
        NoteDocument note, string query)
    {
        Validate(index,note);
        if (string.IsNullOrWhiteSpace(query) || query.Trim().Length > 120)
            throw new ArgumentException("Query must be 1 to 120 characters.",nameof(query));
        string term=query.Trim();
        return index.TextReviews.Where(x => x.HumanVerified &&
            x.Text.Contains(term,StringComparison.OrdinalIgnoreCase)).Take(100)
            .Select(x => new ReviewedSearchHit(x.PageId,x.Id,x.Text.Length<=90 ? x.Text : x.Text[..90]+"…"))
            .ToArray();
    }
}

/// <summary>Explicitly unsupported OCR inference until a licensed offline adapter is configured.</summary>
public interface IOpticalTextRecognizer
{
    Task<string> RecognizeAsync(ReadOnlyMemory<byte> imageBytes, CancellationToken cancellationToken);
}
