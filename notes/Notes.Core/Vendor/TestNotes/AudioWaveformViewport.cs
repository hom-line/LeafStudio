namespace TestNotes.DocumentCore;

/// <summary>ON-I2-D2-A: pure, bounded viewport math over a previously verified PCM peak cache.
/// UI-only mapping. It never opens or edits audio, documents or timing sidecars.</summary>
public sealed class AudioWaveformViewport
{
    public const int MaximumZoom = 8;
    private readonly IReadOnlyList<float> _peaks;
    public long DurationMilliseconds { get; }
    public int Zoom { get; private set; } = 1;
    public long StartMilliseconds { get; private set; }
    public long VisibleMilliseconds => Math.Max(1, (long)Math.Ceiling((double)DurationMilliseconds / Zoom));
    public long MaximumStart => Math.Max(0, DurationMilliseconds - VisibleMilliseconds);
    public long EndMilliseconds => Math.Min(DurationMilliseconds, StartMilliseconds + VisibleMilliseconds);

    public AudioWaveformViewport(IReadOnlyList<float> peaks, long durationMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(peaks);
        if (peaks.Count < 1 || peaks.Count > 65536) throw new ArgumentOutOfRangeException(nameof(peaks));
        if (durationMilliseconds <= 0) throw new ArgumentOutOfRangeException(nameof(durationMilliseconds));
        _peaks = peaks;
        DurationMilliseconds = durationMilliseconds;
    }

    public void ScrollTo(long startMilliseconds) => StartMilliseconds = Math.Clamp(startMilliseconds, 0, MaximumStart);

    public void SetZoom(int zoom, long focusMilliseconds)
    {
        if (zoom < 1 || zoom > MaximumZoom) throw new ArgumentOutOfRangeException(nameof(zoom));
        focusMilliseconds = Math.Clamp(focusMilliseconds, 0, DurationMilliseconds);
        double fraction = Math.Clamp((double)(focusMilliseconds - StartMilliseconds) / VisibleMilliseconds, 0.0, 1.0);
        Zoom = zoom;
        ScrollTo(focusMilliseconds - (long)Math.Round(fraction * VisibleMilliseconds));
    }

    public bool Contains(long timestamp) => timestamp >= StartMilliseconds && timestamp <= EndMilliseconds;

    public bool EnsureVisible(long timestamp)
    {
        timestamp = Math.Clamp(timestamp, 0, DurationMilliseconds);
        if (Contains(timestamp)) return false;
        ScrollTo(timestamp < StartMilliseconds ? timestamp : timestamp - VisibleMilliseconds / 2);
        return true;
    }

    public long TimeFromPixel(double x, double width)
    {
        if (double.IsNaN(x) || double.IsInfinity(x) || double.IsNaN(width) || double.IsInfinity(width) || width <= 0)
            throw new ArgumentOutOfRangeException(nameof(width));
        double fraction = Math.Clamp(x / width, 0.0, 1.0);
        return Math.Clamp(StartMilliseconds + (long)Math.Round(fraction * VisibleMilliseconds), 0, DurationMilliseconds);
    }

    public double PixelFromTime(long time, double width)
    {
        if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0)
            throw new ArgumentOutOfRangeException(nameof(width));
        return (double)(time - StartMilliseconds) / VisibleMilliseconds * width;
    }

    /// <summary>Peak-preserving rebinning: each viewport pixel bucket gets maximum source peak,
    /// never an average that could hide a transient. At most 512 display columns are used by the UI.</summary>
    public float[] SamplePeaks(int columns)
    {
        if (columns < 1 || columns > 2048) throw new ArgumentOutOfRangeException(nameof(columns));
        var result = new float[columns];
        for (int column = 0; column < columns; column++)
        {
            double from = ((double)StartMilliseconds + (double)column / columns * VisibleMilliseconds) / DurationMilliseconds * _peaks.Count;
            double to = ((double)StartMilliseconds + (double)(column + 1) / columns * VisibleMilliseconds) / DurationMilliseconds * _peaks.Count;
            int first = Math.Clamp((int)Math.Floor(from), 0, _peaks.Count - 1);
            int last = Math.Clamp((int)Math.Ceiling(to) - 1, first, _peaks.Count - 1);
            float peak = 0f;
            for (int i = first; i <= last; i++) peak = Math.Max(peak, _peaks[i]);
            result[column] = peak;
        }
        return result;
    }
}
