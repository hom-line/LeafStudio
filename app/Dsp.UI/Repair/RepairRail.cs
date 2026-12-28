using Avalonia.Controls;
using DuplexScanPDF.Shell.UI.Collection;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.Repair;

/// <summary>The three steps of the repair page's flow rail.</summary>
internal static class RepairRail
{
    public static ActionRail Create(RepairViewModel vm, Func<string, string> text, UiPrefs? prefs,
        OrderStateIcon orderIcon, ShapeStyleIcon styleIcon, Control order, Control style, Control output)
    {
        string OrderStatus() => text(vm.Shared.Order == CollectionOrder.Duplex
                ? "collection.r3.order.duplex" : "collection.r3.order.direct")
            + (vm.Shared.AllowOdd ? "・" + text("collection.r3.order.odd") : "");
        string Colour(string hex)
        {
            string key = "shapeicon.colour." + hex.ToLowerInvariant();
            string value = text(key);
            return value == key ? hex : value;
        }
        string StyleStatus()
        {
            var s = vm.Style;
            string fill = string.IsNullOrEmpty(s.Fill) ? text("shapeicon.no_fill") : string.Format(text("shapeicon.fill"), Colour(s.Fill));
            return string.Format(text("repair.r4.style"), Colour(s.Stroke), s.StrokeWidth.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture), fill);
        }
        return new ActionRail(
        [
            new RailSegment("order", text("repair.r4.seg.order"), orderIcon, OrderStatus, order),
            new RailSegment("style", text("repair.r4.seg.style"), styleIcon, StyleStatus, style),
            new RailSegment("output", text("repair.r4.seg.output"), new LeafIcon { Glyph = "open", Width = 24, Height = 24 },
                () => vm.Shared.OutputName, output),
        ], prefs, text("repair.r4.rail")) { Name = RepairPage.Names.Rail, CompactWhenOpen = true, GrowToFit = true };
    }
}
