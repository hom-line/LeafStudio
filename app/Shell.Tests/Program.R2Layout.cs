// S4.10 R2 tests (_handoff/S4_10_R2_EDIT_SPEC_zh_TW.md 5, contract: _handoff/S4_10_R2_CODEX_DISPATCH_zh_TW.md 3):
// T57 the pen picker on ③'s action rail, T69 the flow layout of ③, T71 speed. Written before the layout (Codex builds
// it to this contract). Headless and automated: at most AUTOMATED_PASS_ONLY (CLAUDE.md section 2).
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.UI;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Edit;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    /// <summary>③'s canvas width in the 1280 x 820 test window with the R1 layout (pages 270, settings column 230),
    /// measured on branch s4.10-r2 before the flow layout (2026-11-19, 712.0 px) by T69's own probe.</summary>
    private const double R1CanvasWidth = 712;

    private static readonly string[] OldBrushAndOutput =
    [
        EditPage.Names.Tool, EditPage.Names.BrushColor, EditPage.Names.BrushWidth, EditPage.Names.BrushOpacity,
        EditPage.Names.BrushStraight, EditPage.Names.Smoothing, EditPage.Names.Pressure, EditPage.Names.MosaicStrength,
        EditPage.Names.OutputFolder, EditPage.Names.OutputName,
    ];

    private static (Window Window, ShellViewModel Vm, EditPage Page, EngineHost Engine) OpenR2(string tag, string animations = ShellSettings.AnimationsOff)
    {
        var engine = RealEngine();
        var (window, vm, _, page) = OpenEdit(engine, NewDir(tag + "-shell"));
        vm.Prefs.Animations = animations;
        vm.Prefs.Theme = ShellSettings.ThemeLight;
        Pump(() => true);
        return (window, vm, page, engine);
    }

    private static void CloseR2(Window window, ShellViewModel vm, EngineHost engine)
    {
        vm.Prefs.Theme = ShellSettings.ThemeSystem;
        vm.Prefs.ShowLabels = false;
        Close(window, vm);
        engine.Dispose();
    }

    private static Rect BoxIn(Control c, Visual root) => new(c.TranslatePoint(default, root) ?? default, c.Bounds.Size);

    /// <summary>T57: the pen picker on ③'s action rail, by real clicks: the pen segment's five picks and opacity
    /// slider, the colour dots (40 px, named, white and yellow outlined on light), the width slider (no animation while
    /// it moves) and the more card with the old controls (still working; the colour list shows names); the view model
    /// and the pen state icon follow every change; arrow keys move between picks; Esc closes the open segment.</summary>
    private static void T57BrushPicker()
    {
        var (window, vm, page, engine) = OpenR2("edit57");
        try
        {
            var e = page.ViewModel;
            var rail = Named<ActionRail>(page, EditPage.Names.Rail);
            var icon = Named<ToolStateIcon>(page, EditPage.Names.ToolIcon);
            Eq(4, rail.Segments.Count, "four rail segments");
            True(icon.GetVisualAncestors().Contains(rail), "the pen state icon is on the rail");
            Eq(ToolState.From(e.Tool, e.Brush), icon.State, "the icon shows the brush");

            MouseClick(window, rail.Chip(EditPage.Names.RailPen));
            Eq(EditPage.Names.RailPen, rail.ExpandedIndex, "a click opens the pen segment");
            foreach (string tool in EditViewModel.Tools)
            {
                var pick = Named<Button>(page, EditPage.Names.Pick(tool));
                True(pick.IsEffectivelyVisible && pick.Bounds.Width >= 40 && pick.Bounds.Height >= 40, $"pick {tool} shown, 40 px ({pick.Bounds})");
                True((AutomationProperties.GetName(pick) ?? "").Contains(Ui("edit.tool." + tool), StringComparison.Ordinal), $"pick {tool} named");
                True(ToolTip.GetTip(pick) is string { Length: > 0 }, $"pick {tool} tooltip");
                True(pick.GetVisualDescendants().OfType<ToolStateIcon>().Any(i => i.State.Tool == tool), $"pick {tool} draws its tool");
                MouseClick(window, pick);
                Eq(tool, e.Tool, $"pick {tool}: view model");
                Eq(tool, icon.State.Tool, $"pick {tool}: icon");
            }
            True(rail.Segments[EditPage.Names.RailPen].Status().Contains(Ui("edit.tool.mosaic"), StringComparison.Ordinal), "pen segment status names the tool");
            MouseClick(window, Named<Button>(page, EditPage.Names.Pick("pen")));
            var opacity = Named<Slider>(page, EditPage.Names.OpacitySlider);
            True(opacity.IsEffectivelyVisible, "opacity slider in the pen segment");
            opacity.Value = 50;
            Pump(() => true);
            Eq(50, e.Brush.Opacity, "opacity slider: view model");
            Eq(50, icon.State.Opacity, "opacity slider: icon");

            MouseClick(window, rail.Chip(EditPage.Names.RailColor));
            Eq(EditPage.Names.RailColor, rail.ExpandedIndex, "colour segment open");
            True(!Named<Button>(page, EditPage.Names.Pick("pen")).IsEffectivelyVisible, "one segment open at a time");
            for (int i = 0; i < ToolState.Palette.Count; i++)
            {
                string code = ToolState.Palette[i].Code;
                var dot = Named<Button>(page, EditPage.Names.ColorDot(i));
                True(dot.IsEffectivelyVisible && dot.Bounds.Width >= 40 && dot.Bounds.Height >= 40, $"colour {code} 40 px ({dot.Bounds})");
                var swatch = dot.GetVisualDescendants().OfType<LeafSwatch>().SingleOrDefault() ?? throw new InvalidOperationException("no swatch in " + dot.Name);
                Eq(code, swatch.Code, "swatch colour " + i);
                Eq(LeafSwatch.ColorName(code, false), AutomationProperties.GetName(dot), $"colour {code} named");
                if (code is "#ffffff" or "#fff000") True(swatch.Outlined, $"{code} outlined on light");
                MouseClick(window, dot);
                Eq(code, e.Brush.Color, $"colour {code}: view model");
                Eq(code, icon.State.Color, $"colour {code}: icon");
                True(swatch.Selected, $"colour {code} marked");
            }

            MouseClick(window, rail.Chip(EditPage.Names.RailWidth));
            var width = Named<Slider>(page, EditPage.Names.WidthSlider);
            True(width.IsEffectivelyVisible, "width slider shown");
            width.Value = 8;
            Pump(() => true);
            Eq(8.0, e.Brush.Width, "width slider: view model");
            Eq(8.0, icon.State.Width, "width slider: icon");
            True((Named<TextBlock>(page, EditPage.Names.WidthValue).Text ?? "").Contains('8'), "width shown as a number");

            MouseClick(window, rail.Chip(EditPage.Names.RailMore));
            var card = Named<Control>(page, EditPage.Names.MoreCard);
            True(card.IsEffectivelyVisible, "more card shown");
            foreach (string name in OldBrushAndOutput)
                True(Named<Control>(page, name).IsEffectivelyVisible, name + " shown in the more card");
            Named<ComboBox>(page, EditPage.Names.Tool).SelectedItem = "highlighter";
            Pump(() => true);
            Eq("highlighter", e.Tool, "old tool list still works");
            Eq("highlighter", icon.State.Tool, "and the icon follows");
            var colours = Named<ComboBox>(page, EditPage.Names.BrushColor);
            var item = colours.ItemTemplate?.Build("#e53935") ?? throw new InvalidOperationException("the colour list has no item template");
            var parts = item.GetSelfAndLogicalDescendants();
            True(parts.OfType<TextBlock>().Any(t => t.Text == LeafSwatch.ColorName("#e53935", false)), "colour list shows names");
            True(parts.OfType<LeafSwatch>().Any(), "colour list shows a swatch");
            Named<TextBox>(page, EditPage.Names.OutputName).Focus();
            Press(window, Avalonia.Input.Key.Escape, PhysicalKey.Escape);
            Eq(-1, rail.ExpandedIndex, "Esc closes the open segment");
            True(!card.IsVisible, "and the more card");
            Eq(rail, Focused(window), "Esc in the more card puts focus back on the rail");
            True(!(AutomationProperties.GetName(Named<Slider>(page, EditPage.Names.OpacitySlider)) ?? "").Equals("", StringComparison.Ordinal)
                && !(AutomationProperties.GetName(width) ?? "").Equals("", StringComparison.Ordinal), "both sliders named");

            // keyboard between picks
            rail.Expand(EditPage.Names.RailPen);
            Pump(() => true);
            MouseClick(window, Named<Button>(page, EditPage.Names.Pick("pen")));
            Named<Button>(page, EditPage.Names.Pick("pen")).Focus(NavigationMethod.Tab);
            Press(window, Avalonia.Input.Key.Right, PhysicalKey.ArrowRight);
            Eq("pencil", e.Tool, "Right picks the next tool");
            Eq(EditPage.Names.Pick("pencil"), (Focused(window) as Control)?.Name, "focus follows");
            Press(window, Avalonia.Input.Key.Left, PhysicalKey.ArrowLeft);
            Eq("pen", e.Tool, "Left picks the previous tool");

            // animation: a new tool animates, a slider move does not
            vm.Prefs.Animations = ShellSettings.AnimationsOn;
            MouseClick(window, Named<Button>(page, EditPage.Names.Pick("pencil")));
            True(icon.TimerRunning, "a new tool redraws the icon");
            Pump(() => !icon.TimerRunning, 5);
            rail.Expand(EditPage.Names.RailWidth);
            Pump(() => !rail.TimerRunning, 5);
            Named<Slider>(page, EditPage.Names.WidthSlider).Value = 12;
            True(!icon.TimerRunning && icon.State.Width == 12, "a slider move jumps without animation");

            // switching segments while one is still closing leaves no half-open segment behind
            rail.Collapse();
            True(rail.TimerRunning, "closing animates");
            rail.Expand(EditPage.Names.RailColor);
            Pump(() => !rail.TimerRunning, 5);
            Eq(0.0, rail.OptionsWidth(EditPage.Names.RailWidth), "the segment that was closing is closed");
            True(rail.OptionsWidth(EditPage.Names.RailColor) > 0, "the new segment is open");
        }
        finally { CloseR2(window, vm, engine); }
    }

    /// <summary>T69: ③'s flow layout: every old name is still there and the new ones too; the 230 px settings column is
    /// gone (the old brush and output controls live in the more card); pages 200 wide; the canvas at least 20 % wider
    /// than R1's; every toolbar item has a tooltip and a 40 px target (buttons are Leaf icon buttons with a name that
    /// show their text with text labels on); "export PDF" is the primary button right of the rail, the rail is under
    /// the canvas and the status line under the rail; real Tab walks the toolbar in order and reaches the rail, where
    /// Right / Enter / Esc work; at 1024 px wide nothing leaves the page.</summary>
    private static void T69FlowLayout()
    {
        var (window, vm, page, engine) = OpenR2("edit69");
        try
        {
            Measurements["t69_canvas_width"] = Math.Round(page.Canvas.Bounds.Width, 1);
            var names = page.GetVisualDescendants().OfType<Control>().Select(x => x.Name).Where(n => n is not null).ToHashSet();
            var expected = new List<string>
            {
                EditPage.Names.Pages, EditPage.Names.Canvas, EditPage.Names.Export, EditPage.Names.Status,
                EditPage.Names.Toolbar, EditPage.Names.Rail, EditPage.Names.ToolIcon, EditPage.Names.MoreCard,
                EditPage.Names.OpacitySlider, EditPage.Names.WidthSlider, EditPage.Names.WidthValue,
            };
            expected.AddRange(EditPage.Names.ToolbarItems);
            expected.AddRange(OldBrushAndOutput);
            expected.AddRange(EditViewModel.Tools.Select(EditPage.Names.Pick));
            expected.AddRange(Enumerable.Range(0, ToolState.Palette.Count).Select(EditPage.Names.ColorDot));
            foreach (string name in expected) True(names.Contains(name), "control " + name);

            foreach (string name in OldBrushAndOutput)
                True(Named<Control>(page, name).GetVisualAncestors().OfType<Control>().Any(a => a.Name == EditPage.Names.MoreCard), name + " lives in the more card");
            True(!page.GetVisualDescendants().OfType<Control>().Any(c => c.Width == 230), "no 230 px settings column");
            Eq(200.0, page.Grid.Width, "pages 200 wide");
            double canvas = page.Canvas.Bounds.Width;
            Measurements["t69_canvas_gain"] = Math.Round(canvas / R1CanvasWidth - 1, 3);
            True(canvas >= 1.2 * R1CanvasWidth, $"canvas {canvas:0} px at least 20 % wider than R1's {R1CanvasWidth:0}");

            var toolbar = Named<Control>(page, EditPage.Names.Toolbar);
            foreach (string name in EditPage.Names.ToolbarItems)
            {
                var c = Named<Control>(page, name);
                True(c.GetVisualAncestors().Contains(toolbar), name + " on the toolbar");
                True(ToolTip.GetTip(c) is string { Length: > 0 }, name + " tooltip");
                True(c.Bounds.Width >= 40 && c.Bounds.Height >= 40, $"{name} 40 px ({c.Bounds})");
                if (c is Button)
                {
                    True(c is LeafButton { Kind: LeafButtonKind.Icon } lb && !lb.LabelShown, name + " is a Leaf icon button, text hidden");
                    True(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(c)), name + " accessible name");
                }
                else True(c is ComboBox && name == EditPage.Names.Layer, name + " keeps its type");
            }
            vm.Prefs.ShowLabels = true;
            Pump(() => true);
            True(toolbar.GetVisualDescendants().OfType<LeafButton>().All(b => b.LabelShown), "text labels on: toolbar shows text");
            vm.Prefs.ShowLabels = false;
            Pump(() => true);

            var rail = Named<ActionRail>(page, EditPage.Names.Rail);
            var export = Named<Button>(page, EditPage.Names.Export);
            True(export is LeafButton { Kind: LeafButtonKind.Primary }, "export is the primary Leaf button");
            True(!export.GetVisualAncestors().Contains(rail), "export is not inside the rail");
            var railBox = BoxIn(rail, page);
            var exportBox = BoxIn(export, page);
            var statusBox = BoxIn(Named<Control>(page, EditPage.Names.Status), page);
            var canvasBox = BoxIn(page.Canvas, page);
            True(exportBox.X >= railBox.Right - 1, $"export right of the rail ({exportBox} / {railBox})");
            True(railBox.Y >= canvasBox.Bottom - 1, $"the rail under the canvas ({railBox} / {canvasBox})");
            True(statusBox.Y >= railBox.Bottom - 1, $"status under the rail ({statusBox} / {railBox})");

            // real Tab: the toolbar in order, then the rail
            var first = EditPage.Names.ToolbarItems.Select(n => Named<Control>(page, n)).First(c => c.IsEnabled);
            first.Focus(NavigationMethod.Tab);
            var seen = new List<string> { first.Name! };
            for (int i = 0; i < 80 && !ReferenceEquals(Focused(window), rail); i++)
            {
                Press(window, Avalonia.Input.Key.Tab, PhysicalKey.Tab);
                if (Focused(window) is Control { Name: { } n }) seen.Add(n);
            }
            string walk = string.Join(",", seen.Take(40));
            True(ReferenceEquals(Focused(window), rail), "Tab reaches the rail (" + walk + ")");
            var order = EditPage.Names.ToolbarItems.Where(n => Named<Control>(page, n).IsEnabled).Select(n => seen.IndexOf(n)).ToList();
            True(order.All(x => x >= 0), "Tab visits every enabled toolbar item (" + walk + ")");
            True(order.Zip(order.Skip(1)).All(p => p.First < p.Second), "in toolbar order (" + walk + ")");
            Press(window, Avalonia.Input.Key.Right, PhysicalKey.ArrowRight);
            Eq(1, rail.SelectedIndex, "Right on the rail");
            Press(window, Avalonia.Input.Key.Enter, PhysicalKey.Enter);
            Eq(1, rail.ExpandedIndex, "Enter opens");
            Press(window, Avalonia.Input.Key.Escape, PhysicalKey.Escape);
            Eq(-1, rail.ExpandedIndex, "Esc closes");

            window.Width = 1024;
            Pump(() => true);
            double pageRight = page.Bounds.Width;
            foreach (var c in new Control[] { toolbar, rail, export })
            {
                var box = BoxIn(c, page);
                True(box.X >= -1 && box.Right <= pageRight + 1, $"{c.Name} inside the page at 1024 px ({box}, page {pageRight:0})");
            }
        }
        finally { CloseR2(window, vm, engine); }
    }

    /// <summary>T71: opening ③ (after a first open, which is measured only), changing tool, colour and width, opening
    /// the more card, the text dialog and a floating panel, with interface animation on: no action and no UI slice
    /// takes 0.1 s or more.
    /// <para>2026-11-19, with the user's consent (CHANGELOG): an action is timed as its longest stretch between two
    /// rendered frames, not as the wall time of the whole call. While an animation plays, a headless mouse click renders
    /// 20 to 40 animation frames in a row (about 3.5 ms each) before it returns, so the wall time measured the animation's
    /// length rather than a stall. The wall time is still recorded (t71_worst_action_wall_s).</para></summary>
    private static void T71EditSpeed()
    {
        double before = _maxUiSlice;
        var (window, vm, _, engine) = OpenR2("edit71", ShellSettings.AnimationsOn);
        try
        {
            vm.Navigate(ShellViewModel.Home);
            Pump(() => true);
            _maxUiSlice = 0;
            var worst = (Seconds: 0.0, What: "");
            var worstWall = (Seconds: 0.0, What: "");
            void Time(string what, Action act)
            {
                // A callback still queued when an action ends belongs to that action alone.
                var frames = new List<long>();
                bool recording = true;
                void NextFrame() => window.RequestAnimationFrame(_ =>
                {
                    if (!recording) return;
                    frames.Add(Stopwatch.GetTimestamp());
                    NextFrame();
                });
                NextFrame();
                long start = Stopwatch.GetTimestamp();
                try { act(); }
                finally { recording = false; }
                long end = Stopwatch.GetTimestamp();
                // the longest stretch between the action's start, each frame rendered during it, and its end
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
            Time("open edit", () => { vm.Navigate(ShellViewModel.EditKey); Pump(() => true); });
            var page = (EditPage)((ShellView)window.Content!).CurrentPage!;
            var rail = Named<ActionRail>(page, EditPage.Names.Rail);
            var icon = Named<ToolStateIcon>(page, EditPage.Names.ToolIcon);
            Time("open pen segment", () => MouseClick(window, rail.Chip(EditPage.Names.RailPen)));
            Pump(() => !rail.TimerRunning, 5);
            foreach (string tool in EditViewModel.Tools.Concat(EditViewModel.Tools))
            {
                Time("pick " + tool, () => MouseClick(window, Named<Button>(page, EditPage.Names.Pick(tool))));
                Pump(() => !icon.TimerRunning, 5);
            }
            Time("open colour segment", () => MouseClick(window, rail.Chip(EditPage.Names.RailColor)));
            Pump(() => !rail.TimerRunning, 5);
            for (int i = 0; i < ToolState.Palette.Count; i++)
            {
                int k = i;
                Time("colour " + k, () => MouseClick(window, Named<Button>(page, EditPage.Names.ColorDot(k))));
                Pump(() => !icon.TimerRunning, 5);
            }
            Time("open width segment", () => MouseClick(window, rail.Chip(EditPage.Names.RailWidth)));
            Pump(() => !rail.TimerRunning, 5);
            var slider = Named<Slider>(page, EditPage.Names.WidthSlider);
            for (double w = 1; w <= 24; w += 1.5)
            {
                double v = w;
                Time("width " + v, () => { slider.Value = v; Pump(() => true); });
            }
            Time("open more", () => MouseClick(window, rail.Chip(EditPage.Names.RailMore)));
            Pump(() => !rail.TimerRunning, 5);
            Time("text dialog", () => { page.OpenTextDialog(null); Pump(() => true); });
            Pump(() => !page.TextDialogFrame.TimerRunning, 5);
            Time("trusted roots panel", () => { PdfToolsItem(page, PdfToolsViewModel.TrustRoots).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Pump(() => true); });
            var roots = page.GetVisualDescendants().OfType<TrustRootsPanel>().Single();
            Wait(roots.Pending);
            Pump(() => !roots.Frame.TimerRunning, 5);
            Measurements["t71_worst_action_s"] = Math.Round(worst.Seconds, 3);
            Measurements["t71_worst_action"] = worst.What;
            Measurements["t71_worst_action_wall_s"] = Math.Round(worstWall.Seconds, 3);
            Measurements["t71_worst_action_wall"] = worstWall.What;
            Measurements["t71_max_slice_s"] = Math.Round(_maxUiSlice, 3);
            True(worst.Seconds < 0.1, $"slowest action {worst.What} {worst.Seconds:0.000}s < 0.1 s");
            True(_maxUiSlice < 0.1, $"longest UI slice {_maxUiSlice:0.000}s < 0.1 s");
        }
        finally { CloseR2(window, vm, engine); _maxUiSlice = Math.Max(before, _maxUiSlice); }
    }
}
