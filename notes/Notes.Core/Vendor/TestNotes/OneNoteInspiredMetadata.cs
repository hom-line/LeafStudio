using System.Text.Json;

namespace TestNotes.DocumentCore;

/// <summary>Original test_notes metadata for OneNote-inspired functionality.
/// No Microsoft executable or binary data is embedded.</summary>
public sealed class InkReplayMetadata
{
    public DateTimeOffset StartedUtc { get; set; }
    public int DurationMilliseconds { get; set; }
}

public sealed record InkReplayFrame(Guid StrokeId, int VisibleSamples, int TotalSamples,
    TimeSpan Position, bool EstimatedLegacyTiming);

public static class OneNoteInspiredMetadata
{
    public static void ValidateTags(IReadOnlyList<string>? tags)
    {
        if (tags is null) return;
        if (tags.Count > 16 || tags.Any(t => string.IsNullOrWhiteSpace(t) ||
            t.Length > 40 || t != t.Trim()) ||
            tags.Distinct(StringComparer.OrdinalIgnoreCase).Count() != tags.Count)
            throw new InvalidDataException("Invalid or duplicate page tags.");
    }

    public static void ValidateReplay(InkReplayMetadata? replay)
    {
        if (replay is null) return;
        if (replay.StartedUtc == default || replay.DurationMilliseconds < 1 ||
            replay.DurationMilliseconds > 600_000)
            throw new InvalidDataException("Invalid ink replay timing.");
    }

    public static IReadOnlyList<InkReplayFrame> MakeReplayFrames(NotePage page,
        int framesPerStroke = 12)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (framesPerStroke is < 2 or > 120) throw new ArgumentOutOfRangeException(nameof(framesPerStroke));
        var ink = page.Layers.SelectMany(l => l.Elements).OfType<InkElement>()
            .Where(i => i.Samples.Count > 0).ToList();
        // Real stroke-start timing is preserved for new ink. Legacy strokes do not
        // have timing, so replay uses their original stored order as an estimate.
        var ordered = ink.Select((value,index) => (value,index))
            .OrderBy(x => x.value.Replay is null ? 1 : 0)
            .ThenBy(x => x.value.Replay?.StartedUtc)
            .ThenBy(x => x.index).Select(x => x.value);
        var result = new List<InkReplayFrame>();
        var position = TimeSpan.Zero;
        foreach (var stroke in ordered)
        {
            ValidateReplay(stroke.Replay);
            bool estimate = stroke.Replay is null;
            int duration = stroke.Replay?.DurationMilliseconds ?? 250;
            for (int step = 1; step <= framesPerStroke; step++)
            {
                int visible = Math.Clamp((int)Math.Ceiling((double)stroke.Samples.Count * step / framesPerStroke),1,stroke.Samples.Count);
                result.Add(new InkReplayFrame(stroke.Id, visible, stroke.Samples.Count,
                    position + TimeSpan.FromMilliseconds(duration * step / framesPerStroke), estimate));
            }
            position += TimeSpan.FromMilliseconds(duration);
        }
        return result;
    }
}

/// <summary>Local-only index of .tnote documents (not a OneNote .one importer).</summary>
public sealed class NotebookCatalog
{
    public int Version { get; set; } = 1;
    public List<NotebookSection> Sections { get; set; } = new();
}
public sealed class NotebookSection
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "一般";
    public List<NotebookEntry> Entries { get; set; } = new();
}
public sealed class NotebookEntry
{
    public Guid DocumentId { get; set; }
    public string Title { get; set; } = "";
    public string FilePath { get; set; } = "";
}

public static class NotebookCatalogStore
{
    private const int MaxBytes = 1024 * 1024;
    public static string DefaultPath => Path.Combine(
        AppDataRoots.Local,
        "test_notes", "notebooks", "catalog.json");

    public static NotebookCatalog Load(string path)
    {
        if (!File.Exists(path)) return new NotebookCatalog();
        var file = new FileInfo(path);
        if (file.Length > MaxBytes) throw new InvalidDataException("Notebook catalog too large.");
        var data = JsonSerializer.Deserialize<NotebookCatalog>(File.ReadAllText(path))
            ?? throw new InvalidDataException("Notebook catalog is empty.");
        Validate(data);
        return data;
    }
    public static void Validate(NotebookCatalog catalog)
    {
        if (catalog.Version != 1 || catalog.Sections is null || catalog.Sections.Count > 100)
            throw new InvalidDataException("Invalid notebook catalog.");
        var sectionIds = new HashSet<Guid>();
        var noteIds = new HashSet<Guid>();
        foreach (var section in catalog.Sections)
        {
            if (section is null || section.Id == Guid.Empty || !sectionIds.Add(section.Id) ||
                string.IsNullOrWhiteSpace(section.Name) || section.Name.Length > 80 ||
                section.Entries is null || section.Entries.Count > 1000)
                throw new InvalidDataException("Invalid notebook section.");
            foreach (var entry in section.Entries)
            {
                if (entry is null || entry.DocumentId == Guid.Empty || !noteIds.Add(entry.DocumentId) ||
                    entry.Title is null || entry.Title.Length > 1000 ||
                    string.IsNullOrWhiteSpace(entry.FilePath) || !Path.IsPathFullyQualified(entry.FilePath) ||
                    !string.Equals(Path.GetExtension(entry.FilePath), ".tnote",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Invalid notebook entry.");
            }
        }
    }
    public static void Link(NotebookCatalog catalog, Guid sectionId, NoteDocument doc, string filePath)
    {
        Validate(catalog);
        DocumentValidator.Validate(doc);
        var section = catalog.Sections.SingleOrDefault(x => x.Id == sectionId)
            ?? throw new InvalidDataException("Unknown section.");
        string full = Path.GetFullPath(filePath);
        if (!File.Exists(full) || !full.EndsWith(".tnote",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Only saved .tnote files can be linked.");
        // Verify on disk: linking does not import code or change either .tnote.
        var loaded = NoteArchive.Load(full);
        if (loaded.Document.Id != doc.Id) throw new InvalidDataException("Document ID mismatch.");
        foreach (var other in catalog.Sections)
            other.Entries.RemoveAll(x => x.DocumentId == doc.Id);
        section.Entries.Add(new NotebookEntry { DocumentId = doc.Id, Title = doc.Title, FilePath = full });
        Validate(catalog);
    }
    public static void Save(string path, NotebookCatalog catalog)
    {
        Validate(catalog);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(catalog);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("Notebook catalog exceeds size limit.");
        string full = Path.GetFullPath(path);
        string dir = Path.GetDirectoryName(full) ?? throw new InvalidDataException("Invalid catalog path.");
        Directory.CreateDirectory(dir);
        string temporary = Path.Combine(dir, ".catalog-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(bytes); stream.Flush(flushToDisk: true); }
            _ = Load(temporary); // Validate serialized candidate before replacement.
            if (File.Exists(full)) File.Replace(temporary,full,full+".bak");
            else File.Move(temporary,full);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    public static IReadOnlyList<NotebookEntry> Search(NotebookCatalog catalog,string query)
    {
        Validate(catalog);
        if (string.IsNullOrWhiteSpace(query)) return catalog.Sections.SelectMany(s => s.Entries).ToList();
        string value = query.Trim();
        return catalog.Sections.SelectMany(s => s.Entries)
            .Where(e => e.Title.Contains(value,StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileName(e.FilePath).Contains(value,StringComparison.OrdinalIgnoreCase)).ToList();
    }
}
