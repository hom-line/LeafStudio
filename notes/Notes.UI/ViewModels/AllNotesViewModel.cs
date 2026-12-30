using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Links;
using DuplexScanPDF.Notes.UI.Preview;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>"所有筆記" (PLAN 3.1, N1). Scanning, previews and full-text search run on background threads;
/// the UI thread only swaps finished lists in (GUI pause &lt; 1.5 s, CLAUDE.md rule 6). Read only: N1 never writes a note.</summary>
public sealed partial class AllNotesViewModel : NotesViewModelBase, IDisposable
{
    public const int PhoneWidth = 600;
    public const double CardMinWidth = 250;
    private readonly NotesEnvironment _env;
    private readonly ThumbnailCache _thumbs;
    private readonly ConcurrentDictionary<string, string> _searchText = new(StringComparer.Ordinal);   // sha -> searchable text
    private readonly Dictionary<string, NoteCardViewModel> _cards = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<NoteIndexEntry> _entries = [];
    private List<NoteCardViewModel> _visible = [];
    private HashSet<string>? _fullTextHits;
    private CancellationTokenSource _searchCancel = new(), _previewCancel = new(), _life = new();
    private string _countText = "", _status = "", _searchText_ = "";
    private string? _statusKey;
    private object?[] _statusArgs = [];
    private NoteMessage? _statusMessage;
    private string _statusFallback = "";
    private bool _loading, _listMode, _menuOpen, _searchOpen;
    private NotesFilter _filter;
    private NotesSort _sort;
    private int _columns = 2;
    private double _width;
    private NoteDetailViewModel? _detail;

    public AllNotesViewModel(NotesEnvironment env)
    {
        _env = env;
        _thumbs = new ThumbnailCache(env.ThumbnailDirectory);
        RefreshCommand = new RelayCommand(() => { _ = LoadAsync(); _ = LoadDocumentsAsync(); });
        ToggleMenuCommand = new RelayCommand(() => IsMenuOpen = !IsMenuOpen);
        OpenGraphCommand = new RelayCommand(() => Leave(() => OpenGraph()));
        ToggleSearchCommand = new RelayCommand(() => { IsSearchOpen = !IsSearchOpen; if (!IsSearchOpen) SearchText = ""; });
        ToggleListModeCommand = new RelayCommand(() => IsListMode = !IsListMode);
        SetFilterCommand = new RelayCommand(p => { if (p is NotesFilter f) Filter = f; else if (Enum.TryParse<NotesFilter>(p as string, out var g)) Filter = g; });
        SetSortCommand = new RelayCommand(p => { if (p is NotesSort s) Sort = s; else if (Enum.TryParse<NotesSort>(p as string, out var t)) Sort = t; });
        OpenCardCommand = new RelayCommand(p => { if (p is NoteCardViewModel c) Leave(() => Open(c)); });
        CloseDetailCommand = new RelayCommand(() => CloseDetail());
        RemoveRootCommand = new RelayCommand(p => { if (p is string r) RemoveRoot(r); });
        ImportPdfCommand = new RelayCommand(() => Leave(() => OpenImport()));
        OpenExchangeCommand = new RelayCommand(() => Leave(() => OpenExchange()));
        OpenBoardsCommand = new RelayCommand(() => Leave(() => OpenBoards()));
        Roots = new ObservableCollection<string>(env.LoadRoots());
    }

    public RelayCommand RefreshCommand { get; }
    public RelayCommand ToggleMenuCommand { get; }
    public RelayCommand ToggleSearchCommand { get; }
    public RelayCommand ToggleListModeCommand { get; }
    public RelayCommand SetFilterCommand { get; }
    public RelayCommand SetSortCommand { get; }
    public RelayCommand OpenCardCommand { get; }
    public RelayCommand CloseDetailCommand { get; }
    public RelayCommand RemoveRootCommand { get; }
    public RelayCommand ImportPdfCommand { get; }
    public RelayCommand OpenExchangeCommand { get; }
    public RelayCommand OpenBoardsCommand { get; }

    public ObservableCollection<CardRow> Rows { get; } = [];
    public ObservableCollection<NoteCardViewModel> ListItems { get; } = [];
    public ObservableCollection<string> Roots { get; }
    public IReadOnlyList<NoteIndexEntry> Entries => _entries;
    public IReadOnlyList<NoteCardViewModel> VisibleCards => _visible;

    public string Heading => Tx("notes.heading");
    public string CountText { get => _countText; private set => Set(ref _countText, value); }
    public string StatusText { get => _statusMessage is not null ? TxMessage(_statusMessage, _statusFallback) : _statusKey is null ? _status : Tx(_statusKey, _statusArgs); private set { _statusKey = null; _statusMessage = null; if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
    private void SetStatus(string key, params object?[] args) { _statusMessage = null; _statusKey = key; _statusArgs = args; _status = Tx(key, args); Raise(nameof(StatusText)); Raise(nameof(HasStatus)); }
    public bool HasStatus => _status.Length > 0;
    public bool IsLoading { get => _loading; private set => Set(ref _loading, value); }
    public bool IsMenuOpen { get => _menuOpen; set => Set(ref _menuOpen, value); }
    public bool IsSearchOpen { get => _searchOpen; set => Set(ref _searchOpen, value); }
    public bool IsListMode { get => _listMode; set { if (Set(ref _listMode, value)) { Raise(nameof(IsCardMode)); Raise(nameof(ViewModeText)); } } }
    public bool IsCardMode => !_listMode;
    public string ViewModeText => Tx(_listMode ? "notes.view.cards" : "notes.view.list");
    public int Columns { get => _columns; private set { if (Set(ref _columns, value)) RebuildRows(); } }
    public bool IsEmpty => _visible.Count == 0 && !_loading;
    private int Total => _entries.Count + _documentCards.Count;
    public string EmptyText => Total == 0
        ? Tx("notes.empty.menu")
        : Tx("notes.empty.filtered");
    public string EmptyHintText => Tx(Total == 0 ? "notes.empty.no_notes" : "notes.empty.filtered");
    public string ImportPdfTip => Tx("notes.import.tip");

    // ------------------------------------------------------------ N2: PDF -> new note
    private PdfImportViewModel? _import;
    public PdfImportViewModel? Import
    {
        get => _import;
        private set { var old = _import; if (Set(ref _import, value)) { old?.Dispose(); Raise(nameof(IsImportOpen)); Raise(nameof(IsGridOpen)); RaiseKnowledgeFlags(); } }
    }
    public bool IsImportOpen => _import is not null;

    // ------------------------------------------------------------ S4.6e: 匯入與批量匯出
    private NoteExchangeViewModel? _exchange;
    public NoteExchangeViewModel? Exchange
    {
        get => _exchange;
        private set { if (Set(ref _exchange, value)) { Raise(nameof(IsExchangeOpen)); Raise(nameof(IsGridOpen)); RaiseKnowledgeFlags(); } }
    }
    public bool IsExchangeOpen => _exchange is not null;

    /// <summary>Opens 匯入與批量匯出; imports go to <see cref="ImportTargetFolder"/> unless the user picks another (D227 A).</summary>
    public NoteExchangeViewModel OpenExchange()
    {
        Detail = null;
        var vm = new NoteExchangeViewModel(this, ImportTargetFolder) { Language = Language };
        Exchange = vm;
        return vm;
    }

    public void CloseExchange() => Exchange = null;

    // ------------------------------------------------------------ N4: relationship graph
    private GraphViewModel? _graphVm;
    public RelayCommand OpenGraphCommand { get; }
    public GraphViewModel? Graph
    {
        get => _graphVm;
        private set { var old = _graphVm; if (Set(ref _graphVm, value)) { old?.Dispose(); Raise(nameof(IsGraphOpen)); Raise(nameof(IsGridOpen)); RaiseKnowledgeFlags(); } }
    }
    public bool IsGraphOpen => _graphVm is not null;

    /// <summary>☰ 關係圖 (all notes), or "在關係圖中查看" from a note page (the area around that note).</summary>
    public GraphViewModel OpenGraph(Guid? center = null, int? maxNodes = null)
    {
        Detail = null;
        IsMenuOpen = false;
        Tasks = null; Leafbase = null;          // LN3
        var vm = new GraphViewModel(this, _entries, Roots, center, maxNodes ?? LinkGraph.DefaultMaxDocuments) { Language = Language };
        Graph = vm;
        return vm;
    }

    public void CloseGraph() => Graph = null;

    /// <summary>Open a note from the graph; S6.83j J9 A: back from the note page returns to the graph as it was.</summary>
    internal void OpenEntryFromGraph(NoteIndexEntry entry)
    {
        var graph = _graphVm;
        _graphVm = null;          // kept, not disposed
        Raise(nameof(Graph)); Raise(nameof(IsGraphOpen)); Raise(nameof(IsGridOpen)); RaiseKnowledgeFlags();
        OpenEntry(entry);
        DropGraphBehind();
        _graphBehind = graph;
    }

    /// <summary>S6.83j J8: after a rename or a new link from the graph: rescan, then the same graph again (mode and filters kept).</summary>
    internal async Task<GraphViewModel?> ReopenGraphAfterEditAsync(GraphViewModel old)
    {
        await RescanAsync();
        if (!ReferenceEquals(_graphVm, old)) return null;
        var vm = old.Rebuilt(_entries, Roots);
        Graph = vm;
        return vm;
    }
    /// <summary>Where a new note goes (NC-D9): the first notes folder.</summary>
    public string ImportTargetFolder => Roots.FirstOrDefault() ?? _env.DefaultRoot;

    public PdfImportViewModel OpenImport() => OpenImportCore(null);

    private PdfImportViewModel OpenImportCore(string? preselect)
    {
        Detail = null;
        var vm = new PdfImportViewModel(this, _env, _thumbs, ImportTargetFolder) { Language = Language };
        Import = vm;
        if (preselect is null) _ = vm.RefreshAsync();
        else _ = vm.RefreshPreselectedAsync(preselect);
        return vm;
    }

    public void CloseImport() => Import = null;

    /// <summary>S4.13b (D177 A, Leaf's 最近 → 交給筆記): opens the import list with <paramref name="preselect"/> added
    /// at the top (RefreshAsync's extra files) and selected as soon as its check says it can be imported; nothing is
    /// imported until the user presses 匯入 (the import copies; the original is never changed). A file that cannot be
    /// imported stays in the list with its reason. Contract by Claude; the body is the implementer's.</summary>
    public PdfImportViewModel OpenImport(string preselect) => OpenImportCore(preselect);

    /// <summary>A new note was written and read back: close the list, rescan, open the new note.</summary>
    internal void ImportFinished(Notes.Pdf.PdfNoteResult result)
    {
        Import = null;
        _ = AfterImportAsync(result);
    }

    private async Task AfterImportAsync(Notes.Pdf.PdfNoteResult result)
    {
        await LoadAsync();
        StatusText = result.Message;
        _statusMessage = result.Text;
        _statusFallback = result.Message;
        Raise(nameof(StatusText));
        LastImportedPath = result.NotePath;
        if (result.NotePath is { } path && _entries.FirstOrDefault(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase)) is { } entry)
            OpenEntry(entry);
        ImportCompleted?.Invoke(result);
    }

    public string? LastImportedPath { get; private set; }
    /// <summary>UI thread, after the rescan (tests and the smoke scenario wait for it).</summary>
    public event Action<Notes.Pdf.PdfNoteResult>? ImportCompleted;
    public string? EngineProblem => _env.Engine.Problem;

    public NotesFilter Filter
    {
        get => _filter;
        set { if (Set(ref _filter, value)) { RaiseFilterFlags(); ApplyView(); } }
    }
    public bool FilterAll => _filter == NotesFilter.All;
    public bool FilterRecording => _filter == NotesFilter.Recording;
    public bool FilterPdf => _filter == NotesFilter.Pdf;
    public bool FilterRecent => _filter == NotesFilter.Recent;

    public NotesSort Sort
    {
        get => _sort;
        set { if (Set(ref _sort, value)) { Raise(nameof(SortText)); ApplyView(); } }
    }
    public string SortText => Tx(_sort == NotesSort.Modified ? "notes.sort.modified" : "notes.sort.title");

    public string SearchText
    {
        get => _searchText_;
        set { if (Set(ref _searchText_, value ?? "")) StartSearch(); }
    }

    public NoteDetailViewModel? Detail
    {
        get => _detail;
        set
        {
            var old = _detail;
            if (!Set(ref _detail, value)) return;
            old?.Dispose();
            if (value is null) DropGraphBehind();          // S6.83j J9: gone somewhere else, not back
            Raise(nameof(IsDetailOpen)); RaiseBoardFlags();
        }
    }

    // ------------------------------------------------------------ S6.83j J9 A: back from a note opened in the graph
    private GraphViewModel? _graphBehind;

    /// <summary>The note page's 返回: back to the graph it was opened from (same place, zoom and filters), else to all notes.</summary>
    public void CloseDetail() => Leave(CloseDetailNow);

    private void CloseDetailNow()
    {
        var behind = _graphBehind;
        var from = _detail?.Entry.DocumentId;
        _graphBehind = null;
        Detail = null;
        if (behind is null) return;
        behind.ReturnedFrom = from;
        Graph = behind;
    }

    /// <summary>Alt+← and the mouse's back button on the notes screen: true when they went back to the graph.</summary>
    public bool TryBackToGraph()
    {
        if (_detail is null || _graphBehind is null) return false;
        CloseDetail();
        return true;
    }

    public bool HasGraphBehind => _graphBehind is not null;

    private void DropGraphBehind()
    {
        var g = _graphBehind;
        _graphBehind = null;
        g?.Dispose();
    }

    /// <summary>S6.83j J5: where the graph keeps its colours and hidden groups.</summary>
    public string GraphColorsPath => Path.Combine(_env.DataDirectory, "graph_colors.json");
    internal NotesEnvironment Env => _env;

    /// <summary>S6.83j J8: 在新視窗開啟 (the shell sets it; without it the menu has no such line).</summary>
    public Action<NoteIndexEntry>? OpenInNewWindow { get; set; }

    /// <summary>The note page for a window of its own (read only; 返回 closes that window).</summary>
    public NoteDetailViewModel DetailForWindow(NoteIndexEntry entry, Action close) => new(entry, this, _env, _thumbs, close) { Language = Language };
    public bool IsDetailOpen => _detail is not null;
    public bool IsGridOpen => _detail is null && _import is null && _exchange is null && _graphVm is null && _boards is null && _canvas is null && _draft is null && _tasks is null && _leafbase is null && _doctor is null;

    // ------------------------------------------------------------ N5: whiteboards
    private BoardListViewModel? _boards;
    private CanvasViewModel? _canvas;
    public BoardListViewModel? Boards
    {
        get => _boards;
        private set { if (Set(ref _boards, value)) { Raise(nameof(IsBoardsOpen)); Raise(nameof(IsGridOpen)); RaiseKnowledgeFlags(); } }
    }
    public bool IsBoardsOpen => _boards is not null && _canvas is null && _detail is null;
    /// <summary>The open board. A note opened from it shows on top; back from the note returns to the board.</summary>
    public CanvasViewModel? Canvas
    {
        get => _canvas;
        private set { var old = _canvas; if (Set(ref _canvas, value)) { old?.Dispose(); RaiseBoardFlags(); } }
    }
    public bool IsCanvasOpen => _canvas is not null && _detail is null;
    public string? CanvasProblem { get; private set; }

    private void RaiseBoardFlags()
    {
        Raise(nameof(IsCanvasOpen)); Raise(nameof(IsBoardsOpen)); Raise(nameof(IsGridOpen)); RaiseKnowledgeFlags();
    }

    /// <summary>☰ 白板: the boards found in the notes folders, and "新白板".</summary>
    public BoardListViewModel OpenBoards()
    {
        Detail = null; Graph = null; Import = null;
        IsMenuOpen = false;
        Tasks = null; Leafbase = null;          // LN3
        var vm = new BoardListViewModel(this) { Language = Language };
        Boards = vm;
        return vm;
    }

    public void CloseBoards() => Boards = null;

    /// <summary>Opens a .tncanvas (editable) or .canvas (read-only JSON Canvas preview). Reading is in the background;
    /// a board that cannot be read is not opened and the reason is shown.</summary>
    public async Task<CanvasViewModel?> OpenBoardAsync(NoteIndexEntry entry)
    {
        string path = entry.Path;
        SetStatus("notes.status.opening_board");
        try
        {
            var (session, sha) = await Task.Run<(Notes.Canvas.CanvasSession, string)>(() =>
            {
                if (entry.Kind == ".canvas")
                    return (Notes.Canvas.CanvasSession.ReadOnlyFrom(Notes.Canvas.JsonCanvas.ReadPreview(path)), "");
                string before = Notes.Canvas.CanvasFiles.Hash(path);
                var loaded = Notes.Canvas.CanvasArchive.Load(path);
                return (Notes.Canvas.CanvasSession.From(loaded), before);
            });
            StatusText = "";
            CanvasProblem = null;
            return ShowCanvas(path, sha, session);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            CanvasProblem = ErrorLabel(ex, "error.read");
            SetStatus("notes.status.board_failed", ErrorLabel(ex, "error.read"));
            return null;
        }
    }

    internal async Task OpenNewBoardAsync(string path, string sha)
    {
        await RescanAsync();
        var loaded = await Task.Run(() => Notes.Canvas.CanvasArchive.Load(path));
        ShowCanvas(path, sha, Notes.Canvas.CanvasSession.From(loaded));
    }

    private CanvasViewModel ShowCanvas(string path, string sha, Notes.Canvas.CanvasSession session)
    {
        Detail = null; Graph = null; Import = null;
        IsMenuOpen = false;
        var vm = new CanvasViewModel(this, _env, _thumbs, path, sha, session) { Language = Language };
        Canvas = vm;
        Boards = null;
        CanvasOpened?.Invoke(vm);
        return vm;
    }

    /// <summary>UI thread, when a board is on screen (tests / smoke).</summary>
    public event Action<CanvasViewModel>? CanvasOpened;

    public void CloseCanvas() => Canvas = null;

    /// <summary>Double click on a note card of the board.</summary>
    internal void OpenEntryFromCanvas(NoteIndexEntry entry) => OpenEntry(entry);

    // ------------------------------------------------------------ width -> columns
    public static int ComputeColumns(double width) =>
        width < PhoneWidth ? 2 : Math.Clamp((int)((width - 24) / CardMinWidth), 2, 8);

    public void SetAvailableWidth(double width)
    {
        if (Math.Abs(width - _width) < 1) return;
        _width = width;
        Columns = ComputeColumns(width);
    }

    // ------------------------------------------------------------ loading
    /// <summary>Show the cached index at once, then refresh it in the background and swap the result in.</summary>
    public Task LoadAsync() => LoadCoreAsync(fromWatcher: false);

    private async Task LoadCoreAsync(bool fromWatcher)
    {
        if (IsLoading) return;
        IsLoading = true;
        SetStatus("notes.status.scanning");
        _previewCancel.Cancel();
        _previewCancel = new CancellationTokenSource();
        var token = _life.Token;
        var roots = Roots.ToList();
        try
        {
            if (_entries.Count == 0)
            {
                var cached = await Task.Run(() => NotesIndexStore.LoadOrEmpty(_env.IndexPath, out _), token);
                if (cached.Count > 0) SetEntries(cached);
            }
            IReadOnlyList<NoteIndexEntry> previous = _fullRescanNext ? [] : _entries;
            _fullRescanNext = false;
            var refresh = await Task.Run(() =>
            {
                var r = NotesIndexer.Refresh(roots, previous, _env.Recordings, token);
                try { Directory.CreateDirectory(_env.DataDirectory); NotesIndexStore.Save(_env.IndexPath, r.Entries); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }
                return r;
            }, token);
            // LN1: a watcher rescan that finds the same notes leaves the card list alone (rebuilding it would close an
            // open card menu and drop the cards under the pointer)
            bool same = fromWatcher && SameCards(refresh.Entries);
            if (same) _entries = refresh.Entries; else { SetEntries(refresh.Entries); CheckOpenNote(); }
            Watch(roots);
            if (refresh.Reloaded > 0) SetStatus("notes.status.updated", refresh.Reloaded); else StatusText = "";
            if (!same)
            {
                StartPreviews(_previewCancel.Token);
                if (NoteSearch.NormalizeQuery(SearchText) is not null) StartSearch();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            SetStatus("notes.status.scan_failed", ErrorLabel(ex, "error.read"));
        }
        finally { IsLoading = false; Raise(nameof(IsEmpty)); }
    }

    private static string CardKey(NoteIndexEntry e) => e.Path + "|" + e.Sha256 + "|" + e.MtimeUtcTicks + "|" + e.HasRecording;

    private bool SameCards(IReadOnlyList<NoteIndexEntry> entries) =>
        entries.Count == _entries.Count && entries.Count == _cards.Count && entries.All(e => _cards.ContainsKey(CardKey(e)));

    private void SetEntries(IReadOnlyList<NoteIndexEntry> entries)
    {
        _entries = entries;
        var now = _env.Now();
        var next = new Dictionary<string, NoteCardViewModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries)
        {
            string key = CardKey(e);
            next[key] = _cards.TryGetValue(key, out var old) ? old : new NoteCardViewModel(e, now) { Language = Language };
        }
        _cards.Clear();
        foreach (var kv in next) _cards[kv.Key] = kv.Value;
        PaintCards();
        ApplyView();
        KnowledgeEntriesChanged();          // LN3
    }

    /// <summary>S6.83l (K9 A): each note card gets its group's colour, the same as in the notes graph (and its colours
    /// changed there).</summary>
    internal void PaintCards()
    {
        var palette = GraphCategories.Build(_entries.Where(e => e.IsVerifiedNote), GraphColorSettings.Load(GraphColorsPath), k => Tx(k));
        foreach (var c in _cards.Values)
            c.Category = c.IsNote && palette.Of.TryGetValue(c.Entry.DocumentId, out int i) ? palette.Items[i] : null;
    }

    // ------------------------------------------------------------ filter / sort / search
    internal void ApplyView()
    {
        var now = _env.Now();
        string? q = NoteSearch.NormalizeQuery(SearchText);
        bool mixed = _documentCards.Count > 0;
        foreach (var c in _cards.Values) c.Mixed = mixed;
        IEnumerable<NoteCardViewModel> cards = _cards.Values.Concat(_documentCards);
        cards = _filter switch
        {
            NotesFilter.Recording => cards.Where(c => c.HasRecording),
            NotesFilter.Pdf => cards.Where(c => c.HasPdf),
            NotesFilter.Handwritten => _cards.Values,
            NotesFilter.Document => _documentCards,
            NotesFilter.Recent => cards.Where(c => c.Entry.ModifiedUtc is { } m && now - m <= TimeSpan.FromDays(7)),
            _ => cards,
        };
        if (q is not null)
            cards = cards.Where(c => c.Document is { } d ? Matches(d, q) : NoteSearch.MatchesEntry(c.Entry, q) || (_fullTextHits?.Contains(c.Entry.Path) ?? false));
        cards = _sort == NotesSort.Title
            ? cards.OrderBy(c => c.Entry.Title, StringComparer.CurrentCultureIgnoreCase).ThenBy(c => c.Entry.Path, StringComparer.OrdinalIgnoreCase)
            : cards.OrderByDescending(c => c.Entry.ModifiedUtc ?? DateTimeOffset.MinValue).ThenBy(c => c.Entry.Path, StringComparer.OrdinalIgnoreCase);
        _visible = cards.ToList();
        int total = Total;
        CountText = _visible.Count == total ? total.ToString(System.Globalization.CultureInfo.InvariantCulture) : $"{_visible.Count} / {total}";
        ListItems.Clear();
        foreach (var c in _visible) ListItems.Add(c);
        RebuildRows();
        Raise(nameof(IsEmpty));
        Raise(nameof(EmptyText));
        Raise(nameof(EmptyHintText));
    }

    private void RebuildRows()
    {
        Rows.Clear();
        for (int i = 0; i < _visible.Count; i += _columns)
            Rows.Add(new CardRow(_visible.Skip(i).Take(_columns).ToList(), _columns));
    }

    private void RaiseFilterFlags()
    {
        Raise(nameof(FilterAll)); Raise(nameof(FilterRecording)); Raise(nameof(FilterPdf)); Raise(nameof(FilterRecent));
        Raise(nameof(FilterHandwritten)); Raise(nameof(FilterDocument));
    }

    /// <summary>Title / preview match at once; the full text (same fields as test_notes' search) is checked in the
    /// background, note by note, and the list grows as hits come in. A new query cancels the old one.</summary>
    private void StartSearch()
    {
        _searchCancel.Cancel();
        _searchCancel = new CancellationTokenSource();
        var token = _searchCancel.Token;
        string? q = NoteSearch.NormalizeQuery(SearchText);
        _fullTextHits = q is null ? null : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ApplyView();
        if (q is null) return;
        var notes = _entries.Where(e => e.IsVerifiedNote && !NoteSearch.MatchesEntry(e, q)).ToList();
        _ = Task.Run(async () =>
        {
            await Task.Delay(200, token);   // typing pause
            var batch = new List<string>();
            foreach (var e in notes)
            {
                token.ThrowIfCancellationRequested();
                string? text = SearchableTextFor(e);
                if (text is not null && NoteSearch.MatchesText(text, q)) batch.Add(e.Path);
                if (batch.Count >= 20) Flush();
            }
            Flush();
            void Flush()
            {
                if (batch.Count == 0) return;
                var hits = batch.ToList();
                batch.Clear();
                Dispatcher.UIThread.Post(() =>
                {
                    if (token.IsCancellationRequested || _fullTextHits is null) return;
                    foreach (var h in hits) _fullTextHits.Add(h);
                    ApplyView();
                });
            }
        }, token).ContinueWith(_ => { }, TaskScheduler.Default);
    }

    private string? SearchableTextFor(NoteIndexEntry e)
    {
        if (_searchText.TryGetValue(e.Sha256, out var t)) return t;
        try
        {
            var loaded = NoteFiles.LoadVerified(e);
            t = NoteSearch.SearchableText(loaded.Document);
            _searchText[e.Sha256] = t;
            return t;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }

    // ------------------------------------------------------------ previews
    private void StartPreviews(CancellationToken token)
    {
        var todo = _visible.Concat(_cards.Values.Except(_visible))
            .Where(c => c.IsNote && c.Preview is null && !c.HasProblem).ToList();   // what is on screen first
        if (todo.Count == 0) return;
        string temp = Path.Combine(_env.DataDirectory, "tmp");
        _ = Task.Run(() =>
        {
            foreach (var card in todo)
            {
                if (token.IsCancellationRequested) return;
                PagePreviewModel? model = null;
                string? problemKey = null, problemArg = null;
                try
                {
                    var loaded = NoteFiles.LoadVerified(card.Entry);
                    _searchText.TryAdd(card.Entry.Sha256, NoteSearch.SearchableText(loaded.Document));
                    if (loaded.Document.Pages.Count > 0)
                    {
                        bool needsEngine = loaded.Document.Pages[0].PdfBackground is not null;
                        var engine = needsEngine ? _env.Engine.Get() : null;
                        model = PagePreviewModel.Build(loaded, 0, engine, _env.Engine.Problem, _thumbs, temp);
                    }
                }
                catch (InvalidDataException ex) when (ex.Message == "NOTE_CHANGED_SINCE_SCAN") { problemKey = "notes.preview.changed"; }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { problemKey = "notes.preview.failed"; problemArg = ErrorLabel(ex, "error.read"); }
                Dispatcher.UIThread.Post(() => { if (model is not null) card.Preview = model; if (problemKey is not null) card.SetProblem(problemKey, problemArg is null ? [] : [problemArg]); });
            }
        }, token).ContinueWith(_ => { }, TaskScheduler.Default);
    }

    // ------------------------------------------------------------ open / roots
    public void Open(NoteCardViewModel card)
    {
        if (card.Document is { } note) { _projectNotes?.Open(note.ProjectId, note.Id); return; }
        if (card.Entry.Kind is ".tncanvas" or ".canvas") { _ = OpenBoardAsync(card.Entry); return; }
        Detail = new NoteDetailViewModel(card.Entry, this, _env, _thumbs) { Language = Language };
    }

    internal void OpenEntry(NoteIndexEntry entry) => Leave(() => Detail = new NoteDetailViewModel(entry, this, _env, _thumbs) { Language = Language });

    /// <summary>After a save: the note is written, so open it again without asking.</summary>
    private void OpenEntryNow(NoteIndexEntry entry) => Detail = new NoteDetailViewModel(entry, this, _env, _thumbs) { Language = Language };

    /// <summary>S4.10 R6: the open screens and every card follow the language in place.</summary>
    protected override void OnLanguageChanged()
    {
        foreach (var card in _cards.Values.Concat(_documentCards)) card.Language = Language;
        if (Detail is not null) Detail.Language = Language;
        if (Graph is not null) Graph.Language = Language;
        if (Import is not null) Import.Language = Language;
        if (Exchange is not null) Exchange.Language = Language;
        if (Boards is not null) Boards.Language = Language;
        if (Canvas is not null) Canvas.Language = Language;
        if (Draft is not null) Draft.Language = Language;          // S6.83l
        if (Tasks is not null) Tasks.Language = Language;          // LN3
        if (Leafbase is not null) Leafbase.Language = Language;
        if (Doctor is not null) Doctor.Language = Language;          // LN4
        if (Backup is not null) Backup.Language = Language;
        PaintCards();          // S6.83l: the group names
    }

    // ------------------------------------------------------------ LN1 M7 A: notes changed by other programs
    private Markdown.MdWatcher? _watcher;
    private string _watchedRoots = "";
    private bool _fullRescanNext, _watchRescanPending;
    /// <summary>The folder watcher (tests).</summary>
    public Markdown.MdWatcher? Watcher => _watcher;
    /// <summary>How many rescans the watcher started (tests).</summary>
    public int WatchRescans { get; private set; }

    private void Watch(IReadOnlyList<string> roots)
    {
        if (!_env.WatchFolders || _life.IsCancellationRequested) return;
        string key = string.Join("|", roots);
        if (_watcher is not null && string.Equals(key, _watchedRoots, StringComparison.OrdinalIgnoreCase)) return;
        _watcher?.Dispose();
        _watchedRoots = key;
        _watcher = new Markdown.MdWatcher(roots, full => Dispatcher.UIThread.Post(() => _ = WatchRescanAsync(full)), _env.WatchQuiet);
    }

    private async Task WatchRescanAsync(bool full)
    {
        if (_life.IsCancellationRequested) return;
        if (full) _fullRescanNext = true;
        if (_watchRescanPending) return;          // one rescan waits behind a running one; more changes join it
        _watchRescanPending = true;
        try { WatchRescans++; await RescanAsync(fromWatcher: true); }
        finally { _watchRescanPending = false; }
    }

    // ------------------------------------------------------------ N3: after a save / new note
    /// <summary>Rescan even when a scan is already running (waits for it, then scans again).</summary>
    internal async Task RescanAsync(bool fromWatcher = false)
    {
        while (IsLoading) await Task.Delay(30);
        await LoadCoreAsync(fromWatcher);
    }

    /// <summary>After a save: rescan, reopen the note from the new index entry and show <paramref name="notice"/>.</summary>
    internal async Task ReopenAfterSaveAsync(Guid documentId, string notice, Notes.Edit.NoteWriteResult? result, bool stayIfMissing = false)
    {
        await RescanAsync();
        if (_entries.FirstOrDefault(e => e.IsLinkedNote && e.DocumentId == documentId) is { } entry)
        {
            OpenEntryNow(entry);
            if (Detail is { } d) d.Notice = notice;
        }
        else if (!stayIfMissing) Detail = null;
        if (result is not null) SaveFinished?.Invoke(result);
        else if (LastSave is { } last) SaveFinished?.Invoke(last);
    }

    public Notes.Edit.NoteWriteResult? LastSave { get; internal set; }
    /// <summary>UI thread, after a save and its rescan (tests and the smoke scenarios wait for it).</summary>
    public event Action<Notes.Edit.NoteWriteResult>? SaveFinished;
    public event Action<Notes.Edit.NewNoteResult>? NoteCreated;
    public event Action<IReadOnlyList<Notes.Edit.RestoreResult>>? RestoreFinished;
    internal void RaiseSaveFinished(Notes.Edit.NoteWriteResult r) => SaveFinished?.Invoke(r);
    internal void RaiseNoteCreated(Notes.Edit.NewNoteResult r) => NoteCreated?.Invoke(r);
    internal void RaiseRestoreFinished(IReadOnlyList<Notes.Edit.RestoreResult> r) => RestoreFinished?.Invoke(r);

    /// <summary>Backlinks for the detail page: the whole index (no drawing limit applies here).</summary>
    internal LinkGraph BuildGraph() => LinkGraph.Build(_entries, int.MaxValue);

    public string? AddRoot(string folder)
    {
        var list = Roots.Append(folder).ToList();
        if (NotesEnvironment.Validate(list) is not { } ok) return RootProblem("notes.root.duplicate");
        if (!Directory.Exists(folder)) return RootProblem("notes.root.missing");
        try { _env.SaveRoots(ok); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return RootProblem("notes.root.save_failed", ErrorLabel(ex, "error.write")); }
        _rootProblemKey = null;
        Roots.Clear();
        foreach (var r in ok) Roots.Add(r);
        _ = LoadAsync();
        return null;
    }

    private string? _rootProblemKey;
    private object?[] _rootProblemArgs = [];
    public string RootProblemText => _rootProblemKey is null ? "" : Tx(_rootProblemKey, _rootProblemArgs);
    private string RootProblem(string key, params object?[] args)
    {
        _rootProblemKey = key; _rootProblemArgs = args;
        return RootProblemText;
    }

    private void RemoveRoot(string folder)
    {
        var list = Roots.Where(r => !string.Equals(r, folder, StringComparison.OrdinalIgnoreCase)).ToList();
        try { _env.SaveRoots(list); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { SetStatus("notes.root.save_failed", ErrorLabel(ex, "error.write")); return; }
        Roots.Remove(folder);
        _ = LoadAsync();
    }

    public void Dispose()
    {
        _life.Cancel(); _searchCancel.Cancel(); _previewCancel.Cancel();
        _watcher?.Dispose();
        _detail?.Dispose();
        _import?.Dispose();
        _graphVm?.Dispose();
        _canvas?.Dispose();
    }
}
