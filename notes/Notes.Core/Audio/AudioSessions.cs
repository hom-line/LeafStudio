using TestNotes.D4B.Core;
using TestNotes.D4B.IntegrationBridge;
using TestNotes.D4B.RealGateway;
using TestNotes.D4C.Core;
using TestNotes.D4C.PhysicalQuarantine;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.Audio;

/// <summary>S4.6d2 (D237 A): where the names and sort order, the recycle marks and the quarantine copies live.
/// test_notes keeps them under %LOCALAPPDATA%\test_notes\ (session_manager_v1, session_recycle_v1,
/// recording_quarantine_v1); Leaf keeps its own under the notes data folder, in the same format.</summary>
public sealed record AudioSessionRoots(string Metadata, string Recycle, string Quarantine)
{
    public static AudioSessionRoots Leaf(string dataDirectory) => new(
        Path.Combine(dataDirectory, "audio_sessions"), Path.Combine(dataDirectory, "audio_recycle"),
        Path.Combine(dataDirectory, "audio_quarantine"));

    public static AudioSessionRoots TestNotes() => new(
        Path.Combine(AppDataRoots.Local, "test_notes", "session_manager_v1"),
        Path.Combine(AppDataRoots.Local, "test_notes", "session_recycle_v1"),
        Path.Combine(AppDataRoots.Local, "test_notes", "recording_quarantine_v1"));
}

public enum AudioSessionSource { Leaf, TestNotes, Unverified }

/// <summary>One line of the recording manager. <see cref="KeptPath"/> is set for a take kept by D235 A.</summary>
public sealed record AudioSessionRow(AudioSessionSource Source, string RecordingId, string DisplayName,
    DateTimeOffset CreatedAt, TimeSpan Duration, int ActiveTextAnchors, int RawTextAnchors,
    int ActiveInkAnchors, int RawInkAnchors, bool Recycled, bool HasSnapshot,
    string? KeptPath = null, bool KeptImported = false)
{
    public bool ReadOnly => Source != AudioSessionSource.Leaf;
}

/// <summary>S4.6d2: test_notes' recording-session manager (RecordingSessionsPanel + MainWindow.D4B/AdvancedAudio)
/// without its window. Leaf's recordings go through test_notes' own cores: VerifiedD4ARecordingGateway (every
/// operation re-checks the WAV, the sidecar and the note), D4BIntegrationController (names, sort),
/// SessionRecycleController (recycle marks; the WAV stays), PhysicalQuarantineService (a verified copy of a recycled
/// recording; the original stays) and AdvancedAudioOperations (import, clip). test_notes' recordings (D238 A) are
/// listed with test_notes' own names and recycle marks, read only: nothing under %LOCALAPPDATA%\test_notes is written.
/// Takes kept by D235 A are listed apart (D241 A) and can be imported as a new recording.
/// Every call reads and hashes files: call it off the UI thread; <c>document</c> gives a snapshot of the note (the gateways refuse another note).</summary>
public sealed class AudioSessionManager
{
    private readonly Func<NoteDocument> _document;
    private readonly Guid _documentGuid;
    private readonly string _leafAudio, _legacyAudio, _keptDirectory;
    private readonly AudioSessionRoots _leaf, _legacy;
    private readonly VerifiedD4ARecordingGateway _leafGateway, _legacyGateway;
    private readonly SessionInventoryGateway _leafInventory, _legacyInventory;
    private readonly D4BIntegrationController _controller;
    private readonly SessionRecycleController _recycle;
    private readonly PhysicalQuarantineService _quarantine;
    private readonly KeptAudioImports _keptImports;
    private IReadOnlyList<SessionInfo> _legacySessions = [];
    private DocumentUiMetadata _legacyNames;
    private RecycleLoad _legacyRecycle;

    public string DocumentId { get; }
    public SessionSortMode SortMode => _controller.SortMode;
    public string? SelectedRecordingId => _controller.SelectedRecordingId;
    /// <summary>Leaf's names file is damaged: rename and sort are refused (test_notes' rule).</summary>
    public bool NamesReadOnly => _controller.IsReadOnly;
    public bool RecycleReadOnly => _recycle.IsReadOnly;
    public int RecycledCount => _recycle.Count;
    public int RejectedCount => _leafInventory.RejectedAssetCount + _legacyInventory.RejectedAssetCount;
    public IReadOnlyList<string> Warnings { get; private set; } = [];
    public bool KeptImportWarning => _keptImports.HasWarning;

    public AudioSessionManager(Func<NoteDocument> document, string leafAudioDirectory, AudioSessionRoots leaf,
        string legacyAudioDirectory, AudioSessionRoots legacy, string keptDirectory, Func<bool> mayMutate)
    {
        _document = document ?? throw new ArgumentNullException(nameof(document));
        _leafAudio = Path.GetFullPath(leafAudioDirectory);
        _legacyAudio = Path.GetFullPath(legacyAudioDirectory);
        _keptDirectory = Path.GetFullPath(keptDirectory);
        _leaf = leaf; _legacy = legacy;
        if (SamePath(_leafAudio, _legacyAudio) || SamePath(leaf.Metadata, legacy.Metadata) || SamePath(leaf.Recycle, legacy.Recycle)
            || SamePath(leaf.Quarantine, legacy.Quarantine))
            throw new InvalidDataException("Leaf's recording folders must be separate from test_notes'.");
        _leafGateway = new VerifiedD4ARecordingGateway(_document, _leafAudio);
        _legacyGateway = new VerifiedD4ARecordingGateway(_document, _legacyAudio);
        _documentGuid = Guid.ParseExact(_leafGateway.DocumentId, "N");
        DocumentId = _leafGateway.DocumentId;
        _keptImports = new KeptAudioImports(leaf.Metadata, _leafAudio, _documentGuid);
        _leafInventory = new SessionInventoryGateway(_leafGateway, _document, _leafAudio);
        _legacyInventory = new SessionInventoryGateway(_legacyGateway, _document, _legacyAudio);
        _controller = new D4BIntegrationController(_leafInventory, leaf.Metadata);
        _recycle = new SessionRecycleController(_leafGateway, leaf.Recycle, mayMutate);
        _quarantine = new PhysicalQuarantineService(_leafGateway, leaf.Recycle, leaf.Quarantine, mayMutate);
        _legacyNames = new DocumentUiMetadata { DocumentId = DocumentId };
        _legacyRecycle = new RecycleLoad(new RecycleDocument { DocumentId = DocumentId }, null, false, null);
        LoadLegacy();
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>test_notes' side, only read: its recordings, its names file and its recycle marks.</summary>
    private void LoadLegacy()
    {
        var warnings = new List<string>();
        if (_controller.Warning is { } w1) warnings.Add(w1);
        if (_recycle.Warning is { } w2) warnings.Add(w2);
        _legacySessions = _legacyInventory.ReadCurrentDocumentSessions();
        var names = new SessionMetadataStore(_legacy.Metadata).Load(DocumentId);
        _legacyNames = names.Metadata;
        if (names.Warning is { } w3) warnings.Add("test_notes: " + w3);
        _legacyRecycle = new SessionRecycleStore(_legacy.Recycle).Load(DocumentId);
        if (_legacyRecycle.Warning is { } w4) warnings.Add("test_notes: " + w4);
        Warnings = warnings;
    }

    public void Refresh()
    {
        _controller.Refresh();
        _recycle.Refresh();
        LoadLegacy();
    }

    /// <summary>Leaf's recordings in test_notes' order, then test_notes' (same order, its own names), then kept takes.
    /// A recording in both folders is listed once (Leaf's).</summary>
    public IReadOnlyList<AudioSessionRow> List(string? filter = null)
    {
        var rows = new List<AudioSessionRow>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var v in _controller.List(filter))
        {
            seen.Add(v.Source.RecordingId);
            rows.Add(Row(AudioSessionSource.Leaf, v, _leafInventory, _recycle.IsRecycled(v.Source.RecordingId), _quarantine.HasSnapshot(v.Source.RecordingId)));
        }
        var legacyState = _legacyNames.Clone();
        legacyState.SortMode = SortMode;
        legacyState.SelectedRecordingId = null;
        var legacyCatalog = new SessionCatalog(DocumentId, _legacySessions.Where(s => !seen.Contains(s.RecordingId)), legacyState, _ => true);
        foreach (var v in legacyCatalog.List(filter))
        {
            bool recycled = _legacyRecycle.ReadOnly || _legacyRecycle.Data.Entries.ContainsKey(v.Source.RecordingId);
            rows.Add(Row(AudioSessionSource.TestNotes, v, _legacyInventory, recycled, false));
        }
        foreach (var kept in Kept())
            if (string.IsNullOrEmpty(filter) || kept.DisplayName.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
                rows.Add(kept);
        return rows;
    }

    private static AudioSessionRow Row(AudioSessionSource source, SessionView v, SessionInventoryGateway inventory, bool recycled, bool snapshot)
    {
        var anchors = inventory[v.Source.RecordingId];
        return new(source, v.Source.RecordingId, v.DisplayName, v.Source.CreatedAt, v.Source.Duration,
            anchors.ActiveTextAnchorCount, anchors.RawTextAnchorCount, anchors.ActiveInkAnchorCount, anchors.RawInkAnchorCount,
            recycled, snapshot);
    }

    /// <summary>Preserves the inventory alongside the D4-B session list, which only carries active counts.
    /// The verified gateway still performs each identity, integrity and pre-open check.</summary>
    private sealed class SessionInventoryGateway(VerifiedD4ARecordingGateway verified, Func<NoteDocument> document, string directory)
        : ID4ARecordingGateway
    {
        private Dictionary<string, RecordingSessionInventoryEntry> _entries = new(StringComparer.Ordinal);

        public string DocumentId => verified.DocumentId;
        public int RejectedAssetCount { get; private set; }
        public RecordingSessionInventoryEntry this[string id] => _entries[id];

        public IReadOnlyList<SessionInfo> ReadCurrentDocumentSessions()
        {
            var doc = document();
            if (doc.Id.ToString("N") != DocumentId)
                throw new InvalidDataException("Document switched; reopen Session Manager.");
            var items = RecordingSessionInventory.Scan(doc, directory);
            if (items.Any(s => s.Availability == RecordingSessionAvailability.DuplicateIdentity))
                throw new InvalidDataException("Duplicate recording identity; catalog blocked.");
            var entries = items.Where(s => s.IsPlayable && s.RecordingId != Guid.Empty)
                .ToDictionary(s => s.RecordingId.ToString("N"), StringComparer.Ordinal);
            var sessions = entries.Select(pair =>
            {
                var s = pair.Value;
                return new SessionInfo(DocumentId, pair.Key, "錄音 " + s.StartedUtc.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss"),
                    s.StartedUtc, TimeSpan.FromMilliseconds(s.DurationMilliseconds), s.ActiveTextAnchorCount, s.ActiveInkAnchorCount);
            }).ToArray();
            _entries = entries;
            RejectedAssetCount = items.Count(s => !s.IsPlayable);
            return sessions;
        }

        public bool ValidateSessionIdentityAndIntegrity(SessionInfo session) => verified.ValidateSessionIdentityAndIntegrity(session);
        public bool ValidateBeforeOpen(SessionInfo session) => verified.ValidateBeforeOpen(session);
    }

    /// <summary>D241 A: the takes D235 A kept (yyyyMMdd_HHmmss_&lt;RecordingId&gt;.wav); the file's own header gives the length.</summary>
    private List<AudioSessionRow> Kept()
    {
        _keptImports.ResetWarning();
        var rows = new List<AudioSessionRow>();
        if (!Directory.Exists(_keptDirectory) || SafeFiles.IsReparsePoint(_keptDirectory)) return rows;
        foreach (string file in Directory.EnumerateFiles(_keptDirectory, "*.wav", SearchOption.TopDirectoryOnly).Order(StringComparer.Ordinal))
        {
            var info = new FileInfo(file);
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            TimeSpan length;
            bool imported = false;
            try
            {
                length = TimeSpan.FromMilliseconds(AudioTimelineSidecarStore.ValidateWave(file));
                imported = _keptImports.IsImported(file);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
            { length = TimeSpan.MinValue; }
            string name = Path.GetFileNameWithoutExtension(file);
            rows.Add(new AudioSessionRow(AudioSessionSource.Unverified, name, info.Name, new DateTimeOffset(info.LastWriteTimeUtc),
                length, 0, 0, 0, 0, false, false, file, imported));
        }
        return rows;
    }

    public void Rename(string recordingId, string name) { RequireLeaf(recordingId); _controller.Rename(recordingId, name); }
    public void SetSort(SessionSortMode mode) => _controller.SetSort(mode);
    public void Select(string? recordingId)
    {
        if (recordingId is null || IsLeaf(recordingId)) _controller.Select(recordingId);
    }

    public void Recycle(string recordingId) { RequireLeaf(recordingId); _recycle.Recycle(recordingId); }

    /// <summary>test_notes OnRestore: a quarantine copy, when there is one, is verified first.</summary>
    public void Restore(string recordingId)
    {
        RequireLeaf(recordingId);
        if (_quarantine.HasSnapshot(recordingId)) _quarantine.VerifySnapshot(recordingId);
        _recycle.Restore(recordingId);
    }

    public QuarantineReceipt Capture(string recordingId) { RequireLeaf(recordingId); return _quarantine.Capture(recordingId); }
    public QuarantineRecoveryReport Inspect(string recordingId) { RequireLeaf(recordingId); return _quarantine.InspectInterrupted(recordingId); }
    public QuarantineReceipt Recover(string recordingId) { RequireLeaf(recordingId); return _quarantine.RecoverInterrupted(recordingId); }

    /// <summary>The recording may be opened in the timeline: not recycled, and test_notes' pre-open check passes.</summary>
    public void RequireSafeOpen(AudioSessionRow row)
    {
        if (row.Source == AudioSessionSource.Unverified || row.Recycled)
            throw new InvalidOperationException("Recycled or unverified recordings cannot be opened.");
        if (row.Source == AudioSessionSource.Leaf) _controller.RequireSafeOpen(row.RecordingId);
        else _ = _legacyGateway.ResolveVerified(row.RecordingId);
    }

    /// <summary>進階錄音: a compatible WAV (16 kHz, mono, 16-bit) becomes a new recording in Leaf's folder (no anchors).</summary>
    public string ImportWave(string externalWav) =>
        AdvancedAudioOperations.ImportCompatibleWave(externalWav, _documentGuid, _leafAudio);

    /// <summary>D241 A: a kept take becomes a new recording through the same check as an imported WAV; the kept file stays.</summary>
    public string? ImportKept(AudioSessionRow row)
    {
        if (row.Source != AudioSessionSource.Unverified || row.KeptPath is null) throw new InvalidOperationException("Not a kept recording.");
        string full = Path.GetFullPath(row.KeptPath);
        if (!SamePath(Path.GetDirectoryName(full)!, _keptDirectory) || SamePath(_keptDirectory, _leafAudio) ||
            SafeFiles.IsReparsePoint(_keptDirectory) || SafeFiles.IsReparsePoint(full))
            throw new InvalidDataException("Kept recording outside its folder.");
        return _keptImports.Import(full);
    }

    /// <summary>進階錄音: a part of a verified, not recycled recording saved as a new WAV and a .clip.json receipt
    /// (test_notes MainWindow.AdvancedAudio: the original is never changed).</summary>
    public AudioClipReceipt ExportClip(AudioSessionRow row, long beginMs, long endMs, string destinationWav)
    {
        if (row.Source == AudioSessionSource.Unverified) throw new InvalidOperationException("Not a verified recording.");
        bool recycled = row.Source == AudioSessionSource.Leaf
            ? SessionRecycleStore.IsBlocked(_leaf.Recycle, DocumentId, row.RecordingId)
            : SessionRecycleStore.IsBlocked(_legacy.Recycle, DocumentId, row.RecordingId);
        if (recycled) throw new InvalidDataException("已回收錄音不可匯出。");
        // Copilot review: never into the recording folders (test_notes' are only read; Leaf's would list it as a recording)
        string target = Path.GetFullPath(destinationWav);
        foreach (string folder in RecordingFolders())
            if (Under(target, folder)) throw new InvalidDataException("Clip output must be outside the recording folders (Leaf's and test_notes').");
        var asset = (row.Source == AudioSessionSource.Leaf ? _leafGateway : _legacyGateway).ResolveVerified(row.RecordingId);
        return AdvancedAudioOperations.ExportVerifiedClip(asset.SidecarPath, _documentGuid, beginMs, endMs, destinationWav);
    }

    private IEnumerable<string> RecordingFolders() =>
    [
        Path.GetDirectoryName(_leafAudio)!, Path.GetDirectoryName(_legacyAudio)!, Path.GetDirectoryName(_keptDirectory)!,
        _leaf.Metadata, _leaf.Recycle, _leaf.Quarantine, _legacy.Metadata, _legacy.Recycle, _legacy.Quarantine,
    ];

    private static bool Under(string path, string folder)
    {
        string f = Path.GetFullPath(folder).TrimEnd('\\', '/');
        return path.StartsWith(f + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private bool IsLeaf(string recordingId) =>
        _controller.List().Any(v => StringComparer.Ordinal.Equals(v.Source.RecordingId, recordingId));

    private void RequireLeaf(string recordingId)
    {
        if (!IsLeaf(recordingId)) throw new InvalidOperationException("test_notes' recordings are read only in Leaf.");
    }

    /// <summary>S4.6d2: the timeline's list — recycled recordings left out (test_notes' dock does not list them; a damaged
    /// recycle file leaves out every recording of that side, test_notes IsBlocked), each recording with its stored name
    /// (Leaf's for Leaf's, test_notes' for test_notes', D238 A). Only reads.</summary>
    public static (IReadOnlyList<AudioLibraryEntry> Shown, IReadOnlyList<AudioLibraryEntry> Recycled) Classify(
        IReadOnlyList<AudioLibraryEntry> all, Guid documentId, AudioSessionRoots leaf, AudioSessionRoots legacy)
    {
        string doc = documentId.ToString("N");
        var sides = new[] { leaf, legacy }
            .Select(r => (Recycle: new SessionRecycleStore(r.Recycle).Load(doc), Names: new SessionMetadataStore(r.Metadata).Load(doc).Metadata))
            .ToArray();
        var shown = new List<AudioLibraryEntry>();
        var recycled = new List<AudioLibraryEntry>();
        foreach (var e in all)
        {
            if (!e.Entry.IsValid) { shown.Add(e); continue; }
            var (bin, names) = sides[e.FromTestNotes ? 1 : 0];
            string id = e.Entry.RecordingId.ToString("N");
            var named = names.Renames.TryGetValue(id, out var name) ? e with { Name = name } : e;
            if (bin.ReadOnly || bin.Data.Entries.ContainsKey(id)) recycled.Add(named);
            else shown.Add(named);
        }
        return (shown, recycled);
    }

    /// <summary>The timeline's view of the recycle marks and names, without building a manager (D238: test_notes' own
    /// marks for its recordings). A damaged recycle file hides every recording of that side (test_notes IsBlocked).</summary>
    public static bool IsRecycled(AudioSessionRoots roots, Guid documentId, Guid recordingId) =>
        SessionRecycleStore.IsBlocked(roots.Recycle, documentId.ToString("N"), recordingId.ToString("N"));

    public static string? StoredName(AudioSessionRoots roots, Guid documentId, Guid recordingId) =>
        new SessionMetadataStore(roots.Metadata).Load(documentId.ToString("N")).Metadata.Renames
            .TryGetValue(recordingId.ToString("N"), out var name) ? name : null;
}
