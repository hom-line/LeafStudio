namespace TestNotes.DocumentCore;

/// <summary>D3-C: transient, read-only bridge between verified WAV/JSON, persisted text anchors,
/// and visible ink strokes. No serialized schema changes and no invented timestamps.</summary>
public enum LinkedAudioAnchorKind { Text, Ink }

public sealed record LinkedAudioAnchor(Guid AnchorId, LinkedAudioAnchorKind Kind,
    Guid DocumentId, Guid RecordingId, Guid PageId, Guid ItemId,
    long MediaTimeMs, int PageIndex);

public sealed record LinkedAudioSnap(long MediaTimeMs, LinkedAudioAnchor? Anchor)
{
    public bool IsSnapped => Anchor is not null;
}

public sealed class UnifiedAudioAnchorIndex
{
    private readonly LinkedAudioAnchor[] _ordered;
    public Guid DocumentId { get; }
    public Guid RecordingId { get; }
    public long DurationMilliseconds { get; }
    public int SkippedTextAnchors { get; }
    public int MissingInkAnchors { get; }
    public IReadOnlyList<LinkedAudioAnchor> Anchors => Array.AsReadOnly(_ordered);

    private UnifiedAudioAnchorIndex(Guid documentId, Guid recordingId, long duration,
        IEnumerable<LinkedAudioAnchor> anchors, int skippedText, int missingInk)
    {
        DocumentId = documentId;
        RecordingId = recordingId;
        DurationMilliseconds = duration;
        _ordered = anchors.OrderBy(a => a.MediaTimeMs).ThenBy(a => a.PageIndex)
            .ThenBy(a => a.Kind).ThenBy(a => a.ItemId).ThenBy(a => a.AnchorId).ToArray();
        SkippedTextAnchors = skippedText;
        MissingInkAnchors = missingInk;
    }

    public static UnifiedAudioAnchorIndex Create(AudioTimelineRecording recording, NoteDocument document)
    {
        ArgumentNullException.ThrowIfNull(recording);
        ArgumentNullException.ThrowIfNull(document);
        AudioTimelineSidecarStore.Validate(recording);
        DocumentValidator.Validate(document);
        if (recording.DocumentId != document.Id || recording.DurationMilliseconds <= 0)
            throw new InvalidDataException("Recording/document identity or duration mismatch.");

        // This existing plan excludes hidden layers, deleted strokes and mismatched pages.
        var inkPlan = AudioInkPlaybackPlan.Create(recording, document);
        var anchors = inkPlan.Cues.Select(c => new LinkedAudioAnchor(
            c.StrokeId, LinkedAudioAnchorKind.Ink, document.Id, recording.RecordingId,
            c.PageId, c.StrokeId, c.OffsetMilliseconds, c.PageIndex)).ToList();
        var visibleText = new Dictionary<Guid, (Guid PageId, int PageIndex)>();
        for (int i = 0; i < document.Pages.Count; i++)
        {
            var page = document.Pages[i];
            foreach (var layer in page.Layers.Where(l => l.IsVisible))
            foreach (var text in layer.Elements.OfType<TextElement>())
                visibleText.Add(text.Id, (page.Id, i));
        }
        int skipped = 0;
        foreach (var text in document.TextAudioAnchors ?? Enumerable.Empty<TextAudioAnchor>())
        {
            if (text.RecordingId != recording.RecordingId) continue;
            // Fail closed on stale/deleted/hidden text, disabled links and timestamps
            // outside this verified recording; never guess a nearby object/time.
            if (text.AnchorStatus != "active" || text.MediaTimeMs > recording.DurationMilliseconds ||
                !visibleText.TryGetValue(text.TextItemId, out var location) || location.PageId != text.PageId)
            {
                skipped++;
                continue;
            }
            anchors.Add(new LinkedAudioAnchor(text.AnchorId, LinkedAudioAnchorKind.Text,
                document.Id, recording.RecordingId, text.PageId, text.TextItemId,
                text.MediaTimeMs, location.PageIndex));
        }
        return new UnifiedAudioAnchorIndex(document.Id, recording.RecordingId,
            recording.DurationMilliseconds, anchors, skipped, inkPlan.MissingAnchorCount);
    }

    public LinkedAudioAnchor? Find(LinkedAudioAnchorKind kind, Guid anchorId) =>
        anchorId == Guid.Empty ? null : _ordered.FirstOrDefault(a => a.Kind == kind && a.AnchorId == anchorId);

    private int LowerBound(long time)
    {
        int lo = 0, hi = _ordered.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (_ordered[mid].MediaTimeMs < time) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private int UpperBound(long time)
    {
        int lo = 0, hi = _ordered.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (_ordered[mid].MediaTimeMs <= time) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    /// <summary>Moves to a different media timestamp; ties resolve to a stable first item.</summary>
    public LinkedAudioAnchor? Previous(long time)
    {
        var i = LowerBound(Math.Clamp(time, 0, DurationMilliseconds)) - 1;
        return i < 0 ? null : _ordered[LowerBound(_ordered[i].MediaTimeMs)];
    }

    public LinkedAudioAnchor? Next(long time)
    {
        var i = UpperBound(Math.Clamp(time, 0, DurationMilliseconds));
        return i >= _ordered.Length ? null : _ordered[i];
    }

    /// <summary>Both 12 px AND 600 ms must hold. Uses media time, never speed-scaled wall time.</summary>
    public LinkedAudioSnap Snap(long targetMs, AudioWaveformViewport viewport, double widthPixels,
        double pixelTolerance = 12, long timeToleranceMs = 600)
    {
        ArgumentNullException.ThrowIfNull(viewport);
        if (viewport.DurationMilliseconds != DurationMilliseconds ||
            !double.IsFinite(widthPixels) || widthPixels <= 0 ||
            !double.IsFinite(pixelTolerance) || pixelTolerance < 0 || pixelTolerance > 100 ||
            timeToleranceMs < 0 || timeToleranceMs > 60_000)
            throw new ArgumentOutOfRangeException(nameof(viewport), "Invalid viewport or snapping tolerance.");
        var target = Math.Clamp(targetMs, 0, DurationMilliseconds);
        var first = LowerBound(target);
        LinkedAudioAnchor? best = null;
        double bestDistance = double.PositiveInfinity;
        long bestTime = long.MaxValue;
        for (int side = 0; side < 2; side++)
        {
            int i = side == 0 ? first : first - 1;
            if (i < 0 || i >= _ordered.Length) continue;
            var candidate = _ordered[LowerBound(_ordered[i].MediaTimeMs)];
            long delta = Math.Abs(candidate.MediaTimeMs - target);
            if (delta > timeToleranceMs || !viewport.Contains(candidate.MediaTimeMs)) continue;
            double distance = Math.Abs(viewport.PixelFromTime(candidate.MediaTimeMs, widthPixels) -
                viewport.PixelFromTime(target, widthPixels));
            if (distance <= pixelTolerance && (distance < bestDistance ||
                (distance == bestDistance && delta < bestTime)))
            {
                best = candidate; bestDistance = distance; bestTime = delta;
            }
        }
        return best is null ? new LinkedAudioSnap(target, null) : new LinkedAudioSnap(best.MediaTimeMs, best);
    }
}
