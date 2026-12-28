using Avalonia.Controls;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.Collection;

/// <summary>The four collection flow steps and their live status summaries.</summary>
internal static class CollectionRail
{
    public static ActionRail Create(CollectionViewModel vm, Func<string, string> text, UiPrefs? prefs,
        OrderStateIcon orderIcon, Control order, Control enhance, Control decor, Control output)
    {
        string OrderStatus() => text(vm.Order == CollectionOrder.Duplex
                ? "collection.r3.order.duplex" : "collection.r3.order.direct")
            + (vm.AllowOdd ? "・" + text("collection.r3.order.odd") : "");
        string DecorStatus()
        {
            var active = new List<string>();
            if (vm.Watermark.Enabled) active.Add(text("collection.r3.decor.wm"));
            if (vm.HeaderFooter.Enabled) active.Add(text("collection.r3.decor.hf"));
            return active.Count == 0 ? text("collection.r3.decor.none") : string.Join("・", active);
        }

        return new ActionRail(
        [
            new RailSegment("order", text("collection.r3.seg.order"), orderIcon, OrderStatus, order),
            new RailSegment("enhance", text("collection.r3.seg.enhance"), new LeafIcon { Glyph = "enhance", Width = 24, Height = 24 },
                () => string.Format(text("collection.r3.enhance"), text("collection.quality." + vm.Quality)), enhance),
            new RailSegment("decor", text("collection.r3.seg.decor"), new LeafIcon { Glyph = "watermark", Width = 24, Height = 24 },
                DecorStatus, decor),
            new RailSegment("output", text("collection.r3.seg.output"), new LeafIcon { Glyph = "open", Width = 24, Height = 24 },
                () => vm.OutputName, output),
        ], prefs, text("collection.r3.rail")) { Name = CollectionPage.Names.Rail, CompactWhenOpen = true, GrowToFit = true };
    }
}
