using DuplexScanPDF.Imaging;

namespace DuplexScanPDF.Shell.UI.Restore;

internal sealed class CameraAutoCapture(int limit)
{
    internal const int DefaultLimit = 200;
    private static readonly TimeSpan SteadyTime = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MissingTime = TimeSpan.FromSeconds(0.5);
    private static readonly TimeSpan CamerasFrameGap = TimeSpan.FromSeconds(1);

    internal sealed record Sample(RestoreViewModel.CameraDetection Detection, DetectedDocument Document, byte[] Signature);
    private Sample? _sharpest;
    private (Quad Corners, byte[] Signature)? _captured;
    private Pt[]? _stableCorners;
    private TimeSpan _stableTime;
    private TimeSpan? _lastFrameTime, _missingSince;
    private bool _lastWasClear;
    internal bool Enabled { get; private set; }
    internal int Count { get; private set; }
    internal bool AtLimit => Count >= limit;
    internal int Countdown { get; private set; }

    internal void SetEnabled(bool enabled)
    {
        Enabled = enabled && !AtLimit;
        Pause();
    }

    internal void Pause()
    {
        ResetWindow();
        _missingSince = null;
    }

    internal void Saved()
    {
        Count++;
        if (AtLimit) SetEnabled(false);
    }

    internal Sample? Observe(RestoreViewModel.CameraDetection detection, Sample? sample, bool busy)
    {
        if (!Enabled) return null;
        TimeSpan time = detection.Frame.Time;
        if (detection.Documents.Count == 0)
        {
            _missingSince ??= time;
            if (time - _missingSince >= MissingTime) _captured = null;
        }
        else
        {
            if (time - _missingSince >= MissingTime) _captured = null;
            _missingSince = null;
        }

        if (busy || detection.Documents.Count == 0 || detection.Documents.Any(doc => doc.Cut))
        {
            ResetWindow();
            return null;
        }

        bool clear = sample is not null;
        var image = detection.Frame.Image;
        double diagonal = new Pt(image.Width, image.Height).Length;
        var page = sample?.Document ?? detection.Documents.MaxBy(doc => doc.Corners.Area)!;
        var corners = page.Corners.Corners;
        if (_captured is { } last)
        {
            if (sample is null) return null;
            var old = last.Corners.Corners;
            var shift = corners.Zip(old).Aggregate(new Pt(0, 0), (sum, pair) => sum + pair.First - pair.Second) * 0.25;
            if (shift.Length <= 0.10 * diagonal && PageDetail.Difference(last.Signature, sample.Signature) <= PageDetail.ChangeThreshold)
                return null;
            _captured = null;
        }

        if (_lastFrameTime is { } previous && (time <= previous || time - previous > CamerasFrameGap ||
            corners.Zip(_stableCorners!).Any(pair => Pt.Distance(pair.First, pair.Second) >= 0.015 * diagonal)))
            ResetWindow();

        _stableCorners ??= corners;
        // Only a pair of consecutive clear frames contributes time. Blur freezes the current window.
        if (clear && _lastWasClear && _lastFrameTime is { } lastFrame) _stableTime += time - lastFrame;
        _lastFrameTime = time;
        _lastWasClear = clear;
        if (sample is null) return null;
        if (_sharpest is null || detection.Sharpness >= _sharpest.Detection.Sharpness) _sharpest = sample;
        var remaining = SteadyTime - _stableTime;
        Countdown = Math.Max(0, (int)Math.Ceiling(remaining.TotalSeconds));
        if (remaining > TimeSpan.Zero) return null;
        var chosen = _sharpest;
        _captured = (chosen.Document.Corners, chosen.Signature);
        ResetWindow();
        return chosen;
    }

    private void ResetWindow()
    {
        _sharpest = null;
        _stableCorners = null;
        _stableTime = TimeSpan.Zero;
        _lastFrameTime = null;
        _lastWasClear = false;
        Countdown = 0;
    }
}
