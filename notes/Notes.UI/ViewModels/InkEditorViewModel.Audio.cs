using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using DuplexScanPDF.Notes.Audio;
using DuplexScanPDF.Notes.Ink;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>One row of the timeline's marker list (a marker, or a group of close markers).</summary>
public sealed record AudioCueRow(string Label, int Bucket, LinkedAudioAnchor? Anchor = null, bool IsGroup = false)
{
    public override string ToString() => Label;
}

/// <summary>One ink stroke as the replay shows it now: the first <see cref="VisibleSamples"/> of its points.</summary>
public sealed record ReplayInk(InkElement Ink, int VisibleSamples);

/// <summary>S4.6d1 (D228–D234 A): 錄音 and the 底部時間軸 in the handwriting editor — test_notes' LocalAudioTimelineWindow
/// (start, pause, resume, stop and save; strokes and text boxes get their times while recording) and
/// DockedAudioTimelineControl with LocalAudioSyncPlaybackWindow's progressive ink (play, pause, stop, drag, speed,
/// waveform and zoom, markers, previous and next marker, the marker list and filter, snapping, the waveform keys,
/// the note ↔ audio jumps). The work is test_notes' vendored code; the WAV is written only to Leaf's own folder
/// (D231 A) and test_notes' recordings are listed read only. Nothing plays or records before the user asks.</summary>
public sealed partial class InkEditorViewModel
{
    private AudioTake? _take;
    private Controls.UiTimer? _recordTimer, _playTimer, _highlightTimer;
    private bool _askingRecordConsent, _neverAskAgain, _recordBusy, _timelineOpen, _timelineBusy, _audioReady, _playing, _anchorSnap = true, _replay;
    private string _recordStatus = "";
    private UiText? _timelineStatus, _snapNotice, _speedInfo, _cueInfo;
    private int _timelineRecycledCount;
    private int _sessionIndex = -1, _speedIndex = 1, _filterIndex;
    private int? _expandedBucket;
    private IReadOnlyList<AudioLibraryEntry> _library = [];
    /// <summary>S4.6d2: this note's recycled recordings (not listed, not played; a jump to one says why).</summary>
    private IReadOnlyList<AudioLibraryEntry> _recycledLibrary = [];
    private IAudioPlayer? _player;
    private AudioTimelineRecording? _loaded;
    private AudioLibraryEntry? _loadedEntry;
    private AudioInkPlaybackPlan? _plan;
    private AudioInkProgressPlan? _progress;
    private UnifiedAudioAnchorIndex? _unified;
    private AudioWaveformEnvelope? _waveform;
    private AudioWaveformViewport? _viewport;
    private long _duration, _position;
    private long? _pendingSeek;
    private bool _seeking;
    private (Guid Recording, LinkedAudioAnchorKind Kind, Guid Id)? _pendingNavigation;
    private PageRect? _highlight;
    private IReadOnlyList<ReplayInk>? _replayFrame;
    private int _openGeneration;

    /// <summary>The width the waveform is drawn at (the view sets it; markers group by pixels).</summary>
    public double WaveWidth { get; set; } = 600;

    private void InitAudio()
    {
        // M32 diagnostics (local, no sound): only the real devices log; the tests' fakes do not
        if (_env.Audio is MciAudioDevices) AudioLog.FilePath = Path.Combine(_env.DataDirectory, "audio_diagnostics.log");
        RecordCommand = new RelayCommand(AskRecord, () => _session is not null && _take is null && !_recordBusy && !_saving);
        RecordConsentYesCommand = new RelayCommand(() => _ = AnswerConsentAsync(true));
        RecordConsentNoCommand = new RelayCommand(() => _ = AnswerConsentAsync(false));
        RecordPauseCommand = new RelayCommand(() => _ = PauseResumeAsync(), () => _take is not null && !_recordBusy);
        RecordStopCommand = new RelayCommand(() => _ = StopRecordingAsync(), () => _take is not null && !_recordBusy);
        TimelineCommand = new RelayCommand(ToggleTimeline, () => _session is not null);
        AudioRefreshCommand = new RelayCommand(() => _ = RefreshLibraryAsync(), () => _timelineOpen && !_timelineBusy);
        PlayCommand = new RelayCommand(() => _ = PlayAsync(), () => _audioReady);
        PauseCommand = new RelayCommand(() => _ = PauseAsync(), () => _audioReady);
        StopCommand = new RelayCommand(() => _ = StopPlaybackAsync(), () => _audioReady);
        ZoomInCommand = new RelayCommand(() => ChangeZoom(1), () => _viewport is not null && _viewport.Zoom < AudioWaveformViewport.MaximumZoom);
        ZoomOutCommand = new RelayCommand(() => ChangeZoom(-1), () => _viewport is not null && _viewport.Zoom > 1);
        ZoomFitCommand = new RelayCommand(() => SetZoom(1, 0), () => _viewport is not null && _viewport.Zoom > 1);
        PreviousAnchorCommand = new RelayCommand(() => NavigateRelative(previous: true), () => _audioReady && _unified?.Anchors.Count > 0);
        NextAnchorCommand = new RelayCommand(() => NavigateRelative(previous: false), () => _audioReady && _unified?.Anchors.Count > 0);
        CueCommand = new RelayCommand(p => { if (p is AudioCueRow row) CueChosen(row); });
        InitSessions();
    }

    public RelayCommand RecordCommand { get; private set; } = null!;
    public RelayCommand RecordConsentYesCommand { get; private set; } = null!;
    public RelayCommand RecordConsentNoCommand { get; private set; } = null!;
    public RelayCommand RecordPauseCommand { get; private set; } = null!;
    public RelayCommand RecordStopCommand { get; private set; } = null!;
    public RelayCommand TimelineCommand { get; private set; } = null!;
    public RelayCommand AudioRefreshCommand { get; private set; } = null!;
    public RelayCommand PlayCommand { get; private set; } = null!;
    public RelayCommand PauseCommand { get; private set; } = null!;
    public RelayCommand StopCommand { get; private set; } = null!;
    public RelayCommand ZoomInCommand { get; private set; } = null!;
    public RelayCommand ZoomOutCommand { get; private set; } = null!;
    public RelayCommand ZoomFitCommand { get; private set; } = null!;
    public RelayCommand PreviousAnchorCommand { get; private set; } = null!;
    public RelayCommand NextAnchorCommand { get; private set; } = null!;
    public RelayCommand CueCommand { get; private set; } = null!;

    private void AudioCommands()
    {
        foreach (var c in new[]
                 {
                     RecordCommand, RecordPauseCommand, RecordStopCommand, TimelineCommand, AudioRefreshCommand, PlayCommand, PauseCommand, StopCommand,
                     ZoomInCommand, ZoomOutCommand, ZoomFitCommand, PreviousAnchorCommand, NextAnchorCommand,
                 }) c?.NotifyCanExecuteChanged();
        SessionsCommand?.NotifyCanExecuteChanged();
    }

    // ================================================================== recording
    /// <summary>A recording is open (recording or paused): leaving the note and the exports wait for it (test_notes).</summary>
    public bool IsRecordingActive => _take?.IsActive == true;
    public bool IsRecordingPaused => _take?.IsPaused == true;
    public string RecordPauseText => Tx(_take?.IsPaused == true ? "ink.audio.resume" : "ink.audio.pause");

    /// <summary>The recording line (test_notes UpdateStatus): state, time, ink anchors, strokes received.</summary>
    public string RecordStatus { get => _recordStatus; private set => Set(ref _recordStatus, value); }

    public bool AskingRecordConsent { get => _askingRecordConsent; private set => Set(ref _askingRecordConsent, value); }
    public string RecordConsentQuestion => Tx("ink.audio.consent");
    public bool NeverAskAgain { get => _neverAskAgain; set => Set(ref _neverAskAgain, value); }

    private bool ConsentGiven()
    {
        try { return File.Exists(_env.AudioConsentPath) && JsonDocument.Parse(File.ReadAllBytes(_env.AudioConsentPath)).RootElement.GetProperty("dont_ask").GetBoolean(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or KeyNotFoundException or InvalidOperationException) { return false; }
    }

    private void SaveConsent()
    {
        try
        {
            Directory.CreateDirectory(_env.DataDirectory);
            File.WriteAllText(_env.AudioConsentPath, "{\"dont_ask\":true}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>錄音: the first time (D233 A) asks 「錄音只存在這台電腦，不會上傳。開始錄音？」 before the microphone opens.</summary>
    private void AskRecord()
    {
        if (_session is null || _take is not null || _recordBusy) return;
        if (ConsentGiven()) { _ = StartRecordingAsync(); return; }
        NeverAskAgain = false;
        AskingRecordConsent = true;
    }

    public async Task AnswerConsentAsync(bool yes)
    {
        if (!AskingRecordConsent) return;
        AskingRecordConsent = false;
        if (!yes) { RecordStatus = Tx("ink.audio.not_started"); return; }
        if (NeverAskAgain) SaveConsent();
        await StartRecordingAsync();
    }

    /// <summary>開始錄音 (test_notes StartRecording).</summary>
    public async Task StartRecordingAsync()
    {
        if (_session is null || _take is not null || _recordBusy) return;
        CommitTyping();
        EndTextEdit();
        _recordBusy = true;
        AudioCommands();
        var take = new AudioTake(_session.Document.Id, _env.Audio);
        try
        {
            await take.StartAsync();
            _take = take;
            RecordStatus = Tx("ink.audio.started");
            _recordTimer ??= new Controls.UiTimer(TimeSpan.FromMilliseconds(150), RecordTick);
            _recordTimer.Start();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or PlatformNotSupportedException or DllNotFoundException or EntryPointNotFoundException or UnauthorizedAccessException)
        {
            take.Dispose();
            RecordStatus = Tx("ink.audio.failed", ErrorLabel(ex));
        }
        finally
        {
            _recordBusy = false;
            RecordingChanged();
        }
    }

    private void RecordingChanged()
    {
        Raise(nameof(IsRecordingActive)); Raise(nameof(IsRecordingPaused)); Raise(nameof(RecordPauseText));
        AudioCommands();
        Commands();
        UpdateRecordLine();
    }

    private void RecordTick()
    {
        if (_take is not { IsActive: true }) { _recordTimer?.Stop(); return; }
        if (!_recordBusy && _take.Elapsed >= AudioTake.MaxActiveMilliseconds)
        {
            _ = StopRecordingAsync(limit: true);
            return;
        }
        UpdateRecordLine();
    }

    private void UpdateRecordLine()
    {
        if (_take is not { IsActive: true }) return;
        string line = Tx(_take.IsPaused ? "ink.audio.state_paused" : "ink.audio.state_recording", Clock(_take.Elapsed), _take.InkAnchors, _take.OfferedStrokes, _take.PausedStrokes);
        // M32 run 4: the 150 ms tick used to overwrite the text line at once; it is now part of the recording line
        if (_take.TextCaptures > 0) line += "\n" + Tx("ink.audio.text_pending", _take.TextCaptures);
        RecordStatus = line;
    }

    /// <summary>暫停／繼續.</summary>
    public async Task PauseResumeAsync()
    {
        if (_take is null || _recordBusy) return;
        _recordBusy = true;
        AudioCommands();
        try
        {
            if (_take.IsRecording) await _take.PauseAsync();
            else if (_take.IsPaused) await _take.ResumeAsync();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { RecordStatus = Tx("ink.audio.failed", ErrorLabel(ex)); }
        finally
        {
            _recordBusy = false;
            RecordingChanged();
        }
    }

    /// <summary>停止並安全儲存 (test_notes StopRecording): the WAV and its sidecar go to Leaf's folder; the text captures
    /// become anchors in the note as one undo step (saved with the note, as in test_notes).</summary>
    public async Task<bool> StopRecordingAsync(bool limit = false)
    {
        if (_take is null || _recordBusy || _session is null) return false;
        _recordBusy = true;
        AudioCommands();
        var take = _take;
        bool saved = false;
        try
        {
            var r = await take.StopAsync(_env.LeafAudioDirectory(take.DocumentId), _env.LeafUnverifiedAudioDirectory(take.DocumentId));
            int linked = 0;
            string textProblem = "";
            try
            {
                linked = _session.CommitTextCaptures(r.Recording, r.TextCaptures);
                if (linked > 0) Changed();
            }
            catch (InvalidDataException ex) { textProblem = Tx("ink.audio.text_failed", ErrorLabel(ex)); }
            string trace = r.TraceProblem is not null ? Tx("ink.audio.trace_failed", r.TraceProblem) : r.TraceSamples > 0 ? Tx("ink.audio.trace", r.TraceSamples) : "";
            RecordStatus = (limit ? Tx("ink.audio.limit") + "\n" : "")
                           + Tx("ink.audio.saved", r.WavePath, r.Recording.RecordingId, r.Recording.InkAnchors.Count, linked, r.OfferedStrokes, r.PausedStrokes) + textProblem + trace;
            saved = true;
            if (_timelineOpen) await RefreshLibraryAsync();
        }
        catch (AudioNotVerifiedException ex)
        {
            // D235 A: not a recording on the timeline, but the sound is not lost
            RecordStatus = Tx("ink.audio.kept_unverified", ErrorLabel(ex.InnerException ?? ex, "error.write"), ex.KeptPath);
        }
        catch (OperationCanceledException ex)
        {
            DuplexScanPDF.Dsp.Diagnostics.Record(ex);
            RecordStatus = Tx("ink.audio.save_failed", Tx("ink.export.cancelled") +
                (ex is TaskCanceledException ? " (TaskCanceledException)" : ""));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // M32: whatever went wrong is shown (and logged by AudioTake); the take is over either way
            RecordStatus = Tx("ink.audio.save_failed", ErrorLabel(ex, "error.write"));
        }
        finally
        {
            _take = null;
            take.Dispose();
            _recordTimer?.Stop();
            _recordBusy = false;
            ClearRecordingExportReminder();
            RecordingChanged();
        }
        return saved;
    }

    /// <summary>The canvas: a pen stroke starts (R5-D1 event trace; only the pen, as test_notes' stylus events).</summary>
    public void AudioTraceBegin() { if (CurrentPage is { } p) _take?.BeginTrace(p.Id); }

    public void AudioTraceSample(double x, double y, double pressure) { if (CurrentPage is { } p) _take?.TraceSample(p.Id, x, y, pressure); }

    /// <summary>A stroke was added on the page: anchored while recording (test_notes OfferStroke + FinishInkEventTrace).</summary>
    private void OfferStroke(InkElement? ink)
    {
        if (_take is null || CurrentPage is not { } p) return;
        if (ink is null) { _take.FinishTrace(p.Id, Guid.Empty); return; }
        _take.OfferStroke(p.Id, ink.Id);
        _take.FinishTrace(p.Id, ink.Id);
        UpdateRecordLine();
    }

    /// <summary>A text box really changed (test_notes OfferTextCapture).</summary>
    private void OfferText(Guid textId, string text)
    {
        if (_take is null || CurrentPage is not { } p) return;
        if (_take.OfferText(p.Id, textId, text)) UpdateRecordLine();
    }

    // ================================================================== the timeline
    public bool TimelineOpen { get => _timelineOpen; private set { if (Set(ref _timelineOpen, value)) AudioCommands(); } }
    public string TimelineStatus => Translate(_timelineStatus)
        + (_timelineRecycledCount > 0 ? " " + Tx("ink.audio.recycled_hidden", _timelineRecycledCount) : "");
    public string SnapNotice => Translate(_snapNotice);
    public string SpeedInfo => Translate(_speedInfo);
    public string CueInfo => Translate(_cueInfo);

    private void SetTimelineStatus(UiText status, int recycledCount = 0)
    {
        _timelineStatus = status;
        _timelineRecycledCount = recycledCount;
        Raise(nameof(TimelineStatus));
    }

    private UiText? SnapNoticeLine { set => Set(ref _snapNotice, value, nameof(SnapNotice)); }
    private UiText? SpeedInfoLine { set => Set(ref _speedInfo, value, nameof(SpeedInfo)); }
    private UiText? CueInfoLine { set => Set(ref _cueInfo, value, nameof(CueInfo)); }
    public bool AudioReady => _audioReady;
    public bool IsPlaying => _playing;
    public string PlayText => Tx(_playing ? "ink.audio.playing" : "ink.audio.play");
    public long AudioDuration => _duration;
    public string TimeText => Clock(_position) + " / " + Clock(_duration);
    public ObservableCollection<string> AudioSessions { get; } = [];
    public ObservableCollection<AudioCueRow> Cues { get; } = [];
    public string VisibleCueText => _unified is null ? Tx("ink.audio.cues.none")
        : Tx("ink.audio.cues.count", VisibleClusters().Sum(c => c.Count), VisibleClusters().Count, _unified.Anchors.Count);

    /// <summary>The loaded recording is test_notes' (only played, D231 A).</summary>
    public bool LoadedFromTestNotes => _loadedEntry?.FromTestNotes == true;
    public LinkedAudioAnchorKind? NoKind => null;

    public static IReadOnlyList<double> Speeds => AudioPlaybackSpeed.SupportedRates;
    public IReadOnlyList<string> SpeedNames => Speeds.Select(r => r.ToString("0.##", CultureInfo.InvariantCulture) + "×").ToList();
    public bool SpeedEnabled => _audioReady && _player?.SupportsSpeed == true;

    public IReadOnlyList<string> FilterNames => [Tx("ink.audio.filter.all"), Tx("ink.audio.filter.text"), Tx("ink.audio.filter.ink")];

    public int FilterIndex
    {
        get => _filterIndex;
        set
        {
            if (_relabeling || value < 0 || value > 2 || !Set(ref _filterIndex, value)) return;
            _expandedBucket = null;
            RebuildCues();
            WaveChanged?.Invoke();
        }
    }

    private UnifiedTimelineFilter Filter => (UnifiedTimelineFilter)_filterIndex;

    public bool AnchorSnap { get => _anchorSnap; set => Set(ref _anchorSnap, value); }

    /// <summary>筆跡跟著播放 (test_notes LocalAudioSyncPlaybackWindow): the page shows the ink of the recording as it was
    /// written up to the playing time; editing waits while it is on.</summary>
    public bool Replay
    {
        get => _replay;
        set
        {
            if (!Set(ref _replay, value)) return;
            if (!value) { _replayFrame = null; PageChanged?.Invoke(); }
            else { ClearSelection(); UpdateReplay(); }
            Raise(nameof(IsReplaying));
        }
    }

    /// <summary>The replay is showing (the canvas draws <see cref="ReplayFrame"/> and takes no input).</summary>
    public bool IsReplaying => _replay && _progress is not null;

    public IReadOnlyList<ReplayInk>? ReplayFrame => IsReplaying ? _replayFrame : null;

    /// <summary>The object a marker jump found (test_notes' dashed blue box, 1.4 s).</summary>
    public PageRect? Highlight => _highlight;

    /// <summary>The waveform, markers or the play position changed: the view redraws them.</summary>
    public event Action? WaveChanged;

    public AudioWaveformViewport? Viewport => _viewport;
    public long Position => _position;

    public float[] WavePeaks(int columns) => _viewport?.SamplePeaks(columns) ?? [];

    public string WindowText => _viewport is null ? "" : $"{_viewport.Zoom}× · {Clock(_viewport.StartMilliseconds)}–{Clock(_viewport.EndMilliseconds)}";

    /// <summary>The waveform's scroll bar (when zoomed).</summary>
    public double ViewStart
    {
        get => _viewport?.StartMilliseconds ?? 0;
        set
        {
            if (_relabeling || _viewport is null || (long)Math.Round(value) == _viewport.StartMilliseconds) return;
            _viewport.ScrollTo((long)Math.Round(value));
            ViewportMoved();
        }
    }

    public double ViewMaximum => _viewport?.MaximumStart ?? 0;
    public double ViewVisible => _viewport?.VisibleMilliseconds ?? 1;
    public bool CanScrollView => _viewport is { Zoom: > 1 };

    public int SessionIndex
    {
        get => _sessionIndex;
        set
        {
            if (_relabeling || value == _sessionIndex) return;
            Set(ref _sessionIndex, value);
            if (value >= 0) _ = OpenSelectionAsync();
        }
    }

    public int SpeedIndex
    {
        get => _speedIndex;
        set
        {
            if (_relabeling || value < 0 || value >= Speeds.Count || value == _speedIndex) return;
            _ = ApplySpeedAsync(value);
        }
    }

    /// <summary>The time slider (media milliseconds). Setting it seeks (snapping like test_notes' slider).</summary>
    public double SliderValue
    {
        get => _position;
        set { if (!_relabeling && _audioReady && Math.Abs(value - _position) >= 1) RequestSeek((long)Math.Round(value), "slider", allowSnap: true); }
    }

    private static string Clock(long ms)
    {
        long s = Math.Max(0, ms) / 1000;
        return $"{s / 60:D2}:{s % 60:D2}";
    }

    private void ToggleTimeline()
    {
        if (_timelineOpen)
        {
            // hiding closes playback (test_notes ToggleAudioDock_Click); the microphone is the recorder's.
            // Copilot review: an open still loading is dropped too
            _openGeneration++;
            _ = ClosePlaybackAsync();
            TimelineOpen = false;
            return;
        }
        TimelineOpen = true;
        _ = RefreshLibraryAsync();
    }

    /// <summary>重新整理: this note's recordings in Leaf's folder and test_notes' (scanned and hashed off the UI thread).</summary>
    public async Task RefreshLibraryAsync()
    {
        if (_session is null || _timelineBusy) return;
        _timelineBusy = true;
        AudioCommands();
        var doc = _session.Document;
        var pages = Enumerable.Range(0, _session.PageCount).Select(i => _session.Page(i).Id).ToList();
        string leaf = _env.LeafAudioDirectory(doc.Id), legacy = _env.AudioDirectory(doc.Id);
        Guid keep = _loadedEntry?.Entry.RecordingId ?? Guid.Empty;
        try
        {
            var leafRoots = _env.LeafSessionRoots;
            var legacyRoots = _env.LegacySessionRoots;
            (_library, _recycledLibrary) = await Task.Run(() =>
                AudioSessionManager.Classify(AudioLibrary.Scan(doc.Id, pages, leaf, legacy), doc.Id, leafRoots, legacyRoots));
            AudioSessions.Clear();
            foreach (var e in _library) AudioSessions.Add(SessionLabel(e));
            int valid = _library.Count(e => e.Entry.IsValid);
            SetTimelineStatus(_library.Count == 0 ? new("ink.audio.none") : new("ink.audio.found", valid, _library.Count - valid),
                _recycledLibrary.Count);
            int again = keep == Guid.Empty ? -1 : _library.ToList().FindIndex(e => e.Entry.IsValid && e.Entry.RecordingId == keep);
            _sessionIndex = again;
            Raise(nameof(SessionIndex));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            SetTimelineStatus(new("ink.audio.list_failed", ErrorLabel(ex)));
        }
        finally
        {
            _timelineBusy = false;
            AudioCommands();
        }
    }

    private void RelabelAudio()
    {
        UpdateRecordLine();
        for (int i = 0; i < _library.Count; i++) AudioSessions[i] = SessionLabel(_library[i]);
        RebuildCues();
    }

    private string SessionLabel(AudioLibraryEntry e)
    {
        var c = e.Entry;
        string body = c.IsValid
            ? (e.Name is { } name ? name + " · " : "") + $"{c.StartedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} · {(c.DurationMilliseconds / 1000.0).ToString("F1", CultureInfo.InvariantCulture)}s · " + Tx("ink.audio.strokes", c.InkAnchorCount)
            : Translate(UnverifiedLabel(c));
        return (c.IsValid ? "✓ " : "! ") + body + (e.FromTestNotes ? " · " + Tx("ink.audio.from_test_notes") : "");
    }

    private static UiText UnverifiedLabel(AudioSessionCatalogEntry entry) => entry.MetadataPath.Length == 0
        ? new("ink.audio.orphan_wave")
        : new("ink.audio.invalid_asset", entry.Status.Split('：', 2)[^1]);

    /// <summary>Opens the chosen recording: the sidecar and WAV checked again (SHA-256), the plans made from the note as
    /// edited, the waveform read off the UI thread, then the player.</summary>
    private async Task OpenSelectionAsync()
    {
        int generation = ++_openGeneration;
        await ClosePlaybackAsync();
        if (_session is null || _sessionIndex < 0 || _sessionIndex >= _library.Count) return;
        var entry = _library[_sessionIndex];
        if (!entry.Entry.IsValid) { SetTimelineStatus(new("ink.audio.unverified", UnverifiedLabel(entry.Entry))); return; }
        var doc = _session.CurrentDocument();
        SetTimelineStatus(new("ink.audio.loading"));
        try
        {
            // S4.6d2: recycled since it was listed (test_notes checks IsBlocked before it opens)
            var roots = entry.FromTestNotes ? _env.LegacySessionRoots : _env.LeafSessionRoots;
            string recycledText = Tx("ink.audio.recycled");
            var (meta, wave) = await Task.Run(() =>
            {
                if (AudioSessionManager.IsRecycled(roots, doc.Id, entry.Entry.RecordingId)) throw new InvalidDataException(recycledText);
                var m = AudioTimelineSidecarStore.Load(entry.Entry.MetadataPath);
                return (m, AudioWaveformEnvelope.Load(entry.Entry.AudioPath, 1024));
            });
            if (generation != _openGeneration) return;
            if (meta.DocumentId != doc.Id || meta.RecordingId != entry.Entry.RecordingId) throw new InvalidDataException("Recording ID mismatch.");
            var plan = AudioInkPlaybackPlan.Create(meta, doc);
            var progress = AudioInkProgressPlan.Create(plan);
            var unified = UnifiedAudioAnchorIndex.Create(meta, doc);
            var player = _env.Audio.NewPlayer();
            try { _ = await player.OpenAsync(entry.Entry.AudioPath); }
            catch { player.Dispose(); throw; }
            if (generation != _openGeneration) { player.Dispose(); return; }
            _player = player;
            _loaded = meta;
            _loadedEntry = entry;
            _plan = plan;
            _progress = progress;
            _unified = unified;
            _waveform = wave;
            _duration = meta.DurationMilliseconds;
            _viewport = new AudioWaveformViewport(wave.Peaks, _duration);
            _position = 0;
            _audioReady = true;
            _speedIndex = 1;
            _expandedBucket = null;
            SpeedInfoLine = new("ink.audio.speed.normal");
            SnapNoticeLine = new(unified.Anchors.Count == 0 ? "ink.audio.no_anchors" : "ink.audio.keys");
            SetTimelineStatus(new(unified.Anchors.Count == 0 ? "ink.audio.loaded_empty" : "ink.audio.loaded"));
            CueInfoLine = new("ink.audio.cue_info", unified.Anchors.Count, unified.SkippedTextAnchors + unified.MissingInkAnchors);
            PlaybackChanged();
            ViewportMoved();
            var pending = _pendingNavigation;
            _pendingNavigation = null;
            if (pending is { } p && p.Recording == meta.RecordingId)
            {
                if (unified.Find(p.Kind, p.Id) is { } match) NavigateToLinked(match);
                else SnapNoticeLine = new("ink.audio.stale_anchor");
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException or PlatformNotSupportedException or JsonException)
        {
            if (generation != _openGeneration) return;
            await ClosePlaybackAsync();
            SetTimelineStatus(new("ink.audio.load_failed", ErrorLabel(ex)));
        }
    }

    private async Task ClosePlaybackAsync()
    {
        _playTimer?.Stop();
        var player = _player;
        _player = null;
        if (player is not null)
        {
            try { await player.StopAsync(); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
            player.Dispose();
        }
        _audioReady = _playing = false;
        _loaded = null; _loadedEntry = null; _plan = null; _progress = null; _unified = null; _waveform = null; _viewport = null;
        _duration = _position = 0;
        _pendingSeek = null;
        _speedIndex = 1;
        _expandedBucket = null;
        _replayFrame = null;
        SpeedInfoLine = new("ink.audio.speed.closed");
        CueInfoLine = SnapNoticeLine = null;
        PlaybackChanged();
        ViewportMoved();
        PageChanged?.Invoke();
    }

    private void PlaybackChanged()
    {
        Raise(nameof(AudioReady)); Raise(nameof(IsPlaying)); Raise(nameof(PlayText)); Raise(nameof(TimeText)); Raise(nameof(SliderValue));
        Raise(nameof(AudioDuration)); Raise(nameof(SpeedEnabled)); Raise(nameof(SpeedIndex)); Raise(nameof(IsReplaying)); Raise(nameof(Position));
        Raise(nameof(LoadedFromTestNotes));
        AudioCommands();
    }

    private void ViewportMoved()
    {
        Raise(nameof(ViewStart)); Raise(nameof(ViewMaximum)); Raise(nameof(ViewVisible)); Raise(nameof(CanScrollView)); Raise(nameof(WindowText));
        RebuildCues();
        AudioCommands();
        WaveChanged?.Invoke();
    }

    public async Task PlayAsync()
    {
        if (_player is not { } player || !_audioReady) return;
        try { await player.PlayAsync(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { SetTimelineStatus(new("ink.audio.play_failed", ErrorLabel(ex))); return; }
        if (!ReferenceEquals(player, _player)) return;
        _playing = true;
        _playTimer ??= new Controls.UiTimer(TimeSpan.FromMilliseconds(120), () => _ = PollAsync());
        _playTimer.Start();
        PlaybackChanged();
    }

    public async Task PauseAsync()
    {
        if (_player is not { } player || !_audioReady) return;
        try { await player.PauseAsync(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { SetTimelineStatus(new("ink.audio.play_failed", ErrorLabel(ex))); }
        if (!ReferenceEquals(player, _player)) return;
        _playing = false;
        _playTimer?.Stop();
        await PollAsync();
        PlaybackChanged();
    }

    public async Task StopPlaybackAsync()
    {
        if (_player is not { } player || !_audioReady) return;
        try { await player.StopAsync(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { SetTimelineStatus(new("ink.audio.play_failed", ErrorLabel(ex))); }
        if (!ReferenceEquals(player, _player)) return;
        _playing = false;
        _playTimer?.Stop();
        _position = 0;
        PositionMoved();
        PlaybackChanged();
    }

    /// <summary>The playing position (test_notes UpdatePlayback, every 120 ms while playing).</summary>
    public async Task PollAsync()
    {
        if (_player is not { } player || !_audioReady) return;
        AudioPlayerStatus s;
        try { s = await player.StatusAsync(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { return; }
        if (!ReferenceEquals(player, _player)) return;
        _position = Math.Clamp(s.PositionMilliseconds, 0, _duration);
        if (_playing && !s.Playing && !_seeking)
        {
            _playing = false;
            _playTimer?.Stop();
            PlaybackChanged();
        }
        PositionMoved();
    }

    private void PositionMoved()
    {
        Raise(nameof(TimeText)); Raise(nameof(SliderValue)); Raise(nameof(Position));
        if (_playing && _viewport?.EnsureVisible(_position) == true) ViewportMoved();
        if (_plan is not null) CueInfoLine = new("ink.audio.progress", Clock(_position), _plan.LatestIndex(_position) + 1, _plan.Cues.Count, _unified?.Anchors.Count ?? 0);
        UpdateReplay();
        WaveChanged?.Invoke();
    }

    /// <summary>Goes to a time (the latest request wins while one is going on). Snaps to a marker when asked and
    /// 錨點吸附 is on (test_notes Seek with allowSnap).</summary>
    public void RequestSeek(long ms, string origin = "timeline", bool allowSnap = false)
    {
        if (!_audioReady) return;
        ms = Math.Clamp(ms, 0, _duration);
        if (allowSnap && _anchorSnap && RefreshLinkedIndex() && _unified is not null && _viewport is not null && WaveWidth > 0)
        {
            var hit = _unified.Snap(ms, _viewport, WaveWidth);
            ms = hit.MediaTimeMs;
            SnapNoticeLine = hit.Anchor is null ? new("ink.audio.snap.none")
                : new("ink.audio.snap.done", Clock(ms), KindText(hit.Anchor.Kind), hit.Anchor.ItemId.ToString("N")[..8]);
        }
        _ = origin;
        _pendingSeek = ms;
        _position = ms;
        PositionMoved();
        if (!_seeking) _ = SeekLoopAsync();
    }

    private async Task SeekLoopAsync()
    {
        _seeking = true;
        try
        {
            while (_pendingSeek is long to && _player is not null)
            {
                _pendingSeek = null;
                try { await _player.SeekAsync(to); }
                catch (Exception ex) when (ex is IOException or InvalidOperationException) { SetTimelineStatus(new("ink.audio.seek_failed", ErrorLabel(ex))); }
            }
        }
        finally { _seeking = false; }
    }

    /// <summary>A click on the waveform at <paramref name="x"/> of <paramref name="width"/> pixels.</summary>
    public void SeekFromWaveform(double x, double width)
    {
        if (!_audioReady || _viewport is null || width < 1) return;
        WaveWidth = width;
        RequestSeek(_viewport.TimeFromPixel(x, width), "waveform", allowSnap: true);
    }

    /// <summary>The mouse wheel over the waveform: zoom around the pointer.</summary>
    public void WheelZoom(double x, double width, bool zoomIn)
    {
        if (_viewport is null || width < 2) return;
        SetZoom(Math.Clamp(_viewport.Zoom + (zoomIn ? 1 : -1), 1, AudioWaveformViewport.MaximumZoom), _viewport.TimeFromPixel(x, width));
    }

    private void ChangeZoom(int delta)
    {
        if (_viewport is null) return;
        SetZoom(Math.Clamp(_viewport.Zoom + delta, 1, AudioWaveformViewport.MaximumZoom), _audioReady ? _position : _viewport.StartMilliseconds);
    }

    private void SetZoom(int zoom, long focus)
    {
        if (_viewport is null) return;
        _viewport.SetZoom(zoom, focus);
        ViewportMoved();
    }

    private async Task ApplySpeedAsync(int index)
    {
        if (_player is not { } player || !_audioReady) return;
        double ratio = AudioPlaybackSpeed.RequireSupported(Speeds[index]);
        bool ok;
        try { ok = await player.SetSpeedAsync(ratio); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { ok = false; }
        if (!ReferenceEquals(player, _player)) return;
        if (ok)
        {
            _speedIndex = index;
            SpeedInfoLine = ratio == 1.0 ? new("ink.audio.speed.normal") : new("ink.audio.speed.set", SpeedNames[index]);
        }
        else
        {
            try { _ = await player.SetSpeedAsync(1.0); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
            _speedIndex = 1;
            SpeedInfoLine = new("ink.audio.speed.refused");
        }
        Raise(nameof(SpeedIndex));
    }

    // ------------------------------------------------------------------ markers
    private IReadOnlyList<UnifiedTimelineCluster> VisibleClusters() =>
        _unified is null || _viewport is null || _duration <= 0 || WaveWidth < 2 || WaveWidth > 100_000 ? [] : UnifiedTimelineProjection.VisibleClusters(_unified, _viewport, WaveWidth, Filter);

    /// <summary>The marker groups in view (the waveform draws them).</summary>
    public IReadOnlyList<UnifiedTimelineCluster> Clusters => VisibleClusters();

    private static UiText KindText(LinkedAudioAnchorKind kind) =>
        new(kind == LinkedAudioAnchorKind.Text ? "ink.audio.kind.text" : "ink.audio.kind.ink");

    private string CueLabel(LinkedAudioAnchor a) => Tx("ink.audio.cue", Translate(KindText(a.Kind)), Clock(a.MediaTimeMs), a.PageIndex + 1, a.ItemId.ToString("N")[..8]);

    private void RebuildCues()
    {
        var rows = new List<AudioCueRow>();
        var groups = VisibleClusters();
        if (_expandedBucket is int b && !groups.Any(g => g.Bucket == b)) _expandedBucket = null;
        foreach (var g in groups)
        {
            if (g.Count == 1) { rows.Add(new AudioCueRow(CueLabel(g.Members[0]), g.Bucket, g.Members[0])); continue; }
            bool open = _expandedBucket == g.Bucket;
            rows.Add(new AudioCueRow(Tx("ink.audio.group", open ? "▼" : "▶", Clock(g.FirstTimeMs), Clock(g.LastTimeMs), g.TextCount, g.InkCount, g.Count), g.Bucket, IsGroup: true));
            if (!open) continue;
            // a dense recording: at most 200 rows per group (test_notes)
            foreach (var a in g.Members.Take(200)) rows.Add(new AudioCueRow("    " + CueLabel(a), g.Bucket, a));
            if (g.Count > 200) rows.Add(new AudioCueRow("    " + Tx("ink.audio.group_more", g.Count - 200), g.Bucket));
        }
        if (!rows.SequenceEqual(Cues))
        {
            Cues.Clear();
            foreach (var r in rows) Cues.Add(r);
        }
        Raise(nameof(VisibleCueText));
    }

    /// <summary>A row of the marker list: a group opens or closes, a marker jumps.</summary>
    public void CueChosen(AudioCueRow row)
    {
        if (row.IsGroup)
        {
            _expandedBucket = _expandedBucket == row.Bucket ? null : row.Bucket;
            RebuildCues();
            WaveChanged?.Invoke();
        }
        else if (row.Anchor is not null) NavigateToLinked(row.Anchor);
    }

    /// <summary>A marker on the waveform: one marker jumps, a group opens in the list (test_notes SelectCluster).</summary>
    public void ClusterChosen(UnifiedTimelineCluster group)
    {
        if (!_audioReady || !RefreshLinkedIndex()) return;
        var actual = VisibleClusters().FirstOrDefault(g => g.Bucket == group.Bucket);
        if (actual is null) return;
        if (actual.Count == 1) NavigateToLinked(actual.Members[0]);
        else
        {
            _expandedBucket = actual.Bucket;
            RebuildCues();
            SnapNoticeLine = new("ink.audio.group_choose", actual.Count);
        }
    }

    /// <summary>The marker index made again from the note as edited (undo, deleted strokes, moved pages).</summary>
    private bool RefreshLinkedIndex()
    {
        if (!_audioReady || _loaded is null || _session is null) return false;
        try
        {
            var doc = _session.CurrentDocument();
            _unified = UnifiedAudioAnchorIndex.Create(_loaded, doc);
            _plan = AudioInkPlaybackPlan.Create(_loaded, doc);
            _progress = AudioInkProgressPlan.Create(_plan);
            RebuildCues();
            AudioCommands();
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
        {
            SnapNoticeLine = new("ink.audio.index_failed", ErrorLabel(ex));
            return false;
        }
    }

    private void NavigateRelative(bool previous)
    {
        if (!_audioReady || !RefreshLinkedIndex() || _unified is null) return;
        var a = previous ? _unified.Previous(_position) : _unified.Next(_position);
        if (a is null) { SnapNoticeLine = new(previous ? "ink.audio.no_earlier" : "ink.audio.no_later"); return; }
        NavigateToLinked(a);
    }

    /// <summary>A marker jump (test_notes NavigateToLinked + MainWindow.NavigateToLinkedObject): the player goes to its
    /// time, the editor to its page, and the object is outlined for 1.4 s. Nothing in the note changes.</summary>
    public void NavigateToLinked(LinkedAudioAnchor anchor)
    {
        if (!_audioReady || !RefreshLinkedIndex() || _unified is null || _session is null ||
            _unified.RecordingId != anchor.RecordingId || _session.Document.Id != anchor.DocumentId) return;
        if (_unified.Find(anchor.Kind, anchor.AnchorId) is not { } current) { SnapNoticeLine = new("ink.audio.anchor_gone"); return; }
        RequestSeek(current.MediaTimeMs, "linked-anchor");
        int page = _session.IndexOf(current.PageId);
        var item = page < 0 ? null : _session.Elements(page).FirstOrDefault(e => e.Id == current.ItemId &&
            (current.Kind == LinkedAudioAnchorKind.Text ? e is TextElement : e is InkElement));
        if (item is null) { SnapNoticeLine = new("ink.audio.target_gone"); return; }
        if (page != _page) GoTo(page);
        _highlight = new PageRect(Math.Max(0, item.X - 5), Math.Max(0, item.Y - 5), Math.Max(12, item.Width + 10), Math.Max(12, item.Height + 10));
        Raise(nameof(Highlight));
        PageChanged?.Invoke();
        _highlightTimer ??= new Controls.UiTimer(TimeSpan.FromMilliseconds(1400), () => { _highlightTimer?.Stop(); _highlight = null; Raise(nameof(Highlight)); PageChanged?.Invoke(); });
        _highlightTimer.Start();
        var located = new UiText("ink.audio.located", page + 1, KindText(current.Kind), Clock(current.MediaTimeMs));
        SetMessage(located.Key, located.Arguments);
        SnapNoticeLine = located;
    }

    /// <summary>The text box header's 「▶ 音訊」 (test_notes NavigateFromTextItem).</summary>
    public void NavigateFromText(Guid textId)
    {
        var anchor = _session?.Anchors?.FirstOrDefault(a => a.TextItemId == textId && a.AnchorStatus == "active");
        if (anchor is null || _session is null || anchor.DocumentId != _session.Document.Id) { SetMessage("ink.audio.text_none"); return; }
        _ = NavigateToRecordingAsync(anchor.RecordingId, LinkedAudioAnchorKind.Text, anchor.AnchorId);
    }

    /// <summary>Ctrl + right-click on a stroke (test_notes InkSurface_PreviewMouseDown): its recording, if one has it.</summary>
    public async Task<bool> NavigateFromInkAsync(double x, double y)
    {
        if (_session is null) return false;
        var stroke = _session.Ink(_page).LastOrDefault(i => InkOutline.Hits(i, x, y, 16));
        if (stroke is null) return false;
        var pageId = _session.Page(_page).Id;
        if (!_timelineOpen) { TimelineOpen = true; await RefreshLibraryAsync(); }
        // the recording being played first, then the others (never a guess by file name or closest time)
        var ordered = _library.Where(e => e.Entry.IsValid).OrderByDescending(e => e.Entry.RecordingId == _loaded?.RecordingId).ToList();
        foreach (var e in ordered)
        {
            try
            {
                var meta = await Task.Run(() => AudioTimelineSidecarStore.Load(e.Entry.MetadataPath));
                if (meta.DocumentId == _session.Document.Id && meta.InkAnchors.Any(a => a.StrokeId == stroke.Id && a.PageId == pageId))
                {
                    await NavigateToRecordingAsync(meta.RecordingId, LinkedAudioAnchorKind.Ink, stroke.Id);
                    SetMessage("ink.audio.ink_found");
                    return true;
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or JsonException) { SetTimelineStatus(new("ink.audio.recheck_failed", ErrorLabel(ex))); }
        }
        // S4.6d2: the stroke's recording is in the recycle bin: say so instead of 「沒有錄音」
        foreach (var e in _recycledLibrary)
        {
            try
            {
                var meta = await Task.Run(() => AudioTimelineSidecarStore.Load(e.Entry.MetadataPath));
                if (meta.DocumentId == _session.Document.Id && meta.InkAnchors.Any(a => a.StrokeId == stroke.Id && a.PageId == pageId))
                {
                    SetTimelineStatus(new("ink.audio.recycled"));
                    SetMessage("ink.audio.recycled");
                    return true;
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or JsonException) { SetTimelineStatus(new("ink.audio.recheck_failed", ErrorLabel(ex))); }
        }
        SetMessage("ink.audio.ink_none");
        return false;
    }

    private async Task NavigateToRecordingAsync(Guid recording, LinkedAudioAnchorKind kind, Guid id)
    {
        if (_session is null) return;
        if (!_timelineOpen) { TimelineOpen = true; await RefreshLibraryAsync(); }
        if (_audioReady && _unified?.RecordingId == recording)
        {
            if (_unified.Find(kind, id) is { } match) NavigateToLinked(match);
            return;
        }
        int index = _library.ToList().FindIndex(e => e.Entry.IsValid && e.Entry.RecordingId == recording);
        if (index < 0) { await RefreshLibraryAsync(); index = _library.ToList().FindIndex(e => e.Entry.IsValid && e.Entry.RecordingId == recording); }
        if (index < 0 && _recycledLibrary.Any(e => e.Entry.RecordingId == recording))
        {
            SetTimelineStatus(new("ink.audio.recycled"));
            SetMessage("ink.audio.recycled");
            return;
        }
        if (index < 0) { SetTimelineStatus(new("ink.audio.not_found")); SetMessage("ink.audio.not_found"); return; }
        _pendingNavigation = (recording, kind, id);
        _sessionIndex = index;
        Raise(nameof(SessionIndex));
        await OpenSelectionAsync();
    }

    /// <summary>The waveform's keys while it has focus (test_notes AudioTimelineShortcutPolicy). True when used.</summary>
    public bool WaveKey(AudioTimelineKey key, bool control, bool shift, bool alt)
    {
        if (!_audioReady) return false;
        var action = AudioTimelineShortcutPolicy.Resolve(key, control, shift, alt);
        switch (action)
        {
            case AudioTimelineShortcutAction.None: return false;
            case AudioTimelineShortcutAction.TogglePlayback: _ = _playing ? PauseAsync() : PlayAsync(); break;
            case AudioTimelineShortcutAction.BackFiveSeconds: RequestSeek(_position - 5000, "keyboard"); break;
            case AudioTimelineShortcutAction.ForwardFiveSeconds: RequestSeek(_position + 5000, "keyboard"); break;
            case AudioTimelineShortcutAction.BackOneSecond: RequestSeek(_position - 1000, "keyboard"); break;
            case AudioTimelineShortcutAction.ForwardOneSecond: RequestSeek(_position + 1000, "keyboard"); break;
            case AudioTimelineShortcutAction.PreviousAnchor: NavigateRelative(previous: true); break;
            case AudioTimelineShortcutAction.NextAnchor: NavigateRelative(previous: false); break;
            case AudioTimelineShortcutAction.Start: RequestSeek(0, "keyboard"); break;
            case AudioTimelineShortcutAction.End: RequestSeek(_duration, "keyboard"); break;
            case AudioTimelineShortcutAction.ToggleAnchorSnap:
                AnchorSnap = !AnchorSnap;
                SnapNoticeLine = new(AnchorSnap ? "ink.audio.snap.on" : "ink.audio.snap.off");
                break;
        }
        return true;
    }

    // ------------------------------------------------------------------ 筆跡跟著播放
    private void UpdateReplay()
    {
        if (!_replay || _progress is null || _session is null) { if (_replayFrame is not null) { _replayFrame = null; PageChanged?.Invoke(); } return; }
        var frame = _progress.FrameAt(_position);
        if (frame.PageId != Guid.Empty)
        {
            int page = _session.IndexOf(frame.PageId);
            if (page >= 0 && page != _page) GoTo(page);
        }
        var shown = frame.PageId == Guid.Empty || (CurrentPage?.Id == frame.PageId)
            ? frame.VisibleInk.Select(i => new ReplayInk(i.Cue.Ink, i.VisibleSamples)).ToList()
            : [];
        if (_replayFrame is not null && _replayFrame.SequenceEqual(shown)) return;
        _replayFrame = shown;
        Raise(nameof(ReplayFrame));
        PageChanged?.Invoke();
    }

    private void ClearRecordingExportReminder()
    {
        if (_messageText?.Key == "ink.audio.export_wait") SetMessageText("");
        if (_exchangeReportKey == "ink.audio.export_wait") SetExchangeReport();
    }

    private void DisposeAudio()
    {
        _openGeneration++;
        _recordTimer?.Stop();
        _playTimer?.Stop();
        _take?.Dispose();
        _take = null;
        ClearRecordingExportReminder();
        _player?.Dispose();
        _player = null;
    }
}
