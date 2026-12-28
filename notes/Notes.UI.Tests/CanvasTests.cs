// NC N5 tests: the whiteboard screen (☰ 白板, CanvasView / CanvasSurface) in Avalonia's headless platform.
// Automated only: at most AUTOMATED_PASS_ONLY (CLAUDE.md section 2); the user still makes, saves and reopens a board.
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using DuplexScanPDF.Notes.Canvas;
using DuplexScanPDF.Notes.Pdf;
using DuplexScanPDF.Notes.UI.Controls;
using DuplexScanPDF.Notes.UI.ViewModels;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.UI.Tests;

internal static partial class Program
{
    private static CanvasSurface CanvasSurfaceOf(Window w) =>
        w.GetVisualDescendantsOfType<CanvasSurface>().First(s => s.IsEffectivelyVisible);

    private static string FileSha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static string BoardJson(CanvasDocument d) => JsonSerializer.Serialize(d);

    /// <summary>A real 64×48 PNG (two colours) for picture cards.</summary>
    private static byte[] RealPng()
    {
        var bmp = new RenderTargetBitmap(new PixelSize(64, 48));
        using (var dc = bmp.CreateDrawingContext())
        {
            dc.FillRectangle(Brushes.Orange, new Rect(0, 0, 64, 48));
            dc.FillRectangle(Brushes.SteelBlue, new Rect(8, 8, 30, 20));
        }
        using var ms = new MemoryStream();
        bmp.Save(ms, PngBitmapEncoderOptions.Default);
        return ms.ToArray();
    }

    private static CanvasViewModel WaitCanvas(AllNotesViewModel vm, double seconds = 30)
    {
        Pump(() => vm.Canvas is not null, seconds);
        Settle(0.1);
        return vm.Canvas!;
    }

    private static void Drag(Window window, CanvasSurface surface, Point from, Point to, RawInputModifiers mods = RawInputModifiers.None)
    {
        var a = surface.TranslatePoint(from, window) ?? throw new InvalidOperationException("surface not in window");
        var b = surface.TranslatePoint(to, window)!.Value;
        window.MouseMove(a, mods);
        window.MouseDown(a, MouseButton.Left, mods);
        for (int i = 1; i <= 5; i++) window.MouseMove(a + (b - a) * (i / 5.0), mods | RawInputModifiers.LeftMouseButton);
        window.MouseUp(b, MouseButton.Left, mods);
        Pump(() => true);
    }

    private static void Click(Window window, CanvasSurface surface, Point at, RawInputModifiers mods = RawInputModifiers.None)
    {
        var a = surface.TranslatePoint(at, window)!.Value;
        window.MouseMove(a, mods);
        window.MouseDown(a, MouseButton.Left, mods);
        window.MouseUp(a, MouseButton.Left, mods);
        Pump(() => true);
    }

    /// <summary>☰ 白板: empty list, "＋ 新白板" writes a NEW .tncanvas in the first notes folder (a second one gets
    /// "(2)"), opens it; back; the list then shows it and opening it from the list (and from the card wall) works.</summary>
    private static void CanvasBoardList()
    {
        string root = NewDir("boards");
        SmallCorpus(root);
        var env = NewEnv([root], out _);
        var (window, vm) = Open(env, 1100, 760);
        try
        {
            var before = Hashes(root);
            True(vm.OpenBoardsCommand.CanExecute(null), "☰ 白板 enabled");
            vm.OpenBoardsCommand.Execute(null);
            var list = vm.Boards ?? throw new InvalidOperationException("board list did not open");
            True(vm.IsBoardsOpen && !vm.IsGridOpen && list.IsEmpty, "empty board list over the grid");
            list.NewTitle = "期末專題";
            list.NewCommand.Execute(null);
            var c = WaitCanvas(vm);
            string path = Path.Combine(root, "期末專題.tncanvas");
            Eq(path, c.Path, "new board in the first notes folder, named after the title");
            True(File.Exists(path) && vm.IsCanvasOpen && !vm.IsBoardsOpen, "board written and open");
            True(c.Session.Document.Nodes.Count == 0 && !c.Session.IsDirty, "empty, nothing to save");
            c.BackCommand.Execute(null);
            Pump(() => vm.Canvas is null);
            True(vm.IsGridOpen, "back to the grid");
            vm.OpenBoards();
            Pump(() => vm.Boards is { IsEmpty: false }, 10);
            list = vm.Boards!;
            Eq(1, list.Boards.Count, "board listed");
            Eq("白板", list.Boards[0].KindLabel, "kind label");
            list.NewTitle = "期末專題";
            list.NewCommand.Execute(null);
            c = WaitCanvas(vm);
            Eq(Path.Combine(root, "期末專題 (2).tncanvas"), c.Path, "second board with the same title gets (2)");
            vm.CloseCanvas();
            Pump(() => true);
            vm.OpenBoards();
            Pump(() => vm.Boards is { Boards.Count: 2 }, 10);
            vm.Boards!.OpenCommand.Execute(vm.Boards.Boards.First(b => b.Entry.Path == path));
            c = WaitCanvas(vm);
            Eq(path, c.Path, "opened from the list");
            vm.CloseCanvas();
            Pump(() => true);
            // the card on the wall opens the board, not the note page
            var card = vm.VisibleCards.FirstOrDefault(x => x.Entry.Path == path);
            if (card is not null)
            {
                vm.OpenCardCommand.Execute(card);
                c = WaitCanvas(vm);
                True(vm.Detail is null && c.Path == path, "card wall opens the board");
                vm.CloseCanvas();
            }
            var after = Hashes(root);
            True(before.All(kv => after.TryGetValue(kv.Key, out var h) && h == kv.Value), "existing files unchanged");
        }
        finally { Close(window, vm); }
    }

    /// <summary>N5 ①⑤: add a text card, a note, a PDF page, a picture; group; connect; move by dragging on the surface;
    /// box select; undo / redo; save; reopen → identical; the note and PDF on the board are byte-for-byte unchanged.</summary>
    private static void CanvasEditSaveReopen()
    {
        string root = NewDir("board-edit"), pdfs = NewDir("board-pdfs");
        var docs = SmallCorpus(root);
        string pdf = FakePdf(root, "p33-講義.pdf");
        var env = PdfEnv(root, new FakePdfEngine(), [pdfs]);
        var (window, vm) = Open(env, 1100, 760);
        try
        {
            string noteFile = Path.Combine(root, "會議紀錄.tnote");
            string noteSha = FileSha(noteFile), pdfSha = FileSha(pdf);
            vm.OpenBoards();
            vm.Boards!.NewTitle = "第一講";
            vm.Boards.NewCommand.Execute(null);
            var c = WaitCanvas(vm);
            var t = c.AddText("重點：微積分基本定理") ?? throw new InvalidOperationException("text not added");
            c.OpenNotePickerCommand.Execute(null);
            True(c.IsNotePickerOpen && c.PickerItems.Count == 4, "note picker lists the 4 notes");
            c.PickerQuery = "會議";
            Eq(1, c.PickerItems.Count, "search narrows the picker");
            c.PickNoteCommand.Execute(c.PickerItems[0]);
            var note = c.Session.Document.Nodes.Single(n => n.Kind == "note");
            Eq(docs["會議紀錄"].Id, note.DocumentId, "note card refers to the note's ID");
            Eq("會議紀錄.tnote", note.PathHint, "path hint relative to the board folder");
            True(!c.IsNotePickerOpen && c.Info[note.Id].Title == "會議紀錄", "note card shows the title from the index");
            CanvasNode? page = null;
            var add = c.AddPdfPageAsync(pdf, 2);
            Pump(() => add.IsCompleted, 20);
            page = add.Result ?? throw new InvalidOperationException("PDF page not added: " + c.StatusText);
            Eq(2, page.Page, "page 3 (0-based 2)");
            Eq(pdfSha, page.Sha256, "PDF SHA-256 recorded");
            Pump(() => c.PicturesDone >= 1, 20);
            True(c.Info[page.Id].Picture?.PdfBackground is not null, "page picture drawn through the engine");
            var tooFar = c.AddPdfPageAsync(pdf, 40);
            Pump(() => tooFar.IsCompleted, 20);
            True(tooFar.Result is null && c.StatusText.Contains("33 頁", StringComparison.Ordinal), "page beyond the PDF refused: " + c.StatusText);
            var img = c.AddImageBytes(RealPng()) ?? throw new InvalidOperationException("picture not added");
            Pump(() => c.Info.TryGetValue(img.Id, out var i) && (i.Image is not null || i.Problem.Length > 0), 10);
            True(c.Info[img.Id].Image is not null, "picture decoded");
            int nodes = c.Session.Document.Nodes.Count;
            Eq(4, nodes, "4 cards");
            // group the text and the note, then connect note -> PDF page
            c.Select([t.Id, note.Id]);
            c.GroupCommand.Execute(null);
            var group = c.Session.Document.Nodes.Single(n => n.Kind == "group");
            True(c.Session.Members(group.Id).ToHashSet().SetEquals([t.Id, note.Id]), "group frames the two cards");
            c.Select([note.Id, page.Id]);
            True(c.ConnectCommand.CanExecute(null), "connect needs exactly two cards");
            c.ConnectCommand.Execute(null);
            Eq(1, c.Session.Document.Edges.Count, "one line");
            // rename a text card's text through the edit box
            c.Select([t.Id]);
            True(c.CanEditText && c.EditText == "重點：微積分基本定理", "text card text in the edit box");
            c.EditText = "重點：微積分基本定理（第 3 頁）";
            c.ApplyTextCommand.Execute(null);
            Eq("重點：微積分基本定理（第 3 頁）", c.Session.Node(t.Id)!.Text, "text changed");
            // drag the PDF page card on the surface
            Settle(0.2);
            var surface = CanvasSurfaceOf(window);
            surface.FitAll();
            Pump(() => true);
            var at = surface.ScreenPointOf(page.Id) ?? throw new InvalidOperationException("page card not drawn");
            Eq(page.Id, surface.HitTest(at), "hit test finds the card");
            double x0 = page.X, y0 = page.Y;
            Drag(window, surface, at, at + new Vector(60, 30));
            var moved = c.Session.Node(page.Id)!;
            True(moved.X > x0 + 5 && moved.Y > y0 + 2, $"dragged: ({x0},{y0}) -> ({moved.X},{moved.Y})");
            True(c.Selected.SetEquals([page.Id]), "dragged card selected");
            // drag the group: its members move with it
            var tBefore = c.Session.Node(t.Id)!.X;
            var gAt = surface.ToScreen(group.X + 8, group.Y + 8);
            Eq(group.Id, surface.HitTest(gAt), "group frame hit at its corner");
            Drag(window, surface, gAt, gAt + new Vector(-40, 0));
            True(c.Session.Node(t.Id)!.X < tBefore - 5, "group member moved with the group");
            // box select everything with Shift+drag from an empty corner
            surface.FitAll();
            Pump(() => true);
            Drag(window, surface, new Point(3, 3), new Point(surface.Bounds.Width - 3, surface.Bounds.Height - 3), RawInputModifiers.Shift);
            Eq(c.Session.Document.Nodes.Count, c.Selected.Count, "box select takes every card inside");
            Click(window, surface, new Point(3, 3));
            Eq(0, c.Selected.Count, "click on empty space clears the selection");
            // undo / redo
            string done = BoardJson(c.Session.Document);
            c.UndoCommand.Execute(null);
            True(BoardJson(c.Session.Document) != done, "undo changed the board");
            c.RedoCommand.Execute(null);
            Eq(done, BoardJson(c.Session.Document), "redo restores it");
            // keyboard: Delete then Ctrl+Z
            surface.Focus();
            c.Select([img.Id]);
            window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
            Pump(() => true);
            True(c.Session.Node(img.Id) is null, "Delete key removes the card");
            window.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
            Pump(() => true);
            True(c.Session.Node(img.Id) is not null, "Ctrl+Z brings it back");
            True(c.Session.IsDirty && c.CountText.Contains("還沒存檔", StringComparison.Ordinal), "unsaved shown");
            var save = c.SaveAsync();
            Pump(() => save.IsCompleted, 20);
            True(save.Result && !c.Session.IsDirty, "saved: " + c.StatusText);
            string expected = BoardJson(c.Session.Document);
            string boardPath = c.Path;
            vm.CloseCanvas();
            Pump(() => !vm.IsLoading, 20);
            var entry = vm.Entries.First(e => e.Path == boardPath);
            Eq("VERIFIED", entry.Status, "index reads the board");
            True(entry.PreviewText.StartsWith("5 張卡片、1 條連線", StringComparison.Ordinal), "board summary: " + entry.PreviewText);
            var reopen = vm.OpenBoardAsync(entry);
            Pump(() => reopen.IsCompleted, 20);
            var c2 = reopen.Result ?? throw new InvalidOperationException("reopen failed: " + vm.StatusText);
            Eq(expected, BoardJson(c2.Session.Document), "N5 ①: identical after save and reopen");
            Eq(1, c2.Session.Assets.Count, "picture inside the board file");
            Eq(noteSha, FileSha(noteFile), "N5 ⑤: note on the board unchanged");
            Eq(pdfSha, FileSha(pdf), "N5 ⑤: PDF on the board unchanged");
            // double click the note card opens the note; back returns to the board
            Settle(0.2);
            var s2 = CanvasSurfaceOf(window);
            s2.FitAll(); Pump(() => true);
            var noteAt = s2.ScreenPointOf(note.Id)!.Value;
            var wpt = s2.TranslatePoint(noteAt, window)!.Value;
            window.MouseDown(wpt, MouseButton.Left); window.MouseUp(wpt, MouseButton.Left);
            window.MouseDown(wpt, MouseButton.Left); window.MouseUp(wpt, MouseButton.Left);
            Pump(() => vm.Detail is { Loading: false }, 10);
            True(vm.Detail!.Title == "會議紀錄" && !vm.IsCanvasOpen, "double click opens the note over the board");
            vm.CloseDetailCommand.Execute(null);
            Pump(() => true);
            True(vm.IsCanvasOpen && vm.Canvas == c2, "back from the note returns to the board");
        }
        finally { Close(window, vm); }
    }

    /// <summary>N5 ②: one note is renamed, one moved to a subfolder, one deleted (moved out of the folders); one PDF
    /// changes, one disappears → renamed / moved cards show the note's current title with no problem, the others say
    /// what is wrong; the board file is not changed by opening it.</summary>
    private static void CanvasSourceStates()
    {
        string root = NewDir("board-src"), away = NewDir("board-away");
        var docs = SmallCorpus(root);
        string pdf = FakePdf(root, "講義.pdf"), pdf2 = FakePdf(root, "另一份.pdf");
        var env = PdfEnv(root, new FakePdfEngine(), []);
        var s = CanvasSession.New("來源狀態");
        var keep = s.AddNote(docs["專案計畫"].Id, "專案計畫.tnote", 0, 0);
        var movedNote = s.AddNote(docs["會議紀錄"].Id, "會議紀錄.tnote", 800, 0);
        var gone = s.AddNote(docs["購物清單"].Id, "購物清單.tnote", 400, 0);
        var changed = s.AddPdfPage("講義.pdf", FileSha(pdf), 0, 0, 300);
        var missing = s.AddPdfPage("另一份.pdf", FileSha(pdf2), 1, 300, 300);
        var (path, sha) = CanvasFiles.CreateNew(root, "來源狀態");
        CanvasFiles.Save(s, path, sha);
        File.Move(Path.Combine(root, "購物清單.tnote"), Path.Combine(away, "購物清單.tnote"));
        var renamed = docs["專案計畫"];
        renamed.Title = "專案計畫（改名）";
        NoteArchive.Save(renamed, Path.Combine(root, "專案計畫.tnote"));   // throw-away test note
        Directory.CreateDirectory(Path.Combine(root, "子資料夾"));
        File.Move(Path.Combine(root, "會議紀錄.tnote"), Path.Combine(root, "子資料夾", "會議紀錄.tnote"));
        File.AppendAllText(pdf, "changed");
        File.Move(pdf2, Path.Combine(away, "另一份.pdf"));
        string boardSha = FileSha(path);
        var (window, vm) = Open(env, 1100, 760);
        try
        {
            var open = vm.OpenBoardAsync(vm.Entries.First(e => e.Path == path));
            Pump(() => open.IsCompleted, 20);
            var c = open.Result!;
            Pump(() => c.PicturesDone >= 2, 20);
            Eq("專案計畫（改名）", c.Info[keep.Id].Title, "renamed note: current title");
            Eq("", c.Info[keep.Id].Problem, "renamed note: no problem");
            Eq("會議紀錄", c.Info[movedNote.Id].Title, "moved note found by its ID");
            Eq("", c.Info[movedNote.Id].Problem, "moved note: no problem");
            Eq("會議紀錄.tnote", c.Session.Node(movedNote.Id)!.PathHint, "path hint on the board not rewritten");
            True(c.Info[gone.Id].Problem.Contains("找不到這篇筆記", StringComparison.Ordinal), "deleted note shown: " + c.Info[gone.Id].Problem);
            True(c.Info[changed.Id].Problem.Contains("不同", StringComparison.Ordinal), "changed PDF shown: " + c.Info[changed.Id].Problem);
            True(c.Info[missing.Id].Problem.Contains("找不到這個 PDF", StringComparison.Ordinal), "missing PDF shown: " + c.Info[missing.Id].Problem);
            True(!c.Session.IsDirty, "opening does not change the board");
            Settle(0.2);
            vm.CloseCanvas();
            Pump(() => true);
            Eq(boardSha, FileSha(path), "N5 ②: board file unchanged");
            // a board changed by someone else after opening is not overwritten
            open = vm.OpenBoardAsync(vm.Entries.First(e => e.Path == path));
            Pump(() => open.IsCompleted, 20);
            c = open.Result!;
            c.AddText("我的修改");
            var other = CanvasSession.From(CanvasArchive.Load(path));
            other.AddText("別人的修改", 0, 900);
            CanvasFiles.Save(other, path, boardSha);
            string otherSha = FileSha(path);
            var save = c.SaveAsync();
            Pump(() => save.IsCompleted, 20);
            True(!save.Result && c.StatusText.Contains("被別的程式改過", StringComparison.Ordinal), "refused: " + c.StatusText);
            Eq(otherSha, FileSha(path), "the other program's save kept");
        }
        finally { Close(window, vm); }
    }

    /// <summary>NC-D5 / N5 ⑦: export to JSON Canvas writes a new .canvas (board unchanged); it shows up in the list and
    /// opens read-only with the same number of cards and lines; nothing can be changed or saved there.</summary>
    private static void CanvasExportReadOnly()
    {
        string root = NewDir("board-export");
        var docs = SmallCorpus(root);
        var env = NewEnv([root], out _);
        var s = CanvasSession.New("匯出測試");
        var a = s.AddNote(docs["會議紀錄"].Id, "會議紀錄.tnote", 0, 0);
        var b = s.AddText("說明", 400, 0);
        s.AddGroup("一組", "#3366CC", [a.Id, b.Id]);
        s.Connect(a.Id, b.Id, "因為", "both");
        var (path, sha) = CanvasFiles.CreateNew(root, "匯出測試");
        CanvasFiles.Save(s, path, sha);
        string boardSha = FileSha(path);
        var (window, vm) = Open(env, 1100, 760);
        try
        {
            var open = vm.OpenBoardAsync(vm.Entries.First(e => e.Path == path));
            Pump(() => open.IsCompleted, 20);
            var c = open.Result!;
            var ex = c.ExportAsync();
            Pump(() => ex.IsCompleted, 20);
            string canvas = c.LastExport ?? throw new InvalidOperationException("no export: " + c.StatusText);
            Eq(Path.Combine(root, "匯出測試.canvas"), canvas, "export next to the board");
            True(c.StatusText.Contains("原白板沒有改動", StringComparison.Ordinal), "export message: " + c.StatusText);
            Eq(boardSha, FileSha(path), "board unchanged by export");
            vm.CloseCanvas();
            var rescan = vm.LoadAsync();
            Pump(() => rescan.IsCompleted && !vm.IsLoading, 20);
            var entry = vm.Entries.First(e => e.Path == canvas);
            vm.OpenBoards();
            True(vm.Boards!.Boards.Any(x => x.Entry.Path == canvas && x.KindLabel == "外部白板檔"), "exported file listed as an outside board");
            open = vm.OpenBoardAsync(entry);
            Pump(() => open.IsCompleted, 20);
            var r = open.Result ?? throw new InvalidOperationException("preview failed: " + vm.StatusText);
            True(r.IsReadOnly, "JSON Canvas opens read-only");
            Eq(3, r.Session.Document.Nodes.Count, "same number of cards");
            Eq("both", r.Session.Document.Edges.Single().Arrow, "line with both arrows");
            True(!r.SaveCommand.CanExecute(null) && !r.AddTextCommand.CanExecute(null) && !r.UndoCommand.CanExecute(null), "nothing can be changed");
            string canvasSha = FileSha(canvas);
            r.SelectAll();
            r.MoveSelected(50, 50);
            True(!r.DeleteCommand.CanExecute(null), "delete disabled");
            Settle(0.2);
            var shot = window.CaptureRenderedFrame();
            shot?.Dispose();
            r.BackCommand.Execute(null);
            Pump(() => vm.Canvas is null);
            Eq(canvasSha, FileSha(canvas), "the .canvas file unchanged");
        }
        finally { Close(window, vm); }
    }

    /// <summary>Back with unsaved changes asks; "不存檔離開" leaves the file as it was; "存檔並離開" saves.</summary>
    private static void CanvasLeaveUnsaved()
    {
        string root = NewDir("board-leave");
        SmallCorpus(root);
        var env = NewEnv([root], out _);
        var (window, vm) = Open(env, 1100, 760);
        try
        {
            vm.OpenBoards();
            vm.Boards!.NewTitle = "離開測試";
            vm.Boards.NewCommand.Execute(null);
            var c = WaitCanvas(vm);
            string sha = FileSha(c.Path);
            c.AddText("沒存");
            c.BackCommand.Execute(null);
            True(c.AskLeave && vm.Canvas == c, "asked before leaving");
            c.StayCommand.Execute(null);
            True(!c.AskLeave && vm.Canvas == c, "cancel stays");
            c.BackCommand.Execute(null);
            c.LeaveWithoutSavingCommand.Execute(null);
            Pump(() => vm.Canvas is null);
            Eq(sha, FileSha(Path.Combine(root, "離開測試.tncanvas")), "left without saving: file as it was");
            var rescan = vm.LoadAsync();
            Pump(() => rescan.IsCompleted && !vm.IsLoading, 20);
            var open = vm.OpenBoardAsync(vm.Entries.First(e => e.Path == Path.Combine(root, "離開測試.tncanvas")));
            Pump(() => open.IsCompleted, 20);
            c = open.Result!;
            c.AddText("這次要存");
            c.BackCommand.Execute(null);
            c.SaveAndLeaveCommand.Execute(null);
            Pump(() => vm.Canvas is null, 20);
            Eq(1, CanvasArchive.Load(Path.Combine(root, "離開測試.tncanvas")).Document.Nodes.Count, "saved and left");
        }
        finally { Close(window, vm); }
    }

    /// <summary>Makes the N5 smoke board: 500 cards (50 PDF pages, 100 notes, 350 text) and 800 lines in a grid.</summary>
    internal static string MakeBigBoard(string root, string? pdf)
    {
        var notes = Directory.GetFiles(root, "*.tnote").Take(100)
            .Select(f => (Path.GetFileName(f), NoteArchive.Load(f).Document.Id)).ToList();
        var s = CanvasSession.New("大白板");
        string? pdfSha = pdf is null ? null : FileSha(pdf);
        var ids = new List<string>();
        for (int i = 0; i < 500; i++)
        {
            double x = i % 25 * 340, y = i / 25 * 360;
            CanvasNode n = i % 10 == 0 && pdfSha is not null
                ? s.AddPdfPage(Path.GetFileName(pdf!), pdfSha, i / 10 % 2, x, y, 240, 320)
                : i % 5 == 1 && notes.Count > 0 ? s.AddNote(notes[i % notes.Count].Id, notes[i % notes.Count].Item1, x, y)
                : s.AddText($"卡片 {i}：重點整理與說明文字", x, y);
            ids.Add(n.Id);
        }
        var rnd = new Random(500);
        var pairs = new HashSet<(int, int)>();
        while (pairs.Count < 800)
        {
            int a = rnd.Next(500), b = Math.Clamp(a + rnd.Next(-26, 27), 0, 499);
            if (a != b) pairs.Add((a, b));
        }
        foreach (var (a, b) in pairs) s.Connect(ids[a], ids[b], pairs.Count % 7 == 0 ? "相關" : null);
        var (path, sha) = CanvasFiles.CreateNew(root, "大白板");
        CanvasFiles.Save(s, path, sha);
        return path;
    }

    /// <summary>N5 ④ + rule 6: 500 cards + 800 lines (50 PDF pages): open, pan / zoom, box select 200 and drag, save —
    /// no UI-thread slice of 1.5 s or more.</summary>
    private static void CanvasTiming()
    {
        string root = NewDir("board-500");
        MakeCorpus(root, 100);
        string pdf = FakePdf(root, "講義.pdf");
        string path = MakeBigBoard(root, pdf);
        var env = PdfEnv(root, new FakePdfEngine(), []);
        var (window, vm) = Open(env, 1100, 760);
        try
        {
            _maxUiSlice = 0;
            var sw = Stopwatch.StartNew();
            var open = vm.OpenBoardAsync(vm.Entries.First(e => e.Path == path));
            Pump(() => open.IsCompleted, 30);
            var c = open.Result!;
            Pump(() => true);
            double opened = sw.Elapsed.TotalSeconds;
            var surface = CanvasSurfaceOf(window);
            int moves = 0;
            Pump(() =>
            {
                surface.ZoomBy(moves % 2 == 0 ? 1.12 : 1 / 1.1);
                surface.PanBy(9, -6);
                moves++;
                return moves >= 60 && c.PicturesDone >= 50;
            }, 60);
            Eq(500, c.Session.Document.Nodes.Count, "500 cards");
            Eq(800, c.Session.Document.Edges.Count, "800 lines");
            surface.FitAll();
            Pump(() => true);
            int drawnAll = surface.LastDrawnNodes;
            surface.ZoomBy(6);
            Pump(() => true);
            True(surface.LastDrawnNodes < drawnAll, $"zoomed in: only visible cards drawn ({surface.LastDrawnNodes} < {drawnAll})");
            surface.FitAll();
            Pump(() => true);
            // box select the first 8 rows (8 × 25 = 200 cards) and drag them
            c.SelectRect(-10, -10, 25 * 340, 8 * 360 - 20);
            Eq(200, c.Selected.Count, "200 selected");
            var first = c.Session.Document.Nodes.First(n => c.Selected.Contains(n.Id));
            var at = surface.ScreenPointOf(first.Id)!.Value;
            double fx = first.X;
            var dragWatch = Stopwatch.StartNew();
            Drag(window, surface, at, at + new Vector(30, 20));
            double drag = dragWatch.Elapsed.TotalSeconds;
            True(c.Session.Node(first.Id)!.X > fx, "200 cards moved");
            var save = c.SaveAsync();
            Pump(() => save.IsCompleted, 30);
            True(save.Result, "saved: " + c.StatusText);
            Measurements["n5_500_open_s"] = Math.Round(opened, 3);
            Measurements["n5_500_moves"] = moves;
            Measurements["n5_500_drawn_fit"] = drawnAll;
            Measurements["n5_500_drag200_s"] = Math.Round(drag, 3);
            Measurements["n5_500_max_ui_slice_s"] = Math.Round(_maxUiSlice, 3);
            True(_maxUiSlice < 1.5, $"longest UI-thread slice {_maxUiSlice:0.000}s < 1.5s");
        }
        finally { Close(window, vm); }
    }

    /// <summary>Pictures of a board (desktop and phone) and the board list, for the user's own look.</summary>
    private static void CanvasScreenshots()
    {
        string root = NewDir("board-shots");
        var docs = SmallCorpus(root);
        string pdf = FakePdf(root, "p33-微積分講義.pdf");
        var s = CanvasSession.New("期末複習");
        var t = s.AddText("期末範圍：第 1～5 章\n重點看例題", 0, 0);
        var n1 = s.AddNote(docs["專案計畫"].Id, "專案計畫.tnote", 0, 180);
        var n2 = s.AddNote(docs["會議紀錄"].Id, "會議紀錄.tnote", 320, 180);
        var p = s.AddPdfPage("p33-微積分講義.pdf", FileSha(pdf), 4, 680, 0, 240, 340);
        var im = s.AddImage(RealPng(), 680, 400, 240, 180);
        s.AddGroup("第一週", "#3A7D44", [t.Id, n1.Id, n2.Id]);
        s.Connect(n1.Id, n2.Id, "討論");
        s.Connect(t.Id, p.Id, "看第 5 頁");
        s.Connect(p.Id, im.Id, null, "both");
        var (path, sha) = CanvasFiles.CreateNew(root, "期末複習");
        CanvasFiles.Save(s, path, sha);
        var env = PdfEnv(root, new FakePdfEngine(), []);
        string dir = _evidence ?? NewDir("shots-out");
        var shots = new List<string>();
        foreach (var (w, h, name) in new[] { (1100.0, 760.0, "n5_canvas_desktop_1100x760"), (390.0, 844.0, "n5_canvas_phone_390x844") })
        {
            var (window, vm) = Open(env, w, h);
            try
            {
                var open = vm.OpenBoardAsync(vm.Entries.First(e => e.Path == path));
                Pump(() => open.IsCompleted, 20);
                var c = open.Result!;
                Pump(() => c.PicturesDone >= 1 && c.Info.Values.All(i => i.Title != "圖片" || i.Image is not null), 20);
                c.Select([n2.Id]);
                Settle(0.3);
                CanvasSurfaceOf(window).FitAll();
                Settle(0.2);
                using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
                string file = Path.Combine(dir, name + ".png");
                frame.Save(file, PngBitmapEncoderOptions.Default);
                True(new FileInfo(file).Length > 2000, name + " picture is not empty");
                shots.Add(Path.GetFileName(file));
                if (w > 1000)
                {
                    vm.CloseCanvas();
                    vm.OpenBoards();
                    Settle(0.3);
                    using var list = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
                    string lf = Path.Combine(dir, "n5_board_list_desktop.png");
                    list.Save(lf, PngBitmapEncoderOptions.Default);
                    shots.Add(Path.GetFileName(lf));
                }
            }
            finally { Close(window, vm); }
        }
        Measurements["n5_screenshots"] = shots;
    }

    /// <summary>N5: Background enumeration in the PDF picker distinguishes empty folders from access/IO errors.</summary>
    private static void CanvasPdfListErrors()
    {
        string root = NewDir("canvas-pdf-errors");
        SmallCorpus(root);
        var env = NewEnv([root], out _);
        var (window, vm) = Open(env, 1100, 760);
        try
        {
            vm.OpenBoardsCommand.Execute(null);
            var list = vm.Boards ?? throw new InvalidOperationException("board list did not open");
            list.NewTitle = "PDF測試白板";
            list.NewCommand.Execute(null);
            var c = WaitCanvas(vm);

            // 1. 開啟 PDF picker，在正常（無 PDF）資料夾情境下，應顯示空清單提示
            c.IsPdfPickerOpen = true;
            c.RefreshPdfList(_ => new PdfImportPreflight.PdfListResult([], false, 0));
            Pump(() => c.LastPdfListTask?.IsCompleted ?? false, 5);
            Pump(() => !c.IsPdfListLoading, 5);
            Eq(0, c.PdfItems.Count, "no items");
            True(c.PdfListError is null, "no error in empty folder");
            Eq("來源資料夾中沒有 PDF 檔案。", c.PdfListStatus, "empty folder status");

            // 2. 模擬 UnauthorizedAccessException（存取被拒）
            c.RefreshPdfList(_ => throw new UnauthorizedAccessException("Access denied."));
            Pump(() => c.LastPdfListTask?.IsCompleted ?? false, 5);
            Pump(() => !c.IsPdfListLoading, 5);
            Eq(0, c.PdfItems.Count, "items cleared on error");
            Eq("Access denied.", c.PdfListError, "error recorded");
            Eq("存取被拒：無法讀取 PDF 來源資料夾。", c.PdfListStatus, "unauthorized status shown");

            // 3. 模擬 IOException（磁碟或網路中斷）
            c.RefreshPdfList(_ => throw new IOException("Disk failure"));
            Pump(() => c.LastPdfListTask?.IsCompleted ?? false, 5);
            Pump(() => !c.IsPdfListLoading, 5);
            Eq(0, c.PdfItems.Count, "items cleared on error");
            Eq("Disk failure", c.PdfListError, "io error recorded");
            Eq("無法讀取 PDF 來源資料夾（磁碟或網路錯誤）。", c.PdfListStatus, "io error status shown");
            True(!c.PdfListStatus.Contains("Disk failure"), "exception text (may hold paths) not shown");

            // 3b. 部分資料夾無法讀取：沒有結果時不說成單純的「沒有 PDF」
            c.RefreshPdfList(_ => new PdfImportPreflight.PdfListResult([], false, 0, 1));
            Pump(() => c.LastPdfListTask?.IsCompleted ?? false, 5);
            Pump(() => !c.IsPdfListLoading, 5);
            Eq("有 1 個 PDF 來源資料夾無法讀取。其餘資料夾中沒有 PDF 檔案。", c.PdfListStatus, "unreadable folder reported");

            // 4. 關閉 picker 時取消狀態
            c.IsPdfPickerOpen = false;
            c.RefreshPdfList();
            Eq("", c.PdfListStatus, "status cleared when closed");
            True(!c.IsPdfListLoading, "not loading");
        }
        finally { Close(window, vm); }
    }
}
