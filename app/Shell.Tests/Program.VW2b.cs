extern alias leafcore;

using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using DuplexScanPDF.Notes.Canvas;
using DuplexScanPDF.Shell.UI.Explorer;
using DuplexScanPDF.Shell.UI.Projects;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>VW2b (spec _handoff/VW2_CANVAS_CARDS_SPEC_zh_TW.md, D9-D14 A, V21-V25 A): files changed on the 專案畫布 (新建, 重新命名,
/// 搬移, 移到資源回收筒), Ctrl+Z of both kinds, files dragged in, topics and the 收集箱, references and the format.</summary>
internal static partial class Program
{
    private static string VW2bPath(ProjectsViewModel pvm, string name) => VW1Card(pvm, name).Path!;

    private static void VW2bClick(ContextMenu menu, string name)
    {
        var all = menu.Items.OfType<MenuItem>().SelectMany(m => new[] { m }.Concat(m.Items.OfType<MenuItem>())).ToList();
        var item = all.SingleOrDefault(m => m.Name == ProjectCanvasView.Names.MenuItem(name));
        True(item is not null, "the menu has " + name + ": " + string.Join(" ", all.Select(m => m.Name)));
        item!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
    }

    private static List<JsonObject> VW2bLog(ProjectsViewModel pvm) =>
        File.Exists(pvm.Files.Changes.For(null).LogPath)
            ? File.ReadAllLines(pvm.Files.Changes.For(null).LogPath).Select(l => JsonNode.Parse(l)!.AsObject()).ToList() : [];

    private static void VW2bSettle(ProjectsPage page, ProjectsViewModel pvm)
    {
        S628Settle(page);
        CpReady(pvm);
        Pump(() => true);
    }

    /// <summary>T1217 (D10, D11 A, V21 A): 新建 ▸ 資料夾 on a folder card makes it there through the 檔案總管 (the record says
    /// "canvas"), the name is typed on the card at once; F2 renames a file by the 檔案總管's rules, a changed 副檔名 asks first;
    /// the folder's small dot pulled out makes a new folder; what was made can be undone in the 檔案總管 too.</summary>
    private static void T1217CanvasNewRename()
    {
        var (window, vm, page, pvm, seed) = VW1Open("vw2b-new", @"sub\", @"sub\a.txt", @"b.txt");
        try
        {
            string folder = VW1Folder(pvm);
            var view = page.CanvasView;
            int sub = VW2Index(pvm, "sub");
            True(pvm.CanvasCanTakeNew(VW2Key(pvm, "sub")), "a folder that allows changes takes something new");
            VW2bClick(view.MenuFor(sub), "new_folder");
            VW2bSettle(page, pvm);
            string made = Path.Combine(folder, "sub", ExplorerText("explorer.new_folder.name"));
            Pump(() => Directory.Exists(made) && pvm.CanvasRenamingKey is not null, 20);
            True(Directory.Exists(made), "made in the folder");
            Eq(VW2Key(pvm, Path.GetFileName(made)), pvm.CanvasRenamingKey, "its name can be typed at once");
            Pump(() => view.RenameBox.IsVisible, 10);
            True(view.RenameBox.IsVisible, "the box is over the card");
            view.RenameBox.Text = "資料";
            view.RenameBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
            VW2bSettle(page, pvm);
            Pump(() => Directory.Exists(Path.Combine(folder, "sub", "資料")), 20);
            True(Directory.Exists(Path.Combine(folder, "sub", "資料")) && !Directory.Exists(made), "renamed");
            var log = VW2bLog(pvm);
            True(log.Any(l => (string?)l["by"] == "canvas" && ((string?)l["target"] ?? (string?)l["path"] ?? "").EndsWith("資料", StringComparison.Ordinal)), "the record says canvas");

            // F2 and the 檔案總管's rules
            int b = VW2Index(pvm, "b.txt");
            page.CanvasView.Surface.Select(b);
            VW2Press(view.Surface, Avalonia.Input.Key.F2);
            Eq(VW2bPath(pvm, "b.txt"), pvm.CanvasRenaming, "F2: the name can be typed");
            CpWait(pvm.RenameOnCanvas(VW2Key(pvm, "b.txt"), "c:d.txt"));
            True(File.Exists(Path.Combine(folder, "b.txt")), "a name that is not allowed: not renamed");
            True(view.ToastText.Length > 0, "and it says why: " + view.ToastText);
            CpWait(pvm.RenameOnCanvas(VW2Key(pvm, "b.txt"), "b.md"));
            Pump(() => true);
            True(pvm.CanvasAskingExtension is not null && view.AskPanel.IsVisible && File.Exists(Path.Combine(folder, "b.txt")), "a changed 副檔名 asks first");
            CpWait(pvm.AnswerCanvasExtension(true));
            VW2bSettle(page, pvm);
            Pump(() => File.Exists(Path.Combine(folder, "b.md")), 20);
            True(File.Exists(Path.Combine(folder, "b.md")), "改副檔名: renamed");
            True(view.ToastHasUndo, "with 復原: " + view.ToastText);

            // the small dot
            int s2 = VW2Index(pvm, "sub");
            var surface = view.Surface;
            surface.FitAll();
            using (window.CaptureRenderedFrame()) { }
            Point Win(double x, double y) => surface.TranslatePoint(surface.ToScreen(x, y), window)!.Value;
            var l = pvm.Canvas!;
            var card = Win(l.X[s2] + 40, l.Y[s2] + 10);
            window.MouseMove(card, RawInputModifiers.None);
            var dot = Win(l.X[s2] + ProjectCanvas.CardW, l.Y[s2] + ProjectCanvas.CardH / 2);
            window.MouseMove(dot, RawInputModifiers.None);
            int before = Directory.GetDirectories(Path.Combine(folder, "sub")).Length;
            window.MouseDown(dot, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(new Point(dot.X + 20, dot.Y + 10), RawInputModifiers.LeftMouseButton);
            window.MouseMove(new Point(dot.X + 60, dot.Y + 30), RawInputModifiers.LeftMouseButton);
            window.MouseUp(new Point(dot.X + 60, dot.Y + 30), MouseButton.Left, RawInputModifiers.None);
            VW2bSettle(page, pvm);
            Pump(() => Directory.GetDirectories(Path.Combine(folder, "sub")).Length == before + 1, 20);
            Eq(before + 1, Directory.GetDirectories(Path.Combine(folder, "sub")).Length, "the dot pulled out: a new folder");
            pvm.StopCanvasRename();

            // the 檔案總管 can undo it too
            True(pvm.Files.CanUndo, "the 檔案總管 has it on its 復原 list");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    private static string ExplorerText(string key) => DuplexScanPDF.Dsp.ShellText.Get("zh-TW", key);

    /// <summary>T1218 (D11 A, D9 A): a card dragged onto a folder card: while dragging the folder lights up with 放開就搬到 X, on
    /// release it is moved there (the record says canvas), 已搬到 X with 復原; Alt+drag only moves the card; a folder that does not
    /// allow changes is not lit and nothing there can be renamed or moved.</summary>
    private static void T1218CanvasMove()
    {
        var (window, vm, page, pvm, seed) = VW1Open("vw2b-move", @"sub\", @"sub\x.txt", @"a.txt", @"b.txt");
        try
        {
            string folder = VW1Folder(pvm);
            var view = page.CanvasView;
            var surface = view.Surface;
            surface.FitAll();
            using (window.CaptureRenderedFrame()) { }
            Point Win(int c, double dx, double dy) => surface.TranslatePoint(surface.ToScreen(pvm.Canvas!.X[c] + dx, pvm.Canvas.Y[c] + dy), window)!.Value;
            int a = VW2Index(pvm, "a.txt"), sub = VW2Index(pvm, "sub");
            var from = Win(a, 60, 15);
            var onto = Win(sub, 60, 15);
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(new Point(from.X + 8, from.Y + 8), RawInputModifiers.LeftMouseButton);
            window.MouseMove(onto, RawInputModifiers.LeftMouseButton);
            Eq(sub, surface.DropOn, "the folder under the pointer is lit");
            Eq(string.Format(ExplorerText("projects.canvas.drop.move"), "sub"), surface.DropWords, "放開就搬到 sub");
            window.MouseUp(onto, MouseButton.Left, RawInputModifiers.None);
            VW2bSettle(page, pvm);
            Pump(() => File.Exists(Path.Combine(folder, "sub", "a.txt")), 20);
            True(File.Exists(Path.Combine(folder, "sub", "a.txt")) && !File.Exists(Path.Combine(folder, "a.txt")), "moved there");
            Pump(() => view.ToastText.Length > 0, 10);
            Eq(string.Format(ExplorerText("projects.canvas.done.moved"), "sub"), view.ToastText, "已搬到 sub");
            True(view.ToastHasUndo, "with 復原");
            True(VW2bLog(pvm).Any(l => (string?)l["by"] == "canvas" && (string?)l["op"] == "move"), "the record says canvas");

            // Alt: only the place
            int b = VW2Index(pvm, "b.txt");
            sub = VW2Index(pvm, "sub");
            var (bx, by) = VW1At(pvm, "b.txt");
            from = Win(b, 60, 15);
            onto = Win(sub, 60, 15);
            window.MouseDown(from, MouseButton.Left, RawInputModifiers.Alt);
            window.MouseMove(new Point(from.X + 8, from.Y + 8), RawInputModifiers.Alt | RawInputModifiers.LeftMouseButton);
            window.MouseMove(onto, RawInputModifiers.Alt | RawInputModifiers.LeftMouseButton);
            Eq(-1, surface.DropOn, "Alt: nothing lit");
            window.MouseUp(onto, MouseButton.Left, RawInputModifiers.Alt);
            VW2bSettle(page, pvm);
            True(File.Exists(Path.Combine(folder, "b.txt")), "Alt: the file was not moved");
            True(VW1At(pvm, "b.txt") != (bx, by), "only the card moved");

            // into itself: not lit
            Eq(null, pvm.CanvasDropText(VW2Key(pvm, "sub"), outside: false, [VW2Key(pvm, "sub")]), "a folder onto itself: not lit");
        }
        finally { Close(window, vm); seed.Dispose(); }

        // a folder that does not allow changes
        string leaf = NewDir("vw2b-ro-leaf"), files = CpMake("vw2b-ro-files", @"sub\", @"a.txt");
        var (w2, vm2, page2, pvm2, seed2, _) = S610Open(leaf, files, writable: false);
        try
        {
            vm2.Prefs.CanvasPreview = true;
            Pump(() => true);
            pvm2.SetTab(ProjectsViewModel.CanvasTab);
            CpReady(pvm2);
            Eq(null, pvm2.CanvasDropText(VW2Key(pvm2, "sub"), outside: false, [VW2Key(pvm2, "a.txt")]), "read only: not lit");
            False(pvm2.CanvasCanTakeNew(VW2Key(pvm2, "sub")), "nothing new there");
            True(pvm2.CanvasWhyNot(VW2Key(pvm2, "a.txt")) is { Length: > 0 }, "and it says why");
            CpWait(pvm2.RenameOnCanvas(VW2Key(pvm2, "a.txt"), "z.txt"));
            CpWait(pvm2.DropCardsOn([VW2Key(pvm2, "a.txt")], VW2Key(pvm2, "sub")));
            True(File.Exists(Path.Combine(files, "a.txt")) && !File.Exists(Path.Combine(files, "z.txt")) && !File.Exists(Path.Combine(files, "sub", "a.txt")), "not renamed, not moved");
            False(page2.CanvasView.MenuFor(VW2Index(pvm2, "a.txt")).Items.OfType<MenuItem>().Any(m => m.Name == ProjectCanvasView.Names.MenuItem("rename")), "no 重新命名 offered");
        }
        finally { Close(w2, vm2); seed2.Dispose(); }
    }

    /// <summary>T1219 (V25 A): Delete asks once and moves the project's files to the 資源回收筒 (the record says canvas); Shift+Delete
    /// asks twice, in the 檔案 tab; a registered source is not deleted.</summary>
    private static void T1219CanvasDelete()
    {
        var (window, vm, page, pvm, seed) = VW1Open("vw2b-delete", @"a.txt", @"b.txt", @"c.txt");
        try
        {
            string folder = VW1Folder(pvm);
            var view = page.CanvasView;
            var surface = view.Surface;
            surface.Select(VW2Index(pvm, "a.txt"));
            surface.Choose(VW2Index(pvm, "b.txt"), add: true);
            VW2Press(surface, Avalonia.Input.Key.Delete);
            Pump(() => view.AskPanel.IsVisible, 10);
            True(view.AskPanel.IsVisible && File.Exists(Path.Combine(folder, "a.txt")), "asked first; nothing deleted yet");
            Eq(2, pvm.CanvasAskingDelete?.Count, "both chosen");
            CpWait(pvm.AnswerCanvasDelete(false));
            True(File.Exists(Path.Combine(folder, "a.txt")), "取消: nothing");
            VW2Press(surface, Avalonia.Input.Key.Delete);
            CpWait(pvm.AnswerCanvasDelete(true));
            VW2bSettle(page, pvm);
            Pump(() => !File.Exists(Path.Combine(folder, "a.txt")), 20);
            True(!File.Exists(Path.Combine(folder, "a.txt")) && !File.Exists(Path.Combine(folder, "b.txt")) && File.Exists(Path.Combine(folder, "c.txt")), "the two went");
            True(VW2bLog(pvm).Any(l => (string?)l["by"] == "canvas" && (string?)l["op"] == "delete"), "the record says canvas");

            // Shift+Delete: the two questions of the 檔案總管
            surface.Select(VW2Index(pvm, "c.txt"));
            VW2Press(surface, Avalonia.Input.Key.Delete, KeyModifiers.Shift);
            S628Settle(page);
            Pump(() => pvm.Files.AskingForever is not null, 20);
            Eq(0, pvm.Tab, "the 檔案 tab");
            Eq(1, pvm.Files.AskingForever?.Step, "its first question");
            True(File.Exists(Path.Combine(folder, "c.txt")), "nothing deleted yet");
            pvm.Files.Escape();
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T1220 (D12 A): Ctrl+Z turns back the last thing done on the canvas, a layout step or a file change, in order, and
    /// Ctrl+Y does them again; a change the 檔案總管 made since is its own (the canvas turns back its layout).</summary>
    private static void T1220CanvasUndoOrder()
    {
        var (window, vm, page, pvm, seed) = VW1Open("vw2b-undo", @"a.txt", @"b.txt");
        try
        {
            string folder = VW1Folder(pvm);
            var surface = page.CanvasView.Surface;
            var a0 = VW1At(pvm, "a.txt");
            pvm.MoveCanvas([VW2Key(pvm, "a.txt")], 100, 0);                                  // 1 layout
            CpWait(pvm.RenameOnCanvas(VW2Key(pvm, "b.txt"), "c.txt"));                       // 2 file
            VW2bSettle(page, pvm);
            Pump(() => File.Exists(Path.Combine(folder, "c.txt")), 20);
            pvm.MoveCanvas([VW2Key(pvm, "a.txt")], 0, 80);                                   // 3 layout
            var a3 = VW1At(pvm, "a.txt");
            Eq((a0.X + 100, a0.Y + 80), a3, "moved twice");

            VW2Press(surface, Avalonia.Input.Key.Z, KeyModifiers.Control);
            VW2bSettle(page, pvm);
            Pump(() => VW1At(pvm, "a.txt") == (a0.X + 100, a0.Y), 20);
            Eq((a0.X + 100, a0.Y), VW1At(pvm, "a.txt"), "Ctrl+Z 1: the last move");
            True(File.Exists(Path.Combine(folder, "c.txt")), "the file not yet");
            VW2Press(surface, Avalonia.Input.Key.Z, KeyModifiers.Control);
            VW2bSettle(page, pvm);
            Pump(() => File.Exists(Path.Combine(folder, "b.txt")), 20);
            True(File.Exists(Path.Combine(folder, "b.txt")) && !File.Exists(Path.Combine(folder, "c.txt")), "Ctrl+Z 2: the rename");
            Eq((a0.X + 100, a0.Y), VW1At(pvm, "a.txt"), "the card stays");
            VW2Press(surface, Avalonia.Input.Key.Z, KeyModifiers.Control);
            VW2bSettle(page, pvm);
            Pump(() => VW1At(pvm, "a.txt") == a0, 20);
            Eq(a0, VW1At(pvm, "a.txt"), "Ctrl+Z 3: the first move");

            VW2Press(surface, Avalonia.Input.Key.Y, KeyModifiers.Control);
            VW2bSettle(page, pvm);
            Pump(() => VW1At(pvm, "a.txt") == (a0.X + 100, a0.Y), 20);
            Eq((a0.X + 100, a0.Y), VW1At(pvm, "a.txt"), "Ctrl+Y 1: the first move again");
            VW2Press(surface, Avalonia.Input.Key.Y, KeyModifiers.Control);
            VW2bSettle(page, pvm);
            Pump(() => File.Exists(Path.Combine(folder, "c.txt")), 20);
            True(File.Exists(Path.Combine(folder, "c.txt")), "Ctrl+Y 2: the rename again");
            VW2Press(surface, Avalonia.Input.Key.Y, KeyModifiers.Control);
            VW2bSettle(page, pvm);
            Pump(() => VW1At(pvm, "a.txt") == a3, 20);
            Eq(a3, VW1At(pvm, "a.txt"), "Ctrl+Y 3: the last move again");

            // the 檔案總管 changes something: that is its own
            CpWait(pvm.RenameOnCanvas(VW2Key(pvm, "c.txt"), "d.txt"));
            VW2bSettle(page, pvm);
            Pump(() => File.Exists(Path.Combine(folder, "d.txt")), 20);
            CpWait(pvm.Files.CanvasNew(folder, "folder"));
            VW2bSettle(page, pvm);
            CpWait(pvm.LoadCanvas());
            CpReady(pvm);
            var before = VW1At(pvm, "a.txt");          // the new folder's card moved the others
            VW2Press(surface, Avalonia.Input.Key.Z, KeyModifiers.Control);
            VW2bSettle(page, pvm);
            Pump(() => VW1At(pvm, "a.txt") != before, 20);
            True(File.Exists(Path.Combine(folder, "d.txt")), "the 檔案總管's list moved on: the canvas does not undo its rename");
            Eq((before.X, before.Y - 80), VW1At(pvm, "a.txt"), "it turns back its own layout (the last move)");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T1221 (D9 A): dragged in. The project's own file on empty room: the camera goes to it; on a folder: moved there.
    /// A file from outside on a folder: 複製到這裡 (the original stays) or 引用; on empty room: a reference in the 收集箱.</summary>
    private static void T1221CanvasDropIn()
    {
        var (window, vm, page, pvm, seed) = VW1Open("vw2b-dropin", @"sub\", @"sub\k.txt", @"a.txt", @"b.txt");
        string outside = CpMake("vw2b-outside", @"o1.txt", @"o2.txt", @"o3.txt");
        try
        {
            string folder = VW1Folder(pvm);
            var view = page.CanvasView;
            int sub = VW2Index(pvm, "sub");
            True(pvm.CanvasHolds(Path.Combine(folder, "a.txt")) && !pvm.CanvasHolds(Path.Combine(outside, "o1.txt")), "which are the project's");
            Eq(string.Format(ExplorerText("projects.canvas.drop.copy"), "sub"), pvm.CanvasDropText(VW2Key(pvm, "sub"), outside: true), "from outside: 放開就複製到 sub");

            CpWait(view.DropForTest([Path.Combine(folder, "a.txt")], -1));
            Pump(() => true);
            True(view.Surface.IsFlashing || view.Surface.Selected == VW2Index(pvm, "a.txt"), "the project's own on empty room: the camera goes to it");
            True(File.Exists(Path.Combine(folder, "a.txt")), "nothing moved");

            CpWait(view.DropForTest([Path.Combine(folder, "b.txt")], VW2Index(pvm, "sub")));
            VW2bSettle(page, pvm);
            Pump(() => File.Exists(Path.Combine(folder, "sub", "b.txt")), 20);
            True(File.Exists(Path.Combine(folder, "sub", "b.txt")), "on a folder: moved there");

            CpWait(view.DropForTest([Path.Combine(outside, "o1.txt")], VW2Index(pvm, "sub")));
            Pump(() => view.AskPanel.IsVisible, 10);
            True(pvm.CanvasAskingDrop is not null, "from outside on a folder: asked");
            CpWait(pvm.AnswerCanvasDrop("copy"));
            VW2bSettle(page, pvm);
            Pump(() => File.Exists(Path.Combine(folder, "sub", "o1.txt")), 20);
            True(File.Exists(Path.Combine(folder, "sub", "o1.txt")) && File.Exists(Path.Combine(outside, "o1.txt")), "複製到這裡: copied, the original stays");

            CpWait(view.DropForTest([Path.Combine(outside, "o2.txt")], VW2Index(pvm, "sub")));
            CpWait(pvm.AnswerCanvasDrop("ref"));
            VW2bSettle(page, pvm);
            Pump(() => pvm.Canvas!.Cards.Any(c => c.Ref && c.Name == "o2.txt"), 20);
            var o2 = VW1Card(pvm, "o2.txt");
            True(o2.Ref && pvm.Canvas!.Cards[o2.Parent].Name == "sub" && !File.Exists(Path.Combine(folder, "sub", "o2.txt")), "引用: a card under sub, nothing copied");

            CpWait(view.DropForTest([Path.Combine(outside, "o3.txt")], -1));
            VW2bSettle(page, pvm);
            Pump(() => pvm.Canvas!.Cards.Any(c => c.Ref && c.Name == "o3.txt"), 20);
            var o3 = VW1Card(pvm, "o3.txt");
            Eq("inbox", pvm.Canvas!.Cards[o3.Parent].Key, "on empty room: a reference in the 收集箱");
            CpWait(pvm.AnswerCanvasDrop("copy"));          // nothing asked: nothing happens
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T1222 (D13 A): topics. 新主題 (its name typed at once), renamed; files put in it (the menu, or dragged onto it),
    /// one file in two topics (停在卡片上：也在…), dashed lines; 從主題拿掉; 改顏色; 刪掉主題 asks once and no file is touched; all
    /// of it is in the canvas file and comes back the same; the 收集箱 cannot be renamed or deleted.</summary>
    private static void T1222CanvasTopics()
    {
        var (window, vm, page, pvm, seed) = VW1Open("vw2b-topics", @"a.txt", @"b.txt");
        try
        {
            string folder = VW1Folder(pvm);
            var view = page.CanvasView;
            False(pvm.Canvas!.Cards.Any(c => c.Kind == "topics"), "no topic yet: no group");
            VW2bClick(view.MenuFor(0), "new_topic");
            VW2bSettle(page, pvm);
            Pump(() => pvm.Canvas!.Cards.Any(c => c.Kind == "topic" && c.Key != "inbox"), 20);
            var topic = pvm.Canvas!.Cards.Single(c => c.Kind == "topic" && c.Key != "inbox");
            Eq(topic.Key, pvm.CanvasRenamingKey, "its name can be typed at once");
            Eq("inbox", pvm.Canvas.Cards.First(c => c.Kind == "topic").Key, "the 收集箱 first");
            CpWait(pvm.RenameOnCanvas(topic.Key, "依據與參考"));
            CpReady(pvm);
            True(pvm.Canvas!.Cards.Any(c => c.Name == "依據與參考"), "renamed");
            string id = topic.TopicId!;
            CpWait(pvm.NewCanvasTopic());
            CpReady(pvm);
            var second = pvm.Canvas!.Cards.Single(c => c.Kind == "topic" && c.Key != "inbox" && c.Key != topic.Key);
            CpWait(pvm.RenameOnCanvas(second.Key, "參考資料"));
            CpReady(pvm);

            CpWait(pvm.AddToCanvasTopic(id, [VW2Key(pvm, "a.txt"), VW2Key(pvm, "b.txt")]));
            CpWait(pvm.DropCardsOn([VW2Key(pvm, "a.txt")], second.Key));
            CpReady(pvm);
            Eq(3, pvm.Canvas!.TopicLines?.Length, "three dashed lines");
            Eq(string.Format(ExplorerText("projects.canvas.topic.also_in"), "依據與參考、參考資料"), pvm.CanvasAlsoIn(VW2Key(pvm, "a.txt")), "也在 both");
            using (window.CaptureRenderedFrame()) { }
            view.Surface.FitAll();
            Pump(() =>
            {
                using (window.CaptureRenderedFrame()) { }
                return view.Surface.LastDrawnTopicLines > 0;
            }, 10);
            True(view.Surface.LastDrawnTopicLines > 0, "drawn");
            CpWait(pvm.RemoveFromCanvasTopic(id, VW2Key(pvm, "b.txt")));
            CpReady(pvm);
            Eq(2, pvm.Canvas!.TopicLines?.Length, "從主題拿掉");
            CpWait(pvm.ColorCanvasTopic(VW1Card(pvm, "依據與參考").Key, ProjectCanvasView.TopicColors[1]));
            CpReady(pvm);
            Eq(ProjectCanvasView.TopicColors[1], VW1Card(pvm, "依據與參考").Color, "改顏色");

            // the 收集箱 is fixed
            True(pvm.CanvasWhyNot("inbox") is { Length: > 0 }, "the 收集箱 cannot be renamed");
            CpWait(pvm.DeleteOnCanvas(["inbox"]));
            Eq(null, pvm.CanvasAskingTopic, "nor deleted");

            // saved and read again
            pvm.SaveCanvasNow();
            CpWait(pvm.CanvasSaved);
            var doc = CanvasArchive.Load(pvm.CanvasFile!).Document;
            var again = CanvasChanges.From(doc);
            Eq(3, again.Topics.Count, "the 收集箱 and two topics");
            Eq(("依據與參考", ProjectCanvasView.TopicColors[1], 1), (again.Topic(id)!.Name, again.Topic(id)!.Color, again.Topic(id)!.Members.Count), "the same");
            Eq(2, doc.Edges.Count(e => e.Kind == "topic"), "the lines");

            // 刪掉主題
            CpWait(pvm.DeleteOnCanvas([VW1Card(pvm, "參考資料").Key]));
            Pump(() => view.AskPanel.IsVisible, 10);
            True(pvm.CanvasAskingTopic is not null, "asked once");
            CpWait(pvm.AnswerCanvasTopic(true));
            CpReady(pvm);
            False(pvm.Canvas!.Cards.Any(c => c.Name == "參考資料"), "the topic went");
            True(File.Exists(Path.Combine(folder, "a.txt")) && File.Exists(Path.Combine(folder, "b.txt")), "no file was touched");
            CpWait(pvm.UndoCanvas());
            CpReady(pvm);
            True(pvm.Canvas!.Cards.Any(c => c.Name == "參考資料"), "復原: it is back");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T1223 (D14 A): references. Added (in the 收集箱, marked 引用), only looked at (no 重新命名 or 移到資源回收筒); the
    /// original changed: ● 原件已更新 and the line at the top, 知道了 takes it away; renamed: found again by its NTFS number and the
    /// card follows (one step of 復原); gone: a grey card with 重新指定…; a network path is not taken; 從畫布拿掉 leaves the original.</summary>
    private static void T1223CanvasRefs()
    {
        var (window, vm, page, pvm, seed) = VW1Open("vw2b-refs", @"a.txt");
        string outside = CpMake("vw2b-refs-out", @"r.txt", @"keep\", @"keep\in.txt");
        try
        {
            var view = page.CanvasView;
            string r = Path.Combine(outside, "r.txt");
            var added = CpWait2(pvm.AddCanvasRefs([r, Path.Combine(outside, "keep"), @"\\server\share\x.txt"], null));
            CpReady(pvm);
            Eq(2, added.Count, "the two; not the network path");
            True(view.ToastText.Contains(string.Format(ExplorerText("projects.canvas.ref.refused"), 1), StringComparison.Ordinal), "and it says so: " + view.ToastText);
            var card = VW1Card(pvm, "r.txt");
            True(card.Ref && pvm.Canvas!.Cards[card.Parent].Key == "inbox", "in the 收集箱");
            True(added.All(a => a.Volume is not null && a.Index is not null), "its NTFS number is kept");
            var menu = view.MenuFor(VW2Index(pvm, "r.txt"));
            var names = menu.Items.OfType<MenuItem>().Select(m => m.Name).ToList();
            True(!names.Contains(ProjectCanvasView.Names.MenuItem("rename")) && !names.Contains(ProjectCanvasView.Names.MenuItem("delete"))
                 && names.Contains(ProjectCanvasView.Names.MenuItem("remove_ref")), "only looked at: " + string.Join(" ", names));
            True(pvm.CanvasWhyNot(card.Key) is { Length: > 0 }, "it says why");
            CpWait(pvm.FoldCanvas(VW2Key(pvm, "keep"), open: true));
            CpReady(pvm);
            True(pvm.Canvas!.Cards.Any(c => c.Name == "in.txt" && c.Ref), "a referenced folder opens; what is in it is only looked at too");

            // the original changed
            File.AppendAllText(r, "more");
            File.SetLastWriteTime(r, DateTime.Now.AddMinutes(1));
            CpWait(pvm.LoadCanvas());
            CpReady(pvm);
            True(VW1Card(pvm, "r.txt").Stale, "● 原件已更新");
            Pump(() => view.StaleText.Length > 0, 10);
            Eq(string.Format(ExplorerText("projects.canvas.ref.stale_count"), 1), view.StaleText, "the line at the top");
            True(view.MenuFor(VW2Index(pvm, "r.txt")).Items.OfType<MenuItem>().Any(m => m.Name == ProjectCanvasView.Names.MenuItem("know")), "知道了 offered");
            CpWait(pvm.KnowCanvasRef(VW2Key(pvm, "r.txt")));
            CpReady(pvm);
            False(VW1Card(pvm, "r.txt").Stale, "知道了: not marked");

            // renamed: found again
            string moved = Path.Combine(outside, "keep", "r2.txt");
            File.Move(r, moved);
            CpWait(pvm.LoadCanvas());
            CpReady(pvm);
            Pump(() => pvm.Canvas!.Cards.Any(c => c.Ref && c.Name == "r2.txt" && !c.Missing), 10);
            True(pvm.Canvas!.Cards.Any(c => c.Ref && c.Name == "r2.txt" && !c.Missing && c.Key == card.Key), "found by its NTFS number: the same card");
            True(view.ToastText.Length > 0 && view.ToastHasUndo, "it says so, with 復原: " + view.ToastText);

            // gone
            File.Delete(moved);
            CpWait(pvm.LoadCanvas());
            CpReady(pvm);
            var gone = pvm.Canvas!.Cards.Single(c => c.Key == card.Key);
            True(gone.Missing, "a grey card");
            True(view.MenuFor(pvm.Canvas.IndexOf(card.Key)).Items.OfType<MenuItem>().Any(m => m.Name == ProjectCanvasView.Names.MenuItem("repoint")), "重新指定… offered");
            File.WriteAllText(Path.Combine(outside, "new.txt"), "n");
            CpWait(pvm.RepointCanvasRef(card.Key, Path.Combine(outside, "new.txt")));
            CpReady(pvm);
            True(pvm.Canvas!.Cards.Single(c => c.Key == card.Key) is { Missing: false, Name: "new.txt" }, "重新指定: it points there");

            // 從畫布拿掉
            CpWait(pvm.DeleteOnCanvas([card.Key]));
            CpReady(pvm);
            True(pvm.Canvas!.IndexOf(card.Key) < 0 && File.Exists(Path.Combine(outside, "new.txt")), "taken off; the original stays");
            CpWait(pvm.UndoCanvas());
            CpReady(pvm);
            True(pvm.Canvas!.IndexOf(card.Key) >= 0, "復原: back");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    private static T CpWait2<T>(Task<T> t)
    {
        Pump(() => t.IsCompleted, 30);
        return t.Result;
    }

    /// <summary>T1224 (D13 A): the format. Topic and reference cards and topic lines are kept in dsp.canvas/2 and read back the
    /// same; what is not allowed is still refused (an unknown kind, a topic line to nothing, a reference without a full path or a
    /// network path, reference fields on another card, a topic in a v1 whiteboard).</summary>
    private static void T1224CanvasTopicFormat()
    {
        string dir = NewDir("vw2b-format");
        var c = new CanvasChanges();
        string topic = c.AddTopic("依據")!;
        var r = new CanvasReference(Guid.NewGuid().ToString("N"), @"C:\elsewhere\x.pdf", false, 12, DateTimeOffset.UtcNow, "0A0B0C0D", "0000000000001234", null);
        Eq(1, c.AddRefs([r]).Count, "a reference");
        Eq(0, c.AddRefs([r with { Id = Guid.NewGuid().ToString("N") }]).Count, "the same file is not referenced twice");
        Eq(2, c.AddToTopic(topic, ["asset:" + Guid.NewGuid().ToString("N"), r.Key]), "two in the topic");
        string file = Path.Combine(dir, "a.tncanvas");
        CanvasArchive.Save(c.Document("p"), file);
        var back = CanvasChanges.From(CanvasArchive.Load(file).Document);
        Eq((2, 1, 2), (back.Topics.Count, back.Refs.Count, back.Topic(topic)!.Members.Count), "read back");
        Eq(r, back.Refs[0], "the reference the same");

        void Refused(string what, Action<CanvasDocument> spoil)
        {
            var doc = c.Document("p");
            spoil(doc);
            try { CanvasArchive.Save(doc, Path.Combine(dir, "bad.tncanvas")); True(false, what + ": saved"); }
            catch (InvalidDataException) { }
        }
        Refused("an unknown kind", d => d.Nodes.Add(new CanvasNode { Id = "x1", Kind = "sticker", W = 10, H = 10 }));
        Refused("a topic line to nothing", d => d.Edges.Add(new CanvasEdge { Id = "t9", From = topic, To = "ref:" + new string('a', 32), Arrow = "none", Kind = "topic" }));
        Refused("a topic line from no topic", d => d.Edges.Add(new CanvasEdge { Id = "t9", From = "nope", To = "notes", Arrow = "none", Kind = "topic" }));
        Refused("a reference without a full path", d => d.Nodes.Single(n => n.Kind == "ref").PathHint = @"elsewhere\x.pdf");
        Refused("a network path", d => d.Nodes.Single(n => n.Kind == "ref").PathHint = @"\\server\share\x.pdf");
        Refused("reference fields on another card", d => d.Nodes.Single(n => n.Kind == "topic" && n.Id != "inbox").Size = 3);
        Refused("a topic without a name", d => d.Nodes.Single(n => n.Kind == "topic" && n.Id != "inbox").Label = null);
        var board = CanvasSession.New("白板").Document;
        board.Nodes.Add(new CanvasNode { Id = topic, Kind = "topic", Label = "x", W = 10, H = 10 });
        try { CanvasArchive.Save(board, Path.Combine(dir, "board.tncanvas")); True(false, "a topic in a v1 whiteboard: saved"); }
        catch (InvalidDataException) { }
    }
}
