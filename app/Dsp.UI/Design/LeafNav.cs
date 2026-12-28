using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>S4.10 R1 (spec 1.1, D111 A): one entry of the capsule navigation bar: a Leaf glyph, and its text beside
/// it while it is the current page (or when text labels are on). The text area widens in 0.2 s when it appears, at
/// once with interface animation off; nothing runs while still. Tooltip and accessible name are the entry's text.</summary>
public sealed class LeafNavChip : Border
{
    public const double Seconds = 0.2;
    private readonly LeafIcon _icon;
    private readonly TextBlock _label;
    private readonly Border _labelHost;
    private readonly UiPrefs _prefs;
    private readonly FrameTicker _ticker;
    private readonly IconPress _press;
    private readonly Stopwatch _clock = new();
    private double _from, _to;
    private bool _selected, _hover;

    public LeafNavChip(string key, string glyph, string label, UiPrefs prefs, bool english)
    {
        Key = key;
        _prefs = prefs;
        _icon = new LeafIcon { Glyph = glyph, English = english, Width = 24, Height = 24, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(_icon, label);
        _label = new TextBlock
        {
            Text = label, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Body), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.NoWrap,
            Margin = new Thickness(8, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        _labelHost = new Border { Child = _label, ClipToBounds = true, Width = 0, VerticalAlignment = VerticalAlignment.Center };
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        row.Children.Add(_icon);
        row.Children.Add(_labelHost);
        // S6.70 (spec 3.4): a dot at the top corner (Leaf Chat waits for you)
        _dot = new Avalonia.Controls.Shapes.Ellipse { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, -4, 0), IsVisible = false, IsHitTestVisible = false };
        _dot[!Avalonia.Controls.Shapes.Shape.FillProperty] = Leaf.Res("Accent");
        _plain = label;
        Child = new Grid { Children = { row, _dot } };
        Height = 40;
        MinWidth = 40;
        Padding = new Thickness(8, 0);
        CornerRadius = new CornerRadius(20);
        Cursor = new Cursor(StandardCursorType.Hand);
        AutomationProperties.SetName(this, label);
        ToolTip.SetTip(this, label);
        _ticker = new FrameTicker(this, Tick);
        _press = new IconPress(_icon, prefs);
        AddHandler(PointerPressedEvent, (_, _) => _press.Press(), Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, _) => _press.Release(), Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        PointerExited += (_, _) => _press.Release();
        PointerCaptureLost += (_, _) => _press.Release();
        PointerEntered += (_, _) => { _hover = true; Paint(); };
        PointerExited += (_, _) => { _hover = false; Paint(); };
        Paint();
        _labelHost.Width = WantLabel ? LabelWidth() : 0;
    }

    private readonly Avalonia.Controls.Shapes.Ellipse _dot;
    private readonly string _plain;

    /// <summary>S6.70 (spec 3.4): the dot is shown, and <paramref name="said"/> is said with the name.</summary>
    public void Attend(string? said)
    {
        _dot.IsVisible = said is not null;
        string name = said is null ? _plain : _plain + "：" + said;
        AutomationProperties.SetName(this, name);
        ToolTip.SetTip(this, name);
    }

    public bool Attending => _dot.IsVisible;

    public string Key { get; }
    public string Label => _label.Text ?? "";
    /// <summary>The text beside the glyph is (being) shown.</summary>
    public bool LabelShown => _labelHost.Width > 0.5 && (WantLabel || _ticker.IsEnabled);
    public double LabelWidthNow => _labelHost.Width;
    public bool TimerRunning => _ticker.IsEnabled;

    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            // chosen with the keyboard
            if (value && this.FindAncestorOfType<ListBoxItem>()?.IsFocused == true) _press.Pulse();
            Paint();
            Animate();
        }
    }

    /// <summary>Call after the text label choice changed.</summary>
    public void Refresh()
    {
        Paint();
        Animate();
    }

    private bool WantLabel => _selected || _prefs.ShowLabels;

    private double LabelWidth()
    {
        _label.Measure(Size.Infinity);
        return Math.Ceiling(_label.DesiredSize.Width + _label.Margin.Left + _label.Margin.Right);
    }

    private void Animate()
    {
        _to = WantLabel ? LabelWidth() : 0;
        _from = double.IsNaN(_labelHost.Width) ? 0 : _labelHost.Width;
        if (Math.Abs(_to - _from) < 0.5 || !_prefs.AnimationsEnabled || TopLevel.GetTopLevel(this) is null)
        {
            _ticker.Stop();
            _labelHost.Width = _to;
            return;
        }
        _clock.Restart();
        _ticker.Start();
    }

    private void Tick()
    {
        double t = Math.Min(1, _clock.Elapsed.TotalSeconds / Seconds);
        double e = 1 - Math.Pow(1 - t, 3);
        _labelHost.Width = _from + (_to - _from) * e;
        if (t >= 1) _ticker.Stop();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!_ticker.IsEnabled) _labelHost.Width = WantLabel ? LabelWidth() : 0;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_ticker.IsEnabled)
        {
            _ticker.Stop();
            _labelHost.Width = _to;
        }
        base.OnDetachedFromVisualTree(e);
    }

    private void Paint()
    {
        if (_selected) this[!BackgroundProperty] = Leaf.Res("AccentSoft");
        else if (_hover) this[!BackgroundProperty] = Leaf.Res("CardHover");
        else Background = Brushes.Transparent;
        string fore = _selected ? "Accent" : "Text";
        _icon[!LeafIcon.ForegroundProperty] = Leaf.Res(fore);
        _label[!TextBlock.ForegroundProperty] = Leaf.Res(fore);
    }

    /// <summary>The glyph of a navigation key (spec 1.1).</summary>
    public static string GlyphFor(string key) => key switch
    {
        "home" or "workspace" or "workbench" or "collection" or "repair" or "edit" or "translate" or "report" or "restore" or "notes" or "explorer" or "projects" or "history" or "help" or "settings" => key,
        _ => "more",
    };
}
