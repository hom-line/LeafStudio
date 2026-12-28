using System.Globalization;

namespace TestNotes.D4B.Core;

public sealed record SessionInfo(
    string DocumentId,
    string RecordingId,
    string DefaultName,
    DateTimeOffset CreatedAt,
    TimeSpan Duration,
    int TextAnchorCount,
    int InkAnchorCount);

public enum SessionSortMode
{
    Newest,
    Oldest,
    DurationDescending,
    DisplayName
}

// Read-only presentation properties. Neither the persisted UTC instant nor WAV timing is changed.
public sealed record SessionView(SessionInfo Source, string DisplayName)
{
    public string CreatedAtLocalDisplay => SessionPresentation.FormatLocalCreatedAt(Source.CreatedAt);
    public string DurationDisplay => SessionPresentation.FormatDuration(Source.Duration);
}

public sealed class DocumentUiMetadata
{
    public int SchemaVersion { get; set; } = 1;
    public string DocumentId { get; set; } = "";
    public SessionSortMode SortMode { get; set; } = SessionSortMode.Newest;
    public string? SelectedRecordingId { get; set; }
    public Dictionary<string, string> Renames { get; set; } = new(StringComparer.Ordinal);

    public DocumentUiMetadata Clone() => new()
    {
        SchemaVersion = SchemaVersion,
        DocumentId = DocumentId,
        SortMode = SortMode,
        SelectedRecordingId = SelectedRecordingId,
        Renames = new Dictionary<string, string>(Renames, StringComparer.Ordinal)
    };
}

public sealed record MetadataLoadResult(DocumentUiMetadata Metadata, string? Revision,
    bool IsReadOnly, string? Warning);

public sealed class SessionCatalog
{
    private readonly string _documentId;
    private readonly Func<SessionInfo, bool> _validatedD4AGate;
    private readonly Dictionary<string, SessionInfo> _sessions = new(StringComparer.Ordinal);
    private readonly DocumentUiMetadata _metadata;

    // Production callers MUST pass the already existing D4-A WAV/JSON identity and integrity gate.
    // A positive result from this library does not replace the D4-A pre-open file checks.
    public SessionCatalog(string documentId, IEnumerable<SessionInfo> sessions,
        DocumentUiMetadata metadata, Func<SessionInfo, bool> validatedD4AGate)
    {
        if (string.IsNullOrWhiteSpace(documentId)) throw new ArgumentException("Document ID required.", nameof(documentId));
        _documentId = documentId;
        _validatedD4AGate = validatedD4AGate ?? throw new ArgumentNullException(nameof(validatedD4AGate));
        _metadata = metadata?.Clone() ?? throw new ArgumentNullException(nameof(metadata));
        if (_metadata.DocumentId != documentId) throw new InvalidDataException("Cross-document metadata rejected.");
        Refresh(sessions);
    }

    public DocumentUiMetadata Snapshot() => _metadata.Clone();

    public void Refresh(IEnumerable<SessionInfo> sessions)
    {
        if (sessions is null) throw new ArgumentNullException(nameof(sessions));
        var next = new Dictionary<string, SessionInfo>(StringComparer.Ordinal);
        foreach (var s in sessions)
        {
            if (string.IsNullOrWhiteSpace(s.RecordingId) || s.DocumentId != _documentId)
                throw new InvalidDataException("Invalid or cross-document RecordingId.");
            if (!next.TryAdd(s.RecordingId, s)) throw new InvalidDataException("Duplicate RecordingId rejected.");
        }
        _sessions.Clear();
        foreach (var (id, info) in next) _sessions[id] = info;
        if (_metadata.SelectedRecordingId is { } selected && !_sessions.ContainsKey(selected))
            _metadata.SelectedRecordingId = null;
        foreach (var id in _metadata.Renames.Keys.ToArray())
            if (!_sessions.ContainsKey(id)) _metadata.Renames.Remove(id);
    }

    public void Rename(string recordingId, string displayName)
    {
        var session = RequireValidSession(recordingId);
        var clean = ValidateDisplayName(displayName);
        if (StringComparer.Ordinal.Equals(clean, session.DefaultName))
            _metadata.Renames.Remove(recordingId);
        else
            _metadata.Renames[recordingId] = clean;
    }

    public void ChangeSort(SessionSortMode mode)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        _metadata.SortMode = mode;
    }

    public void Select(string? recordingId)
    {
        if (recordingId is null) { _metadata.SelectedRecordingId = null; return; }
        RequireValidSession(recordingId);
        _metadata.SelectedRecordingId = recordingId;
    }

    public string? SelectedRecordingId => _metadata.SelectedRecordingId;
    public SessionSortMode SortMode => _metadata.SortMode;

    public IReadOnlyList<SessionView> List(string? filter = null)
    {
        var values = _sessions.Values.Select(s => new SessionView(s,
            _metadata.Renames.TryGetValue(s.RecordingId, out var name) ? name : s.DefaultName));
        if (!string.IsNullOrWhiteSpace(filter))
            values = values.Where(s => s.DisplayName.Contains(filter, StringComparison.CurrentCultureIgnoreCase));
        var tie = StringComparer.Ordinal;
        return _metadata.SortMode switch
        {
            SessionSortMode.Newest => values.OrderByDescending(s => s.Source.CreatedAt)
                .ThenBy(s => s.Source.RecordingId, tie).ToArray(),
            SessionSortMode.Oldest => values.OrderBy(s => s.Source.CreatedAt)
                .ThenBy(s => s.Source.RecordingId, tie).ToArray(),
            SessionSortMode.DurationDescending => values.OrderByDescending(s => s.Source.Duration)
                .ThenBy(s => s.Source.RecordingId, tie).ToArray(),
            SessionSortMode.DisplayName => values.OrderBy(s => s.DisplayName,
                Comparer<string>.Create((a,b) => CultureInfo.GetCultureInfo("zh-TW").CompareInfo.Compare(a,b,CompareOptions.IgnoreCase)))
                .ThenBy(s => s.Source.RecordingId, tie).ToArray(),
            _ => throw new InvalidDataException("Invalid sort mode.")
        };
    }

    public bool HasVisibleSelection(string? filter = null) =>
        _metadata.SelectedRecordingId is { } id &&
        List(filter).Any(v => StringComparer.Ordinal.Equals(v.Source.RecordingId, id));

    public static string ValidateDisplayName(string? raw)
    {
        if (raw is null) throw new ArgumentException("Name required.");
        var trimmed = raw.Trim();
        var textElements = new StringInfo(trimmed).LengthInTextElements;
        if (textElements is < 1 or > 80 || trimmed.Any(char.IsControl))
            throw new ArgumentException("Name must contain 1–80 visible characters and no control characters.");
        return trimmed;
    }

    private SessionInfo RequireValidSession(string recordingId)
    {
        if (!_sessions.TryGetValue(recordingId, out var item))
            throw new InvalidDataException("RecordingId not present in current document.");
        if (!_validatedD4AGate(item))
            throw new InvalidDataException("D4-A integrity gate denied this recording.");
        return item;
    }
}
