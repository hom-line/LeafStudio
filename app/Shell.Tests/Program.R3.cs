// S4.10 R3 tests (_handoff/S4_10_R3_COLLECTION_SPEC_zh_TW.md 5, contract: _handoff/S4_10_R3_CODEX_DISPATCH_zh_TW.md 3):
// T72 the order state icon's drawing, T73 its animation, T74 ①'s flow layout, T75 the rail, T76 exporting on the rail
// and the two Leaf panels, T77 speed. Written before the layout (Codex builds it to this contract). Headless and
// automated: at most AUTOMATED_PASS_ONLY (CLAUDE.md section 2).
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.UI;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Collection;
using DuplexScanPDF.Shell.UI.Design;
using SkiaSharp;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    /// <summary>①'s preview area width in the 1280 x 820 test window with the R1 layout (pages 230, settings column
    /// 220), measured on branch s4.10-r3 before the flow layout (2026-11-19, 750.0 px) by T74's own probe (the preview
    /// image's parent).</summary>
    private const double R1PreviewWidth = 750;

    private static (Window Window, ShellViewModel Vm, CollectionPage Page, EngineHost Engine) OpenR3(string tag, string animations = ShellSettings.AnimationsOff)
    {
        var engine = RealEngine();
        var (window, vm, _, page) = OpenCollection(engine, NewDir(tag + "-shell"));
        vm.Prefs.Animations = animations;
        vm.Prefs.Theme = ShellSettings.ThemeLight;
        Pump(() => true);
        return (window, vm, page, engine);
    }

    private static void CloseR3(Window window, ShellViewModel vm, EngineHost engine)
    {
        vm.Prefs.Theme = ShellSettings.ThemeSystem;
        vm.Prefs.ShowLabels = false;
        Close(window, vm);
        engine.Dispose();
    }

    private static SKBitmap RenderOrderIcon(CollectionOrder order, bool odd, int size, Color text, Color accent, Color back)
    {
        var icon = new OrderStateIcon { Width = size, Height = size, Foreground = new SolidColorBrush(text), Accent = new SolidColorBrush(accent) };
        icon.SetState(order, odd, animate: false);
        var host = new Border { Background = new SolidColorBrush(back), Width = size, Height = size, Child = icon };
        host.Measure(new Size(size, size));
        host.Arrange(new Rect(0, 0, size, size));
        using var bmp = new RenderTargetBitmap(new PixelSize(size, size), new Vector(96, 96));
        bmp.Render(host);
        return Pixels(bmp);
    }

    private static int DifferentPixels(SKBitmap a, SKBitmap b)
    {
        int n = 0;
        for (int y = 0; y < a.Height; y++)
            for (int x = 0; x < a.Width; x++)
            {
                SKColor p = a.GetPixel(x, y), q = b.GetPixel(x, y);
                if (Math.Max(Math.Abs(p.Red - q.Red), Math.Max(Math.Abs(p.Green - q.Green), Math.Abs(p.Blue - q.Blue))) > 64) n++;
            }
        return n;
    }

    private static readonly (CollectionOrder Order, bool Odd)[] OrderStates =
        [(CollectionOrder.Duplex, false), (CollectionOrder.Duplex, true), (CollectionOrder.Direct, false), (CollectionOrder.Direct, true)];

    /// <summary>T72: the order state icon draws its four states (duplex / direct x odd allowed or not) differently, in
    /// light and dark; its strokes (text colour, accent arrow) stand out from the bar and page colours at 3:1 or more;
    /// its accessible name and tooltip say the order and the odd-page choice in Chinese and English.</summary>
    private static void T72OrderIconDrawing()
    {
        int fewest = int.MaxValue;
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            var colours = LeafColors.For(theme);
            Color text = colours["Text"], accent = colours["Accent"];
            foreach (string back in new[] { "Bar", "Page", "Card" })
            {
                double c1 = LeafColors.Contrast(text, colours[back]), c2 = LeafColors.Contrast(accent, colours[back]);
                True(c1 >= 3 && c2 >= 3, $"{theme} strokes on {back}: text {c1:0.00}, accent {c2:0.00} (>= 3)");
            }
            var shots = OrderStates.Select(s => RenderOrderIcon(s.Order, s.Odd, 48, text, accent, colours["Bar"])).ToList();
            try
            {
                for (int i = 0; i < shots.Count; i++)
                {
                    int ink = DifferentPixels(shots[i], RenderOrderIcon(CollectionOrder.Duplex, false, 48, colours["Bar"], colours["Bar"], colours["Bar"]));
                    True(ink >= 60, $"{theme} {OrderStates[i]} draws something ({ink} px)");
                    for (int j = i + 1; j < shots.Count; j++)
                    {
                        int d = DifferentPixels(shots[i], shots[j]);
                        fewest = Math.Min(fewest, d);
                        True(d >= 20, $"{theme} {OrderStates[i]} and {OrderStates[j]} look different ({d} px)");
                    }
                }
            }
            finally { foreach (var s in shots) s.Dispose(); }
        }
        Measurements["t72_fewest_different_px"] = fewest;

        var icon = new OrderStateIcon();
        foreach (var (order, odd) in OrderStates)
        {
            icon.SetState(order, odd, animate: false);
            foreach (bool english in new[] { false, true })
            {
                icon.English = english;
                string lang = english ? ShellText.En : ShellText.Zh;
                string name = AutomationProperties.GetName(icon) ?? "";
                True(name.Contains(ShellText.Get(lang, order == CollectionOrder.Duplex ? "collection.order.duplex" : "collection.order.direct"), StringComparison.Ordinal)
                     && name.Contains(ShellText.Get(lang, odd ? "ordericon.odd_on" : "ordericon.odd_off"), StringComparison.Ordinal),
                    $"accessible name {order}/{odd}/{lang}: {name}");
                Eq(name, ToolTip.GetTip(icon) as string, "tooltip = accessible name");
            }
            icon.English = false;
        }
    }

    /// <summary>T73: changing the order draws the new arrow and stops within 0.6 s; turning odd pages on or off plays
    /// the short change; no timer while still; with animations off (or animate: false) no in-between frame; no UI
    /// slice of 0.1 s or more.</summary>
    private static void T73OrderIconAnimation()
    {
        double before = _maxUiSlice;
        _maxUiSlice = 0;
        var prefs = TestPrefs(ShellSettings.AnimationsOn);
        var icon = new OrderStateIcon { Width = 48, Height = 48, AnimationsEnabled = () => prefs.AnimationsEnabled };
        var window = new Window { Width = 300, Height = 200, Content = new Border { Child = icon } };
        window.Show();
        Pump(() => true);
        try
        {
            True(!icon.TimerRunning, "no timer when shown");
            var sw = Stopwatch.StartNew();
            icon.SetState(CollectionOrder.Direct, false);
            True(icon.TimerRunning, "a new order animates");
            Eq(OrderStateIcon.OrderSeconds, icon.Duration, "order change length");
            Pump(() => !icon.TimerRunning, 5);
            double order = sw.Elapsed.TotalSeconds;
            True(order <= 0.6 + 0.15, $"order animation stopped in {order:0.000}s (0.6 s plus pump slack)");
            True(icon.InBetweenFrames > 0 && icon.Progress == 1, "in-between frames, ends on the last frame");

            sw.Restart();
            icon.SetState(CollectionOrder.Direct, true);
            True(icon.TimerRunning, "odd pages on animates");
            Eq(OrderStateIcon.OddSeconds, icon.Duration, "odd change length");
            Pump(() => !icon.TimerRunning, 5);
            True(sw.Elapsed.TotalSeconds <= 0.6 + 0.15, "odd animation stopped");

            icon.SetState(CollectionOrder.Duplex, true, animate: false);
            True(!icon.TimerRunning && icon.InBetweenFrames == 0 && icon.Progress == 1, "animate: false jumps");
            var idle = Stopwatch.StartNew();
            Pump(() => idle.Elapsed.TotalSeconds > 1);
            True(!icon.TimerRunning, "no timer while still");

            prefs.Animations = ShellSettings.AnimationsOff;
            icon.SetState(CollectionOrder.Direct, false);
            True(!icon.TimerRunning && icon.InBetweenFrames == 0 && icon.Progress == 1, "animation off: no in-between frame");
            Eq(CollectionOrder.Direct, icon.Order, "state applied");
            True(!icon.AllowOdd, "odd applied");
            Measurements["t73_order_s"] = Math.Round(order, 3);
            Measurements["t73_max_slice_s"] = Math.Round(_maxUiSlice, 3);
            True(_maxUiSlice < 0.1, $"longest UI slice {_maxUiSlice:0.000}s < 0.1 s");
        }
        finally
        {
            window.Close();
            _maxUiSlice = Math.Max(before, _maxUiSlice);
        }
    }

    private static readonly string[] OldCollectionNames =
    [
        CollectionPage.Names.ChooseFolder, CollectionPage.Names.AddFiles, CollectionPage.Names.Prefix, CollectionPage.Names.OrderDuplex,
        CollectionPage.Names.OrderDirect, CollectionPage.Names.AllowOdd, CollectionPage.Names.Detection, CollectionPage.Names.Pages,
        CollectionPage.Names.MoveUp, CollectionPage.Names.MoveDown, CollectionPage.Names.Remove, CollectionPage.Names.Preview,
        CollectionPage.Names.OutputFolder, CollectionPage.Names.OutputName, CollectionPage.Names.Quality, CollectionPage.Names.RasterScans,
        CollectionPage.Names.SearchableOcr, CollectionPage.Names.Export, CollectionPage.Names.Status,
        CollectionPage.Names.WatermarkEnabled, CollectionPage.Names.WatermarkSettings, CollectionPage.Names.WatermarkSummary,
        CollectionPage.Names.HeaderFooterEnabled, CollectionPage.Names.HeaderFooterSettings, CollectionPage.Names.HeaderFooterSummary,
    ];

    /// <summary>T74: ①'s flow layout: every old name is still there with its type, and the new ones; the 220 px settings
    /// column is gone (each old setting lives in its rail segment); pages 200 wide; the preview at least 20 % wider than
    /// R1's; the source bar's buttons and the page buttons are Leaf buttons with a tooltip, an accessible name and a
    /// 40 px target ("choose folder" primary, the rest icons); the prefix box has an accessible name; "export PDF" is
    /// the primary Leaf button right of the rail; the rail is under the preview and the status line under the rail, with
    /// "sign this file" on the status line; the detection line is a pill; real Tab walks the source bar in order and
    /// reaches the rail, where Right / Enter / Esc work; at 1024 px wide nothing leaves the page.</summary>
    private static void T74CollectionLayout()
    {
        var (window, vm, page, engine) = OpenR3("collection74");
        try
        {
            var image = Named<Image>(page, CollectionPage.Names.Preview);
            double preview = (image.GetVisualParent() as Control)?.Bounds.Width ?? 0;
            Measurements["t74_preview_width"] = Math.Round(preview, 1);
            var names = page.GetVisualDescendants().OfType<Control>().Select(x => x.Name).Where(n => n is not null).ToHashSet();
            var expected = new List<string>(OldCollectionNames)
            {
                CollectionPage.Names.SourceBar, CollectionPage.Names.PageActions, CollectionPage.Names.PreviewArea, CollectionPage.Names.Rail,
                CollectionPage.Names.OrderIcon, CollectionPage.Names.BrowseOutput,
            };
            foreach (string name in expected) True(names.Contains(name), "control " + name);
            foreach (var (name, type) in new (string, Type)[]
            {
                (CollectionPage.Names.ChooseFolder, typeof(Button)), (CollectionPage.Names.AddFiles, typeof(Button)), (CollectionPage.Names.Prefix, typeof(TextBox)),
                (CollectionPage.Names.OrderDuplex, typeof(RadioButton)), (CollectionPage.Names.OrderDirect, typeof(RadioButton)), (CollectionPage.Names.AllowOdd, typeof(CheckBox)),
                (CollectionPage.Names.Quality, typeof(ComboBox)), (CollectionPage.Names.RasterScans, typeof(CheckBox)), (CollectionPage.Names.SearchableOcr, typeof(CheckBox)),
                (CollectionPage.Names.WatermarkEnabled, typeof(CheckBox)), (CollectionPage.Names.WatermarkSettings, typeof(Button)),
                (CollectionPage.Names.HeaderFooterEnabled, typeof(CheckBox)), (CollectionPage.Names.HeaderFooterSettings, typeof(Button)),
                (CollectionPage.Names.OutputFolder, typeof(TextBox)), (CollectionPage.Names.OutputName, typeof(TextBox)), (CollectionPage.Names.Export, typeof(Button)),
                (CollectionPage.Names.MoveUp, typeof(Button)), (CollectionPage.Names.MoveDown, typeof(Button)), (CollectionPage.Names.Remove, typeof(Button)),
                (CollectionPage.Names.Preview, typeof(Image)), (CollectionPage.Names.Status, typeof(TextBlock)), (CollectionPage.Names.Detection, typeof(TextBlock)),
            })
                True(type.IsInstanceOfType(Named<Control>(page, name)), $"{name} is still a {type.Name}");

            var rail = Named<ActionRail>(page, CollectionPage.Names.Rail);
            Eq(4, rail.Segments.Count, "four rail segments");
            var icon = Named<OrderStateIcon>(page, CollectionPage.Names.OrderIcon);
            True(icon.GetVisualAncestors().Contains(rail.Chip(CollectionPage.Names.RailOrder)), "the order icon is on the order segment's chip");
            foreach (var (name, segment) in CollectionPage.Names.SegmentOf)
            {
                rail.Expand(segment);
                Pump(() => true);
                var c = Named<Control>(page, name);
                True(c.GetVisualAncestors().Contains(rail) && c.IsEffectivelyVisible, $"{name} shown in rail segment {segment}");
            }
            rail.Collapse();
            Pump(() => true);
            True(!page.GetVisualDescendants().OfType<Control>().Any(c => c.Width is 220 or 230), "no 220 px settings column, no 230 px page column");
            Eq(200.0, Named<Control>(page, CollectionPage.Names.Pages).Bounds.Width, "pages 200 wide");
            True(ReferenceEquals(image.GetVisualParent(), Named<Control>(page, CollectionPage.Names.PreviewArea)), "the preview fills the preview area");
            Measurements["t74_preview_gain"] = Math.Round(preview / R1PreviewWidth - 1, 3);
            True(preview >= 1.2 * R1PreviewWidth, $"preview {preview:0} px at least 20 % wider than R1's {R1PreviewWidth:0}");

            var source = Named<Control>(page, CollectionPage.Names.SourceBar);
            foreach (string name in CollectionPage.Names.SourceItems.Concat(CollectionPage.Names.PageItems))
            {
                var c = Named<Control>(page, name);
                True(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(c)), name + " accessible name");
                if (c is not Button) continue;
                True(ToolTip.GetTip(c) is string { Length: > 0 }, name + " tooltip");
                True(c.Bounds.Width >= 40 && c.Bounds.Height >= 40, $"{name} 40 px ({c.Bounds})");
                var kind = name == CollectionPage.Names.ChooseFolder ? LeafButtonKind.Primary : LeafButtonKind.Icon;
                True(c is LeafButton lb && lb.Kind == kind, $"{name} is a Leaf {kind} button");
            }
            foreach (string name in CollectionPage.Names.SourceItems)
                True(Named<Control>(page, name).GetVisualAncestors().Contains(source), name + " on the source bar");
            var pageActions = Named<Control>(page, CollectionPage.Names.PageActions);
            foreach (string name in CollectionPage.Names.PageItems)
                True(Named<Control>(page, name).GetVisualAncestors().Contains(pageActions), name + " under the page list");
            True(BoxIn(pageActions, page).Y >= BoxIn(Named<Control>(page, CollectionPage.Names.Pages), page).Bottom - 1, "page buttons under the page list");
            True(Named<Control>(page, CollectionPage.Names.Detection).GetVisualAncestors().Any(a => a is LeafPill), "the detection line is a pill");

            var export = Named<Button>(page, CollectionPage.Names.Export);
            True(export is LeafButton { Kind: LeafButtonKind.Primary }, "export is the primary Leaf button");
            True(!export.GetVisualAncestors().Contains(rail), "export is not inside the rail");
            var railBox = BoxIn(rail, page);
            var exportBox = BoxIn(export, page);
            var statusBox = BoxIn(Named<Control>(page, CollectionPage.Names.Status), page);
            var previewBox = BoxIn(Named<Control>(page, CollectionPage.Names.PreviewArea), page);
            True(exportBox.X >= railBox.Right - 1, $"export right of the rail ({exportBox} / {railBox})");
            True(railBox.Y >= previewBox.Bottom - 1, $"the rail under the preview ({railBox} / {previewBox})");
            True(statusBox.Y >= railBox.Bottom - 1, $"status under the rail ({statusBox} / {railBox})");
            var sign = Named<Control>(page, CollectionPage.Names.SignExport);
            True(sign.GetVisualParent() == Named<Control>(page, CollectionPage.Names.Status).GetVisualParent()
                 || sign.GetVisualAncestors().Contains(Named<Control>(page, CollectionPage.Names.Status).GetVisualParent()!), "sign-this-file on the status line");

            // real Tab: the source bar in order, then on to the rail
            var first = Named<Control>(page, CollectionPage.Names.ChooseFolder);
            first.Focus(NavigationMethod.Tab);
            var seen = new List<string> { first.Name! };
            for (int i = 0; i < 80 && !ReferenceEquals(Focused(window), rail); i++)
            {
                Press(window, Avalonia.Input.Key.Tab, PhysicalKey.Tab);
                if (Focused(window) is Control { Name: { } n }) seen.Add(n);
            }
            string walk = string.Join(",", seen.Take(40));
            True(ReferenceEquals(Focused(window), rail), "Tab reaches the rail (" + walk + ")");
            var order = CollectionPage.Names.SourceItems.Select(n => seen.IndexOf(n)).ToList();
            True(order.All(x => x >= 0) && order.Zip(order.Skip(1)).All(p => p.First < p.Second), "Tab walks the source bar in order (" + walk + ")");
            Press(window, Avalonia.Input.Key.Right, PhysicalKey.ArrowRight);
            Eq(1, rail.SelectedIndex, "Right on the rail");
            Press(window, Avalonia.Input.Key.Enter, PhysicalKey.Enter);
            Eq(1, rail.ExpandedIndex, "Enter opens");
            Press(window, Avalonia.Input.Key.Escape, PhysicalKey.Escape);
            Eq(-1, rail.ExpandedIndex, "Esc closes");

            window.Width = 1024;
            Pump(() => true);
            double pageRight = page.Bounds.Width;
            foreach (var c in new Control[] { source, rail, export })
            {
                var box = BoxIn(c, page);
                True(box.X >= -1 && box.Right <= pageRight + 1, $"{c.Name} inside the page at 1024 px ({box}, page {pageRight:0})");
            }
            for (int segment = 0; segment < rail.Segments.Count; segment++)
            {
                rail.Expand(segment);
                Pump(() => !rail.TimerRunning, 5);
                foreach (var c in new Control[] { rail, export }.Concat(rail.Segments[segment].Options.GetVisualDescendants().OfType<Control>().Where(x => x.TemplatedParent is null && x.IsEffectivelyVisible && x.Bounds.Width > 0)))
                {
                    var box = BoxIn(c, page);
                    True(box.X >= -1 && box.Right <= pageRight + 1, $"segment {segment} open: {c.Name ?? c.GetType().Name} inside the page at 1024 px ({box}, page {pageRight:0})");
                }
                rail.Collapse();
                Pump(() => !rail.TimerRunning, 5);
            }
        }
        finally { CloseR3(window, vm, engine); }
    }

    /// <summary>T75: the rail by real clicks: the order segment's pills switch the order and the odd-page box, and the
    /// view model, the order icon and the segment's status follow; with an edit to lose, a click asks first and "no"
    /// keeps everything; the enhancement, decoration and output segments' statuses follow their settings; Esc inside a
    /// segment closes it and gives the focus back to the rail.</summary>
    private static void T75CollectionRail()
    {
        string dir = NewDir("collection75");
        var (window, vm, page, engine) = OpenR3("collection75");
        try
        {
            CollectionSources(dir, engine, pictures: 3, pdf: false, width: 600, height: 800);
            var c = page.ViewModel;
            Wait(c.SetFolder(dir));
            Pump(() => c.Document.Pages.Count == 3, 10);
            var rail = Named<ActionRail>(page, CollectionPage.Names.Rail);
            var icon = Named<OrderStateIcon>(page, CollectionPage.Names.OrderIcon);
            string Status(int i) => rail.Segments[i].Status();
            Eq(c.Order, icon.Order, "the icon shows the view model's order");
            True(Status(CollectionPage.Names.RailOrder).Contains(Ui("collection.r3.order.duplex"), StringComparison.Ordinal), "order status: duplex");

            MouseClick(window, rail.Chip(CollectionPage.Names.RailOrder));
            Eq(CollectionPage.Names.RailOrder, rail.ExpandedIndex, "a click opens the order segment");
            var direct = Named<RadioButton>(page, CollectionPage.Names.OrderDirect);
            True(direct.Classes.Contains("segment") && direct.Bounds.Height >= 36, "the order choices are pills");
            MouseClick(window, direct);
            Pump(() => c.Order == CollectionOrder.Direct && !c.Busy, 10); // wait for the list rebuild before the next click
            Eq(CollectionOrder.Direct, icon.Order, "pill: icon");
            True(Status(CollectionPage.Names.RailOrder).Contains(Ui("collection.r3.order.direct"), StringComparison.Ordinal), "order status: direct");
            MouseClick(window, Named<CheckBox>(page, CollectionPage.Names.AllowOdd));
            Pump(() => c.AllowOdd && !c.Busy, 10);
            True(icon.AllowOdd, "odd box: icon");
            True(Status(CollectionPage.Names.RailOrder).Contains(Ui("collection.r3.order.odd"), StringComparison.Ordinal), "order status: odd allowed");
            Eq(Describe(icon), OrderStateIcon.Describe(CollectionOrder.Direct, true, false), "icon text");

            // an edit to lose: the click asks; "no" keeps the order and the edit
            Pump(() => c.Document.Pages.Count > 0, 10);
            string uid = c.Document.Pages[0].Uid;
            c.Document.AddObjects([new DuplexScanPDF.Collection.PageObject(Guid.NewGuid().ToString("N"), uid, "shape", "rect", X: 0.4, Y: 0.4, W: 0.2, H: 0.1)]);
            Window? Dialog() => window.OwnedWindows.FirstOrDefault(w => w.IsVisible);
            MouseClick(window, Named<RadioButton>(page, CollectionPage.Names.OrderDuplex));
            Pump(() => Dialog() is not null, 10);
            Dialog()!.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CollectionConfirmNo").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => Dialog() is null, 10);
            Pump(() => direct.IsChecked == true, 5);
            Eq(CollectionOrder.Direct, c.Order, "no: the order stayed");
            Eq(CollectionOrder.Direct, icon.Order, "no: the icon stayed");
            Eq(1, c.Document.Objects.Count, "no: the edit stayed");

            MouseClick(window, rail.Chip(CollectionPage.Names.RailEnhance));
            Eq(CollectionPage.Names.RailEnhance, rail.ExpandedIndex, "enhancement segment open");
            var quality = Named<ComboBox>(page, CollectionPage.Names.Quality);
            quality.SelectedIndex = 2;
            Pump(() => true);
            Eq(DuplexScanPDF.Collection.ExportOptions.Qualities[2], c.Quality, "quality: view model");
            True(Status(CollectionPage.Names.RailEnhance).Contains(Ui("collection.quality." + DuplexScanPDF.Collection.ExportOptions.Qualities[2]), StringComparison.Ordinal), "enhancement status names the quality");

            MouseClick(window, rail.Chip(CollectionPage.Names.RailDecor));
            True(Status(CollectionPage.Names.RailDecor).Contains(Ui("collection.r3.decor.none"), StringComparison.Ordinal), "decoration status: none");
            MouseClick(window, Named<CheckBox>(page, CollectionPage.Names.WatermarkEnabled));
            Pump(() => c.Watermark.Enabled, 5);
            True(Status(CollectionPage.Names.RailDecor).Contains(Ui("collection.r3.decor.wm"), StringComparison.Ordinal), "decoration status: watermark");
            MouseClick(window, Named<CheckBox>(page, CollectionPage.Names.HeaderFooterEnabled));
            Pump(() => c.HeaderFooter.Enabled, 5);
            True(Status(CollectionPage.Names.RailDecor).Contains(Ui("collection.r3.decor.hf"), StringComparison.Ordinal), "decoration status: page numbers");

            MouseClick(window, rail.Chip(CollectionPage.Names.RailOutput));
            var name = Named<TextBox>(page, CollectionPage.Names.OutputName);
            name.Focus();
            name.Text = "r3-name.pdf";
            Press(window, Avalonia.Input.Key.Escape, PhysicalKey.Escape);
            Eq(-1, rail.ExpandedIndex, "Esc inside a segment closes it");
            Eq(rail, Focused(window), "and the focus goes back to the rail");
            Pump(() => c.OutputName == "r3-name.pdf", 5);
            True(Status(CollectionPage.Names.RailOutput).Contains("r3-name", StringComparison.Ordinal), "output status names the file");

            // every open segment fits inside the window (the decoration options once ran off the bottom edge)
            for (int segment = 0; segment < rail.Segments.Count; segment++)
            {
                rail.Expand(segment);
                Pump(() => !rail.TimerRunning, 5);
                foreach (var control in rail.Segments[segment].Options.GetVisualDescendants().OfType<Control>().Where(x => x.TemplatedParent is null && x.IsEffectivelyVisible && x.Bounds.Height > 0))
                {
                    var corner = control.TranslatePoint(new Point(control.Bounds.Width, control.Bounds.Height), window);
                    True(corner is { } p && p.X <= window.Bounds.Width + 0.5 && p.Y <= window.Bounds.Height + 0.5,
                        $"segment {segment}: {control.Name ?? control.GetType().Name} inside the window");
                }
                rail.Collapse();
                Pump(() => !rail.TimerRunning, 5);
            }
        }
        finally { CloseR3(window, vm, engine); }
    }

    private static string Describe(StateIcon icon) => AutomationProperties.GetName(icon) ?? "";

    /// <summary>T76: exporting shows the progress, its percentage and "cancel" inside the rail (an open segment closes;
    /// the segments cannot open; the settings are disabled); cancel works and the rail comes back; a finished export
    /// brings the rail back with the result on the status line. The watermark and header / footer panels have the Leaf
    /// frame with its close icon, Esc closes them and one closes the other.</summary>
    private static void T76CollectionBusy()
    {
        string dir = NewDir("collection76"), outDir = NewDir("collection76-out");
        var (window, vm, page, engine) = OpenR3("collection76");
        try
        {
            CollectionSources(dir, engine, pictures: 40, pdf: false, width: 1000, height: 1400, jpeg: true);
            var c = page.ViewModel;
            c.SetOutput(outDir, "r3");
            Wait(c.SetFolder(dir));
            Pump(() => true);
            var rail = Named<ActionRail>(page, CollectionPage.Names.Rail);
            var openPanel = page.GetVisualDescendants().OfType<WatermarkPanel>().Single();
            Click(Named<Button>(page, CollectionPage.Names.WatermarkSettings));
            Pump(() => openPanel.IsVisible, 5);
            rail.Expand(CollectionPage.Names.RailOrder);
            Pump(() => true);

            var export = c.Export();
            Pump(() => rail.Busy is not null, 5);
            True(!openPanel.IsVisible, "an open settings panel closes when the export starts");
            var busy = rail.Busy ?? throw new InvalidOperationException("the rail shows no progress");
            Eq(CollectionPage.Names.Busy, busy.Name, "the rail shows the busy strip");
            Eq(-1, rail.ExpandedIndex, "the open segment closed");
            var progress = Named<ProgressBar>(page, CollectionPage.Names.Progress);
            var cancel = Named<Button>(page, CollectionPage.Names.Cancel);
            True(progress.GetVisualAncestors().Contains(rail) && progress.IsEffectivelyVisible, "progress inside the rail");
            True(cancel.GetVisualAncestors().Contains(rail) && cancel.IsEffectivelyVisible && cancel.IsEnabled, "cancel inside the rail");
            True(Named<Control>(page, CollectionPage.Names.ProgressText).GetVisualAncestors().Contains(rail), "percentage inside the rail");
            rail.Expand(CollectionPage.Names.RailEnhance);
            Eq(-1, rail.ExpandedIndex, "segments do not open while exporting");
            True(!Named<Control>(page, CollectionPage.Names.OrderDuplex).IsEnabled && !Named<Control>(page, CollectionPage.Names.ChooseFolder).IsEnabled, "settings disabled");
            Pump(() => c.Progress.Done > 0 || export.IsCompleted, 60);
            string pct = (Named<TextBlock>(page, CollectionPage.Names.ProgressText).Text ?? "");
            True(pct.EndsWith('%'), "percentage shown: " + pct);
            Click(cancel);
            Wait(export, 120);
            Pump(() => rail.Busy is null, 5);
            True(rail.Busy is null, "cancelled: the rail is back");
            Eq(Ui("collection.status.cancelled"), c.Status, "cancelled status");
            True(Named<Control>(page, CollectionPage.Names.OrderDuplex).IsEnabled, "settings enabled again");

            Wait(c.Export(), 300);
            Pump(() => rail.Busy is null, 5);
            True(rail.Busy is null && c.LastExport is not null && File.Exists(c.LastExport.Path), "finished: the rail is back, the file is there: " + c.Status);
            Eq(c.Status, Named<TextBlock>(page, CollectionPage.Names.Status).Text, "the result on the status line");

            // the two Leaf panels
            var wm = page.GetVisualDescendants().OfType<WatermarkPanel>().Single();
            var hf = page.GetVisualDescendants().OfType<HeaderFooterPanel>().Single();
            Click(Named<Button>(page, CollectionPage.Names.WatermarkSettings));
            Pump(() => wm.IsVisible, 5);
            Wait(wm.Pending);
            True(wm.Frame.IsEffectivelyVisible, "watermark panel: Leaf frame");
            Eq(WatermarkPanel.Names.CloseIcon, wm.Frame.CloseButton.Name, "watermark close icon");
            Named<Control>(wm, WatermarkPanel.Names.Opacity).Focus();
            Press(window, Avalonia.Input.Key.Escape, PhysicalKey.Escape);
            True(!wm.IsVisible, "Esc closes the watermark panel");
            Click(Named<Button>(page, CollectionPage.Names.WatermarkSettings));
            Pump(() => wm.IsVisible, 5);
            Click(Named<Button>(page, CollectionPage.Names.HeaderFooterSettings));
            Pump(() => hf.IsVisible, 5);
            True(!wm.IsVisible, "one panel at a time");
            Eq(HeaderFooterPanel.Names.CloseIcon, hf.Frame.CloseButton.Name, "header / footer close icon");
            Click(hf.Frame.CloseButton);
            True(!hf.IsVisible, "the close icon closes");
        }
        finally { CloseR3(window, vm, engine); }
    }

    /// <summary>T77: opening ① (after a first open, which is measured only), switching the order and the odd-page box,
    /// opening every segment and both panels, with interface animation on: each action's longest stretch between two
    /// rendered frames (as T71, user consent 2026-11-19) and every UI slice stay under 0.1 s.</summary>
    private static void T77CollectionSpeed()
    {
        double before = _maxUiSlice;
        string dir = NewDir("collection77");
        var (window, vm, _, engine) = OpenR3("collection77", ShellSettings.AnimationsOn);
        try
        {
            CollectionSources(dir, engine, pictures: 6, pdf: false, width: 600, height: 800);
            vm.Navigate(ShellViewModel.Home);
            Pump(() => true);
            _maxUiSlice = 0;
            var worst = (Seconds: 0.0, What: "");
            var worstWall = (Seconds: 0.0, What: "");
            var frames = new List<long>();
            bool recording = false;
            void NextFrame() => window.RequestAnimationFrame(_ =>
            {
                if (!recording) return;
                frames.Add(Stopwatch.GetTimestamp());
                NextFrame();
            });
            void Time(string what, Action act)
            {
                frames.Clear();
                recording = true;
                NextFrame();
                long start = Stopwatch.GetTimestamp();
                try { act(); }
                finally { recording = false; }
                long end = Stopwatch.GetTimestamp();
                long last = start, longest = 0;
                foreach (long f in frames.Where(f => f > start && f < end).Append(end))
                {
                    longest = Math.Max(longest, f - last);
                    last = f;
                }
                double s = (double)longest / Stopwatch.Frequency, wall = (double)(end - start) / Stopwatch.Frequency;
                if (s > worst.Seconds) worst = (s, what);
                if (wall > worstWall.Seconds) worstWall = (wall, what);
            }
            Time("open collection", () => { vm.Navigate(ShellViewModel.CollectionKey); Pump(() => true); });
            var page = (CollectionPage)((ShellView)window.Content!).CurrentPage!;
            var c = page.ViewModel;
            Wait(c.SetFolder(dir));
            Pump(() => true);
            var rail = Named<ActionRail>(page, CollectionPage.Names.Rail);
            var icon = Named<OrderStateIcon>(page, CollectionPage.Names.OrderIcon);
            Time("open order segment", () => MouseClick(window, rail.Chip(CollectionPage.Names.RailOrder)));
            Pump(() => !rail.TimerRunning, 5);
            Time("direct order", () => { MouseClick(window, Named<RadioButton>(page, CollectionPage.Names.OrderDirect)); Pump(() => c.Order == CollectionOrder.Direct && !c.Busy, 10); });
            Pump(() => !icon.TimerRunning, 5);
            Time("odd pages", () => { MouseClick(window, Named<CheckBox>(page, CollectionPage.Names.AllowOdd)); Pump(() => c.AllowOdd && !c.Busy, 10); });
            Pump(() => !icon.TimerRunning, 5);
            Time("duplex order", () => { MouseClick(window, Named<RadioButton>(page, CollectionPage.Names.OrderDuplex)); Pump(() => c.Order == CollectionOrder.Duplex && !c.Busy, 10); });
            Pump(() => !icon.TimerRunning, 5);
            foreach (int segment in new[] { CollectionPage.Names.RailEnhance, CollectionPage.Names.RailDecor, CollectionPage.Names.RailOutput })
            {
                Time("open segment " + segment, () => MouseClick(window, rail.Chip(segment)));
                Pump(() => !rail.TimerRunning, 5);
            }
            var wm = page.GetVisualDescendants().OfType<WatermarkPanel>().Single();
            Time("watermark panel", () => { Click(Named<Button>(page, CollectionPage.Names.WatermarkSettings)); Pump(() => true); });
            Wait(wm.Pending);
            Pump(() => !wm.Frame.TimerRunning, 5);
            var hf = page.GetVisualDescendants().OfType<HeaderFooterPanel>().Single();
            Time("header / footer panel", () => { Click(Named<Button>(page, CollectionPage.Names.HeaderFooterSettings)); Pump(() => true); });
            Wait(hf.Pending);
            Pump(() => !hf.Frame.TimerRunning, 5);
            Measurements["t77_worst_action_s"] = Math.Round(worst.Seconds, 3);
            Measurements["t77_worst_action"] = worst.What;
            Measurements["t77_worst_action_wall_s"] = Math.Round(worstWall.Seconds, 3);
            Measurements["t77_worst_action_wall"] = worstWall.What;
            Measurements["t77_max_slice_s"] = Math.Round(_maxUiSlice, 3);
            True(worst.Seconds < 0.1, $"slowest action {worst.What} {worst.Seconds:0.000}s < 0.1 s");
            True(_maxUiSlice < 0.1, $"longest UI slice {_maxUiSlice:0.000}s < 0.1 s");
        }
        finally { CloseR3(window, vm, engine); _maxUiSlice = Math.Max(before, _maxUiSlice); }
    }
}
