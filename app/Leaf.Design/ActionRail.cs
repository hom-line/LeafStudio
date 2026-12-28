using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>One part of an <see cref="ActionRail"/>: an icon (often a <see cref="StateIcon"/>), a short status,
/// and the options it opens in place.</summary>
public sealed class RailSegment(string id, string name, Control icon, Func<string> status, Control options)
{
    public string Id { get; } = id;
    /// <summary>The chip's tooltip and accessible name (S4.10 R6: settable, then <see cref="ActionRail.Relabel"/>).</summary>
    public string Name { get; set; } = name;
    public Control Icon { get; } = icon;
    public Func<string> Status { get; } = status;
    public Control Options { get; } = options;
}

/// <summary>S4.10 R0 spec 1.8, the design language's new idea: a pill floating under the content (height 56, radius
/// 28) made of segments. Clicking a segment opens its options inside the rail, sideways, in 0.2 s; one segment is open
/// at a time; picking again or Esc closes it. Keyboard: Tab reaches the rail, Left / Right move between segments,
/// Enter opens or closes, Esc closes. R0 shows it in the style gallery only; R2 and R3 connect real settings.</summary>
public sealed class ActionRail : Border
{
    public const double OpenSeconds = 0.2;
    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
    private readonly List<(RailSegment Segment, Border Chip, TextBlock Status, Border Host)> _parts = [];
    private readonly UiPrefs? _prefs;
    private readonly Stopwatch _clock = new();
    private FrameTicker? _timer;
    private int _selected, _expanded = -1, _closing = -1;
    private bool _keyboard;

    public ActionRail(IEnumerable<RailSegment> segments, UiPrefs? prefs = null, string? name = null)
    {
        _prefs = prefs;
        this[!BackgroundProperty] = Leaf.Res("Bar");
        this[!BorderBrushProperty] = Leaf.Res("Border");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(LeafMetrics.RailRadius);
        Height = LeafMetrics.RailHeight;
        Padding = new Thickness(8, 0);
        HorizontalAlignment = HorizontalAlignment.Center;
        Focusable = true;
        IsTabStop = true;
        Child = _row;
        if (name is not null) AutomationProperties.SetName(this, name);
        foreach (var s in segments) Add(s);
        Select(0);
    }

    public IReadOnlyList<RailSegment> Segments => _parts.Select(p => p.Segment).ToList();
    public int SelectedIndex => _selected;
    /// <summary>The open segment, -1 when none.</summary>
    public int ExpandedIndex => _expanded;
    public bool TimerRunning => _timer?.IsEnabled == true;
    /// <summary>S4.10 R3: while a segment is open the other segments show only their icons (their names stay in the
    /// tooltips), so an open rail fits a narrow window. Off by default.</summary>
    public bool CompactWhenOpen { get; init; }
    /// <summary>S6.22 (Q3 A): an open segment whose options are higher than the rail makes the rail higher instead of
    /// being cut off. Off by default.</summary>
    public bool GrowToFit { get; init; }
    /// <summary>S4.10 R2: segment <paramref name="i"/>'s chip (what a click opens).</summary>
    public Control Chip(int i) => _parts[i].Chip;
    /// <summary>S4.10 R2: raised when a segment opens or the open one closes (<see cref="ExpandedIndex"/> changed).</summary>
    public event Action? ExpandedChanged;
    /// <summary>Width of segment <paramref name="i"/>'s options area as laid out now (0 when closed).</summary>
    public double OptionsWidth(int i) => _parts[i].Host.IsVisible ? _parts[i].Host.Width : 0;

    private void Add(RailSegment s)
    {
        int index = _parts.Count;
        var status = new TextBlock { Text = s.Status(), [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small), VerticalAlignment = VerticalAlignment.Center };
        status[!TextBlock.ForegroundProperty] = Leaf.Res("Text");
        s.Icon.IsHitTestVisible = false;
        var chipRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        chipRow.Children.Add(s.Icon);
        chipRow.Children.Add(status);
        var chip = new Border
        {
            Child = chipRow, Height = 40, Padding = new Thickness(10, 0, 14, 0), CornerRadius = new CornerRadius(20),
            BorderThickness = new Thickness(2), BorderBrush = Brushes.Transparent, Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(chip, s.Name);
        AutomationProperties.SetName(chip, s.Name);
        var press = new IconPress(s.Icon, _prefs);
        chip.PointerPressed += (_, e) => { press.Pulse(); Select(index); Toggle(index); e.Handled = true; };
        var host = new Border { Child = s.Options, ClipToBounds = true, IsVisible = false, Width = 0, VerticalAlignment = VerticalAlignment.Center };
        _row.Children.Add(chip);
        _row.Children.Add(host);
        _parts.Add((s, chip, status, host));
    }

    /// <summary>Refreshes the segments' status texts (call after a setting behind them changed).</summary>
    public void Refresh()
    {
        foreach (var p in _parts) p.Status.Text = p.Segment.Status();
        Refit();
    }

    /// <summary>S4.10 R6: after a language change - the chips' names (tooltip, accessible name) from
    /// <see cref="RailSegment.Name"/>, and the status texts.</summary>
    public void Relabel()
    {
        foreach (var p in _parts)
        {
            ToolTip.SetTip(p.Chip, p.Segment.Name);
            AutomationProperties.SetName(p.Chip, p.Segment.Name);
        }
        Refresh();
    }

    public void Select(int index)
    {
        if (_parts.Count == 0) return;
        _selected = Math.Clamp(index, 0, _parts.Count - 1);
        Paint();
    }

    /// <summary>Opens segment <paramref name="index"/>, or closes it when it is the open one.</summary>
    public void Toggle(int index)
    {
        if (index == _expanded) Collapse();
        else Expand(index);
    }

    public void Expand(int index)
    {
        if (index < 0 || index >= _parts.Count || Busy is not null) return;
        if (_expanded >= 0) Hide(_expanded);
        if (_closing >= 0) Hide(_closing); // a segment still closing would otherwise stay half open
        _expanded = index;
        var host = _parts[index].Host;
        host.IsVisible = true;
        _parts[index].Segment.Options.Measure(Size.Infinity);
        Target = Math.Ceiling(_parts[index].Segment.Options.DesiredSize.Width);
        FitHeight();
        Animate();
        Paint();
        ExpandedChanged?.Invoke();
    }

    public void Collapse()
    {
        if (_expanded < 0) return;
        if (_closing >= 0) Hide(_closing);
        _closing = _expanded;
        _expanded = -1;
        Target = 0;
        FitHeight();
        Animate();
        Paint();
        ExpandedChanged?.Invoke();
    }

    private void FitHeight()
    {
        if (!GrowToFit) return;
        double options = _expanded >= 0 ? _parts[_expanded].Segment.Options.DesiredSize.Height + 10 : 0;
        Height = Math.Max(LeafMetrics.RailHeight, Math.Ceiling(options));
    }

    /// <summary>S6.22: the open segment's options changed their size (a longer summary, another arrangement).</summary>
    public void Refit()
    {
        if (!GrowToFit || _expanded < 0) return;
        var options = _parts[_expanded].Segment.Options;
        options.Measure(Size.Infinity);
        double width = Math.Ceiling(options.DesiredSize.Width);
        FitHeight();
        _parts[_expanded].Host.InvalidateMeasure();
        if (width == Target) return;
        Target = width;
        Animate();
    }

    private double Target { get; set; }
    private double _from;

    private void Animate()
    {
        int i = _expanded >= 0 ? _expanded : _closing;
        if (i < 0) return;
        _from = _parts[i].Host.Width;
        if (_prefs?.AnimationsEnabled == false) { Apply(i, Target); return; }
        _clock.Restart();
        _timer ??= new FrameTicker(this, Step);
        _timer.Start();
    }

    private void Step()
    {
        int i = _expanded >= 0 ? _expanded : _closing;
        if (i < 0) { _timer?.Stop(); return; }
        double t = Math.Min(1, _clock.Elapsed.TotalSeconds / OpenSeconds);
        double w = _from + (Target - _from) * StateIcon.Ease(t);
        if (t >= 1) Apply(i, Target);
        else _parts[i].Host.Width = w;
    }

    private void Apply(int i, double width)
    {
        _timer?.Stop();
        _parts[i].Host.Width = width;
        if (width <= 0) Hide(i);
    }

    private void Hide(int i)
    {
        _parts[i].Host.Width = 0;
        _parts[i].Host.IsVisible = false;
        if (_closing == i) _closing = -1;
    }

    private void Paint()
    {
        for (int i = 0; i < _parts.Count; i++)
        {
            var chip = _parts[i].Chip;
            _parts[i].Status.IsVisible = !CompactWhenOpen || _expanded < 0 || i == _expanded;
            if (i == _expanded) chip[!Border.BackgroundProperty] = Leaf.Res("AccentSoft");
            else { chip.ClearValue(Border.BackgroundProperty); chip.Background = Brushes.Transparent; }
            if (_keyboard && IsFocused && i == _selected) chip[!Border.BorderBrushProperty] = Leaf.Res("Accent");
            else { chip.ClearValue(Border.BorderBrushProperty); chip.BorderBrush = Brushes.Transparent; }
        }
    }

    /// <summary>S4.10 R3 (spec 3, D125 A): while <paramref name="busy"/> is not null the rail shows it in place of its
    /// segments (an export's progress and cancel, say): the open segment closes at once and the segments' keys do
    /// nothing. Null puts the segments back.</summary>
    public void ShowBusy(Control? busy)
    {
        if (busy is null)
        {
            if (Busy is null) return;
            Busy = null;
            Child = _row;
            return;
        }
        if (_timer?.IsEnabled == true) _timer.Stop();
        if (_expanded >= 0) Hide(_expanded);
        if (_closing >= 0) Hide(_closing);
        bool changed = _expanded >= 0;
        _expanded = -1;
        Busy = busy;
        FitHeight();
        Child = busy;
        Paint();
        if (changed) ExpandedChanged?.Invoke();
    }

    /// <summary>What the rail shows in place of its segments, null when it shows them.</summary>
    public Control? Busy { get; private set; }

    /// <summary>True while a segment shows the keyboard focus ring.</summary>
    public bool FocusRingShown => _keyboard && IsFocused;

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        _keyboard = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
        Paint();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        _keyboard = false;
        Paint();
    }

    /// <summary>Copilot R0 review 3: removed while a segment opens or closes = stop the frames and jump to the end.</summary>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_timer?.IsEnabled == true)
        {
            int i = _expanded >= 0 ? _expanded : _closing;
            if (i >= 0) Apply(i, Target);
            else _timer.Stop();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || Busy is not null) return;
        // S4.10 R2: keys typed inside an open segment's options (a text box, a slider, a pick) are theirs; only Esc
        // closes the segment from there
        if (!ReferenceEquals(e.Source, this))
        {
            if (e.Key == Key.Escape && _expanded >= 0) { Collapse(); Focus(NavigationMethod.Tab); e.Handled = true; }
            return;
        }
        switch (e.Key)
        {
            // S6.58: in a right-to-left window the arrow moves the way it points on screen
            case Key.Left: Select(_selected + (FlowDirection == FlowDirection.RightToLeft ? 1 : -1)); _keyboard = true; Paint(); e.Handled = true; break;
            case Key.Right: Select(_selected + (FlowDirection == FlowDirection.RightToLeft ? -1 : 1)); _keyboard = true; Paint(); e.Handled = true; break;
            case Key.Enter: Toggle(_selected); e.Handled = true; break;
            case Key.Escape when _expanded >= 0: Collapse(); e.Handled = true; break;
        }
    }
}
