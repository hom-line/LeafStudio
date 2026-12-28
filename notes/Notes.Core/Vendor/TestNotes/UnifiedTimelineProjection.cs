namespace TestNotes.DocumentCore;

/// <summary>D3-D: presentation-only, viewport-bounded projection of verified audio anchors.
/// Never changes an anchor, recording, page, audio clock, or document transaction.</summary>
public enum UnifiedTimelineFilter { All, Text, Ink }

public sealed record UnifiedTimelineCluster(
    int Bucket, long FirstTimeMs, long LastTimeMs,
    int TextCount, int InkCount, IReadOnlyList<LinkedAudioAnchor> Members)
{
    public int Count => Members.Count;
    public long RepresentativeTimeMs => Members[0].MediaTimeMs;
}

public static class UnifiedTimelineProjection
{
    public const int MaximumColumns = 512;
    public const double DefaultClusterPixels = 14;

    public static IReadOnlyList<UnifiedTimelineCluster> VisibleClusters(
        UnifiedAudioAnchorIndex index, AudioWaveformViewport viewport, double widthPixels,
        UnifiedTimelineFilter filter = UnifiedTimelineFilter.All, double clusterPixels = DefaultClusterPixels)
    {
        ArgumentNullException.ThrowIfNull(index);
        return VisibleClusters(index.Anchors, index.DocumentId, index.RecordingId,
            index.DurationMilliseconds, viewport, widthPixels, filter, clusterPixels);
    }

    // Separately testable without a WAV file or a WPF renderer. Source must already be
    // in stable media-time order (UnifiedAudioAnchorIndex guarantees this in production).
    public static IReadOnlyList<UnifiedTimelineCluster> VisibleClusters(
        IReadOnlyList<LinkedAudioAnchor> source, Guid documentId, Guid recordingId,
        long durationMs, AudioWaveformViewport viewport, double widthPixels,
        UnifiedTimelineFilter filter = UnifiedTimelineFilter.All, double clusterPixels = DefaultClusterPixels)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(viewport);
        if (documentId == Guid.Empty || recordingId == Guid.Empty || durationMs <= 0 ||
            viewport.DurationMilliseconds != durationMs || !Enum.IsDefined(filter) ||
            !double.IsFinite(widthPixels) || widthPixels <= 0 || widthPixels > 100_000 ||
            !double.IsFinite(clusterPixels) || clusterPixels < 6 || clusterPixels > 200)
            throw new ArgumentOutOfRangeException(nameof(viewport), "Invalid projection identity, time range, filter or display size.");

        // Bounded to <=512 marker elements regardless of total document page/anchor count.
        double binWidth = Math.Max(clusterPixels, widthPixels / MaximumColumns);
        var buckets = new SortedDictionary<int, List<LinkedAudioAnchor>>();
        int lo = 0, hi = source.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (source[mid].MediaTimeMs < viewport.StartMilliseconds) lo = mid + 1;
            else hi = mid;
        }
        for (int i = lo; i < source.Count; i++)
        {
            var anchor = source[i];
            if (anchor.MediaTimeMs > viewport.EndMilliseconds) break;
            if (anchor.DocumentId != documentId || anchor.RecordingId != recordingId ||
                anchor.AnchorId == Guid.Empty || anchor.PageId == Guid.Empty ||
                anchor.ItemId == Guid.Empty || anchor.MediaTimeMs < 0 ||
                anchor.MediaTimeMs > durationMs ||
                (filter == UnifiedTimelineFilter.Text && anchor.Kind != LinkedAudioAnchorKind.Text) ||
                (filter == UnifiedTimelineFilter.Ink && anchor.Kind != LinkedAudioAnchorKind.Ink))
                continue;
            double pixel = viewport.PixelFromTime(anchor.MediaTimeMs, widthPixels);
            int bucket = Math.Clamp((int)Math.Floor(Math.Max(0, pixel) / binWidth), 0, MaximumColumns - 1);
            if (!buckets.TryGetValue(bucket, out var members))
                buckets.Add(bucket, members = new List<LinkedAudioAnchor>());
            members.Add(anchor);
        }
        var result = new List<UnifiedTimelineCluster>(buckets.Count);
        foreach (var (bucket, members) in buckets)
        {
            // Stable across repeated renders, identical-time ties and filter toggles.
            var ordered = members.OrderBy(a => a.MediaTimeMs).ThenBy(a => a.PageIndex)
                .ThenBy(a => a.Kind).ThenBy(a => a.ItemId).ThenBy(a => a.AnchorId).ToArray();
            result.Add(new UnifiedTimelineCluster(bucket, ordered[0].MediaTimeMs,
                ordered[^1].MediaTimeMs,
                ordered.Count(a => a.Kind == LinkedAudioAnchorKind.Text),
                ordered.Count(a => a.Kind == LinkedAudioAnchorKind.Ink),
                Array.AsReadOnly(ordered)));
        }
        return result.AsReadOnly();
    }
}
