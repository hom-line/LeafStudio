using System.IO;
using TestNotes.D4B.Core;
using TestNotes.D4B.IntegrationBridge;
using TestNotes.DocumentCore;
using TestNotes.D4C.PhysicalQuarantine;

namespace TestNotes.D4B.RealGateway;

/// <summary>Adapter to the REAL ON-I2-D4-A inventory and per-open WAV/JSON/SHA-256 gate.
/// This adapter never writes, deletes, migrates, or renames legacy assets.</summary>
public sealed class VerifiedD4ARecordingGateway : ID4ARecordingGateway, ID4ARecordingDiagnostics, IVerifiedQuarantineAssetSource
{
    private readonly Func<NoteDocument> _documentProvider;
    private readonly Guid _initialId;
    private readonly string? _audioDirectoryOverride;
    public string DocumentId { get; }
    public int RejectedAssetCount { get; private set; }

    public VerifiedD4ARecordingGateway(Func<NoteDocument> documentProvider, string? audioDirectoryOverride = null)
    {
        _documentProvider = documentProvider ?? throw new ArgumentNullException(nameof(documentProvider));
        var doc = _documentProvider() ?? throw new InvalidDataException("Missing current note.");
        if (doc.Id == Guid.Empty) throw new InvalidDataException("Empty document identity.");
        _initialId = doc.Id;
        DocumentId = _initialId.ToString("N");
        _audioDirectoryOverride = audioDirectoryOverride;
    }

    private NoteDocument Current()
    {
        var doc = _documentProvider() ?? throw new InvalidDataException("Current document missing.");
        if (doc.Id != _initialId) throw new InvalidDataException("Document switched; reopen Session Manager.");
        return doc;
    }

    private IReadOnlyList<RecordingSessionInventoryEntry> Inventory(NoteDocument document)
    {
        var items = RecordingSessionInventory.Scan(document, _audioDirectoryOverride);
        // Duplicate IDs are not silently coalesced: refuse the catalog until repaired.
        if (items.Any(s => s.Availability == RecordingSessionAvailability.DuplicateIdentity))
            throw new InvalidDataException("Duplicate recording identity; catalog blocked.");
        RejectedAssetCount = items.Count(s => !s.IsPlayable);
        return items;
    }

    public IReadOnlyList<SessionInfo> ReadCurrentDocumentSessions()
    {
        var current = Current();
        var items = Inventory(current);
        return items.Where(s => s.IsPlayable && s.RecordingId != Guid.Empty)
            .Select(s => new SessionInfo(DocumentId, s.RecordingId.ToString("N"),
                "錄音 " + s.StartedUtc.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss"),
                s.StartedUtc, TimeSpan.FromMilliseconds(s.DurationMilliseconds),
                s.ActiveTextAnchorCount, s.ActiveInkAnchorCount))
            .ToArray();
    }

    private bool Check(SessionInfo value)
    {
        if (value is null || value.DocumentId != DocumentId ||
            !Guid.TryParseExact(value.RecordingId, "N", out var id) || id == Guid.Empty) return false;
        try
        {
            var document = Current();
            var matching = Inventory(document).Where(s => s.RecordingId == id).ToArray();
            if (matching.Length != 1 || !matching[0].IsPlayable || matching[0].DocumentId != document.Id)
                return false;
            // Re-read the immutable WAV bytes, sidecar digest, document/anchor identities.
            _ = RecordingSessionInventory.VerifySelected(matching[0], document);
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
            or ArgumentException or System.Text.Json.JsonException)
        { return false; }
    }

    public bool ValidateSessionIdentityAndIntegrity(SessionInfo session) => Check(session);
    public bool ValidateBeforeOpen(SessionInfo session) => Check(session);
    /// <summary>Per-call validated source locations for safe D4-C2 physical snapshot.
    /// No inference from UI names, no filesystem scans outside the active document.</summary>
    public VerifiedQuarantineAsset ResolveVerified(string recordingId)
    {
        if (!Guid.TryParseExact(recordingId,"N",out var id) || id == Guid.Empty ||
            id.ToString("N")!=recordingId) throw new InvalidDataException("Recording identity malformed.");
        var doc=Current();
        var items=Inventory(doc).Where(x=>x.RecordingId==id).ToArray();
        if (items.Length!=1 || !items[0].IsPlayable || items[0].DocumentId!=doc.Id)
            throw new InvalidDataException("D4-A catalog rejected duplicate/foreign/invalid session.");
        _ = RecordingSessionInventory.VerifySelected(items[0],doc);
        var asset=items[0];
        if (string.IsNullOrWhiteSpace(asset.AudioPath) || string.IsNullOrWhiteSpace(asset.MetadataPath))
            throw new InvalidDataException("No verified WAV or JSON paths.");
        return new VerifiedQuarantineAsset(DocumentId,recordingId,
            Path.GetFullPath(asset.AudioPath),Path.GetFullPath(asset.MetadataPath));
    }
}
