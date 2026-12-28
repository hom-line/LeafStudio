using System.Text;
using System.Text.Json;

namespace TestNotes.DocumentCore;

/// <summary>R5-D1: observed WPF input event time, NOT hardware pen-sample or audio-device clock time.
/// Captures ordered received points, but points delivered in one batched WPF event share an event timestamp.</summary>
public sealed record InkEventSample(Guid PageId, Guid StrokeId, int SampleIndex,
    double X, double Y, double Pressure, long ActiveMediaMilliseconds);

public sealed class InkEventTraceJournal
{
    private readonly List<InkEventSample> _samples = new();
    private readonly Dictionary<Guid, int> _nextByStroke = new();
    private long _lastTime;
    public Guid DocumentId { get; }
    public Guid RecordingId { get; }
    public int Count => _samples.Count;
    public const int MaxSamples = 250000;
    public InkEventTraceJournal(Guid documentId, Guid recordingId)
    {
        if (documentId == Guid.Empty || recordingId == Guid.Empty) throw new ArgumentException("Invalid trace identity.");
        DocumentId = documentId;
        RecordingId = recordingId;
    }
    public bool Offer(Guid documentId, Guid pageId, Guid strokeId,
        double x, double y, double pressure, bool activelyRecording, long activeMediaMs)
    {
        if (!activelyRecording) return false;
        if (documentId != DocumentId || pageId == Guid.Empty || strokeId == Guid.Empty)
            throw new InvalidDataException("Ink event identity mismatch.");
        if (!double.IsFinite(x) || !double.IsFinite(y) || Math.Abs(x) > 1e7 || Math.Abs(y) > 1e7 ||
            !double.IsFinite(pressure) || pressure < 0 || pressure > 1 ||
            activeMediaMs < _lastTime || activeMediaMs < 0 ||
            activeMediaMs > AudioTimelineSidecarStore.MaxDurationMilliseconds)
            throw new InvalidDataException("Invalid or non-monotonic ink event sample.");
        if (_samples.Count == MaxSamples) throw new InvalidDataException("Ink trace capacity exceeded.");
        int next = _nextByStroke.TryGetValue(strokeId, out int n) ? n : 0;
        _samples.Add(new InkEventSample(pageId, strokeId, next, x, y, pressure, activeMediaMs));
        _nextByStroke[strokeId] = next + 1;
        _lastTime = activeMediaMs;
        return true;
    }
    public IReadOnlyList<InkEventSample> Snapshot() => _samples.ToArray();

    public void RemoveStroke(Guid strokeId)
    {
        _samples.RemoveAll(s => s.StrokeId == strokeId);
        _nextByStroke.Remove(strokeId);
    }

    public void RemapStroke(Guid pendingId, Guid realId)
    {
        if (pendingId == realId) return;
        if (pendingId == Guid.Empty || realId == Guid.Empty || _nextByStroke.ContainsKey(realId))
            throw new InvalidDataException("Cannot remap trace stroke identity.");
        for (int i = 0; i < _samples.Count; i++)
            if (_samples[i].StrokeId == pendingId) _samples[i] = _samples[i] with { StrokeId = realId };
        if (_nextByStroke.Remove(pendingId, out int n)) _nextByStroke[realId] = n;
    }

    public string PublishVerified(AudioTimelineRecording recording, string directory)
    {
        ArgumentNullException.ThrowIfNull(recording);
        AudioTimelineSidecarStore.Validate(recording);
        if (recording.DocumentId != DocumentId || recording.RecordingId != RecordingId ||
            string.IsNullOrWhiteSpace(recording.AudioSha256) ||
            _samples.Any(s => s.ActiveMediaMilliseconds > recording.DurationMilliseconds))
            throw new InvalidDataException("Trace does not match published recording duration/hash.");
        // A trace file cannot be treated as a complete audio sidecar; it is supplementary evidence.
        string jsonName = recording.RecordingId.ToString("N") + ".ink-events.json";
        Directory.CreateDirectory(directory);
        string dst = Path.Combine(directory, jsonName);
        if (File.Exists(dst)) throw new IOException("Trace already published; refusing overwrite.");
        string tmp = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var doc = new InkEventTraceFile(1, DocumentId, RecordingId, recording.AudioSha256,
                "wpf-event-clock-ms; per-input-event, not hardware sample time", _samples.ToArray());
            byte[] encoded = JsonSerializer.SerializeToUtf8Bytes(doc);
            using (var w = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { w.Write(encoded); w.Flush(true); }
            File.Move(tmp, dst);
            return dst;
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}

public sealed record InkEventTraceFile(int FormatVersion, Guid DocumentId, Guid RecordingId,
    string AudioSha256, string ClockSemantics, IReadOnlyList<InkEventSample> Samples);
