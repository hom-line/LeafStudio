extern alias leafcore;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using DuplexScanPDF.Notes.Canvas;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Explorer;
using DuplexScanPDF.Shell.UI.Projects;
using DuplexScanPDF.Shell.UI.Search;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>VW2a (spec _handoff/VW2_CANVAS_CARDS_SPEC_zh_TW.md, D1-D8 A): the 專案畫布's pictures and big cards, 縮略圖, the search,
/// 在畫布中顯示 from 搜尋全部, the filter, the small map, choosing more than one card, 聚焦此資料夾, 5,000 cards and the format.</summary>
internal static partial class Program
{
    private static string VW2Key(ProjectsViewModel pvm, string name) => VW1Card(pvm, name).Key;
    private static int VW2Index(ProjectsViewModel pvm, string name) => pvm.Canvas!.Cards.ToList().FindIndex(c => c.Name == name);

    /// <summary>A real picture file (a 32×24 PNG drawn here).</summary>
    private static void VW2Png(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var bmp = new RenderTargetBitmap(new PixelSize(32, 24));
        using (var dc = bmp.CreateDrawingContext())
            dc.FillRectangle(Avalonia.Media.Brushes.SteelBlue, new Rect(0, 0, 32, 24));
        using var fs = File.Create(path);
        bmp.Save(fs, PngBitmapEncoderOptions.Default);
    }

    private static void VW2Press(ProjectCanvasSurface surface, Avalonia.Input.Key key, KeyModifiers mods = KeyModifiers.None)
    {
        surface.Focus();
        surface.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = mods });
        Pump(() => true);
    }

    /// <summary>Whether the canvas file says so yet: while the program is still saving it, it is busy, which counts as not yet.</summary>
    private static bool VW2Saved(Func<bool> check)
    {
        try { return check(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
    }

    private static string VW2Json(string canvasFile)
    {
        using var zip = System.IO.Compression.ZipFile.OpenRead(canvasFile);
        using var r = new StreamReader(zip.GetEntry("canvas.json")!.Open());
        return r.ReadToEnd();
    }

    /// <summary>T1210 (D2, D3 A): close enough (a card ≥ 60 px tall) a file shows a small picture, or the first lines of a text
    /// file from its first 4 KB, drawn as an icon until it is ready; 顯示成卡片 (tree view only) makes the chosen cards 200×150 with
    /// the cards below making room, is saved, and is one step of 復原; 改回小卡片 undoes it.</summary>
    private static void T1210CanvasPictures()
    {
        var (window, vm, page, pvm, seed) = VW1Open("vw2-pictures", @"sub\", @"a.txt", @"z.txt");
        try
        {
            string folder = VW1Folder(pvm);
            VW2Png(Path.Combine(folder, "pic.png"));
            File.WriteAllText(Path.Combine(folder, "a.txt"), string.Join("\n", Enumerable.Range(1, 10).Select(i => "第 " + i + " 行")));
            File.WriteAllBytes(Path.Combine(folder, "bin.dat"), [1, 0, 2, 0, 3]);
            int built = pvm.CanvasBuilt;
            S69Click(page, ProjectCanvasView.Names.Refresh);
            Pump(() => pvm.CanvasBuilt > built && pvm.Canvas!.Cards.Any(c => c.Name == "pic.png") && !pvm.CanvasBuilding, 30);
            var surface = page.CanvasView.Surface;

            Eq("第 1 行\n第 2 行\n第 3 行\n第 4 行\n第 5 行\n第 6 行", ProjectsViewModel.FirstLinesOf(Path.Combine(folder, "a.txt")), "the first 6 lines");
            Eq(null, ProjectsViewModel.FirstLinesOf(Path.Combine(folder, "bin.dat")), "not text: none");

            surface.FitAll();
            True(!surface.ShowsPictures, "far out: no pictures");
            int pic = VW2Index(pvm, "pic.png");
            surface.SetCamera(1.6, pvm.Canvas!.X[pic] + 100, pvm.Canvas.Y[pic]);
            True(surface.ShowsPictures, "close (card ≥ 60 px): pictures");
            using (window.CaptureRenderedFrame()) { }
            Pump(() => pvm.CanvasPicture(VW1Card(pvm, "pic.png")) is not null && pvm.CanvasFirstLines(VW1Card(pvm, "a.txt")) is not null, 20);
            True(pvm.CanvasPicture(VW1Card(pvm, "pic.png")) is not null, "the picture was made");
            Eq("第 1 行\n第 2 行\n第 3 行\n第 4 行\n第 5 行\n第 6 行", pvm.CanvasFirstLines(VW1Card(pvm, "a.txt")), "a text file's lines");
            Pump(() =>
            {
                using (window.CaptureRenderedFrame()) { }
                return surface.LastDrawnPictures > 0;
            }, 10);
            True(surface.LastDrawnPictures > 0, "drawn: " + surface.LastDrawnPictures);
            True(pvm.CanvasPicturesAsked is >= 2 and <= ProjectsViewModel.CanvasMaxAsking, "asked about, a few at a time: " + pvm.CanvasPicturesAsked);

            // 顯示成卡片
            int a = VW2Index(pvm, "a.txt");
            double ha = pvm.Canvas.HeightOf(a), zy = VW1At(pvm, "z.txt").Y;
            var menu = page.CanvasView.MenuFor(a);
            True(menu.Items.OfType<MenuItem>().Any(m => m.Name == ProjectCanvasView.Names.MenuItem("card")), "the menu has 顯示成卡片");
            surface.Select(a);
            menu.Items.OfType<MenuItem>().Single(m => m.Name == ProjectCanvasView.Names.MenuItem("card")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            CpReady(pvm);
            a = VW2Index(pvm, "a.txt");
            Eq((ProjectCanvas.CardH, ProjectCanvas.BigH), (ha, pvm.Canvas!.HeightOf(a)), "200×150");
            True(pvm.CanvasIsCard(VW2Key(pvm, "a.txt")), "kept");
            True(VW1At(pvm, "z.txt").Y > zy, "the cards below made room");
            Pump(() => VW2Saved(() => File.Exists(pvm.CanvasFile!) && VW2Json(pvm.CanvasFile!).Contains("\"card\":true", StringComparison.OrdinalIgnoreCase)), 10);
            True(VW2Json(pvm.CanvasFile!).Contains("\"card\":true", StringComparison.OrdinalIgnoreCase), "saved");
            CpWait(pvm.UndoCanvas());
            CpReady(pvm);
            Eq(ProjectCanvas.CardH, pvm.Canvas!.HeightOf(VW2Index(pvm, "a.txt")), "復原: small again");
            CpWait(pvm.UndoCanvas(redo: true));
            CpReady(pvm);
            a = VW2Index(pvm, "a.txt");
            True(page.CanvasView.MenuFor(a).Items.OfType<MenuItem>().Any(m => m.Name == ProjectCanvasView.Names.MenuItem("uncard")), "then 改回小卡片");
            pvm.SetCanvasCard([VW2Key(pvm, "a.txt")], false);
            CpReady(pvm);
            Eq(ProjectCanvas.CardH, pvm.Canvas!.HeightOf(VW2Index(pvm, "a.txt")), "改回小卡片");
            pvm.SetCanvasGrid(true);
            CpReady(pvm);
            False(page.CanvasView.MenuFor(VW2Index(pvm, "a.txt")).Items.OfType<MenuItem>().Any(m => m.Name == ProjectCanvasView.Names.MenuItem("card")),
                "縮略圖: every file is a card already (no 顯示成卡片)");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T1211 (D4 A): 縮略圖: an area for each folder, its files as cards in rows, no lines; sorted by name, date or kind;
    /// moving there does not move the 導圖's cards and each keeps its own; both and the order are saved.</summary>
    private static void T1211CanvasGrid()
    {
        var (window, vm, page, pvm, seed) = VW1Open("vw2-grid", @"sub\", @"sub\c.pdf", @"sub\a.txt", @"sub\b.png", @"x.txt");
        try
        {
            string folder = VW1Folder(pvm);
            var now = DateTime.Now;
            File.SetLastWriteTime(Path.Combine(folder, "sub", "a.txt"), now.AddHours(-3));
            File.SetLastWriteTime(Path.Combine(folder, "sub", "b.png"), now.AddHours(-1));
            File.SetLastWriteTime(Path.Combine(folder, "sub", "c.pdf"), now.AddHours(-2));
            int built = pvm.CanvasBuilt;
            S69Click(page, ProjectCanvasView.Names.Refresh);
            Pump(() => pvm.CanvasBuilt > built && !pvm.CanvasBuilding, 30);
            var tree = (Sub: VW1At(pvm, "sub"), A: VW1At(pvm, "a.txt"));

            page.CanvasView.GridButton.IsChecked = true;          // the button of 縮略圖
            CpReady(pvm);
            Pump(() => pvm.Canvas!.Grid, 10);
            var l = pvm.Canvas!;
            True(l.Grid && l.Edges.Length == 0, "縮略圖: no lines");
            True(page.CanvasView.SortBox.IsVisible, "the order is shown");
            Eq(ProjectCanvas.BigH, l.HeightOf(VW2Index(pvm, "a.txt")), "files are cards");
            var sub = VW1At(pvm, "sub");
            string Row() => string.Join(",", new[] { "a.txt", "b.png", "c.pdf" }.OrderBy(n => VW1At(pvm, n).X).Select(n => n));
            Eq("a.txt,b.png,c.pdf", Row(), "by name, in a row");
            True(new[] { "a.txt", "b.png", "c.pdf" }.All(n => VW1At(pvm, n).Y > sub.Y && VW1At(pvm, n).Y == VW1At(pvm, "a.txt").Y), "under their folder");
            True(VW1At(pvm, "x.txt").Y < sub.Y, "the project folder's own files in its own area, above");
            pvm.SetCanvasSort("date");
            CpReady(pvm);
            Eq("b.png,c.pdf,a.txt", Row(), "by date, newest first");
            pvm.SetCanvasSort("kind");
            CpReady(pvm);
            Eq("c.pdf,b.png,a.txt", Row(), "by kind (.pdf .png .txt)");
            pvm.SetCanvasColumns(2);
            CpReady(pvm);
            Eq(ProjectCanvas.MinColumns, pvm.CanvasColumns, "at least 4 columns");
            Eq("c.pdf,b.png,a.txt", Row(), "3 files: still one row");
            Eq((ProjectCanvas.MinColumns, ProjectCanvas.MaxColumns, 6), (ProjectCanvas.ColumnsFor(100), ProjectCanvas.ColumnsFor(1e5),
                ProjectCanvas.ColumnsFor(2 * ProjectCanvas.GridIndent + 6 * (ProjectCanvas.CardW + ProjectCanvas.GridGap))), "columns from the width: 4 to 12");
            pvm.SetCanvasColumns(6);
            CpReady(pvm);

            var g0 = VW1At(pvm, "sub");
            var a0 = VW1At(pvm, "a.txt");
            pvm.MoveCanvas([VW2Key(pvm, "sub")], 40, 30);
            Eq((g0.X + 40, g0.Y + 30, a0.X + 40, a0.Y + 30), (VW1At(pvm, "sub").X, VW1At(pvm, "sub").Y, VW1At(pvm, "a.txt").X, VW1At(pvm, "a.txt").Y),
                "an area moves with its files");
            page.CanvasView.TreeButton.IsChecked = true;          // and of 導圖
            CpReady(pvm);
            Pump(() => !pvm.Canvas!.Grid, 10);
            Eq(tree, (VW1At(pvm, "sub"), VW1At(pvm, "a.txt")), "the 導圖 is where it was");
            False(page.CanvasView.SortBox.IsVisible, "no order in the 導圖");
            pvm.SetCanvasGrid(true);
            CpReady(pvm);
            Eq((g0.X + 40, g0.Y + 30), VW1At(pvm, "sub"), "縮略圖 kept its own");
            Pump(() => VW2Saved(() => File.Exists(pvm.CanvasFile!) && CanvasArchive.Load(pvm.CanvasFile!).Document.View?.Mode == "grid"), 10);
            var doc = CanvasArchive.Load(pvm.CanvasFile!).Document;
            Eq(("grid", "kind"), (doc.View!.Mode, doc.View.Sort), "saved: the view and the order");
            var o = doc.Overrides!.Single(x => x.Key == VW2Key(pvm, "sub"));
            Eq((40.0, 30.0, (double?)null), (o.Gx ?? 0, o.Gy ?? 0, o.Dx), "only 縮略圖's own position changed");
            CpWait(pvm.UndoCanvas());
            CpReady(pvm);
            Eq(g0, VW1At(pvm, "sub"), "復原");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T1212 (D5 A): Ctrl+F looks for names, in folded folders too and in the notes; the count; Enter goes to the next
    /// and opens the folders on the way (one step of 復原), Shift+Enter the one before; what was found is ringed and the rest
    /// fades; Esc closes it. Nothing found says so.</summary>
    private static void T1212CanvasFind()
    {
        var (window, vm, page, pvm, seed) = VW1Open("vw2-find", @"deep\", @"deep\inner\", @"deep\inner\目標一.txt", @"目標二.txt", @"other.txt");
        try
        {
            var view = page.CanvasView;
            var surface = view.Surface;
            CpWait(pvm.FoldCanvas(VW2Key(pvm, "deep"), false));
            CpReady(pvm);
            False(pvm.Canvas!.Cards.Any(c => c.Name == "目標一.txt"), "folded: not on the canvas");

            VW2Press(surface, Avalonia.Input.Key.F, KeyModifiers.Control);
            Pump(() => pvm.CanvasFindOpen && view.FindPanel.IsVisible);
            True(view.FindPanel.IsVisible, "Ctrl+F opens the search");
            view.FindBox.Text = "目標";
            Pump(() => pvm.CanvasQuery == "目標" && !pvm.CanvasFinding && pvm.CanvasHits.Count > 0, 10);
            Eq(2, pvm.CanvasHits.Count, "found in a folded folder too");
            True(view.FindCount.Text?.Contains('2') == true, "the count: " + view.FindCount.Text);
            True(pvm.CanvasFaded() is { } faded && faded[VW2Index(pvm, "other.txt")] && !faded[VW2Index(pvm, "目標二.txt")], "the rest fades");

            view.FindBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
            CpReady(pvm);
            Pump(() => pvm.Canvas!.Cards.Any(c => c.Name == "目標一.txt") || surface.Selected >= 0 && pvm.Canvas.Cards[surface.Selected].Name.StartsWith("目標"), 20);
            string first = pvm.CanvasHits[pvm.CanvasHitAt].Name;
            Pump(() => surface.Selected >= 0 && pvm.Canvas!.Cards[surface.Selected].Name == first, 20);
            Eq(first, pvm.Canvas!.Cards[surface.Selected].Name, "Enter: the first, ringed");
            view.FindBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
            CpReady(pvm);
            Pump(() => surface.Selected >= 0 && pvm.Canvas!.Cards[surface.Selected].Name != first, 20);
            string second = pvm.Canvas!.Cards[surface.Selected].Name;
            True(second != first && second.StartsWith("目標", StringComparison.Ordinal), "Enter: the next");
            True(!VW1Card(pvm, "deep").Folded && pvm.Canvas.Cards.Any(c => c.Name == "目標一.txt"), "the folders on the way were opened");
            view.FindBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter, KeyModifiers = KeyModifiers.Shift });
            CpReady(pvm);
            Pump(() => surface.Selected >= 0 && pvm.Canvas!.Cards[surface.Selected].Name == first, 20);
            Eq(first, pvm.Canvas!.Cards[surface.Selected].Name, "Shift+Enter: back");

            view.FindBox.Text = "沒有這個";
            Pump(() => pvm.CanvasQuery == "沒有這個" && !pvm.CanvasFinding, 10);
            Eq(0, pvm.CanvasHits.Count, "nothing");
            Eq(vm.T("projects.canvas.find.none"), view.FindCount.Text, "it says so");
            Eq(null, pvm.CanvasFaded(), "nothing fades");

            view.FindBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Escape });
            Pump(() => !pvm.CanvasFindOpen);
            True(!pvm.CanvasFindOpen && !view.FindPanel.IsVisible && pvm.CanvasHits.Count == 0, "Esc closes it");

            var hits = ProjectsViewModel.Look("目標", [VW1Folder(pvm)], [(Guid.NewGuid(), "會議目標")]);
            Eq(3, hits.Count, "the notes are looked at too");
            True(hits.Any(h => h.Note is not null && h.Name == "會議目標"), "a note");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T1213 (D5 A): 搜尋全部's Ctrl+Enter, 在畫布中顯示, for a file of a project: the project, its 畫布 tab and the card ringed,
    /// the folders on the way opened. Not a project's file, or 實驗功能 off: nothing (the search stays open).</summary>
    private static void T1213SearchInCanvas()
    {
        var (window, vm, page, pvm, seed) = VW1Open("vw2-search", @"sub\", @"sub\找我.txt", @"b.txt");
        try
        {
            string path = Path.Combine(VW1Folder(pvm), "sub", "找我.txt");
            CpWait(pvm.FoldCanvas(VW2Key(pvm, "sub"), false));
            CpReady(pvm);
            pvm.SetTab(0);
            Pump(() => pvm.Tab == 0);
            var search = vm.Search;
            True(search.InCanvas is not null, "offered");
            True(search.InCanvas!(new FoundItem(FoundKind.File, "找我.txt", "sub", Path: path)), "a project's file: taken");
            CpReady(pvm);
            Pump(() => pvm.Tab == ProjectsViewModel.CanvasTab && page.CanvasView.Surface.Selected >= 0
                       && pvm.Canvas!.Cards[page.CanvasView.Surface.Selected].Name == "找我.txt", 20);
            Eq(ProjectsViewModel.CanvasTab, pvm.Tab, "the 畫布 tab");
            Eq("找我.txt", pvm.Canvas!.Cards[page.CanvasView.Surface.Selected].Name, "the card, ringed");
            False(VW1Card(pvm, "sub").Folded, "its folder opened");

            string elsewhere = Path.Combine(NewDir("vw2-search-other"), "x.txt");
            File.WriteAllText(elsewhere, "x");
            False(search.InCanvas(new FoundItem(FoundKind.File, "x.txt", "", Path: elsewhere)), "not a project's file: not taken");
            False(search.InCanvas(new FoundItem(FoundKind.Command, "x", "", Command: "x")), "a command: not taken");
            vm.Prefs.CanvasPreview = false;
            False(search.InCanvas(new FoundItem(FoundKind.File, "找我.txt", "sub", Path: path)), "實驗功能 off: not taken");
            vm.Prefs.CanvasPreview = true;

            search.Open();
            search.ChooseSelectedInCanvas();
            True(search.IsOpen, "nothing chosen: the search stays open");
            search.Close();
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T1214 (D6, D7, D8 A, spec 3): the type filter fades the other files (folders always show) and is not saved; the
    /// small map hides when everything is on screen, shows the view, moves it on a click, and can be turned off (saved); Ctrl+click,
    /// Shift+drag and Ctrl+A choose more than one card, dragging moves them all (one step of 復原), Esc lets go; 聚焦此資料夾 shows
    /// only that folder and Esc goes back.</summary>
    private static void T1214CanvasFilterMapChoose()
    {
        var files = new List<string> { @"docs\", @"docs\a.pdf", @"docs\b.txt", @"pics\", @"pics\c.png", @"pics\d.png", @"e.txt" };
        var (window, vm, page, pvm, seed) = VW1Open("vw2-filter", files.ToArray());
        try
        {
            var view = page.CanvasView;
            var surface = view.Surface;

            // the filter
            var menu = view.FilterMenu();
            True(menu.Items.OfType<MenuItem>().Any(m => m.Name == ProjectCanvasView.Names.FilterItem(ExplorerFilter.Pdf)), "the filter lists the kinds");
            pvm.SetCanvasFilter([ExplorerFilter.Pdf]);
            Pump(() => true);
            var faded = pvm.CanvasFaded()!;
            True(!faded[VW2Index(pvm, "a.pdf")] && faded[VW2Index(pvm, "b.txt")] && faded[VW2Index(pvm, "c.png")], "only PDFs: the rest fade");
            True(!faded[VW2Index(pvm, "docs")] && !faded[VW2Index(pvm, "pics")], "folders always show");
            surface.FitAll();
            using (window.CaptureRenderedFrame()) { }
            True(surface.LastDrawnFaded >= 4, "drawn faded: " + surface.LastDrawnFaded);
            True(view.StatusLine.Text?.Contains("PDF", StringComparison.OrdinalIgnoreCase) == true, "the status line says so: " + view.StatusLine.Text);
            pvm.SetCanvasLines(false);
            Pump(() => VW2Saved(() => File.Exists(pvm.CanvasFile!) && CanvasArchive.Load(pvm.CanvasFile!).Document.View?.Lines == false), 10);
            False(VW2Json(pvm.CanvasFile!).Contains("filter", StringComparison.OrdinalIgnoreCase), "the filter is not saved");
            pvm.SetCanvasFilter([]);
            Pump(() => true);
            Eq(null, pvm.CanvasFaded(), "all kinds: nothing fades");
            pvm.SetCanvasLines(true);

            // the small map
            surface.FitAll();
            using (window.CaptureRenderedFrame()) { }
            Pump(() => view.Map.AllOnScreen);
            True(view.Map.AllOnScreen && !view.Map.IsVisible, "everything on screen: no map");
            surface.SetCamera(2, pvm.Canvas!.X[0], pvm.Canvas.Y[0]);
            using (window.CaptureRenderedFrame()) { }
            Pump(() => view.Map.IsVisible);
            True(view.Map.IsVisible && view.Map.Drawn > 0, "zoomed in: the map, " + view.Map.Drawn + " cards");
            Eq((ProjectCanvasMap.W, ProjectCanvasMap.H), (view.Map.Width, view.Map.Height), "180×120");
            var before = surface.Camera;
            var to = view.Map.ToBoard(new Point(ProjectCanvasMap.W - 10, ProjectCanvasMap.H - 10));
            view.Map.GoTo(new Point(ProjectCanvasMap.W - 10, ProjectCanvasMap.H - 10));
            True(surface.Camera != before && Math.Abs(surface.Camera.X - to.X) < 1 && Math.Abs(surface.Camera.Y - to.Y) < 1, "a click moves the view there");
            view.MapToggle.IsChecked = false;
            Pump(() => !pvm.CanvasMapOn);
            True(!view.Map.IsVisible, "turned off");
            Pump(() => VW2Saved(() => File.Exists(pvm.CanvasFile!) && CanvasArchive.Load(pvm.CanvasFile!).Document.View?.Map == false), 10);
            Eq(false, CanvasArchive.Load(pvm.CanvasFile!).Document.View!.Map, "saved");
            view.MapToggle.IsChecked = true;
            Pump(() => pvm.CanvasMapOn);

            // choosing more than one
            surface.FitAll();
            using (window.CaptureRenderedFrame()) { }
            int a = VW2Index(pvm, "a.pdf"), b = VW2Index(pvm, "b.txt"), e = VW2Index(pvm, "e.txt");
            surface.Choose(a, add: false);
            surface.Choose(b, add: true);
            Eq(2, surface.Chosen.Count, "Ctrl+click: two");
            surface.Choose(b, add: true);
            Eq(1, surface.Chosen.Count, "Ctrl+click again: taken away");
            VW2Press(surface, Avalonia.Input.Key.A, KeyModifiers.Control);
            Eq(pvm.Canvas!.Cards.Count, surface.Chosen.Count, "Ctrl+A: all on screen");
            VW2Press(surface, Avalonia.Input.Key.Escape);
            Eq(0, surface.Chosen.Count, "Esc: none");

            // Shift+drag: a box around docs' two files
            Point Win(int card, double dx, double dy) => surface.TranslatePoint(surface.ToScreen(pvm.Canvas!.X[card] + dx, pvm.Canvas.Y[card] + dy), window)!.Value;
            var from = Win(a, -6, -4);
            var till = Win(b, ProjectCanvas.CardW + 6, ProjectCanvas.CardH + 4);
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.Shift);
            window.MouseMove(new Point((from.X + till.X) / 2, (from.Y + till.Y) / 2), RawInputModifiers.Shift | RawInputModifiers.LeftMouseButton);
            window.MouseMove(till, RawInputModifiers.Shift | RawInputModifiers.LeftMouseButton);
            window.MouseUp(till, MouseButton.Left, RawInputModifiers.Shift);
            Pump(() => true);
            True(surface.Chosen.Contains(a) && surface.Chosen.Contains(b) && !surface.Chosen.Contains(e), "Shift+drag: the cards in the box (" + surface.Chosen.Count + ")");

            var pa = VW1At(pvm, "a.pdf");
            var pb = VW1At(pvm, "b.txt");
            pvm.MoveCanvas(surface.Chosen.Select(i => pvm.Canvas!.Cards[i].Key).ToList(), 60, 0);
            Eq((pa.X + 60, pb.X + 60), (VW1At(pvm, "a.pdf").X, VW1At(pvm, "b.txt").X), "moved together");
            CpWait(pvm.UndoCanvas());
            CpReady(pvm);
            Eq((pa.X, pb.X), (VW1At(pvm, "a.pdf").X, VW1At(pvm, "b.txt").X), "one step of 復原");

            // 聚焦此資料夾
            int pics = VW2Index(pvm, "pics");
            True(view.MenuFor(pics).Items.OfType<MenuItem>().Any(m => m.Name == ProjectCanvasView.Names.MenuItem("focus")), "the menu has 聚焦此資料夾");
            view.FocusCard(pics);
            Pump(() => true);
            using (window.CaptureRenderedFrame()) { }
            True(surface.Focused && surface.LastDrawnFaded >= 1 && surface.LastDrawnCards - surface.LastDrawnFaded == 3,
                $"only that folder and what is in it stay bright ({surface.LastDrawnCards} drawn, {surface.LastDrawnFaded} dimmed)");
            True(view.StatusLine.Text?.Contains("pics", StringComparison.Ordinal) == true, "the status line names it");
            view.Escape();
            using (window.CaptureRenderedFrame()) { }
            True(!surface.Focused && surface.LastDrawnFaded == 0, "Esc: everything bright again");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T1215 (D5 C5 A, spec 4): about 5,000 cards in 導圖 and 縮略圖: drawing, 全部顯示, zoom, pan, switching, the search and
    /// going to what was found each hold the screen less than 1.5 s; going to a file in a folder folded for room asks first.</summary>
    private static void T1215CanvasSpeedGrid()
    {
        var files = new List<string>();
        for (int f = 0; f < 27; f++)
        {
            files.Add($@"d{f:00}\");
            files.AddRange(Enumerable.Range(0, 190).Select(i => $@"d{f:00}\{f:00}-{i:000}.txt"));
        }
        var (window, vm, page, pvm, seed) = VW1Open("vw2-speed", files.ToArray());
        try
        {
            var surface = page.CanvasView.Surface;
            True(pvm.Canvas!.Cards.Count <= ProjectCanvas.MaxCards && pvm.Canvas.FoldedForRoom > 0, "folded for room: " + pvm.Canvas.Cards.Count);
            double before = _maxUiSlice;
            var slices = new List<string>();
            void Step(string what, Action act)
            {
                _maxUiSlice = 0;
                var took = System.Diagnostics.Stopwatch.StartNew();
                act();
                using (window.CaptureRenderedFrame()) { }
                _maxUiSlice = Math.Max(_maxUiSlice, took.Elapsed.TotalSeconds);
                Pump(() => true);
                slices.Add(what + " " + _maxUiSlice.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture));
                True(_maxUiSlice < 1.5, what + ": " + _maxUiSlice.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + " s");
            }
            Step("fit", surface.FitAll);
            Step("zoom in", () => surface.SetCamera(1.5, pvm.Canvas.X[5], pvm.Canvas.Y[5]));
            True(surface.ShowsPictures && pvm.CanvasPicturesAsked <= ProjectsViewModel.CanvasMaxAsking, "close: pictures asked for a few at a time (" + pvm.CanvasPicturesAsked + ")");
            Step("pan", () => surface.PanBy(300, 200));
            Step("thumbnails", () => { pvm.SetCanvasGrid(true); CpReady(pvm); });
            True(pvm.Canvas!.Grid, "縮略圖");
            Step("fit thumbnails", surface.FitAll);
            Step("zoom thumbnails", () => surface.ZoomBy(8));
            Step("filter", () => pvm.SetCanvasFilter([ExplorerFilter.Pdf]));
            Step("filter off", () => pvm.SetCanvasFilter([]));
            Step("tree", () => { pvm.SetCanvasGrid(false); CpReady(pvm); });

            // a file in a folder folded for room: asked first
            var stuck = pvm.Canvas!.Cards.First(c => c.ForRoom && c.Kind == "folder");
            string name = stuck.Name[1..] + "-100.txt";          // d05 has 05-000.txt … 05-189.txt
            pvm.OpenCanvasFind();
            Step("find", () => { CpWait(pvm.FindInCanvas(name)); Pump(() => !pvm.CanvasFinding, 20); });
            Eq(1, pvm.CanvasHits.Count, "found in a folder folded for room");
            CpWait(pvm.NextCanvasHit());
            Pump(() => pvm.CanvasRoomAsk is not null, 20);
            Eq(stuck.Key, pvm.CanvasRoomAsk, "it asks first");
            S69Click(page, ProjectCanvasView.Names.RoomYes);
            CpReady(pvm);
            Pump(() => surface.Selected >= 0 && pvm.Canvas!.Cards[surface.Selected].Name == name, 30);
            Eq(name, pvm.Canvas!.Cards[surface.Selected].Name, "yes: then it goes there");
            True(pvm.Canvas.Cards.Count <= ProjectCanvas.MaxCards, "under 5,000: " + pvm.Canvas.Cards.Count);
            Step("close find", pvm.CloseCanvasFind);
            _maxUiSlice = Math.Max(before, _maxUiSlice);
            Console.WriteLine("    T1215 slices: " + string.Join(", ", slices));
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T1216 (D13 A): the new fields of dsp.canvas/2 (a card shown big, 縮略圖's own position, the view, the order, the
    /// map) are saved and read back; a wrong view or order, or a position out of range, is refused; v1 still may not carry them.</summary>
    private static void T1216CanvasFormatV2a()
    {
        string dir = NewDir("vw2-format");
        var changes = new CanvasChanges();
        string k1 = "asset:" + Guid.NewGuid().ToString("N"), k2 = "asset:" + Guid.NewGuid().ToString("N");
        changes.SetCard([k1], true);
        changes.Move([k2], 12, 34, grid: true);
        changes.View.Mode = "grid";
        changes.View.Sort = "date";
        changes.View.Map = false;
        string auto = Path.Combine(dir, "auto.tncanvas");
        CanvasArchive.Save(changes.Document("專案"), auto);
        var read = CanvasChanges.From(CanvasArchive.Load(auto).Document);
        Eq((true, 12.0, 34.0, (double?)null), (read.Now[k1].Card == true, read.Now[k2].Gx ?? 0, read.Now[k2].Gy ?? 0, read.Now[k2].Dx), "read back");
        Eq(("grid", "date", (bool?)false), (read.View.Mode, read.View.Sort, read.View.Map), "the view");
        True(read.CanUndo == false, "a step of 復原 is not saved");
        True(changes.CanUndo, "SetCard and Move are steps of 復原");

        void Refused(string what, Action<System.Text.Json.Nodes.JsonObject> spoil)
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(VW2Json(auto))!.AsObject();
            spoil(node);
            string bad = Path.Combine(dir, what + ".tncanvas");
            using (var zip = System.IO.Compression.ZipFile.Open(bad, System.IO.Compression.ZipArchiveMode.Create))
            using (var w = new StreamWriter(zip.CreateEntry("canvas.json").Open()))
                w.Write(node.ToJsonString());
            try { CanvasArchive.Load(bad); True(false, "v2 with " + what + " was read"); }
            catch (InvalidDataException) { }
            catch (System.Text.Json.JsonException) { }
        }
        string Named(System.Text.Json.Nodes.JsonObject n, string name) => n.Select(p => p.Key).Single(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
        System.Text.Json.Nodes.JsonObject View(System.Text.Json.Nodes.JsonObject n) => n[Named(n, "view")]!.AsObject();
        System.Text.Json.Nodes.JsonObject Second(System.Text.Json.Nodes.JsonObject n)
        {
            var list = n[Named(n, "overrides")]!.AsArray();
            return list.Select(x => x!.AsObject()).Single(o => o.Any(p => p.Key.Equals("gx", StringComparison.OrdinalIgnoreCase)));
        }
        Refused("bad-mode", n => View(n)[Named(View(n), "mode")] = "spiral");
        Refused("bad-sort", n => View(n)[Named(View(n), "sort")] = "size");
        Refused("far-gx", n => Second(n)[Named(Second(n), "gx")] = 1e12);

        var v1 = CanvasSession.New("白板").Document;
        v1.View = new CanvasView { Mode = "grid" };
        try { CanvasArchive.Save(v1, Path.Combine(dir, "v1.tncanvas")); True(false, "a v1 canvas with 縮略圖 was saved"); }
        catch (InvalidDataException) { }
    }
}
