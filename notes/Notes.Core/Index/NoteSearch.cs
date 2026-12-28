using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.Index;

/// <summary>Search rule of the notes centre: same fields and comparison as test_notes' LocalNoteSearch
/// (case-insensitive substring in the note title, page names, flow text, tags and visible text elements;
/// 1-120 characters after trimming). Local only: no OCR, no persistent full-text index.</summary>
public static class NoteSearch
{
    public const int MaxTermLength = 120;

    public static string? NormalizeQuery(string? query)
    {
        string q = (query ?? "").Trim();
        return q.Length is >= 1 and <= MaxTermLength ? q : null;
    }

    public static bool Matches(NoteDocument doc, string needle)
    {
        bool Has(string? text) => !string.IsNullOrEmpty(text) && text.Contains(needle, StringComparison.OrdinalIgnoreCase);
        if (Has(doc.Title)) return true;
        foreach (var page in doc.Pages)
        {
            if (Has(page.Name) || Has(page.FlowText)) return true;
            if ((page.Tags ?? []).Any(Has)) return true;
            if (page.Layers.Where(l => l.IsVisible).SelectMany(l => l.Elements).OfType<TextElement>().Any(t => Has(t.Text))) return true;
        }
        return false;
    }

    /// <summary>The searched fields joined with U+0001 (cannot be typed in a query), so a cached string gives the same
    /// answer as <see cref="Matches"/> without keeping the whole note in memory.</summary>
    public static string SearchableText(NoteDocument doc)
    {
        var parts = new List<string?> { doc.Title };
        foreach (var page in doc.Pages)
        {
            parts.Add(page.Name);
            parts.Add(page.FlowText);
            parts.AddRange(page.Tags ?? []);
            parts.AddRange(page.Layers.Where(l => l.IsVisible).SelectMany(l => l.Elements).OfType<TextElement>().Select(t => t.Text));
        }
        return string.Join('\u0001', parts.Where(p => !string.IsNullOrEmpty(p)));
    }

    public static bool MatchesText(string searchable, string needle) =>
        !needle.Contains('\u0001', StringComparison.Ordinal) && searchable.Contains(needle, StringComparison.OrdinalIgnoreCase);

    /// <summary>Quick match on what the index already holds (title, preview), before notes are opened.</summary>
    public static bool MatchesEntry(NoteIndexEntry entry, string needle) =>
        entry.Title.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
        entry.PreviewText.Contains(needle, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Opening a note from the index: the file must still have the SHA-256 the index recorded
/// (as test_notes R5-I does before opening a notes-centre entry).</summary>
public static class NoteFiles
{
    public static LoadedNote LoadVerified(NoteIndexEntry entry)
    {
        if (!entry.IsVerifiedNote) throw new InvalidDataException("NOT_A_VERIFIED_NOTE");
        string before = SafeFiles.Sha256Hex(entry.Path);
        if (!string.Equals(before, entry.Sha256, StringComparison.Ordinal)) throw new InvalidDataException("NOTE_CHANGED_SINCE_SCAN");
        var loaded = NoteArchive.Load(entry.Path);
        if (loaded.Document.Id != entry.DocumentId || SafeFiles.Sha256Hex(entry.Path) != before)
            throw new InvalidDataException("NOTE_CHANGED_SINCE_SCAN");
        return loaded;
    }
}
