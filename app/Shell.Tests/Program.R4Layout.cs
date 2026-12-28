using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Notes.UI;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Collection;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Repair;
using DuplexScanPDF.Shell.UI.Restore;
using DuplexScanPDF.Shell.UI.Workspace;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.10 R4 T79-T82, T84, T85: ② and ⑥ in the flow layout (contract
/// `_handoff/S4_10_R4_CODEX_DISPATCH_zh_TW.md`). Written by Claude before the pages; the implementing branches do not
/// change these.</summary>
internal static partial class Program
{
    /// <summary>②'s canvas width and ⑥'s preview area width in the 1280 x 820 test window before R4 (probe on branch
    /// s4.10-r4, 2026-11-19: canvas 670.0 px; ⑥'s centre panel 770.0 px); at the same probe ②'s export button ended at
    /// y = 878, below the 820 px window.</summary>
    private const double R3RepairCanvasWidth = 670, R3RestorePreviewWidth = 770;

    private static (Window Window, ShellViewModel Vm, RepairPage Page, EngineHost Engine) OpenR4Repair(string tag, string animations = ShellSettings.AnimationsOff)
    {
        var engine = RealEngine();
        var (window, vm, _, page) = OpenRepair(engine, NewDir(tag + "-shell"));
        vm.Prefs.Animations = animations;
        vm.Prefs.Theme = ShellSettings.ThemeLight;
        Pump(() => true);
        return (window, vm, page, engine);
    }

    private static (Window Window, ShellViewModel Vm, RestorePage Page, EngineHost Engine) OpenR4Restore(string animations = ShellSettings.AnimationsOff)
    {
        var engine = RealEngine();
        var (window, vm, _, page) = OpenRestore(engine);
        vm.Prefs.Animations = animations;
        vm.Prefs.Theme = ShellSettings.ThemeLight;
        Pump(() => true);
        return (window, vm, page, engine);
    }

    private static readonly string[] OldRepairNames =
    [
        RepairPage.Names.ChooseFolder, RepairPage.Names.AddFiles, RepairPage.Names.ChooseSupplement, RepairPage.Names.OrderDuplex,
        RepairPage.Names.OrderDirect, RepairPage.Names.AllowOdd, RepairPage.Names.Undo, RepairPage.Names.Redo, RepairPage.Names.Reset,
        RepairPage.Names.Pages, RepairPage.Names.Supplement, RepairPage.Names.InsertAfterCurrent, RepairPage.Names.DeletePages,
        RepairPage.Names.DuplicatePages, RepairPage.Names.Canvas, RepairPage.Names.AddPicture, RepairPage.Names.AddShape,
        RepairPage.Names.Stroke, RepairPage.Names.Fill, RepairPage.Names.StrokeWidth, RepairPage.Names.StrokeStyle, RepairPage.Names.Opacity,
        RepairPage.Names.RemoveObject, RepairPage.Names.OutputFolder, RepairPage.Names.OutputName, RepairPage.Names.Export, RepairPage.Names.Status,
    ];

    /// <summary>Every icon button: an accessible name, a tooltip, a 40 px target and the expected Leaf kind.</summary>
    private static void LeafButtons(Control page, IEnumerable<string> names, string primary)
    {
        foreach (string name in names)
        {
            var c = Named<Control>(page, name);
            True(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(c)), name + " accessible name");
            True(ToolTip.GetTip(c) is string { Length: > 0 }, name + " tooltip");
            True(c.Bounds.Width >= 40 && c.Bounds.Height >= 40, $"{name} 40 px ({c.Bounds})");
            var kind = name == primary ? LeafButtonKind.Primary : LeafButtonKind.Icon;
            True(c is LeafButton lb && lb.Kind == kind, $"{name} is a Leaf {kind} button");
        }
    }

    /// <summary>Real Tab from <paramref name="first"/> reaches <paramref name="rail"/>, passing <paramref name="order"/>
    /// in that order; then Right / Enter / Esc work on the rail.</summary>
    private static void TabToRail(Window window, Control page, ActionRail rail, IReadOnlyList<string> order)
    {
        var first = Named<Control>(page, order[0]);
        first.Focus(NavigationMethod.Tab);
        var seen = new List<string> { first.Name! };
        for (int i = 0; i < 100 && !ReferenceEquals(Focused(window), rail); i++)
        {
            Press(window, Avalonia.Input.Key.Tab, PhysicalKey.Tab);
            if (Focused(window) is Control { Name: { } n }) seen.Add(n);
        }
        string walk = string.Join(",", seen.Take(50));
        True(ReferenceEquals(Focused(window), rail), "Tab reaches the rail (" + walk + ")");
        var at = order.Select(n => seen.IndexOf(n)).ToList();
        True(at.All(x => x >= 0) && at.Zip(at.Skip(1)).All(p => p.First < p.Second), "Tab walks in order (" + walk + ")");
        Press(window, Avalonia.Input.Key.Right, PhysicalKey.ArrowRight);
        Eq(1, rail.SelectedIndex, "Right on the rail");
        Press(window, Avalonia.Input.Key.Enter, PhysicalKey.Enter);
        Eq(1, rail.ExpandedIndex, "Enter opens");
        Press(window, Avalonia.Input.Key.Escape, PhysicalKey.Escape);
        Eq(-1, rail.ExpandedIndex, "Esc closes");
    }

    /// <summary>At <paramref name="width"/> px the given controls, and with each segment open the rail, the buttons
    /// right of it and the segment's own controls, stay inside the page.</summary>
    private static void FitsAt(Window window, Control page, ActionRail rail, double width, params Control[] always)
    {
        window.Width = width;
        Pump(() => true);
        double right = page.Bounds.Width;
        foreach (var c in always.Append(rail))
        {
            var box = BoxIn(c, page);
            True(box.X >= -1 && box.Right <= right + 1, $"{c.Name} inside the page at {width:0} px ({box}, page {right:0})");
        }
        for (int segment = 0; segment < rail.Segments.Count; segment++)
        {
            rail.Expand(segment);
            Pump(() => !rail.TimerRunning, 5);
            foreach (var c in always.Append(rail).Concat(rail.Segments[segment].Options.GetVisualDescendants().OfType<Control>()
                         .Where(x => x.TemplatedParent is null && x.IsEffectivelyVisible && x.Bounds.Width > 0)))
            {
                var box = BoxIn(c, page);
                True(box.X >= -1 && box.Right <= right + 1, $"segment {segment} open: {c.Name ?? c.GetType().Name} inside the page at {width:0} px ({box}, page {right:0})");
                var corner = c.TranslatePoint(new Point(c.Bounds.Width, c.Bounds.Height), window);
                True(corner is { } p && p.Y <= window.Bounds.Height + 0.5, $"segment {segment} open: {c.Name ?? c.GetType().Name} inside the window's height");
            }
            rail.Collapse();
            Pump(() => !rail.TimerRunning, 5);
        }
    }

    /// <summary>T79: ②'s flow layout. Every old name is still there with its type, and the new ones; the 230 px
    /// settings column is gone (each old setting lives in its rail segment: order, shape style, output); the canvas
    /// fills the canvas area, at least 20 % wider than before R4; the source bar, the tool pill and the list buttons
    /// are Leaf buttons with a tooltip, an accessible name and a 40 px target ("choose folder" primary); "export PDF"
    /// is the primary Leaf button right of the rail and, with the rail and the status line, inside the 820 px window
    /// (before R4 it ended at y = 878); real Tab walks the source bar and the tool pill in order and reaches the rail;
    /// at 1024 px wide nothing leaves the page, with every segment open too.</summary>
    private static void T79RepairLayout()
    {
        var (window, vm, page, engine) = OpenR4Repair("repair79");
        try
        {
            var names = page.GetVisualDescendants().OfType<Control>().Select(x => x.Name).Where(n => n is not null).ToHashSet();
            foreach (string name in OldRepairNames.Concat(new[]
                     {
                         RepairPage.Names.SourceBar, RepairPage.Names.Tools, RepairPage.Names.PageActions, RepairPage.Names.SupplementActions,
                         RepairPage.Names.CanvasArea, RepairPage.Names.Rail, RepairPage.Names.OrderIcon, RepairPage.Names.StyleIcon,
                     }))
                True(names.Contains(name), "control " + name);
            foreach (var (name, type) in new (string, Type)[]
            {
                (RepairPage.Names.ChooseFolder, typeof(Button)), (RepairPage.Names.AddFiles, typeof(Button)), (RepairPage.Names.ChooseSupplement, typeof(Button)),
                (RepairPage.Names.OrderDuplex, typeof(RadioButton)), (RepairPage.Names.OrderDirect, typeof(RadioButton)), (RepairPage.Names.AllowOdd, typeof(CheckBox)),
                (RepairPage.Names.Undo, typeof(Button)), (RepairPage.Names.Redo, typeof(Button)), (RepairPage.Names.Reset, typeof(Button)),
                (RepairPage.Names.AddPicture, typeof(Button)), (RepairPage.Names.AddShape, typeof(Button)), (RepairPage.Names.RemoveObject, typeof(Button)),
                (RepairPage.Names.DeletePages, typeof(Button)), (RepairPage.Names.DuplicatePages, typeof(Button)), (RepairPage.Names.InsertAfterCurrent, typeof(Button)),
                (RepairPage.Names.Stroke, typeof(ComboBox)), (RepairPage.Names.Fill, typeof(ComboBox)), (RepairPage.Names.StrokeWidth, typeof(NumericUpDown)),
                (RepairPage.Names.StrokeStyle, typeof(ComboBox)), (RepairPage.Names.Opacity, typeof(NumericUpDown)),
                (RepairPage.Names.OutputFolder, typeof(TextBox)), (RepairPage.Names.OutputName, typeof(TextBox)), (RepairPage.Names.Export, typeof(Button)),
                (RepairPage.Names.Status, typeof(TextBlock)), (RepairPage.Names.Pages, typeof(PageGrid)), (RepairPage.Names.Supplement, typeof(PageGrid)),
            })
                True(type.IsInstanceOfType(Named<Control>(page, name)), $"{name} is still a {type.Name}");

            var rail = Named<ActionRail>(page, RepairPage.Names.Rail);
            Eq(3, rail.Segments.Count, "three rail segments");
            True(rail.CompactWhenOpen, "the other segments show only icons while one is open");
            True(Named<OrderStateIcon>(page, RepairPage.Names.OrderIcon).GetVisualAncestors().Contains(rail.Chip(RepairPage.Names.RailOrder)), "order icon on the order chip");
            True(Named<ShapeStyleIcon>(page, RepairPage.Names.StyleIcon).GetVisualAncestors().Contains(rail.Chip(RepairPage.Names.RailStyle)), "style icon on the style chip");
            foreach (var (name, segment) in RepairPage.Names.SegmentOf)
            {
                rail.Expand(segment);
                Pump(() => true);
                var c = Named<Control>(page, name);
                True(c.GetVisualAncestors().Contains(rail) && c.IsEffectivelyVisible, $"{name} shown in rail segment {segment}");
            }
            rail.Collapse();
            Pump(() => true);
            True(!page.GetVisualDescendants().OfType<Control>().Any(c => c.Width is 230), "no 230 px settings column");

            var canvas = Named<Control>(page, RepairPage.Names.Canvas);
            True(ReferenceEquals(canvas.GetVisualParent(), Named<Control>(page, RepairPage.Names.CanvasArea)), "the canvas fills the canvas area");
            double width = canvas.Bounds.Width;
            Measurements["t79_canvas_width"] = Math.Round(width, 1);
            Measurements["t79_canvas_gain"] = Math.Round(width / R3RepairCanvasWidth - 1, 3);
            True(width >= 1.2 * R3RepairCanvasWidth, $"canvas {width:0} px at least 20 % wider than {R3RepairCanvasWidth:0}");

            var source = Named<Control>(page, RepairPage.Names.SourceBar);
            var tools = Named<Control>(page, RepairPage.Names.Tools);
            LeafButtons(page, RepairPage.Names.SourceItems.Concat(RepairPage.Names.ToolItems).Concat(RepairPage.Names.PageItems), RepairPage.Names.ChooseFolder);
            foreach (string name in RepairPage.Names.SourceItems) True(Named<Control>(page, name).GetVisualAncestors().Contains(source), name + " on the source bar");
            foreach (string name in RepairPage.Names.ToolItems) True(Named<Control>(page, name).GetVisualAncestors().Contains(tools), name + " in the tool pill");
            var pageActions = Named<Control>(page, RepairPage.Names.PageActions);
            var suppActions = Named<Control>(page, RepairPage.Names.SupplementActions);
            True(Named<Control>(page, RepairPage.Names.DeletePages).GetVisualAncestors().Contains(pageActions)
                 && Named<Control>(page, RepairPage.Names.DuplicatePages).GetVisualAncestors().Contains(pageActions), "page buttons under the page list");
            True(Named<Control>(page, RepairPage.Names.InsertAfterCurrent).GetVisualAncestors().Contains(suppActions), "insert under the supplement list");
            True(BoxIn(pageActions, page).Y >= BoxIn(Named<Control>(page, RepairPage.Names.Pages), page).Bottom - 1, "page buttons below the page list");
            True(BoxIn(suppActions, page).Y >= BoxIn(Named<Control>(page, RepairPage.Names.Supplement), page).Bottom - 1, "supplement buttons below the supplement list");

            var export = Named<Button>(page, RepairPage.Names.Export);
            True(export is LeafButton { Kind: LeafButtonKind.Primary }, "export is the primary Leaf button");
            True(!export.GetVisualAncestors().Contains(rail), "export is not inside the rail");
            var railBox = BoxIn(rail, page);
            var exportBox = BoxIn(export, page);
            var statusBox = BoxIn(Named<Control>(page, RepairPage.Names.Status), page);
            True(exportBox.X >= railBox.Right - 1, $"export right of the rail ({exportBox} / {railBox})");
            True(railBox.Y >= BoxIn(Named<Control>(page, RepairPage.Names.CanvasArea), page).Bottom - 1, "the rail under the canvas");
            True(statusBox.Y >= railBox.Bottom - 1, "status under the rail");
            foreach (var c in new Control[] { export, rail, Named<Control>(page, RepairPage.Names.Status) })
            {
                var bottom = c.TranslatePoint(new Point(0, c.Bounds.Height), window);
                True(bottom is { } b && b.Y <= window.Bounds.Height + 0.5, $"{c.Name} inside the 820 px window (bottom {bottom})");
            }

            // real Tab skips disabled buttons (undo / redo with no history, remove object with nothing selected)
            TabToRail(window, page, rail, [.. RepairPage.Names.SourceItems.Concat(RepairPage.Names.ToolItems).Where(n => Named<Control>(page, n).IsEnabled)]);
            FitsAt(window, page, rail, 1024, source, tools, export);
        }
        finally { CloseR3(window, vm, engine); }
    }

    /// <summary>T80: ②'s rail by real clicks. The order segment's pills switch the order and the odd-page box (the
    /// view model, the order icon and the status follow); with an edit to lose, a click asks first and "no" keeps
    /// everything; the five shape settings change the view model's style, the style icon and the status; the output
    /// name follows; Esc inside a segment closes it and gives the focus back to the rail.</summary>
    private static void T80RepairRail()
    {
        string dir = NewDir("repair80");
        var (window, vm, page, engine) = OpenR4Repair("repair80");
        try
        {
            CollectionSources(dir, engine, pictures: 3, pdf: false, width: 600, height: 800);
            var r = page.ViewModel;
            var c = r.Shared;
            Wait(c.SetFolder(dir));
            Pump(() => c.Document.Pages.Count == 3 && !c.Busy, 10);
            var rail = Named<ActionRail>(page, RepairPage.Names.Rail);
            var icon = Named<OrderStateIcon>(page, RepairPage.Names.OrderIcon);
            var styleIcon = Named<ShapeStyleIcon>(page, RepairPage.Names.StyleIcon);
            string Status(int i) => rail.Segments[i].Status();
            Eq(c.Order, icon.Order, "the order icon shows the view model's order");

            MouseClick(window, rail.Chip(RepairPage.Names.RailOrder));
            Eq(RepairPage.Names.RailOrder, rail.ExpandedIndex, "a click opens the order segment");
            var direct = Named<RadioButton>(page, RepairPage.Names.OrderDirect);
            MouseClick(window, direct);
            Pump(() => c.Order == CollectionOrder.Direct && !c.Busy, 10); // wait for the list rebuild before the next click
            Eq(CollectionOrder.Direct, icon.Order, "pill: icon");
            True(Status(RepairPage.Names.RailOrder).Contains(Ui("collection.r3.order.direct"), StringComparison.Ordinal), "order status: direct");
            MouseClick(window, Named<CheckBox>(page, RepairPage.Names.AllowOdd));
            Pump(() => c.AllowOdd && !c.Busy, 10);
            True(icon.AllowOdd, "odd box: icon");
            True(Status(RepairPage.Names.RailOrder).Contains(Ui("collection.r3.order.odd"), StringComparison.Ordinal), "order status: odd allowed");

            Pump(() => c.Document.Pages.Count > 0, 10);
            r.AddShape("rect", 0.3, 0.3, 0.2, 0.1);
            Window? Dialog() => window.OwnedWindows.FirstOrDefault(w => w.IsVisible);
            MouseClick(window, Named<RadioButton>(page, RepairPage.Names.OrderDuplex));
            Pump(() => Dialog() is not null, 10);
            Dialog()!.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CollectionConfirmNo").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => Dialog() is null, 10);
            Pump(() => direct.IsChecked == true, 5);
            Eq(CollectionOrder.Direct, c.Order, "no: the order stayed");
            Eq(CollectionOrder.Direct, icon.Order, "no: the icon stayed");
            Eq(1, c.Document.Objects.Count, "no: the shape stayed");

            MouseClick(window, rail.Chip(RepairPage.Names.RailStyle));
            Eq(RepairPage.Names.RailStyle, rail.ExpandedIndex, "style segment open");
            r.SelectObject(null);
            Named<ComboBox>(page, RepairPage.Names.Stroke).SelectedItem = "#e53935";
            Named<ComboBox>(page, RepairPage.Names.Fill).SelectedItem = "#fdd835";
            Named<NumericUpDown>(page, RepairPage.Names.StrokeWidth).Value = 10;
            Named<ComboBox>(page, RepairPage.Names.StrokeStyle).SelectedItem = "dash";
            Named<NumericUpDown>(page, RepairPage.Names.Opacity).Value = 60;
            Pump(() => true);
            Eq("#e53935|#fdd835|10|dash|60", $"{r.Style.Stroke}|{r.Style.Fill}|{r.Style.StrokeWidth}|{r.Style.StrokeStyle}|{r.Style.Opacity}", "style: view model");
            Eq(new ShapeStyle("#e53935", "#fdd835", 10, "dash", 60), styleIcon.Style, "style: icon");
            string style = Status(RepairPage.Names.RailStyle);
            True(style.Contains(Ui("shapeicon.colour.#e53935"), StringComparison.Ordinal) && style.Contains("10", StringComparison.Ordinal), "style status: " + style);

            MouseClick(window, rail.Chip(RepairPage.Names.RailOutput));
            var name = Named<TextBox>(page, RepairPage.Names.OutputName);
            name.Focus();
            name.Text = "r4-name.pdf";
            Press(window, Avalonia.Input.Key.Escape, PhysicalKey.Escape);
            Eq(-1, rail.ExpandedIndex, "Esc inside a segment closes it");
            Eq(rail, Focused(window), "and the focus goes back to the rail");
            Pump(() => c.OutputName == "r4-name.pdf", 5);
            True(Status(RepairPage.Names.RailOutput).Contains("r4-name", StringComparison.Ordinal), "output status names the file");
        }
        finally { CloseR3(window, vm, engine); }
    }

    /// <summary>T81: ②'s export shows the progress, its percentage and "cancel" inside the rail (an open segment
    /// closes, the segments cannot open, the settings and tools are disabled); cancel works and the rail comes back; a
    /// finished export brings the rail back with the result on the status line; a list rebuild (an order change) does
    /// not turn the rail into the progress strip.</summary>
    private static void T81RepairBusy()
    {
        string dir = NewDir("repair81"), outDir = NewDir("repair81-out");
        var (window, vm, page, engine) = OpenR4Repair("repair81");
        try
        {
            CollectionSources(dir, engine, pictures: 40, pdf: false, width: 1000, height: 1400, jpeg: true);
            var c = page.ViewModel.Shared;
            c.SetOutput(outDir, "r4");
            Wait(c.SetFolder(dir));
            Pump(() => !c.Busy, 30);
            var rail = Named<ActionRail>(page, RepairPage.Names.Rail);

            var rebuild = c.SetOrder(CollectionOrder.Direct);
            Pump(() => rail.Busy is not null || rebuild.IsCompleted, 10);
            True(rail.Busy is null, "a list rebuild keeps the rail");
            Wait(rebuild);

            rail.Expand(RepairPage.Names.RailStyle);
            Pump(() => true);
            var export = c.Export();
            Pump(() => rail.Busy is not null, 5);
            var busy = rail.Busy ?? throw new InvalidOperationException("the rail shows no progress");
            Eq(RepairPage.Names.Busy, busy.Name, "the rail shows the busy strip");
            Eq(-1, rail.ExpandedIndex, "the open segment closed");
            var progress = Named<ProgressBar>(page, RepairPage.Names.Progress);
            var cancel = Named<Button>(page, RepairPage.Names.Cancel);
            True(progress.GetVisualAncestors().Contains(rail) && progress.IsEffectivelyVisible, "progress inside the rail");
            True(cancel.GetVisualAncestors().Contains(rail) && cancel.IsEffectivelyVisible && cancel.IsEnabled, "cancel inside the rail");
            True(Named<Control>(page, RepairPage.Names.ProgressText).GetVisualAncestors().Contains(rail), "percentage inside the rail");
            rail.Expand(RepairPage.Names.RailOrder);
            Eq(-1, rail.ExpandedIndex, "segments do not open while exporting");
            foreach (string name in new[] { RepairPage.Names.OrderDuplex, RepairPage.Names.ChooseFolder, RepairPage.Names.Stroke, RepairPage.Names.AddPicture })
                True(!Named<Control>(page, name).IsEnabled, name + " disabled while exporting");
            Pump(() => c.Progress.Done > 0 || export.IsCompleted, 60);
            True((Named<TextBlock>(page, RepairPage.Names.ProgressText).Text ?? "").EndsWith('%'), "percentage shown");
            Click(cancel);
            Wait(export, 120);
            Pump(() => rail.Busy is null, 5);
            True(rail.Busy is null, "cancelled: the rail is back");
            True(Named<Control>(page, RepairPage.Names.OrderDuplex).IsEnabled, "settings enabled again");

            Wait(c.Export(), 300);
            Pump(() => rail.Busy is null, 5);
            True(rail.Busy is null && c.LastExport is not null && File.Exists(c.LastExport.Path), "finished: the rail is back, the file is there: " + c.Status);
        }
        finally { CloseR3(window, vm, engine); }
    }

    /// <summary>T82: ⑥'s flow layout. Every name is still there (the S4.8a ones; the light and output drop-downs are
    /// now pill groups under the same names, one pill per mode / format); the 200 px steps column is gone (find, add
    /// box and delete box live in the boxes segment, the light pills in the light segment, the format pills in the
    /// format segment); the sources list is 200 wide; the preview area is at least 15 % wider than before R4; the view
    /// switch is a pill group on the source bar; the hint sits at the bottom of the preview area; "straighten"
    /// (secondary) and "export" (primary) are Leaf buttons right of the rail; real Tab walks the source bar and
    /// reaches the rail; at 1024 px wide nothing leaves the page, with every segment open too.</summary>
    private static void T82RestoreLayout()
    {
        var (window, vm, page, engine) = OpenR4Restore();
        try
        {
            var names = page.GetVisualDescendants().OfType<Control>().Select(x => x.Name).Where(n => n is not null).ToHashSet();
            foreach (string name in new[]
                     {
                         RestorePage.Names.Add, RestorePage.Names.Pdf, RestorePage.Names.Sources, RestorePage.Names.Editor, RestorePage.Names.Result,
                         RestorePage.Names.Compare, RestorePage.Names.CentreHint, RestorePage.Names.Detect, RestorePage.Names.AddBox, RestorePage.Names.Delete,
                         RestorePage.Names.Rectify, RestorePage.Names.Light, RestorePage.Names.Output, RestorePage.Names.Export, RestorePage.Names.Status,
                         RestorePage.Names.ViewFrame, RestorePage.Names.ViewResult, RestorePage.Names.ViewCompare,
                         RestorePage.Names.SourceBar, RestorePage.Names.Views, RestorePage.Names.PreviewArea, RestorePage.Names.Hint, RestorePage.Names.Rail,
                         RestorePage.Names.BoxesIcon, RestorePage.Names.LightIcon, RestorePage.Names.FormatIcon,
                     }.Concat(LightModeIcon.Modes.Select(m => RestorePage.Names.LightPrefix + LightModeIcon.Key(m)))
                      .Concat(new[] { "png", "jpeg", "pdf", "pdfeach" }.Select(k => RestorePage.Names.OutputPrefix + k)))
                True(names.Contains(name), "control " + name);
            foreach (string name in new[] { RestorePage.Names.ViewFrame, RestorePage.Names.ViewResult, RestorePage.Names.ViewCompare })
                True(Named<Control>(page, name) is ToggleButton t && t.GetVisualAncestors().Contains(Named<Control>(page, RestorePage.Names.Views)), name + " is a pill in the view switch");
            True(Named<Control>(page, RestorePage.Names.Views).GetVisualAncestors().Contains(Named<Control>(page, RestorePage.Names.SourceBar)), "the view switch is on the source bar");

            var rail = Named<ActionRail>(page, RestorePage.Names.Rail);
            Eq("boxes,light,retouch,text,format", string.Join(",", rail.Segments.Select(s => s.Id)), "five Restore rail segments in order");
            True(rail.CompactWhenOpen, "the other segments show only icons while one is open");
            True(Named<LightModeIcon>(page, RestorePage.Names.LightIcon).GetVisualAncestors().Contains(rail.Chip(RestorePage.Names.RailLight)), "light icon on the light chip");
            foreach (var (name, segment) in RestorePage.Names.SegmentOf)
            {
                rail.Expand(segment);
                Pump(() => true);
                var c = Named<Control>(page, name);
                True(c.GetVisualAncestors().Contains(rail) && c.IsEffectivelyVisible, $"{name} shown in rail segment {segment}");
            }
            rail.Collapse();
            Pump(() => true);
            foreach (var mode in LightModeIcon.Modes)
                True(Named<Control>(page, RestorePage.Names.LightPrefix + LightModeIcon.Key(mode)) is RadioButton p && p.GetVisualAncestors().Contains(Named<Control>(page, RestorePage.Names.Light)), $"light pill {mode}");
            foreach (string k in new[] { "png", "jpeg", "pdf", "pdfeach" })
                True(Named<Control>(page, RestorePage.Names.OutputPrefix + k) is RadioButton p && p.GetVisualAncestors().Contains(Named<Control>(page, RestorePage.Names.Output)), "format pill " + k);
            Eq(200.0, Named<Control>(page, RestorePage.Names.Sources).Bounds.Width, "sources 200 wide");
            True(!page.GetVisualDescendants().OfType<Control>().Any(c => c.Width is 230 || (c is StackPanel && c.Width is 200)), "no 230 px column, no 200 px steps column");

            var area = Named<Control>(page, RestorePage.Names.PreviewArea);
            True(Named<Control>(page, RestorePage.Names.Editor).GetVisualAncestors().Contains(area), "the editor is in the preview area");
            double width = area.Bounds.Width;
            Measurements["t82_preview_width"] = Math.Round(width, 1);
            Measurements["t82_preview_gain"] = Math.Round(width / R3RestorePreviewWidth - 1, 3);
            True(width >= 1.15 * R3RestorePreviewWidth, $"preview area {width:0} px at least 15 % wider than {R3RestorePreviewWidth:0}");
            var hint = Named<Control>(page, RestorePage.Names.Hint);
            True(hint.GetVisualAncestors().Contains(area), "the hint is in the preview area");
            True(BoxIn(hint, page).Bottom >= BoxIn(area, page).Bottom - 60, "the hint sits at the bottom of the preview area");

            var source = Named<Control>(page, RestorePage.Names.SourceBar);
            foreach (string name in RestorePage.Names.SourceItems)
            {
                var c = Named<Control>(page, name);
                True(c.GetVisualAncestors().Contains(source), name + " on the source bar");
                True(c is LeafButton { Kind: LeafButtonKind.Primary or LeafButtonKind.Secondary }, name + " is a Leaf button");
            }
            True(Named<Control>(page, RestorePage.Names.Add) is LeafButton { Kind: LeafButtonKind.Primary }, "add pictures is primary");
            foreach (string name in new[] { RestorePage.Names.Detect, RestorePage.Names.AddBox, RestorePage.Names.Delete })
            {
                rail.Expand(RestorePage.Names.RailBoxes);
                Pump(() => true);
                LeafButtons(page, [name], "");
            }
            rail.Collapse();
            Pump(() => true);
            var rectify = Named<Button>(page, RestorePage.Names.Rectify);
            var export = Named<Button>(page, RestorePage.Names.Export);
            True(rectify is LeafButton { Kind: LeafButtonKind.Secondary }, "straighten is a secondary Leaf button");
            True(export is LeafButton { Kind: LeafButtonKind.Primary }, "export is the primary Leaf button");
            var railBox = BoxIn(rail, page);
            True(!rectify.GetVisualAncestors().Contains(rail) && !export.GetVisualAncestors().Contains(rail), "the two buttons are not inside the rail");
            True(BoxIn(rectify, page).X >= railBox.Right - 1 && BoxIn(export, page).X >= BoxIn(rectify, page).Right - 1, "straighten, then export, right of the rail");
            True(railBox.Y >= BoxIn(area, page).Bottom - 1, "the rail under the preview area");
            True(BoxIn(Named<Control>(page, RestorePage.Names.Status), page).Y >= railBox.Bottom - 1, "status under the rail");

            TabToRail(window, page, rail, RestorePage.Names.SourceItems);
            FitsAt(window, page, rail, 1024, source, rectify, export);
        }
        finally { CloseR3(window, vm, engine); }
    }

    /// <summary>T84: ⑥'s rail by real clicks, on synthetic photos (no user data). The boxes segment's status counts the
    /// documents of the selected picture, and add box / delete box change it; a light pill changes the selected
    /// document's light, the light icon and the status; a format pill changes the page's output format and the status;
    /// the view pills switch the view; loading pictures for longer than 0.25 s shows the busy strip (an animated bar
    /// and "cancel") inside the rail, and the rail comes back afterwards.</summary>
    private static void T84RestoreRail()
    {
        string dir = NewDir("restore84");
        var (window, vm, page, engine) = OpenR4Restore();
        try
        {
            var r = page.ViewModel;
            var rail = Named<ActionRail>(page, RestorePage.Names.Rail);
            string Status(int i) => rail.Segments[i].Status();
            var big = Enumerable.Range(1, 3).Select(i => SyntheticPhoto(dir, 840 + i, 3600, 2700)).ToList();
            var load = r.AddImages(big);
            Pump(() => rail.Busy is not null || load.IsCompleted, 30);
            True(rail.Busy is not null, "loading big pictures shows the busy strip");
            Eq(RestorePage.Names.Busy, rail.Busy!.Name, "the busy strip");
            var cancel = Named<Button>(page, RestorePage.Names.Cancel);
            True(cancel.GetVisualAncestors().Contains(rail) && cancel.IsEffectivelyVisible, "cancel inside the rail");
            var progress = Named<ProgressBar>(page, RestorePage.Names.Progress);
            True(progress.GetVisualAncestors().Contains(rail) && progress.IsIndeterminate, "an animated bar inside the rail");
            // leave the page and come back while the load still runs: the strip is shown again (Copilot R4 finding 6)
            vm.Navigate(ShellViewModel.Home);
            Pump(() => !page.IsAttachedToVisualTree(), 10);
            vm.Navigate(ShellViewModel.RestoreKey);
            Pump(() => page.IsAttachedToVisualTree() && (rail.Busy is not null || !r.Busy), 10);
            True(rail.Busy is not null || !r.Busy, "back on the page while busy: the busy strip again");
            Wait(load, 180);
            Pump(() => rail.Busy is null && !r.Busy, 30);
            True(rail.Busy is null, "the rail is back");
            Pump(() => r.SelectedSource is not null, 10);
            var src = r.SelectedSource!;
            True(Status(RestorePage.Names.RailBoxes).Contains(src.Docs.Count.ToString(), StringComparison.Ordinal), "boxes status counts the documents: " + Status(RestorePage.Names.RailBoxes));

            MouseClick(window, rail.Chip(RestorePage.Names.RailBoxes));
            Eq(RestorePage.Names.RailBoxes, rail.ExpandedIndex, "a click opens the boxes segment");
            int before = src.Docs.Count;
            MouseClick(window, Named<Button>(page, RestorePage.Names.AddBox));
            Pump(() => src.Docs.Count == before + 1, 10);
            True(Status(RestorePage.Names.RailBoxes).Contains((before + 1).ToString(), StringComparison.Ordinal), "add box: status follows");
            MouseClick(window, Named<Button>(page, RestorePage.Names.Delete));
            Pump(() => page.ActiveConfirmation is not null, 5);
            Eq(before + 1, src.Docs.Count, "delete leaves the document until confirmed");
            MouseClick(page.ActiveConfirmation!, Named<Button>(page.ActiveConfirmation!, RestorePage.Names.Confirm));
            Pump(() => src.Docs.Count == before, 10);

            MouseClick(window, rail.Chip(RestorePage.Names.RailLight));
            Eq(RestorePage.Names.RailLight, rail.ExpandedIndex, "the light segment opens");
            Pump(() => r.SelectedDoc is not null, 10);
            MouseClick(window, Named<RadioButton>(page, RestorePage.Names.LightPrefix + "gray"));
            Pump(() => r.SelectedDoc!.Light == LightMode.Gray && !r.Busy, 60);
            Pump(() => rail.Busy is null, 10);
            Eq(LightMode.Gray, Named<LightModeIcon>(page, RestorePage.Names.LightIcon).Mode, "light: icon");
            True(Status(RestorePage.Names.RailLight).Contains(Ui("restore.light.gray"), StringComparison.Ordinal), "light status: " + Status(RestorePage.Names.RailLight));

            if (rail.ExpandedIndex != RestorePage.Names.RailFormat) MouseClick(window, rail.Chip(RestorePage.Names.RailFormat));
            Eq(RestorePage.Names.RailFormat, rail.ExpandedIndex, "the format segment opens");
            MouseClick(window, Named<RadioButton>(page, RestorePage.Names.OutputPrefix + "pdf"));
            Pump(() => page.Output == RestoreOutput.PdfAll, 5);
            True(Status(RestorePage.Names.RailFormat).Contains(Ui("restore.r4.format.pdf"), StringComparison.Ordinal), "format status: " + Status(RestorePage.Names.RailFormat));

            MouseClick(window, Named<ToggleButton>(page, RestorePage.Names.ViewCompare));
            Pump(() => r.View == RestoreViewKind.Compare, 5);
            MouseClick(window, Named<ToggleButton>(page, RestorePage.Names.ViewFrame));
            Pump(() => r.View == RestoreViewKind.Frame, 5);
            True(Named<Control>(page, RestorePage.Names.Hint).IsEffectivelyVisible, "the hint shows in the box view");
        }
        finally { CloseR3(window, vm, engine); }
    }

    /// <summary>T85: ② and ⑥ with interface animation on: opening each page (after a first open), opening every
    /// segment, switching the order and a shape setting (②), a light pill, a format pill and the view (⑥): each
    /// action's longest stretch between two rendered frames (as T71 and T77) and every UI slice stay under 0.1 s.</summary>
    private static void T85RepairRestoreSpeed()
    {
        double before = _maxUiSlice;
        string dir = NewDir("r4speed"), photos = NewDir("r4speed-photos");
        var (window, vm, _, engine) = OpenR4Repair("r4speed", ShellSettings.AnimationsOn);
        try
        {
            CollectionSources(dir, engine, pictures: 6, pdf: false, width: 600, height: 800);
            string photo = SyntheticPhoto(photos, 851);
            // warm-up: page cards are made once in another folder first (first-time JIT and templates, about 40 ms when T85
            // runs alone; in the full suite T27-T31 have already done it). The measured load below is a different folder.
            string warm = NewDir("r4speed-warm");
            CollectionSources(warm, engine, pictures: 2, pdf: false, width: 600, height: 800);
            var warmShared = ((RepairPage)((ShellView)window.Content!).CurrentPage!).ViewModel.Shared;
            Wait(warmShared.SetFolder(warm));
            Pump(() => !warmShared.Busy, 30);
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

            Time("open repair", () => { vm.Navigate(ShellViewModel.RepairKey); Pump(() => true); });
            var repair = (RepairPage)((ShellView)window.Content!).CurrentPage!;
            var c = repair.ViewModel.Shared;
            Wait(c.SetFolder(dir));
            Pump(() => !c.Busy, 30);
            var rail = Named<ActionRail>(repair, RepairPage.Names.Rail);
            var orderIcon = Named<OrderStateIcon>(repair, RepairPage.Names.OrderIcon);
            Time("open order segment", () => MouseClick(window, rail.Chip(RepairPage.Names.RailOrder)));
            Pump(() => !rail.TimerRunning, 5);
            Time("direct order", () => { MouseClick(window, Named<RadioButton>(repair, RepairPage.Names.OrderDirect)); Pump(() => c.Order == CollectionOrder.Direct && !c.Busy, 10); });
            Pump(() => !orderIcon.TimerRunning, 5);
            Time("open style segment", () => MouseClick(window, rail.Chip(RepairPage.Names.RailStyle)));
            Pump(() => !rail.TimerRunning, 5);
            var styleIcon = Named<ShapeStyleIcon>(repair, RepairPage.Names.StyleIcon);
            Time("line colour", () => { Named<ComboBox>(repair, RepairPage.Names.Stroke).SelectedItem = "#1976d2"; Pump(() => true); });
            Pump(() => !styleIcon.TimerRunning, 5);
            Time("open output segment", () => MouseClick(window, rail.Chip(RepairPage.Names.RailOutput)));
            Pump(() => !rail.TimerRunning, 5);

            vm.Navigate(ShellViewModel.Home);
            Pump(() => true);
            Time("open restore", () => { vm.Navigate(ShellViewModel.RestoreKey); Pump(() => true); });
            var restore = (RestorePage)((ShellView)window.Content!).CurrentPage!;
            var r = restore.ViewModel;
            Wait(r.AddImages([photo]), 120);
            Pump(() => !r.Busy && r.SelectedDoc is not null, 30);
            var rrail = Named<ActionRail>(restore, RestorePage.Names.Rail);
            Pump(() => rrail.Busy is null, 10);
            foreach (int segment in new[] { RestorePage.Names.RailBoxes, RestorePage.Names.RailLight, RestorePage.Names.RailFormat })
            {
                Time("open restore segment " + segment, () => MouseClick(window, rrail.Chip(segment)));
                Pump(() => !rrail.TimerRunning, 5);
            }
            Time("format pill", () => { MouseClick(window, Named<RadioButton>(restore, RestorePage.Names.OutputPrefix + "jpeg")); Pump(() => true); });
            Time("view result", () => { MouseClick(window, Named<ToggleButton>(restore, RestorePage.Names.ViewResult)); Pump(() => true); });
            Time("view frame", () => { MouseClick(window, Named<ToggleButton>(restore, RestorePage.Names.ViewFrame)); Pump(() => true); });
            MouseClick(window, rrail.Chip(RestorePage.Names.RailLight));
            Pump(() => !rrail.TimerRunning, 5);
            Time("light pill", () => { MouseClick(window, Named<RadioButton>(restore, RestorePage.Names.LightPrefix + "bw")); Pump(() => true); });
            Pump(() => !r.Busy && rrail.Busy is null, 60);

            Measurements["t85_worst_action_s"] = Math.Round(worst.Seconds, 3);
            Measurements["t85_worst_action"] = worst.What;
            Measurements["t85_worst_action_wall_s"] = Math.Round(worstWall.Seconds, 3);
            Measurements["t85_worst_action_wall"] = worstWall.What;
            Measurements["t85_max_slice_s"] = Math.Round(_maxUiSlice, 3);
            True(worst.Seconds < 0.1, $"slowest action {worst.What} {worst.Seconds:0.000}s < 0.1 s");
            True(_maxUiSlice < 0.1, $"longest UI slice {_maxUiSlice:0.000}s < 0.1 s");
        }
        finally { CloseR3(window, vm, engine); _maxUiSlice = Math.Max(before, _maxUiSlice); }
    }
}
