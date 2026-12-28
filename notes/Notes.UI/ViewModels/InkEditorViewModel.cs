using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Ink;
using DuplexScanPDF.Notes.UI.Preview;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>One row of the page list (頁面管理).</summary>
public sealed record InkPageItem(int Index, string Text);

/// <summary>S4.6a + S4.6b1: 編輯手寫 in the notes centre (D207 A: the note page switches to handwriting). test_notes'
/// tools: 原子筆、鋼筆、螢光筆、鉛筆（簡化）, the colour list, 筆粗 1–15, 不透明度 10–100 %, 整筆擦除, 局部擦除 (擦除尺寸
/// 5–50), 統一框選 (move, eight handles, rotation handle, ±15°, 群組筆跡, 解除群組, 複製, 貼上, 刪除, 智慧吸附), 頁面管理
/// (新增、複製、刪除、上移、下移、拖曳排序、重新命名、紙張), 復原, 重做, 縮放 45–150 %, 儲存. Each pen remembers its own
/// colour, width and opacity. S4.6b2: 長按圖形校準, shape handles, 文字框 ＋, 頁面打字, 圖片 ＋ (InkEditorViewModel.Content).
/// (test_notes PenPresets, kept in the notes centre's own folder). Reading, saving and
/// drawing the page backgrounds run off the UI thread.</summary>
public sealed partial class InkEditorViewModel : NotesViewModelBase
{
    /// <summary>test_notes PenColorPicker (Tag = colour, the name is the text key ink.color.*).</summary>
    public static readonly IReadOnlyList<(string Key, string Hex)> Colors =
    [
        ("blue", "#1976D2"), ("black", "#202124"), ("red", "#E53935"), ("green", "#2E7D32"),
        ("purple", "#7B1FA2"), ("yellow", "#FBC02D"), ("bluegrey", "#607D8B"),
    ];

    public const double MinWidth = 1, MaxWidth = 15, MinOpacity = .1, MaxOpacity = 1, MinEraser = 5, MaxEraser = 50, MinZoom = .45, MaxZoom = 1.5;

    private readonly NotesEnvironment _env;
    private readonly ThumbnailCache _thumbs;
    private readonly Func<Guid, string, NoteWriteResult?, Task> _reopen;
    private readonly Dictionary<string, PenPreset> _presets;
    private readonly Dictionary<string, PagePreviewModel> _backgrounds = [];
    private readonly Dictionary<string, Bitmap?> _pictures = new(StringComparer.Ordinal);
    private readonly HashSet<string> _picturesLoading = new(StringComparer.Ordinal);
    private InkEditSession? _session;
    private NoteWriteResult? _lastSave;
    private int _page;
    private string _tool = "pen", _style = "ballpoint", _message = "", _problem = "", _renameText = "";
    private double _eraser = 12, _zoom = .75;
    private bool _loading = true, _saving, _askingToLeave, _gesture, _snap = true, _askingDeletePage, _renaming;
    private string? _problemKey;
    private UiText? _messageText;
    private List<Guid> _selection = [];
    private List<NoteElement> _clipboard = [];
    private int _pasteSequence;

    public InkEditorViewModel(NoteIndexEntry entry, NotesEnvironment env, ThumbnailCache thumbs, int page, string language,
        Func<Guid, string, NoteWriteResult?, Task> reopen)
    {
        Language = language;
        Entry = entry;
        _env = env;
        _thumbs = thumbs;
        _reopen = reopen;
        _page = page;
        _presets = PenPresets.LoadOrDefaults(PresetsPath);
        bool Ready() => _session is not null && !_saving && !_gesture && !_exporting;
        PrevCommand = new RelayCommand(() => GoTo(_page - 1), () => _session is not null && _page > 0 && !_gesture);
        NextCommand = new RelayCommand(() => GoTo(_page + 1), () => _session is not null && _page < PageCount - 1 && !_gesture);
        UndoCommand = new RelayCommand(() => { CommitTyping(); EndTextEdit(); AfterUndo(_session?.Undo() ?? -1); }, () => _session?.CanUndo == true && !_saving && !_gesture);
        RedoCommand = new RelayCommand(() => { CommitTyping(); EndTextEdit(); AfterUndo(_session?.Redo() ?? -1); }, () => _session?.CanRedo == true && !_saving && !_gesture);
        SaveCommand = new RelayCommand(() => _ = SaveAsync(), Ready);
        DoneCommand = new RelayCommand(Done, () => !_saving && !_gesture);
        LeaveSaveCommand = new RelayCommand(() => _ = SaveAsync(leave: true), () => !_saving);
        LeaveDiscardCommand = new RelayCommand(() => _ = LeaveAsync());
        LeaveCancelCommand = new RelayCommand(() => AskingToLeave = false);
        ToolCommand = new RelayCommand(p => Tool = p as string ?? "pen");
        StyleCommand = new RelayCommand(p => { Style = p as string ?? "ballpoint"; Tool = "pen"; });
        ColorCommand = new RelayCommand(p => { if (p is string hex) Color = hex; });
        DeleteCommand = new RelayCommand(DeleteSelection, () => Ready() && _selection.Count > 0);
        CopyCommand = new RelayCommand(CopySelection, () => Ready() && _selection.Count > 0);
        PasteCommand = new RelayCommand(Paste, () => Ready() && _clipboard.Count > 0);
        RotateLeftCommand = new RelayCommand(() => RotateSelection(-15), () => Ready() && _selection.Count > 0);
        RotateRightCommand = new RelayCommand(() => RotateSelection(15), () => Ready() && _selection.Count > 0);
        GroupCommand = new RelayCommand(Group, Ready);
        UngroupCommand = new RelayCommand(Ungroup, Ready);
        AddPageCommand = new RelayCommand(AddPage, Ready);
        DuplicatePageCommand = new RelayCommand(DuplicatePage, Ready);
        DeletePageCommand = new RelayCommand(AskDeletePage, Ready);
        DeletePageYesCommand = new RelayCommand(DeletePage, () => !_saving);
        DeletePageNoCommand = new RelayCommand(() => AskingDeletePage = false);
        MoveUpCommand = new RelayCommand(() => MovePage(_page, _page - 1), () => Ready() && _page > 0);
        MoveDownCommand = new RelayCommand(() => MovePage(_page, _page + 1), () => Ready() && _page < PageCount - 1);
        RenameCommand = new RelayCommand(AskRename, Ready);
        RenameOkCommand = new RelayCommand(Rename, () => !_saving);
        RenameCancelCommand = new RelayCommand(() => Renaming = false);
        AddTextBoxCommand = new RelayCommand(AddTextBox, Ready);
        AddPictureCommand = new RelayCommand(() => _ = AddPictureAsync(), Ready);
        AddPdfTextCommand = new RelayCommand(AddPdfText, Ready);
        PdfHighlighterCommand = new RelayCommand(PdfHighlighter, Ready);
        ExportPdfCommand = new RelayCommand(AskExport, () => Ready() && !_exporting);
        ExportNativeCommand = new RelayCommand(() => _ = ExportAsync(native: true), () => !_exporting);
        ExportCompatibleCommand = new RelayCommand(() => _ = ExportAsync(native: false), () => !_exporting);
        ExportCancelCommand = new RelayCommand(() => AskingExport = false);
        ExchangeCommand = new RelayCommand(OpenExchange, () => Ready() && !_exporting);
        ExchangeCloseCommand = new RelayCommand(CloseExchange);
        ExportFormatCommand = new RelayCommand(p => _ = ExportFormatAsync(p as string ?? ""));
        PortableCommand = new RelayCommand(p => _ = PortableAsync(p as string ?? ""));
        RestoreYesCommand = new RelayCommand(() => _ = AnswerRestoreAsync(true));
        RestoreNoCommand = new RelayCommand(() => _ = AnswerRestoreAsync(false));
        SwapYesCommand = new RelayCommand(() => _ = AnswerSwapAsync(true));
        SwapNoCommand = new RelayCommand(() => _ = AnswerSwapAsync(false));
        ReviewCommand = new RelayCommand(OpenReview, () => Ready() && !_exporting);
        ReviewCloseCommand = new RelayCommand(CloseReview);
        ReviewSaveCommand = new RelayCommand(SaveReview);
        ReviewSearchCommand = new RelayCommand(SearchReview);
        ReviewGoCommand = new RelayCommand(GoToReviewHit);
        InitAudio();
        _ = OpenAsync();
    }

    public NoteIndexEntry Entry { get; private set; }

    /// <summary>Where the pens' settings are kept (Leaf's own copy of test_notes' pen preset file format).</summary>
    public string PresetsPath => Path.Combine(_env.DataDirectory, "pen_presets.json");

    public RelayCommand PrevCommand { get; }
    public RelayCommand NextCommand { get; }
    public RelayCommand UndoCommand { get; }
    public RelayCommand RedoCommand { get; }
    public RelayCommand SaveCommand { get; }
    public RelayCommand DoneCommand { get; }
    public RelayCommand LeaveSaveCommand { get; }
    public RelayCommand LeaveDiscardCommand { get; }
    public RelayCommand LeaveCancelCommand { get; }
    public RelayCommand ToolCommand { get; }
    public RelayCommand StyleCommand { get; }
    public RelayCommand ColorCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand CopyCommand { get; }
    public RelayCommand PasteCommand { get; }
    public RelayCommand RotateLeftCommand { get; }
    public RelayCommand RotateRightCommand { get; }
    public RelayCommand GroupCommand { get; }
    public RelayCommand UngroupCommand { get; }
    public RelayCommand AddPageCommand { get; }
    public RelayCommand DuplicatePageCommand { get; }
    public RelayCommand DeletePageCommand { get; }
    public RelayCommand DeletePageYesCommand { get; }
    public RelayCommand DeletePageNoCommand { get; }
    public RelayCommand MoveUpCommand { get; }
    public RelayCommand MoveDownCommand { get; }
    public RelayCommand RenameCommand { get; }
    public RelayCommand RenameOkCommand { get; }
    public RelayCommand RenameCancelCommand { get; }
    public RelayCommand AddTextBoxCommand { get; }
    public RelayCommand AddPictureCommand { get; }
    public RelayCommand AddPdfTextCommand { get; }
    public RelayCommand PdfHighlighterCommand { get; }
    public RelayCommand ExportPdfCommand { get; }
    public RelayCommand ExportNativeCommand { get; }
    public RelayCommand ExportCompatibleCommand { get; }
    public RelayCommand ExportCancelCommand { get; }
    public RelayCommand ExchangeCommand { get; }
    public RelayCommand ExchangeCloseCommand { get; }
    public RelayCommand ExportFormatCommand { get; }
    public RelayCommand PortableCommand { get; }
    public RelayCommand RestoreYesCommand { get; }
    public RelayCommand RestoreNoCommand { get; }
    public RelayCommand SwapYesCommand { get; }
    public RelayCommand SwapNoCommand { get; }
    public RelayCommand ReviewCommand { get; }
    public RelayCommand ReviewCloseCommand { get; }
    public RelayCommand ReviewSaveCommand { get; }
    public RelayCommand ReviewSearchCommand { get; }
    public RelayCommand ReviewGoCommand { get; }

    /// <summary>The page or the ink changed: the canvas draws again.</summary>
    public event Action? PageChanged;

    public InkEditSession? Session => _session;
    public bool Loading { get => _loading; private set { if (Set(ref _loading, value)) Raise(nameof(IsReady)); } }
    public bool IsReady => !_loading && _session is not null;
    public bool IsSaving { get => _saving; private set { if (Set(ref _saving, value)) Commands(); } }
    public bool AskingToLeave { get => _askingToLeave; private set => Set(ref _askingToLeave, value); }
    public string LeaveQuestion => Tx("ink.leave.question");

    public string Problem => _problemKey is null ? _problem : Tx(_problemKey);
    public bool HasProblem => Problem.Length > 0;

    public string Message => _messageText is null ? _message : Translate(_messageText);
    public bool HasMessage => Message.Length > 0;

    public int PageIndex => _page;
    public int PageCount => _session?.PageCount ?? 0;
    public string PageText => PageCount == 0 ? "" : Tx("ink.page", _page + 1, PageCount);
    public NotePage? CurrentPage => _session is { } s && _page < s.PageCount ? s.Page(_page) : null;
    public PagePreviewModel? Background => CurrentPage is { PdfBackground: not null } p ? _backgrounds.GetValueOrDefault(BackgroundKey(p)) : null;

    public string Tool
    {
        get => _tool;
        set
        {
            string next = value is "erase" or "erase_point" or "select" or "type" ? value : "pen";
            if (next == _tool) return;
            CommitTyping();
            EndTextEdit();
            Set(ref _tool, next);
            ClearSelection();
            Raise(nameof(IsTyping)); Raise(nameof(HelpText)); Raise(nameof(IsPen)); Raise(nameof(IsEraseWhole)); Raise(nameof(IsErasePoint)); Raise(nameof(IsErasing)); Raise(nameof(IsSelect));
        }
    }

    public bool IsPen => _tool == "pen";
    public bool IsEraseWhole => _tool == "erase";
    public bool IsErasePoint => _tool == "erase_point";
    public bool IsErasing => _tool is "erase" or "erase_point";
    public bool IsSelect => _tool == "select";

    /// <summary>test_notes SetTool's help line.</summary>
    public string HelpText => Tx("ink.help." + _tool);

    public string Style
    {
        get => _style;
        set
        {
            if (!PenPresets.IsSupportedStyle(value) || !Set(ref _style, value!)) return;
            Raise(nameof(Color)); Raise(nameof(Width)); Raise(nameof(OpacityPercent)); Raise(nameof(StyleName));
        }
    }

    public string StyleName => Tx("ink.style." + _style);

    public string Color
    {
        get => _presets[_style].Color;
        set { if (value is { Length: 7 } && value != _presets[_style].Color) { _presets[_style].Color = value.ToUpperInvariant(); SavePresets(); Raise(); } }
    }

    public double Width
    {
        get => _presets[_style].Width;
        set { double v = Math.Clamp(Math.Round(value, 1), MinWidth, MaxWidth); if (v != _presets[_style].Width) { _presets[_style].Width = v; SavePresets(); Raise(); } }
    }

    /// <summary>不透明度 as the slider shows it (10–100).</summary>
    public double OpacityPercent
    {
        get => Math.Round(_presets[_style].Opacity * 100);
        set { double v = Math.Clamp(Math.Round(value) / 100, MinOpacity, MaxOpacity); if (v != _presets[_style].Opacity) { _presets[_style].Opacity = v; SavePresets(); Raise(); } }
    }

    public double Opacity => _presets[_style].Opacity;

    public double EraserSize { get => _eraser; set => Set(ref _eraser, Math.Clamp(Math.Round(value), MinEraser, MaxEraser)); }

    public double Zoom { get => _zoom; set { if (Set(ref _zoom, Math.Clamp(value, MinZoom, MaxZoom))) Raise(nameof(ZoomText)); } }
    public string ZoomText => $"{_zoom * 100:0}%";

    /// <summary>A stroke, an erase drag or a selection drag is in progress (set by the canvas): saving, leaving,
    /// undo and the page buttons wait for it.</summary>
    public bool GestureActive { get => _gesture; set { if (_gesture == value) return; _gesture = value; Raise(); Commands(); } }

    /// <summary>The note differs from the file (what leaving and closing Leaf ask about).</summary>
    public bool HasUnsaved => _session?.HasChanges == true;

    public string Status => Tx(_session?.IsDirty == true ? "ink.status.dirty" : "ink.status.saved");

    private void SavePresets()
    {
        try { PenPresets.Save(PresetsPath, _presets); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
    }

    private async Task OpenAsync()
    {
        InkEditSession? session = null;
        string? why = null;
        try { session = await Task.Run(() => InkEditSession.Open(Entry, out why)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            why = ex.Message == "NOTE_CHANGED_SINCE_SCAN" ? "detail.problem.changed" : "ink.open_failed";
        }
        Loading = false;
        if (session is null)
        {
            _problemKey = why ?? "ink.open_failed";
            Raise(nameof(Problem)); Raise(nameof(HasProblem));
            Commands();
            return;
        }
        _session = session;
        _page = Math.Clamp(_page, 0, session.PageCount - 1);
        Raise(nameof(IsReady));
        PageMoved();
    }

    private void GoTo(int page)
    {
        if (_session is null || page < 0 || page >= _session.PageCount || _gesture) return;
        CommitTyping();
        EndTextEdit();
        _page = page;
        ClearSelection();
        PageMoved();
    }

    /// <summary>The page list's selected row (two-way: choosing a row shows that page).</summary>
    public int SelectedPageIndex
    {
        get => _page;
        set { if (!_relabeling && value >= 0 && value != _page) GoTo(value); }
    }

    private void PageMoved()
    {
        Raise(nameof(PageIndex)); Raise(nameof(PageCount)); Raise(nameof(PageText)); Raise(nameof(CurrentPage)); Raise(nameof(Background));
        Raise(nameof(Paper)); Raise(nameof(SelectedPageIndex));
        RefreshPages();
        Commands();
        PageChanged?.Invoke();
        LoadBackground(_page);
        LoadPictures(_page);
    }

    // ------------------------------------------------------------------ page list (頁面管理)
    public ObservableCollection<InkPageItem> Pages { get; } = [];

    private void RefreshPages()
    {
        if (_session is null) { Pages.Clear(); return; }
        var rows = Enumerable.Range(0, _session.PageCount).Select(i =>
        {
            string name = _session.Page(i).Name;
            return new InkPageItem(i, name.Length == 0 ? Tx("ink.pages.item", i + 1) : Tx("ink.pages.item_named", i + 1, name));
        }).ToList();
        if (rows.SequenceEqual(Pages)) return;
        Pages.Clear();
        foreach (var r in rows) Pages.Add(r);
        Raise(nameof(SelectedPageIndex));
    }

    internal event Action? LanguageRelabeled;

    protected override void NotifyLanguageChanged()
    {
        _relabeling = true;
        try
        {
            RefreshPages();
            RelabelAudio();
            for (int i = 0; i < _managerRows.Count; i++) SessionRows[i] = RowLabel(_managerRows[i]);
            base.NotifyLanguageChanged();
            LanguageRelabeled?.Invoke();
        }
        finally { _relabeling = false; }
    }

    private bool _relabeling;

    private sealed record UiText(string Key, params object?[] Arguments);

    private string Translate(UiText? text) => text is null ? "" : Tx(text.Key,
        text.Arguments.Select(arg => arg is UiText nested ? Translate(nested) : arg).ToArray());

    public IReadOnlyList<string> PaperKinds => PageTemplateService.Kinds;
    public IReadOnlyList<string> PaperNames => PageTemplateService.Kinds.Select(k => Tx("ink.paper." + k)).ToList();

    /// <summary>紙張 of the page shown (index into <see cref="PaperKinds"/>; setting it changes the page, one undo step).</summary>
    public int Paper
    {
        get => Array.IndexOf(PageTemplateService.Kinds, CurrentPage?.Template?.Kind ?? "blank") is var i and >= 0 ? i : 0;
        set
        {
            if (_relabeling || _session is null || value < 0 || value >= PageTemplateService.Kinds.Length || _gesture || _saving) return;
            if (_session.SetPaper(_page, PageTemplateService.Kinds[value])) Changed();
        }
    }

    private void AddPage()
    {
        if (_session is null) return;
        int at = _session.AddPage(_page);
        if (at < 0) { SetMessage("ink.pages.limit"); return; }
        _page = at;
        ClearSelection();
        AfterPages();
    }

    private void DuplicatePage()
    {
        if (_session is null) return;
        int at = _session.DuplicatePage(_page);
        if (at < 0) { SetMessage("ink.pages.limit"); return; }
        _page = at;
        ClearSelection();
        AfterPages();
    }

    public bool AskingDeletePage { get => _askingDeletePage; private set { if (Set(ref _askingDeletePage, value)) Raise(nameof(DeletePageQuestion)); } }

    /// <summary>test_notes DeletePage_Click's question; D209: a page with a PDF background or audio marks says so.</summary>
    public string DeletePageQuestion => _session is null || _page >= _session.PageCount ? "" :
        Tx("ink.pages.delete.question") + (_session.PageHasAnchorsOrPdf(_page) ? "\n" + Tx("ink.pages.delete.extra") : "");

    private void AskDeletePage()
    {
        if (_session is null) return;
        if (_session.PageCount <= 1) { SetMessage("ink.pages.last"); return; }
        AskingDeletePage = true;
    }

    private void DeletePage()
    {
        AskingDeletePage = false;
        if (_session is null) return;
        int next = _session.DeletePage(_page);
        if (next < 0) { SetMessage("ink.pages.last"); return; }
        _page = next;
        ClearSelection();
        AfterPages();
    }

    /// <summary>上移／下移 and dragging a row of the page list (test_notes PageList_Drop's index).</summary>
    public void MovePage(int from, int to)
    {
        if (_session is null || _gesture || _saving || from < 0 || from >= _session.PageCount) return;
        int at = _session.MovePage(from, Math.Clamp(to, 0, _session.PageCount - 1));
        if (at == from) return;
        _page = at;
        ClearSelection();
        AfterPages();
    }

    public bool Renaming { get => _renaming; private set => Set(ref _renaming, value); }
    public string RenameText { get => _renameText; set => Set(ref _renameText, value ?? ""); }
    public string RenamePrompt => Tx("ink.pages.rename.prompt");

    private void AskRename()
    {
        if (CurrentPage is not { } p) return;
        RenameText = p.Name;
        Renaming = true;
    }

    private void Rename()
    {
        Renaming = false;
        if (_session is null) return;
        string name = _renameText.Trim();
        if (name.Length > 80) name = name[..80];
        if (_session.RenamePage(_page, name)) AfterPages();
    }

    private void AfterPages()
    {
        PageMoved();
        Changed();
    }

    // ------------------------------------------------------------------ pens and erasers
    private static string BackgroundKey(NotePage p) => p.PdfBackground is { } b ? b.AssetId + "#" + b.PageIndex + "@" + p.Width + "x" + p.Height : "";

    /// <summary>The PDF under the page, drawn once per PDF page in the background (through the engine, at the
    /// thumbnail cache's largest size). Text boxes and pictures are drawn by the canvas from the page being edited.</summary>
    private void LoadBackground(int page)
    {
        if (_session is null || page >= _session.PageCount || _session.Page(page) is not { PdfBackground: not null } p) return;
        string key = BackgroundKey(p);
        if (_backgrounds.ContainsKey(key)) return;
        var session = _session;
        string temp = Path.Combine(_env.DataDirectory, "tmp");
        _ = Task.Run(() =>
        {
            var only = new NotePage { Id = p.Id, Width = p.Width, Height = p.Height, PdfBackground = p.PdfBackground, Layers = [new NoteLayer()] };
            var loaded = new LoadedNote { Document = new NoteDocument { Id = session.Document.Id, Pages = [only] }, Assets = session.Snapshot.Assets };
            var model = PagePreviewModel.Build(loaded, 0, _env.Engine.Get(), _env.Engine.Problem, _thumbs, temp, pixelBox: ThumbnailCache.MaxSide);
            return new PagePreviewModel { Width = model.Width, Height = model.Height, PdfBackground = model.PdfBackground, PdfProblem = model.PdfProblem };
        }).ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(session, _session)) return;
                _backgrounds[key] = t.Result;
                Raise(nameof(Background));
                PageChanged?.Invoke();
            });
        }, TaskScheduler.Default);
    }

    /// <summary>A picture on the page (decoded once in the background; null until then or when it cannot be read).</summary>
    public Bitmap? Picture(string assetId) => _pictures.GetValueOrDefault(assetId);

    private void LoadPictures(int page)
    {
        if (_session is null || page >= _session.PageCount) return;
        var session = _session;
        foreach (var id in session.Elements(page).OfType<ImageElement>().Select(i => i.AssetId).Distinct(StringComparer.Ordinal))
        {
            if (_pictures.ContainsKey(id) || !_picturesLoading.Add(id) || session.Asset(id) is not { } bytes) continue;
            _ = Task.Run(() =>
            {
                try { using var ms = new MemoryStream(bytes, writable: false); return (Bitmap?)Bitmap.DecodeToWidth(ms, 880); }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or IOException) { return null; }
            }).ContinueWith(t => Dispatcher.UIThread.Post(() =>
            {
                _picturesLoading.Remove(id);
                _pictures[id] = t.IsCompletedSuccessfully ? t.Result : null;
                PageChanged?.Invoke();
            }), TaskScheduler.Default);
        }
    }

    /// <summary>A finished stroke from the canvas.</summary>
    public void AddStroke(IReadOnlyList<InkSample> samples, DateTimeOffset started, int durationMs)
    {
        if (_session is null || samples.Count == 0) return;
        var ink = _session.AddStroke(_page, new StrokeInput(samples, _style, Color, Width, Opacity, started, durationMs));
        if (ink is null) SetMessage("ink.page_full");
        OfferStroke(ink);
        Changed();
    }

    public void BeginErase() => _session?.BeginGesture(_page);

    /// <summary>整筆擦除 at a point during the drag: true when something went.</summary>
    public bool EraseWholeAt(double x, double y)
    {
        if (_session is null || _session.EraseWholeAt(_page, x, y, _eraser) == 0) return false;
        Changed();
        return true;
    }

    public void EndErase() => _session?.EndGesture();

    /// <summary>局部擦除 when the drag ends.</summary>
    public void ErasePartial(IReadOnlyList<InkSample> path)
    {
        if (_session is null) return;
        if (_session.ErasePartial(_page, path, _eraser) is { } key) SetMessage(key);
        Changed();
    }

    // ------------------------------------------------------------------ 統一框選
    /// <summary>The selected elements' ids (on the page shown).</summary>
    public IReadOnlyList<Guid> Selection => _selection;
    public bool HasSelection => _selection.Count > 0;

    /// <summary>智慧吸附 (on by default, as in test_notes; Alt pauses it during a move).</summary>
    public bool Snap { get => _snap; set => Set(ref _snap, value); }

    public PageRect? SelectionBounds => _session is null || _selection.Count == 0 ? null : _session.SelectionBounds(_page, _selection);

    private void SetSelection(IEnumerable<Guid> ids)
    {
        var page = _session is null ? [] : _session.Elements(_page).Select(e => e.Id).ToHashSet();
        _selection = ids.Where(page.Contains).Distinct().ToList();
        Raise(nameof(Selection)); Raise(nameof(HasSelection)); Raise(nameof(SelectionBounds));
        Commands();
        PageChanged?.Invoke();
    }

    public void ClearSelection()
    {
        if (_selection.Count == 0) return;
        SetSelection([]);
    }

    /// <summary>The rectangle drawn with 統一框選 ended.</summary>
    public void SelectIn(PageRect area)
    {
        if (_session is null) return;
        SetSelection(_session.SelectIn(_page, area));
    }

    /// <summary>A selection drag starts (one undo step when it ends).</summary>
    public SelectionTransform? BeginTransform() => _session is null || _selection.Count == 0 ? null : _session.BeginTransform(_page, _selection);

    /// <summary>The drag moved: the canvas draws the moved selection.</summary>
    public void TransformMoved() => PageChanged?.Invoke();

    public void EndTransform(SelectionTransform t, bool cancel)
    {
        if (_session is null) return;
        var ids = _session.EndTransform(t, cancel);
        if (t.Changed && !cancel) { SetSelection(ids); Changed(); }
        else PageChanged?.Invoke();
    }

    private void DeleteSelection()
    {
        if (_session is null || _selection.Count == 0) return;
        if (_session.Delete(_page, _selection) > 0) { SetSelection([]); Changed(); }
    }

    private void CopySelection()
    {
        if (_session is null || _selection.Count == 0) return;
        _clipboard = _session.Copy(_page, _selection);
        _pasteSequence = 0;
        SetMessage("ink.sel.copied", _clipboard.Count);
        Commands();
    }

    private void Paste()
    {
        if (_session is null || _clipboard.Count == 0) return;
        var ids = _session.Paste(_page, _clipboard, _pasteSequence + 1);
        if (ids is null) { SetMessage("ink.sel.page_full"); return; }
        _pasteSequence++;
        Tool = "select";
        SetSelection(ids);
        Changed();
    }

    private void RotateSelection(double degrees)
    {
        if (_session is null || _selection.Count == 0) return;
        if (_session.RotateSelection(_page, _selection, degrees)) { SetSelection(_selection); Changed(); }
    }

    private void Group()
    {
        if (_session is null) return;
        var ink = _session.Ink(_page).Select(i => i.Id).ToHashSet();
        if (!IsSelect || _selection.Count(ink.Contains) < 2) { SetMessage("ink.sel.group.need"); return; }
        int n = _session.Group(_page, _selection);
        SetMessage("ink.sel.group.done", n);
        SetSelection(_selection.Concat(InkEditingOperations.ExpandSelection(_session.Ink(_page).ToList(), _selection)));
        Changed();
    }

    private void Ungroup()
    {
        if (_session is null) return;
        var ink = _session.Ink(_page).ToDictionary(i => i.Id);
        if (!IsSelect || !_selection.Any(ink.ContainsKey)) { SetMessage("ink.sel.ungroup.need"); return; }
        if (!_selection.Any(id => ink.TryGetValue(id, out var i) && i.GroupId.HasValue)) { SetMessage("ink.sel.ungroup.none"); return; }
        int n = _session.Ungroup(_page, _selection);
        SetMessage("ink.sel.ungroup.done", n);
        SetSelection(_selection);
        Changed();
    }

    // ------------------------------------------------------------------ undo, messages
    private void AfterUndo(int page)
    {
        if (page < 0) return;
        _page = page;
        ClearSelection();
        PageMoved();
        Changed();
    }

    private void Changed()
    {
        Raise(nameof(Status)); Raise(nameof(SelectionBounds)); Raise(nameof(Paper));
        RefreshPages();
        Commands();
        PageChanged?.Invoke();
        LoadPictures(_page);
    }

    private void Commands()
    {
        foreach (var c in new[]
                 {
                     PrevCommand, NextCommand, UndoCommand, RedoCommand, SaveCommand, DoneCommand, LeaveSaveCommand, DeleteCommand, CopyCommand,
                     PasteCommand, RotateLeftCommand, RotateRightCommand, GroupCommand, UngroupCommand, AddPageCommand, DuplicatePageCommand,
                     DeletePageCommand, MoveUpCommand, MoveDownCommand, RenameCommand, AddTextBoxCommand, AddPictureCommand,
                     AddPdfTextCommand, PdfHighlighterCommand, ExportPdfCommand, ExportNativeCommand, ExportCompatibleCommand,
                     ExchangeCommand, ReviewCommand,
                 }) c.NotifyCanExecuteChanged();
        AudioCommands();
    }

    private void SetMessage(string key, params object?[] args)
    {
        _messageText = new UiText(key, args);
        Raise(nameof(Message)); Raise(nameof(HasMessage));
    }

    /// <summary>A help line while moving (test_notes: 等距對齊已吸附).</summary>
    public void ShowSnapHint(bool equalSpacing)
    {
        if (equalSpacing) SetMessage("ink.sel.snapped");
    }

    // ------------------------------------------------------------------ saving and leaving
    /// <summary>儲存 (D209 A). Written: the editor goes on from the saved file. A conflict copy or a refusal is shown.</summary>
    public async Task SaveAsync(bool leave = false)
    {
        if (_session is null || _saving || _gesture) return;
        CommitTyping();
        EndTextEdit();
        AskingToLeave = false;
        // the edit is taken here on the UI thread (copies of the lists): the background save never reads lists being edited
        var edit = _session.Edits();
        if (edit is null)
        {
            SetMessage("ink.save.unchanged");
            if (leave) await LeaveAsync();
            return;
        }
        IsSaving = true;
        SetMessage("ink.save.saving");
        var session = _session;
        var store = new RestorePointStore(_env.RestoreDirectory);
        NoteWriteResult result;
        try { result = await Task.Run(() => session.Save(store, edit)); }
        // Copilot review (S4.6b1): the restore point is made outside the writer's own error handling; any expected
        // file or data error must end as a failed save, never leave 儲存中 on
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException
                                       or ArgumentException or System.Text.Json.JsonException or NotSupportedException)
        {
            result = new NoteWriteResult(null, [new NoteWriteItem(Entry.Path, Entry.Title, "FAILED", ErrorLabel(ex, "error.write"))], []);
        }
        _lastSave = result;
        var item = result.Items.FirstOrDefault();
        if (result.Refused.Count > 0) { IsSaving = false; SetMessageText(string.Join("\n", result.RefusedText.Select(m => TxMessage(m)))); return; }
        switch (item?.Status)
        {
            case "WRITTEN" or "SAVED_OTHER_VERSION_AS_COPY":
                string? why = null;
                InkEditSession? again = null;
                try { again = await Task.Run(() => session.Reopen(out why)); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException
                                               or ArgumentException or System.Text.Json.JsonException) { why = "ink.open_failed"; }
                IsSaving = false;
                if (again is null) { SetMessage(why ?? "ink.open_failed"); return; }
                _session = again;
                Entry = again.Entry;
                _page = Math.Clamp(_page, 0, again.PageCount - 1);
                ClearSelection();
                SetMessage(item.Status == "WRITTEN" ? "ink.save.done" : "ink.save.other_version",
                    Path.GetFileName(item.ConflictCopyPath ?? ""), result.Point?.Directory);
                PageMoved();
                Changed();
                if (leave) await LeaveAsync();
                return;
            case "SAVED_AS_CONFLICT_COPY":
                IsSaving = false;
                SetMessage("ink.save.conflict_copy", Path.GetFileName(item.ConflictCopyPath ?? ""));
                return;
            default:
                IsSaving = false;
                SetMessage("ink.save.failed", item?.Error ?? "");
                return;
        }
    }

    private void SetMessageText(string text)
    {
        _messageText = null;
        _message = text;
        Raise(nameof(Message)); Raise(nameof(HasMessage));
    }

    /// <summary>完成: back to reading; unsaved changes ask first (test_notes OfferSaveIfDirty).</summary>
    public void Done()
    {
        if (_gesture) return;
        // test_notes: 「請先停止並儲存目前錄音，再切換筆記。」
        if (IsRecordingActive) { SetMessage("ink.audio.stop_first"); return; }
        CommitTyping();
        EndTextEdit();
        if (_session?.HasChanges == true) { AskingToLeave = true; return; }
        _ = LeaveAsync();
    }

    private async Task LeaveAsync()
    {
        AskingToLeave = false;
        if (IsRecordingActive) { SetMessage("ink.audio.stop_first"); return; }
        DisposeAudio();
        Closed = true;
        await _reopen(Entry.DocumentId, _lastSave is { Completed: true } ? Tx("ink.left.saved") : "", _lastSave);
    }

    /// <summary>The editor has been left (tests).</summary>
    public bool Closed { get; private set; }
}
