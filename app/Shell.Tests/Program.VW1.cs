extern alias leafcore;

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using DuplexScanPDF.Notes.Canvas;
using DuplexScanPDF.Notes.UI.Controls;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Projects;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>VW1 (spec _handoff/VW1_CANVAS_SKELETON_SPEC_zh_TW.md, C1-C10 A): the 專案畫布's changes and their 復原, following the
/// folders, the right-click menu and 在畫布中顯示, the 5,000-card question, speed, the keys, the shared camera and the format.</summary>
internal static partial class Program
{
    private static (Window Window, ShellViewModel Vm, ProjectsPage Page, ProjectsViewModel Pvm, S69Seed Seed) VW1Open(string name, params string[] files)
    {
        string leaf = NewDir(name + "-leaf"), folder = CpMake(name + "-files", files);
        var (window, vm, page, pvm, seed, _) = S610Open(leaf, folder, writable: true);
        vm.Prefs.CanvasPreview = true;
        Pump(() => true);
        pvm.SetTab(ProjectsViewModel.CanvasTab);
        CpReady(pvm);
        Pump(() => page.CanvasView.Surface.Layout is not null, 20);
        return (window, vm, page, pvm, seed);
    }

    private static string VW1Folder(ProjectsViewModel pvm) => pvm.Content!.Roots[0].Path;
    private static CanvasCard VW1Card(ProjectsViewModel pvm, string name) => pvm.Canvas!.Cards.Single(c => c.Name == name);
    private static (double X, double Y) VW1At(ProjectsViewModel pvm, string name)
    {
        int i = pvm.Canvas!.Cards.ToList().FindIndex(c => c.Name == name);
        return (pvm.Canvas.X[i], pvm.Canvas.Y[i]);
    }

    /// <summary>T1200 (C6 A): dragging a folder moves what is in it too and nothing else; 隱藏連線; 復原 and 重做 (Ctrl+Z / Ctrl+Y
    /// too); 重新排列 puts everything back, one step of 復原; saved a second after (only the changes, dsp.canvas/2), and worked out
    /// from the saved file the cards are where they were.</summary>
    private static void T1200CanvasChanges()
    {
        var (window, vm, page, pvm, seed) = VW1Open("vw1-changes", @"sub\", @"sub\a.txt", @"sub\b.txt", @"c.txt");
        try
        {
            var surface = page.CanvasView.Surface;
            var (sx, sy) = VW1At(pvm, "sub");
            var (ax, ay) = VW1At(pvm, "a.txt");
            var c0 = VW1At(pvm, "c.txt");
            pvm.MoveCanvas([VW1Card(pvm, "sub").Key], 100, 50);
            Eq((sx + 100, sy + 50, ax + 100, ay + 50), (VW1At(pvm, "sub").X, VW1At(pvm, "sub").Y, VW1At(pvm, "a.txt").X, VW1At(pvm, "a.txt").Y), "the folder and what is in it moved");
            Eq(c0, VW1At(pvm, "c.txt"), "nothing else");
            True(pvm.CanvasCanUndo, "a step of 復原");

            surface.Focus();
            surface.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Z, KeyModifiers = KeyModifiers.Control });
            CpReady(pvm);
            Pump(() => VW1At(pvm, "sub") == (sx, sy), 20);
            Eq((sx, sy), VW1At(pvm, "sub"), "Ctrl+Z: back");
            surface.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Y, KeyModifiers = KeyModifiers.Control });
            CpReady(pvm);
            Pump(() => VW1At(pvm, "sub") == (sx + 100, sy + 50), 20);
            Eq((sx + 100, sy + 50), VW1At(pvm, "sub"), "Ctrl+Y: again");

            S69Click(page, ProjectCanvasView.Names.Rearrange);
            Eq((sx, sy, ax, ay), (VW1At(pvm, "sub").X, VW1At(pvm, "sub").Y, VW1At(pvm, "a.txt").X, VW1At(pvm, "a.txt").Y), "重新排列: as worked out");
            CpWait(pvm.UndoCanvas());
            CpReady(pvm);
            Eq((sx + 100, sy + 50), VW1At(pvm, "sub"), "復原 brings the move back");

            pvm.SetCanvasLines(false);
            Pump(() => !surface.Lines);
            var at = pvm.Canvas!;
            Pump(() => File.Exists(pvm.CanvasFile!) && CanvasArchive.Load(pvm.CanvasFile!).Document.View?.Lines == false, 10);
            var doc = CanvasArchive.Load(pvm.CanvasFile!).Document;
            Eq(CanvasArchive.FormatV2, doc.Format, "saved a second after: dsp.canvas/2");
            Eq((1, 100.0, 50.0), (doc.Overrides!.Count, doc.Overrides[0].Dx ?? 0, doc.Overrides[0].Dy ?? 0), "only the change");

            var c = pvm.Content!;
            var input = new CanvasInput(pvm.Project!.Name, c.Roots.Select(r => (r.Id.Value, r.Path)).ToList(), [],
                at.Cards.Where(k => k.Asset is not null).ToDictionary(k => ProjectCanvas.NormalPath(k.Path!), k => k.Asset!.Value),
                [], CanvasChanges.From(doc).Now, "筆記");
            var back = ProjectCanvas.Build(input);
            Eq(VW1At(pvm, "a.txt"), (back.X[back.IndexOf(VW1Card(pvm, "a.txt").Key)], back.Y[back.IndexOf(VW1Card(pvm, "a.txt").Key)]),
                "worked out from the saved file: where it was");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T1201 (spec 3): the folders are followed. A file renamed and moved in Windows keeps its card (its ID) and what was
    /// changed about it; a new file comes at the end of its column, the cards above staying where they were; a file that is gone
    /// becomes a grey card (找不到), double click says so, 從畫布拿掉 takes it off and touches no file.</summary>
    private static void T1201CanvasFollows()
    {
        var (window, vm, page, pvm, seed) = VW1Open("vw1-follow", @"a.txt", @"m.txt", @"z.txt", @"sub\", @"sub\keep.txt");
        try
        {
            string folder = VW1Folder(pvm);
            var a = VW1Card(pvm, "a.txt");
            True(a.Asset is not null, "the file has its ID");
            pvm.MoveCanvas([a.Key], 0, 300);
            var m0 = VW1At(pvm, "m.txt");
            int built = pvm.CanvasBuilt;

            File.Move(Path.Combine(folder, "a.txt"), Path.Combine(folder, "sub", "a2.txt"));
            Pump(() => pvm.CanvasBuilt > built && pvm.Canvas!.Cards.Any(c => c.Name == "a2.txt") && !pvm.CanvasBuilding, 30);
            var moved = VW1Card(pvm, "a2.txt");
            Eq((a.Key, "sub"), (moved.Key, pvm.Canvas!.Cards[moved.Parent].Name), "renamed and moved in Windows: the same card, in its new folder");
            var doc = pvm.Canvas;
            Pump(() => File.Exists(pvm.CanvasFile!), 10);

            built = pvm.CanvasBuilt;
            var z0 = VW1At(pvm, "z.txt");
            File.WriteAllText(Path.Combine(folder, "b.txt"), "new");
            Pump(() => pvm.CanvasBuilt > built && pvm.Canvas!.Cards.Any(c => c.Name == "b.txt") && !pvm.CanvasBuilding, 30);
            var names = pvm.Canvas!.Cards.Where(c => c.Kind == "file" && c.Depth == 2).Select(c => c.Name).ToList();
            Eq("m.txt,z.txt,b.txt", string.Join(",", names), "a new file at the end of its column");
            Eq(m0.X, VW1At(pvm, "m.txt").X, "the cards above stay in their column");

            built = pvm.CanvasBuilt;
            File.Delete(Path.Combine(folder, "z.txt"));
            Pump(() => pvm.CanvasBuilt > built && pvm.Canvas!.Cards.Any(c => c is { Name: "z.txt", Missing: true }) && !pvm.CanvasBuilding, 30);
            var gone = VW1Card(pvm, "z.txt");
            True(gone.Missing, "gone: a grey card");
            Eq(vm.T("projects.canvas.missing"), pvm.CanvasMeta(gone), "找不到");
            CpWait(pvm.ActivateCanvas(gone.Key));
            Eq(vm.T("projects.canvas.gone"), pvm.Message, "double click says so");
            string Snapshot() => string.Join("|", Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
            string before = Snapshot();
            CpWait(pvm.RemoveFromCanvas(gone.Key));
            CpReady(pvm);
            False(pvm.Canvas!.Cards.Any(c => c.Name == "z.txt"), "從畫布拿掉: off the canvas");
            Eq(vm.T("projects.canvas.done.removed"), pvm.Message, "it says no file was touched");
            Eq(before, Snapshot(), "and none was");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T1202 (spec 3): a file renamed in Leaf (the 檔案 tab) keeps its card and what was changed about it.</summary>
    private static void T1202CanvasLeafRename()
    {
        var (window, vm, page, pvm, seed) = VW1Open("vw1-rename", @"a.txt", @"b.txt");
        try
        {
            var a = VW1Card(pvm, "a.txt");
            pvm.MoveCanvas([a.Key], 30, 0);
            var at = VW1At(pvm, "a.txt");
            pvm.SetTab(0);
            S628Settle(page);
            var files = pvm.Files;
            files.Select(files.Items.Where(i => i.Name == "a.txt"));
            Pump(() => true);
            files.StartRename();
            CpWait(files.Rename("改名.txt"));
            S628Settle(page);
            True(File.Exists(Path.Combine(VW1Folder(pvm), "改名.txt")), "renamed in Leaf");
            pvm.SetTab(ProjectsViewModel.CanvasTab);
            Pump(() => pvm.Canvas?.Cards.Any(c => c.Name == "改名.txt") == true && !pvm.CanvasBuilding, 30);
            var now = VW1Card(pvm, "改名.txt");
            Eq(a.Key, now.Key, "the same card");
            Eq(at.X, VW1At(pvm, "改名.txt").X, "and still moved");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    private static MenuItem VW1Item(ContextMenu menu, string key) => menu.Items.OfType<MenuItem>().Single(m => m.Name == ProjectCanvasView.Names.MenuItem(key));
    private static string VW1Items(ContextMenu menu) => string.Join(" ", menu.Items.OfType<MenuItem>().Select(m => m.Name!.Replace("ProjectsCanvasMenu_", "", StringComparison.Ordinal)));

    /// <summary>T1203 (C9 A): the right-click menu of a card: a file has 開啟, 在檔案總管中顯示, 複製路徑; a folder 在檔案總管中顯示,
    /// 複製路徑, 收合, 重新排列這個資料夾; the project 重新排列; nothing else (no 新增, 改名, 刪除 before VW2). 在檔案總管中顯示 goes to the
    /// 檔案 tab with the file chosen; 複製路徑 copies its path.</summary>
    private static void T1203CanvasMenu()
    {
        var (window, vm, page, pvm, seed) = VW1Open("vw1-menu", @"sub\", @"sub\a.txt", @"b.txt");
        var copied = new List<string>();
        page.CanvasView.CopyText = t => { copied.Add(t); return Task.CompletedTask; };
        try
        {
            int Of(string name) => pvm.Canvas!.Cards.ToList().FindIndex(c => c.Name == name);
            Eq("open reveal copy_path card rename to_topic delete", VW1Items(page.CanvasView.MenuFor(Of("a.txt"))), "a file (VW2a: 顯示成卡片; VW2b: 重新命名, 加入主題, 刪除)");
            Eq("reveal copy_path fold focus rearrange rename new to_topic delete", VW1Items(page.CanvasView.MenuFor(Of("sub"))), "a folder (VW2a: 聚焦此資料夾; VW2b: 重新命名, 新增, 加入主題, 刪除)");
            Eq("rearrange new_topic ref_file ref_folder", VW1Items(page.CanvasView.MenuFor(0)), "the project (VW2b: 新主題, 引用檔案, 引用資料夾)");
            S683hClick(VW1Item(page.CanvasView.MenuFor(Of("a.txt")), "copy_path"));
            Pump(() => copied.Count > 0);
            Eq(Path.Combine(VW1Folder(pvm), "sub", "a.txt"), copied.LastOrDefault(), "複製路徑");
            S683hClick(VW1Item(page.CanvasView.MenuFor(Of("sub")), "fold"));
            CpReady(pvm);
            Pump(() => VW1Card(pvm, "sub").Folded, 20);
            Eq("reveal copy_path unfold rearrange rename new to_topic delete", VW1Items(page.CanvasView.MenuFor(Of("sub"))), "收合 → 展開 (VW2b items as before)");
            S683hClick(VW1Item(page.CanvasView.MenuFor(Of("b.txt")), "reveal"));
            S628Settle(page);
            Pump(() => pvm.Tab == 0 && pvm.Files.Selected.Count == 1, 20);
            Eq((0, "b.txt"), (pvm.Tab, pvm.Files.Selected.FirstOrDefault()?.Name), "在檔案總管中顯示: the 檔案 tab, the file chosen");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T1204 (C9 A): 在畫布中顯示 in the 檔案總管's right-click menu (the 檔案 tab's and the files view's): the project's
    /// 畫布, the card in the middle and ringed; a folder it is in that was folded (past 200) is opened first. Off in 實驗功能:
    /// not offered.</summary>
    private static void T1204ShowInCanvas()
    {
        var names = Enumerable.Range(0, 230).Select(i => $@"big\f{i:000}.txt").Prepend(@"big\").Append("top.txt").ToArray();
        var (window, vm, page, pvm, seed) = VW1Open("vw1-show", names);
        try
        {
            True(VW1Card(pvm, "big").Folded, "big: folded (230)");
            False(pvm.Canvas!.Cards.Any(c => c.Name == "f123.txt"), "f123 not drawn");
            pvm.SetTab(0);
            S628Settle(page);
            var files = pvm.Files;
            CpWait(files.GoSelect(Path.Combine(VW1Folder(pvm), "big"), Path.Combine(VW1Folder(pvm), "big", "f123.txt")));
            S628Settle(page);
            Pump(() => files.Selected.Count == 1, 20);
            S683hClick(S683hIn(page.Explorer.MenuFor(onItem: true), "show_canvas"));
            Pump(() => pvm.Tab == ProjectsViewModel.CanvasTab && pvm.Canvas?.Cards.Any(c => c.Name == "f123.txt") == true && !pvm.CanvasBuilding, 30);
            Pump(() => page.CanvasView.Surface.IsFlashing, 10);
            int at = pvm.Canvas!.Cards.ToList().FindIndex(c => c.Name == "f123.txt");
            Eq(at, page.CanvasView.Surface.Selected, "the card chosen");
            True(page.CanvasView.Surface.IsFlashing, "and ringed");
            False(VW1Card(pvm, "big").Folded, "its folder opened first");
            CpWait(pvm.UndoCanvas());
            CpReady(pvm);
            True(VW1Card(pvm, "big").Folded, "one step of 復原 folds it again");

            // the files view (not the project's page)
            vm.Navigate(ShellViewModel.ExplorerKey);
            Pump(() => vm.Explorer is not null);
            var main = vm.Explorer!;
            CpWait(main.GoSelect(VW1Folder(pvm), Path.Combine(VW1Folder(pvm), "top.txt")));
            Pump(() => !main.Loading && main.Selected.Count == 1, 20);
            var mainPage = Named<UI.Explorer.ExplorerPage>(window, UI.Explorer.ExplorerPage.Names.Page);
            S683hClick(S683hIn(mainPage.MenuFor(onItem: true), "show_canvas"));
            Pump(() => vm.CurrentKey == ShellViewModel.ProjectsKey && pvm.Tab == ProjectsViewModel.CanvasTab && !pvm.CanvasBuilding, 30);
            Pump(() => page.CanvasView.Surface.IsFlashing, 10);
            Eq(pvm.Canvas!.Cards.ToList().FindIndex(c => c.Name == "top.txt"), page.CanvasView.Surface.Selected, "from the files view too");

            vm.Prefs.CanvasPreview = false;
            vm.Navigate(ShellViewModel.ExplorerKey);
            Pump(() => !main.Loading && main.Selected.Count == 1, 20);
            False(mainPage.MenuFor(onItem: true).Items.OfType<MenuItem>().Any(m => m.Name == UI.Explorer.ExplorerPage.Names.MenuItem("show_canvas")), "off: not offered");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T1205 (C5 A): opening a folder that would pass 5,000 cards asks 要收起別的資料夾嗎？ 取消 changes nothing; 收起別的資料夾
    /// folds the deepest open folder that makes room and opens it, as one step of 復原.</summary>
    private static void T1205CanvasRoom()
    {
        var files = new List<string>();
        foreach (var (name, n) in new[] { ("s1", 2400), ("s2", 2400), ("s3", 300) })
        {
            files.Add(name + @"\");
            files.AddRange(Enumerable.Range(0, n).Select(i => $@"{name}\{i:0000}.txt"));
        }
        var (window, vm, page, pvm, seed) = VW1Open("vw1-room", files.ToArray());
        try
        {
            Eq(5, pvm.Canvas!.Cards.Count, "all three folded");
            CpWait(pvm.FoldCanvas(VW1Card(pvm, "s1").Key, true));
            CpReady(pvm);
            CpWait(pvm.FoldCanvas(VW1Card(pvm, "s2").Key, true));
            CpReady(pvm);
            Eq(4805, pvm.Canvas!.Cards.Count, "two opened");
            CpWait(pvm.FoldCanvas(VW1Card(pvm, "s3").Key, true));
            Pump(() => pvm.CanvasRoomAsk is not null);
            Eq(VW1Card(pvm, "s3").Key, pvm.CanvasRoomAsk, "it asks first");
            Pump(() => Named<Border>(page, ProjectCanvasView.Names.Room).IsVisible);
            True(S69Text(page, ProjectCanvasView.Names.RoomText).Contains("s3", StringComparison.Ordinal), "naming the folder");
            S69Click(page, ProjectCanvasView.Names.RoomNo);
            Pump(() => pvm.CanvasRoomAsk is null);
            True(VW1Card(pvm, "s3").Folded && pvm.Canvas!.Cards.Count == 4805, "取消: nothing changed");

            CpWait(pvm.FoldCanvas(VW1Card(pvm, "s3").Key, true));
            Pump(() => pvm.CanvasRoomAsk is not null);
            S69Click(page, ProjectCanvasView.Names.RoomYes);
            CpReady(pvm);
            Pump(() => !VW1Card(pvm, "s3").Folded, 30);
            Eq((false, 2), (VW1Card(pvm, "s3").Folded, new[] { "s1", "s2" }.Count(n => !VW1Card(pvm, n).Folded) + 1), "s3 opened, one other folded");
            True(pvm.Canvas!.Cards.Count <= ProjectCanvas.MaxCards, "under 5,000: " + pvm.Canvas.Cards.Count);
            CpWait(pvm.UndoCanvas());
            CpReady(pvm);
            True(VW1Card(pvm, "s3").Folded && !VW1Card(pvm, "s1").Folded && !VW1Card(pvm, "s2").Folded, "one step of 復原");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T1206 (spec 4): about 5,000 cards: drawing, 全部顯示, zooming in and out and panning each hold the screen less than
    /// 1.5 s; only what is on screen is drawn; zoomed far out the cards are boxes of colour; while moving the lines are straight,
    /// once it stops they are curves.</summary>
    private static void T1206CanvasSpeed()
    {
        var files = new List<string>();
        for (int f = 0; f < 25; f++)
        {
            files.Add($@"d{f:00}\");
            files.AddRange(Enumerable.Range(0, 190).Select(i => $@"d{f:00}\{i:000}.txt"));
        }
        var (window, vm, page, pvm, seed) = VW1Open("vw1-speed", files.ToArray());
        try
        {
            var surface = page.CanvasView.Surface;
            Eq(4777, pvm.Canvas!.Cards.Count, "4,777 cards");
            double before = _maxUiSlice;
            _maxUiSlice = 0;
            var slices = new List<string>();
            void Step(string what, Action act)
            {
                _maxUiSlice = 0;
                var took = System.Diagnostics.Stopwatch.StartNew();
                act();
                using (window.CaptureRenderedFrame()) { }          // the change and its drawing, on the UI thread
                _maxUiSlice = Math.Max(_maxUiSlice, took.Elapsed.TotalSeconds);
                Pump(() => true);
                slices.Add(what + " " + _maxUiSlice.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture));
                True(_maxUiSlice < 1.5, what + ": " + _maxUiSlice.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + " s");
            }
            Step("fit", surface.FitAll);
            True(surface.LastDrawnCards is > 0 and < 4777 && surface.Zoom * ProjectCanvas.CardH < ProjectCanvasSurface.DotHeight,
                $"all the way out: boxes of colour, only those on screen ({surface.LastDrawnCards}, zoom {surface.Zoom:0.0000})");
            var folder = pvm.Canvas.Cards.Select((c, i) => (c, i)).First(x => x.c.Name == "d03").i;
            Step("zoom in", () => { surface.SetCamera(0.8, pvm.Canvas.X[folder] + 200, pvm.Canvas.Y[folder]); surface.ZoomBy(1.01); });
            True(surface.LastDrawnCards < 400, "close: only what is on screen: " + surface.LastDrawnCards);
            True(surface.LastDrawnLines > 0 && !surface.LastDrewCurves, "while moving: straight lines (" + surface.LastDrawnLines + ")");
            Pump(() =>
            {
                using (window.CaptureRenderedFrame()) { }
                return surface.LastDrewCurves;
            }, 5);
            True(surface.LastDrewCurves, "stopped: curves");
            Step("pan", () => surface.PanBy(300, 200));
            Step("zoom out", () => surface.ZoomBy(1 / 40.0));
            Step("lines off", () => pvm.SetCanvasLines(false));
            Step("lines on", () => pvm.SetCanvasLines(true));
            _maxUiSlice = Math.Max(before, _maxUiSlice);
            Console.WriteLine("    T1206 slices: " + string.Join(", ", slices));
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T1207 (C8 A): the keys. The arrows go to the nearest card that way, Enter is a double click (a folder folds), Space
    /// shows the chosen card's name and path, Home is 全部顯示.</summary>
    private static void T1207CanvasKeys()
    {
        var (window, vm, page, pvm, seed) = VW1Open("vw1-keys", @"sub\", @"sub\a.txt", @"b.txt");
        try
        {
            var surface = page.CanvasView.Surface;
            void Press(Avalonia.Input.Key key)
            {
                surface.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
                Pump(() => true);
            }
            surface.Focus();
            surface.Select(0);
            Press(Avalonia.Input.Key.Right);
            Eq("root", pvm.Canvas!.Cards[surface.Selected].Kind, "→: the project folder");
            Press(Avalonia.Input.Key.Right);
            Eq("sub", pvm.Canvas.Cards[surface.Selected].Name, "→: the first thing in it");
            Press(Avalonia.Input.Key.Down);
            Eq("b.txt", pvm.Canvas.Cards[surface.Selected].Name, "↓: the next one");
            Press(Avalonia.Input.Key.Up);
            Eq("sub", pvm.Canvas.Cards[surface.Selected].Name, "↑: back");
            Press(Avalonia.Input.Key.Space);
            Eq("sub　" + Path.Combine(VW1Folder(pvm), "sub"), S69Text(page, ProjectCanvasView.Names.Hover), "Space: its name and path");
            Press(Avalonia.Input.Key.Enter);
            CpReady(pvm);
            Pump(() => VW1Card(pvm, "sub").Folded, 20);
            True(VW1Card(pvm, "sub").Folded, "Enter: a double click (folded)");
            surface.ZoomBy(3);
            var zoomed = surface.Zoom;
            Press(Avalonia.Input.Key.Home);
            True(surface.Zoom < zoomed, "Home: 全部顯示");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T1208 (C2, C7 A): the shared camera keeps a board point under the pointer when zooming, and turns points both ways;
    /// the whiteboard and the note graph use it. A whiteboard of the notes centre is still saved as dsp.canvas/1 (so a Leaf of
    /// V1.0.0 that gets it through notes sync opens it); v1 may not carry v2 fields; v2 is read with its changes and view.</summary>
    private static void T1208CameraAndFormat()
    {
        var cam = new BoardCamera(0.05, 5);
        var size = new Avalonia.Size(800, 600);
        cam.Set(1, 100, 50);
        var p = new Avalonia.Point(200, 120);
        var w = cam.ToWorld(p, size);
        cam.ZoomBy(2, p, size);
        var again = cam.ToScreen(w.X, w.Y, size);
        True(Math.Abs(again.X - p.X) < 1e-6 && Math.Abs(again.Y - p.Y) < 1e-6, "zooming keeps the point under the pointer");
        cam.ZoomBy(100, null, size);
        Eq(5.0, cam.Zoom, "within its limits");
        cam.Fit(0, 0, 1000, 500, size, 40, 40, 0.05, 1.2);
        Eq((0.76, 500.0, 250.0), (Math.Round(cam.Zoom, 2), cam.X, cam.Y), "fit: the whole rectangle, in the middle");
        True(typeof(CanvasSurface).GetField("_cam", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.FieldType == typeof(BoardCamera)
            && typeof(GraphSurface).GetField("_cam", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.FieldType == typeof(BoardCamera),
            "the whiteboard and the note graph use it");

        string dir = NewDir("vw1-format");
        var session = CanvasSession.New("白板");
        session.AddText("字", 0, 0);
        string board = Path.Combine(dir, "白板.tncanvas");
        CanvasArchive.Save(session.Document, board);
        Eq(CanvasArchive.FormatName, CanvasArchive.Load(board).Document.Format, "a whiteboard: still dsp.canvas/1");
        var bad = CanvasSession.New("壞").Document;
        bad.View = new CanvasView();
        try { CanvasArchive.Save(bad, Path.Combine(dir, "壞.tncanvas")); True(false, "a v1 canvas with a v2 field was saved"); }
        catch (InvalidDataException) { }
        var changes = new CanvasChanges();
        changes.Move(["asset:" + Guid.NewGuid().ToString("N")], 10, 20);
        changes.SetOpen(new Dictionary<string, bool> { ["notes"] = false });
        changes.View.Lines = false;
        string auto = Path.Combine(dir, "auto.tncanvas");
        CanvasArchive.Save(changes.Document("專案"), auto);
        var read = CanvasChanges.From(CanvasArchive.Load(auto).Document);
        Eq((2, false, false), (read.Now.Count, read.Now["notes"].Open ?? true, read.View.Lines), "v2: read with its changes and view");

        // v2 is checked as strictly as v1: a key of the wrong shape, the same key twice, an unknown field
        void Refused(string what, Action<System.Text.Json.Nodes.JsonObject> spoil)
        {
            string text;
            using (var zip = System.IO.Compression.ZipFile.OpenRead(auto))
            using (var r = new StreamReader(zip.GetEntry("canvas.json")!.Open()))
                text = r.ReadToEnd();
            var node = System.Text.Json.Nodes.JsonNode.Parse(text)!.AsObject();
            spoil(node);
            string bad = Path.Combine(dir, what + ".tncanvas");
            using (var zip = System.IO.Compression.ZipFile.Open(bad, System.IO.Compression.ZipArchiveMode.Create))
            using (var w = new StreamWriter(zip.CreateEntry("canvas.json").Open()))
                w.Write(node.ToJsonString());
            try { CanvasArchive.Load(bad); True(false, "v2 with " + what + " was read"); }
            catch (InvalidDataException) { }
            catch (System.Text.Json.JsonException) { }
        }
        string OverridesName(System.Text.Json.Nodes.JsonObject n) => n.Select(p => p.Key).Single(k => k.Equals("overrides", StringComparison.OrdinalIgnoreCase));
        Refused("bad-key", n => n[OverridesName(n)]!.AsArray()[0]!.AsObject()[n[OverridesName(n)]!.AsArray()[0]!.AsObject().Select(p => p.Key).First(k => k.Equals("key", StringComparison.OrdinalIgnoreCase))] = "asset:../x");
        Refused("same-key", n => n[OverridesName(n)]!.AsArray().Add(n[OverridesName(n)]!.AsArray()[0]!.DeepClone()));
        Refused("unknown-field", n => n["surprise"] = 1);
    }
}
