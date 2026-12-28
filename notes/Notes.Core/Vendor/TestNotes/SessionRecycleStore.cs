using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TestNotes.D4B.Core;
using TestNotes.D4B.IntegrationBridge;

namespace TestNotes.D4C.Core;

/// <summary>
/// D4-C1: reversible logical recycle. WAV, original JSON and .tnote are deliberately never moved.
/// This is NOT physical quarantine, permanent deletion or secure erasure.
/// </summary>
public sealed class RecycleEntry
{
    public string RecordingId { get; set; } = "";
    public long OriginalUtcTicks { get; set; }
    public long DurationTicks { get; set; }
    public DateTimeOffset RecycledUtc { get; set; }
}

public sealed class RecycleDocument
{
    public int SchemaVersion { get; set; } = 1;
    public string DocumentId { get; set; } = "";
    public Dictionary<string, RecycleEntry> Entries { get; set; } = new(StringComparer.Ordinal);
    public RecycleDocument Clone() => new()
    {
        SchemaVersion = SchemaVersion, DocumentId = DocumentId,
        Entries = Entries.ToDictionary(k => k.Key,
            v => new RecycleEntry { RecordingId = v.Value.RecordingId,
                OriginalUtcTicks = v.Value.OriginalUtcTicks,
                DurationTicks = v.Value.DurationTicks,
                RecycledUtc = v.Value.RecycledUtc }, StringComparer.Ordinal)
    };
}

public sealed record RecycleLoad(RecycleDocument Data, string? Revision, bool ReadOnly, string? Warning);

public sealed class SessionRecycleStore
{
    private readonly string _root;
    private static readonly JsonSerializerOptions JsonSettings = new() { WriteIndented = true };

    public SessionRecycleStore(string root)
    {
        if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("Recycle metadata root required.");
        _root = Path.GetFullPath(root);
    }
    public string PathFor(string documentId)
    {
        RequireDocumentId(documentId);
        return Path.Combine(_root, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(documentId))) + ".json");
    }
    private static void RequireDocumentId(string id)
    {
        if (!Guid.TryParseExact(id, "N", out var parsed) || parsed == Guid.Empty ||
            !string.Equals(parsed.ToString("N"), id, StringComparison.Ordinal))
            throw new InvalidDataException("Canonical DocumentId required.");
    }
    private static void Validate(RecycleDocument data, string documentId)
    {
        RequireDocumentId(documentId);
        if (data.SchemaVersion != 1 || data.DocumentId != documentId || data.Entries is null || data.Entries.Count > 100000)
            throw new InvalidDataException("Recycle metadata schema/identity invalid.");
        foreach (var (key, entry) in data.Entries)
        {
            if (entry is null || !Guid.TryParseExact(key, "N", out var rid) || rid == Guid.Empty ||
                rid.ToString("N") != key || entry.RecordingId != key || entry.OriginalUtcTicks <= 0 ||
                entry.DurationTicks < 0 || entry.RecycledUtc == default)
                throw new InvalidDataException("Recycle entry identity invalid.");
        }
    }
    public RecycleLoad Load(string documentId)
    {
        var path = PathFor(documentId);
        if (!File.Exists(path)) return new(new RecycleDocument { DocumentId = documentId }, null, false, null);
        try
        {
            string contents = File.ReadAllText(path, Encoding.UTF8);
            string revision = Fingerprint(contents);
            try
            {
                var data = JsonSerializer.Deserialize<RecycleDocument>(contents, JsonSettings)
                    ?? throw new InvalidDataException("Null recycle data.");
                Validate(data, documentId);
                return new(data, revision, false, null);
            }
            catch (Exception e) when (e is JsonException or InvalidDataException or ArgumentException or NotSupportedException)
            {
                return new(new RecycleDocument { DocumentId = documentId }, revision, true,
                    "Recycle metadata is incompatible or damaged; no recording operation is permitted.");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(new RecycleDocument { DocumentId = documentId }, null, true,
                "Recycle metadata is inaccessible; no recording operation is permitted.");
        }
    }
    public string Save(RecycleDocument data, string? expectedRevision)
    {
        if (data is null) throw new ArgumentNullException(nameof(data));
        Validate(data, data.DocumentId);
        Directory.CreateDirectory(_root);
        var target = PathFor(data.DocumentId);
        using var locked = new FileStream(target + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var current = File.Exists(target) ? File.ReadAllText(target, Encoding.UTF8) : null;
        if (!StringComparer.Ordinal.Equals(current is null ? null : Fingerprint(current), expectedRevision))
            throw new IOException("Recycle state changed in another process; reload first.");
        // Existing damaged data must never be replaced, even after concurrent updates.
        if (current is not null && Load(data.DocumentId).ReadOnly)
            throw new IOException("Damaged recycle metadata is read-only.");
        string json = JsonSerializer.Serialize(data, JsonSettings);
        string tmp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] bytes = new UTF8Encoding(false).GetBytes(json);
                fs.Write(bytes);
                fs.Flush(true);
            }
            if (current is null) File.Move(tmp, target);
            else File.Replace(tmp, target, target + ".bak", ignoreMetadataErrors: true);
            return Fingerprint(json);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
    public static bool IsBlocked(string root, string documentId, string recordingId)
    {
        var state = new SessionRecycleStore(root).Load(documentId);
        // Fail closed for damaged/inaccessible state: playback must not bypass a possible recycle marker.
        return state.ReadOnly || state.Data.Entries.ContainsKey(recordingId);
    }
    private static string Fingerprint(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

/// <summary>
/// All UI state changes verify the original D4-A security gateway at operation time.
/// Recycled audio stays in its original place until a later, separately validated phase.
/// </summary>
public sealed class SessionRecycleController
{
    private readonly ID4ARecordingGateway _gateway;
    private readonly SessionRecycleStore _store;
    private readonly Func<bool> _mayMutate;
    private RecycleDocument _data;
    private string? _revision;
    public string DocumentId { get; }
    public bool IsReadOnly { get; private set; }
    public string? Warning { get; private set; }

    public SessionRecycleController(ID4ARecordingGateway gateway, string root, Func<bool> mayMutate)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _mayMutate = mayMutate ?? throw new ArgumentNullException(nameof(mayMutate));
        DocumentId = gateway.DocumentId;
        if (!Guid.TryParseExact(DocumentId, "N", out var id) || id == Guid.Empty)
            throw new InvalidDataException("Real D4-A document identity required.");
        _store = new SessionRecycleStore(root);
        var loaded = _store.Load(DocumentId);
        _data = loaded.Data; _revision = loaded.Revision;
        IsReadOnly = loaded.ReadOnly; Warning = loaded.Warning;
    }
    public bool IsRecycled(string id) => IsReadOnly || _data.Entries.ContainsKey(id);
    public int Count => _data.Entries.Count;
    public void Refresh()
    {
        var loaded = _store.Load(DocumentId);
        _data = loaded.Data; _revision = loaded.Revision;
        IsReadOnly = loaded.ReadOnly; Warning = loaded.Warning;
    }
    private SessionInfo RequireVerified(string recordingId)
    {
        if (_gateway.DocumentId != DocumentId ||
            !Guid.TryParseExact(recordingId, "N", out var rid) || rid == Guid.Empty)
            throw new InvalidDataException("Document or recording identity changed.");
        var sessions = _gateway.ReadCurrentDocumentSessions();
        if (sessions.Any(s => s.DocumentId != DocumentId) ||
            sessions.GroupBy(s => s.RecordingId, StringComparer.Ordinal).Any(g => g.Count() > 1))
            throw new InvalidDataException("Cross-document or duplicate catalog refused.");
        var session = sessions.SingleOrDefault(s => s.RecordingId == recordingId);
        if (session is null || !_gateway.ValidateSessionIdentityAndIntegrity(session) ||
            !_gateway.ValidateBeforeOpen(session))
            throw new InvalidDataException("D4-A recording and WAV/JSON integrity check refused.");
        return session;
    }
    public void Recycle(string recordingId)
    {
        if (IsReadOnly) throw new InvalidOperationException("Damaged recycle metadata is read-only.");
        if (!_mayMutate()) throw new InvalidOperationException("Stop recording/playback before recycling.");
        if (_data.Entries.ContainsKey(recordingId)) throw new InvalidOperationException("Already in recycle list.");
        var item = RequireVerified(recordingId);
        var candidate = _data.Clone();
        candidate.Entries.Add(recordingId, new RecycleEntry
        {
            RecordingId = recordingId, OriginalUtcTicks = item.CreatedAt.ToUniversalTime().Ticks,
            DurationTicks = item.Duration.Ticks, RecycledUtc = DateTimeOffset.UtcNow
        });
        var updated = _store.Save(candidate, _revision);
        _data = candidate; _revision = updated;
    }
    public void Restore(string recordingId)
    {
        if (IsReadOnly) throw new InvalidOperationException("Damaged recycle metadata is read-only.");
        if (!_mayMutate()) throw new InvalidOperationException("Stop recording/playback before restoring.");
        if (!_data.Entries.TryGetValue(recordingId, out var entry))
            throw new InvalidDataException("Recording is not in the recycle list.");
        var verified = RequireVerified(recordingId);
        if (verified.CreatedAt.ToUniversalTime().Ticks != entry.OriginalUtcTicks ||
            verified.Duration.Ticks != entry.DurationTicks)
            throw new InvalidDataException("Recording identity metadata changed; restore rejected.");
        var candidate = _data.Clone();
        candidate.Entries.Remove(recordingId);
        var updated = _store.Save(candidate, _revision);
        _data = candidate; _revision = updated;
    }
}
