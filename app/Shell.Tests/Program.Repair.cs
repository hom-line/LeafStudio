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
using DuplexScanPDF.Shell.UI.Repair;
using DuplexScanPDF.Shell.UI.Workspace;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.2 T27-T31 (S4_2_REPAIR_SPEC 6.2): the ② fill-gaps-and-edit page in the real shell, with simulated
/// mouse input for dragging pages and drawing, moving, resizing and turning objects.
/// Written by Claude before the page; the implementing branch does not change these.</summary>
internal static partial class Program
{
    private static (Window Window, ShellViewModel Vm, ShellView View, RepairPage Page) OpenRepair(EngineHost engine, string shellData)
    {
        var notes = NotesEnv([], out _);
        notes = new NotesEnvironment
        {
            DataDirectory = notes.DataDirectory, Engine = engine, Recordings = notes.Recordings, LegacyRootsFile = null, DefaultRoot = notes.DefaultRoot,
        };
        var (window, vm, view) = Open(Services(notes, shellData));
        vm.Navigate(ShellViewModel.RepairKey);
        Pump(() => true);
        var page = view.CurrentPage as RepairPage ?? throw new InvalidOperationException("repair page not shown: " + view.CurrentPage?.Name);
        return (window, vm, view, page);
    }

    /// <summary>Press at <paramref name="from"/>, move in steps, release at <paramref name="to"/> (points of a control).</summary>
    private static void Drag(Window window, Control control, Point from, Point to, int steps = 8)
    {
        var a = InWindow(control, from, window);
        var b = InWindow(control, to, window);
        window.MouseMove(a, RawInputModifiers.None);
        window.MouseDown(a, MouseButton.Left, RawInputModifiers.None);
        for (int i = 1; i <= steps; i++) window.MouseMove(a + (b - a) * (i / (double)steps), RawInputModifiers.LeftMouseButton);
        window.MouseUp(b, MouseButton.Left, RawInputModifiers.None);
        Pump(() => true);
    }

    private static string Origins(IEnumerable<PageItem> pages) => string.Join(",", pages.Select(p => p.Origin));

    /// <summary>T27: ② is its own page with its controls; a main folder and a supplement folder; supplement pages are
    /// inserted (and leave the supplement list); a page is dragged to another place with the mouse; pages are
    /// duplicated and deleted, but never all of them; undo, redo and reset; the export has the pages in the
    /// document's order and no source changes.</summary>
    private static void T27RepairFlow()
    {
        string dir = NewDir("repair27"), supp = NewDir("repair27-supp"), outDir = NewDir("repair27-out");
        var engine = RealEngine();
        var sources = CollectionSources(dir, engine, pictures: 6, pdf: false);
        sources.AddRange(CollectionSources(supp, engine, pictures: 3, pdf: false));
        var before = sources.ToDictionary(s => s, Sha);
        var (window, vm, _, page) = OpenRepair(engine, NewDir("repair27-shell"));
        try
        {
            var r = page.ViewModel;
            True(ReferenceEquals(r, vm.Repair), "the page shows the shell's view model");
            var names = page.GetVisualDescendants().OfType<Control>().Select(x => x.Name).Where(n => n is not null).ToHashSet();
            foreach (string name in new[]
                     {
                         RepairPage.Names.ChooseFolder, RepairPage.Names.AddFiles, RepairPage.Names.ChooseSupplement, RepairPage.Names.OrderDuplex,
                         RepairPage.Names.OrderDirect, RepairPage.Names.AllowOdd, RepairPage.Names.Undo, RepairPage.Names.Redo, RepairPage.Names.Reset,
                         RepairPage.Names.Pages, RepairPage.Names.Supplement, RepairPage.Names.InsertAfterCurrent, RepairPage.Names.DeletePages,
                         RepairPage.Names.DuplicatePages, RepairPage.Names.Canvas, RepairPage.Names.AddPicture, RepairPage.Names.AddShape,
                         RepairPage.Names.Stroke, RepairPage.Names.Fill, RepairPage.Names.StrokeWidth, RepairPage.Names.StrokeStyle, RepairPage.Names.Opacity,
                         RepairPage.Names.RemoveObject, RepairPage.Names.OutputFolder, RepairPage.Names.OutputName, RepairPage.Names.Export, RepairPage.Names.Status,
                     })
                True(names.Contains(name), "control " + name);
            True(!AllText(page).Contains("這個模式還在搬家", StringComparison.Ordinal), "not the placeholder");

            Wait(r.Shared.SetFolder(dir));
            Wait(r.Shared.SetOrder(CollectionOrder.Direct));
            Eq(6, r.Document.Pages.Count, "six pages");
            Wait(r.SetSupplementFolder(supp));
            Eq(supp, r.SupplementFolder, "supplement folder");
            Eq(3, r.Document.Supplement.Count, "three supplement pages");
            Eq("supplement,supplement,supplement", Origins(r.Document.Supplement), "supplement origin");
            True(!r.CanUndo, "choosing the supplement folder is not an undo step");
            Pump(() => page.Grid.ItemCount == 6 && page.SupplementGrid.ItemCount == 3, 10);
            Eq("6|3", $"{page.Grid.ItemCount}|{page.SupplementGrid.ItemCount}", "grids follow the document");

            // insert two supplement pages at slot 2
            var s = r.Document.Supplement;
            string s0 = s[0].Uid, s2 = s[2].Uid;
            r.SelectSupplement([s0, s2]);
            r.InsertSupplement(2);
            Eq(8, r.Document.Pages.Count, "two pages inserted");
            Eq($"{s0},{s2}", $"{r.Document.Pages[2].Uid},{r.Document.Pages[3].Uid}", "inserted at slot 2 in supplement order");
            Eq("main,main,supplement,supplement,main,main,main,main", Origins(r.Document.Pages), "origins");
            Eq(1, r.Document.Supplement.Count, "inserted pages leave the supplement list");
            Eq(0, r.SelectedSupplement.Count, "supplement selection cleared");
            True(r.CanUndo && !r.CanRedo, "one step to undo");
            r.Undo();
            Eq("6|3", $"{r.Document.Pages.Count}|{r.Document.Supplement.Count}", "undo of the insert");
            r.Redo();
            Eq("8|1", $"{r.Document.Pages.Count}|{r.Document.Supplement.Count}", "redo of the insert");
            Pump(() => page.Grid.ItemCount == 8 && page.SupplementGrid.ItemCount == 1, 10);
            Eq("8|1", $"{page.Grid.ItemCount}|{page.SupplementGrid.ItemCount}", "grids follow undo and redo");

            // the accessible way: after the current page
            r.SelectPages([r.Document.Pages[0].Uid]);
            Eq(1, r.Document.CurrentPage, "selecting a page makes it current");
            r.SelectSupplement([r.Document.Supplement[0].Uid]);
            r.InsertSupplementAfterCurrent();
            Eq("main,supplement,main", Origins(r.Document.Pages.Take(3)), "inserted after the current page");
            r.Undo();

            // drag the first page to slot 3 with the mouse: it ends as the third page
            Pump(() => page.Grid.ItemCount == 8, 10);
            string first = r.Document.Pages[0].Uid, second = r.Document.Pages[1].Uid;
            Drag(window, page.Grid, page.Grid.ItemCentre(0), page.Grid.SlotPoint(3));
            Eq(first, r.Document.Pages[2].Uid, "the dragged page is the third page");
            Eq(second, r.Document.Pages[0].Uid, "the old second page is first");
            True(!page.Grid.IsDragging, "drag ended");
            r.Undo();
            Eq(first, r.Document.Pages[0].Uid, "undo of the drag");
            r.Redo();

            // a click without moving selects and does not move
            int stepsBefore = 0;
            while (r.CanUndo && stepsBefore < 100) { r.Undo(); stepsBefore++; }
            for (int i = 0; i < stepsBefore; i++) r.Redo();
            var centre = InWindow(page.Grid, page.Grid.ItemCentre(1), window);
            window.MouseDown(centre, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(centre, MouseButton.Left, RawInputModifiers.None);
            Pump(() => true);
            Eq(r.Document.Pages[1].Uid, string.Join(",", r.SelectedPages), "a click selects the page");
            int stepsAfter = 0;
            while (r.CanUndo && stepsAfter < 100) { r.Undo(); stepsAfter++; }
            for (int i = 0; i < stepsAfter; i++) r.Redo();
            Eq(stepsBefore, stepsAfter, "a click is not an undo step");

            // duplicate two pages, delete them again; never all pages
            string p1 = r.Document.Pages[1].Uid, p2 = r.Document.Pages[2].Uid;
            r.SelectPages([p1, p2]);
            r.DuplicateSelected();
            Eq(10, r.Document.Pages.Count, "two copies");
            Eq("copy,copy", Origins(r.Document.Pages.Skip(3).Take(2)), "copies right after the last selected page");
            Eq(string.Join(",", r.Document.Pages.Skip(3).Take(2).Select(p => p.Uid)), string.Join(",", r.SelectedPages), "the copies are selected");
            r.DeleteSelected();
            Eq(8, r.Document.Pages.Count, "copies deleted");
            r.SelectPages(r.Document.Pages.Select(p => p.Uid).ToList());
            r.DeleteSelected();
            Eq(8, r.Document.Pages.Count, "deleting every page is refused");
            True(r.Status.Contains(ShellText.Get(vm.Language, "repair.status.keep_one"), StringComparison.Ordinal), "status says one page must stay: " + r.Status);

            // export: the document's pages in its order
            r.Shared.SetOutput(outDir, "repaired");
            var order = r.Document.Pages.Select(p => p.Path).ToList();
            Wait(r.Shared.Export());
            True(r.Shared.LastExport is not null, "exported: " + r.Shared.Status);
            Eq(8, engine.Get()!.Inspect(r.Shared.LastExport!.Path).Pages, "PDF pages");
            Eq(string.Join("|", order), string.Join("|", r.Document.Pages.Select(p => p.Path)), "the document is unchanged by exporting");

            r.Reset();
            Eq("6|3", $"{r.Document.Pages.Count}|{r.Document.Supplement.Count}", "reset: the pages as loaded, every supplement page back");
            True(r.CanUndo, "reset can be undone");
            foreach (var (path, sha) in before) Eq(sha, Sha(path), "source unchanged: " + Path.GetFileName(path));
        }
        finally { Close(window, vm); engine.Dispose(); }
    }

    /// <summary>--repair-shots: screenshots of ② on synthetic pictures (for Claude's review and the acceptance kit).</summary>
    private static void RepairShots(string dir, string? lang)
    {
        if (lang is not null) Environment.SetEnvironmentVariable(ShellText.EnvOverride, lang);
        string src = NewDir("rshots-src"), supp = NewDir("rshots-supp"), outDir = NewDir("rshots-out");
        var engine = RealEngine();
        var sources = CollectionSources(src, engine, pictures: 6, pdf: true);
        var extra = CollectionSources(supp, engine, pictures: 3, pdf: false);
        var (window, vm, _, page) = OpenRepair(engine, NewDir("rshots-shell"));
        try
        {
            var r = page.ViewModel;
            void Shot(string name)
            {
                Pump(() => true);
                var until = Stopwatch.StartNew();
                Pump(() => until.Elapsed.TotalSeconds > 1.5, 5);          // pictures are made in the background
                using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
                frame.Save(Path.Combine(dir, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            Shot("repair-0-empty");
            Wait(r.Shared.SetFolder(src));
            Wait(r.Shared.SetOrder(CollectionOrder.Direct));
            Wait(r.SetSupplementFolder(supp));
            r.SelectPages([r.Document.Pages[1].Uid]);
            Shot("repair-1-loaded");
            r.SetStroke("#e53935");
            r.SetFill("");
            r.AddShape("rect", 0.35, 0.3, 0.4, 0.2);
            r.SelectObject(null);
            r.SetStroke("#1976d2");
            r.AddShape("arrow", 0.5, 0.85, 0.5, 0.08, [new ObjectPoint(0, 0), new ObjectPoint(1, 1)]);
            Wait(r.AddPicture(extra[0]));
            Shot("repair-2-objects");
            r.SelectSupplement([r.Document.Supplement[0].Uid]);
            r.InsertSupplementAfterCurrent();
            r.Shared.SetOutput(outDir, "repaired");
            Wait(r.Shared.Export());
            Shot("repair-3-exported");
            _ = sources;
        }
        finally
        {
            Close(window, vm);
            engine.Dispose();
            Environment.SetEnvironmentVariable(ShellText.EnvOverride, null);
        }
    }

    /// <summary>--repair-perf (S4_2_REPAIR_SPEC 6.3): 200 A4 pictures at 150 dpi and a two-page PDF, five runs in a
    /// fresh shell each (fresh thumbnail cache), medians written to perf.json.</summary>
    private static void RepairPerf(string dir)
    {
        string src = NewDir("perf-src");
        var engine = RealEngine();
        CollectionSources(src, engine, pictures: 200, pdf: true, width: 1240, height: 1754, jpeg: true);
        var runs = new List<Dictionary<string, double>>();
        try
        {
            for (int run = 0; run < 5; run++)
            {
                var (window, vm, _, page) = OpenRepair(engine, NewDir("perf-shell"));
                try
                {
                    var r = page.ViewModel;
                    var m = new Dictionary<string, double>();
                    Wait(r.Shared.SetOrder(CollectionOrder.Direct));
                    var sw = Stopwatch.StartNew();
                    Wait(r.Shared.SetFolder(src));
                    Pump(() => page.Grid.ItemCount == 202, 20);
                    m["grid_200_s"] = sw.Elapsed.TotalSeconds;
                    Pump(() => VisibleThumbnailsFilled(page.Grid), 30);
                    m["visible_thumbnails_s"] = sw.Elapsed.TotalSeconds;

                    var picture = r.Document.Pages.First(p => p.Kind == "image" && p.Uid != r.Document.Pages[0].Uid);
                    sw.Restart();
                    r.SelectPages([picture.Uid]);
                    Pump(() => page.Canvas.PageShown && page.Canvas.Page?.Uid == picture.Uid, 20);
                    m["page_picture_s"] = sw.Elapsed.TotalSeconds;

                    var pdf = r.Document.Pages.First(p => p.Kind == "pdf");
                    sw.Restart();
                    r.SelectPages([pdf.Uid]);
                    Pump(() => page.Canvas.PageShown && page.Canvas.Page?.Uid == pdf.Uid, 20);
                    m["page_pdf_s"] = sw.Elapsed.TotalSeconds;

                    sw.Restart();
                    r.MovePages([r.Document.Pages[0].Uid], r.Document.Pages.Count);
                    Pump(() => true);
                    m["move_s"] = sw.Elapsed.TotalSeconds;
                    runs.Add(m);
                    Console.WriteLine($"run {run + 1}: " + string.Join(", ", m.Select(kv => $"{kv.Key}={kv.Value:0.000}")));
                }
                finally { Close(window, vm); }
            }
        }
        finally { engine.Dispose(); }
        var medians = runs[0].Keys.ToDictionary(k => k, k =>
        {
            var v = runs.Select(x => x[k]).OrderBy(x => x).ToList();
            return Math.Round(v[v.Count / 2], 3);
        });
        Console.WriteLine("medians: " + string.Join(", ", medians.Select(kv => $"{kv.Key}={kv.Value:0.000}")));
        File.WriteAllText(Path.Combine(dir, "perf.json"), System.Text.Json.JsonSerializer.Serialize(new { runs, medians },
            new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>Every item of the grid that is on screen shows its thumbnail (and at least one is on screen).</summary>
    private static bool VisibleThumbnailsFilled(PageGrid grid)
    {
        int seen = 0;
        var view = new Rect(grid.Bounds.Size);
        foreach (var item in grid.GetVisualDescendants().OfType<ListBoxItem>())
        {
            if (item.TranslatePoint(default, grid) is not { } at || item.Bounds.Width <= 0) continue;
            if (!new Rect(at, item.Bounds.Size).Intersects(view)) continue;
            if (item.GetVisualDescendants().OfType<Avalonia.Controls.Image>().FirstOrDefault()?.Source is null) return false;
            seen++;
        }
        return seen > 0;
    }

    private static PageObject Only(RepairViewModel r) => r.Document.Objects.Single();

    private static void NearValue(double want, double got, double tolerance, string what) =>
        True(Math.Abs(want - got) <= tolerance, $"{what}: expected about {want:0.###}, got {got:0.###}");

    /// <summary>Centre of the reddish pixels of a BGRA / RGBA picture inside a rectangle, or null.</summary>
    private static (double X, double Y)? RedCentre(byte[] pixels, int stride, bool bgra, int x0, int y0, int x1, int y1)
    {
        double sx = 0, sy = 0;
        long n = 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int i = y * stride + x * 4;
                int r = bgra ? pixels[i + 2] : pixels[i], g = pixels[i + 1], b = bgra ? pixels[i] : pixels[i + 2];
                if (r - Math.Max(g, b) > 80) { sx += x; sy += y; n++; }
            }
        return n < 30 ? null : (sx / n, sy / n);
    }

    /// <summary>T28: a shape is drawn by dragging on the page, then moved, resized by a corner handle and turned by
    /// the turn handle, each gesture one undo step; colours apply to the selected object; a picture is added; a file
    /// that is not a picture is refused. T29 (same test): the red shape is where the object says, both on screen
    /// and in the exported PDF (within 1% of the page width).</summary>
    private static void T28RepairObjects()
    {
        string dir = NewDir("repair28"), outDir = NewDir("repair28-out");
        var engine = RealEngine();
        CollectionSources(dir, engine, pictures: 2, pdf: false, width: 600, height: 800);
        var (window, vm, _, page) = OpenRepair(engine, NewDir("repair28-shell"));
        try
        {
            var r = page.ViewModel;
            var canvas = page.Canvas;
            Wait(r.Shared.SetFolder(dir));
            Wait(r.Shared.SetOrder(CollectionOrder.Direct));
            r.SelectPages([r.Document.Pages[0].Uid]);
            Pump(() => canvas.PageShown, 20);
            True(canvas.PageShown && canvas.PageRect.Width > 100, "page shown on the canvas");

            // draw a rectangle from (0.2, 0.2) to (0.6, 0.5)
            r.SetStroke("#e53935");
            r.SetFill("#e53935");
            canvas.BeginShape("rect");
            Eq("rect", canvas.PendingShape, "ready to draw");
            Drag(window, canvas, canvas.ToView(0.2, 0.2), canvas.ToView(0.6, 0.5));
            Eq(1, r.Document.Objects.Count, "one object drawn");
            var o = Only(r);
            Eq("shape|rect|#e53935|#e53935", $"{o.Kind}|{o.Shape}|{o.Stroke}|{o.Fill}", "shape with the current style");
            NearValue(0.4, o.X, 0.02, "centre x"); NearValue(0.35, o.Y, 0.02, "centre y");
            NearValue(0.4, o.W, 0.02, "width"); NearValue(0.3, o.H, 0.02, "height");
            Eq(o.Id, r.SelectedObject, "the new shape is selected");
            Eq(o.Id, canvas.SelectedObjectId, "selected on the canvas too");
            True(canvas.PendingShape is null, "one shape per BeginShape");
            True(r.CanUndo, "drawing is an undo step");

            // move it by (0.1, 0.1)
            Drag(window, canvas, canvas.ToView(o.X, o.Y), canvas.ToView(o.X + 0.1, o.Y + 0.1));
            var moved = Only(r);
            NearValue(o.X + 0.1, moved.X, 0.02, "moved x"); NearValue(o.Y + 0.1, moved.Y, 0.02, "moved y");
            NearValue(o.W, moved.W, 0.005, "width kept"); NearValue(o.H, moved.H, 0.005, "height kept");
            r.Undo();
            NearValue(o.X, Only(r).X, 0.001, "one undo step takes the move back");
            r.Redo();
            moved = Only(r);

            // resize: drag the bottom-right handle 0.1 further right and down; the top-left corner stays
            Pump(() => true);
            Drag(window, canvas, canvas.HandlePoint(4), canvas.ToView(moved.X + moved.W / 2 + 0.1, moved.Y + moved.H / 2 + 0.1));
            var sized = Only(r);
            NearValue(moved.W + 0.1, sized.W, 0.02, "wider"); NearValue(moved.H + 0.1, sized.H, 0.02, "taller");
            NearValue(moved.X - moved.W / 2, sized.X - sized.W / 2, 0.02, "left edge stays");
            NearValue(moved.Y - moved.H / 2, sized.Y - sized.H / 2, 0.02, "top edge stays");

            // turn: drag the turn handle to the right of the centre, level with it: a quarter turn clockwise
            Pump(() => true);
            var c = canvas.ToView(sized.X, sized.Y);
            Drag(window, canvas, canvas.HandlePoint(8), c + new Point(120, 0), steps: 16);
            var turned = Only(r);
            True(Math.Abs(((turned.Angle % 360) + 360) % 360 - 90) <= 4, "turned a quarter clockwise: " + turned.Angle);
            NearValue(sized.X, turned.X, 0.01, "turning keeps the centre");
            r.Undo();
            Eq(0, Only(r).Angle, "undo of the turn");

            // T29: on screen and in the PDF, the red rectangle is where the object says
            var shown = Only(r);
            canvas.SelectObject(null);
            Pump(() => true);
            using (var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame"))
            {
                var size = frame.PixelSize;
                byte[] buffer = new byte[size.Width * size.Height * 4];
                using (var locked = frame.Lock())
                {
                    for (int y = 0; y < size.Height; y++)
                        System.Runtime.InteropServices.Marshal.Copy(locked.Address + y * locked.RowBytes, buffer, y * size.Width * 4, size.Width * 4);
                    bool bgra = locked.Format == Avalonia.Platform.PixelFormat.Bgra8888;
                    var topLeft = InWindow(canvas, canvas.PageRect.TopLeft, window);
                    var bottomRight = InWindow(canvas, canvas.PageRect.BottomRight, window);
                    double scale = size.Width / window.ClientSize.Width;
                    var red = RedCentre(buffer, size.Width * 4, bgra, (int)(topLeft.X * scale), (int)(topLeft.Y * scale), (int)(bottomRight.X * scale), (int)(bottomRight.Y * scale))
                        ?? throw new InvalidOperationException("the red shape is not on screen");
                    var want = InWindow(canvas, canvas.ToView(shown.X, shown.Y), window);
                    double off = Math.Max(Math.Abs(red.X / scale - want.X), Math.Abs(red.Y / scale - want.Y)) / canvas.PageRect.Width;
                    Measurements["t29_screen_centre_share"] = Math.Round(off, 5);
                    True(off <= 0.01, $"on screen the shape is {off:P2} of the page width from its place");
                }
            }
            r.Shared.SetOutput(outDir, "objects");
            Wait(r.Shared.Export());
            True(r.Shared.LastExport is not null, "exported: " + r.Shared.Status);
            var pdfPage = engine.Get()!.Inspect(r.Shared.LastExport!.Path).PageSizes[0];
            int w = (int)Math.Ceiling(pdfPage.Width), h = (int)Math.Ceiling(pdfPage.Height);
            var rendered = engine.Get()!.Render(r.Shared.LastExport.Path, 0, w, h);
            var inPdf = RedCentre(rendered.Bgra, rendered.Stride, true, 0, 0, w, h) ?? throw new InvalidOperationException("the red shape is not in the PDF");
            double pdfOff = Math.Max(Math.Abs(inPdf.X / w - shown.X), Math.Abs(inPdf.Y / h - shown.Y) * h / w);
            Measurements["t29_pdf_centre_share"] = Math.Round(pdfOff, 5);
            True(pdfOff <= 0.01, $"in the PDF the shape is {pdfOff:P2} of the page width from its place");

            // style changes apply to the selected object; remove; undo brings it back
            r.SelectObject(shown.Id);
            r.SetStrokeWidth(6);
            r.SetStrokeStyle("dash");
            r.SetOpacity(50);
            r.SetFill("");
            var styled = Only(r);
            Eq("6|dash|50|", $"{styled.StrokeWidth}|{styled.StrokeStyle}|{styled.Opacity}|{styled.Fill}", "style applied to the selected object");
            Eq("6|dash|50|", $"{r.Style.StrokeWidth}|{r.Style.StrokeStyle}|{r.Style.Opacity}|{r.Style.Fill}", "and kept for the next shape");
            r.RemoveSelectedObject();
            Eq(0, r.Document.Objects.Count, "object removed");
            True(r.SelectedObject is null, "nothing selected after removing");
            r.Undo();
            Eq(1, r.Document.Objects.Count, "undo brings it back");

            // a line: the drag's ends are its ends
            canvas.BeginShape("line");
            Drag(window, canvas, canvas.ToView(0.1, 0.9), canvas.ToView(0.5, 0.7));
            var line = r.Document.Objects.Last();
            Eq("line", line.Shape, "a line was drawn");
            True(line.Points is { Count: 2 }, "a line has its two ends");

            // a picture: in the middle, proportions kept, at most 40% of the page
            string picture = Path.Combine(dir, "scan_2.png");
            var adding = r.AddPicture(picture);
            Wait(adding);
            True(adding.Result is not null, "picture added: " + r.Status);
            var pic = r.Document.Objects.Single(x => x.Id == adding.Result);
            Eq("image", pic.Kind, "picture object");
            NearValue(0.5, pic.X, 0.001, "picture centre x"); NearValue(0.5, pic.Y, 0.001, "picture centre y");
            True(pic.W <= 0.4001 && pic.H <= 0.4001 && (Math.Abs(pic.W - 0.4) < 0.001 || Math.Abs(pic.H - 0.4) < 0.001), $"picture box {pic.W:0.###} x {pic.H:0.###}");
            string junk = Path.Combine(dir, "junk.png");
            File.WriteAllText(junk, "not a picture");
            int count = r.Document.Objects.Count;
            var refused = r.AddPicture(junk);
            Wait(refused);
            True(refused.Result is null && r.Status.Length > 0 && r.Document.Objects.Count == count, "a file that is not a picture is refused: " + r.Status);

            // Delete key on the canvas removes the selected object
            r.SelectObject(pic.Id);
            canvas.Focus();
            window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
            Pump(() => true);
            True(r.Document.Objects.All(x => x.Id != pic.Id), "Delete removes the selected object");
        }
        finally { Close(window, vm); engine.Dispose(); }
    }

    /// <summary>T30: 200 pages: thumbnails come in the background without holding the UI thread for 0.5 s; only
    /// the rows near the screen are made; moving a page updates the grid at once.</summary>
    private static void T30RepairResponsive()
    {
        string dir = NewDir("repair30");
        var engine = RealEngine();
        CollectionSources(dir, engine, pictures: 200, pdf: false, width: 300, height: 420, jpeg: true);
        var (window, vm, _, page) = OpenRepair(engine, NewDir("repair30-shell"));
        try
        {
            var r = page.ViewModel;
            double old = _maxUiSlice;
            _maxUiSlice = 0;
            var sw = Stopwatch.StartNew();
            Wait(r.Shared.SetFolder(dir));
            Wait(r.Shared.SetOrder(CollectionOrder.Direct));
            Pump(() => page.Grid.ItemCount == 200, 20);
            double listed = sw.Elapsed.TotalSeconds;
            Eq(200, page.Grid.ItemCount, "200 pages in the grid");
            sw.Restart();
            Pump(() => page.Grid.ThumbnailsShown >= 6, 20);
            double firstThumbs = sw.Elapsed.TotalSeconds;
            True(page.Grid.ThumbnailsShown >= 6, "thumbnails appear: " + page.Grid.ThumbnailsShown);
            var settle = Stopwatch.StartNew();
            Pump(() => settle.Elapsed.TotalSeconds > 2.0, 5);
            True(vm.Thumbnails.Count < 200, "only the pages near the screen get a thumbnail: " + vm.Thumbnails.Count);

            sw.Restart();
            r.MovePages([r.Document.Pages[0].Uid], 200);
            Pump(() => true);
            double move = sw.Elapsed.TotalSeconds;
            Eq(200, page.Grid.ItemCount, "still 200 after the move");
            double slice = _maxUiSlice;
            _maxUiSlice = Math.Max(old, slice);
            Measurements["t30_list_200_s"] = Math.Round(listed, 3);
            Measurements["t30_first_thumbnails_s"] = Math.Round(firstThumbs, 3);
            Measurements["t30_move_s"] = Math.Round(move, 3);
            Measurements["t30_max_ui_slice_s"] = Math.Round(slice, 3);
            True(slice < 0.5, $"longest UI slice {slice:0.000}s (< 0.5 s)");
            True(firstThumbs <= 3.0, $"first thumbnails after {firstThumbs:0.00}s (<= 3 s)");
            True(move <= 0.2, $"moving a page took {move:0.000}s (<= 0.2 s)");
        }
        finally { Close(window, vm); engine.Dispose(); }
    }

    /// <summary>T31 (D72): ① and ② work on the same document: pages loaded in ① are there in ②, a change in ② shows in
    /// ①, ① lists the pages in the same thumbnail grid, and ① exports the objects drawn in ②.</summary>
    private static void T31SharedDocument()
    {
        string dir = NewDir("shared31"), outDir = NewDir("shared31-out");
        var engine = RealEngine();
        CollectionSources(dir, engine, pictures: 4, pdf: false);
        var notes = NotesEnv([], out _);
        notes = new NotesEnvironment
        {
            DataDirectory = notes.DataDirectory, Engine = engine, Recordings = notes.Recordings, LegacyRootsFile = null, DefaultRoot = notes.DefaultRoot,
        };
        var (window, vm, view) = Open(Services(notes, NewDir("shared31-shell")));
        try
        {
            vm.Navigate(ShellViewModel.CollectionKey);
            Pump(() => true);
            var collection = ((CollectionPage)view.CurrentPage!).ViewModel;
            Wait(collection.SetFolder(dir));
            Wait(collection.SetOrder(CollectionOrder.Direct));
            True(view.CurrentPage!.GetVisualDescendants().OfType<PageGrid>().Any(g => g.Name == CollectionPage.Names.Pages), "① lists its pages in the thumbnail grid");

            vm.Navigate(ShellViewModel.RepairKey);
            Pump(() => true);
            var repairPage = (RepairPage)view.CurrentPage!;
            var r = repairPage.ViewModel;
            True(ReferenceEquals(r.Shared, collection) && ReferenceEquals(r.Document, collection.Document), "one document for both modes");
            Eq(4, r.Document.Pages.Count, "the pages loaded in ① are in ②");
            Pump(() => repairPage.Grid.ItemCount == 4, 10);
            Eq(4, repairPage.Grid.ItemCount, "② shows them");

            string first = r.Document.Pages[0].Uid;
            r.MovePages([first], 4);
            string id = r.AddShape("rect", 0.5, 0.5, 0.3, 0.2) ?? throw new InvalidOperationException("no shape added: " + r.Status);
            True(collection.ManualOrder, "① knows the document was edited by hand");
            Eq(first, collection.Pages[3].Uid, "① sees the order changed in ②");

            vm.Navigate(ShellViewModel.CollectionKey);
            Pump(() => true);
            var grid = view.CurrentPage!.GetVisualDescendants().OfType<PageGrid>().Single(g => g.Name == CollectionPage.Names.Pages);
            Eq(first, grid.Pages[3].Uid, "①'s grid shows the new order");
            collection.SetOutput(outDir, "shared");
            Wait(collection.Export());
            True(collection.LastExport is not null, "exported from ①: " + collection.Status);
            Eq(4, engine.Get()!.Inspect(collection.LastExport!.Path).Pages, "four pages");
            True(collection.Document.Objects.Any(o => o.Id == id), "the object drawn in ② is still in the document");
            long plain = new FileInfo(collection.LastExport.Path).Length;
            r.Undo();                                     // the shape
            Wait(collection.Export());
            True(new FileInfo(collection.LastExport!.Path).Length != plain, "the first export carried the shape (the file differs without it)");
        }
        finally { Close(window, vm); engine.Dispose(); }
    }
}
