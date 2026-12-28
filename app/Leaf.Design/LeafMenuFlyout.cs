using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>A Leaf menu that stays inside the window and returns focus to its opener on Escape.</summary>
public sealed class LeafMenuFlyout : MenuFlyout
{
    public LeafMenuFlyout()
    {
        Placement = PlacementMode.Custom;
        CustomPopupPlacementCallback = p => KeepInsideWindow(p, _presenter);
    }

    private Control? _presenter;

    public static void KeepInsideWindow(CustomPopupPlacement placement) => KeepInsideWindow(placement, null);

    /// <param name="content">S6.77 (Q3 A #3): the menu itself: the first time it opens its size may not be known yet (0), so it is measured here.</param>
    internal static void KeepInsideWindow(CustomPopupPlacement placement, Control? content)
    {
        var target = placement.Target;
        var anchor = placement.AnchorRectangle;
        if (TopLevel.GetTopLevel(target) is not { } owner ||
            target.TranslatePoint(anchor.Position, owner) is not { } origin) return;

        var size = placement.PopupSize;
        if ((size.Width <= 0 || size.Height <= 0) && content is not null)
        {
            content.Measure(owner.ClientSize);
            size = content.DesiredSize;
        }
        double x = Math.Clamp(origin.X, 0, Math.Max(0, owner.ClientSize.Width - size.Width));
        double below = origin.Y + anchor.Height;
        double y = below + size.Height <= owner.ClientSize.Height ? below : origin.Y - size.Height;
        y = Math.Clamp(y, 0, Math.Max(0, owner.ClientSize.Height - size.Height));

        placement.Anchor = PopupAnchor.TopLeft;
        placement.Gravity = PopupGravity.BottomRight;
        placement.Offset = new Point(x - origin.X, y - origin.Y);
    }

    protected override Control CreatePresenter()
    {
        var presenter = base.CreatePresenter();
        _presenter = presenter;
        presenter.AttachedToVisualTree += (_, _) =>
        {
            if (Target is { } opener && ControlAutomationPeer.CreatePeerForElement(opener)?.GetName() is { } name)
                AutomationProperties.SetName(presenter, name);
        };
        presenter.AddHandler(InputElement.KeyDownEvent, (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            var opener = Target;
            Hide();
            opener?.Focus();
            args.Handled = true;
        }, RoutingStrategies.Tunnel);
        return presenter;
    }
}
