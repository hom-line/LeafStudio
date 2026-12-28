extern alias leafcore;

using System.Globalization;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Audio;
using DuplexScanPDF.Notes.UI.Controls;
using leafcore::Leaf.Blocks;
using leafcore::Leaf.Tools;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>S6.19 (A1-A7 A, ADR-0038): audio blocks in the 專案 page's notes. One audio block plays at a time, only when
/// the person presses 播放 (or a time in the text); it plays a hash-checked temporary copy of the artifact through
/// Windows' own player (MCI). Playback stops when another note is opened, the note is closed, the page is left or the
/// window closes. WAV and MP3 play here; M4A and FLAC (and a file the player refuses) open in the system's program.
/// 設為開始／設為結束／清除片段 set the block's clip (start_ms, end_ms), as one 復原 step; nothing is saved until 儲存.</summary>
public sealed partial class ProjectsViewModel
{
    /// <summary>How often the position is read while playing.</summary>
    public static readonly TimeSpan AudioPollInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>The speeds offered (A5 A: 0.5–2×).</summary>
    public static readonly IReadOnlyList<double> AudioSpeeds = [0.5, 0.75, 1, 1.25, 1.5, 2];

    /// <summary>The formats Windows' player plays here (A2 A); the others open in the system's program.</summary>
    public static readonly IReadOnlySet<string> PlayableAudio = new HashSet<string>(StringComparer.Ordinal) { "wav", "mp3" };

    private IAudioPlayer? _player;
    private UiTimer? _audioTimer;
    private bool _audioTicking;
    private int _audioRun;

    /// <summary>The player and clock (tests give a fake; the real one is Windows' MCI).</summary>
    public IAudioDevices AudioDevices { get; set; } = new MciAudioDevices();

    /// <summary>Raised on the UI thread when the playing position or state changed (the page moves the slider; the rows
    /// are not built again).</summary>
    public event Action? AudioChanged;

    /// <summary>The block (by ID) whose file is open in the player, or null.</summary>
    public Guid? AudioBlock { get; private set; }
    public bool AudioPlaying { get; private set; }
    public long AudioPosition { get; private set; }
    public long AudioLength { get; private set; }
    public double AudioSpeed { get; private set; } = 1;
    /// <summary>The open player can change the speed.</summary>
    public bool AudioSpeedWorks => _player?.SupportsSpeed == true;

    /// <summary>The index of the block open in the player, or -1.</summary>
    public int AudioIndex => AudioBlock is { } id ? NoteBlocks.FindIndex(b => b.Original?.Id == id) : -1;

    /// <summary>播放: block <paramref name="index"/> plays (from its clip's start the first time); another one playing stops first.</summary>
    public Task PlayAudio(int index) => PlayAudioAt(index, null);

    /// <summary>A time written in the text (A6 A): the note's first audio block plays from <paramref name="milliseconds"/>.</summary>
    public Task JumpToTime(long milliseconds)
    {
        int first = NoteBlocks.FindIndex(b => b.Kind == "audio" && b.Original is { IsUnknown: false });
        if (first < 0) return Say("projects.audio.none");
        return PlayAudioAt(first, milliseconds);
    }

    private async Task PlayAudioAt(int index, long? from)
    {
        if (_service is not { } s || index < 0 || index >= NoteBlocks.Count || NoteBlocks[index] is not { Kind: "audio", Original: { IsUnknown: false } block } row) return;
        if (!row.AudioPlayable)
        {
            // A2 A: M4A, FLAC, or a file the player refused: the system's program
            await OpenBlockArtifact(index);
            return;
        }
        int run = ++_audioRun;
        try
        {
            if (AudioBlock != block.Id || _player is null)
            {
                StopAudio();
                run = ++_audioRun;
                if (ArtifactOf(block) is not { } id) return;
                var path = await Call(() => s.OpenArtifact(id));
                if (path is null || run != _audioRun || OpenNote is null) { Notify(); return; }
                var player = AudioDevices.NewPlayer();
                long length;
                try { length = await player.OpenAsync(path); }
                catch
                {
                    player.Dispose();
                    throw;
                }
                if (run != _audioRun) { player.Dispose(); return; }
                _player = player;
                AudioBlock = block.Id;
                AudioLength = length;
                AudioPosition = 0;
                if (AudioSpeed != 1 && player.SupportsSpeed && !await player.SetSpeedAsync(AudioSpeed)) AudioSpeed = 1;
                if (from is null && AudioText.Clip(block).Start is { } start && start > 0)
                {
                    await player.SeekAsync(start);
                    AudioPosition = start;
                }
            }
            if (_player is not { } p || run != _audioRun) return;
            if (from is { } at)
            {
                await p.SeekAsync(at);
                AudioPosition = at;
            }
            else if (AudioText.Clip(block) is { End: { } end } clip && AudioPosition >= end - 50)
            {
                // at the clip's end: 播放 starts the clip again
                long again = clip.Start ?? 0;
                await p.SeekAsync(again);
                AudioPosition = again;
            }
            await p.PlayAsync();
            if (run != _audioRun) return;
            AudioPlaying = true;
            StartAudioTimer();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException or TimeoutException)
        {
            Diagnostics.Record(e);
            StopAudio();
            row.AudioPlayable = false;
            row.AudioError = _t("projects.audio.cannot_play");
            SetMessage(_t("projects.audio.cannot_play"));
            NoteStructure++;
            Notify();
        }
        AudioChanged?.Invoke();
    }

    /// <summary>暫停.</summary>
    public async Task PauseAudio()
    {
        if (_player is not { } p) return;
        int run = _audioRun;
        try
        {
            await p.PauseAsync();
            var status = await p.StatusAsync();
            if (run != _audioRun) return;
            AudioPosition = status.PositionMilliseconds;
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or TimeoutException) { Diagnostics.Record(e); }
        AudioPlaying = false;
        StopAudioTimer();
        AudioChanged?.Invoke();
    }

    /// <summary>The slider: block <paramref name="index"/>'s file goes to <paramref name="milliseconds"/> (playing on when it
    /// was playing). Only the block open in the player moves.</summary>
    public async Task SeekAudio(int index, long milliseconds)
    {
        if (_player is not { } p || index != AudioIndex) return;
        long to = Math.Clamp(milliseconds, 0, Math.Max(0, AudioLength));
        try { await p.SeekAsync(to); }
        catch (Exception e) when (e is IOException or InvalidOperationException or TimeoutException) { Diagnostics.Record(e); return; }
        AudioPosition = to;
        AudioChanged?.Invoke();
    }

    /// <summary>速度 (A5 A: 0.5–2×); kept for the next file. A player that cannot change it says so.</summary>
    public async Task SetAudioSpeed(double ratio)
    {
        if (!AudioSpeeds.Contains(ratio)) return;
        AudioSpeed = ratio;
        if (_player is { } p)
        {
            bool took = false;
            try { took = p.SupportsSpeed && await p.SetSpeedAsync(ratio); }
            catch (Exception e) when (e is IOException or InvalidOperationException or TimeoutException) { Diagnostics.Record(e); }
            if (!took && ratio != 1)
            {
                AudioSpeed = 1;
                await Say("projects.audio.no_speed");
            }
        }
        AudioChanged?.Invoke();
    }

    /// <summary>Stops playback and closes the player (another note, closing the note, leaving the page, closing the window).</summary>
    public void StopAudio()
    {
        _audioRun++;
        StopAudioTimer();
        var p = _player;
        _player = null;
        bool had = p is not null || AudioBlock is not null;
        AudioBlock = null;
        AudioPlaying = false;
        AudioPosition = 0;
        AudioLength = 0;
        if (p is not null)
        {
            // MCI's own thread: closing never waits on the UI thread
            _ = Task.Run(async () =>
            {
                try { await p.StopAsync(); }
                catch (Exception e) when (e is IOException or InvalidOperationException or TimeoutException) { Diagnostics.Record(e); }
                finally { p.Dispose(); }
            });
        }
        if (had) AudioChanged?.Invoke();
    }

    private void StartAudioTimer()
    {
        _audioTimer ??= new UiTimer(AudioPollInterval, () => _ = AudioTick());
        if (!_audioTimer.IsEnabled) _audioTimer.Start();
    }

    private void StopAudioTimer() => _audioTimer?.Stop();

    /// <summary>One read of the position: a removed block stops; the clip's end pauses.</summary>
    public async Task AudioTick()
    {
        if (_player is not { } p || _audioTicking) return;
        if (AudioIndex < 0) { StopAudio(); return; }
        _audioTicking = true;
        int run = _audioRun;
        try
        {
            var status = await p.StatusAsync();
            if (run != _audioRun) return;
            AudioPosition = status.PositionMilliseconds;
            AudioPlaying = status.Playing;
            int i = AudioIndex;
            if (AudioPlaying && i >= 0 && NoteBlocks[i].Original is { } block && AudioText.Clip(block).End is { } end && AudioPosition >= end)
            {
                await p.PauseAsync();
                if (run != _audioRun) return;
                await p.SeekAsync(end);
                AudioPosition = end;
                AudioPlaying = false;
            }
            if (!AudioPlaying) StopAudioTimer();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or TimeoutException)
        {
            Diagnostics.Record(e);
            AudioPlaying = false;
            StopAudioTimer();
        }
        finally { _audioTicking = false; }
        AudioChanged?.Invoke();
    }

    // ------------------------------------------------------------------ the clip (A6 A)

    /// <summary>設為開始: the clip starts where block <paramref name="index"/> is playing (or paused). An end before it is cleared.</summary>
    public void SetClipStart(int index) => ClipEdit(index, (start, end, at) => (at, end is { } e && e <= at ? null : end));

    /// <summary>設為結束: the clip ends where the block is; a start after it is cleared.</summary>
    public void SetClipEnd(int index) => ClipEdit(index, (start, end, at) => (start is { } s && s >= at ? null : start, at <= 0 ? null : at));

    /// <summary>清除片段: the whole file again.</summary>
    public void ClearClip(int index) => ClipEdit(index, (_, _, _) => (null, null), needsPlayer: false);

    private void ClipEdit(int index, Func<long?, long?, long, (long? Start, long? End)> change, bool needsPlayer = true)
    {
        if (!NoteEditable || index < 0 || index >= NoteBlocks.Count || NoteBlocks[index] is not { Kind: "audio", Original: { IsUnknown: false } block } row) return;
        if (needsPlayer && index != AudioIndex) { _ = Say("projects.audio.play_first"); return; }
        var (start, end) = AudioText.Clip(block);
        var (s, e) = change(start, end, AudioPosition);
        if (s == start && e == end) return;
        var edited = EditBlock.From(NoteEditing.WithClip(block, s, e));
        CopyAudioFacts(edited, row);
        Structural(() => NoteBlocks[index] = edited);
        AudioChanged?.Invoke();
    }

    private static void CopyAudioFacts(EditBlock to, EditBlock from)
    {
        to.AudioLabel = from.AudioLabel;
        to.AudioLengthMs = from.AudioLengthMs;
        to.AudioPlayable = from.AudioPlayable;
        to.AudioError = from.AudioError;
    }

    /// <summary>Reads an audio block's file facts (name, format, length) off the UI thread.</summary>
    private async Task LoadAudio(EditBlock b)
    {
        if (_service is not { } s || b.Original is not { IsUnknown: false } block) return;
        var r = await Task.Run(() => s.Notes.AudioInfo(block));
        if (r.Ok)
        {
            b.AudioLabel = AudioText.Label(r.Value.Artifact.FileName, r.Value.Facts.DurationMs);
            b.AudioLengthMs = r.Value.Facts.DurationMs;
            b.AudioPlayable = PlayableAudio.Contains(r.Value.Facts.Format);
            b.AudioError = null;
        }
        else
        {
            b.AudioLabel = null;
            b.AudioPlayable = false;
            b.AudioError = _t("projects.audio.missing");
        }
        NoteEdited?.Invoke();
        AudioChanged?.Invoke();
    }

    /// <summary>What the audio block says: 〔音訊：檔名，長度 12:34，片段 1:00～2:30〕, or why it cannot be read.</summary>
    public static string AudioLine(EditBlock b) => b.Original is { IsUnknown: false } o ? AudioText.Line(o, b.AudioLabel) : "";

    /// <summary>The times written in a paragraph that jump to the audio (A6 A).</summary>
    public static IReadOnlyList<AudioStamp> TimesIn(EditBlock b) => b.Kind == "paragraph" && b.Editable ? AudioText.Stamps(b.Text) : [];

    /// <summary>The note has an audio block (the times in its text become buttons).</summary>
    public bool HasAudio => NoteBlocks.Any(b => b.Kind == "audio" && b.Original is { IsUnknown: false });

    public static string Clock(long ms) => AudioText.Clock(ms);

    internal static string SpeedText(double ratio) => ratio.ToString("0.##", CultureInfo.InvariantCulture) + "×";
}
