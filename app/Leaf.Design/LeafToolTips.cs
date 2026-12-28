using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>S6.22 (Q1, Q2 A): one rule for every tooltip of the program. A tooltip normally opens under the mouse. Near
/// the bottom of the screen there is no room, so Avalonia pushed it up, right under the pointer, and it swallowed the
/// click meant for the button. Now it opens above the control instead. A tooltip that only repeats the text already
/// on the control does not open at all.</summary>
public static class LeafToolTips
{
    /// <summary>Avalonia's tooltip opens this far under the pointer.</summary>
    private const double UnderPointer = 20;
    /// <summary>Above a control no taller than this; on taller ones (a list, a card) above the pointer.</summary>
    private const double SmallControl = 80;
    private const double Gap = 8;

    private static readonly AttachedProperty<bool> MovedProperty =
        AvaloniaProperty.RegisterAttached<Control, Control, bool>("LeafToolTipMoved");

    private static bool _installed;
    private static WeakReference<TopLevel>? _pointerIn;
    private static Point _pointer;

    public static void Install()
    {
        if (_installed) return;
        _installed = true;
        InputElement.PointerMovedEvent.AddClassHandler<TopLevel>(Seen, RoutingStrategies.Tunnel, handledEventsToo: true);
        ToolTip.ToolTipOpeningEvent.AddClassHandler<Control>(Opening);
    }

    private static void Seen(TopLevel top, PointerEventArgs e)
    {
        if (_pointerIn is null || !_pointerIn.TryGetTarget(out var t) || !ReferenceEquals(t, top)) _pointerIn = new WeakReference<TopLevel>(top);
        _pointer = e.GetPosition(top);
    }

    private static void Opening(Control c, CancelRoutedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, c)) return;
        if (ToolTip.GetTip(c) is string text && ShowsText(c, text))
        {
            e.Cancel = true;
            return;
        }
        Place(c);
    }

    /// <summary>Whether <paramref name="c"/> already shows <paramref name="text"/> in full (not cut off with …).</summary>
    internal static bool ShowsText(Control c, string text) =>
        c.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text && t.IsEffectivelyVisible && t.Bounds.Width > 0
            && !t.TextLayout.TextLines.Any(l => l.HasCollapsed || l.HasOverflowed));

    private static void Place(Control c)
    {
        if (c.GetValue(MovedProperty))
        {
            c.ClearValue(ToolTip.PlacementProperty);
            c.ClearValue(ToolTip.VerticalOffsetProperty);
            c.ClearValue(MovedProperty);
        }
        else if (c.IsSet(ToolTip.PlacementProperty)) return; // placed on purpose
        if (TopLevel.GetTopLevel(c) is not { } top || _pointerIn is null || !_pointerIn.TryGetTarget(out var t) || !ReferenceEquals(t, top)) return;
        var at = top.PointToScreen(_pointer);
        if (top.Screens?.ScreenFromPoint(at) is not { } screen) return;
        double height = TipHeight(ToolTip.GetTip(c));
        if (Fits(at.Y, height, top.RenderScaling, screen.WorkingArea.Bottom)) return;
        c.SetValue(MovedProperty, true);
        if (c.Bounds.Height <= SmallControl)
        {
            ToolTip.SetPlacement(c, PlacementMode.Top);
            ToolTip.SetVerticalOffset(c, -Gap / 2);
        }
        else
        {
            ToolTip.SetPlacement(c, PlacementMode.Pointer);
            ToolTip.SetVerticalOffset(c, -(height + Gap));
        }
    }

    /// <summary>Whether a tooltip <paramref name="height"/> high fits between the pointer and the bottom of the screen
    /// (the taskbar not counted). Positions in screen pixels, the height in the window's units.</summary>
    internal static bool Fits(double pointerY, double height, double scaling, double screenBottom) =>
        pointerY + (UnderPointer + height) * scaling <= screenBottom;

    /// <summary>The tooltip's height, a little too much rather than too little (Fluent: 12 px text, at most 320 wide).</summary>
    internal static double TipHeight(object? tip)
    {
        if (tip is not string s) return 160;
        var text = new TextBlock { Text = s, [!TextBlock.FontSizeProperty] = LeafType.Of(12), TextWrapping = TextWrapping.Wrap };
        text.Measure(new Size(300, double.PositiveInfinity));
        return Math.Ceiling(text.DesiredSize.Height) + 18;
    }
}
