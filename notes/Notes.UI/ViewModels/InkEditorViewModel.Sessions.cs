using System.Collections.ObjectModel;
using System.Globalization;
using DuplexScanPDF.Notes.Audio;
using TestNotes.D4B.Core;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>S4.6d2 (D239 A): 錄音管理, opened from the bottom timeline — test_notes' 錄音 Session 管理
/// (RecordingSessionsPanel: names, sort, recycle, restore, quarantine copy, interrupted transactions) and 進階錄音
/// (MainWindow.AdvancedAudio: import a compatible WAV, save a part as a new WAV) in one panel. The work is test_notes'
/// own cores through <see cref="AudioSessionManager"/>, always off the UI thread; the messages are test_notes' words.
/// test_notes' recordings are listed read only (D238 A); takes D235 A kept are listed apart and can be imported (D241 A).</summary>
public sealed partial class InkEditorViewModel
{
    private AudioSessionManager? _manager;
    private NoteDocument? _managerDocument;
    private IReadOnlyList<AudioSessionRow> _managerRows = [];
    private bool _sessionsOpen, _sessionsBusy, _showRecycled, _askingSessions;
    private volatile bool _sessionsMayMutate;
    private int _sessionRow = -1, _sessionSort;
    private string _sessionName = "", _sessionFilter = "", _clipBegin = "0", _clipEnd = "1000";
    private Func<string>? _sessionsStatus;
    private string? _sessionsQuestionKey;
    private Func<Task>? _sessionsPending;

    /// <summary>The view's open dialog for a .wav (the chosen local path or null).</summary>
    public Func<Task<string?>>? PickWave { get; set; }

    private void InitSessions()
    {
        bool Idle() => _manager is not null && !_sessionsBusy && !_askingSessions;
        SessionsCommand = new RelayCommand(() => _ = OpenSessionsAsync(), () => _session is not null && !_sessionsBusy);
        SessionsCloseCommand = new RelayCommand(CloseSessions, () => !_sessionsBusy);
        SessionsRefreshCommand = new RelayCommand(() => _ = SessionsRunAsync(m => { m.Refresh(); return null; }), Idle);
        SessionsSaveNameCommand = new RelayCommand(() => _ = SaveSessionNameAsync(), () => Idle() && CanRename);
        SessionsCancelNameCommand = new RelayCommand(() => SessionName = SelectedSession?.DisplayName ?? "", Idle);
        SessionsPlayCommand = new RelayCommand(() => _ = OpenSessionRecordingAsync(), () => Idle() && !_showRecycled && SelectedSession is { Source: not AudioSessionSource.Unverified, Recycled: false });
        SessionsRecycleCommand = new RelayCommand(AskRecycle, () => Idle() && !_showRecycled && LeafSelected && !_manager!.RecycleReadOnly);
        SessionsRestoreCommand = new RelayCommand(() => _ = RestoreSessionAsync(), () => Idle() && _showRecycled && LeafSelected && !_manager!.RecycleReadOnly);
        SessionsSnapshotCommand = new RelayCommand(AskSnapshot, () => Idle() && _showRecycled && LeafSelected && !_manager!.RecycleReadOnly);
        SessionsInspectCommand = new RelayCommand(() => _ = InspectSessionAsync(), () => Idle() && _showRecycled && LeafSelected);
        SessionsRecoverCommand = new RelayCommand(() => _ = RecoverSessionAsync(), () => Idle() && _showRecycled && LeafSelected && !_manager!.RecycleReadOnly);
        SessionsViewCommand = new RelayCommand(() => _ = ToggleRecycledAsync(), Idle);
        SessionsImportCommand = new RelayCommand(() => _ = ImportWaveAsync(), () => Idle() && !_showRecycled);
        SessionsImportKeptCommand = new RelayCommand(() => _ = ImportKeptAsync(), () => Idle() && !_showRecycled && SelectedSession is { Source: AudioSessionSource.Unverified });
        SessionsClipCommand = new RelayCommand(() => _ = ExportClipAsync(), () => Idle() && !_showRecycled && SelectedSession is { Source: not AudioSessionSource.Unverified, Recycled: false });
        SessionsYesCommand = new RelayCommand(() => _ = AnswerSessionsAsync(true));
        SessionsNoCommand = new RelayCommand(() => _ = AnswerSessionsAsync(false));
    }

    public RelayCommand SessionsCommand { get; private set; } = null!;
    public RelayCommand SessionsCloseCommand { get; private set; } = null!;
    public RelayCommand SessionsRefreshCommand { get; private set; } = null!;
    public RelayCommand SessionsSaveNameCommand { get; private set; } = null!;
    public RelayCommand SessionsCancelNameCommand { get; private set; } = null!;
    public RelayCommand SessionsPlayCommand { get; private set; } = null!;
    public RelayCommand SessionsRecycleCommand { get; private set; } = null!;
    public RelayCommand SessionsRestoreCommand { get; private set; } = null!;
    public RelayCommand SessionsSnapshotCommand { get; private set; } = null!;
    public RelayCommand SessionsInspectCommand { get; private set; } = null!;
    public RelayCommand SessionsRecoverCommand { get; private set; } = null!;
    public RelayCommand SessionsViewCommand { get; private set; } = null!;
    public RelayCommand SessionsImportCommand { get; private set; } = null!;
    public RelayCommand SessionsImportKeptCommand { get; private set; } = null!;
    public RelayCommand SessionsClipCommand { get; private set; } = null!;
    public RelayCommand SessionsYesCommand { get; private set; } = null!;
    public RelayCommand SessionsNoCommand { get; private set; } = null!;

    private void SessionsCommands()
    {
        foreach (var c in new[]
                 {
                     SessionsCommand, SessionsCloseCommand, SessionsRefreshCommand, SessionsSaveNameCommand, SessionsCancelNameCommand, SessionsPlayCommand,
                     SessionsRecycleCommand, SessionsRestoreCommand, SessionsSnapshotCommand, SessionsInspectCommand, SessionsRecoverCommand,
                     SessionsViewCommand, SessionsImportCommand, SessionsImportKeptCommand, SessionsClipCommand,
                 }) c?.NotifyCanExecuteChanged();
        Raise(nameof(SortEnabled));
        Raise(nameof(RenameEnabled));
    }

    public bool SessionsOpen { get => _sessionsOpen; private set => Set(ref _sessionsOpen, value); }

    public bool SessionsBusy
    {
        get => _sessionsBusy;
        private set { if (Set(ref _sessionsBusy, value)) SessionsCommands(); }
    }

    /// <summary>查看回收區 / 返回有效錄音 (test_notes' ViewToggleButton).</summary>
    public bool ShowRecycled { get => _showRecycled; private set { if (Set(ref _showRecycled, value)) { Raise(nameof(ShowValid)); Raise(nameof(ViewText)); } } }
    public bool ShowValid => !_showRecycled;
    public string ViewText => Tx(_showRecycled ? "ink.sess.back" : "ink.sess.view_bin");

    public ObservableCollection<string> SessionRows { get; } = [];

    public int SessionRow
    {
        get => _sessionRow;
        set
        {
            if (_relabeling || !Set(ref _sessionRow, value)) return;
            SessionName = SelectedSession?.DisplayName ?? "";
            SessionsCommands();
            if (_manager is not null && !_showRecycled && !_sessionsBusy && SelectedSession is { Source: AudioSessionSource.Leaf } row)
                _ = PersistSelectionAsync(row.RecordingId);
            else if (SelectedSession is { } other) SetSessionsStatus(new UiText(_showRecycled ? "ink.sess.selected_bin" : "ink.sess.selected", other.RecordingId));
        }
    }

    /// <summary>The rows behind <see cref="SessionRows"/> (same order).</summary>
    public IReadOnlyList<AudioSessionRow> SessionItems => _managerRows;
    public AudioSessionRow? SelectedSession => _sessionRow >= 0 && _sessionRow < _managerRows.Count ? _managerRows[_sessionRow] : null;
    private bool LeafSelected => SelectedSession is { Source: AudioSessionSource.Leaf };
    private bool CanRename => !_showRecycled && LeafSelected && !_manager!.NamesReadOnly;
    public bool RenameEnabled => _manager is not null && CanRename && !_sessionsBusy;
    public bool SortEnabled => _manager is { NamesReadOnly: false } && !_sessionsBusy;

    public string SessionName { get => _sessionName; set => Set(ref _sessionName, value); }

    public string SessionFilter
    {
        get => _sessionFilter;
        set { if (Set(ref _sessionFilter, value ?? "") && _manager is not null) _ = SessionsRunAsync(_ => null); }
    }

    /// <summary>最新建立、最舊建立、錄音長度、名稱 (test_notes' SessionSortMode order).</summary>
    public IReadOnlyList<string> SortNames => [Tx("ink.sess.sort.newest"), Tx("ink.sess.sort.oldest"), Tx("ink.sess.sort.duration"), Tx("ink.sess.sort.name")];

    public int SessionSort
    {
        get => _sessionSort;
        set
        {
            if (_relabeling || value < 0 || !Set(ref _sessionSort, value) || _manager is null || (int)_manager.SortMode == value) return;
            var mode = (SessionSortMode)value;
            _ = SessionsRunAsync(m => { m.SetSort(mode); return null; });
        }
    }

    public string SessionsStatus => _sessionsStatus?.Invoke() ?? "";

    private void SetSessionsStatus(Func<string> format)
    {
        _sessionsStatus = format;
        Raise(nameof(SessionsStatus));
    }

    private void SetSessionsStatus(UiText text) => SetSessionsStatus(() => Translate(text));
    public string ClipBegin { get => _clipBegin; set => Set(ref _clipBegin, value ?? ""); }
    public string ClipEnd { get => _clipEnd; set => Set(ref _clipEnd, value ?? ""); }

    public bool AskingSessions
    {
        get => _askingSessions;
        private set { if (Set(ref _askingSessions, value)) SessionsCommands(); }
    }

    public string SessionsQuestion => _sessionsQuestionKey is { } key ? Tx(key) : "";

    // ================================================================== open, list
    /// <summary>錄音管理: the manager is built off the UI thread (it reads and hashes this note's recordings).</summary>
    public async Task OpenSessionsAsync()
    {
        if (_session is null || _sessionsBusy) return;
        CommitTyping();
        EndTextEdit();
        var doc = _session.CurrentDocument();
        _managerDocument = doc;
        string leafAudio = _env.LeafAudioDirectory(doc.Id), legacyAudio = _env.AudioDirectory(doc.Id), kept = _env.LeafUnverifiedAudioDirectory(doc.Id);
        var leafRoots = _env.LeafSessionRoots;
        var legacyRoots = _env.LegacySessionRoots;
        _manager = null;
        _managerRows = [];
        SessionRows.Clear();
        _sessionRow = -1;
        Raise(nameof(SessionRow));
        ShowRecycled = false;
        AskingSessions = false;
        SessionsOpen = true;
        SetSessionsStatus(new UiText("ink.sess.loading"));
        SessionsBusy = true;
        string filter = _sessionFilter;
        try
        {
            var (manager, rows) = await Task.Run(() =>
            {
                var m = new AudioSessionManager(() => _managerDocument ?? doc, leafAudio, leafRoots, legacyAudio, legacyRoots, kept, () => _sessionsMayMutate);
                return (m, m.List(filter));
            });
            // Copilot review: the note changed or the panel closed while it was read: drop it
            if (_session?.Document.Id != doc.Id || !SessionsOpen) return;
            _manager = manager;
            _sessionSort = (int)manager.SortMode;
            Raise(nameof(SessionSort));
            ShowSessionRows(rows, manager.SelectedRecordingId);
            ShowSessionsSummary(rows);
        }
        catch (Exception ex) when (IsSessionsFailure(ex))
        {
            SetSessionsStatus(new UiText("ink.sess.open_failed", ErrorLabel(ex)));
        }
        finally { SessionsBusy = false; }
    }

    private void CloseSessions()
    {
        if (_sessionsBusy) return;
        AskingSessions = false;
        _sessionsPending = null;
        SessionsOpen = false;
        _manager = null;
        _managerDocument = null;
    }

    private static bool IsSessionsFailure(Exception ex) => ex is InvalidDataException or InvalidOperationException or IOException
        or ArgumentException or UnauthorizedAccessException or NotSupportedException or System.Text.Json.JsonException;

    /// <summary>The rows of the view being shown: 有效 (valid recordings, then the kept takes) or 回收區.</summary>
    private void ShowSessionRows(IReadOnlyList<AudioSessionRow> all, string? keep)
    {
        _managerRows = all.Where(r => _showRecycled ? r.Recycled : !r.Recycled).ToList();
        SessionRows.Clear();
        foreach (var r in _managerRows) SessionRows.Add(RowLabel(r));
        int again = keep is null ? -1 : _managerRows.ToList().FindIndex(r => r.RecordingId == keep);
        _sessionRow = again;
        Raise(nameof(SessionRow));
        SessionName = SelectedSession?.DisplayName ?? "";
        SessionsCommands();
    }

    private string RowLabel(AudioSessionRow r)
    {
        if (r.Source == AudioSessionSource.Unverified)
        {
            string kept = Tx("ink.sess.row_kept", r.DisplayName, r.Duration < TimeSpan.Zero ? Tx("ink.sess.bad_wave") : SessionPresentation.FormatDuration(r.Duration));
            return r.KeptImported ? kept + " · " + Tx("ink.sess.kept_imported") : kept;
        }
        string line = Tx("ink.sess.row", r.DisplayName, SessionPresentation.FormatLocalCreatedAt(r.CreatedAt), SessionPresentation.FormatDuration(r.Duration),
            r.ActiveTextAnchors, r.RawTextAnchors, r.ActiveInkAnchors, r.RawInkAnchors);
        if (r.Source == AudioSessionSource.TestNotes) line += " · " + Tx("ink.sess.from_test_notes");
        if (r.HasSnapshot) line += " · " + Tx("ink.sess.has_copy");
        return line;
    }

    /// <summary>test_notes' status line: warnings, the count shown, the recycle total, the rejected assets.</summary>
    private void ShowSessionsSummary(IReadOnlyList<AudioSessionRow> all)
    {
        if (_manager is not { } m) return;
        bool keptImportWarning = m.KeptImportWarning;
        var warnings = m.Warnings;
        int kept = all.Count(r => r.Source == AudioSessionSource.Unverified);
        var summary = _showRecycled
            ? new UiText("ink.sess.summary_bin", _managerRows.Count, m.RecycledCount, m.RejectedCount)
            : new UiText("ink.sess.summary", _managerRows.Count - kept, m.RecycledCount, m.RejectedCount, kept);
        SetSessionsStatus(() => string.Join("　", warnings
            .Concat(keptImportWarning ? [Tx("ink.sess.kept_receipt_warning")] : [])
            .Append(Translate(summary))));
    }

    /// <summary>One operation off the UI thread, then the list again (test_notes Safe + ShowList). A refusal leaves
    /// the data as it was and says so. True when the operation finished.</summary>
    private async Task<bool> SessionsRunAsync(Func<AudioSessionManager, UiText?> work, string failKey = "ink.sess.failed", bool relist = true)
    {
        if (_manager is not { } m || _sessionsBusy || _session is null) return false;
        Guid noteId = _session.Document.Id;
        _managerDocument = _session.CurrentDocument();
        // test_notes canSafelyRecycle: no recording open, nothing playing
        _sessionsMayMutate = !IsRecordingActive && !_playing;
        string? keep = SelectedSession?.RecordingId;
        string filter = _sessionFilter;
        SessionsBusy = true;
        bool done = false;
        UiText? status = null, listFailure = null;
        IReadOnlyList<AudioSessionRow>? rows = null;
        try
        {
            try
            {
                status = await Task.Run(() => work(m));
                done = true;
            }
            catch (Exception ex) when (IsSessionsFailure(ex)) { status = new UiText(failKey, ErrorLabel(ex)); }
            // Copilot review: listing again is a step of its own, so a change that was made is never reported as not made
            if (relist || !done)
            {
                try { rows = await Task.Run(() => m.List(filter)); }
                catch (Exception ex) when (IsSessionsFailure(ex)) { listFailure = new UiText("ink.sess.list_failed", ErrorLabel(ex)); }
            }
        }
        finally { SessionsBusy = false; }
        if (!ReferenceEquals(m, _manager) || _session?.Document.Id != noteId) return done;
        if (rows is not null) ShowSessionRows(rows, keep);
        if (listFailure is not null)
            SetSessionsStatus(() => (status is null ? "" : Translate(status) + "　") + Translate(listFailure));
        else if (status is not null) SetSessionsStatus(status);
        else if (rows is not null) ShowSessionsSummary(rows);
        // Copilot review: the filter changed while this ran: list again with the new one
        if (!string.Equals(filter, _sessionFilter, StringComparison.Ordinal)) _ = SessionsRunAsync(_ => null);
        return done;
    }

    /// <summary>test_notes keeps the selected recording (Leaf's names file). Copilot review: a row chosen while that
    /// was being written is written next.</summary>
    private async Task PersistSelectionAsync(string id)
    {
        await SessionsRunAsync(m => { m.Select(id); return new UiText("ink.sess.selected", id); }, relist: false);
        if (!_showRecycled && SelectedSession is { Source: AudioSessionSource.Leaf } now && now.RecordingId != id) await PersistSelectionAsync(now.RecordingId);
    }

    // ================================================================== names, recycle, quarantine
    private async Task SaveSessionNameAsync()
    {
        if (SelectedSession is not { Source: AudioSessionSource.Leaf } row) return;
        string name = _sessionName;
        if (await SessionsRunAsync(m => { m.Rename(row.RecordingId, name); return null; })) await TimelineChangedAsync(null);
    }

    private void AskSessions(string key, Func<Task> then)
    {
        _sessionsQuestionKey = key;
        Raise(nameof(SessionsQuestion));
        _sessionsPending = then;
        AskingSessions = true;
    }

    private async Task AnswerSessionsAsync(bool yes)
    {
        var then = _sessionsPending;
        _sessionsPending = null;
        AskingSessions = false;
        if (yes && then is not null) await then();
    }

    private void AskRecycle()
    {
        if (SelectedSession is not { Source: AudioSessionSource.Leaf } row) return;
        AskSessions("ink.sess.recycle_ask", async () =>
        {
            if (await SessionsRunAsync(m => { m.Recycle(row.RecordingId); return null; })) await TimelineChangedAsync(row.RecordingId);
        });
    }

    /// <summary>test_notes OnRestore: a quarantine copy, when there is one, is verified first.</summary>
    private async Task RestoreSessionAsync()
    {
        if (SelectedSession is not { Source: AudioSessionSource.Leaf } row) return;
        if (await SessionsRunAsync(m => { m.Restore(row.RecordingId); return null; })) await TimelineChangedAsync(null);
    }

    private void AskSnapshot()
    {
        if (SelectedSession is not { Source: AudioSessionSource.Leaf } row) return;
        AskSessions("ink.sess.snapshot_ask", async () =>
        {
            await SessionsRunAsync(m =>
            {
                var receipt = m.Capture(row.RecordingId);
                return new UiText("ink.sess.snapshot_done", receipt.WaveBytes.ToString("N0", CultureInfo.InvariantCulture));
            });
        });
    }

    private async Task InspectSessionAsync()
    {
        if (SelectedSession is not { Source: AudioSessionSource.Leaf } row) return;
        await SessionsRunAsync(m =>
        {
            var report = m.Inspect(row.RecordingId);
            return new UiText("ink.sess.inspect_done", report.State, report.PendingCount, report.Detail);
        }, relist: false);
    }

    /// <summary>test_notes OnRecoverPrepared: inspect first; only READY_FOR_MANUAL_RECOVERY asks, then recovers.</summary>
    private async Task RecoverSessionAsync()
    {
        if (SelectedSession is not { Source: AudioSessionSource.Leaf } row) return;
        bool ready = false;
        await SessionsRunAsync(m =>
        {
            var report = m.Inspect(row.RecordingId);
            ready = report.State == "READY_FOR_MANUAL_RECOVERY";
            return ready ? new UiText("ink.sess.inspect_done", report.State, report.PendingCount, report.Detail) : new UiText("ink.sess.recover_no", report.State, report.Detail);
        }, relist: false);
        if (!ready) return;
        AskSessions("ink.sess.recover_ask", async () =>
        {
            await SessionsRunAsync(m => new UiText("ink.sess.recover_done", m.Recover(row.RecordingId).RecordingId));
        });
    }

    private async Task ToggleRecycledAsync()
    {
        if (_manager is null) return;
        ShowRecycled = !_showRecycled;
        _sessionRow = -1;
        await SessionsRunAsync(m => { m.Refresh(); return null; });
    }

    // ================================================================== open in the timeline
    /// <summary>開啟錄音: test_notes' pre-open check, then the bottom timeline opens it.</summary>
    private async Task OpenSessionRecordingAsync()
    {
        if (SelectedSession is not { Source: not AudioSessionSource.Unverified, Recycled: false } row) return;
        if (!await SessionsRunAsync(m => { m.RequireSafeOpen(row); return null; }, relist: false)) return;
        CloseSessions();
        if (!_timelineOpen) TimelineOpen = true;
        await RefreshLibraryAsync();
        var id = Guid.ParseExact(row.RecordingId, "N");
        int index = _library.ToList().FindIndex(e => e.Entry.IsValid && e.Entry.RecordingId == id);
        if (index < 0) { SetTimelineStatus(new("ink.audio.not_found")); return; }
        _sessionIndex = index;
        Raise(nameof(SessionIndex));
        await OpenSelectionAsync();
    }

    /// <summary>test_notes RecycleStateChanged: the recording just recycled is released, and the timeline lists again.</summary>
    private async Task TimelineChangedAsync(string? recycled)
    {
        // Copilot review: an open still loading is dropped too (it could be the recording just recycled)
        if (recycled is not null) _openGeneration++;
        if (recycled is not null && _loadedEntry?.Entry.RecordingId.ToString("N") == recycled)
        {
            await ClosePlaybackAsync();
            _sessionIndex = -1;
            Raise(nameof(SessionIndex));
        }
        if (_timelineOpen) await RefreshLibraryAsync();
    }

    // ================================================================== 進階錄音
    private bool AdvancedRefused()
    {
        if (!IsRecordingActive) return false;
        SetSessionsStatus(new UiText("ink.sess.stop_first"));
        return true;
    }

    /// <summary>匯入相容 WAV: a new recording in Leaf's folder (tests give the file).</summary>
    public async Task ImportWaveAsync(string? file = null)
    {
        if (_manager is null || AdvancedRefused()) return;
        file ??= PickWave is null ? null : await PickWave();
        if (file is null) return;
        if (await SessionsRunAsync(m => { string output = m.ImportWave(file); m.Refresh(); return new UiText("ink.sess.import_done", Path.GetFileName(output)); }, "ink.sess.import_failed"))
            await TimelineChangedAsync(null);
    }

    /// <summary>D241 A: the kept take selected becomes a new recording (same check as an imported WAV; the kept file stays).</summary>
    private async Task ImportKeptAsync()
    {
        if (SelectedSession is not { Source: AudioSessionSource.Unverified } row || AdvancedRefused()) return;
        bool imported = false;
        if (await SessionsRunAsync(m =>
        {
            string? output;
            try { output = m.ImportKept(row); }
            catch (KeptImportReceiptException ex) { return new UiText("ink.sess.kept_receipt_refused", ex.ReceiptPath); }
            if (output is null) return new UiText("ink.sess.kept_duplicate");
            m.Refresh();
            imported = true;
            return new UiText("ink.sess.import_done", Path.GetFileName(output));
        }, "ink.sess.import_failed") && imported)
            await TimelineChangedAsync(null);
    }

    /// <summary>剪一段另存新檔: the part from 起點 to 終點 (ms) of the selected recording, to a file the user chooses (tests give it).</summary>
    public async Task ExportClipAsync(string? target = null)
    {
        if (SelectedSession is not { Source: not AudioSessionSource.Unverified, Recycled: false } row || AdvancedRefused()) return;
        if (!long.TryParse(_clipBegin.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long begin) ||
            !long.TryParse(_clipEnd.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long end))
        {
            SetSessionsStatus(new UiText("ink.sess.clip_failed", new UiText("ink.sess.clip_numbers")));
            return;
        }
        target ??= PickSaveFile is null ? null : await PickSaveFile(Tx("ink.sess.clip_name"), ".wav");
        if (target is null) return;
        await SessionsRunAsync(m =>
        {
            var receipt = m.ExportClip(row, begin, end, target);
            return new UiText("ink.sess.clip_done", receipt.EndMs - receipt.BeginMs);
        }, "ink.sess.clip_failed", relist: false);
    }
}
