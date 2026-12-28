using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Notes.UI;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Components;
using DuplexScanPDF.Shell.UI.Edit;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.14b T124-T126: the handwriting board, the marquee region's OCR and text, the automatic formula and the
/// handwriting settings on the screen (Avalonia headless, real mouse input where the user would draw or click). Written
/// by Claude before the implementation; the implementing branch does not change this file. The Tk answers are
/// tools/s414b_reference.py's (Ref414b); every folder is a throw-away folder, the handwriting memory lives in a
/// throw-away user-data folder.</summary>
internal static partial class Program
{
    private static string Zh414b(string key) => ShellText.Get(ShellText.Zh, key);
    private static string En414b(string key) => ShellText.Get(ShellText.En, key);

    /// <summary>③ with the real algorithm services: two 850 x 1100 pictures, or the pictures of <paramref name="folder"/>;
    /// the handwriting memory in <paramref name="userData"/>; with <paramref name="firstService"/> the first service
    /// started and running.</summary>
    private static (Window Window, ShellViewModel Vm, ShellView View, EditPage Page) Open414b(string name, string userData,
        string? folder = null, string? ocrPreset = null, Func<bool, string, Task<string?>>? pickInk = null, string? tkData = null,
        bool firstService = false)
    {
        string dir = folder ?? NewDir(name);
        var engine = RealEngine();
        if (folder is null) CollectionSources(dir, engine, pictures: 2, pdf: false, width: 850, height: 1100);
        string shellData = NewDir(name + "-shell");
        var notes = NotesEnv([], out _);
        notes = new NotesEnvironment
        {
            DataDirectory = notes.DataDirectory, Engine = engine, Recordings = notes.Recordings, LegacyRootsFile = null, DefaultRoot = notes.DefaultRoot,
        };
        var settings = new ShellSettings { DataDirectory = shellData };
        if (ocrPreset is not null) settings.SaveOcrPreset(ocrPreset);
        var services = new ShellServices
        {
            Camera = MakeTestCamera,
            OpenInSystem = _ => { },
            Notes = notes,
            Settings = settings,
            LocateAlgo = () => FakeAlgoCommand(),
            AlgoSessionBase = Path.Combine(shellData, "algo-ws"),
            AlgoStartDelay = firstService ? TimeSpan.Zero : null,
            CreateNotes = NotesModule.Create,
            EngineStatus = () => "ENGINE_NOT_FOUND",
            HandwritingUserData = () => userData,
            PickInkFile = pickInk,
            TkDataDir = tkData,
        };
        var (window, vm, view) = Open(services);
        vm.Navigate(ShellViewModel.EditKey);
        Pump(() => true);
        var page = view.CurrentPage as EditPage ?? throw new InvalidOperationException("edit page not shown");
        var e = page.ViewModel;
        Wait(e.Shared.SetFolder(dir));
        e.SelectPages([e.Document.Pages[0].Uid]);
        Pump(() => page.Canvas.PageShown, 30);
        if (firstService)
        {
            vm.StartBackground();
            Pump(() => vm.Algo is { ProcessId: null }, 120);
        }
        return (window, vm, view, page);
    }

    /// <summary>Opens the board with ✍ 手寫文字 and waits until the service answered.</summary>
    private static HandwritingBoardViewModel OpenBoard414b(Window window, EditPage page)
    {
        MouseClick(window, Need414a<Button>(page, HandwritingNames.Button));
        Pump(() => page.Board is { Ready: true }, 240);
        Pump(() => Find413b<Control>(page, HandwritingNames.Pad) is not null, 10);
        return page.Board!;
    }

    /// <summary>Answers the board's question strip: 是 or 否 (or 關閉 for a notice); returns its message.</summary>
    private static string Answer414b(Window window, EditPage page, bool yes)
    {
        Pump(() => Find413b<Control>(page, HandwritingNames.Ask) is not null, 20);
        string text = Find413b<TextBlock>(page, HandwritingNames.AskText)?.Text ?? "";
        string button = Find413b<Button>(page, HandwritingNames.AskYes) is null ? HandwritingNames.AskClose : yes ? HandwritingNames.AskYes : HandwritingNames.AskNo;
        MouseClick(window, Need414a<Button>(page, button));
        Pump(() => Find413b<Control>(page, HandwritingNames.Ask) is null, 10);
        return text;
    }

    private static void Check414b(Window window, EditPage page, string name, bool want)
    {
        var box = Need414a<CheckBox>(page, name);
        if ((box.IsChecked == true) != want) MouseClick(window, box);
        Pump(() => (box.IsChecked == true) == want, 5);
    }

    /// <summary>The formula dialog scrolls inside a short page area (1280 x 820): scrolls the control into view, as a user
    /// would, then clicks it.</summary>
    private static void ClickInView414b(Window window, Control control)
    {
        control.BringIntoView();
        Pump(() => true);
        MouseClick(window, control);
    }

    private static void Type414b(EditPage page, string name, string text)
    {
        var box = Need414a<TextBox>(page, name);
        box.Focus();
        box.Text = text;
        Pump(() => true);
    }

    /// <summary>Waits for a board recognition to finish, keeping the longest UI slice while it ran.</summary>
    private static double WaitRecognized414b(HandwritingBoardViewModel board, double seconds = 240)
    {
        var limit = Stopwatch.StartNew();
        double longest = 0;
        while (board.Busy || limit.ElapsedMilliseconds < 50)
        {
            var slice = Stopwatch.StartNew();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            longest = Math.Max(longest, slice.Elapsed.TotalSeconds);
            if (limit.Elapsed.TotalSeconds > seconds) throw new TimeoutException("recognition did not finish");
            Thread.Sleep(5);
        }
        Pump(() => true);
        return longest;
    }

    /// <summary>A capture file of a reference case's ink (made by the service itself; same board size, so not rebased).</summary>
    private static string Capture414b(ShellViewModel vm, JsonNode reference, string caseName)
    {
        var c = (reference["recognize"] as JsonArray)!.First(x => (string)x!["name"]! == caseName)!;
        string file = Path.Combine(NewDir("s414b-ink"), caseName + ".json");
        new HandwritingOps(vm.HandwritingHost!).ExportCapture(BoardInk(c["strokes"]), HandwritingOps.BoardWidth, HandwritingOps.BoardHeight, "", false, file);
        return file;
    }

    private static JsonNode Case414b(JsonNode reference, string name) =>
        (reference["recognize"] as JsonArray)!.First(x => (string)x!["name"]! == name)!;

    private static string Sha414b(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    // ------------------------------------------------------------------ T124
    /// <summary>T124 (spec 4): the handwriting board. Opens from ③'s toolbar with Tk's defaults; real mouse strokes,
    /// undo / redo / clear; loaded test ink recognised by the second service gives the Tk board's candidates and status
    /// (the UI keeps every slice under 0.1 s meanwhile); a candidate fills the entry; 確認 inserts one text object (Tk's
    /// size and font, one undo step) or, with 以我的標準字體插入, Tk's handwriting ink as one group; 取消 changes
    /// nothing; 校正並記憶 writes the memory (in the user-data folder only); 清除本機筆跡記憶 asks first; a new stroke
    /// clears a stale entry; English; 1024 wide.</summary>
    private static void T124HandwritingBoard()
    {
        var reference = Ref414b();
        string userData = NewDir("s414b-t124-user");
        string? nextInk = null;
        var (window, vm, view, page) = Open414b("s414b-t124", userData, pickInk: (_, _) => Task.FromResult(nextInk));
        try
        {
            var e = page.ViewModel;
            int objects0 = e.Document.Objects.Count;
            True(page.Board is null, "no board before the button");
            True(vm.HandwritingHost is null, "the handwriting service is not started before the board (D192)");
            var board = OpenBoard414b(window, page);

            // ---- the second service: its own profile, the memory folder the shell named
            var host = vm.HandwritingHost!;
            Eq("handwriting", host.Profile, "the board's service runs the handwriting profile");
            Eq(string.Join(",", AlgoHost.HandwritingCommands.Order()), string.Join(",", host.Allowed.Order()), "it sends only the handwriting commands");
            True(vm.Algo is null || vm.Algo.Profile != "handwriting", "the first service is not the handwriting one");

            // ---- Tk's defaults
            True(Need414a<CheckBox>(page, HandwritingNames.Guides).IsChecked == true && Need414a<CheckBox>(page, HandwritingNames.Steady).IsChecked == true,
                "四線格 and 防手抖 on");
            True(board.Engine == "glyphsense" && board.Mode == "single" && board.Scope == "auto", "GlyphSense, 單字, 全部字形");
            foreach (string n in new[] { HandwritingNames.Live, HandwritingNames.V799, HandwritingNames.V7910, HandwritingNames.Gs01, HandwritingNames.Imitated, HandwritingNames.Memory, HandwritingNames.Handfont })
                True(Need414a<CheckBox>(page, n).IsChecked == true, n + " on by default");
            Eq(14, board.FontSize, "插入字級 14");
            Eq(Zh414b("edit.hw.count.empty"), Need414a<TextBlock>(page, HandwritingNames.Count).Text, "the empty stroke count");
            Eq(Zh414b("edit.hw.recognize"), (string?)Need414a<Button>(page, HandwritingNames.Recognize).Content, "辨識手寫筆跡");
            Eq(HandwritingOps.BoardWidth + "x" + HandwritingOps.BoardHeight,
                $"{Need414a<Control>(page, HandwritingNames.Pad).Bounds.Width:0}x{Need414a<Control>(page, HandwritingNames.Pad).Bounds.Height:0}", "the 760 x 245 pad");

            // ---- real strokes, undo / redo / clear (live updates off so the status stays put)
            Check414b(window, page, HandwritingNames.Live, false);
            var pad = Need414a<Control>(page, HandwritingNames.Pad);
            Stroke(window, pad, Enumerable.Range(0, 20).Select(i => new Point(300 + i * 4, 60 + i * 6)).ToList());
            Stroke(window, pad, Enumerable.Range(0, 20).Select(i => new Point(290 + i * 6, 120)).ToList());
            Eq(2, board.Pad.Strokes.Count, "two strokes on the pad");
            Eq(string.Format(Zh414b("edit.hw.count"), 2), Need414a<TextBlock>(page, HandwritingNames.Count).Text, "the stroke count");
            Eq(Zh414b("edit.hw.status.ink_changed"), board.Status, "a stroke invalidates (Tk _invalidate_results)");
            True(board.Pad.Strokes[0].All(p => p.X is >= 0 and <= 1 && p.Y is >= 0 and <= 1), "points in board fractions");
            MouseClick(window, Need414a<Button>(page, HandwritingNames.Undo));
            Eq(1, board.Pad.Strokes.Count, "↶ 復原一筆");
            MouseClick(window, Need414a<Button>(page, HandwritingNames.Redo));
            Eq(2, board.Pad.Strokes.Count, "↷ 重做一筆");
            Type414b(page, HandwritingNames.Entry, "x");
            Stroke(window, pad, Enumerable.Range(0, 10).Select(i => new Point(500, 50 + i * 10)).ToList());
            Eq("", board.Entry, "a new stroke clears the entry that belonged to the old ink");
            MouseClick(window, Need414a<Button>(page, HandwritingNames.Clear));
            Eq(0, board.Pad.Strokes.Count, "清除書寫");

            // ---- load test ink, recognise in the background: the Tk board's answer
            var seven = Case414b(reference, "seven");
            nextInk = Capture414b(vm, reference, "seven");
            MouseClick(window, Need414a<Button>(page, HandwritingNames.Load));
            Pump(() => board.Pad.Strokes.Count == (seven["strokes"] as JsonArray)!.Count, 30);
            Eq(Zh414b("edit.hw.status.loaded"), board.Status, "loaded (same board size: not rebased)");
            MouseClick(window, Need414a<Button>(page, HandwritingNames.Recognize));
            double slice = WaitRecognized414b(board);
            Measurements["t124_recognize_max_slice_s"] = Math.Round(slice, 3);
            True(slice < 0.1, $"the UI stays responsive while recognising (longest slice {slice:0.000} s < 0.1 s)");
            var display = (seven["display"] as JsonArray)!.Select(v => (string)v!).ToList();
            Eq(string.Join("\n", display), string.Join("\n", board.Candidates.Select(c => c.Display)), "candidates = the Tk board's list");
            Eq((string)seven["status"]!, board.Status, "status = the Tk board's");
            var list = Need414a<ListBox>(page, HandwritingNames.Candidates);
            Eq(display.Count, list.ItemCount, "the list shows every candidate");
            list.SelectedIndex = 0;
            Pump(() => true);
            string first = (string)(seven["values"] as JsonArray)![0]!;
            Eq(first, board.Entry, "a candidate fills the entry (Tk _select_candidate)");

            // ---- 確認 as plain text: Tk's text object, one undo step, the board closes, one glyph remembered
            Check414b(window, page, HandwritingNames.Handfont, false);
            MouseClick(window, Need414a<Button>(page, HandwritingNames.Confirm));
            Pump(() => page.Board is null, 60);
            var added = e.Document.Objects.Skip(objects0).ToList();
            Eq(1, added.Count, "one object inserted");
            var text = added[0];
            var (tw, th) = EditViewModel.HandwritingTextBox(first, 14);
            True(text.Kind == "text" && text.Text == first && text.FontSize == 14 && text.FontFamily == "Microsoft JhengHei" && text.TextColor == "#000000"
                 && string.IsNullOrEmpty(text.Background) && Math.Abs(text.X - .5) < 1e-12 && Math.Abs(text.Y - .5) < 1e-12
                 && Math.Abs(text.W - tw) < 1e-12 && Math.Abs(text.H - th) < 1e-12, "the text object of Tk insert_confirmed");
            Eq(text.Id, e.SelectedIds.SingleOrDefault(), "it is selected");
            var hw = new HandwritingOps(host);
            Eq(1, hw.Status().Glyphs, "確認 one character with memory on remembers its ink (Tk confirm)");
            True(e.Document.Undo(), "undo");
            Eq(objects0, e.Document.Objects.Count, "one undo step removes it");

            // ---- 以我的標準字體插入: Tk's handwriting ink, one group
            var font = (reference["font"] as JsonArray)!.First(f => ((string)f!["missing"]!).Length == 0
                && (double)f["page"]![0]! == 850 && (double)f["page"]![1]! == 1100)!;
            board = OpenBoard414b(window, page);
            True(Need414a<CheckBox>(page, HandwritingNames.Handfont).IsChecked == false, "the handfont choice was saved and is read again");
            Check414b(window, page, HandwritingNames.Handfont, true);
            Type414b(page, HandwritingNames.Entry, (string)font["text"]!);
            board.FontSize = (int)font["size"]!;
            Pump(() => true);
            MouseClick(window, Need414a<Button>(page, HandwritingNames.Confirm));
            Pump(() => page.Board is null, 60);
            var ink = e.Document.Objects.Skip(objects0).ToList();
            var tkStrokes = (font["strokes"] as JsonArray)!;
            var size = page.Canvas.PictureSize;
            Eq($"{(double)font["page"]![0]!}x{(double)font["page"]![1]!}", $"{(double)size.Width}x{(double)size.Height}", "the reference used this page's picture size");
            Eq(tkStrokes.Count, ink.Count, "one ink object per handwriting stroke");
            True(ink.All(o => o.Kind == "ink" && o.InkGroupId is { Length: > 0 } && o.InkGroupId == ink[0].InkGroupId), "all in one new group");
            for (int i = 0; i < ink.Count; i++)
            {
                var s = tkStrokes[i]!;
                // Tk appends the raw box and clamps it (Annotation.clamped: w, h within .006 .. 1.5) whenever it draws;
                // Leaf's document clamps on add (S4.3a), so the stored box is Tk's drawn box.
                True(Math.Abs((double)s["x"]! - ink[i].X) < 1e-9 && Math.Abs(Math.Clamp((double)s["w"]!, .006, 1.5) - ink[i].W) < 1e-9
                    && Math.Abs(Math.Clamp((double)s["h"]!, .006, 1.5) - ink[i].H) < 1e-9, "stroke " + i + ": Tk's (drawn) box");
                Eq((s["points"] as JsonArray)!.Count, ink[i].Points!.Count, "stroke " + i + ": Tk's points");
            }
            Eq(Math.Max(.8, Math.Min(3.0, (int)font["size"]! / 14.0)), ink[0].StrokeWidth, "Tk's stroke width");
            True(e.Document.Undo(), "undo the handwriting ink");
            Eq(objects0, e.Document.Objects.Count, "one undo step");

            // ---- 取消 changes nothing
            board = OpenBoard414b(window, page);
            Stroke(window, Need414a<Control>(page, HandwritingNames.Pad), Enumerable.Range(0, 10).Select(i => new Point(200 + i * 8, 100)).ToList());
            Type414b(page, HandwritingNames.Entry, "取消");
            bool couldUndo = e.Document.CanUndo;
            int glyphs = hw.Status().Glyphs;
            MouseClick(window, Need414a<Button>(page, HandwritingNames.Cancel));
            Pump(() => page.Board is null, 10);
            Eq(objects0, e.Document.Objects.Count, "取消 inserts nothing");
            Eq(couldUndo, e.Document.CanUndo, "取消 adds no undo step");
            Eq(glyphs, hw.Status().Glyphs, "取消 saves nothing");

            // ---- 校正並記憶 (no PDF change), 清除本機筆跡記憶 asks first
            board = OpenBoard414b(window, page);
            Check414b(window, page, HandwritingNames.Live, false);
            nextInk = Capture414b(vm, reference, "seven");
            MouseClick(window, Need414a<Button>(page, HandwritingNames.Load));
            Pump(() => board.Pad.Strokes.Count > 0, 30);
            Type414b(page, HandwritingNames.Entry, "7");
            MouseClick(window, Need414a<Button>(page, HandwritingNames.Remember));
            Pump(() => board.Status == string.Format(Zh414b("edit.hw.status.glyph_saved"), "7"), 30);
            Eq(glyphs + 1, hw.Status().Glyphs, "校正並記憶 remembers the glyph");
            Eq(objects0, e.Document.Objects.Count, "校正並記憶 does not touch the document");
            Eq(DataFolders.Name, string.Join(",", Directory.GetFileSystemEntries(userData).Select(Path.GetFileName)), "the memory is only in the named folder");
            MouseClick(window, Need414a<Button>(page, HandwritingNames.MemoryClear));
            Eq(Zh414b("edit.hw.ask.clear"), Answer414b(window, page, yes: false), "清除 asks first");
            Eq(glyphs + 1, hw.Status().Glyphs, "否 keeps the memory");
            MouseClick(window, Need414a<Button>(page, HandwritingNames.MemoryClear));
            Answer414b(window, page, yes: true);
            Pump(() => hw.Status().Glyphs == 0, 30);
            Eq(string.Format(Zh414b("edit.hw.note.cleared"), glyphs + 1), Need414a<TextBlock>(page, HandwritingNames.MemoryNote).Text, "the cleared note");

            // ---- 校正並記憶 with memory off: Tk's notice
            Check414b(window, page, HandwritingNames.Memory, false);
            MouseClick(window, Need414a<Button>(page, HandwritingNames.Remember));
            Eq(Zh414b("edit.hw.ask.memory_off"), Answer414b(window, page, yes: false), "memory off: Tk's notice");
            Check414b(window, page, HandwritingNames.Memory, true);
            MouseClick(window, Need414a<Button>(page, HandwritingNames.Cancel));
            Pump(() => page.Board is null, 10);

            // ---- English, 1024 wide
            vm.SetLanguage(ShellText.En);
            Pump(() => true);
            page = (EditPage)view.CurrentPage!;
            window.Width = 1024;
            Pump(() => true);
            board = OpenBoard414b(window, page);
            Eq(En414b("edit.hw.recognize"), (string?)Need414a<Button>(page, HandwritingNames.Recognize).Content, "English 辨識");
            foreach (string n in new[] { HandwritingNames.Confirm, HandwritingNames.Remember, HandwritingNames.Cancel, HandwritingNames.Predict })
            {
                var b = Need414a<Button>(page, n);
                var p = b.TranslatePoint(new Point(b.Bounds.Width, b.Bounds.Height), window)!.Value;
                True(p.X <= window.Bounds.Width + 0.5 && p.Y <= window.Bounds.Height + 0.5, n + " fits a 1024-wide window");
            }
            MouseClick(window, Need414a<Button>(page, HandwritingNames.Cancel));
            Pump(() => page.Board is null, 10);
        }
        finally { Close(window, vm); }
    }

    // ------------------------------------------------------------------ T125
    /// <summary>T125 (spec 4): a marquee over the reference page's text, 局部 OCR 辨識 (in the background, Tk's text for the
    /// same box and preset), the text dialog with 遮蓋 on, a text object on the region; 取消辨識 drops the result; a
    /// too-small region reports Tk's reason; the automatic formula proposes Tk's guess for the reference fraction and
    /// replaces the strokes only after 確認公式; the picture file is unchanged.</summary>
    private static void T125RegionAndFormula()
    {
        var reference = Ref414b();
        if (!(bool)reference["tesseract"]!) throw new InvalidOperationException("BLOCKED_DEPENDENCY: Tesseract is not installed (not a pass)");
        string folder = NewDir("s414b-t125-page");
        string picture = Path.Combine(folder, "page.png");
        File.Copy(Path.Combine(_dir414b, "fixture", "page.png"), picture);
        string before = Sha414b(picture);
        var latin = (reference["region"] as JsonArray)!.First(r => (string)r!["name"]! == "latin")!;
        var (window, vm, view, page) = Open414b("s414b-t125", NewDir("s414b-t125-user"), folder: folder, ocrPreset: (string)latin["preset"]!,
            firstService: true);
        try
        {
            var e = page.ViewModel;
            int objects0 = e.Document.Objects.Count;

            // ---- the marquee with the real mouse records the area
            e.MarqueeMode = true;
            Pump(() => true);
            PressMove414a(window, page.Canvas, [(.2, .1), (.3, .15), (.45, .2)]);
            Release414a(window, page.Canvas, (.45, .2));
            True(e.MarqueeArea is { } area && Math.Abs(area.Left - .2) < .01 && Math.Abs(area.Bottom - .2) < .01, "the marquee drag is the region");
            page.RefreshSmartInkMenus();
            True(Item414a(page, RegionNames.Header) is { IsVisible: true, IsEnabled: false } h
                 && (string?)h.Header == string.Format(Zh414b("edit.region.header"), e.SelectedIds.Count, 0), "the region header (Tk)");
            True(Item414a(page, RegionNames.Text) is { IsVisible: true } && Item414a(page, RegionNames.Ocr) is { IsVisible: true }, "建立可編輯文字 and 局部 OCR shown");

            // ---- the reference box exactly (the same region as Tk's case), then 局部 OCR
            var b = (latin["box"] as JsonArray)!;
            double x = (double)b[0]!, y = (double)b[1]!, w = (double)b[2]!, hh = (double)b[3]!;
            e.SelectInRect(x - w / 2, y - hh / 2, x + w / 2, y + hh / 2);
            ClickItem414a(page, RegionNames.Ocr);
            True(page.RegionBusy && Find413b<Control>(page, RegionNames.Busy) is not null, "局部 OCR runs in the background with 取消辨識");
            Pump(() => page.TextDialogFrame.IsVisible, 120);
            var entry = page.TextDialogFrame.GetVisualDescendants().OfType<TextBox>().First(t => t.AcceptsReturn);
            Eq((string)latin["text"]!, entry.Text, "the text dialog has Tk's OCR text for the box");
            var cover = page.TextDialogFrame.GetVisualDescendants().OfType<CheckBox>().First();
            True(cover.IsChecked == true, "遮蓋原有文字 on for a region (Tk: cover=bool(ocr_info))");
            page.TextDialogFrame.GetVisualDescendants().OfType<Button>().First(bt => bt.Name == "EditTextApply").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => !page.TextDialogFrame.IsVisible, 10);
            var t = e.Document.Objects.Skip(objects0).Single();
            True(t.Kind == "text" && t.Text == (string)latin["text"]! && Math.Abs(t.X - x) < 1e-12 && Math.Abs(t.Y - y) < 1e-12
                 && Math.Abs(t.W - w) < 1e-12 && Math.Abs(t.H - hh) < 1e-12 && t.Background == "#FFFFFF", "a covered text object on the region");
            True(e.MarqueeArea is null, "the marquee is cleared (Tk _annot_clear_marquee)");
            True(e.Document.Undo(), "undo");

            // ---- 取消辨識 drops the result
            e.SelectInRect(x - w / 2, y - hh / 2, x + w / 2, y + hh / 2);
            ClickItem414a(page, RegionNames.Ocr);
            MouseClick(window, Need414a<Button>(page, RegionNames.BusyCancel));
            var settle = Stopwatch.StartNew();
            Pump(() => settle.Elapsed.TotalSeconds > 8);
            True(!page.TextDialogFrame.IsVisible && !page.RegionBusy, "cancelled: no text dialog");
            Eq(objects0, e.Document.Objects.Count, "cancelled: nothing added");

            // ---- a region too narrow for Tk's 5-pixel crop
            e.SelectInRect(.5, .4, .502, .6);
            ClickItem414a(page, RegionNames.Ocr);
            Pump(() => Find413b<Control>(page, RegionNames.Failed) is not null, 60);
            True((Find413b<TextBlock>(page, RegionNames.FailedText)?.Text ?? "").Contains(Zh414b("edit.region.code.REGION_TOO_SMALL")), "Tk's 框選範圍太小");
            MouseClick(window, Need414a<Button>(page, RegionNames.FailedClose));
            e.MarqueeMode = false;
            Pump(() => true);

            // ---- the automatic formula on the reference fraction
            var fraction = (reference["formula"] as JsonArray)!.First(f => (string)f!["name"]! == "fraction-1-2")!;
            string uid = e.CurrentPage!.Uid;
            var strokes = (fraction["strokes"] as JsonArray)!.Select((s, i) => new PageObject("f" + i, uid, "ink",
                X: (double)s!["x"]!, Y: (double)s["y"]!, W: (double)s["w"]!, H: (double)s["h"]!, StrokeWidth: (double)s["stroke_width"]!,
                Stroke: "#202b3d", Brush: "pen",
                Points: (s["points"] as JsonArray)!.Select(p => new ObjectPoint((double)p![0]!, (double)p[1]!)).ToList())).ToList();
            e.Document.AddObjects(strokes);
            e.SelectObjects(strokes.Select(s => s.Id).ToList());
            ClickItem414a(page, FormulaAutoNames.MenuItem);
            Pump(() => Find413b<Control>(page, SmartInkNames.FormulaDialog) is not null, 10);
            True(!Need414a<RadioButton>(page, FormulaAutoNames.Ai).IsEnabled && Need414a<RadioButton>(page, FormulaAutoNames.Legacy).IsChecked == true,
                "AI engine grey (D186), 舊版 Tesseract chosen");
            string guess = (string)fraction["guess"]!;
            Pump(() => Need414a<TextBox>(page, SmartInkNames.FormulaEntry).Text == guess, 120);
            Eq(string.Format(Zh414b("edit.formula.auto.proposal"), guess), Need414a<TextBlock>(page, FormulaAutoNames.Status).Text, "the proposal status (Tk)");
            Eq(objects0 + strokes.Count, e.Document.Objects.Count, "the strokes stay until 確認公式");
            Type414b(page, SmartInkNames.FormulaEntry, "9/9");
            ClickInView414b(window, Need414a<Button>(page, FormulaAutoNames.Retry));
            Pump(() => Need414a<Button>(page, FormulaAutoNames.Retry).IsEnabled && Need414a<TextBlock>(page, FormulaAutoNames.Status).Text
                == string.Format(Zh414b("edit.formula.auto.kept"), guess), 120);
            Eq("9/9", Need414a<TextBox>(page, SmartInkNames.FormulaEntry).Text, "a retry keeps the user's edit");
            ClickInView414b(window, Need414a<Button>(page, FormulaAutoNames.Take));
            Eq(guess, Need414a<TextBox>(page, SmartInkNames.FormulaEntry).Text, "採用最新候選");
            ClickInView414b(window, Need414a<Button>(page, SmartInkNames.FormulaConfirm));
            Pump(() => Find413b<Control>(page, SmartInkNames.FormulaDialog) is null, 10);
            var formula = e.Document.Objects.Skip(objects0).Single();
            True(formula.Kind == "formula" && formula.Text == guess, "the strokes became Tk's formula");
            Eq(before, Sha414b(picture), "the page picture is unchanged");
        }
        finally { Close(window, vm); }
    }

    // ------------------------------------------------------------------ T126
    /// <summary>T126 (spec 4, D184, D190): the memory switch and the board choices are written in the Tk files (the Tk
    /// classes read them back), and the board shows them again; the component card's GlyphSense 設定 opens the board in
    /// ③; the second service is separate from the first (1.5 GiB, its own profile).</summary>
    private static void T126HandwritingSettings()
    {
        string userData = NewDir("s414b-t126-user");
        string tk = NewDir("s414b-t126-tk");
        var (window, vm, view, page) = Open414b("s414b-t126", userData, tkData: tk);
        try
        {
            var board = OpenBoard414b(window, page);
            string data = Path.Combine(userData, DataFolders.Name);
            Check414b(window, page, HandwritingNames.Memory, false);
            Pump(() => File.Exists(Path.Combine(data, "glyphsense_v79_settings.json")), 20);
            Pump(() => Need414a<TextBlock>(page, HandwritingNames.MemoryNote).Text == Zh414b("edit.hw.note.off"), 10);
            var mem = JsonNode.Parse(File.ReadAllText(Path.Combine(data, "glyphsense_v79_settings.json"), Encoding.UTF8))!;
            True((bool?)mem["local_memory"] == false && (bool?)mem["community_upload"] == false, "GlyphMemory.set_enabled's file (local_memory false)");
            Eq(string.Format(Zh414b("edit.hw.note.off")), Need414a<TextBlock>(page, HandwritingNames.MemoryNote).Text, "the note says off");
            Check414b(window, page, HandwritingNames.Steady, false);
            Check414b(window, page, HandwritingNames.Handfont, false);
            Pump(() => File.Exists(Path.Combine(data, "glyphsense_board_settings.json"))
                       && File.ReadAllText(Path.Combine(data, "glyphsense_board_settings.json")).Contains("handfont_insert"), 20);
            var ui = JsonNode.Parse(File.ReadAllText(Path.Combine(data, "glyphsense_board_settings.json"), Encoding.UTF8))!;
            True((bool?)ui["steady_input"] == false && (bool?)ui["handfont_insert"] == false, "the board's own settings file (Tk _save_ui_setting)");
            var status = new HandwritingOps(vm.HandwritingHost!).Status();
            True(!status.Enabled && !status.SteadyInput && !status.HandfontInsert, "the Tk classes read the three choices back");
            MouseClick(window, Need414a<Button>(page, HandwritingNames.Cancel));
            Pump(() => page.Board is null, 10);
            board = OpenBoard414b(window, page);
            True(Need414a<CheckBox>(page, HandwritingNames.Memory).IsChecked == false && Need414a<CheckBox>(page, HandwritingNames.Steady).IsChecked == false
                 && Need414a<CheckBox>(page, HandwritingNames.Handfont).IsChecked == false, "the board shows the saved choices");
            Check414b(window, page, HandwritingNames.Memory, true);
            Pump(() => new HandwritingOps(vm.HandwritingHost!).Status().Enabled, 20);
            // the note is set when the save's continuation runs on the UI thread (Tk: synchronously after set_enabled)
            Pump(() => Need414a<TextBlock>(page, HandwritingNames.MemoryNote).Text == Zh414b("edit.hw.note.on"), 10);
            Eq(Zh414b("edit.hw.note.on"), Need414a<TextBlock>(page, HandwritingNames.MemoryNote).Text, "the note says on");
            MouseClick(window, Need414a<Button>(page, HandwritingNames.Cancel));
            Pump(() => page.Board is null, 10);

            // ---- the second service is its own process with its own limits
            var hwHost = vm.HandwritingHost!;
            Eq(AlgoHost.HandwritingProfile, hwHost.Profile, "profile");
            True(!hwHost.Allowed.Contains("ocr") && !AlgoHost.Commands.Contains("handwriting"), "neither service sends the other's commands");

            // ---- the component card's GlyphSense 設定 opens the board in ③
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => Find413b<Control>(view.CurrentPage!, ComponentNames.Card) is not null, 10);
            var card = Find413b<Control>(view.CurrentPage!, ComponentNames.Card)!;
            var row = card.GetVisualDescendants().OfType<Control>().First(c => c.Name == ComponentNames.RowPrefix + "glyphsense");
            var set = row.GetVisualDescendants().OfType<Button>().First(c => c.Name == ComponentNames.Set);
            True(set.IsEffectivelyEnabled, "GlyphSense 設定 is enabled (D190)");
            // S6.83k: the settings page is longer (程式碼顏色), so the button is scrolled to first, as a person would
            set.BringIntoView();
            Pump(() => true);
            MouseClick(window, set);
            Pump(() => view.CurrentPage is EditPage { Board: { Ready: true } }, 240);
            page = (EditPage)view.CurrentPage!;
            True(Find413b<Control>(page, HandwritingNames.MemoryClear) is not null, "the board with the memory switch and clear");
            MouseClick(window, Need414a<Button>(page, HandwritingNames.Cancel));
            Pump(() => page.Board is null, 10);
        }
        finally { Close(window, vm); }
    }
}
