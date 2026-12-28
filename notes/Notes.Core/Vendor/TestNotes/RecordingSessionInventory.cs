namespace TestNotes.DocumentCore;

/// <summary>ON-I2-D4-A: read-only document-scoped recording session lifecycle view.
/// Existing WAV/JSON sidecars and .tnote archives are never changed by scanning.</summary>
public enum RecordingSessionAvailability
{
    Ready,
    PlayableWithStaleLinks,
    InvalidAsset,
    DuplicateIdentity
}

public sealed class RecordingSessionInventoryEntry
{
    public required AudioSessionCatalogEntry Asset { get; init; }
    public Guid DocumentId => Asset.DocumentId;
    public Guid RecordingId => Asset.RecordingId;
    public DateTimeOffset StartedUtc => Asset.StartedUtc;
    public long DurationMilliseconds => Asset.DurationMilliseconds;
    public string AudioPath => Asset.AudioPath;
    public string MetadataPath => Asset.MetadataPath;
    public int RawInkAnchorCount { get; init; }
    public int ActiveInkAnchorCount { get; init; }
    public int StaleInkAnchorCount { get; init; }
    public int RawTextAnchorCount { get; init; }
    public int ActiveTextAnchorCount { get; init; }
    public int StaleTextAnchorCount { get; init; }
    public RecordingSessionAvailability Availability { get; init; }
    public bool IsPlayable => Asset.IsValid && Availability is
        (RecordingSessionAvailability.Ready or RecordingSessionAvailability.PlayableWithStaleLinks);
    public string Label => Availability switch
    {
        RecordingSessionAvailability.Ready => "已驗證，能播放",
        RecordingSessionAvailability.PlayableWithStaleLinks => "可播放；有失效的文字／筆跡錨點",
        RecordingSessionAvailability.DuplicateIdentity => "重複 RecordingId；禁止播放",
        _ => "資產驗證失敗；禁止播放"
    };
}

public static class RecordingSessionInventory
{
    /// <summary>Build inventory from verified legacy audio sidecars + current note snapshot.
    /// A stale/deleted/hidden link is counted but cannot be used to navigate.
    /// Duplicate GUID identities fail closed even if files differ only by casing.</summary>
    public static IReadOnlyList<RecordingSessionInventoryEntry> Scan(
        NoteDocument document, string? directoryOverride = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        DocumentValidator.Validate(document);
        var assets = AudioSessionCatalog.Scan(document.Id,
            document.Pages.Select(p => p.Id), directoryOverride);
        var duplicates = assets.Where(x => x.RecordingId != Guid.Empty)
            .GroupBy(x => x.RecordingId)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key).ToHashSet();
        var output = new List<RecordingSessionInventoryEntry>(assets.Count);
        foreach (var asset in assets)
        {
            if (asset.RecordingId != Guid.Empty && duplicates.Contains(asset.RecordingId))
            {
                output.Add(new RecordingSessionInventoryEntry {
                    Asset = asset, Availability = RecordingSessionAvailability.DuplicateIdentity
                });
                continue;
            }
            if (!asset.IsValid)
            {
                output.Add(new RecordingSessionInventoryEntry {
                    Asset = asset, Availability = RecordingSessionAvailability.InvalidAsset
                });
                continue;
            }
            // Re-load with the existing bounded RIFF and SHA-256 gate instead of trusting
            // unverified metadata. The extra disk read prevents unchecked link counts.
            try
            {
                var session = AudioTimelineSidecarStore.Load(asset.MetadataPath);
                if (string.IsNullOrEmpty(asset.AudioPath) || !File.Exists(asset.AudioPath) ||
                    Math.Abs(AudioTimelineSidecarStore.ValidateWave(asset.AudioPath) -
                        session.DurationMilliseconds) > 5000)
                    throw new InvalidDataException("Recording WAV path or duration mismatch.");
                if (session.DocumentId != document.Id || session.RecordingId != asset.RecordingId)
                    throw new InvalidDataException("Foreign or changed recording identity.");
                var aligned = UnifiedAudioAnchorIndex.Create(session, document);
                int rawInk = session.InkAnchors.Count;
                int liveInk = aligned.Anchors.Count(a => a.Kind == LinkedAudioAnchorKind.Ink);
                int rawText = document.TextAudioAnchors?.Count(a =>
                    a.RecordingId == session.RecordingId) ?? 0;
                int liveText = aligned.Anchors.Count(a => a.Kind == LinkedAudioAnchorKind.Text);
                int staleInk = rawInk - liveInk;
                int staleText = rawText - liveText;
                if (staleInk < 0 || staleText < 0)
                    throw new InvalidDataException("Invalid linked anchor count.");
                output.Add(new RecordingSessionInventoryEntry {
                    Asset = asset, RawInkAnchorCount = rawInk, ActiveInkAnchorCount = liveInk,
                    StaleInkAnchorCount = staleInk, RawTextAnchorCount = rawText,
                    ActiveTextAnchorCount = liveText, StaleTextAnchorCount = staleText,
                    Availability = staleInk + staleText == 0
                        ? RecordingSessionAvailability.Ready
                        : RecordingSessionAvailability.PlayableWithStaleLinks
                });
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or
                UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
            {
                output.Add(new RecordingSessionInventoryEntry {
                    Asset = asset, Availability = RecordingSessionAvailability.InvalidAsset
                });
            }
        }
        return output.OrderByDescending(e => e.StartedUtc)
            .ThenBy(e => e.RecordingId)
            .ThenBy(e => e.MetadataPath, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Selection guard. Call before opening a recording, not just at refresh time.</summary>
    public static AudioTimelineRecording VerifySelected(RecordingSessionInventoryEntry entry,
        NoteDocument document)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(document);
        if (!entry.IsPlayable || entry.DocumentId != document.Id ||
            entry.RecordingId == Guid.Empty || string.IsNullOrEmpty(entry.MetadataPath))
            throw new InvalidDataException("Recording not playable for this document.");
        var session = AudioTimelineSidecarStore.Load(entry.MetadataPath);
        if (!File.Exists(entry.AudioPath) ||
            Math.Abs(AudioTimelineSidecarStore.ValidateWave(entry.AudioPath) -
                session.DurationMilliseconds) > 5000)
            throw new InvalidDataException("Selected WAV is absent or changed.");
        if (session.DocumentId != document.Id || session.RecordingId != entry.RecordingId)
            throw new InvalidDataException("Selected recording identity changed.");
        // Re-check physical ink/text identities as page/edit state can change after inventory.
        _ = UnifiedAudioAnchorIndex.Create(session, document);
        return session;
    }
}
