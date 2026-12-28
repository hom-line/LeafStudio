namespace TestNotes.DocumentCore;

/// <summary>ON-I2-D2-C: approved GUI speeds. Audio media-time is ALWAYS in original WAV time.
/// WPF MediaPlayer may be silent at non-1x speeds; API progress cannot prove audible output.</summary>
public static class AudioPlaybackSpeed
{
    private static readonly IReadOnlyList<double> Rates = Array.AsReadOnly(new[] { 0.75, 1.0, 1.25, 1.5, 2.0 });
    public static IReadOnlyList<double> SupportedRates => Rates;
    public static bool IsSupported(double value) => double.IsFinite(value) && Rates.Any(r => Math.Abs(r - value) < 0.00001);
    public static double RequireSupported(double value)
    {
        if (!IsSupported(value)) throw new ArgumentOutOfRangeException(nameof(value), "Only tested UI ratios are allowed.");
        return value;
    }
}

public sealed record AudioSpeedProgressSample(
    double RequestedRatio, long WallElapsedMilliseconds, long MediaElapsedMilliseconds,
    double ObservedRatio, double RelativeError, bool MatchesRequested);

/// <summary>Bounded API progression check, NOT a test of sound audibility or pitch preservation.</summary>
public sealed class AudioSpeedProgressDiagnostics
{
    private readonly List<AudioSpeedProgressSample> _samples = new();
    public const int MaximumSamples = 200;
    public int Count => _samples.Count;
    public AudioSpeedProgressSample? Last => _samples.Count == 0 ? null : _samples[^1];
    public void Clear() => _samples.Clear();

    public AudioSpeedProgressSample Observe(double requestedRatio, long mediaStartMs, long mediaEndMs, long wallElapsedMs)
    {
        AudioPlaybackSpeed.RequireSupported(requestedRatio);
        if (mediaStartMs < 0 || mediaEndMs < mediaStartMs)
            throw new ArgumentOutOfRangeException(nameof(mediaEndMs));
        if (wallElapsedMs < 800 || wallElapsedMs > 5000)
            throw new ArgumentOutOfRangeException(nameof(wallElapsedMs));
        if (_samples.Count >= MaximumSamples) throw new InvalidOperationException("Speed diagnostics capacity reached.");
        long delta = mediaEndMs - mediaStartMs;
        double observed = delta / (double)wallElapsedMs;
        double relative = Math.Abs(observed / requestedRatio - 1);
        var sample = new AudioSpeedProgressSample(requestedRatio, wallElapsedMs, delta, observed,
            relative, relative <= 0.25);
        _samples.Add(sample);
        return sample;
    }
}
