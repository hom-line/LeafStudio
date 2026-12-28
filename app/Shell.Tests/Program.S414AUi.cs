using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Notes.UI;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Edit;
using DuplexScanPDF.Shell.UI.Workspace;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.14a T120-T122: smart ink on the screen with real mouse input (Avalonia headless), group text, formula
/// objects, the export and speed. Written by Claude before the implementation; the implementing branch does not change
/// this file. Every folder is a throw-away folder.</summary>
internal static partial class Program
{
    private static string Zh414a(string key) => ShellText.Get(ShellText.Zh, key);

    /// <summary>③ on two 850 x 1100 pictures, page 1 shown.</summary>
    private static (Window Window, ShellViewModel Vm, ShellView View, EditPage Page, EngineHost Engine) Open414a(string name)
    {
        string dir = NewDir(name);
        var engine = RealEngine();
        CollectionSources(dir, engine, pictures: 2, pdf: false, width: 850, height: 1100);
        var (window, vm, view, page) = OpenEdit(engine, NewDir(name + "-shell"));
        var e = page.ViewModel;
        Wait(e.Shared.SetFolder(dir));
        e.SelectPages([e.Document.Pages[0].Uid]);
        Pump(() => page.Canvas.PageShown, 20);
        return (window, vm, view, page, engine);
    }

    /// <summary>Wait without input (the hold timer runs on the real clock).</summary>
    private static void Still414a(int ms)
    {
        var sw = Stopwatch.StartNew();
        Pump(() => sw.ElapsedMilliseconds >= ms, 10);
    }

    private static Point At414a(Window w, PageCanvas c, double x, double y) => InWindow(c, c.ToView(x, y), w);

    /// <summary>Press at the first point and move through the rest (the button stays down).</summary>
    private static void PressMove414a(Window w, PageCanvas c, IReadOnlyList<(double X, double Y)> pts, RawInputModifiers held = RawInputModifiers.None)
    {
        var a = At414a(w, c, pts[0].X, pts[0].Y);
        w.MouseMove(a, held);
        w.MouseDown(a, MouseButton.Left, held);
        Pump(() => true);
        foreach (var p in pts.Skip(1))
        {
            w.MouseMove(At414a(w, c, p.X, p.Y), held | RawInputModifiers.LeftMouseButton);
            Pump(() => true);
        }
    }

    private static void Release414a(Window w, PageCanvas c, (double X, double Y) p, RawInputModifiers held = RawInputModifiers.None)
    {
        w.MouseUp(At414a(w, c, p.X, p.Y), MouseButton.Left, held);
        Pump(() => true);
    }

    private static void Draw414a(Window w, PageCanvas c, IReadOnlyList<(double X, double Y)> pts)
    {
        PressMove414a(w, c, pts);
        Release414a(w, c, pts[^1]);
    }

    private static List<(double X, double Y)> Ellipse414a(double cx, double cy, double rx, double ry, int n = 40) =>
        Enumerable.Range(0, n + 1).Select(i => (cx + rx * Math.Cos(2 * Math.PI * i / n), cy + ry * Math.Sin(2 * Math.PI * i / n))).ToList();

    private static List<(double X, double Y)> Line414a(double x0, double y0, double x1, double y1, int n = 24, double wobble = 0) =>
        Enumerable.Range(0, n + 1).Select(i => (x0 + (x1 - x0) * i / n, y0 + (y1 - y0) * i / n + wobble * Math.Sin(i * 1.9))).ToList();

    /// <summary>A menu item by name: in the canvas's context menu, in any button's MenuFlyout, recursively.</summary>
    private static MenuItem? Item414a(EditPage page, string name)
    {
        IEnumerable<MenuItem> Walk(IEnumerable<object?> items)
        {
            foreach (var mi in items.OfType<MenuItem>())
            {
                yield return mi;
                foreach (var sub in Walk(mi.Items)) yield return sub;
            }
        }
        var roots = new List<IEnumerable<object?>>();
        if (page.Canvas.ContextMenu is { } cm) roots.Add(cm.Items);
        foreach (var b in page.GetVisualDescendants().OfType<Button>())
            if (b.Flyout is MenuFlyout f) roots.Add(f.Items);
        return roots.SelectMany(Walk).FirstOrDefault(m => m.Name == name);
    }

    private static void ClickItem414a(EditPage page, string name)
    {
        page.RefreshSmartInkMenus();
        var item = Item414a(page, name) ?? throw new InvalidOperationException("no menu item " + name);
        True(item.IsVisible && item.IsEnabled, name + " is shown and enabled");
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Pump(() => true);
    }

    private static T Need414a<T>(Control root, string name) where T : Control =>
        Find413b<T>(root, name) ?? throw new InvalidOperationException("no visible " + typeof(T).Name + " " + name);

    private static void Button414a(Window w, Control root, string name)
    {
        var b = Need414a<Button>(root, name);
        True(b.IsEffectivelyEnabled, name + " is enabled");
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(() => true);
    }

    private static string Ids414a(IEnumerable<PageObject> objects) => string.Join(",", objects.Select(o => o.Id));

    private static List<PageObject> Inks414a(EditViewModel e) => e.Document.Objects.Where(o => o.Kind == "ink").ToList();

    // ------------------------------------------------------------------ T120
    /// <summary>T120: draw-and-hold with the real mouse (a circle becomes an ellipse shape on release, a rough line
    /// becomes an adjustable straight line, moving drops a shape preview, the option off and mosaic make none, one undo
    /// step); the marquee and Ctrl+click select; 筆跡校準 (each kind gives InkCalibration.Calibrate's object; a drawn
    /// fraction is protected); stroke groups on release (time and distance, the pause setting, the dashed box) and every
    /// item of the group menu; English, dark, 1024 wide.</summary>
    private static void T120SmartInkScreen()
    {
        var (window, vm, view, page, engine) = Open414a("s414a-t120");
        try
        {
            var e = page.ViewModel;
            var canvas = page.Canvas;
            True(e.SmartHold && e.AxisSnap && e.ReferenceSnap && e.AutoGroup && e.GroupPauseMs == 1100, "Tk defaults: all on, 1100 ms");
            foreach (string name in new[] { SmartInkNames.Hold, SmartInkNames.AxisSnap, SmartInkNames.ReferenceSnap, SmartInkNames.AutoGroup })
                True(Need414a<CheckBox>(page, name).IsChecked == true, name + " is a checked box");
            e.SetTool("pen");
            e.SetPressure(false);
            Pump(() => canvas.Brush is not null);

            // a circle held still: an ellipse preview, a shape on release, one undo step
            var circle = Ellipse414a(0.5, 0.35, 0.12, 0.09);
            PressMove414a(window, canvas, circle);
            Still414a(SmartInk.HoldDelayMs + 250);
            Eq("ellipse", canvas.ActiveHold?.Candidate?.Shape, "held still: an ellipse candidate");
            Release414a(window, canvas, circle[^1]);
            var shape = e.Document.Objects.Single();
            Eq("shape|ellipse|#000000", $"{shape.Kind}|{shape.Shape}|{shape.Stroke}", "released: an ellipse shape in the pen's colour");
            True(canvas.ActiveHold is null, "the gesture ended");
            e.Undo();
            Eq(0, e.Document.Objects.Count, "one undo step");

            // moving after the preview drops it; the stroke stays free ink
            PressMove414a(window, canvas, circle);
            Still414a(SmartInk.HoldDelayMs + 250);
            True(canvas.ActiveHold?.Candidate is not null, "a candidate again");
            var onwards = Line414a(circle[^1].X, circle[^1].Y, 0.75, 0.5, 6);
            foreach (var p in onwards.Skip(1)) { window.MouseMove(At414a(window, canvas, p.X, p.Y), RawInputModifiers.LeftMouseButton); Pump(() => true); }
            True(canvas.ActiveHold?.Candidate is null, "moving on drops the shape preview");
            Release414a(window, canvas, onwards[^1]);
            Eq("ink", e.Document.Objects.Single().Kind, "released after moving: free ink");
            e.Undo();

            // a rough line held: a line candidate that follows the pointer, snapped level; a straight two-point stroke
            var rough = Line414a(0.2, 0.7, 0.55, 0.703, 24, 0.002);
            PressMove414a(window, canvas, rough);
            Still414a(SmartInk.HoldDelayMs + 250);
            var hold = canvas.ActiveHold;
            True(hold is { Adjusting: true, ReferenceLine: not null } && hold.Candidate?.Shape == "line", "held: an adjustable line with its reference");
            window.MouseMove(At414a(window, canvas, 0.8, 0.7035), RawInputModifiers.LeftMouseButton);
            Pump(() => true);
            NearValue(0.8, canvas.ActiveHold!.Candidate!.Points[1].X, 0.01, "the line's end follows the pointer");
            // user-approved correction 2026-11-21 (CHANGELOG): Tk's adjust_held_line gives "reference" here, because the first
            // calibrated line is itself level; the line still ends level (checked below)
            True(canvas.ActiveHold.Axis is "horizontal" or "reference", "nearly level: snapped horizontal or to the level reference line, got " + canvas.ActiveHold.Axis);
            Release414a(window, canvas, (0.8, 0.7035));
            var straight = e.Document.Objects.Single();
            Eq("ink|2|", $"{straight.Kind}|{straight.Points!.Count}|{straight.InkGroupId}", "a straight stroke, two points, no group");
            NearValue(straight.Points[0].Y, straight.Points[1].Y, 1e-9, "level");
            Draw414a(window, canvas, Line414a(0.56, 0.69, 0.6, 0.69, 8));
            var after = e.Document.Objects.Last();
            True(after.InkGroupId.Length > 0, "the next free stroke starts its own group");
            e.Reset();

            // the option off: no candidate; mosaic: none either
            var box = Need414a<CheckBox>(page, SmartInkNames.Hold);
            box.IsChecked = false;
            Pump(() => true);
            True(!e.SmartHold, "unchecking turns smart hold off");
            PressMove414a(window, canvas, circle);
            Still414a(SmartInk.HoldDelayMs + 250);
            True(canvas.ActiveHold?.Candidate is null, "off: no candidate");
            Release414a(window, canvas, circle[^1]);
            Eq("ink", e.Document.Objects.Single().Kind, "off: free ink");
            box.IsChecked = true;
            Pump(() => true);
            True(e.SmartHold, "checked again");
            e.SetTool("mosaic");
            Pump(() => canvas.Brush?.Kind == "mosaic");
            PressMove414a(window, canvas, Ellipse414a(0.3, 0.8, 0.08, 0.06));
            Still414a(SmartInk.HoldDelayMs + 250);
            True(canvas.ActiveHold?.Candidate is null, "mosaic: no candidate");
            Release414a(window, canvas, Ellipse414a(0.3, 0.8, 0.08, 0.06)[^1]);
            Eq("mosaic", e.Document.Objects.Last().Kind, "mosaic stays mosaic");
            e.Reset();

            // the marquee selects; Ctrl+click adds and removes
            e.SetTool("pen");
            Pump(() => canvas.Brush?.Kind == "pen");
            Draw414a(window, canvas, Ellipse414a(0.5, 0.4, 0.1, 0.08, 30));
            Draw414a(window, canvas, Line414a(0.2, 0.8, 0.4, 0.82, 20, 0.004));
            var (c1, l1) = (e.Document.Objects[0], e.Document.Objects[1]);
            e.SetTool("select");
            Pump(() => canvas.Brush is null);
            var marquee = Need414a<ToggleButton>(page, SmartInkNames.Marquee);
            marquee.IsChecked = true;
            Pump(() => true);
            True(e.MarqueeMode && canvas.MarqueeMode, "the ▧ toggle starts the marquee");
            Drag(window, canvas, canvas.ToView(0.35, 0.28), canvas.ToView(0.65, 0.52));
            Eq(c1.Id, Ids414a(e.SelectedIds.Select(id => e.Document.Objects.Single(o => o.Id == id))), "the marquee selects the circle stroke");
            Eq(string.Join(",", e.SelectedIds), string.Join(",", canvas.SelectedIds), "the canvas outlines the selection");
            Eq(c1.Id, e.Repair.SelectedObject, "the single selection is the first selected");
            marquee.IsChecked = false;
            Pump(() => true);
            var lp = At414a(window, canvas, l1.X, l1.Y);
            window.MouseMove(lp, RawInputModifiers.Control);
            window.MouseDown(lp, MouseButton.Left, RawInputModifiers.Control);
            window.MouseUp(lp, MouseButton.Left, RawInputModifiers.Control);
            Pump(() => true);
            Eq($"{c1.Id},{l1.Id}", string.Join(",", e.SelectedIds), "Ctrl+click adds the line");
            window.MouseDown(lp, MouseButton.Left, RawInputModifiers.Control);
            window.MouseUp(lp, MouseButton.Left, RawInputModifiers.Control);
            Pump(() => true);
            Eq(c1.Id, string.Join(",", e.SelectedIds), "Ctrl+click again takes it out");

            // 筆跡校準: each kind gives InkCalibration.Calibrate's object (one stroke: Tk's stroke menu)
            var (rw, rh) = canvas.PictureSize;
            foreach (string kind in InkCalibration.StrokeKinds)
            {
                e.SelectObjects([c1.Id]);
                ClickItem414a(page, SmartInkNames.CalibratePrefix + kind);
                var want = InkCalibration.Calibrate(c1, kind, rw, rh, 850, 1100).Result;
                var got = e.Document.Objects.Single(o => o.Id == c1.Id);
                if (want is null) { Eq(c1, got, kind + ": unchanged"); continue; }
                Eq($"{want.Kind}|{want.Shape}|{want.Points?.Count}", $"{got.Kind}|{got.Shape}|{got.Points?.Count}", kind + ": as InkCalibration.Calibrate");
                NearValue(want.X, got.X, 1e-9, kind + " x");
                NearValue(want.W, got.W, 1e-9, kind + " w");
                e.Undo();
                Eq(c1, e.Document.Objects.Single(o => o.Id == c1.Id), kind + ": one undo step");
            }
            // two strokes: Tk's marquee menu, one undo step for both
            e.SelectObjects([c1.Id, l1.Id]);
            page.RefreshSmartInkMenus();
            True(Item414a(page, SmartInkNames.CalibratePrefix + "ellipse") is not { IsVisible: true }, "the several-strokes menu has no ellipse (Tk's marquee menu)");
            ClickItem414a(page, SmartInkNames.CalibratePrefix + "line");
            // user-approved correction 2026-11-21 (CHANGELOG): a closed stroke keeps its points under "line" (Tk fit_stroke_segments)
            True(e.Document.Objects.All(o => o.Points!.Count == InkCalibration.Calibrate(o.Id == c1.Id ? c1 : l1, "line", rw, rh, 850, 1100).Result!.Points!.Count),
                "both straightened as InkCalibration.Calibrate");
            True(e.Document.Objects.Single(o => o.Id == l1.Id).Points is { Count: 2 }, "the open line becomes two points");
            e.Undo();
            Eq($"{c1.Points!.Count},{l1.Points!.Count}", string.Join(",", e.Document.Objects.Select(o => o.Points!.Count)), "one undo step for both");

            // a drawn fraction: 自動幾何校準 changes nothing and says why
            e.Reset();
            e.SetTool("pen");
            Pump(() => canvas.Brush?.Kind == "pen");
            Draw414a(window, canvas, Line414a(0.5, 0.40, 0.5, 0.44, 10));
            Draw414a(window, canvas, Line414a(0.46, 0.47, 0.54, 0.47, 16));
            Draw414a(window, canvas, Line414a(0.5, 0.50, 0.5, 0.54, 10));
            var fraction = e.Document.Objects.ToList();
            True(FormulaOps.FractionParts(fraction) is not null, "the three drawn strokes are a fraction (FormulaOps.FractionParts)");
            e.SetTool("select");
            e.SelectObjects(fraction.Select(o => o.Id).ToList());
            ClickItem414a(page, SmartInkNames.CalibratePrefix + "auto");
            Eq(Ids414a(fraction), Ids414a(e.Document.Objects), "a fraction is not calibrated");
            True(fraction.Zip(e.Document.Objects).All(z => z.First == z.Second), "the strokes are untouched");
            Eq(Zh414a("edit.calibrate.fraction"), e.Status, "the status says to use the formula");

            // groups on release: three close strokes join, a far one does not, the dashed box shows
            e.Reset();
            e.SetTool("pen");
            Pump(() => canvas.Brush?.Kind == "pen");
            Draw414a(window, canvas, Line414a(0.30, 0.30, 0.36, 0.30, 12));
            Draw414a(window, canvas, Line414a(0.30, 0.32, 0.36, 0.32, 12));
            Draw414a(window, canvas, Line414a(0.30, 0.34, 0.36, 0.34, 12));
            True(canvas.GroupHighlight is not null, "the dashed group box shows after a stroke joins");
            Eq(string.Format(Zh414a("edit.group.joined"), 3), e.Status, "the status counts the group");
            Draw414a(window, canvas, Line414a(0.70, 0.70, 0.76, 0.70, 12));
            var s = e.Document.Objects.ToList();
            True(s[0].InkGroupId.Length > 0 && s[0].InkGroupId == s[1].InkGroupId && s[1].InkGroupId == s[2].InkGroupId, "three close strokes are one group");
            True(s[3].InkGroupId.Length > 0 && s[3].InkGroupId != s[0].InkGroupId, "the far stroke is its own group");
            True(s.All(o => o.InkStartedMs > 0 && o.InkFinishedMs >= o.InkStartedMs), "strokes carry their start and end time");
            Eq(4, s.Count, "four strokes");
            e.Undo();
            Eq(3, e.Document.Objects.Count, "grouping is in the stroke's undo step");
            e.Redo();
            // the pause: with the clock moved on 1 s per stroke, 1100 ms joins and 400 ms does not
            long fake = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 100_000;
            e.Clock = () => fake;
            Draw414a(window, canvas, Line414a(0.70, 0.72, 0.76, 0.72, 12));
            fake += 1000;
            Draw414a(window, canvas, Line414a(0.70, 0.74, 0.76, 0.74, 12));
            Eq(e.Document.Objects[^2].InkGroupId, e.Document.Objects[^1].InkGroupId, "1 s later with 1100 ms: joined");
            Need414a<NumericUpDown>(page, SmartInkNames.Pause).Value = 400;
            Pump(() => true);
            Eq(400, e.GroupPauseMs, "the pause box sets the pause");
            fake += 1000;
            Draw414a(window, canvas, Line414a(0.70, 0.76, 0.76, 0.76, 12));
            True(e.Document.Objects[^2].InkGroupId != e.Document.Objects[^1].InkGroupId, "1 s later with 400 ms: not joined");
            e.GroupPauseMs = 1100;
            e.Clock = () => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            for (int i = 0; i < 3; i++) e.Undo();
            s = e.Document.Objects.ToList();
            Eq(4, s.Count, "back to four strokes");

            // the group menu
            e.SetTool("select");
            e.SelectObjects([]);
            page.RefreshSmartInkMenus();
            Eq(string.Format(Zh414a("edit.group.header"), 1), Item414a(page, SmartInkNames.GroupHeader)?.Header as string, "the header counts the latest group");
            ClickItem414a(page, SmartInkNames.GroupSelect);
            Eq(s[3].Id, string.Join(",", e.SelectedIds), "選取最近群組: the latest stroke's group");
            var groups = Collection.InkGroups.PageGroups(e.Document.Objects, e.CurrentPage!.Uid);
            Eq(2, groups.Count, "two groups on the page");
            ClickItem414a(page, SmartInkNames.GroupNext);
            Eq(Ids414a(groups[(Collection.InkGroups.Navigate(s, e.CurrentPage.Uid, [s[3].Id], 1))!.Value]), string.Join(",", e.SelectedIds), "→ next group");
            ClickItem414a(page, SmartInkNames.GroupPrevious);
            Eq(s[3].Id, string.Join(",", e.SelectedIds), "← previous group");
            e.SelectObjects([s[2].Id, s[3].Id]);
            ClickItem414a(page, SmartInkNames.GroupMerge);
            var merged = e.Document.Objects.ToList();
            True(merged[2].InkGroupId == merged[3].InkGroupId && merged[2].InkGroupId != s[0].InkGroupId, "merge: the two selected get one new group");
            e.Undo();
            Eq(s[2].InkGroupId, e.Document.Objects[2].InkGroupId, "merge is one undo step");
            e.SelectObjects([s[3].Id]);
            page.RefreshSmartInkMenus();
            True(Item414a(page, SmartInkNames.GroupMerge)?.IsEnabled == false, "merge needs two selected strokes");
            e.SelectObjects([s[0].Id]);
            ClickItem414a(page, SmartInkNames.GroupSplitAt);
            var dialog = Need414a<Control>(page, SmartInkNames.SplitDialog);
            var count = Need414a<NumericUpDown>(dialog, SmartInkNames.SplitCount);
            Eq<decimal?>(1m, count.Value, "the split count starts at n/2 (3/2 = 1)");
            True(Need414a<Image>(dialog, SmartInkNames.SplitBefore).Source is not null && Need414a<Image>(dialog, SmartInkNames.SplitAfter).Source is not null, "both previews");
            count.Value = 2;
            Pump(() => true);
            Button414a(window, dialog, SmartInkNames.SplitConfirm);
            Pump(() => Find413b<Control>(page, SmartInkNames.SplitDialog) is null, 5);
            var split = e.Document.Objects.ToList();
            True(split[0].InkGroupId == split[1].InkGroupId && split[1].InkGroupId != split[2].InkGroupId && split[0].InkGroupId != s[0].InkGroupId,
                "split after the second stroke: two new groups");
            Eq($"{split[0].Id},{split[1].Id}", string.Join(",", e.SelectedIds), "the first part is selected");
            e.Undo();
            e.SelectObjects([s[0].Id]);
            ClickItem414a(page, SmartInkNames.GroupSplitAll);
            var single = e.Document.Objects.Take(3).Select(o => o.InkGroupId).ToList();
            True(single.Distinct().Count() == 3 && !single.Contains(s[0].InkGroupId), "split all: each stroke its own new group");
            e.Undo();
            Eq(s[0].InkGroupId, e.Document.Objects[1].InkGroupId, "split all is one undo step");
            ClickItem414a(page, SmartInkNames.GroupAuto);
            True(!e.AutoGroup, "the menu's 自動分組 turns grouping off");
            e.SetTool("pen");
            Pump(() => canvas.Brush?.Kind == "pen");
            Draw414a(window, canvas, Line414a(0.30, 0.36, 0.36, 0.36, 12));
            Eq("", e.Document.Objects[^1].InkGroupId, "grouping off: a new stroke has no group");
            e.Undo();
            ClickItem414a(page, SmartInkNames.GroupAuto);
            True(e.AutoGroup, "and on again");

            // English, dark, 1024 wide
            vm.SetLanguage(ShellText.En);
            Pump(() => true);
            Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            window.Width = 1024;
            Pump(() => true);
            var p2 = view.CurrentPage as EditPage ?? throw new InvalidOperationException("③ not shown after the language change");
            var gb = Need414a<Button>(p2, SmartInkNames.GroupButton);
            Eq(ShellText.Get(ShellText.En, "edit.group.button"), gb.Content as string, "English group button");
            Eq(ShellText.Get(ShellText.En, "edit.smart.hold"), Need414a<CheckBox>(p2, SmartInkNames.Hold).Content as string, "English hold option");
            foreach (string name in new[] { SmartInkNames.GroupButton, SmartInkNames.Marquee })
            {
                var c = Need414a<Control>(p2, name);
                var right = c.TranslatePoint(new Point(c.Bounds.Width, c.Bounds.Height), window);
                True(right is { } pt && pt.X <= window.Bounds.Width + 0.5 && pt.Y <= window.Bounds.Height + 0.5, name + " fits a 1024-wide window");
            }
            Application.Current.RequestedThemeVariant = ThemeVariant.Default;
            vm.SetLanguage(ShellText.Zh);
            window.Width = 1280;
            Pump(() => true);
        }
        finally { Close(window, vm); engine.Dispose(); }
    }

    // ------------------------------------------------------------------ T121
    /// <summary>T121: a group becomes editable text (placed as Tk, kept or replacing the ink, one undo step) and a
    /// formula object (manual: refused text, the fraction fix, placement as Tk, editing it); the formula picture's
    /// inked box matches Tk's with S4.3's limits (centre within 1% of the page width, 80% shared area); in the PDF the
    /// formula is a picture where its box is, with no invisible text, and the group's text can be found.</summary>
    private static void T121GroupTextAndFormula()
    {
        // the formula picture against Tk (S4.3 E6's limits)
        double worstCentre = 0, worstOverlap = 1;
        foreach (var c in Ref414a()["formula_stamp"]!.AsArray())
        {
            var o = Obj414a(c!["object"]!) with { PageUid = "p" };
            double W = D414a(c["W"]), H = D414a(c["H"]);
            string what = $"formula picture '{o.Text}' angle {o.Angle} on {W}x{H}";
            var stamp = FormulaOps.Stamp(o, W, H);
            if (c["stamp_rect"] is not JsonArray r) { True(stamp is null, what + ": nothing visible"); continue; }
            True(stamp is not null, what + ": a picture");
            double[] want = [D414a(r[0]), D414a(r[1]), D414a(r[2]), D414a(r[3])];
            double[] got = [stamp!.X0, stamp.Y0, stamp.X1, stamp.Y1];
            double centre = Math.Max(Math.Abs((want[0] + want[2]) / 2 - (got[0] + got[2]) / 2), Math.Abs((want[1] + want[3]) / 2 - (got[1] + got[3]) / 2)) / W;
            double ix = Math.Max(0, Math.Min(want[2], got[2]) - Math.Max(want[0], got[0]));
            double iy = Math.Max(0, Math.Min(want[3], got[3]) - Math.Max(want[1], got[1]));
            double overlap = ix * iy / Math.Max((want[2] - want[0]) * (want[3] - want[1]), (got[2] - got[0]) * (got[3] - got[1]));
            worstCentre = Math.Max(worstCentre, centre);
            worstOverlap = Math.Min(worstOverlap, overlap);
            True(centre <= 0.01, $"{what}: centre off by {centre:P2} of the page width");
            True(overlap >= 0.80, $"{what}: boxes share {overlap:P1}");
        }
        Measurements["t121_formula_worst_centre_share"] = Math.Round(worstCentre, 5);
        Measurements["t121_formula_worst_overlap"] = Math.Round(worstOverlap, 4);

        var (window, vm, _, page, engine) = Open414a("s414a-t121");
        try
        {
            var e = page.ViewModel;
            var canvas = page.Canvas;
            string outDir = NewDir("s414a-t121-out");
            Wait(e.Shared.SetAllowOdd(true));
            e.SetTool("pen");
            Pump(() => canvas.Brush is not null);
            Draw414a(window, canvas, Line414a(0.30, 0.30, 0.36, 0.30, 12));
            Draw414a(window, canvas, Line414a(0.30, 0.32, 0.36, 0.33, 12));
            var strokes = e.Document.Objects.ToList();
            Eq(strokes[0].InkGroupId, strokes[1].InkGroupId, "one group");
            e.SetTool("select");
            e.SelectObjects([]);

            // group → text, ink kept
            ClickItem414a(page, SmartInkNames.GroupText);
            var td = Need414a<Control>(page, SmartInkNames.TextDialog);
            True(Need414a<Image>(td, SmartInkNames.TextPreview).Source is Bitmap { PixelSize.Width: 440, PixelSize.Height: 170 }, "the 440 x 170 stroke preview");
            True(Need414a<CheckBox>(td, SmartInkNames.TextReplace).IsChecked == false, "keep the ink by default");
            Button414a(window, td, SmartInkNames.TextConfirm);
            True(Find413b<Control>(page, SmartInkNames.TextDialog) is not null && e.Document.Objects.Count == 2, "empty text: the dialog stays, nothing made");
            Need414a<TextBox>(td, SmartInkNames.TextEntry).Text = "你好";
            Button414a(window, td, SmartInkNames.TextConfirm);
            Pump(() => Find413b<Control>(page, SmartInkNames.TextDialog) is null, 5);
            var text = e.Document.Objects.Last();
            var place = Collection.InkGroups.TextPlacement(Collection.InkGroups.GroupBox(strokes.Select(Collection.InkGroups.Envelope))!.Value, "你好", false);
            Eq("text|你好|18|Microsoft JhengHei|#000000", $"{text.Kind}|{text.Text}|{text.FontSize}|{text.FontFamily}|{text.TextColor}", "a text object as Tk's");
            NearValue(place.X, text.X, 1e-9, "text x");
            NearValue(place.Y, text.Y, 1e-9, "text y (under the ink)");
            NearValue(place.W, text.W, 1e-9, "text w");
            NearValue(place.H, text.H, 1e-9, "text h");
            Eq(3, e.Document.Objects.Count, "the ink stays");
            Eq(text.Id, string.Join(",", e.SelectedIds), "the text is selected");
            e.Undo();
            Eq(Ids414a(strokes), Ids414a(e.Document.Objects), "one undo step");

            // replacing the ink
            e.SelectObjects([]);
            ClickItem414a(page, SmartInkNames.GroupText);
            td = Need414a<Control>(page, SmartInkNames.TextDialog);
            Need414a<TextBox>(td, SmartInkNames.TextEntry).Text = "你好";
            Need414a<CheckBox>(td, SmartInkNames.TextReplace).IsChecked = true;
            Button414a(window, td, SmartInkNames.TextConfirm);
            Pump(() => Find413b<Control>(page, SmartInkNames.TextDialog) is null, 5);
            Eq("text", string.Join(",", e.Document.Objects.Select(o => o.Kind)), "replace: only the text is left");
            NearValue(Collection.InkGroups.TextPlacement(Collection.InkGroups.GroupBox(strokes.Select(Collection.InkGroups.Envelope))!.Value, "你好", true).Y, e.Document.Objects[0].Y, 1e-9, "replace: over the ink");
            e.Undo();
            Eq(Ids414a(strokes), Ids414a(e.Document.Objects), "one undo step brings the ink back");

            // keep the text (for the export), then a formula from a drawn fraction
            e.Redo();
            string textId = e.Document.Objects.Single().Id;
            e.SetTool("pen");
            Pump(() => canvas.Brush?.Kind == "pen");
            Draw414a(window, canvas, Line414a(0.6, 0.50, 0.6, 0.54, 10));
            Draw414a(window, canvas, Line414a(0.56, 0.57, 0.64, 0.57, 16));
            Draw414a(window, canvas, Line414a(0.6, 0.60, 0.6, 0.64, 10));
            var fr = e.Document.Objects.Where(o => o.Kind == "ink").ToList();
            e.SetTool("select");
            e.SelectObjects(fr.Select(o => o.Id).ToList());
            ClickItem414a(page, SmartInkNames.FormulaManual);
            var fd = Need414a<Control>(page, SmartInkNames.FormulaDialog);
            var entry = Need414a<TextBox>(fd, SmartInkNames.FormulaEntry);
            entry.Text = "<script>";
            Pump(() => true);
            Button414a(window, fd, SmartInkNames.FormulaConfirm);
            Eq(Zh414a("edit.formula.error.invalid"), Need414a<TextBlock>(fd, SmartInkNames.FormulaError).Text, "a refused formula says why");
            Eq(4, e.Document.Objects.Count, "and changes nothing");
            Need414a<TextBox>(fd, SmartInkNames.FractionTop).Text = "1";
            Need414a<TextBox>(fd, SmartInkNames.FractionBottom).Text = "2";
            Button414a(window, fd, SmartInkNames.FractionApply);
            Eq("\\frac{1}{2}", entry.Text, "the fraction fix fills in \\frac{1}{2}");
            entry.Text = "1/2";
            Pump(() => true);
            True(Need414a<Image>(fd, SmartInkNames.FormulaPreview).Source is not null, "a live preview");
            Button414a(window, fd, SmartInkNames.FormulaConfirm);
            Pump(() => Find413b<Control>(page, SmartInkNames.FormulaDialog) is null, 5);
            var formula = e.Document.Objects.Single(o => o.Kind == "formula");
            var fp = FormulaOps.Placement(fr, "1/2");
            Eq($"1/2|{FormulaOps.FontSize}|{FormulaOps.Color}", $"{formula.Text}|{formula.FontSize}|{formula.TextColor}", "a formula object as Tk's");
            NearValue(fp.X, formula.X, 1e-9, "formula x");
            NearValue(fp.Y, formula.Y, 1e-9, "formula y");
            NearValue(fp.W, formula.W, 1e-9, "formula w");
            NearValue(fp.H, formula.H, 1e-9, "formula h");
            Eq($"{textId},{formula.Id}", Ids414a(e.Document.Objects), "the strokes are replaced");
            e.Undo();
            Eq($"{textId},{Ids414a(fr)}", Ids414a(e.Document.Objects), "one undo step brings the strokes back");
            e.Redo();

            // edit the formula
            e.SelectObjects([formula.Id]);
            ClickItem414a(page, SmartInkNames.FormulaEdit);
            fd = Need414a<Control>(page, SmartInkNames.FormulaDialog);
            entry = Need414a<TextBox>(fd, SmartInkNames.FormulaEntry);
            Eq("1/2", entry.Text, "the dialog shows the formula");
            entry.Text = "3/4";
            Pump(() => true);
            Button414a(window, fd, SmartInkNames.FormulaConfirm);
            Pump(() => Find413b<Control>(page, SmartInkNames.FormulaDialog) is null, 5);
            var edited = e.Document.Objects.Single(o => o.Kind == "formula");
            Eq($"{formula.Id}|3/4|{formula.X}|{formula.W}", $"{edited.Id}|{edited.Text}|{edited.X}|{edited.W}", "the same object, new text, same box");

            // the PDF: the formula is a picture inside its box, no invisible text; the group text is searchable
            e.Shared.SetOutput(outDir, "with");
            Wait(e.Shared.Export());
            True(e.Shared.LastExport is not null, "exported: " + e.Shared.Status);
            string with = e.Shared.LastExport!.Path;
            string pageText = engine.Get()!.PageText(with, 0);
            True(pageText.Contains("你好", StringComparison.Ordinal), "the group's text can be found: " + pageText);
            True(!pageText.Contains("3/4", StringComparison.Ordinal), "a formula puts no invisible text (Tk): " + pageText);
            e.Document.RemoveObject(edited.Id);
            e.Shared.SetOutput(outDir, "without");
            Wait(e.Shared.Export());
            string without = e.Shared.LastExport!.Path;
            var size = engine.Get()!.Inspect(with).PageSizes[0];
            int w = (int)Math.Ceiling(size.Width), h = (int)Math.Ceiling(size.Height);
            var a = engine.Get()!.Render(with, 0, w, h);
            var b = engine.Get()!.Render(without, 0, w, h);
            int x0 = w, y0 = h, x1 = -1, y1 = -1;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * a.Stride + x * 4;
                    if (Math.Abs(a.Bgra[i] - b.Bgra[i]) + Math.Abs(a.Bgra[i + 1] - b.Bgra[i + 1]) + Math.Abs(a.Bgra[i + 2] - b.Bgra[i + 2]) > 60)
                    { x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); x1 = Math.Max(x1, x); y1 = Math.Max(y1, y); }
                }
            True(x1 >= 0, "the formula changed pixels in the PDF");
            var st = FormulaOps.Stamp(edited, size.Width, size.Height)!;
            double off = Math.Max(Math.Abs((x0 + x1 + 1) / 2.0 - (st.X0 + st.X1) / 2), Math.Abs((y0 + y1 + 1) / 2.0 - (st.Y0 + st.Y1) / 2)) / w;
            Measurements["t121_pdf_formula_centre_share"] = Math.Round(off, 5);
            True(off <= 0.01, $"in the PDF the formula is {off:P2} of the page width from its picture's place");
            True(x0 >= edited.X * w - edited.W * w / 2 - 2 && x1 <= edited.X * w + edited.W * w / 2 + 2, "the formula stays inside its box");
        }
        finally { Close(window, vm); engine.Dispose(); }
    }

    // ------------------------------------------------------------------ T122
    /// <summary>T122: a page with 500 pen strokes in groups: every stroke release (grouping), a long held stroke
    /// (recognition), selecting and stepping through groups and calibrating keep each UI slice under 0.1 s.</summary>
    private static void T122SmartInkSpeed()
    {
        var (window, vm, _, page, engine) = Open414a("s414a-t122");
        try
        {
            var e = page.ViewModel;
            var canvas = page.Canvas;
            var rnd = new Random(122);
            string uid = e.Document.Pages[0].Uid;
            e.Document.AddObjects(Enumerable.Range(0, 500).Select(k => new PageObject("p" + k, uid, "ink",
                X: 0.05 + 0.9 * (k % 25) / 25.0, Y: 0.05 + 0.9 * (k / 25) / 20.0, W: 0.03, H: 0.02, Brush: "pen", Stroke: "#000000", StrokeWidth: 3,
                Points: Enumerable.Range(0, 20).Select(i => new ObjectPoint(i / 19.0, rnd.NextDouble())).ToArray(),
                InkGroupId: "g" + k / 5, InkStartedMs: 1000 + k * 300, InkFinishedMs: 1200 + k * 300)).ToList());
            var settle = Stopwatch.StartNew();
            Pump(() => settle.Elapsed.TotalSeconds > 1.5, 5);
            e.SetTool("pen");
            Pump(() => canvas.Brush is not null);

            double Slice(Action act)
            {
                double before = _maxUiSlice;
                _maxUiSlice = 0;
                act();
                double got = _maxUiSlice;
                _maxUiSlice = Math.Max(before, got);
                return got;
            }

            double worstRelease = 0;
            for (int k = 0; k < 20; k++)
            {
                var pts = Line414a(0.1 + k * 0.03, 0.5, 0.12 + k * 0.03, 0.52, 10);
                PressMove414a(window, canvas, pts);
                worstRelease = Math.Max(worstRelease, Slice(() => Release414a(window, canvas, pts[^1])));
            }
            Eq(520, e.Document.Objects.Count, "20 strokes added");
            var longStroke = Enumerable.Range(0, 300).Select(i => (0.2 + 0.6 * i / 299.0, 0.8 + 0.02 * Math.Sin(i / 7.0))).ToList();
            PressMove414a(window, canvas, longStroke);
            double hold = Slice(() => Still414a(SmartInk.HoldDelayMs + 250));
            Release414a(window, canvas, longStroke[^1]);
            e.SetTool("select");
            double menus = Slice(() =>
            {
                e.SelectObjects([]);
                e.SelectCurrentGroup();
                for (int i = 0; i < 10; i++) e.NavigateGroup(1);
                e.SelectObjects(["p0", "p1", "p2", "p3", "p4"]);
                e.CalibrateSelected("smooth", canvas.PictureSize.Width, canvas.PictureSize.Height, 850, 1100);
                Pump(() => true);
            });
            Measurements["t122_release_max_slice_s"] = Math.Round(worstRelease, 4);
            Measurements["t122_hold_max_slice_s"] = Math.Round(hold, 4);
            Measurements["t122_group_menu_max_slice_s"] = Math.Round(menus, 4);
            True(worstRelease < 0.1, $"stroke release with 500 strokes: longest UI slice {worstRelease:0.000}s");
            True(hold < 0.1, $"hold recognition of a 300-point stroke: longest UI slice {hold:0.000}s");
            True(menus < 0.1, $"group selection, navigation and calibration: longest UI slice {menus:0.000}s");
        }
        finally { Close(window, vm); engine.Dispose(); }
    }
}
