using System.Globalization;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.Audio;

/// <summary>A published take: the WAV, its sidecar, the text captures still to commit to the note and what the ink
/// event trace did (test_notes' StopRecording result).</summary>
public sealed record AudioTakeResult(AudioTimelineRecording Recording, string WavePath, IReadOnlyList<PendingTextAudioCapture> TextCaptures,
    int TraceSamples, string? TraceProblem, int OfferedStrokes, int PausedStrokes);

/// <summary>S4.6d1: one recording while the editor is open — test_notes LocalAudioTimelineWindow's logic without its
/// window. The clock is test_notes' AudioTimelineClock (pause excluded), strokes are anchored when they end while
/// recording (OfferStroke), a text box gets its time on its first real edit while recording (AudioTextCaptureJournal),
/// pen points are traced as event arrivals (InkEventTraceJournal). Stop writes the WAV through a staging file into
/// Leaf's own folder (D231 A) with test_notes' AudioTimelineSidecarStore.Publish (never replaces anything).</summary>
public sealed class AudioTake : IDisposable
{
    /// <summary>test_notes: one take stops at 10 minutes.</summary>
    public const long MaxActiveMilliseconds = 600_000;

    private readonly IAudioDevices _devices;
    private IAudioRecorder? _recorder;
    private AudioTimelineClock? _clock;
    private AudioTextCaptureJournal? _text;
    private InkEventTraceJournal? _trace;
    private Guid _traceStroke, _tracePage;
    private bool _stopping;

    public AudioTake(Guid documentId, IAudioDevices devices)
    {
        if (documentId == Guid.Empty) throw new ArgumentException("Invalid document ID.");
        DocumentId = documentId;
        _devices = devices;
    }

    public Guid DocumentId { get; }
    public bool IsActive => _recorder is not null;
    public bool IsRecording => _clock?.IsRecording == true && _recorder is not null;
    public bool IsPaused => _clock?.IsPaused == true && _recorder is not null;
    public int InkAnchors => _clock?.Session.InkAnchors.Count ?? 0;
    public int TextCaptures => _text?.Count ?? 0;
    public int OfferedStrokes { get; private set; }
    public int PausedStrokes { get; private set; }

    private long Now => _devices.NowMilliseconds();

    /// <summary>Time recorded so far (pauses excluded).</summary>
    public long Elapsed => _clock is null || _recorder is null ? 0 : _clock.ActiveDuration(Now);

    /// <summary>開始錄音 (only after the user's click).</summary>
    public async Task StartAsync()
    {
        if (_recorder is not null) throw new InvalidOperationException("已有錄音進行中。");
        var recorder = _devices.NewRecorder();
        AudioLog.Write("start: document " + DocumentId.ToString("N"));
        try { await recorder.StartAsync(); }
        catch (Exception ex) { AudioLog.Write("start FAILED: " + ex.GetType().Name + ": " + ex.Message); recorder.Dispose(); throw; }
        _recorder = recorder;
        _clock = new AudioTimelineClock(DocumentId, Guid.NewGuid(), DateTimeOffset.UtcNow);
        _text = new AudioTextCaptureJournal(DocumentId, _clock.Session.RecordingId);
        _trace = new InkEventTraceJournal(DocumentId, _clock.Session.RecordingId);
        _traceStroke = _tracePage = Guid.Empty;
        OfferedStrokes = PausedStrokes = 0;
        _clock.Start(Now);
    }

    public async Task PauseAsync()
    {
        if (_recorder is null || _clock is null || !_clock.IsRecording) return;
        await _recorder.PauseAsync();
        _clock.Pause(Now);
    }

    public async Task ResumeAsync()
    {
        if (_recorder is null || _clock is null || !_clock.IsPaused) return;
        await _recorder.ResumeAsync();
        _clock.Resume(Now);
    }

    /// <summary>A stroke ended (test_notes OfferStroke): anchored while recording, counted while paused. True when anchored.</summary>
    public bool OfferStroke(Guid pageId, Guid strokeId)
    {
        if (_recorder is null || _clock is null) return false;
        OfferedStrokes++;
        if (!_clock.IsRecording)
        {
            if (_clock.IsPaused) PausedStrokes++;
            return false;
        }
        return _clock.AddStroke(pageId, strokeId, Now);
    }

    /// <summary>A text box really changed (test_notes OfferTextCapture): its first edit while recording gets the time.</summary>
    public bool OfferText(Guid pageId, Guid textId, string? text)
    {
        if (_recorder is null || _clock is null || _text is null || !_clock.IsRecording) return false;
        return _text.Offer(DocumentId, pageId, textId, text, isRecording: true, mediaTimeMs: _clock.ActiveDuration(Now));
    }

    // R5-D1: pen event arrival times, not the pen's own sample times
    public void BeginTrace(Guid pageId)
    {
        if (_trace is null || _clock?.IsRecording != true || pageId == Guid.Empty) return;
        if (_traceStroke != Guid.Empty) _trace.RemoveStroke(_traceStroke);
        _tracePage = pageId;
        _traceStroke = Guid.NewGuid();
    }

    public void TraceSample(Guid pageId, double x, double y, double pressure)
    {
        if (_trace is null || _clock?.IsRecording != true || _traceStroke == Guid.Empty || _tracePage != pageId) return;
        try { _trace.Offer(DocumentId, pageId, _traceStroke, x, y, pressure, true, _clock.ActiveDuration(Now)); }
        catch (InvalidDataException) { /* an invalid sample is dropped; drawing is never interrupted */ }
    }

    public void FinishTrace(Guid pageId, Guid strokeId)
    {
        if (_trace is null || _traceStroke == Guid.Empty) return;
        if (_tracePage == pageId && strokeId != Guid.Empty) _trace.RemapStroke(_traceStroke, strokeId);
        else _trace.RemoveStroke(_traceStroke);
        _traceStroke = _tracePage = Guid.Empty;
    }

    /// <summary>停止並安全儲存: writes the WAV and its sidecar into <paramref name="directory"/>. The take is over
    /// whatever happens. A WAV that test_notes' check refuses (D235 A, M32: e.g. the captured sound is more than 5 s
    /// shorter than the clock) is not thrown away: it is moved into <paramref name="keepDirectory"/> (outside the
    /// recordings, never listed or played) and <see cref="AudioNotVerifiedException"/> names it. Other failures leave
    /// no WAV behind, as in test_notes.</summary>
    public async Task<AudioTakeResult> StopAsync(string directory, string? keepDirectory = null)
    {
        if (_recorder is null || _clock is null || _stopping) throw new InvalidOperationException("No active recording.");
        _stopping = true;
        var recorder = _recorder;
        var clock = _clock;
        var text = _text!;
        var trace = _trace!;
        Guid pending = _traceStroke;
        string staging = Path.Combine(directory, ".capture-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            clock.Stop(Now);
            Directory.CreateDirectory(directory);
            AudioLog.Write($"stop: clock {clock.Session.DurationMilliseconds} ms, paused {clock.Session.PausedMilliseconds} ms, {clock.Session.InkAnchors.Count} ink anchors, staging {staging}");
            await recorder.StopToAsync(staging);
            AudioLog.Write("recorder stopped: staging " + AudioLog.Size(staging));
            var session = clock.Session;
            string wave;
            try { wave = await Task.Run(() => AudioTimelineSidecarStore.Publish(session, staging, directory)); }
            catch (InvalidDataException ex) when (keepDirectory is not null && File.Exists(staging))
            {
                // D235 A: the user's recording stays; the 5-second check itself is unchanged
                Directory.CreateDirectory(keepDirectory);
                string kept = Path.Combine(keepDirectory, DateTimeOffset.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)
                    + "_" + session.RecordingId.ToString("N") + ".wav");
                File.Move(staging, kept);
                AudioLog.Write("not verified, kept: " + kept + " " + AudioLog.Size(kept) + ": " + ex.Message);
                throw new AudioNotVerifiedException(kept, ex);
            }
            AudioLog.Write("published: " + wave + " " + AudioLog.Size(wave));
            int traced = 0;
            string? traceProblem = null;
            if (trace.Count > 0)
            {
                try
                {
                    if (pending != Guid.Empty) trace.RemoveStroke(pending);
                    await Task.Run(() => trace.PublishVerified(session, Path.Combine(directory, "ink_event_traces_v1")));
                    traced = trace.Count;
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { traceProblem = ex.Message; AudioLog.Write("trace not published: " + ex.Message); }
            }
            return new AudioTakeResult(session, wave, text.Snapshot(), traced, traceProblem, OfferedStrokes, PausedStrokes);
        }
        catch (Exception ex)
        {
            AudioLog.Write("stop FAILED: " + ex.GetType().Name + ": " + ex.Message + " (staging " + AudioLog.Size(staging) + ")");
            throw;
        }
        finally
        {
            recorder.Dispose();
            _recorder = null;
            _text = null;
            _trace = null;
            _traceStroke = _tracePage = Guid.Empty;
            _stopping = false;
            try { if (File.Exists(staging)) File.Delete(staging); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public void Dispose()
    {
        _recorder?.Dispose();
        _recorder = null;
    }
}

/// <summary>One recording the timeline can open: from Leaf's own folder, or test_notes' (read only, D231 A).</summary>
/// <summary><see cref="Name"/>: the name given in 錄音管理 (S4.6d2), or null.</summary>
public sealed record AudioLibraryEntry(AudioSessionCatalogEntry Entry, bool FromTestNotes, string? Name = null);

/// <summary>S4.6d1 (D231 A): a note's recordings from Leaf's folder and test_notes' folder (test_notes'
/// AudioSessionCatalog scans each, hashing every WAV: call it off the UI thread; nothing is written). The same
/// recording in both is listed once (Leaf's).</summary>
public static class AudioLibrary
{
    public static IReadOnlyList<AudioLibraryEntry> Scan(Guid documentId, IEnumerable<Guid> pageIds, string leafDirectory, string testNotesDirectory)
    {
        var pages = pageIds.ToList();
        var list = new List<AudioLibraryEntry>();
        var seen = new HashSet<Guid>();
        foreach (var (dir, legacy) in new[] { (leafDirectory, false), (testNotesDirectory, true) })
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir) || SafeFiles.IsReparsePoint(dir)) continue;
            foreach (var e in AudioSessionCatalog.Scan(documentId, pages, dir))
            {
                if (e.IsValid && !seen.Add(e.RecordingId)) continue;
                list.Add(new AudioLibraryEntry(e, legacy));
            }
        }
        return list;
    }
}

/// <summary>D235 A: the recording failed test_notes' check and was kept (not listed, not played) at <see cref="KeptPath"/>.</summary>
public sealed class AudioNotVerifiedException(string keptPath, Exception inner)
    : IOException("The recording did not pass the check and was kept at " + keptPath + ": " + inner.Message, inner)
{
    public string KeptPath { get; } = keptPath;
}
