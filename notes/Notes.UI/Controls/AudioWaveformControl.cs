using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using DuplexScanPDF.Notes.UI.ViewModels;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.UI.Controls;

/// <summary>S4.6d1: the timeline's waveform (test_notes DockedAudioTimelineControl's WaveformCanvas): the peaks of the
/// part in view, the marker groups (blue text, green ink, a number when grouped), the play position. A click goes to
/// that time (snapping when 錨點吸附 is on), a click on a marker jumps to it, the wheel zooms, and the keys are
/// test_notes' (Space, ←/→ with Shift, Home, End, Ctrl+←/→ markers, S snapping).</summary>
public sealed class AudioWaveformControl : Control
{
    private static readonly IBrush Wave = new SolidColorBrush(Color.FromRgb(0x5B, 0x6B, 0x7F));
    private static readonly IBrush TextMark = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB));
    private static readonly IBrush InkMark = new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A));
    private static readonly IBrush MixedMark = new SolidColorBrush(Color.FromRgb(0x7C, 0x3A, 0xED));
    private static readonly IPen Head = new Pen(new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26)), 2);
    private static readonly IBrush Back = new SolidColorBrush(Color.FromArgb(0x10, 0, 0, 0));
    private const double MarkerBand = 18;

    private InkEditorViewModel? _vm;

    public AudioWaveformControl()
    {
        Focusable = true;
        Height = 92;
        ClipToBounds = true;
    }

    public InkEditorViewModel? Editor
    {
        get => _vm;
        set
        {
            if (_vm is not null) _vm.WaveChanged -= Redraw;
            _vm = value;
            if (_vm is not null) _vm.WaveChanged += Redraw;
            InvalidateVisual();
        }
    }

    private void Redraw() => InvalidateVisual();

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (_vm is not null && e.NewSize.Width > 1) _vm.WaveWidth = e.NewSize.Width;
    }

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width, h = Bounds.Height;
        context.FillRectangle(Back, new Rect(0, 0, w, h));
        if (_vm?.Viewport is not { } view || w < 2) return;
        double mid = MarkerBand + (h - MarkerBand) / 2, half = (h - MarkerBand) / 2 - 2;
        int columns = (int)Math.Clamp(w / 2, 1, 2048);
        var peaks = _vm.WavePeaks(columns);
        double cw = w / Math.Max(1, peaks.Length);
        for (int i = 0; i < peaks.Length; i++)
        {
            double a = Math.Clamp(peaks[i], 0, 1) * half;
            context.FillRectangle(Wave, new Rect(i * cw, mid - a, Math.Max(1, cw - .5), Math.Max(1, a * 2)));
        }
        foreach (var g in _vm.Clusters)
        {
            double x = view.PixelFromTime(g.RepresentativeTimeMs, w);
            var brush = g.TextCount > 0 && g.InkCount > 0 ? MixedMark : g.TextCount > 0 ? TextMark : InkMark;
            context.FillRectangle(brush, new Rect(x - 1, MarkerBand, 2, h - MarkerBand));
            double r = g.Count > 1 ? 7 : 5;
            context.DrawEllipse(brush, null, new Point(x, MarkerBand / 2), r, r);
            if (g.Count > 1)
            {
                var label = new FormattedText(g.Count > 99 ? "99+" : g.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 9, Brushes.White);
                context.DrawText(label, new Point(x - label.Width / 2, MarkerBand / 2 - label.Height / 2));
            }
        }
        if (view.Contains(_vm.Position))
        {
            double x = view.PixelFromTime(_vm.Position, w);
            context.DrawLine(Head, new Point(x, 0), new Point(x, h));
        }
    }

    /// <summary>The marker group under a point of the marker band (within 8 px), if any.</summary>
    public UnifiedTimelineCluster? ClusterAt(double x, double y)
    {
        if (_vm?.Viewport is not { } view || y > MarkerBand + 4) return null;
        UnifiedTimelineCluster? best = null;
        double bestDistance = 8;
        foreach (var g in _vm.Clusters)
        {
            double d = Math.Abs(view.PixelFromTime(g.RepresentativeTimeMs, Bounds.Width) - x);
            if (d <= bestDistance) { best = g; bestDistance = d; }
        }
        return best;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        if (_vm is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var p = e.GetPosition(this);
        if (ClusterAt(p.X, p.Y) is { } group) _vm.ClusterChosen(group);
        else _vm.SeekFromWaveform(p.X, Bounds.Width);
        e.Handled = true;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (_vm is null || e.Delta.Y == 0) return;
        _vm.WheelZoom(e.GetPosition(this).X, Bounds.Width, e.Delta.Y > 0);
        e.Handled = true;
    }

    public static AudioTimelineKey KeyOf(Key key) => key switch
    {
        Key.Space => AudioTimelineKey.Space,
        Key.Left => AudioTimelineKey.Left,
        Key.Right => AudioTimelineKey.Right,
        Key.Home => AudioTimelineKey.Home,
        Key.End => AudioTimelineKey.End,
        Key.S => AudioTimelineKey.S,
        _ => AudioTimelineKey.Unknown,
    };

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_vm is null || e.Handled) return;
        var m = e.KeyModifiers;
        if (_vm.WaveKey(KeyOf(e.Key), m.HasFlag(KeyModifiers.Control), m.HasFlag(KeyModifiers.Shift), m.HasFlag(KeyModifiers.Alt))) e.Handled = true;
    }
}
