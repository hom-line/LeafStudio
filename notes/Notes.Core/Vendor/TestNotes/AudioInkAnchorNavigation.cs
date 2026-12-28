namespace TestNotes.DocumentCore;

/// <summary>ON-I2-D2-D: immutable, read-only navigation index for verified, visible ink anchors.
/// Page/stroke identity is never changed by snapping or keyboard seeks.</summary>
public sealed record AudioNavigationAnchor(Guid PageId, Guid StrokeId, long OffsetMilliseconds);
public sealed record AudioAnchorSnapResult(long TimeMilliseconds, AudioNavigationAnchor? Anchor)
{
    public bool IsSnapped => Anchor is not null;
}

public sealed class AudioInkAnchorNavigator
{
    // A snap must satisfy BOTH a visual-pixel and a media-time threshold. Wide zooms
    // must not cause seemingly nearby markers to capture seeks several seconds away.
    public const double DefaultPixelTolerance = 12.0;
    public const long DefaultTimeToleranceMilliseconds = 600;
    private readonly AudioNavigationAnchor[] _ordered;
    public IReadOnlyList<AudioNavigationAnchor> Anchors => Array.AsReadOnly(_ordered);
    public long DurationMilliseconds { get; }

    public AudioInkAnchorNavigator(IEnumerable<AudioNavigationAnchor> anchors, long durationMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(anchors);
        if (durationMilliseconds <= 0 || durationMilliseconds > AudioTimelineSidecarStore.MaxDurationMilliseconds)
            throw new ArgumentOutOfRangeException(nameof(durationMilliseconds));
        DurationMilliseconds = durationMilliseconds;
        var buffer = new List<AudioNavigationAnchor>();
        var ids = new HashSet<Guid>();
        foreach (var anchor in anchors)
        {
            if (anchor is null || anchor.PageId == Guid.Empty || anchor.StrokeId == Guid.Empty ||
                anchor.OffsetMilliseconds < 0 || anchor.OffsetMilliseconds > durationMilliseconds ||
                !ids.Add(anchor.StrokeId))
                throw new ArgumentException("Invalid or duplicate ink navigation anchor.", nameof(anchors));
            buffer.Add(anchor);
            if (buffer.Count > 250_000) throw new ArgumentOutOfRangeException(nameof(anchors));
        }
        _ordered = buffer.OrderBy(a => a.OffsetMilliseconds)
            .ThenBy(a => a.PageId).ThenBy(a => a.StrokeId).ToArray();
    }

    private int LowerBound(long time)
    {
        int lo = 0, hi = _ordered.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (_ordered[mid].OffsetMilliseconds < time) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    private int UpperBound(long time)
    {
        int lo = 0, hi = _ordered.Length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (_ordered[mid].OffsetMilliseconds <= time) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    /// <summary>Strictly earlier time; skips anchors sharing the current timestamp.</summary>
    public AudioNavigationAnchor? Previous(long currentMilliseconds)
    {
        int index = LowerBound(Math.Clamp(currentMilliseconds, 0, DurationMilliseconds)) - 1;
        if (index < 0) return null;
        // Deterministic first anchor of the previous timestamp in case of ties.
        return _ordered[LowerBound(_ordered[index].OffsetMilliseconds)];
    }

    /// <summary>Strictly later time; skips anchors sharing the current timestamp.</summary>
    public AudioNavigationAnchor? Next(long currentMilliseconds)
    {
        int index = UpperBound(Math.Clamp(currentMilliseconds, 0, DurationMilliseconds));
        return index < _ordered.Length ? _ordered[index] : null;
    }

    /// <summary>Return original requested media position unless nearest valid marker is sufficiently close.
    /// The viewport maps clicks to media time, never to wall-clock or speed-adjusted time.</summary>
    public AudioAnchorSnapResult Snap(long requestedMilliseconds, AudioWaveformViewport viewport,
        double widthPixels, double pixelTolerance = DefaultPixelTolerance,
        long timeToleranceMilliseconds = DefaultTimeToleranceMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(viewport);
        if (viewport.DurationMilliseconds != DurationMilliseconds ||
            !double.IsFinite(widthPixels) || widthPixels <= 0 ||
            !double.IsFinite(pixelTolerance) || pixelTolerance < 0 || pixelTolerance > 100 ||
            timeToleranceMilliseconds < 0 || timeToleranceMilliseconds > 60_000)
            throw new ArgumentOutOfRangeException(nameof(viewport), "Invalid snap viewport/tolerances.");
        long requested = Math.Clamp(requestedMilliseconds, 0, DurationMilliseconds);
        if (_ordered.Length == 0) return new AudioAnchorSnapResult(requested, null);
        int index = LowerBound(requested);
        AudioNavigationAnchor? nearest = null;
        double bestPixel = double.PositiveInfinity;
        long bestTime = long.MaxValue;
        double requestedPixel = viewport.PixelFromTime(requested, widthPixels);
        // At a given timestamp all markers have identical distance; choose their first
        // stable identity. Only the closest timestamps on either side can win.
        for (int side = 0; side < 2; side++)
        {
            int candidateIndex = side == 0 ? index : index - 1;
            if (candidateIndex < 0 || candidateIndex >= _ordered.Length) continue;
            var candidate = _ordered[LowerBound(_ordered[candidateIndex].OffsetMilliseconds)];
            long timeDelta = Math.Abs(candidate.OffsetMilliseconds - requested);
            if (timeDelta > timeToleranceMilliseconds || !viewport.Contains(candidate.OffsetMilliseconds)) continue;
            double pxDelta = Math.Abs(viewport.PixelFromTime(candidate.OffsetMilliseconds, widthPixels) - requestedPixel);
            if (pxDelta <= pixelTolerance &&
                (pxDelta < bestPixel || (pxDelta == bestPixel && (timeDelta < bestTime ||
                 (timeDelta == bestTime && (nearest is null || candidate.OffsetMilliseconds < nearest.OffsetMilliseconds))))))
            {
                nearest = candidate; bestPixel = pxDelta; bestTime = timeDelta;
            }
        }
        return nearest is null ? new AudioAnchorSnapResult(requested, null) :
            new AudioAnchorSnapResult(nearest.OffsetMilliseconds, nearest);
    }
}

public enum AudioTimelineKey { Unknown, Space, Left, Right, Home, End, S }
public enum AudioTimelineShortcutAction
{
    None, TogglePlayback, BackFiveSeconds, ForwardFiveSeconds, BackOneSecond,
    ForwardOneSecond, PreviousAnchor, NextAnchor, Start, End, ToggleAnchorSnap
}

/// <summary>Pure key policy. The WPF caller invokes it ONLY when the waveform itself has focus.
/// Editing shortcuts (Ctrl+Z/Y) and unrecognized modifiers are never captured.</summary>
public static class AudioTimelineShortcutPolicy
{
    public static AudioTimelineShortcutAction Resolve(AudioTimelineKey key, bool control, bool shift, bool alt)
    {
        if (alt || (control && shift)) return AudioTimelineShortcutAction.None;
        if (control)
            return key switch
            {
                AudioTimelineKey.Left => AudioTimelineShortcutAction.PreviousAnchor,
                AudioTimelineKey.Right => AudioTimelineShortcutAction.NextAnchor,
                _ => AudioTimelineShortcutAction.None
            };
        if (shift)
            return key switch
            {
                AudioTimelineKey.Left => AudioTimelineShortcutAction.BackOneSecond,
                AudioTimelineKey.Right => AudioTimelineShortcutAction.ForwardOneSecond,
                _ => AudioTimelineShortcutAction.None
            };
        return key switch
        {
            AudioTimelineKey.Space => AudioTimelineShortcutAction.TogglePlayback,
            AudioTimelineKey.Left => AudioTimelineShortcutAction.BackFiveSeconds,
            AudioTimelineKey.Right => AudioTimelineShortcutAction.ForwardFiveSeconds,
            AudioTimelineKey.Home => AudioTimelineShortcutAction.Start,
            AudioTimelineKey.End => AudioTimelineShortcutAction.End,
            AudioTimelineKey.S => AudioTimelineShortcutAction.ToggleAnchorSnap,
            _ => AudioTimelineShortcutAction.None
        };
    }
}
