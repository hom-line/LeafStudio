using DuplexScanPDF.Collection;

namespace DuplexScanPDF.Shell.UI.Edit;

/// <summary>S4.3a: the samples of one brush stroke as the pointer moves (the Tk version's annotation_editor motion
/// handler). Positions are page fractions (as displayed); the page is <c>pageWidth</c> x <c>pageHeight</c> pixels on
/// screen. A free stroke takes a new sample when the pointer has moved at least 1.25 screen pixels: with the
/// pressure from <see cref="InkOps.MousePressure"/> (mouse), or the stylus's pressure mapped by
/// <see cref="InkOps.StylusPressure"/>; the first sample has pressure 0.75 (mouse) and time 0. A straight stroke
/// keeps its start and the latest end; with Shift the end is locked to horizontal or vertical, whichever is nearer.
/// Pure logic (no Avalonia), so the shell tests drive it directly.</summary>
public sealed class StrokeRecorder
{
    private readonly List<ObjectPoint> _samples = [];
    private readonly double _pageWidth, _pageHeight;
    private double _startMs, _lastMs;

    /// <param name="straight">"straight" mode: only the start and the end count</param>
    public StrokeRecorder(double x, double y, double timeMs, double pageWidth, double pageHeight, bool straight = false, double? stylusPressure = null)
    {
        _pageWidth = Math.Max(1, pageWidth);
        _pageHeight = Math.Max(1, pageHeight);
        Straight = straight;
        _startMs = _lastMs = timeMs;
        _samples.Add(new ObjectPoint(Clamp(x), Clamp(y), stylusPressure is { } s ? InkOps.StylusPressure(s) : .75, 0));
    }

    public bool Straight { get; }

    /// <summary>The samples so far (a straight stroke: start and end).</summary>
    public IReadOnlyList<ObjectPoint> Samples => _samples;

    private static double Clamp(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, 1) : 0;

    /// <summary>The pointer moved to (<paramref name="x"/>, <paramref name="y"/>) at <paramref name="timeMs"/>.
    /// True when the stroke changed (a sample was added or the straight end moved).</summary>
    public bool Move(double x, double y, double timeMs, double? stylusPressure = null, bool shift = false)
    {
        x = Clamp(x);
        y = Clamp(y);
        if (Straight)
        {
            var start = _samples[0];
            if (shift)
            {
                double dx = Math.Abs(x - start.X) * _pageWidth, dy = Math.Abs(y - start.Y) * _pageHeight;
                if (dx >= dy) y = start.Y; else x = start.X;
            }
            var end = new ObjectPoint(x, y, start.Pressure, (long)Math.Max(0, timeMs - _startMs));
            if (_samples.Count == 1) _samples.Add(end);
            else if (_samples[1].X == x && _samples[1].Y == y) return false;
            else _samples[1] = end;
            return true;
        }
        var old = _samples[^1];
        double delta = double.Hypot((x - old.X) * _pageWidth, (y - old.Y) * _pageHeight);
        if (delta < 1.25) return false;
        double dt = Math.Max(1.0, timeMs - _lastMs);
        double previous = old.Pressure ?? .75;
        double pressure = stylusPressure is { } s
            ? InkOps.StylusPressure(s)
            : InkOps.MousePressure((old.X * _pageWidth, old.Y * _pageHeight), (x * _pageWidth, y * _pageHeight), dt, previous);
        _samples.Add(new ObjectPoint(x, y, pressure, (long)Math.Max(0, timeMs - _startMs)));
        _lastMs = timeMs;
        return true;
    }
}
