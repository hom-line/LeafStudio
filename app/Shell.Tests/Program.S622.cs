using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI.Collection;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Repair;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    /// <summary>T425 (S6.22, Q1 A): where the tooltip does not fit under the mouse it opens above the control (above the
    /// pointer on a tall one), where it fits it stays under the mouse, also for the same control later.</summary>
    private static void T425ToolTipAbove()
    {
        True(LeafToolTips.Fits(1000, 40, 1, 1060), "just fits");
        True(!LeafToolTips.Fits(1001, 40, 1, 1060), "one pixel short");
        True(!LeafToolTips.Fits(900, 40, 1.5, 980) && LeafToolTips.Fits(890, 40, 1.5, 980), "at 150 %");
        True(LeafToolTips.TipHeight(string.Join(" ", Enumerable.Repeat("longer text", 30))) > LeafToolTips.TipHeight("one line") + 30, "several lines are higher");

        var small = new Button { Height = 40, Width = 60, Content = "x", VerticalAlignment = VerticalAlignment.Top };
        ToolTip.SetTip(small, "what it does");
        var tall = new Border { Height = 300, Width = 60, Background = Brushes.White, VerticalAlignment = VerticalAlignment.Top };
        ToolTip.SetTip(tall, "a tall one");
        var root = new StackPanel { Orientation = Orientation.Horizontal, Children = { small, tall } };
        var window = new Window { Content = root, Width = 400 };
        window.Show();
        try
        {
            var screen = window.Screens.Primary ?? window.Screens.All[0];
            double bottom = screen.WorkingArea.Bottom / window.RenderScaling - window.Position.Y;
            window.Height = bottom;
            Pump(() => true);

            void Hover(Control c, double top, double y)
            {
                c.Margin = new Thickness(0, top, 0, 0);
                Pump(() => true);
                window.MouseMove(c.TranslatePoint(new Point(20, y), window)!.Value, RawInputModifiers.None);
                ToolTip.SetIsOpen(c, true);
            }

            Hover(small, bottom - 50, 20);
            True(ToolTip.GetIsOpen(small), "open");
            Eq(PlacementMode.Top, ToolTip.GetPlacement(small), "near the bottom: above the button");
            ToolTip.SetIsOpen(small, false);
            Hover(small, 100, 20);
            Eq(PlacementMode.Pointer, ToolTip.GetPlacement(small), "room again: under the mouse as before");
            Eq(20.0, ToolTip.GetVerticalOffset(small), "at the usual distance");
            ToolTip.SetIsOpen(small, false);

            Hover(tall, bottom - 300, 290);
            Eq(PlacementMode.Pointer, ToolTip.GetPlacement(tall), "a tall control: at the pointer");
            True(ToolTip.GetVerticalOffset(tall) <= -LeafToolTips.TipHeight("a tall one"), "but above it");
            ToolTip.SetIsOpen(tall, false);
            Hover(tall, bottom - 300, 10);
            Eq(20.0, ToolTip.GetVerticalOffset(tall), "its upper part has room: under the mouse");
            ToolTip.SetIsOpen(tall, false);
        }
        finally { window.Close(); }
    }

    /// <summary>T426 (S6.22, Q2 A): a tooltip that only repeats the text on the button does not open; on an icon-only
    /// button, a cut-off text or with more to say it does. The tip itself and the accessible name stay.</summary>
    private static void T426ToolTipRepeats()
    {
        var same = new LeafButton(LeafButtonKind.Secondary, "新資料夾");
        var icon = new LeafButton(LeafButtonKind.Icon, "返回", "back");
        var more = new LeafButton(LeafButtonKind.Secondary, "匯出");
        ToolTip.SetTip(more, "匯出成 PDF");
        var cut = new Border { Width = 60, Background = Brushes.White, Child = new TextBlock { Text = "a name much too long for it", TextTrimming = TextTrimming.CharacterEllipsis } };
        ToolTip.SetTip(cut, "a name much too long for it");
        var window = new Window { Width = 600, Height = 300, Content = new StackPanel { Children = { same, icon, more, cut } } };
        window.Show();
        try
        {
            Pump(() => true);
            bool Opens(Control c)
            {
                ToolTip.SetIsOpen(c, true);
                bool open = ToolTip.GetIsOpen(c);
                ToolTip.SetIsOpen(c, false);
                return open;
            }
            True(!Opens(same), "the same text: not shown");
            Eq("新資料夾", ToolTip.GetTip(same) as string, "the tip is still there");
            Eq("新資料夾", AutomationProperties.GetName(same), "and the accessible name");
            True(Opens(icon), "icon only: shown");
            True(Opens(more), "says more: shown");
            True(Opens(cut), "the text is cut off: shown");
        }
        finally { window.Close(); }
    }

    private static void RailNotCut(ActionRail rail, Control page, string what)
    {
        for (int segment = 0; segment < rail.Segments.Count; segment++)
        {
            rail.Expand(segment);
            Pump(() => !rail.TimerRunning, 5);
            Pump(() => true);
            var box = BoxIn(rail, page);
            foreach (var c in rail.Segments[segment].Options.GetVisualDescendants().OfType<Control>().Where(x => x.TemplatedParent is null && x.IsEffectivelyVisible && x.Bounds.Height > 0))
            {
                var b = BoxIn(c, page);
                True(b.Y >= box.Y && b.Bottom <= box.Bottom, $"{what}: segment {segment}: {c.Name ?? c.GetType().Name} inside the rail ({b} / {box})");
            }
        }
    }

    /// <summary>T427 (S6.22, Q3 A): every option of an open collection segment is inside the rail (not cut off), in a
    /// wide and in a narrow window; closed, the rail is 56 high again. The same on the 補缺 page.</summary>
    private static void T427CollectionRailNotCut()
    {
        var (window, vm, page, engine) = OpenR3("collection427");
        try
        {
            var rail = Named<ActionRail>(page, CollectionPage.Names.Rail);
            foreach (double width in new[] { 1500.0, 1024.0 })
            {
                window.Width = width;
                Pump(() => true);
                RailNotCut(rail, page, $"collection {width:0}");
                rail.Expand(CollectionPage.Names.RailEnhance);
                Pump(() => !rail.TimerRunning, 5);
                var raster = BoxIn(Named<Control>(page, CollectionPage.Names.RasterScans), page);
                var ocr = BoxIn(Named<Control>(page, CollectionPage.Names.SearchableOcr), page);
                True(width > 1200 ? ocr.X >= raster.Right : ocr.Y >= raster.Bottom, $"{width:0}: the two boxes {raster} / {ocr}");
                rail.Collapse();
                Pump(() => !rail.TimerRunning, 5);
                Pump(() => true);
                Eq(LeafMetrics.RailHeight, rail.Bounds.Height, "closed: the usual height");
            }
            vm.Navigate("repair");
            Pump(() => window.GetVisualDescendants().OfType<RepairPage>().Any());
            var repair = window.GetVisualDescendants().OfType<RepairPage>().Single();
            RailNotCut(Named<ActionRail>(repair, RepairPage.Names.Rail), repair, "repair");
        }
        finally { CloseR3(window, vm, engine); }
    }
}
