using System.IO;
using TestNotes.D4B.Core;

namespace TestNotes.D4B.IntegrationBridge;

/// <summary>
/// Fail-closed UI orchestration. Does not edit WAV, sidecars or .tnote.
/// A real D4-A gateway is REQUIRED for any product integration.
/// </summary>
public sealed class D4BIntegrationController
{
    private readonly ID4ARecordingGateway _gateway;
    private readonly SessionMetadataStore _store;
    private readonly string _documentId;
    private SessionCatalog _catalog;
    private IReadOnlyList<SessionInfo> _sessions;
    private string? _revision;
    private bool _readOnly;

    public string? Warning { get; private set; }
    public string DocumentId => _documentId;
    public bool IsReadOnly => _readOnly;
    public int RejectedAssetCount => (_gateway as ID4ARecordingDiagnostics)?.RejectedAssetCount ?? 0;
    public string? SelectedRecordingId => _catalog.SelectedRecordingId;
    public SessionSortMode SortMode => _catalog.SortMode;

    public D4BIntegrationController(ID4ARecordingGateway gateway, string isolatedMetadataRoot)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _documentId = gateway.DocumentId;
        if (string.IsNullOrWhiteSpace(_documentId))
            throw new InvalidDataException("Real D4-A DocumentId is required.");
        if (string.IsNullOrWhiteSpace(isolatedMetadataRoot))
            throw new ArgumentException("Independent metadata directory required.", nameof(isolatedMetadataRoot));

        _store = new SessionMetadataStore(isolatedMetadataRoot);
        var loaded = _store.Load(_documentId);
        _revision = loaded.Revision;
        _readOnly = loaded.IsReadOnly;
        Warning = loaded.Warning;
        _sessions = ReadSessions();
        _catalog = BuildCatalog(loaded.Metadata, _sessions);
    }

    public IReadOnlyList<SessionView> List(string? filter = null) => _catalog.List(filter);
    public bool HasVisibleSelection(string? filter = null) => _catalog.HasVisibleSelection(filter);

    public void Refresh()
    {
        // Retains the previous snapshot until a fully validated new catalog exists.
        var sessions = ReadSessions();
        var replacement = BuildCatalog(_catalog.Snapshot(), sessions);
        _sessions = sessions;
        _catalog = replacement;
    }

    public void Rename(string recordingId, string displayName) =>
        Change(candidate => candidate.Rename(recordingId, displayName));

    public void SetSort(SessionSortMode sort) =>
        Change(candidate => candidate.ChangeSort(sort));

    public void Select(string? recordingId) =>
        Change(candidate => candidate.Select(recordingId));

    /// <summary>
    /// Check only. Actual playback/opening remains exclusively in the D4-A
    /// application; call this immediately before invoking that code path.
    /// </summary>
    public SessionInfo RequireSafeOpen(string recordingId)
    {
        if (string.IsNullOrWhiteSpace(recordingId))
            throw new InvalidDataException("RecordingId is required.");
        var session = _sessions.SingleOrDefault(s =>
            StringComparer.Ordinal.Equals(s.RecordingId, recordingId));
        if (session is null || !StringComparer.Ordinal.Equals(session.DocumentId, _documentId))
            throw new InvalidDataException("Cross-document or missing recording refused.");
        if (!_gateway.ValidateSessionIdentityAndIntegrity(session) ||
            !_gateway.ValidateBeforeOpen(session))
            throw new InvalidDataException("D4-A pre-open integrity check rejected the session.");
        return session;
    }

    private SessionCatalog BuildCatalog(DocumentUiMetadata state, IReadOnlyList<SessionInfo> sessions) =>
        new(_documentId, sessions, state, s =>
            StringComparer.Ordinal.Equals(s.DocumentId, _documentId) &&
            _gateway.ValidateSessionIdentityAndIntegrity(s));

    private IReadOnlyList<SessionInfo> ReadSessions()
    {
        var items = _gateway.ReadCurrentDocumentSessions() ??
            throw new InvalidDataException("D4-A catalog cannot be null.");
        var snapshot = items.ToArray();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var session in snapshot)
        {
            if (session is null ||
                !StringComparer.Ordinal.Equals(session.DocumentId, _documentId) ||
                string.IsNullOrWhiteSpace(session.RecordingId) ||
                !ids.Add(session.RecordingId))
                throw new InvalidDataException("Invalid, duplicate or cross-document D4-A session.");
        }
        return snapshot;
    }

    private void Change(Action<SessionCatalog> mutate)
    {
        if (_readOnly)
            throw new InvalidOperationException("UI metadata is read-only; do not overwrite damaged data.");
        // Make an independent candidate: if validation or persistence fails,
        // the in-memory selection/name/sort and revision remain unchanged.
        var candidate = BuildCatalog(_catalog.Snapshot(), _sessions);
        mutate(candidate);
        var revision = _store.Save(candidate.Snapshot(), _revision);
        _catalog = candidate;
        _revision = revision;
    }
}
