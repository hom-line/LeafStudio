using System.Globalization;
using System.Text;
using Avalonia.Threading;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.UI.ViewModels;

namespace DuplexScanPDF.Shell.UI.Edit;

/// <summary>handwriting_core.HandwritingPad: board strokes in fractions of the board (0..1), at most 256 strokes of at
/// most 5000 points; a move closer than .001 to the last point is dropped. Written by Claude (a line-by-line port).</summary>
public sealed class HandwritingPad
{
    public const int MaxStrokes = 256, MaxPointsPerStroke = 5000;
    private readonly List<List<(double X, double Y)>> _strokes = [];
    private readonly List<List<(double X, double Y)>> _redo = [];
    private List<(double X, double Y)> _active = [];

    public IReadOnlyList<IReadOnlyList<(double X, double Y)>> Strokes => _strokes;
    public IReadOnlyList<(double X, double Y)> Active => _active;
    public bool IsActive => _active.Count > 0;

    private static (double, double) Clamp(double x, double y) => (Math.Max(0.0, Math.Min(1.0, x)), Math.Max(0.0, Math.Min(1.0, y)));

    /// <summary>Starts a stroke (an unfinished one is finished first). Throws InvalidOperationException
    /// ("edit.hw.too_many") at 256 strokes.</summary>
    public void Start(double x, double y)
    {
        if (_active.Count > 0) Finish();
        if (_strokes.Count >= MaxStrokes) throw new InvalidOperationException("edit.hw.too_many");
        _active = [Clamp(x, y)];
    }

    public bool Move(double x, double y)
    {
        if (_active.Count == 0 || _active.Count >= MaxPointsPerStroke) return false;
        var pt = Clamp(x, y);
        var old = _active[^1];
        if (double.Hypot(pt.Item1 - old.X, pt.Item2 - old.Y) < .001) return false;
        _active.Add(pt);
        return true;
    }

    public bool Finish()
    {
        if (_active.Count == 0) return false;
        _strokes.Add([.. _active]);
        _active = [];
        _redo.Clear();
        return true;
    }

    public bool Undo()
    {
        if (_active.Count > 0) { _active = []; return true; }
        if (_strokes.Count == 0) return false;
        _redo.Add(_strokes[^1]);
        _strokes.RemoveAt(_strokes.Count - 1);
        return true;
    }

    public bool Redo()
    {
        if (_active.Count > 0 || _redo.Count == 0) return false;
        _strokes.Add(_redo[^1]);
        _redo.RemoveAt(_redo.Count - 1);
        return true;
    }

    public void Clear() { _strokes.Clear(); _redo.Clear(); _active = []; }

    /// <summary>Replaces the strokes (載入測試筆跡: Tk sets pad.strokes after clear()).</summary>
    public void Load(IReadOnlyList<IReadOnlyList<(double X, double Y)>> strokes)
    {
        Clear();
        foreach (var s in strokes) _strokes.Add([.. s]);
    }

    public IReadOnlyList<IReadOnlyList<(double X, double Y)>> Snapshot() =>
        _strokes.Where(s => s.Count > 0).Select(s => (IReadOnlyList<(double X, double Y)>)s.ToList()).ToList();
}

/// <summary>One of Tk's message boxes or askstring inside the board (HandwritingNames.Ask). <see cref="Title"/> and
/// <see cref="Message"/> are already in the screen language.</summary>
public sealed record BoardQuestion(BoardQuestionKind Kind, string Title, string Message);

public enum BoardQuestionKind { Notice, YesNo, Input }

/// <summary>S4.14b: the handwriting board (handwriting_dialog.HandwritingDialog with legacy_engines=False, D190 A), its
/// state and actions. Contract by Claude; bodies are the implementing branch's (Codex), Tk's behaviour line by line:
/// the members say which Tk method each one is. The service calls (HandwritingOps) run off the UI thread; every
/// property changes on the UI thread. Nothing is sent or saved before 辨識 / 校正並記憶 / 確認 / the memory controls
/// (spec 2.2).
/// <para>Revisions, as Tk: a new, undone, redone, cleared or loaded stroke raises the ink revision and clears the
/// candidates and the entry (status "edit.hw.status.ink_changed"); changing guides, steady, scope, V7.9.9 / V7.9.10 /
/// GS-0.1 / GS-0.4 clears the candidates and the entry (a mode change does nothing at once, as Tk)
/// (_invalidate_results(ink_changed=False) + _reset_entry) and schedules a live update; changing the engine clears the
/// candidates only. A recognition result whose request is not the latest is dropped (status "edit.hw.status.stale").
/// Typing in the entry binds the text to the current ink revision (_entry_edited); a candidate does the same.</para></summary>
public sealed class HandwritingBoardViewModel : ViewModelBase, IDisposable
{
    /// <summary><paramref name="service"/>: the started second service (D192), or an AlgoException with its code;
    /// <paramref name="insert"/>: the host's insert_confirmed (EditViewModel.InsertHandwriting bound to the page shown
    /// when the board opened): (text, font size, the handwriting ink or null for plain text) → inserted;
    /// <paramref name="pageSize"/>: the page picture's pixels as shown (Tk _annot_page_dimensions), for
    /// handwriting-font.</summary>
    public HandwritingBoardViewModel(Func<string, string> text, Func<bool> english,
        Func<CancellationToken, Task<HandwritingOps>> service, Func<string, int, HwFont?, bool> insert,
        Func<(double Width, double Height)> pageSize)
    {
        _text = text;
        _english = english;
        _startService = service;
        _insert = insert;
        _pageSize = pageSize;
        _status = _text("edit.hw.status.initial");
        _memoryNote = _text("edit.hw.memory_note");
        _liveTimer.Tick += OnLiveTick;
    }

    private readonly Func<string, string> _text;
    private readonly Func<bool> _english;
    private readonly Func<CancellationToken, Task<HandwritingOps>> _startService;
    private readonly Func<string, int, HwFont?, bool> _insert;
    private readonly Func<(double Width, double Height)> _pageSize;
    private readonly DispatcherTimer _liveTimer = new();
    private readonly CancellationTokenSource _lifetime = new();
    private HandwritingOps? _ops;
    private Task? _opening;
    private Task _pendingSettings = Task.CompletedTask;
    private bool _closed, _busy, _drawn, _confirming, _pageChanged;
    private bool _guides = true, _steady = true, _live = true, _v799 = true, _v7910 = true;
    private bool _gs01 = true, _imitated = true, _memory = true, _handfont = true;
    private string _engine = "glyphsense", _mode = "single", _scope = "auto", _entry = "";
    private string _status, _memoryNote;
    private int _selectedCandidate = -1, _fontSize = 14;
    private long _inkRevision, _requestId;
    private long? _entryRevision;
    private (long Revision, string? Token) _lineAnalysis;
    private IReadOnlyList<HwCandidate> _candidates = [];

    internal event Action? PadChanged;

    public const int BoardWidth = HandwritingOps.BoardWidth, BoardHeight = HandwritingOps.BoardHeight;
    /// <summary>插入字級 values (Tk's Combobox).</summary>
    public static readonly IReadOnlyList<int> FontSizes = [10, 12, 14, 16, 18, 20, 24];
    /// <summary>辨識方式 keys, Tk's _engine_keys order without the legacy engines.</summary>
    public static readonly IReadOnlyList<string> Engines = ["glyphsense", "manual"];
    /// <summary>The status line's limit (dialog_layout.STATUS_MAX_CHARS).</summary>
    public const int StatusMaxChars = 118;

    /// <summary>dialog_layout.short_status: whitespace runs become one space; longer than 118 characters: the first 117,
    /// trailing ｜ , ， ; ； trimmed, plus "…（詳細）". Tk shortens the already translated status and keeps this
    /// Chinese suffix in English too; Leaf does the same.</summary>
    public static string ShortStatus(string text)
    {
        string t = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (t.Length <= StatusMaxChars) return t;
        return t[..(StatusMaxChars - 1)].TrimEnd('｜', ',', '，', ';', '；') + "…（詳細）";
    }

    public HandwritingPad Pad { get; } = new();

    // ---- state shown on the board
    /// <summary>True once the service answered (OpenAsync); 辨識 and the memory controls wait for it.</summary>
    public bool Ready => !_closed && _ops is not null;
    /// <summary>A recognition runs (Tk _busy): 辨識 is disabled.</summary>
    public bool Busy => _busy;
    /// <summary>"0 筆（按下滑鼠開始書寫）" before the first draw, then "{n} 筆（可逐筆復原／重做）" (Tk _draw).</summary>
    public string CountText => _drawn ? Format(_text("edit.hw.count"), Pad.Strokes.Count) : _text("edit.hw.count.empty");
    /// <summary>The full status (Tk status_var, in the screen language) and its two-line form (ShortStatus).</summary>
    public string Status => _status;
    public string StatusShort => ShortStatus(Status);
    /// <summary>The memory note (Tk memory_note).</summary>
    public string MemoryNote => _memoryNote;
    /// <summary>The candidates of the latest recognition (empty after any invalidation).</summary>
    public IReadOnlyList<HwCandidate> Candidates => _candidates;
    /// <summary>辨識手寫筆跡 enabled: Ready, engine glyphsense, not Busy (Tk _show_engine_status).</summary>
    public bool CanRecognize => Ready && Engine == "glyphsense" && !Busy;

    // ---- options (two-way with the board's controls)
    /// <summary>四線格 (default on): drawn on the pad (handwriting_dialog.GUIDES) and sent as Guides.</summary>
    public bool Guides
    {
        get => _guides;
        set
        {
            if (!Set(ref _guides, value)) return;
            RedrawPad();
            ConditionsChanged();
        }
    }
    /// <summary>防手抖: from handwriting-memory status (steady_input, default on); a change is saved (setting
    /// steady_input) and invalidates as Tk _steady_changed.</summary>
    public bool Steady
    {
        get => _steady;
        set
        {
            if (!Set(ref _steady, value)) return;
            SavePreference(ops => ops.SaveSetting("steady_input", value));
            ConditionsChanged();
        }
    }
    /// <summary>"glyphsense" (default) or "manual" (Tk _engine_changed: candidates cleared; manual: status
    /// "edit.hw.status.manual"; glyphsense: "edit.hw.status.ready").</summary>
    public string Engine
    {
        get => _engine;
        set
        {
            if (!Engines.Contains(value) || !Set(ref _engine, value)) return;
            Invalidate(false);
            Raise(nameof(CanRecognize));
            ShowEngineStatus();
        }
    }
    /// <summary>HwOptions.Modes ("single" default); the live delay is 400 ms for single, else 1100 ms.</summary>
    public string Mode { get => _mode; set { if (HwOptions.Modes.Contains(value)) Set(ref _mode, value); } }
    /// <summary>HwOptions.Scopes ("auto" default); a change invalidates as Tk _scope_changed.</summary>
    public string Scope
    {
        get => _scope;
        set
        {
            if (HwOptions.Scopes.Contains(value) && Set(ref _scope, value)) ConditionsChanged();
        }
    }
    /// <summary>每筆結束後自動更新候選 (default on): after a stroke, an undo / redo, a load or an option change, a
    /// recognition starts after the live delay unless something else happens first (Tk _schedule_live; while busy it
    /// retries every 250 ms). Off cancels a pending one.</summary>
    public bool Live
    {
        get => _live;
        set
        {
            if (Set(ref _live, value)) ScheduleLive();
        }
    }
    /// <summary>V7.9.9, V7.9.10, GS-0.1, GS-0.4 (all default on), sent as V799 / V7910 / Gs01 / Imitated.</summary>
    public bool V799 { get => _v799; set { if (Set(ref _v799, value)) ConditionsChanged(); } }
    public bool V7910 { get => _v7910; set { if (Set(ref _v7910, value)) ConditionsChanged(); } }
    public bool Gs01 { get => _gs01; set { if (Set(ref _gs01, value)) ConditionsChanged(); } }
    public bool Imitated { get => _imitated; set { if (Set(ref _imitated, value)) ConditionsChanged(); } }
    /// <summary>本機記憶已確認的字形: from handwriting-memory status; a change calls SetEnabled (Tk
    /// _save_memory_preference: note "edit.hw.note.on" / "edit.hw.note.off", failure "edit.hw.note.save_failed").</summary>
    public bool Memory
    {
        get => _memory;
        set
        {
            if (Set(ref _memory, value))
                SavePreference(ops => ops.SetEnabled(value), value ? "on" : "off");
        }
    }
    /// <summary>The entry text (Tk text_var). Setting it from the board binds it to the ink revision (_entry_edited).</summary>
    public string Entry
    {
        get => _entry;
        set
        {
            _entryRevision = string.IsNullOrWhiteSpace(value) ? null : _inkRevision;
            Set(ref _entry, value);
        }
    }
    /// <summary>The selected candidate: copies its Text into <see cref="Entry"/> (Tk _select_candidate).</summary>
    public int SelectedCandidate
    {
        get => _selectedCandidate;
        set
        {
            if (!Set(ref _selectedCandidate, value)) return;
            if (value >= 0 && value < Candidates.Count) Entry = Candidates[value].Text;
        }
    }
    /// <summary>插入字級 (14).</summary>
    public int FontSize { get => _fontSize; set => Set(ref _fontSize, FontSizes.Contains(value) ? value : 14); }
    /// <summary>以我的標準字體插入: from status (handfont_insert, default on); a change is saved (setting handfont_insert).</summary>
    public bool Handfont
    {
        get => _handfont;
        set
        {
            if (Set(ref _handfont, value)) SavePreference(ops => ops.SaveSetting("handfont_insert", value));
        }
    }

    /// <summary>Tk's message boxes: the page shows the strip and completes with null (否 / 關閉 / Esc), "" (是) or the
    /// typed text (Input). Set by the page; until then every question is answered null.</summary>
    public Func<BoardQuestion, Task<string?>> Ask { get; set; } = _ => Task.FromResult<string?>(null);
    /// <summary>Raised when the board should close (確認 inserted, 取消, Esc); the page hides it and disposes this.</summary>
    public event Action? Closed;

    // ---- actions
    /// <summary>Starts the service off the UI thread (status "edit.hw.starting"), then reads handwriting-memory status
    /// (Memory, Steady, Handfont) and Warm()s the bank in the background (Tk's _warm thread). On an AlgoException:
    /// status "edit.hw.service_failed" with the code; 辨識 stays disabled, typing and 確認 still work.</summary>
    public Task OpenAsync() => _opening ??= OpenCore();

    private async Task OpenCore()
    {
        if (_closed) return;
        SetStatus(_text("edit.hw.starting"));
        var cancel = _lifetime.Token;
        try
        {
            var (ops, settings) = await Task.Run(async () =>
            {
                var service = await _startService(cancel).ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
                return (service, service.Status());
            }, cancel);
            if (_closed) return;
            Set(ref _memory, settings.Enabled, nameof(Memory));
            Set(ref _steady, settings.SteadyInput, nameof(Steady));
            Set(ref _handfont, settings.HandfontInsert, nameof(Handfont));
            _ops = ops;
            Raise(nameof(Ready));
            Raise(nameof(CanRecognize));
            ShowEngineStatus();
            _ = Warm(ops, cancel);
            ScheduleLive();
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (AlgoException e)
        {
            SetStatus(Format(_text("edit.hw.service_failed"), e.Code));
        }
    }

    private static async Task Warm(HandwritingOps ops, CancellationToken cancel)
    {
        try { await Task.Run(() => ops.Warm(), cancel).ConfigureAwait(false); }
        catch (AlgoException) { }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    }

    /// <summary>Pointer on the pad in board fractions (Tk _press / _move / _release). Press invalidates the ink at once;
    /// release finishes the stroke, invalidates, schedules a live update. Press at 256 strokes: status
    /// "edit.hw.too_many", nothing drawn.</summary>
    public void Press(double x, double y)
    {
        if (_closed) return;
        try { Pad.Start(x, y); }
        catch (InvalidOperationException)
        {
            SetStatus(_text("edit.hw.too_many"));
            return;
        }
        InkChanged(schedule: false);
    }
    public bool Move(double x, double y)
    {
        if (_closed || !Pad.Move(x, y)) return false;
        PadChanged?.Invoke();
        return true;
    }
    public void Release(double x, double y)
    {
        if (_closed || !Pad.IsActive) return;
        Pad.Move(x, y);
        Pad.Finish();
        InkChanged();
    }
    /// <summary>↶ / ↷ / 清除書寫 (Tk undo / redo / clear; Ctrl+Z, Ctrl+Y).</summary>
    public void Undo() { if (!_closed && Pad.Undo()) InkChanged(); }
    public void Redo() { if (!_closed && Pad.Redo()) InkChanged(); }
    public void Clear()
    {
        if (_closed) return;
        Pad.Clear();
        InkChanged(schedule: false);
    }

    /// <summary>辨識手寫筆跡 (Tk recognize + _poll): manual: status "edit.hw.status.manual_recognize"; no ink:
    /// "edit.hw.status.no_ink"; else invalidates the old results, status "edit.hw.status.working", runs
    /// HandwritingOps.Recognize with the pad's Snapshot, the board size and the options off the UI thread, and on the
    /// UI thread (if still the latest request) shows the candidates and the reply's StatusLine (English:
    /// StatusLineEn); keeps the reply's LineToken with the ink revision for 校正並記憶 / 確認. A failure: status
    /// "edit.hw.status.failed" with the code. Completes when the result is shown or dropped.</summary>
    public async Task Recognize()
    {
        if (_closed || Busy) return;
        if (Engine == "manual")
        {
            StatusMessage("manual_recognize");
            return;
        }
        if (!Ready) return;
        var strokes = Pad.Snapshot();
        if (strokes.Count == 0)
        {
            StatusMessage("no_ink");
            return;
        }
        Invalidate(false);
        long request = _requestId;
        var options = new HwOptions(Mode, Scope, Memory, V799, V7910, Gs01, Imitated, Steady, Guides);
        SetBusy(true);
        StatusMessage("working");
        HwRecognition? reply = null;
        string? code = null;
        try
        {
            reply = await Call(ops => ops.Recognize(strokes, BoardWidth, BoardHeight, options));
        }
        catch (AlgoException e) { code = e.Code; }
        catch (OperationCanceledException) when (_closed) { }
        finally { SetBusy(false); }

        if (_closed) return;
        if (request != _requestId)
        {
            StatusMessage("stale");
            ScheduleLive();
        }
        else if (reply is not null)
        {
            _lineAnalysis = (_inkRevision, reply.LineToken);
            Set(ref _candidates, reply.Candidates, nameof(Candidates));
            SetStatus(_english() ? reply.StatusEn : reply.Status);
        }
        else if (code is not null)
        {
            StatusMessage("failed", code);
        }
    }

    /// <summary>校正並記憶（不插入 PDF） (Tk remember_only): memory off: notice "edit.hw.ask.memory_off"; more than one
    /// character: the entry must belong to this ink (else notice "edit.hw.ask.stale_label"), RememberPhrase with the line
    /// token when it is this ink's (else none) → note phrase_saved (+ phrase_learned), status phrase_learned /
    /// phrase_only; one character: no ink → notice "edit.hw.ask.no_ink", else RememberGlyph → status glyph_saved,
    /// note glyph_saved. Failures: status phrase_failed / glyph_failed with the code. Returns whether it saved.</summary>
    public async Task<bool> RememberOnly()
    {
        string label = Entry.Trim();
        if (!Memory)
        {
            await Question(BoardQuestionKind.Notice, "memory_off");
            return false;
        }
        bool phrase = RuneCount(label) > 1;
        if (phrase && _entryRevision != _inkRevision)
        {
            await Question(BoardQuestionKind.Notice, "stale_label");
            return false;
        }
        var strokes = Pad.Snapshot();
        if (!phrase && strokes.Count == 0)
        {
            await Question(BoardQuestionKind.Notice, "no_ink");
            return false;
        }
        try
        {
            if (phrase)
            {
                string? token = LineToken();
                var (saved, learned) = await Call(ops => ops.RememberPhrase(label, token, strokes));
                if (_closed || !saved) return false;
                SetNote(_text("edit.hw.note.phrase_saved") + (learned.Length == 0 ? "" :
                    Format(_text("edit.hw.note.phrase_learned"), RuneCount(learned), Prefix(learned, 30))));
                StatusMessage(learned.Length > 0 ? "phrase_learned" : "phrase_only");
            }
            else
            {
                bool saved = await Call(ops => ops.RememberGlyph(strokes, label));
                if (_closed || !saved) return false;
                StatusMessage("glyph_saved", label);
                NoteMessage("glyph_saved", label);
            }
            return true;
        }
        catch (AlgoException e)
        {
            StatusMessage(phrase ? "phrase_failed" : "glyph_failed", e.Code);
            return false;
        }
        catch (OperationCanceledException) when (_closed) { return false; }
    }

    /// <summary>確認插入可編輯文字 (Tk confirm): the checks and notices of Tk in order (mismatch, empty, more than 300);
    /// with Handfont: HandwritingOps.Font(text, size, pageSize) — a failure: notice "edit.hw.ask.handfont_failed" and
    /// plain text; missing characters: question "edit.hw.ask.missing" (否: back to the board, nothing inserted; 是:
    /// plain text). Then insert(text, size, ink or null); when it returns true: one character with memory on and ink:
    /// RememberGlyph; more than one with memory on: RememberPhrase (line token if this ink's); a memory failure sets
    /// note "edit.hw.note.insert_memory_failed"; then the board closes. Returns whether it inserted.</summary>
    public async Task<bool> Confirm()
    {
        if (_closed || _confirming) return false;
        _confirming = true;
        try { return await ConfirmCore(); }
        catch (OperationCanceledException) when (_closed) { return false; }
        finally { _confirming = false; }
    }

    private async Task<bool> ConfirmCore()
    {
        string value = Entry.Trim();
        int length = RuneCount(value);
        string? warning = value.Length > 0 && _entryRevision != _inkRevision ? "mismatch"
            : length == 0 ? "empty"
            : length > 300 ? "too_long" : null;
        if (warning is not null)
        {
            await Question(BoardQuestionKind.Notice, warning);
            return false;
        }

        int size = FontSize;
        long revision = _inkRevision;
        string? token = LineToken();
        HwFont? ink = null;
        if (Handfont)
        {
            var (width, height) = _pageSize();
            try
            {
                ink = await Call(ops => ops.Font(value, size, width, height));
            }
            catch (AlgoException e)
            {
                await Question(BoardQuestionKind.Notice, "handfont_failed", e.Code);
            }
            if (ink is { Missing.Length: > 0 })
            {
                if (await Question(BoardQuestionKind.YesNo, "missing", Prefix(ink.Missing, 40)) is null) return false;
                ink = null;
            }
        }
        if (_closed || revision != _inkRevision || value != Entry.Trim()) return false;
        if (!_insert(value, size, ink))
        {
            await Ask(new BoardQuestion(BoardQuestionKind.Notice, _text("edit.hw.page_changed.title"), _text("edit.hw.page_changed")));
            return false;
        }

        _liveTimer.Stop();
        var strokes = Pad.Snapshot();
        if (Memory && Ready && (length > 1 || strokes.Count > 0))
        {
            try
            {
                if (length > 1) await Call(ops => ops.RememberPhrase(value, token, strokes));
                else await Call(ops => ops.RememberGlyph(strokes, value));
            }
            catch (AlgoException e) { NoteMessage("insert_memory_failed", e.Code); }
            catch (OperationCanceledException) when (_closed) { }
        }
        Cancel();
        return true;
    }

    /// <summary>匯出測試筆跡… (Tk export_test_ink): no ink: notice "edit.hw.ask.export_empty", false. A label (the entry
    /// when it belongs to this ink) asks "edit.hw.ask.label" whether it is confirmed. Then <paramref name="pickPath"/>
    /// (the save picker, suggested name glyphsense_yyyyMMdd_HHmmss.json; null: cancelled, false) and
    /// HandwritingOps.ExportCapture. Status "edit.hw.status.exported"; failure: notice "edit.hw.ask.export_failed".</summary>
    public async Task<bool> ExportTestInk(Func<string, Task<string?>> pickPath)
    {
        var strokes = Pad.Snapshot();
        if (strokes.Count == 0)
        {
            await Question(BoardQuestionKind.Notice, "export_empty");
            return false;
        }
        string label = _entryRevision == _inkRevision ? Entry.Trim() : "";
        bool confirmed = label.Length > 0 && await Question(BoardQuestionKind.YesNo, "label", Prefix(label, 80)) is not null;
        if (_closed) return false;
        string? path = await pickPath("glyphsense_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".json");
        if (path is null || _closed) return false;
        try
        {
            await Call(ops =>
            {
                ops.ExportCapture(strokes, BoardWidth, BoardHeight, label, confirmed, path);
                return true;
            });
            StatusMessage("exported");
            return !_closed;
        }
        catch (Exception e) when (IsCaptureError(e))
        {
            await CaptureError("export_failed", e);
            return false;
        }
        catch (OperationCanceledException) when (_closed) { return false; }
    }

    /// <summary>載入測試筆跡… (Tk load_test_ink): HandwritingOps.ImportCapture(path) (already rebased to the board);
    /// failure: notice "edit.hw.ask.load_failed" with the code, false. The pad gets the strokes, the ink is invalidated,
    /// status loaded_rebased when Rebased else loaded, a live update is scheduled.</summary>
    public async Task<bool> LoadTestInk(string path)
    {
        try
        {
            var capture = await Call(ops => ops.ImportCapture(path));
            if (_closed) return false;
            Pad.Load(capture.Strokes);
            InkChanged(schedule: false);
            StatusMessage(capture.Rebased ? "loaded_rebased" : "loaded");
            ScheduleLive();
            return true;
        }
        catch (Exception e) when (IsCaptureError(e))
        {
            await CaptureError("load_failed", e);
            return false;
        }
        catch (OperationCanceledException) when (_closed) { return false; }
    }

    /// <summary>加入模仿字… (Tk _add_imitated_chars): input question "edit.hw.ask.imitate"; AddImitated; note from the
    /// reply's Ready / Own / None ("；"-joined, or imitated_nothing); failure note imitated_failed; live update.</summary>
    public async Task AddImitated()
    {
        string? input = await Question(BoardQuestionKind.Input, "imitate");
        if (string.IsNullOrEmpty(input) || _closed) return;
        try
        {
            var result = await Call(ops => ops.AddImitated(input));
            var parts = new List<string>();
            if (result.Ready.Length > 0) parts.Add(Format(_text("edit.hw.note.imitated_ready"), result.Ready));
            if (result.Own.Length > 0) parts.Add(Format(_text("edit.hw.note.imitated_own"), result.Own));
            if (result.None.Length > 0) parts.Add(Format(_text("edit.hw.note.imitated_none"), result.None));
            SetNote(parts.Count > 0 ? string.Join("；", parts) : _text("edit.hw.note.imitated_nothing"));
            ScheduleLive();
        }
        catch (AlgoException e) { NoteMessage("imitated_failed", e.Code); }
        catch (OperationCanceledException) when (_closed) { }
    }

    /// <summary>詞語預測… (Tk _show_phrase_predictions): empty entry: notice "edit.hw.ask.predict"; Predict(entry) (10);
    /// none: status predict_none and null; failure: status predict_failed and null. Else the list the page shows.</summary>
    public async Task<IReadOnlyList<string>?> Predictions()
    {
        string prefix = Entry.Trim();
        if (prefix.Length == 0)
        {
            await Question(BoardQuestionKind.Notice, "predict");
            return null;
        }
        try
        {
            var matches = await Call(ops => ops.Predict(prefix));
            if (_closed) return null;
            if (matches.Count > 0) return matches;
            StatusMessage("predict_none");
        }
        catch (AlgoException e) { StatusMessage("predict_failed", e.Code); }
        catch (OperationCanceledException) when (_closed) { }
        return null;
    }

    /// <summary>The phrase list's 選用詞句: the entry becomes the phrase (bound to the ink like typing).</summary>
    public void UsePhrase(string phrase) { if (!_closed) Entry = phrase; }

    /// <summary>The phrase list's 清除詞語記憶…: question "edit.hw.ask.phrases_clear"; ClearPhrases; status
    /// phrases_cleared. Returns whether it cleared.</summary>
    public async Task<bool> ClearPhrases()
    {
        if (await Question(BoardQuestionKind.YesNo, "phrases_clear") is null || _closed) return false;
        try
        {
            int count = await Call(ops => ops.ClearPhrases());
            StatusMessage("phrases_cleared", count);
            return !_closed;
        }
        catch (AlgoException e) { StatusMessage("predict_failed", e.Code); return false; }
        catch (OperationCanceledException) when (_closed) { return false; }
    }

    /// <summary>清除本機筆跡記憶… (Tk _clear_glyph_memory): question "edit.hw.ask.clear" (否: nothing happens);
    /// HandwritingOps.Clear (the glyphs, my characters and confirmed templates) → note cleared with the count;
    /// failure note clear_failed.</summary>
    public async Task<bool> ClearMemory()
    {
        if (await Question(BoardQuestionKind.YesNo, "clear") is null || _closed) return false;
        try
        {
            int count = await Call(ops => ops.Clear());
            NoteMessage("cleared", count);
            return !_closed;
        }
        catch (AlgoException e) { NoteMessage("clear_failed", e.Code); return false; }
        catch (OperationCanceledException) when (_closed) { return false; }
    }

    /// <summary>取消（不修改 PDF） / Esc / the close icon (Tk _close): drops any running result, cancels the live update,
    /// clears the pad, raises Closed. Nothing is inserted or saved.</summary>
    public void Cancel()
    {
        if (_closed) return;
        Dispose();
        Closed?.Invoke();
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _requestId++;
        _liveTimer.Stop();
        _liveTimer.Tick -= OnLiveTick;
        _lifetime.Cancel();
        _lifetime.Dispose();
        Pad.Clear();
        _ops = null;
    }

    private async Task<T> Call<T>(Func<HandwritingOps, T> action)
    {
        if (_closed) throw new OperationCanceledException();
        var ops = _ops ?? throw new AlgoException("ALGO_NOT_RUNNING");
        var cancel = _lifetime.Token;
        await _pendingSettings;
        return await Task.Run(() => action(ops), cancel);
    }

    private void SavePreference(Func<HandwritingOps, bool> save, string? note = null)
    {
        if (!Ready) return;
        _pendingSettings = SavePreferenceAsync(_pendingSettings, _ops!, save, note);
    }

    private async Task SavePreferenceAsync(Task previous, HandwritingOps ops, Func<HandwritingOps, bool> save, string? note)
    {
        await previous;
        try
        {
            await Task.Run(() => save(ops));
            if (note is not null) NoteMessage(note);
        }
        catch (AlgoException e) { NoteMessage("save_failed", e.Code); }
    }

    private void ShowEngineStatus()
    {
        if (!Busy && (Engine == "manual" || Ready)) StatusMessage(Engine == "manual" ? "manual" : "ready");
    }

    private void SetBusy(bool value)
    {
        if (_closed) { _busy = value; return; }
        if (Set(ref _busy, value, nameof(Busy))) Raise(nameof(CanRecognize));
    }

    private void SetStatus(string value)
    {
        if (!_closed && Set(ref _status, value, nameof(Status))) Raise(nameof(StatusShort));
    }

    private void SetNote(string value)
    {
        if (!_closed) Set(ref _memoryNote, value, nameof(MemoryNote));
    }

    private void StatusMessage(string key, params object[] args) => SetStatus(Format(_text("edit.hw.status." + key), args));
    private void NoteMessage(string key, params object[] args) => SetNote(Format(_text("edit.hw.note." + key), args));

    private Task<string?> Question(BoardQuestionKind kind, string key, params object[] args) =>
        _closed ? Task.FromResult<string?>(null) :
            Ask(new BoardQuestion(kind, _text("edit.hw.ask." + key + ".title"), Format(_text("edit.hw.ask." + key), args)));

    private static bool IsCaptureError(Exception e) => e is AlgoException or IOException or UnauthorizedAccessException or ArgumentException;

    private Task<string?> CaptureError(string key, Exception error) =>
        _closed ? Task.FromResult<string?>(null) :
            Ask(new BoardQuestion(BoardQuestionKind.Notice, _text("edit.hw.ask." + key),
                error is AlgoException e ? e.Code : "CAPTURE_FILE_ERROR"));

    private static int RuneCount(string value) => value.EnumerateRunes().Count();
    private static string Prefix(string value, int length) =>
        string.Concat(value.EnumerateRunes().Take(length).Select(r => r.ToString()));

    private string? LineToken() =>
        Engine == "glyphsense" && _entryRevision == _inkRevision && _lineAnalysis.Revision == _inkRevision
            ? _lineAnalysis.Token : null;

    private void Invalidate(bool inkChanged)
    {
        _liveTimer.Stop();
        _requestId++;
        Set(ref _selectedCandidate, -1, nameof(SelectedCandidate));
        Set(ref _candidates, Array.Empty<HwCandidate>(), nameof(Candidates));
        if (inkChanged)
        {
            _inkRevision++;
            Entry = "";
            StatusMessage("ink_changed");
        }
        else if (Busy)
        {
            StatusMessage("conditions");
        }
    }

    private void ConditionsChanged()
    {
        Invalidate(false);
        Entry = "";
        ScheduleLive();
    }

    private void RedrawPad()
    {
        _drawn = true;
        Raise(nameof(CountText));
        PadChanged?.Invoke();
    }

    private void InkChanged(bool schedule = true)
    {
        Invalidate(true);
        RedrawPad();
        if (schedule) ScheduleLive();
    }

    internal void StopLiveForPageChange()
    {
        _pageChanged = true;
        _liveTimer.Stop();
        _requestId++;
    }

    private bool LiveEligible => Ready && !_pageChanged && Live && Engine == "glyphsense" && Pad.Strokes.Count > 0;

    private void ScheduleLive()
    {
        _liveTimer.Stop();
        if (!LiveEligible) return;
        _liveTimer.Interval = TimeSpan.FromMilliseconds(Mode == "single" ? 400 : 1100);
        _liveTimer.Start();
    }

    private async void OnLiveTick(object? sender, EventArgs e)
    {
        _liveTimer.Stop();
        if (!LiveEligible) return;
        if (Busy)
        {
            _liveTimer.Interval = TimeSpan.FromMilliseconds(250);
            _liveTimer.Start();
            return;
        }
        await Recognize();
    }

    internal static string Format(string template, params object[] args) => string.Format(CultureInfo.InvariantCulture, template, args);
}
