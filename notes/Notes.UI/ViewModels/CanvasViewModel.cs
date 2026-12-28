using System.Collections.ObjectModel;
using Avalonia.Threading;
using DuplexScanPDF.Notes.Canvas;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Pdf;
using DuplexScanPDF.Notes.UI.Preview;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>What the surface shows on a card besides the board data: the note's current title and text, the PDF page
/// picture, and whether the source is still there (N5 ②: shown only, the board file is never changed for it).</summary>
public sealed class CanvasCardInfo
{
    public string Title { get; init; } = "";
    public string Body { get; init; } = "";
    public string Problem { get; set; } = "";
    public NoteIndexEntry? Note { get; init; }
    public PagePreviewModel? Picture { get; set; }
    /// <summary>Picture card: decoded (at most 480 px wide) off the UI thread.</summary>
    public Avalonia.Media.Imaging.Bitmap? Image { get; set; }
}

public sealed class PickNote(NoteIndexEntry entry) : NotesViewModelBase
{
    public NoteIndexEntry Entry { get; } = entry;
    public string Title => Entry.Title.Length > 0 ? Entry.Title : Tx("card.title.empty");
    public string Folder => System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(Entry.Path) ?? "");
}

public sealed record PickPdf(PdfCandidate Candidate)
{
    public string Name => Candidate.Name;
    public string Folder => System.IO.Path.GetDirectoryName(Candidate.Path) ?? "";
}

/// <summary>N5 whiteboard (PLAN 3.5). The board is a <see cref="CanvasSession"/> (undo / redo); the surface only
/// draws it and reports gestures. Notes and PDF pages are referenced, pictures copied in. Saving goes through
/// <see cref="CanvasFiles.Save"/> on a background thread; the notes and PDFs on the board are never written.
/// A JSON Canvas file opens read-only (NC-D5).</summary>
public sealed class CanvasViewModel : NotesViewModelBase, IDisposable
{
    private readonly AllNotesViewModel _owner;
    private readonly NotesEnvironment _env;
    private readonly ThumbnailCache _thumbs;
    private readonly CancellationTokenSource _life = new();
    private string _sha;
    private string _status = "", _pickerQuery = "", _editText = "", _titleEdit;
    private string? _statusKey, _pdfListStatusKey;
    private object?[] _statusArgs = [], _pdfListStatusArgs = [];
    private readonly List<(string Key, object?[] Args)> _pdfListParts = [];
    private string _pdfListStatus = "";
    private bool _saving, _notePicker, _pdfPicker, _askLeave, _isPdfListLoading;
    private string? _pdfListError;
    private CancellationTokenSource? _pdfListCts;
    private int _pdfPage = 1;
    private readonly Dictionary<string, CanvasCardInfo> _info = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Key, object?[] Args)> _cardTitles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Key, object?[] Args)> _cardProblems = new(StringComparer.Ordinal);

    public CanvasViewModel(AllNotesViewModel owner, NotesEnvironment env, ThumbnailCache thumbs, string path, string sha, CanvasSession session)
    {
        _owner = owner; _env = env; _thumbs = thumbs;
        Path = path; _sha = sha; Session = session;
        _titleEdit = session.Document.Title;
        BackCommand = new RelayCommand(Back);
        SaveCommand = new RelayCommand(() => _ = SaveAsync(), () => !IsReadOnly && !_saving);
        UndoCommand = new RelayCommand(() => Do(() => Session.Undo()), () => Session.CanUndo && !IsReadOnly);
        RedoCommand = new RelayCommand(() => Do(() => Session.Redo()), () => Session.CanRedo && !IsReadOnly);
        DeleteCommand = new RelayCommand(DeleteSelected, () => Selected.Count > 0 && !IsReadOnly);
        AddTextCommand = new RelayCommand(() => AddText("新的文字卡"), () => !IsReadOnly); // file text (D144)
        OpenNotePickerCommand = new RelayCommand(() => { IsPdfPickerOpen = false; IsNotePickerOpen = !IsNotePickerOpen; RefreshPicker(); }, () => !IsReadOnly);
        OpenPdfPickerCommand = new RelayCommand(() => { IsNotePickerOpen = false; IsPdfPickerOpen = !IsPdfPickerOpen; RefreshPdfList(); }, () => !IsReadOnly);
        PickNoteCommand = new RelayCommand(p => { if (p is PickNote n) AddNote(n.Entry); });
        PickPdfCommand = new RelayCommand(p => { if (p is PickPdf f) _ = AddPdfPageAsync(f.Candidate.Path, PdfPage - 1); });
        GroupCommand = new RelayCommand(() => GroupSelected("群組"), () => !IsReadOnly); // file text (D144)
        ConnectCommand = new RelayCommand(ConnectSelected, () => Selected.Count == 2 && !IsReadOnly);
        AlignCommand = new RelayCommand(p => { if (Enum.TryParse<CanvasAlign>(p as string, out var a)) Do(() => Session.Align(Selected.ToList(), a)); }, _ => Selected.Count >= 2 && !IsReadOnly);
        ApplyTextCommand = new RelayCommand(ApplyText, () => CanEditText);
        RenameCommand = new RelayCommand(() => { if (_titleEdit.Trim().Length > 0 && _titleEdit != Session.Document.Title) Do(() => Session.Rename(_titleEdit)); }, () => !IsReadOnly);
        ExportCommand = new RelayCommand(() => _ = ExportAsync());
        SaveAndLeaveCommand = new RelayCommand(() => _ = SaveAsync(leave: true));
        LeaveWithoutSavingCommand = new RelayCommand(() => { AskLeave = false; _owner.CloseCanvas(); });
        StayCommand = new RelayCommand(() => AskLeave = false);
        RefreshInfo();
    }

    public string Path { get; }
    public CanvasSession Session { get; }
    public bool IsReadOnly => Session.IsReadOnly;
    public string Title => Session.Document.Title;
    public string TitleEdit { get => _titleEdit; set => Set(ref _titleEdit, value ?? ""); }
    public string CountText => TxCount("canvas.count.cards", Session.Document.Nodes.Count) + Tx("canvas.count.separator") +
                               TxCount("canvas.count.links", Session.Document.Edges.Count) + (Session.IsDirty ? Tx("canvas.count.unsaved") : "");
    public string ReadOnlyText => Tx("canvas.read_only");
    public string StatusText { get => _statusKey is null ? _status : Tx(_statusKey, _statusArgs); set { _statusKey = null; if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
    private void SetStatus(string key, params object?[] args) { _statusKey = key; _statusArgs = args; _status = Tx(key, args); Raise(nameof(StatusText)); Raise(nameof(HasStatus)); }
    public bool HasStatus => _status.Length > 0;
    public bool IsSaving { get => _saving; private set { if (Set(ref _saving, value)) Commands(); } }
    public HashSet<string> Selected { get; } = new(StringComparer.Ordinal);
    public string SelectionText => Selected.Count == 0 ? Tx("canvas.selection.none") : TxCount("canvas.selection.count", Selected.Count);
    public string EmptyText => IsReadOnly ? Tx("canvas.empty.read_only") : Tx("canvas.empty.editable");
    public string NoteCardFallback => Tx("canvas.card.note");
    public string PdfCardFallback => Tx("canvas.card.pdf_page");
    public string ImageCardFallback => Tx("canvas.card.image");
    public string PreparingPageText => Tx("canvas.card.preparing");

    protected override void OnLanguageChanged()
    {
        foreach (var item in PickerItems) item.Language = Language;
        Changed?.Invoke();
    }
    /// <summary>The surface redraws on this (board changed, selection changed, a picture arrived).</summary>
    public event Action? Changed;
    public event Action<string>? Saved;
    public IReadOnlyDictionary<string, CanvasCardInfo> Info => _info;
    public string CardTitle(string id, CanvasCardInfo info) => _cardTitles.TryGetValue(id, out var value) ? Tx(value.Key, value.Args) : info.Title;
    public string CardProblem(string id, CanvasCardInfo info) => _cardProblems.TryGetValue(id, out var value) ? Tx(value.Key, value.Args) : info.Problem;

    public RelayCommand BackCommand { get; }
    public RelayCommand SaveCommand { get; }
    public RelayCommand UndoCommand { get; }
    public RelayCommand RedoCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand AddTextCommand { get; }
    public RelayCommand OpenNotePickerCommand { get; }
    public RelayCommand OpenPdfPickerCommand { get; }
    public RelayCommand PickNoteCommand { get; }
    public RelayCommand PickPdfCommand { get; }
    public RelayCommand GroupCommand { get; }
    public RelayCommand ConnectCommand { get; }
    public RelayCommand AlignCommand { get; }
    public RelayCommand ApplyTextCommand { get; }
    public RelayCommand RenameCommand { get; }
    public RelayCommand ExportCommand { get; }
    public RelayCommand SaveAndLeaveCommand { get; }
    public RelayCommand LeaveWithoutSavingCommand { get; }
    public RelayCommand StayCommand { get; }

    private void Commands()
    {
        foreach (var c in new[] { SaveCommand, UndoCommand, RedoCommand, DeleteCommand, ConnectCommand, AlignCommand, ApplyTextCommand })
            c.NotifyCanExecuteChanged();
    }

    private void Notify()
    {
        Raise(nameof(CountText)); Raise(nameof(Title)); Raise(nameof(SelectionText));
        Raise(nameof(CanEditText)); Raise(nameof(HasSelection));
        Commands();
        Changed?.Invoke();
    }

    /// <summary>Runs one board change; a refused change (invalid result) only shows why.</summary>
    private void Do(Action change)
    {
        try { change(); StatusText = ""; }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException) { SetStatus("canvas.status.no_change", ErrorLabel(ex)); }
        Selected.RemoveWhere(id => Session.Node(id) is null && Session.Document.Edges.All(e => e.Id != id));
        RefreshInfo();
        if (Selected.Count == 1 && Session.Node(Selected.First()) is { } n && n.Kind is "text" or "group") EditText = n.Kind == "text" ? n.Text ?? "" : n.Label ?? "";
        Notify();
    }

    // ------------------------------------------------------------ selection (from the surface)
    public bool HasSelection => Selected.Count > 0;

    public void Select(IEnumerable<string> ids, bool add = false)
    {
        if (!add) Selected.Clear();
        foreach (var id in ids) Selected.Add(id);
        if (Selected.Count == 1 && Session.Node(Selected.First()) is { } n && n.Kind is "text" or "group")
            EditText = n.Kind == "text" ? n.Text ?? "" : n.Label ?? "";
        Notify();
    }

    public void Toggle(string id)
    {
        if (!Selected.Remove(id)) Selected.Add(id);
        Notify();
    }

    public void SelectAll() => Select(Session.Document.Nodes.Select(n => n.Id));

    /// <summary>Cards fully inside a rectangle in board coordinates (box selection).</summary>
    public void SelectRect(double x0, double y0, double x1, double y1, bool add = false)
    {
        double l = Math.Min(x0, x1), r = Math.Max(x0, x1), t = Math.Min(y0, y1), b = Math.Max(y0, y1);
        Select(Session.Document.Nodes.Where(n => n.X >= l && n.Y >= t && n.X + n.W <= r && n.Y + n.H <= b).Select(n => n.Id), add);
    }

    /// <summary>A drag ended: one undo step for the whole move (groups take their members).</summary>
    public void MoveSelected(double dx, double dy)
    {
        if (IsReadOnly || Selected.Count == 0 || (Math.Abs(dx) < 0.01 && Math.Abs(dy) < 0.01)) return;
        var ids = Selected.ToList();
        Do(() => Session.Move(ids, dx, dy));
    }

    public void Nudge(double dx, double dy) => MoveSelected(dx, dy);

    /// <summary>Double click: a note card opens the note; a text card or group puts its text in the edit box.</summary>
    public void Activate(string id)
    {
        if (Session.Node(id) is not { } n) return;
        if (n.Kind == "note" && _info.TryGetValue(id, out var info) && info.Note is { } entry) { _owner.OpenEntryFromCanvas(entry); return; }
        if (n.Kind is "text" or "group") Select([id]);
    }

    // ------------------------------------------------------------ text of a text card / group label
    public bool CanEditText => !IsReadOnly && Selected.Count == 1 && Session.Node(Selected.First()) is { Kind: "text" or "group" };
    public string EditText { get => _editText; set => Set(ref _editText, value ?? ""); }

    private void ApplyText()
    {
        if (!CanEditText) return;
        string id = Selected.First();
        Do(() => Session.SetText(id, EditText));
    }

    // ------------------------------------------------------------ add
    /// <summary>Where new cards go: right of everything (or the origin on an empty board).</summary>
    private (double X, double Y) FreeSpot()
    {
        var nodes = Session.Document.Nodes;
        if (nodes.Count == 0) return (0, 0);
        double right = nodes.Max(n => n.X + n.W), top = nodes.Min(n => n.Y);
        return (right + 60, top);
    }

    public CanvasNode? AddText(string text)
    {
        var (x, y) = FreeSpot();
        CanvasNode? node = null;
        Do(() => node = Session.AddText(text, x, y));
        if (node is not null) Select([node.Id]);
        return node;
    }

    public CanvasNode? AddNote(NoteIndexEntry entry)
    {
        var (x, y) = FreeSpot();
        CanvasNode? node = null;
        Do(() => node = Session.AddNote(entry.DocumentId, Hint(entry.Path), x, y));
        IsNotePickerOpen = false;
        if (node is not null) Select([node.Id]);
        return node;
    }

    public CanvasNode? AddImageBytes(byte[] data)
    {
        var (x, y) = FreeSpot();
        CanvasNode? node = null;
        Do(() => node = Session.AddImage(data, x, y));
        if (node is not null) Select([node.Id]);
        return node;
    }

    public async Task<CanvasNode?> AddImageFileAsync(string file)
    {
        try
        {
            byte[] data = await Task.Run(() => SafeRead(file));
            return AddImageBytes(data);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            SetStatus("canvas.status.image_failed", ex.Message == "File exceeds size limit." ? Tx("canvas.status.image_too_large") : ErrorLabel(ex, "error.read"));
            return null;
        }
    }

    private static byte[] SafeRead(string file)
    {
        var info = new FileInfo(file);
        if (info.Length > CanvasArchive.MaxAssetBytes) throw new InvalidDataException("File exceeds size limit.");
        return File.ReadAllBytes(file);
    }

    /// <summary>A PDF page card: the engine checks the PDF (pages, SHA-256) in the background; the PDF is not copied.</summary>
    public async Task<CanvasNode?> AddPdfPageAsync(string pdf, int page)
    {
        var engine = await Task.Run(_env.Engine.Get);
        if (engine is null) { SetStatus("canvas.status.engine_needed", _env.Engine.Problem ?? Tx("canvas.status.engine_missing")); return null; }
        SetStatus("canvas.status.pdf_checking");
        Engine.PdfFacts facts;
        try { facts = await Task.Run(() => engine.Inspect(pdf)); }
        catch (Exception ex) when (ex is Engine.EngineException or IOException or UnauthorizedAccessException or InvalidDataException)
        { SetStatus("canvas.status.pdf_unusable", ErrorLabel(ex, "error.read")); return null; }
        if (facts.NeedsPassword) { SetStatus("canvas.status.pdf_password"); return null; }
        if (page < 0 || page >= facts.Pages || page > 99) { SetStatus("canvas.status.pdf_page_limit", facts.Pages); return null; }
        var size = facts.PageSizes[page];
        double w = 240, h = size.Width > 0 ? Math.Round(240 * size.Height / size.Width) : 320;
        var (x, y) = FreeSpot();
        CanvasNode? node = null;
        Do(() => node = Session.AddPdfPage(Hint(pdf), facts.Sha256, page, x, y, w, h));
        IsPdfPickerOpen = false;
        if (node is not null) Select([node.Id]);
        return node;
    }

    /// <summary>Path hint: relative to the board's folder when the file is under it, otherwise the full path.</summary>
    private string Hint(string file)
    {
        string dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path)) ?? "";
        string rel = System.IO.Path.GetRelativePath(dir, file);
        return rel.StartsWith("..", StringComparison.Ordinal) || System.IO.Path.IsPathRooted(rel) ? System.IO.Path.GetFullPath(file) : rel;
    }

    private void GroupSelected(string label)
    {
        var ids = Selected.ToList();
        var (x, y) = FreeSpot();
        CanvasNode? g = null;
        Do(() => g = Session.AddGroup(label, "#4A7BD0", ids, x, y));
        if (g is not null) Select([g.Id]);
    }

    private void ConnectSelected()
    {
        if (Selected.Count != 2) return;
        var ids = Selected.ToList();
        Do(() => Session.Connect(ids[0], ids[1]));
    }

    private void DeleteSelected()
    {
        var ids = Selected.ToList();
        Do(() => Session.Delete(ids));
        Selected.Clear();
        Notify();
    }

    // ------------------------------------------------------------ pickers
    public bool IsNotePickerOpen { get => _notePicker; set => Set(ref _notePicker, value); }
    public bool IsPdfPickerOpen { get => _pdfPicker; set => Set(ref _pdfPicker, value); }
    public string PickerQuery { get => _pickerQuery; set { if (Set(ref _pickerQuery, value ?? "")) RefreshPicker(); } }
    public ObservableCollection<PickNote> PickerItems { get; } = [];
    public ObservableCollection<PickPdf> PdfItems { get; } = [];
    public int PdfPage { get => _pdfPage; set => Set(ref _pdfPage, Math.Clamp(value, 1, 100)); }
    public string PdfListStatus { get => _pdfListParts.Count > 0 ? string.Concat(_pdfListParts.Select(p => Tx(p.Key, p.Args))) : _pdfListStatusKey is null ? _pdfListStatus : Tx(_pdfListStatusKey, _pdfListStatusArgs); private set { _pdfListParts.Clear(); _pdfListStatusKey = null; if (Set(ref _pdfListStatus, value)) Raise(nameof(HasPdfListStatus)); } }
    private void SetPdfListStatus(string key, params object?[] args) { _pdfListParts.Clear(); _pdfListStatusKey = key; _pdfListStatusArgs = args; _pdfListStatus = Tx(key, args); Raise(nameof(PdfListStatus)); Raise(nameof(HasPdfListStatus)); }
    private void AddPdfListPart(string key, params object?[] args) { _pdfListParts.Add((key, args)); _pdfListStatus = PdfListStatus; Raise(nameof(PdfListStatus)); Raise(nameof(HasPdfListStatus)); }
    public bool HasPdfListStatus => !string.IsNullOrEmpty(PdfListStatus);
    public bool IsPdfListLoading { get => _isPdfListLoading; private set => Set(ref _isPdfListLoading, value); }
    public string? PdfListError { get => _pdfListError; private set => Set(ref _pdfListError, value); }
    internal Task? LastPdfListTask { get; private set; }

    private void RefreshPicker()
    {
        PickerItems.Clear();
        string q = _pickerQuery.Trim();
        foreach (var e in _owner.Entries.Where(e => e.IsVerifiedNote && (q.Length == 0 || e.Title.Contains(q, StringComparison.OrdinalIgnoreCase)))
                     .OrderByDescending(e => e.ModifiedUtc ?? DateTimeOffset.MinValue).Take(50))
            PickerItems.Add(new PickNote(e) { Language = Language });
    }

    internal void RefreshPdfList(Func<IEnumerable<string>, PdfImportPreflight.PdfListResult>? lister = null)
    {
        _pdfListCts?.Cancel();
        _pdfListCts?.Dispose();
        _pdfListCts = null;

        PdfItems.Clear();
        PdfListError = null;

        if (!IsPdfPickerOpen)
        {
            PdfListStatus = "";
            IsPdfListLoading = false;
            return;
        }

        var cts = new CancellationTokenSource();
        _pdfListCts = cts;
        var token = cts.Token;

        IsPdfListLoading = true;
        SetPdfListStatus("canvas.pdf_list.searching");

        var folders = PdfSourceFolders.Load(_env.PdfSourcesPath).Concat(_owner.Roots).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var listerFunc = lister ?? (f => PdfImportPreflight.ListWithDetails(f));

        LastPdfListTask = Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            return listerFunc(folders);
        }, token).ContinueWith(t =>
        {
            if (t.IsFaulted) _ = t.Exception; // observed even when the result is no longer wanted
            if (token.IsCancellationRequested) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (token.IsCancellationRequested) return;
                IsPdfListLoading = false;
                if (t.IsFaulted)
                {
                    var ex = t.Exception?.Flatten().InnerException ?? t.Exception;
                    PdfListError = ex?.Message ?? Tx("canvas.pdf_list.read_failed");
                    // The message can contain full paths; it stays in PdfListError for diagnostics, not on screen.
                    SetPdfListStatus(ex is UnauthorizedAccessException
                        ? "canvas.pdf_list.denied"
                        : ex is IOException
                        ? "canvas.pdf_list.io_failed"
                        : "canvas.pdf_list.failed");
                    PdfItems.Clear();
                }
                else if (t.IsCompletedSuccessfully)
                {
                    PdfItems.Clear();
                    var result = t.Result;
                    foreach (var c in result.Candidates.Take(200)) PdfItems.Add(new PickPdf(c));
                    PdfListStatus = "";
                    if (result.UnreadableFolders > 0) AddPdfListPart("canvas.pdf_list.unreadable", result.UnreadableFolders);
                    if (PdfItems.Count == 0) AddPdfListPart(result.UnreadableFolders > 0 ? "canvas.pdf_list.rest_empty" : "canvas.pdf_list.empty");
                    else if (result.UnreadableFolders > 0) AddPdfListPart("canvas.pdf_list.incomplete");
                }
            });
        }, TaskScheduler.Default);
    }

    // ------------------------------------------------------------ card information (titles, states, pictures)
    /// <summary>Current titles and states from the index; PDF pages are checked and drawn in the background.</summary>
    private void RefreshInfo()
    {
        var doc = Session.Document;
        var entries = _owner.Entries;
        var byId = entries.Where(e => e.IsVerifiedNote).GroupBy(e => e.DocumentId).ToDictionary(g => g.Key, g => g.First());
        foreach (var n in doc.Nodes)
        {
            if (n.Kind == "note")
            {
                byId.TryGetValue(n.DocumentId!.Value, out var e);
                if (e is null) _cardTitles[n.Id] = ("canvas.card.note_missing", []);
                else if (e.Title.Length == 0) _cardTitles[n.Id] = ("card.title.empty", []);
                else _cardTitles.Remove(n.Id);
                if (e is null) _cardProblems[n.Id] = ("canvas.card.note_problem", []);
                else _cardProblems.Remove(n.Id);
                _info[n.Id] = new CanvasCardInfo
                {
                    Title = e?.Title ?? "",
                    Body = e?.PreviewText ?? "",
                    Problem = e is null ? Tx("canvas.card.note_problem") : "",
                    Note = e,
                };
            }
            else if (n.Kind == "pdfPage" && !_info.ContainsKey(n.Id))
            {
                _cardTitles[n.Id] = ("canvas.card.pdf_title", [System.IO.Path.GetFileName(n.PathHint), n.Page + 1]);
                _info[n.Id] = new CanvasCardInfo { Title = Tx("canvas.card.pdf_title", System.IO.Path.GetFileName(n.PathHint), n.Page + 1) };
                StartPdfPicture(n);
            }
            else if (n.Kind == "image" && !_info.ContainsKey(n.Id) && Session.Assets.TryGetValue(n.AssetId!, out var bytes))
            {
                _cardTitles[n.Id] = ("canvas.card.image", []);
                var info = new CanvasCardInfo { Title = Tx("canvas.card.image") };
                _info[n.Id] = info;
                string id = n.Id;
                _ = Task.Run(() =>
                {
                    try { using var ms = new MemoryStream(bytes, writable: false); return Avalonia.Media.Imaging.Bitmap.DecodeToWidth(ms, 480); }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException or IOException) { return null; }
                }).ContinueWith(t =>
                {
                    if (!t.IsCompletedSuccessfully) return;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (t.Result is null) { info.Problem = Tx("canvas.card.image_problem"); _cardProblems[id] = ("canvas.card.image_problem", []); }
                        else info.Image = t.Result;
                        Changed?.Invoke();
                    });
                }, TaskScheduler.Default);
            }
        }
        foreach (var gone in _info.Keys.Where(k => Session.Node(k) is null).ToList())
        {
            _info.Remove(gone); _cardTitles.Remove(gone); _cardProblems.Remove(gone);
        }
    }

    private Task _pdfChain = Task.CompletedTask;
    private readonly Dictionary<string, (long Length, DateTime Written, string Sha)> _hashes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>PDF page pictures are made one at a time on a background chain (one engine, hashes reused per file).</summary>
    private void StartPdfPicture(CanvasNode n)
    {
        string id = n.Id, hint = n.PathHint!, sha = n.Sha256!;
        int page = n.Page!.Value;
        string boardDir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path)) ?? "";
        var token = _life.Token;
        _pdfChain = _pdfChain.ContinueWith(_ =>
        {
            if (token.IsCancellationRequested) return;
            var engine = _env.Engine.Get();
            string pdf = System.IO.Path.GetFullPath(System.IO.Path.IsPathFullyQualified(hint) ? hint : System.IO.Path.Combine(boardDir, hint));
            string title = Tx("canvas.card.pdf_title", System.IO.Path.GetFileName(pdf), page + 1);
            string? problemKey = null;
            object?[] problemArgs = [];
            CanvasCardInfo info;
            try
            {
                if (!File.Exists(pdf)) { problemKey = "canvas.card.pdf_missing"; info = new CanvasCardInfo { Title = title, Problem = Tx(problemKey) }; }
                else if (!string.Equals(CachedHash(pdf), sha, StringComparison.OrdinalIgnoreCase)) { problemKey = "canvas.card.pdf_changed"; info = new CanvasCardInfo { Title = title, Problem = Tx(problemKey) }; }
                else if (engine is null) { problemKey = "canvas.card.pdf_no_engine"; info = new CanvasCardInfo { Title = title, Problem = Tx(problemKey) }; }
                else
                {
                    var facts = engine.Inspect(pdf);
                    var size = facts.PageSizes[page];
                    var (w, h) = ThumbnailCache.Fit(size.Width, size.Height, 320);
                    string key = ThumbnailCache.MakeKey(sha.ToLowerInvariant(), page, w, h);
                    var rendered = _thumbs.TryGet(key);
                    if (rendered is null)
                    {
                        rendered = engine.Render(pdf, page, w, h);
                        try { _thumbs.Put(key, rendered); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
                    }
                    info = new CanvasCardInfo { Title = title, Picture = new PagePreviewModel { Width = size.Width, Height = size.Height, PdfBackground = rendered } };
                }
            }
            catch (Exception ex) when (ex is Engine.EngineException or IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            { problemKey = "canvas.card.pdf_problem"; problemArgs = [ErrorLabel(ex, "error.read")]; info = new CanvasCardInfo { Title = title, Problem = Tx(problemKey, problemArgs) }; }
            if (token.IsCancellationRequested) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (Session.Node(id) is null) return;
                _info[id] = info;
                if (problemKey is null) _cardProblems.Remove(id);
                else _cardProblems[id] = (problemKey, problemArgs);
                PicturesDone++;
                Changed?.Invoke();
            });
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    private string CachedHash(string pdf)
    {
        var fi = new FileInfo(pdf);
        if (_hashes.TryGetValue(pdf, out var h) && h.Length == fi.Length && h.Written == fi.LastWriteTimeUtc) return h.Sha;
        string sha = SafeHash(pdf);
        _hashes[pdf] = (fi.Length, fi.LastWriteTimeUtc, sha);
        return sha;
    }

    /// <summary>PDF page pictures (or their problems) that have arrived (tests / smoke).</summary>
    public int PicturesDone { get; private set; }

    private static string SafeHash(string path)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(s));
    }

    // ------------------------------------------------------------ save / export / leave
    public async Task<bool> SaveAsync(bool leave = false)
    {
        if (IsReadOnly || _saving) return false;
        IsSaving = true;
        SetStatus("canvas.status.saving");
        int version = Session.Version;
        string expected = _sha;
        try
        {
            _sha = await Task.Run(() => CanvasFiles.Save(Session, Path, expected));
            if (Session.Version != version) Session.IsDirty = true;   // changed while saving
            SetStatus("canvas.status.saved");
            Notify();
            Saved?.Invoke(Path);
            _ = _owner.RescanAsync();
            if (leave) { AskLeave = false; _owner.CloseCanvas(); }
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (ex.Message == "CANVAS_CHANGED_SINCE_OPEN") SetStatus("canvas.status.changed");
            else SetStatus("canvas.status.save_failed", ErrorLabel(ex, "error.write"));
            return false;
        }
        finally { IsSaving = false; }
    }

    public string? LastExport { get; private set; }

    public async Task ExportAsync()
    {
        string folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path)) ?? _owner.ImportTargetFolder;
        var doc = Session.Document;
        var assets = Session.UsedAssets();
        var entries = _owner.Entries;
        try
        {
            var r = await Task.Run(() => JsonCanvas.Export(doc, assets, folder, entries, Path));
            LastExport = r.CanvasPath;
            SetStatus("canvas.status.exported", System.IO.Path.GetFileName(r.CanvasPath), r.FilesWritten.Count);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        { SetStatus("canvas.status.export_failed", ErrorLabel(ex, "error.write")); }
    }

    public bool AskLeave { get => _askLeave; set => Set(ref _askLeave, value); }

    private void Back()
    {
        if (Session.IsDirty && !IsReadOnly) { AskLeave = true; return; }
        _owner.CloseCanvas();
    }

    public void Dispose()
    {
        _life.Cancel();
        _pdfListCts?.Cancel();
        _pdfListCts?.Dispose();
    }
}

/// <summary>☰ 白板: the boards the index found (.tncanvas, and .canvas shown read-only) plus "新白板".</summary>
public sealed class BoardListViewModel : NotesViewModelBase
{
    private readonly AllNotesViewModel _owner;
    private string _newTitle = "", _status = "";
    private string? _statusKey;
    private object?[] _statusArgs = [];

    public BoardListViewModel(AllNotesViewModel owner)
    {
        _owner = owner;
        _newTitle = NotesText.Get(owner.Language, "boards.name.default");
        foreach (var e in owner.Entries.Where(e => e.Kind is ".tncanvas" or ".canvas").OrderByDescending(e => e.ModifiedUtc ?? DateTimeOffset.MinValue))
            Boards.Add(new NoteCardViewModel(e, DateTimeOffset.Now) { Language = owner.Language });
        OpenCommand = new RelayCommand(p => { if (p is NoteCardViewModel c) _ = owner.OpenBoardAsync(c.Entry); });
        NewCommand = new RelayCommand(() => _ = CreateAsync());
        BackCommand = new RelayCommand(owner.CloseBoards);
    }

    public ObservableCollection<NoteCardViewModel> Boards { get; } = [];
    public bool IsEmpty => Boards.Count == 0;
    public string NewTitle { get => _newTitle; set => Set(ref _newTitle, value ?? ""); }
    public string FolderText => Tx("boards.folder", _owner.ImportTargetFolder);
    public string StatusText { get => _statusKey is null ? _status : Tx(_statusKey, _statusArgs); set { _statusKey = null; Set(ref _status, value); } }
    public RelayCommand OpenCommand { get; }
    public RelayCommand NewCommand { get; }
    public RelayCommand BackCommand { get; }

    public async Task CreateAsync()
    {
        string folder = _owner.ImportTargetFolder, title = NewTitle;
        try
        {
            var (path, sha) = await Task.Run(() => CanvasFiles.CreateNew(folder, title));
            await _owner.OpenNewBoardAsync(path, sha);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        { _statusKey = "boards.create.failed"; _statusArgs = [ErrorLabel(ex, "error.write")]; Raise(nameof(StatusText)); }
    }

    protected override void OnLanguageChanged()
    {
        foreach (var board in Boards) board.Language = Language;
        // The default is editable UI text; preserve a title the user has already typed.
        // S6.58 (agy #6): the default name in any of the 55 languages
        if (DuplexScanPDF.Dsp.UiLanguages.All.Any(l => _newTitle == NotesText.Get(l.Code, "boards.name.default")))
            NewTitle = Tx("boards.name.default");
    }
}
