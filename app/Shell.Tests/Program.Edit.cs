using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.UI;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Collection;
using DuplexScanPDF.Shell.UI.Edit;
using DuplexScanPDF.Shell.UI.Repair;
using DuplexScanPDF.Shell.UI.Workspace;
using DuplexScanPDF.Notes.Engine;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.3a T32-T37 (S4_3A_EDIT_SPEC 6.2): mode ③ "content editing" in the real shell, with simulated mouse
/// and keyboard input. Written by Claude before the page; the implementing branch does not change these.</summary>
internal static partial class Program
{
    private static (Window Window, ShellViewModel Vm, ShellView View, EditPage Page) OpenEdit(EngineHost engine, string shellData)
    {
        var notes = NotesEnv([], out _);
        notes = new NotesEnvironment
        {
            DataDirectory = notes.DataDirectory, Engine = engine, Recordings = notes.Recordings, LegacyRootsFile = null, DefaultRoot = notes.DefaultRoot,
        };
        var (window, vm, view) = Open(Services(notes, shellData));
        vm.Navigate(ShellViewModel.EditKey);
        Pump(() => true);
        var page = view.CurrentPage as EditPage ?? throw new InvalidOperationException("edit page not shown: " + view.CurrentPage?.Name);
        return (window, vm, view, page);
    }

    /// <summary>Press, move in steps, release, with modifiers held (Shift for a straight stroke).</summary>
    private static void Stroke(Window window, Control control, IReadOnlyList<Point> points, RawInputModifiers held = RawInputModifiers.None)
    {
        var a = InWindow(control, points[0], window);
        window.MouseMove(a, held);
        window.MouseDown(a, MouseButton.Left, held);
        foreach (var p in points.Skip(1))
        {
            window.MouseMove(InWindow(control, p, window), held | RawInputModifiers.LeftMouseButton);
            Pump(() => true);
        }
        window.MouseUp(InWindow(control, points[^1], window), MouseButton.Left, held);
        Pump(() => true);
    }

    /// <summary>Points of a stroke from (x0, y0) to (x1, y1) (page fractions) on the canvas, in <paramref name="steps"/> steps.</summary>
    private static List<Point> Along(PageCanvas canvas, double x0, double y0, double x1, double y1, int steps = 24) =>
        Enumerable.Range(0, steps + 1).Select(i => canvas.ToView(x0 + (x1 - x0) * i / steps, y0 + (y1 - y0) * i / steps)).ToList();

    private static string State(PageItem p) => $"{p.PageRotation}|{p.MirrorH}|{p.MirrorV}";

    /// <summary>T32: ③ is its own page with its controls; the four turn buttons act on the selected pages (or the
    /// current page); Ctrl+R / Ctrl+Shift+R turn them too; the grid and the canvas show the turned pages; each turn
    /// is one undo step; the objects on a page turn with it.</summary>
    private static void T32EditTurn()
    {
        string dir = NewDir("edit32");
        var engine = RealEngine();
        CollectionSources(dir, engine, pictures: 3, pdf: false, width: 600, height: 800);
        var (window, vm, _, page) = OpenEdit(engine, NewDir("edit32-shell"));
        try
        {
            var e = page.ViewModel;
            True(ReferenceEquals(e, vm.Edit), "the page shows the shell's view model");
            var names = page.GetVisualDescendants().OfType<Control>().Select(x => x.Name).Where(n => n is not null).ToHashSet();
            foreach (string name in new[]
                     {
                         EditPage.Names.Undo, EditPage.Names.Redo, EditPage.Names.Reset, EditPage.Names.TurnRight, EditPage.Names.TurnLeft,
                         EditPage.Names.MirrorH, EditPage.Names.MirrorV, EditPage.Names.Pages, EditPage.Names.Canvas, EditPage.Names.Tool,
                         EditPage.Names.BrushColor, EditPage.Names.BrushWidth, EditPage.Names.BrushOpacity, EditPage.Names.BrushStraight,
                         EditPage.Names.Smoothing, EditPage.Names.Pressure, EditPage.Names.MosaicStrength, EditPage.Names.AddText,
                         EditPage.Names.AddShape, EditPage.Names.AddPicture, EditPage.Names.Layer, EditPage.Names.RemoveObject,
                         EditPage.Names.OutputFolder, EditPage.Names.OutputName, EditPage.Names.Export, EditPage.Names.Status,
                     })
                True(names.Contains(name), "control " + name);
            True(!AllText(page).Contains("這個模式還在搬家", StringComparison.Ordinal), "not the placeholder");

            Wait(e.Shared.SetFolder(dir));
            Wait(e.Shared.SetOrder(CollectionOrder.Direct));
            Pump(() => page.Grid.ItemCount == 3, 10);
            var p = e.Document.Pages;
            string a = p[0].Uid, b = p[1].Uid, c = p[2].Uid;
            string rect = e.Repair.AddShape("rect", 0.25, 0.25, 0.2, 0.1) ?? throw new InvalidOperationException("no shape: " + e.Repair.Status);

            // the button turns the selected pages: first and third
            e.SelectPages([a, c]);
            Click(page, EditPage.Names.TurnRight);
            Eq("90|False|False,0|False|False,90|False|False", string.Join(",", e.Document.Pages.Select(State)), "turned right: the selected pages");
            var shape = e.Document.Objects.Single(o => o.Id == rect);
            NearValue(0.75, shape.X, 1e-9, "the shape follows its page (x)");
            NearValue(0.25, shape.Y, 1e-9, "the shape follows its page (y)");
            Eq(90, shape.Angle, "the shape turns with its page");
            Pump(() => page.Grid.Pages.Select(State).SequenceEqual(e.Document.Pages.Select(State)), 10);
            Eq(string.Join(",", e.Document.Pages.Select(State)), string.Join(",", page.Grid.Pages.Select(State)), "the grid shows the turned pages");
            Pump(() => page.Canvas.PageShown && page.Canvas.Page?.PageRotation == 90, 20);
            True(page.Canvas.PageRect.Width > page.Canvas.PageRect.Height, "the canvas shows the turned (now landscape) page: " + page.Canvas.PageRect);
            e.Undo();
            Eq("0|False|False,0|False|False,0|False|False", string.Join(",", e.Document.Pages.Select(State)), "one undo step for both pages");
            e.Redo();

            // left, mirrors
            Click(page, EditPage.Names.TurnLeft);
            Eq("0|False|False,0|False|False,0|False|False", string.Join(",", e.Document.Pages.Select(State)), "turned back left");
            Click(page, EditPage.Names.MirrorH);
            Click(page, EditPage.Names.MirrorV);
            Eq("0|True|True,0|False|False,0|True|True", string.Join(",", e.Document.Pages.Select(State)), "mirrored both ways");
            e.Undo(); e.Undo();

            // no selection: the current page; Ctrl+R and Ctrl+Shift+R
            e.SelectPages([]);
            e.Document.SetCurrentPage(2);
            page.Canvas.Focus();
            window.KeyPressQwerty(PhysicalKey.R, RawInputModifiers.Control);
            Pump(() => true);
            Eq("0|False|False,90|False|False,0|False|False", string.Join(",", e.Document.Pages.Select(State)), "Ctrl+R turns the current page");
            window.KeyPressQwerty(PhysicalKey.R, RawInputModifiers.Control | RawInputModifiers.Shift);
            Pump(() => true);
            Eq("0|False|False,0|False|False,0|False|False", string.Join(",", e.Document.Pages.Select(State)), "Ctrl+Shift+R turns it back");
        }
        finally { Close(window, vm); engine.Dispose(); }
    }

    private static void Click(Control root, string name)
    {
        var button = root.GetVisualDescendants().OfType<Button>().FirstOrDefault(x => x.Name == name) ?? throw new InvalidOperationException("no button " + name);
        True(button.IsEffectivelyEnabled, name + " is enabled");
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump(() => true);
    }

    /// <summary>T33: pen, highlighter and a straight stroke with Shift drawn with the mouse: each one object and one
    /// undo step; a free pen stroke carries pressure, a highlighter none; Esc leaves brush mode; the exported red pen
    /// stroke is where the object says (centre within 1% of the page width).</summary>
    private static void T33EditBrush()
    {
        string dir = NewDir("edit33"), outDir = NewDir("edit33-out");
        var engine = RealEngine();
        CollectionSources(dir, engine, pictures: 1, pdf: false, width: 600, height: 800);
        var (window, vm, _, page) = OpenEdit(engine, NewDir("edit33-shell"));
        try
        {
            var e = page.ViewModel;
            var canvas = page.Canvas;
            Wait(e.Shared.SetFolder(dir));
            Wait(e.Shared.SetAllowOdd(true));            // one page: an odd count must be allowed to export
            e.SelectPages([e.Document.Pages[0].Uid]);
            Pump(() => canvas.PageShown, 20);

            e.SetTool("pen");
            Pump(() => canvas.Brush is not null);
            Eq("pen", canvas.Brush!.Kind, "the canvas is in pen mode");
            e.SetBrushColor("#e53935");
            e.SetBrushWidth(12);
            Pump(() => canvas.Brush!.Width == 12);
            Stroke(window, canvas, Along(canvas, 0.3, 0.5, 0.7, 0.5));
            var pressed = e.Document.Objects.Single();
            Eq("ink|pen|#e53935", $"{pressed.Kind}|{pressed.Brush}|{pressed.Stroke}", "one pen stroke");
            True(pressed.Points!.Count >= 2 && pressed.Points.All(q => q.Pressure is not null), "a free pen stroke carries pressure");
            True(e.CanUndo, "a stroke is an undo step");
            e.Undo();
            Eq(0, e.Document.Objects.Count, "undo removes the stroke");

            // the place check uses a stroke of even width: with pressure the red pixels' mean leans towards the
            // thicker (slower) end, which is not a misplacement
            e.SetPressure(false);
            Stroke(window, canvas, Along(canvas, 0.3, 0.5, 0.7, 0.5));
            var pen = e.Document.Objects.Single();
            True(pen.Points!.All(q => q.Pressure is null), "pressure off: no pressure kept");
            NearValue(0.5, pen.X, 0.02, "stroke centre x");
            NearValue(0.5, pen.Y, 0.02, "stroke centre y");
            True(canvas.ActiveStroke is null, "the stroke ended");

            // in the PDF
            e.Shared.SetOutput(outDir, "brush");
            Wait(e.Shared.Export());
            True(e.Shared.LastExport is not null, "exported: " + e.Shared.Status);
            var size = engine.Get()!.Inspect(e.Shared.LastExport!.Path).PageSizes[0];
            int w = (int)Math.Ceiling(size.Width), h = (int)Math.Ceiling(size.Height);
            var rendered = engine.Get()!.Render(e.Shared.LastExport.Path, 0, w, h);
            var red = RedCentre(rendered.Bgra, rendered.Stride, true, 0, 0, w, h) ?? throw new InvalidOperationException("the red stroke is not in the PDF");
            double off = Math.Max(Math.Abs(red.X / w - pen.X), Math.Abs(red.Y / h - pen.Y) * h / w);
            Measurements["t33_pdf_centre_share"] = Math.Round(off, 5);
            True(off <= 0.01, $"in the PDF the stroke is {off:P2} of the page width from its place");

            // highlighter: no pressure
            e.SetTool("highlighter");
            Pump(() => canvas.Brush?.Kind == "highlighter");
            Stroke(window, canvas, Along(canvas, 0.2, 0.3, 0.6, 0.35));
            var hl = e.Document.Objects.Last();
            Eq("ink|highlighter|#fff000|40", $"{hl.Kind}|{hl.Brush}|{hl.Stroke}|{hl.Opacity}", "a highlighter stroke with its defaults");
            True(hl.Points!.All(q => q.Pressure is null), "a highlighter has no pressure");

            // straight with Shift: two points, level
            e.SetTool("pen");
            e.SetBrushMode(straight: true);
            Pump(() => canvas.Brush?.Mode == "straight");
            Stroke(window, canvas, Along(canvas, 0.2, 0.7, 0.6, 0.74, 8), RawInputModifiers.Shift);
            var line = e.Document.Objects.Last();
            Eq(2, line.Points!.Count, "a straight stroke keeps its two ends");
            NearValue(line.Points[0].Y, line.Points[1].Y, 1e-9, "Shift keeps it level");
            Eq(3, e.Document.Objects.Count, "three strokes");
            e.Undo();
            Eq(2, e.Document.Objects.Count, "one undo step per stroke");

            // Esc: back to selecting
            canvas.Focus();
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Pump(() => true);
            Eq("select", e.Tool, "Esc leaves brush mode");
            True(canvas.Brush is null, "the canvas is not in brush mode");
        }
        finally { Close(window, vm); engine.Dispose(); }
    }

    /// <summary>T34: an ASCII and a Chinese text added through the text dialog, one changed by double-clicking it,
    /// one with "cover" (white background); after export both texts can be found in the PDF.</summary>
    private static void T34EditText()
    {
        string dir = NewDir("edit34"), outDir = NewDir("edit34-out");
        var engine = RealEngine();
        CollectionSources(dir, engine, pictures: 1, pdf: false, width: 600, height: 800);
        var (window, vm, _, page) = OpenEdit(engine, NewDir("edit34-shell"));
        try
        {
            var e = page.ViewModel;
            var canvas = page.Canvas;
            Wait(e.Shared.SetFolder(dir));
            Wait(e.Shared.SetAllowOdd(true));            // one page: an odd count must be allowed to export
            e.SelectPages([e.Document.Pages[0].Uid]);
            Pump(() => canvas.PageShown, 20);

            page.OpenTextDialog(null);
            var d = page.TextDialog ?? throw new InvalidOperationException("the text dialog did not open");
            d.SetText("Checked 2026");
            d.SetSize(20);
            d.Apply();
            Pump(() => page.TextDialog is null);
            var ascii = e.Document.Objects.Single();
            Eq("text|Checked 2026|", $"{ascii.Kind}|{ascii.Text}|{ascii.Background}", "an ASCII text without cover");
            True(TextOps.IsNative(ascii), "it goes into the PDF as text");

            page.OpenTextDialog(null);
            d = page.TextDialog!;
            d.SetText("修正後的金額");
            d.SetCover(true);
            d.Apply();
            Pump(() => page.TextDialog is null);
            var chinese = e.Document.Objects.Last();
            Eq("修正後的金額|#FFFFFF", $"{chinese.Text}|{chinese.Background}", "a Chinese text with a white cover (also when new, E-D4)");
            e.Undo();
            Eq(1, e.Document.Objects.Count, "one undo step per text");
            e.Redo();

            // double-click the ASCII text: the dialog opens with it; change it
            e.Repair.SelectObject(null);
            Pump(() => true);
            var at = InWindow(canvas, canvas.ToView(ascii.X, ascii.Y), window);
            window.MouseDown(at, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(at, MouseButton.Left, RawInputModifiers.None);
            window.MouseDown(at, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(at, MouseButton.Left, RawInputModifiers.None);
            Pump(() => page.TextDialog is not null, 5);
            d = page.TextDialog ?? throw new InvalidOperationException("double-click did not open the text");
            Eq("Checked 2026", d.GetText(), "the dialog shows the text");
            d.SetText("Checked 2026 OK");
            d.Apply();
            Pump(() => page.TextDialog is null);
            Eq("Checked 2026 OK", e.Document.Objects.Single(o => o.Id == ascii.Id).Text, "changed in place");

            e.Shared.SetOutput(outDir, "text");
            Wait(e.Shared.Export());
            True(e.Shared.LastExport is not null, "exported: " + e.Shared.Status);
            string text = engine.Get()!.PageText(e.Shared.LastExport!.Path, 0);
            True(text.Contains("Checked 2026 OK", StringComparison.Ordinal), "the ASCII text can be found: " + text);
            True(text.Contains("修正後的金額", StringComparison.Ordinal), "the Chinese text can be found: " + text);
        }
        finally { Close(window, vm); engine.Dispose(); }
    }

    /// <summary>A 600 x 800 PNG of random grey pixels: a mosaic over it must make blocks.</summary>
    private static string NoisePng(string dir)
    {
        const int w = 600, h = 800;
        var rnd = new Random(43);
        var rgb = new byte[w * h * 3];
        for (int i = 0; i < w * h; i++) rgb[i * 3] = rgb[i * 3 + 1] = rgb[i * 3 + 2] = (byte)rnd.Next(0, 256);
        string path = Path.Combine(dir, "noise.png");
        File.WriteAllBytes(path, ImageDecoder.EncodeRgbPng(rgb, w, h));
        return path;
    }

    /// <summary>Share of pixels in the rectangle equal (within 3 per channel) to their right-hand neighbour.</summary>
    private static double Flatness(RenderedPage p, int x0, int y0, int x1, int y1)
    {
        long same = 0, all = 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1 - 1; x++)
            {
                int i = y * p.Stride + x * 4;
                bool eq = Math.Abs(p.Bgra[i] - p.Bgra[i + 4]) <= 3 && Math.Abs(p.Bgra[i + 1] - p.Bgra[i + 5]) <= 3 && Math.Abs(p.Bgra[i + 2] - p.Bgra[i + 6]) <= 3;
                if (eq) same++;
                all++;
            }
        return all == 0 ? 0 : (double)same / all;
    }

    /// <summary>T35: a mosaic drawn with the mouse becomes one object; the first one shows the notice that a mosaic
    /// only covers things on screen (once); after export the brushed band is made of blocks.</summary>
    private static void T35EditMosaic()
    {
        string dir = NewDir("edit35"), outDir = NewDir("edit35-out");
        var engine = RealEngine();
        NoisePng(dir);
        var (window, vm, _, page) = OpenEdit(engine, NewDir("edit35-shell"));
        try
        {
            var e = page.ViewModel;
            var canvas = page.Canvas;
            Wait(e.Shared.SetFolder(dir));
            Wait(e.Shared.SetAllowOdd(true));            // one page: an odd count must be allowed to export
            e.SelectPages([e.Document.Pages[0].Uid]);
            Pump(() => canvas.PageShown, 20);
            int notices = 0;
            e.MosaicNotice += () => notices++;

            e.SetTool("mosaic");
            e.SetBrushWidth(24);
            e.SetMosaicStrength(3);
            Pump(() => canvas.Brush?.Kind == "mosaic");
            True(!e.MosaicNoticeShown, "no notice before the first mosaic");
            Stroke(window, canvas, Along(canvas, 0.2, 0.5, 0.8, 0.5));
            var m = e.Document.Objects.Single();
            Eq("mosaic|mosaic|3", $"{m.Kind}|{m.Brush}|{m.MosaicStrength}", "one mosaic object");
            Eq(1, notices, "the notice after the first mosaic");
            Pump(() => page.GetVisualDescendants().OfType<Control>().Any(x => x.Name == EditPage.Names.MosaicNotice && x.IsEffectivelyVisible), 5);
            True(page.GetVisualDescendants().OfType<Control>().Any(x => x.Name == EditPage.Names.MosaicNotice && x.IsEffectivelyVisible), "the notice is shown on the page");
            Stroke(window, canvas, Along(canvas, 0.2, 0.8, 0.8, 0.8));
            Eq(1, notices, "only once");

            e.Shared.SetOutput(outDir, "mosaic");
            Wait(e.Shared.Export());
            True(e.Shared.LastExport is not null, "exported: " + e.Shared.Status);
            var size = engine.Get()!.Inspect(e.Shared.LastExport!.Path).PageSizes[0];
            int w = (int)Math.Ceiling(size.Width * 2), h = (int)Math.Ceiling(size.Height * 2);
            var rendered = engine.Get()!.Render(e.Shared.LastExport.Path, 0, w, h);
            int band = h / 2;
            double inBand = Flatness(rendered, (int)(w * 0.3), band - 4, (int)(w * 0.7), band + 4);
            double outside = Flatness(rendered, (int)(w * 0.3), (int)(h * 0.3) - 4, (int)(w * 0.7), (int)(h * 0.3) + 4);
            Measurements["t35_flat_in_band"] = Math.Round(inBand, 3);
            Measurements["t35_flat_outside"] = Math.Round(outside, 3);
            True(inBand >= 0.8 && outside <= 0.3, $"the brushed band is made of blocks: {inBand:P0} flat inside, {outside:P0} outside");
        }
        finally { Close(window, vm); engine.Dispose(); }
    }

    /// <summary>T36: ①②③ share one document: a shape added in ② is on ③'s canvas; a page turned in ③ is turned
    /// in ②'s grid and canvas.</summary>
    private static void T36EditShared()
    {
        string dir = NewDir("shared36");
        var engine = RealEngine();
        CollectionSources(dir, engine, pictures: 3, pdf: false, width: 600, height: 800);
        var notes = NotesEnv([], out _);
        notes = new NotesEnvironment
        {
            DataDirectory = notes.DataDirectory, Engine = engine, Recordings = notes.Recordings, LegacyRootsFile = null, DefaultRoot = notes.DefaultRoot,
        };
        var (window, vm, view) = Open(Services(notes, NewDir("shared36-shell")));
        try
        {
            vm.Navigate(ShellViewModel.RepairKey);
            Pump(() => true);
            var repairPage = (RepairPage)view.CurrentPage!;
            var r = repairPage.ViewModel;
            Wait(r.Shared.SetFolder(dir));
            Wait(r.Shared.SetOrder(CollectionOrder.Direct));
            r.SelectPages([r.Document.Pages[0].Uid]);
            string id = r.AddShape("rect", 0.3, 0.3, 0.2, 0.1) ?? throw new InvalidOperationException("no shape: " + r.Status);

            vm.Navigate(ShellViewModel.EditKey);
            Pump(() => true);
            var editPage = (EditPage)view.CurrentPage!;
            var e = editPage.ViewModel;
            True(ReferenceEquals(e.Document, r.Document) && ReferenceEquals(e.Repair, r), "one document and one set of object tools");
            e.SelectPages([e.Document.Pages[0].Uid]);
            Pump(() => editPage.Canvas.PageShown, 20);
            True(editPage.Canvas.Page?.Uid == e.Document.Pages[0].Uid, "③ shows the page");
            True(e.Document.Objects.Any(o => o.Id == id), "the shape from ② is in ③");
            Eq(1, e.TurnPages(90), "turned in ③");

            vm.Navigate(ShellViewModel.RepairKey);
            Pump(() => true);
            Pump(() => repairPage.Grid.Pages.Count == 3 && repairPage.Grid.Pages[0].PageRotation == 90, 10);
            Eq(90, repairPage.Grid.Pages[0].PageRotation, "②'s grid shows the turned page");
            r.SelectPages([r.Document.Pages[0].Uid]);
            Pump(() => repairPage.Canvas.PageShown && repairPage.Canvas.Page?.PageRotation == 90, 20);
            True(repairPage.Canvas.PageRect.Width > repairPage.Canvas.PageRect.Height, "②'s canvas shows it turned");
            var shape = r.Document.Objects.Single(o => o.Id == id);
            NearValue(0.7, shape.X, 1e-9, "the shape turned with it");
        }
        finally { Close(window, vm); engine.Dispose(); }
    }

    /// <summary>T37: 200 pages with 200 pen strokes each: drawing one more stroke never holds the UI thread for 0.1 s;
    /// turning all 200 pages (with their 40,000 objects) takes at most 1 s until the canvas shows it.</summary>
    private static void T37EditScale()
    {
        string dir = NewDir("edit37");
        var engine = RealEngine();
        CollectionSources(dir, engine, pictures: 200, pdf: false, width: 300, height: 420, jpeg: true);
        var (window, vm, _, page) = OpenEdit(engine, NewDir("edit37-shell"));
        try
        {
            var e = page.ViewModel;
            var canvas = page.Canvas;
            Wait(e.Shared.SetFolder(dir));
            Wait(e.Shared.SetOrder(CollectionOrder.Direct));
            Eq(200, e.Document.Pages.Count, "200 pages");
            var rnd = new Random(37);
            var strokes = new List<PageObject>();
            foreach (var p in e.Document.Pages)
                for (int k = 0; k < 200; k++)
                {
                    var pts = Enumerable.Range(0, 12).Select(i => new ObjectPoint(i / 11.0, rnd.NextDouble(), 0.6 + rnd.NextDouble() * 0.5, i * 16)).ToArray();
                    strokes.Add(new PageObject(Guid.NewGuid().ToString("N"), p.Uid, "ink", X: rnd.NextDouble(), Y: rnd.NextDouble(), W: 0.1, H: 0.05,
                        Brush: "pen", Stroke: "#000000", StrokeWidth: 3, Points: pts));
                }
            e.Document.AddObjects(strokes);
            Eq(40_000, e.Document.Objects.Count, "40,000 strokes");
            e.SelectPages([e.Document.Pages[0].Uid]);
            Pump(() => canvas.PageShown, 30);

            e.SetTool("pen");
            Pump(() => canvas.Brush is not null);
            double old = _maxUiSlice;
            _maxUiSlice = 0;
            Stroke(window, canvas, Along(canvas, 0.1, 0.1, 0.9, 0.9, 40));
            double slice = _maxUiSlice;
            _maxUiSlice = Math.Max(old, slice);
            Eq(40_001, e.Document.Objects.Count, "the new stroke was added");
            Measurements["t37_stroke_max_ui_slice_s"] = Math.Round(slice, 3);
            True(slice < 0.1, $"longest UI slice while drawing {slice:0.000}s (< 0.1 s)");

            e.SetTool("select");
            e.SelectPages(e.Document.Pages.Select(p => p.Uid).ToList());
            var sw = Stopwatch.StartNew();
            Eq(200, e.TurnPages(90), "all pages turned");
            Pump(() => canvas.Page?.PageRotation == 90 && canvas.PageShown, 10);
            double turn = sw.Elapsed.TotalSeconds;
            Measurements["t37_turn_200_s"] = Math.Round(turn, 3);
            True(turn <= 1.0, $"turning 200 pages took {turn:0.000}s (<= 1 s)");
        }
        finally { Close(window, vm); engine.Dispose(); }
    }

    /// <summary>T38 (added after the Copilot UI review): when another page is shown while a stroke is being drawn,
    /// the stroke is dropped (it is not added to the new page) and the pointer is released; Esc during a stroke
    /// also drops it.</summary>
    private static void T38EditPageChange()
    {
        string dir = NewDir("edit38");
        var engine = RealEngine();
        CollectionSources(dir, engine, pictures: 2, pdf: false, width: 600, height: 800);
        var (window, vm, _, page) = OpenEdit(engine, NewDir("edit38-shell"));
        try
        {
            var e = page.ViewModel;
            var canvas = page.Canvas;
            Wait(e.Shared.SetFolder(dir));
            Wait(e.Shared.SetOrder(CollectionOrder.Direct));
            e.SelectPages([e.Document.Pages[0].Uid]);
            Pump(() => canvas.PageShown, 20);
            e.SetTool("pen");
            Pump(() => canvas.Brush is not null);

            var pts = Along(canvas, 0.3, 0.5, 0.7, 0.5);
            window.MouseMove(InWindow(canvas, pts[0], window));
            window.MouseDown(InWindow(canvas, pts[0], window), MouseButton.Left);
            foreach (var p in pts.Skip(1).Take(10)) { window.MouseMove(InWindow(canvas, p, window), RawInputModifiers.LeftMouseButton); Pump(() => true); }
            True(canvas.ActiveStroke is not null, "a stroke is being drawn");
            var second = e.Document.Pages[1].Uid;
            e.SelectPages([second]);
            Pump(() => canvas.Page?.Uid == second, 10);
            True(canvas.ActiveStroke is null, "another page: the stroke is dropped");
            window.MouseUp(InWindow(canvas, pts[^1], window), MouseButton.Left);
            Pump(() => true);
            Eq(0, e.Document.Objects.Count, "nothing was added to either page");

            // Esc during a stroke (on the second page, once its picture is shown: before that it has no page area)
            Pump(() => canvas.PageShown, 20);
            pts = Along(canvas, 0.3, 0.5, 0.7, 0.5);
            window.MouseMove(InWindow(canvas, pts[0], window));
            window.MouseDown(InWindow(canvas, pts[0], window), MouseButton.Left);
            foreach (var p in pts.Skip(1).Take(10)) { window.MouseMove(InWindow(canvas, p, window), RawInputModifiers.LeftMouseButton); Pump(() => true); }
            True(canvas.ActiveStroke is not null, "a second stroke is being drawn");
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Pump(() => true);
            True(canvas.ActiveStroke is null, "Esc drops it");
            window.MouseUp(InWindow(canvas, pts[^1], window), MouseButton.Left);
            Pump(() => true);
            Eq(0, e.Document.Objects.Count, "Esc: nothing added");
            Eq("select", e.Tool, "Esc leaves brush mode");
        }
        finally { Close(window, vm); engine.Dispose(); }
    }
}
