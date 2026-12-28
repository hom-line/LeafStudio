namespace TestNotes.DocumentCore;

/// <summary>D3-A opt-in text/audio link in the original test_notes .tnote document.
/// Links contain only IDs and media positions, never WAV bytes or guessed wall-clock times.</summary>
public sealed class TextAudioAnchor
{
    public Guid AnchorId { get; set; } = Guid.NewGuid();
    public Guid DocumentId { get; set; }
    public Guid RecordingId { get; set; }
    public Guid PageId { get; set; }
    public Guid TextItemId { get; set; }
    public long MediaTimeMs { get; set; }
    /// <summary>Only active/disabled supported. Deletion/missing items are fail-closed,
    /// not silently re-linked to an unrelated text object.</summary>
    public string AnchorStatus { get; set; } = "active";
}

public static class TextAudioAnchorService
{
    public const int MaxAnchors = 10_000;

    /// <summary>Validate all persisted links against actual text elements and parent document.
    /// Does NOT claim existence of a separate WAV sidecar; that check belongs to the audio catalog.</summary>
    public static void Validate(NoteDocument document, HashSet<Guid>? existingIds = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.TextAudioAnchors is null) return; // legacy files
        if (document.TextAudioAnchors.Count > MaxAnchors)
            throw new InvalidDataException("Too many text/audio anchors.");

        var textPages = new Dictionary<Guid, Guid>();
        foreach (var page in document.Pages)
        foreach (var layer in page.Layers)
        foreach (var text in layer.Elements.OfType<TextElement>())
            textPages.Add(text.Id, page.Id);

        var anchorIds = new HashSet<Guid>();
        var recordingTextPairs = new HashSet<(Guid recording, Guid text)>();
        foreach (var anchor in document.TextAudioAnchors)
        {
            if (anchor is null || anchor.AnchorId == Guid.Empty ||
                !anchorIds.Add(anchor.AnchorId) ||
                (existingIds is not null && !existingIds.Add(anchor.AnchorId)) ||
                anchor.DocumentId != document.Id || anchor.RecordingId == Guid.Empty ||
                anchor.PageId == Guid.Empty || anchor.TextItemId == Guid.Empty ||
                anchor.MediaTimeMs < 0 ||
                anchor.MediaTimeMs > AudioTimelineSidecarStore.MaxDurationMilliseconds ||
                anchor.AnchorStatus is not ("active" or "disabled") ||
                !textPages.TryGetValue(anchor.TextItemId, out var owningPage) ||
                owningPage != anchor.PageId ||
                !recordingTextPairs.Add((anchor.RecordingId, anchor.TextItemId)))
                throw new InvalidDataException("Invalid, duplicate, foreign, or orphaned text/audio anchor.");
        }
    }

    /// <summary>Manual or caller-authorized link ONLY. Caller supplies an explicitly selected
    /// media timestamp and a validated recording; paused/offline auto-linking is not implemented.</summary>
    public static TextAudioAnchor Add(NoteDocument document, AudioTimelineRecording recording,
        Guid pageId, Guid textItemId, long mediaTimeMs)
    {
        ArgumentNullException.ThrowIfNull(document);
        AudioTimelineSidecarStore.Validate(recording);
        DocumentValidator.Validate(document);
        if (recording.DocumentId != document.Id || recording.DurationMilliseconds < 1 ||
            mediaTimeMs < 0 || mediaTimeMs > recording.DurationMilliseconds)
            throw new InvalidDataException("Recording identity or media position mismatch.");
        if (!document.Pages.Any(p => p.Id == pageId &&
                p.Layers.Any(l => l.Elements.OfType<TextElement>().Any(t => t.Id == textItemId))))
            throw new InvalidDataException("Text element does not belong to the specified page.");
        if (document.TextAudioAnchors?.Any(a =>
                a.RecordingId == recording.RecordingId && a.TextItemId == textItemId) == true)
            throw new InvalidDataException("This recording/text pair already has an anchor.");

        var anchor = new TextAudioAnchor
        {
            DocumentId = document.Id,
            RecordingId = recording.RecordingId,
            PageId = pageId,
            TextItemId = textItemId,
            MediaTimeMs = mediaTimeMs
        };
        document.TextAudioAnchors ??= new List<TextAudioAnchor>();
        document.TextAudioAnchors.Add(anchor);
        DocumentValidator.Validate(document);
        return anchor;
    }

    public static bool Remove(NoteDocument document, Guid anchorId)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (anchorId == Guid.Empty) throw new ArgumentException("Empty anchor ID.", nameof(anchorId));
        if (document.TextAudioAnchors is null) return false;
        bool changed = document.TextAudioAnchors.RemoveAll(a => a.AnchorId == anchorId) != 0;
        if (document.TextAudioAnchors.Count == 0) document.TextAudioAnchors = null;
        return changed;
    }

    /// <summary>Couple text deletion with anchor removal inside DocumentAtomicEditor.Execute.</summary>
    public static bool DeleteText(NoteDocument document, Guid pageId, Guid textItemId)
    {
        ArgumentNullException.ThrowIfNull(document);
        var page = document.Pages.SingleOrDefault(p => p.Id == pageId)
            ?? throw new InvalidDataException("Unknown source page.");
        var layer = page.Layers.SingleOrDefault(l => l.Elements.Any(e => e.Id == textItemId))
            ?? throw new InvalidDataException("Unknown text item.");
        if (layer.IsLocked) throw new InvalidDataException("Cannot delete from a locked layer.");
        if (layer.Elements.Single(e => e.Id == textItemId) is not TextElement)
            throw new InvalidDataException("Target element is not text.");
        int removed = layer.Elements.RemoveAll(e => e.Id == textItemId);
        document.TextAudioAnchors?.RemoveAll(a => a.TextItemId == textItemId);
        if (document.TextAudioAnchors?.Count == 0) document.TextAudioAnchors = null;
        return removed == 1;
    }

    internal static void RebindMovedText(NoteDocument document, Guid textId, Guid destinationPageId)
    {
        if (document.TextAudioAnchors is null) return;
        foreach (var anchor in document.TextAudioAnchors.Where(a => a.TextItemId == textId))
            anchor.PageId = destinationPageId;
    }

    internal static void RemoveForDeletedPage(NoteDocument document, Guid pageId)
    {
        document.TextAudioAnchors?.RemoveAll(a => a.PageId == pageId);
        if (document.TextAudioAnchors?.Count == 0) document.TextAudioAnchors = null;
    }
}
