using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using DuplexScanPDF.Notes.UI;

namespace DuplexScanPDF.Notes.Desktop;

internal static class Program
{
    /// <summary>
    /// DuplexScanPDF notes centre (desktop). Options:
    ///   --smoke &lt;seconds&gt; &lt;result.json&gt;   open, load, measure the longest UI-thread gap, close (spike B / N1 timing).
    ///   --scenario pdf-import                  (with --smoke) also open 匯入 PDF, wait for every check and thumbnail,
    ///                                          turn the PDF whose name starts with "講義33" into a new note, wait for the rescan.
    ///   --scenario graph                       (with --smoke) open 關係圖 on all notes, zoom and move while the layout
    ///                                          settles, switch to the 2-layer local graph, filter orphans, back to all.
    ///   --scenario link-edit                   (with --smoke) N3: open a note, 編輯文字, type [[ (time until the list shows),
    ///                                          type part of a title, Enter, save, wait for the rescan and the reopened page.
    ///   --scenario rename-sync                 (with --smoke) N3: open the note whose title starts with "中心筆記", change the
    ///                                          title, 一起改 for every note linking to it, wait until all are written.
    ///   --scenario canvas                      (with --smoke) N5: open the board (500 cards, 800 lines, 50 PDF pages), zoom
    ///                                          and move while the PDF pages are drawn, box select 200 cards, move them, save.
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        var env = NotesEnvironment.Default();
        App.Environment = env;
        // S4.10 R5 (D140 A): the shell's theme / animation / label choices, read only
        App.ShellSettings = DuplexScanPDF.Dsp.ShellSettings.Default();
        App.ReducedMotion = AnimationsOff;
        try
        {
            var builder = BuildAvaloniaApp();
            int smoke = Array.IndexOf(args, "--smoke");
            if (smoke >= 0 && smoke + 2 < args.Length)
            {
                int sc = Array.IndexOf(args, "--scenario");
                string scenario = sc >= 0 && sc + 1 < args.Length ? args[sc + 1] : "open";
                if (scenario is not ("open" or "pdf-import" or "graph" or "link-edit" or "rename-sync" or "canvas")) { Console.Error.WriteLine("unknown scenario: " + scenario); return 2; }
                return Smoke(builder, double.Parse(args[smoke + 1], System.Globalization.CultureInfo.InvariantCulture), args[smoke + 2], scenario);
            }
            return builder.StartWithClassicDesktopLifetime(args);
        }
        finally { env.Engine.Dispose(); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint param, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] out bool value, uint winIni);

    /// <summary>Windows' "animation effects" switch (SPI_GETCLIENTAREAANIMATION) is off, as in the shell.</summary>
    private static bool AnimationsOff() =>
        OperatingSystem.IsWindows() && SystemParametersInfo(0x1042, 0, out bool on, 0) && !on;

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();

    /// <summary>Starts the real window, ticks a 16 ms timer on the UI thread and records the longest gap between
    /// ticks while the notes load (GUI pause, CLAUDE.md rule 6), then closes and writes JSON.</summary>
    private static int Smoke(AppBuilder builder, double seconds, string resultPath, string scenario)
    {
        var started = System.Diagnostics.Stopwatch.StartNew();
        double firstFrame = -1, maxGap = 0, last = -1;
        int ticks = 0, entries = -1;
        var pdf = new PdfScenario(() => started.Elapsed.TotalSeconds);
        var graph = new GraphScenario();
        var edit = new EditScenario(scenario == "rename-sync");
        var board = new CanvasScenario();
        builder.AfterSetup(_ =>
        {
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Background, (_, _) =>
            {
                double now = started.Elapsed.TotalSeconds;
                if (firstFrame < 0) firstFrame = now;
                if (last >= 0) maxGap = Math.Max(maxGap, now - last);
                last = now;
                ticks++;
                if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow.Content: UI.Views.MainView { DataContext: UI.ViewModels.AllNotesViewModel main } })
                    entries = main.Entries.Count;   // which notes the window really loaded (smoke checks it)
                if (scenario == "pdf-import") pdf.Step(now);
                if (scenario == "graph") graph.Step(now);
                if (scenario is "link-edit" or "rename-sync") edit.Step(now);
                if (scenario == "canvas") board.Step(now);
                double? doneAt = scenario switch { "pdf-import" => pdf.Done, "graph" => graph.Done, "link-edit" or "rename-sync" => edit.Done, "canvas" => board.Done, _ => null };
                bool finished = scenario == "open" ? now > seconds : now > seconds || doneAt is { } done && now > done + 0.5;
                if (finished && Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d)
                    d.Shutdown();
            });
            timer.Start();
        });
        int code = builder.StartWithClassicDesktopLifetime([]);
        File.WriteAllText(resultPath, System.Text.Json.JsonSerializer.Serialize(new
        {
            avalonia = typeof(AppBuilder).Assembly.GetName().Version?.ToString(),
            first_tick_s = Math.Round(firstFrame, 3), max_ui_gap_s = Math.Round(maxGap, 3), ticks, seconds, scenario, entries,
            pdf_import = scenario == "pdf-import" ? pdf.Result() : null,
            graph = scenario == "graph" ? graph.Result() : null,
            edit = scenario is "link-edit" or "rename-sync" ? edit.Result() : null,
            canvas = scenario == "canvas" ? board.Result() : null,
        }));
        return code;
    }

    /// <summary>N3 smoke, stepped from the timer tick (UI thread) like the others. link-edit: open a note, edit mode,
    /// type [[ in the first page box, time until the list is on screen, type a title part, Enter, save, wait for the
    /// rescan. rename-sync: rename the "中心筆記" note and update every note linking to it (一起改).</summary>
    private sealed class EditScenario(bool rename)
    {
        private UI.ViewModels.AllNotesViewModel? _vm;
        private UI.ViewModels.NoteDetailViewModel? _d;
        private UI.Controls.WikiLinkTextBox? _box;
        private int _stage, _rows = -1, _written = -1, _suggestions = -1;
        private double _start = -1, _typed = -1, _listShown = -1, _saveStart = -1, _saved = -1;
        private string _error = "", _title = "", _newTitle = "";
        public double? Done { get; private set; }

        private static Avalonia.Controls.Window? Window =>
            (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

        public void Step(double now)
        {
            if (Done is not null) return;
            try
            {
                switch (_stage)
                {
                    case 0:
                        if (now < 1.0) return;
                        if (Window?.Content is not UI.Views.MainView { DataContext: UI.ViewModels.AllNotesViewModel vm }) return;
                        if (vm.IsLoading || vm.Entries.Count == 0) return;
                        _vm = vm;
                        var card = rename ? vm.VisibleCards.FirstOrDefault(c => c.Title.StartsWith("中心筆記", StringComparison.Ordinal)) // file text (D144)
                                          : vm.VisibleCards.FirstOrDefault(c => c.Entry.IsVerifiedNote);
                        if (card is null) throw new InvalidOperationException("no note to open");
                        _title = card.Title;
                        _start = now;
                        vm.OpenCardCommand.Execute(card);
                        _stage = 1;
                        return;
                    case 1:
                        if (_vm!.Detail is not { CanEdit: true } d) return;
                        _d = d;
                        d.EditCommand.Execute(null);
                        _stage = 2;
                        return;
                    case 2:
                        if (_d!.IsEditLoading || _d.EditPages.Count == 0) return;
                        if (rename)
                        {
                            _newTitle = "中心筆記 " + Guid.NewGuid().ToString("N")[..6]; // file text (D144)
                            _d.EditTitle = _newTitle;
                            _saveStart = now;
                            _d.SaveCommand.Execute(null);
                            _stage = 10;
                            return;
                        }
                        _box = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(Window!).OfType<UI.Controls.WikiLinkTextBox>().FirstOrDefault();
                        if (_box is null) return;
                        _typed = now;
                        _box.Text = (_box.Text ?? "") + "\n另見 [["; // file text (D144)
                        _box.CaretIndex = _box.Text.Length;
                        _stage = 3;
                        return;
                    case 3:   // the list must be on screen (laid out and visible), not only open in the view model
                        var page = _d!.EditPages[0];
                        if (!page.IsCompletionOpen) return;
                        var list = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(Window!)
                            .OfType<Avalonia.Controls.Button>().Where(b => b.DataContext is UI.ViewModels.CompletionItem && b.IsEffectivelyVisible && b.Bounds.Height > 0);
                        if (!list.Any()) return;
                        _listShown = now - _typed;
                        _box!.Text += "筆記 00"; // file text (D144)
                        _box.CaretIndex = _box.Text.Length;
                        _stage = 4;
                        return;
                    case 4:
                        var p = _d!.EditPages[0];
                        if (!p.IsCompletionOpen || p.Selected is null) return;
                        _suggestions = p.Suggestions.Count;
                        p.Accept(p.Selected);
                        _saveStart = now;
                        _d.SaveCommand.Execute(null);
                        _stage = 5;
                        return;
                    case 5:
                        if (_vm!.LastSave is null || _vm.Detail is not { Loading: false } r || r == _d || r.Title != _title) return;
                        _written = _vm.LastSave.Written;
                        _saved = now - _saveStart;
                        if (!_vm.LastSave.Completed) throw new InvalidOperationException("save not completed");
                        Done = now;
                        return;
                    case 10:
                        if (_d!.Rename is not { } dialog) { if (_d.HasEditMessage && !_d.IsSaving) throw new InvalidOperationException(_d.EditMessage); return; }
                        _rows = dialog.Rows.Count;
                        dialog.AllCommand.Execute(null);
                        _stage = 11;
                        return;
                    case 11:
                        if (_d!.Rename is not { IsDone: true } done) return;
                        _written = _vm!.LastSave?.Written ?? -1;
                        _saved = now - _saveStart;
                        if (_vm.LastSave is not { Completed: true }) throw new InvalidOperationException("rename not completed: " + string.Join(" / ", done.ResultLines.Take(3)));
                        done.CloseCommand.Execute(null);
                        _stage = 12;
                        return;
                    case 12:
                        if (_vm!.Detail is not { Loading: false } reopened || reopened == _d || reopened.Title != _newTitle) return;
                        Done = now;
                        return;
                }
            }
            catch (Exception ex) { _error = ex.GetType().Name + ": " + ex.Message; Done = now; }
        }

        public object Result() => new
        {
            ok = _error.Length == 0 && Done is not null && _stage is 5 or 12,
            error = _error,
            note = _title,
            new_title = _newTitle,
            bracket_to_list_shown_s = Math.Round(_listShown, 3),
            suggestions = _suggestions,
            rename_rows = _rows,
            written = _written,
            save_and_rescan_s = Math.Round(_saved, 3),
            total_s = Done is { } d && _start >= 0 ? Math.Round(d - _start, 3) : -1,
        };
    }

    /// <summary>N4 smoke: steps run from the timer tick (UI thread) so the gap measurement keeps running while
    /// the graph is built and laid out, the picture is zoomed and moved, and the modes / filters change.</summary>
    /// <summary>N5 smoke, stepped from the timer tick (UI thread): open the only board, zoom / move 60 times while the
    /// PDF pages are drawn in the background, fit, box select the first 8 rows (200 cards), move them (one undo step,
    /// the same call a drag ends with), save in the background.</summary>
    private sealed class CanvasScenario
    {
        private UI.ViewModels.AllNotesViewModel? _vm;
        private Task<UI.ViewModels.CanvasViewModel?>? _open;
        private UI.ViewModels.CanvasViewModel? _c;
        private UI.Controls.CanvasSurface? _surface;
        private Task<bool>? _save;
        private int _stage, _moves, _selected = -1;
        private double _opened = -1, _shown = -1, _pictures = -1, _saveStarted = -1, _moveS = -1;
        private string _error = "";
        public double? Done { get; private set; }

        public void Step(double now)
        {
            if (Done is not null) return;
            try
            {
                switch (_stage)
                {
                    case 0:
                        if (now < 1.0) return;
                        if (Avalonia.Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow.Content: UI.Views.MainView { DataContext: UI.ViewModels.AllNotesViewModel vm } }) return;
                        if (vm.IsLoading || vm.Entries.Count == 0) return;
                        var entry = vm.Entries.FirstOrDefault(e => e.Kind == ".tncanvas");
                        if (entry is null) { _error = "no board in the notes folder"; Done = now; return; }
                        _vm = vm;
                        _opened = now;
                        _open = vm.OpenBoardAsync(entry);
                        _stage = 1;
                        return;
                    case 1:
                        if (!_open!.IsCompleted) return;
                        _c = _open.Result;
                        if (_c is null) { _error = "board did not open: " + _vm!.StatusText; Done = now; return; }
                        _shown = now - _opened;
                        _stage = 2;
                        return;
                    case 2:   // zoom and move while the PDF pages arrive
                        _surface ??= Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(
                                ((IClassicDesktopStyleApplicationLifetime)Avalonia.Application.Current!.ApplicationLifetime!).MainWindow!)
                            .OfType<UI.Controls.CanvasSurface>().FirstOrDefault(x => x.IsEffectivelyVisible);
                        if (_surface is null) return;
                        _surface.ZoomBy(_moves % 2 == 0 ? 1.12 : 1 / 1.1);
                        _surface.PanBy(9, -6);
                        _moves++;
                        if (_c!.PicturesDone >= 50 && _pictures < 0) _pictures = now - _opened;
                        if (_moves < 60 || _pictures < 0 && now - _opened < 40) return;
                        _surface.FitAll();
                        _stage = 3;
                        return;
                    case 3:
                        _c!.SelectRect(-10, -10, 25 * 340, 8 * 360 - 20);
                        _selected = _c.Selected.Count;
                        var t0 = System.Diagnostics.Stopwatch.StartNew();
                        _c.MoveSelected(30, 20);
                        _moveS = t0.Elapsed.TotalSeconds;
                        _stage = 4;
                        return;
                    case 4:
                        _saveStarted = now;
                        _save = _c!.SaveAsync();
                        _stage = 5;
                        return;
                    case 5:
                        if (!_save!.IsCompleted) return;
                        if (!_save.Result) _error = "save failed: " + _c!.StatusText;
                        Done = now;
                        return;
                }
            }
            catch (Exception ex) { _error = ex.GetType().Name + ": " + ex.Message; Done = now; }
        }

        public object Result() => new
        {
            ok = _error.Length == 0 && Done is not null && _stage == 5 && _save is { IsCompletedSuccessfully: true, Result: true },
            error = _error,
            nodes = _c?.Session.Document.Nodes.Count ?? -1,
            edges = _c?.Session.Document.Edges.Count ?? -1,
            pdf_pictures = _c?.PicturesDone ?? -1,
            pdf_problems = _c?.Info.Values.Count(i => i.Problem.Length > 0 && i.Title.Contains(".pdf", StringComparison.Ordinal)) ?? -1,
            selected = _selected,
            moves = _moves,
            board_shown_s = Math.Round(_shown, 3),
            pdf_pictures_s = Math.Round(_pictures, 3),
            move_200_s = Math.Round(_moveS, 3),
            save_s = Done is { } d && _saveStarted >= 0 ? Math.Round(d - _saveStarted, 3) : -1,
            total_s = Done is { } e && _opened >= 0 ? Math.Round(e - _opened, 3) : -1,
        };
    }

    private sealed class GraphScenario
    {
        private UI.ViewModels.GraphViewModel? _g;
        private UI.Controls.GraphSurface? _surface;
        private UI.ViewModels.AllNotesViewModel? _notes;
        private UI.Views.GraphView? _view;
        private Guid _hovered;
        private (double, double, double) _camera;
        private double _hoverAt = -1, _cardS = -1, _openS = -1, _backS = -1, _clickAt = -1, _backAt = -1;
        private bool _cameraKept, _cardShown, _opened2;
        private int _stage, _moves, _allNodes = -1, _localNodes = -1, _orphanNodes = -1;
        private double _opened = -1, _firstPicture = -1, _settled = -1;
        private string _error = "";
        public double? Done { get; private set; }

        private bool Settled => _g is { IsBusy: false, Scene.Final: true };

        public void Step(double now)
        {
            if (Done is not null) return;
            try
            {
                switch (_stage)
                {
                    case 0:
                        if (now < 1.0) return;
                        if (Avalonia.Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow.Content: UI.Views.MainView { DataContext: UI.ViewModels.AllNotesViewModel vm } }) return;
                        if (vm.IsLoading || vm.Entries.Count == 0) return;
                        _opened = now;
                        _notes = vm;
                        _g = vm.OpenGraph();
                        _stage = 1;
                        return;
                    case 1:   // move the picture while it settles
                        if (_g!.Scene is null) return;
                        if (_firstPicture < 0) _firstPicture = now - _opened;
                        _surface ??= Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(
                                ((IClassicDesktopStyleApplicationLifetime)Avalonia.Application.Current!.ApplicationLifetime!).MainWindow!)
                            .OfType<UI.Controls.GraphSurface>().FirstOrDefault(x => x.IsEffectivelyVisible);
                        if (_surface is not null) { _surface.ZoomBy(_moves % 2 == 0 ? 1.15 : 1 / 1.1); _surface.PanBy(6, -4); _moves++; }
                        if (!Settled) return;
                        _settled = now - _opened;
                        _allNodes = _g.Scene!.Nodes.Length;
                        _g.Select(_g.Scene.Nodes[0].Id);
                        _g.ShowLocalCommand.Execute("2");
                        _stage = 2;
                        return;
                    case 2:
                        if (!Settled) return;
                        _localNodes = _g!.Scene!.Nodes.Length;
                        _g.ShowAllCommand.Execute(null);
                        _g.OrphansOnly = true;
                        _stage = 3;
                        return;
                    case 3:
                        if (!Settled) return;
                        _orphanNodes = _g!.Scene!.Nodes.Length;
                        _g.OrphansOnly = false;
                        _stage = 4;
                        return;
                    case 4:   // S6.83j J10 A: rest on a note → its card
                        if (!Settled) return;
                        if (_surface is null) return;
                        _view = Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<UI.Views.GraphView>(_surface);
                        var mid = new Avalonia.Point(_surface.Bounds.Width / 2, _surface.Bounds.Height / 2);
                        _hovered = _g!.Scene!.Nodes.Select(n => n.Id).Where(id => _surface.ScreenPointOf(id) is not null)
                            .OrderBy(id => Avalonia.Point.Distance(_surface.ScreenPointOf(id)!.Value, mid)).First();
                        _surface.SetHover(_hovered);
                        _hoverAt = now;
                        _stage = 5;
                        return;
                    case 5:
                        if (_view?.HoverCard is not { IsVisible: true })
                        {
                            if (now - _hoverAt > 5) { _error = "no card"; Done = now; }
                            return;
                        }
                        _cardShown = true;
                        _cardS = now - _hoverAt;
                        _camera = _surface!.Camera;
                        _clickAt = now;
                        _g!.Activate(_hovered);          // what one click on the note does (I7 A)
                        _stage = 6;
                        return;
                    case 6:
                        if (_notes!.Detail is not { Loading: false } d || d.Entry.DocumentId != _hovered)
                        {
                            if (now - _clickAt > 10) { _error = "the note did not open"; Done = now; }
                            return;
                        }
                        _opened2 = true;
                        _openS = now - _clickAt;
                        _backAt = now;
                        _notes.CloseDetail();          // 返回 (J9 A)
                        _stage = 7;
                        return;
                    case 7:
                        if (!_notes!.IsGraphOpen || !ReferenceEquals(_notes.Graph, _g)) { if (now - _backAt > 5) { _error = "not back in the graph"; Done = now; } return; }
                        _backS = now - _backAt;
                        _cameraKept = _surface!.Camera == _camera;
                        if (!_cameraKept) _error = "zoom or place changed after going back";
                        Done = now;
                        return;
                }
            }
            catch (Exception ex) { _error = ex.GetType().Name + ": " + ex.Message; Done = now; }
        }

        public object Result() => new
        {
            ok = _error.Length == 0 && Done is not null && _stage == 7,
            hover_card = _cardShown, hover_card_s = Math.Round(_cardS, 3),
            click_opened = _opened2, click_open_s = Math.Round(_openS, 3),
            back_camera_kept = _cameraKept, back_s = Math.Round(_backS, 3),
            error = _error,
            all_nodes = _allNodes, local_nodes = _localNodes, orphan_nodes = _orphanNodes,
            limit_text = _g?.LimitText ?? "",
            first_picture_s = Math.Round(_firstPicture, 3),
            layout_settled_s = Math.Round(_settled, 3),
            moves_while_settling = _moves,
            total_s = Done is { } d && _opened >= 0 ? Math.Round(d - _opened, 3) : -1,
        };
    }

    /// <summary>N2 smoke: driven from the timer tick (UI thread), one step at a time, so the gap measurement keeps
    /// running while the list, the engine checks, the thumbnails, the import and the rescan happen.</summary>
    private sealed class PdfScenario(Func<double> clock)
    {
        private UI.ViewModels.AllNotesViewModel? _vm;
        private UI.ViewModels.PdfImportViewModel? _import;
        private double _opened = -1, _listShown = -1, _checked = -1, _importStarted = -1;
        private string _error = "";
        private Pdf.PdfNoteResult? _result;
        public double? Done { get; private set; }

        public void Step(double now)
        {
            if (Done is not null) return;
            try
            {
                if (_vm is null)
                {
                    if (now < 1.0) return;   // let the grid open first (that part is the "open" scenario)
                    if (Avalonia.Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow.Content: UI.Views.MainView { DataContext: UI.ViewModels.AllNotesViewModel vm } }) return;
                    if (vm.IsLoading) return;
                    _vm = vm;
                    vm.ImportCompleted += r => { _result = r; Done = Elapsed(); };
                    _opened = now;
                    _import = vm.OpenImport();
                    _import.ListShown += () => _listShown = Elapsed();
                    return;
                }
                if (_import is null || _importStarted >= 0) return;
                if (_listShown < 0 || _import.IsListing || _import.Rows.Any(r => r.IsChecking)) return;
                _checked = now;
                var row = _import.Rows.FirstOrDefault(r => r.CanSelect && r.Name.StartsWith("講義33", StringComparison.Ordinal)); // file text (D144)
                if (row is null) { _error = "no selectable smoke PDF"; Done = now; return; }
                _import.Selected = row;
                _importStarted = now;
                _import.ImportCommand.Execute(null);
            }
            catch (Exception ex) { _error = ex.GetType().Name + ": " + ex.Message; Done = now; }
        }

        private double Elapsed() => clock();

        public object Result() => new
        {
            ok = _error.Length == 0 && _result is { Ok: true },
            error = _error.Length > 0 ? _error : _result is { Ok: false } r ? r.Code + " " + r.Message : "",
            rows = _import?.Rows.Count ?? 0,
            refused = _import?.Rows.Count(r => r.HasReason) ?? 0,
            thumbnails = _import?.Rows.Count(r => r.HasThumbnail) ?? 0,
            list_text_shown_s = _listShown < 0 || _opened < 0 ? -1 : Math.Round(_listShown - _opened, 3),
            checks_done_s = _checked < 0 ? -1 : Math.Round(_checked - _opened, 3),
            import_and_rescan_s = Done is { } d && _importStarted >= 0 && _result is not null ? Math.Round(d - _importStarted, 3) : -1,
            pages = _result?.Pages ?? 0,
            entries_after = _vm?.Entries.Count ?? 0,
        };
    }
}
