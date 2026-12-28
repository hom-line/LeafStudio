using System.Security.Cryptography;
using System.Text.Json;

namespace TestNotes.DocumentCore;

/// <summary>ON-I2-A audio sidecar is test_notes's original format; NOT OneNote's proprietary recording format.
/// The WAV and a SHA-256 manifest live separately from the .tnote. Synchronization playback is a later gate.</summary>
public sealed class AudioTimelineRecording
{
    public int FormatVersion { get; set; } = 1;
    public Guid RecordingId { get; set; } = Guid.NewGuid();
    public Guid DocumentId { get; set; }
    public DateTimeOffset StartedUtc { get; set; }
    public long DurationMilliseconds { get; set; }
    public long PausedMilliseconds { get; set; }
    public int SampleRate { get; set; } = 16000;
    public int Channels { get; set; } = 1;
    public int BitsPerSample { get; set; } = 16;
    public string AudioSha256 { get; set; } = "";
    public List<AudioInkAnchor> InkAnchors { get; set; } = new();
}

public sealed class AudioInkAnchor
{
    public Guid StrokeId { get; set; }
    public Guid PageId { get; set; }
    public long OffsetMilliseconds { get; set; }
}

/// <summary>Strictly monotonic, pause-excluding capture clock. No user file, microphone or wall-clock dependencies.</summary>
public sealed class AudioTimelineClock
{
    private enum Status { Ready, Recording, Paused, Stopped }
    private Status _state;
    private long _previousAt, _activeMs, _pausedMs;
    private readonly HashSet<Guid> _strokes = new();
    public AudioTimelineRecording Session { get; }
    public bool IsRecording => _state == Status.Recording;
    public bool IsPaused => _state == Status.Paused;
    public AudioTimelineClock(Guid documentId, Guid sessionId, DateTimeOffset startedUtc)
    {
        if (documentId == Guid.Empty || sessionId == Guid.Empty || startedUtc == default)
            throw new ArgumentException("Invalid audio identity/time.");
        Session = new() { DocumentId = documentId, RecordingId = sessionId, StartedUtc = startedUtc };
    }
    public void Start(long monotonicMilliseconds)
    {
        if (_state != Status.Ready || monotonicMilliseconds < 0) throw new InvalidOperationException("Cannot start timeline.");
        _previousAt = monotonicMilliseconds; _state = Status.Recording;
    }
    private void Advance(long now)
    {
        if (now < _previousAt) throw new InvalidDataException("Non-monotonic audio clock.");
        long delta = checked(now - _previousAt);
        if (_state == Status.Recording) _activeMs = checked(_activeMs + delta);
        else if (_state == Status.Paused) _pausedMs = checked(_pausedMs + delta);
        _previousAt = now;
    }
    public long ActiveDuration(long now)
    {
        if (_state == Status.Ready) return 0;
        Advance(now);
        return _activeMs;
    }
    public void Pause(long now)
    {
        if (_state != Status.Recording) throw new InvalidOperationException("Not currently recording.");
        Advance(now); _state = Status.Paused;
    }
    public void Resume(long now)
    {
        if (_state != Status.Paused) throw new InvalidOperationException("Not paused.");
        Advance(now); _state = Status.Recording;
    }
    public bool AddStroke(Guid pageId, Guid strokeId, long now)
    {
        if (pageId == Guid.Empty || strokeId == Guid.Empty) throw new InvalidDataException("Invalid audio ink identity.");
        if (_state != Status.Recording) return false;
        Advance(now);
        if (!_strokes.Add(strokeId)) return false;
        Session.InkAnchors.Add(new AudioInkAnchor { StrokeId=strokeId, PageId=pageId, OffsetMilliseconds=_activeMs });
        return true;
    }
    public void Stop(long now)
    {
        if (_state is not (Status.Recording or Status.Paused)) throw new InvalidOperationException("Audio not active.");
        Advance(now); _state = Status.Stopped;
        Session.DurationMilliseconds = _activeMs;
        Session.PausedMilliseconds = _pausedMs;
    }
}

public static class AudioTimelineSidecarStore
{
    // 90 minutes of 16-kHz, mono, 16-bit PCM fits within 192 MiB.
    // This limit is intentionally finite; it does NOT imply RF64 or >4 GiB support.
    public const long MaxWaveBytes = 192L * 1024 * 1024;
    public const long MaxDurationMilliseconds = 90L * 60 * 1000;
    public static string DefaultDirectory(Guid documentId) => Path.Combine(
        AppDataRoots.Local,
        "test_notes", "audio", documentId.ToString("N"));

    public static void Validate(AudioTimelineRecording recording)
    {
        if (recording is null || recording.FormatVersion != 1 || recording.DocumentId == Guid.Empty ||
            recording.RecordingId == Guid.Empty || recording.StartedUtc == default ||
            recording.DurationMilliseconds < 0 || recording.DurationMilliseconds > MaxDurationMilliseconds ||
            recording.PausedMilliseconds < 0 || recording.PausedMilliseconds > MaxDurationMilliseconds ||
            recording.SampleRate != 16000 || recording.Channels != 1 || recording.BitsPerSample != 16 ||
            recording.InkAnchors is null || recording.InkAnchors.Count > 250_000)
            throw new InvalidDataException("Invalid audio metadata.");
        bool hasDigest = !string.IsNullOrEmpty(recording.AudioSha256);
        if (hasDigest && (recording.AudioSha256!.Length != 64 ||
            !recording.AudioSha256.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')))
            throw new InvalidDataException("Invalid audio hash.");
        var strokes = new HashSet<Guid>();
        long previous = -1;
        foreach (var anchor in recording.InkAnchors)
        {
            if (anchor is null || anchor.PageId == Guid.Empty || anchor.StrokeId == Guid.Empty ||
                !strokes.Add(anchor.StrokeId) || anchor.OffsetMilliseconds < previous ||
                anchor.OffsetMilliseconds > recording.DurationMilliseconds)
                throw new InvalidDataException("Invalid audio ink anchors.");
            previous = anchor.OffsetMilliseconds;
        }
    }
    /// <summary>Stream-parse bounded RIFF PCM. No full WAV byte-array allocation.
    /// This is the original 16kHz/mono/16-bit audio sidecar format.</summary>
    public static long ValidateWave(string filename)
    {
        using var fs = new FileStream(filename, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 64 * 1024, options: FileOptions.SequentialScan);
        if (fs.Length < 44 || fs.Length > MaxWaveBytes)
            throw new InvalidDataException("Audio WAV length exceeds supported bounds.");
        using var rd = new BinaryReader(fs, System.Text.Encoding.ASCII, leaveOpen: true);
        if (!rd.ReadBytes(4).AsSpan().SequenceEqual("RIFF"u8))
            throw new InvalidDataException("Missing RIFF header.");
        uint declared = rd.ReadUInt32();
        if (!rd.ReadBytes(4).AsSpan().SequenceEqual("WAVE"u8) ||
            declared < 36 || (long)declared + 8 > fs.Length)
            throw new InvalidDataException("Invalid RIFF/WAVE length.");
        long riffEnd = (long)declared + 8;
        bool hasFmt = false, hasData = false;
        long dataLength = 0;
        while (fs.Position + 8 <= riffEnd)
        {
            byte[] tag = rd.ReadBytes(4);
            uint size = rd.ReadUInt32();
            long chunkEnd = checked(fs.Position + size);
            long paddedEnd = checked(chunkEnd + (size & 1));
            if (chunkEnd > riffEnd || paddedEnd > riffEnd)
                throw new InvalidDataException("Malformed WAV chunk length.");
            if (tag.AsSpan().SequenceEqual("fmt "u8))
            {
                if (hasFmt || size < 16) throw new InvalidDataException("Invalid duplicate/short WAV fmt.");
                hasFmt = true;
                ushort format = rd.ReadUInt16();
                ushort channels = rd.ReadUInt16();
                uint rate = rd.ReadUInt32();
                uint bytesPerSecond = rd.ReadUInt32();
                ushort alignment = rd.ReadUInt16();
                ushort bits = rd.ReadUInt16();
                if (format != 1 || channels != 1 || rate != 16000 ||
                    bytesPerSecond != 32000 || alignment != 2 || bits != 16)
                    throw new InvalidDataException("Expected 16-kHz mono 16-bit PCM wave file.");
            }
            else if (tag.AsSpan().SequenceEqual("data"u8))
            {
                if (hasData) throw new InvalidDataException("Duplicate WAV data chunk.");
                hasData = true;
                dataLength = size;
            }
            fs.Position = paddedEnd;
        }
        if (!hasFmt || !hasData || dataLength <= 0 || (dataLength & 1) != 0 ||
            fs.Position != riffEnd)
            throw new InvalidDataException("Incomplete WAV PCM payload.");
        // 32 bytes per millisecond, exactly 16 frames per millisecond.
        long duration = dataLength / 32;
        if (duration < 1 || duration > MaxDurationMilliseconds)
            throw new InvalidDataException("WAV audio duration exceeds supported range.");
        return duration;
    }
    private static string FileDigest(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 64 * 1024, options: FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
    /// <summary>Publish a validated WAV + JSON sidecar without replacing any existing .tnote or audio file.</summary>
    public static string Publish(AudioTimelineRecording session, string candidateWave, string directory)
    {
        ArgumentNullException.ThrowIfNull(session);
        long audioMs = ValidateWave(candidateWave);
        if (audioMs < 1 || audioMs > MaxDurationMilliseconds) throw new InvalidDataException("Invalid audio duration.");
        // Clock and physical stream duration may differ due to native capture buffering; enforce a bounded drift.
        if (Math.Abs(audioMs-session.DurationMilliseconds)>5000)
            throw new InvalidDataException("Recording duration differs from captured audio.");
        session.AudioSha256=FileDigest(candidateWave);
        Validate(session);
        Directory.CreateDirectory(directory);
        var name=session.RecordingId.ToString("N");
        string wave=Path.Combine(directory,name+".wav");
        string meta=Path.Combine(directory,name+".json");
        if (File.Exists(wave) || File.Exists(meta)) throw new IOException("Existing audio session is immutable.");
        string temporary=Path.Combine(directory,"."+name+"."+Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            // Copy to staging under the target directory; never rename the original .tnote.
            using (var read=File.OpenRead(candidateWave))
            using (var write=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            { read.CopyTo(write); write.Flush(true); }
            if (!FileDigest(temporary).Equals(
                session.AudioSha256,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Audio bytes changed during staging.");
            File.Move(temporary,wave);
            try
            {
                // Metadata committed only after WAV is safely staged. Failure rolls back WAV.
                using var output=new FileStream(meta,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                JsonSerializer.Serialize(output,session);
                output.Flush(true);
            }
            catch { if(File.Exists(meta)) File.Delete(meta); if(File.Exists(wave)) File.Delete(wave); throw; }
            return wave;
        }
        finally { if(File.Exists(temporary)) File.Delete(temporary); }
    }
    public static AudioTimelineRecording Load(string metadataFile)
    {
        using var input = new FileStream(metadataFile,FileMode.Open,FileAccess.Read,FileShare.Read);
        if (input.Length>4*1024*1024) throw new InvalidDataException("Oversized audio metadata.");
        var data=JsonSerializer.Deserialize<AudioTimelineRecording>(input) ?? throw new InvalidDataException("Empty audio metadata.");
        Validate(data);
        var wav=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(metadataFile))!,data.RecordingId.ToString("N")+".wav");
        _=ValidateWave(wav);
        string digest=FileDigest(wav);
        if (digest!=data.AudioSha256) throw new InvalidDataException("Audio WAV integrity mismatch.");
        return data;
    }
}
