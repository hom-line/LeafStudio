namespace TestNotes.DocumentCore;

/// <summary>Pending text timestamp captured during an actual active audio session.
/// Not persisted until the WAV/JSON sidecar has been successfully published.</summary>
public sealed record PendingTextAudioCapture(Guid PageId, Guid TextItemId, long MediaTimeMs);

/// <summary>D3-B: capture-on-first-substantive-edit, scoped to one recording.
/// Never guesses timestamps for old notes or edits while paused.</summary>
public sealed class AudioTextCaptureJournal
{
    private readonly HashSet<Guid> _seenTextIds = new();
    private readonly List<PendingTextAudioCapture> _pending = new();
    public Guid DocumentId { get; }
    public Guid RecordingId { get; }
    public int Count => _pending.Count;

    public AudioTextCaptureJournal(Guid documentId, Guid recordingId)
    {
        if (documentId == Guid.Empty || recordingId == Guid.Empty)
            throw new ArgumentException("Invalid recording identity.");
        DocumentId = documentId;
        RecordingId = recordingId;
    }

    public bool Offer(Guid documentId, Guid pageId, Guid textItemId, string? text,
        bool isRecording, long mediaTimeMs)
    {
        if (documentId != DocumentId || pageId == Guid.Empty || textItemId == Guid.Empty)
            return false;
        if (!isRecording || String.IsNullOrWhiteSpace(text) ||
            String.Equals(text.Trim(), "輸入文字…", StringComparison.Ordinal))
            return false;
        if (mediaTimeMs < 0 || mediaTimeMs > AudioTimelineSidecarStore.MaxDurationMilliseconds)
            return false;
        if (_seenTextIds.Contains(textItemId)) return false;
        if (_pending.Count >= TextAudioAnchorService.MaxAnchors)
            throw new InvalidDataException("Text capture anchor capacity exceeded.");
        _seenTextIds.Add(textItemId);
        _pending.Add(new PendingTextAudioCapture(pageId, textItemId, mediaTimeMs));
        return true;
    }

    public IReadOnlyList<PendingTextAudioCapture> Snapshot() => _pending.ToArray();

    /// <summary>Called only after successful SidecarStore.Publish, on an atomic document
    /// candidate. Deleted text is skipped; moved text uses its current actual page.</summary>
    public static int CommitPublished(NoteDocument document, AudioTimelineRecording published,
        IReadOnlyList<PendingTextAudioCapture> captured)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(published);
        ArgumentNullException.ThrowIfNull(captured);
        AudioTimelineSidecarStore.Validate(published);
        if (published.DocumentId != document.Id || published.DurationMilliseconds <= 0)
            throw new InvalidDataException("Recording/document identity or duration mismatch.");
        if (captured.Count > TextAudioAnchorService.MaxAnchors)
            throw new InvalidDataException("Too many captured text anchors.");
        DocumentValidator.Validate(document);
        var unique = new HashSet<Guid>();
        int committed = 0;
        foreach (var capture in captured)
        {
            if (capture is null || capture.PageId == Guid.Empty ||
                capture.TextItemId == Guid.Empty || !unique.Add(capture.TextItemId) ||
                capture.MediaTimeMs < 0 || capture.MediaTimeMs > published.DurationMilliseconds)
                throw new InvalidDataException("Invalid captured text/media position.");
            // A deleted item is intentionally not resurrected. A moved item uses
            // the latest page identity so links cannot become orphaned.
            Guid owningPage = Guid.Empty;
            foreach (var page in document.Pages)
                if (page.Layers.Any(layer => layer.Elements.OfType<TextElement>()
                    .Any(t => t.Id == capture.TextItemId)))
                {
                    owningPage = page.Id;
                    break;
                }
            if (owningPage == Guid.Empty) continue;
            if (document.TextAudioAnchors?.Any(a =>
                a.RecordingId == published.RecordingId &&
                a.TextItemId == capture.TextItemId) == true) continue;
            TextAudioAnchorService.Add(document, published, owningPage,
                capture.TextItemId, capture.MediaTimeMs);
            committed++;
        }
        DocumentValidator.Validate(document);
        return committed;
    }
}
