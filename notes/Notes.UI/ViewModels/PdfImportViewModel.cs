using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Pdf;
using DuplexScanPDF.Notes.UI.Preview;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>One row of "選擇要變成筆記的 PDF" (PLAN 3.2): name, date, size at once; the engine check and the first-page
/// thumbnail arrive later. Over a limit (D3): listed, not selectable, with the reason.</summary>
public sealed class PdfRowViewModel : NotesViewModelBase
{
    private PdfImportVerdict? _verdict;
    private PagePreviewModel? _thumb;

    public PdfRowViewModel(PdfCandidate c)
    {
        Candidate = c;
        _verdict = c.QuickVerdict;
    }

    public PdfCandidate Candidate { get; }
    public string Name => Candidate.Name;
    public string Path => Candidate.Path;
    public string DateText => Candidate.ModifiedUtc.ToLocalTime().ToString(Tx("import.row.date_format"), NotesText.Culture(Language));
    public string SizeText => Candidate.Size >= 1024 * 1024
        ? (Candidate.Size / 1024.0 / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB"
        : Math.Max(1, (int)Math.Round(Candidate.Size / 1024.0)).ToString(CultureInfo.InvariantCulture) + " KB";

    public PdfImportVerdict? Verdict
    {
        get => _verdict;
        internal set { if (Set(ref _verdict, value)) { Raise(nameof(CanSelect)); Raise(nameof(ReasonText)); Raise(nameof(UnselectableReason)); Raise(nameof(AccessibleName)); Raise(nameof(HasReason)); Raise(nameof(IsChecking)); Raise(nameof(PagesText)); } }
    }
    public bool IsChecking => _verdict is null;
    public bool CanSelect => _verdict is { Ok: true };
    public bool HasReason => _verdict is { Ok: false };
    public string ReasonText => _verdict is { Ok: false } v ? TxMessage(v.Text, v.Message) : "";
    public string UnselectableReason => HasReason ? Tx("import.row.cannot_select", ReasonText) : "";
    public string PagesText => _verdict is { Ok: true, Pages: > 0 } v ? TxCount("import.row.pages", v.Pages) : _verdict is null ? Tx("import.row.checking") : "";

    private bool _isSelected;
    public bool IsSelected { get => _isSelected; internal set => Set(ref _isSelected, value); }
    public PagePreviewModel? Thumbnail { get => _thumb; internal set { if (Set(ref _thumb, value)) Raise(nameof(HasThumbnail)); } }
    public bool HasThumbnail => _thumb is not null;
    public string AccessibleName => CanSelect ? Tx("import.row.accessible", Name, DateText, SizeText) : Tx("import.row.accessible_unselectable", Name, ReasonText);
}

/// <summary>N2 "匯入 PDF": PDF → a NEW note (D2), saved in the first notes folder under the PDF's name (NC-D9).
/// Listing, engine checks, thumbnails and the import itself run on background threads; the UI thread only swaps
/// finished values in (GUI pause &lt; 1.5 s). The source PDF is only read.</summary>
public sealed class PdfImportViewModel : NotesViewModelBase, IDisposable
{
    public const int ThumbBox = 96;
    private readonly AllNotesViewModel _owner;
    private readonly NotesEnvironment _env;
    private readonly ThumbnailCache _thumbs;
    private readonly CancellationTokenSource _life = new();
    private CancellationTokenSource _scan = new();
    private PdfRowViewModel? _selected;
    private string _status = "", _result = "";
    private bool _busy, _listing, _isTruncated;
    private string _listWarning = "";
    private string? _statusKey;
    private object?[] _statusArgs = [];
    private PdfNoteResult? _resultMessage;
    private readonly List<(string Key, object?[] Args)> _warnings = [];
    private string? _folderProblemKey;
    private object?[] _folderProblemArgs = [];

    public PdfImportViewModel(AllNotesViewModel owner, NotesEnvironment env, ThumbnailCache thumbs, string targetFolder)
    {
        _owner = owner; _env = env; _thumbs = thumbs;
        TargetFolder = targetFolder;
        Folders = new ObservableCollection<string>(PdfSourceFolders.Load(env.PdfSourcesPath));
        ImportCommand = new RelayCommand(() => _ = ImportAsync(), () => _selected is { CanSelect: true } && !_busy);
        CancelCommand = new RelayCommand(() => _owner.CloseImport(), () => !_busy);
        SelectCommand = new RelayCommand(p => { if (p is PdfRowViewModel r && r.CanSelect) Selected = r; });
        RemoveFolderCommand = new RelayCommand(p => { if (p is string f) RemoveFolder(f); });
    }

    public ObservableCollection<string> Folders { get; }
    public ObservableCollection<PdfRowViewModel> Rows { get; } = [];
    public string TargetFolder { get; }
    public string FolderProblem => _folderProblemKey is null ? "" : Tx(_folderProblemKey, _folderProblemArgs);
    public bool HasFolderProblem => _folderProblemKey is not null;
    private string FolderError(string key, params object?[] args) { _folderProblemKey = key; _folderProblemArgs = args; Raise(nameof(FolderProblem)); Raise(nameof(HasFolderProblem)); return FolderProblem; }
    public string TargetText => Tx("import.target", TargetFolder);
    public RelayCommand ImportCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand SelectCommand { get; }
    public RelayCommand RemoveFolderCommand { get; }

    public PdfRowViewModel? Selected
    {
        get => _selected;
        set { if (value is { CanSelect: false }) return; var old = _selected; if (Set(ref _selected, value)) { if (old is not null) old.IsSelected = false; if (value is not null) value.IsSelected = true; ImportCommand.NotifyCanExecuteChanged(); Raise(nameof(SelectedText)); } }
    }
    public string SelectedText => _selected is null ? Tx("import.selected.none") : Tx("import.selected.name", _selected.Name);
    public string StatusText { get => _statusKey is null ? _status : Tx(_statusKey, _statusArgs); private set { _statusKey = null; if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
    public bool HasStatus => _status.Length > 0;
    public string ResultText { get => _resultMessage is null ? _result : TxMessage(_resultMessage.Text, _resultMessage.Message); private set { _resultMessage = null; if (Set(ref _result, value)) Raise(nameof(HasResult)); } }
    public bool HasResult => _result.Length > 0;
    public bool IsBusy { get => _busy; private set { if (Set(ref _busy, value)) { ImportCommand.NotifyCanExecuteChanged(); CancelCommand.NotifyCanExecuteChanged(); } } }
    public bool IsListing { get => _listing; private set => Set(ref _listing, value); }
    public bool IsTruncated { get => _isTruncated; private set => Set(ref _isTruncated, value); }
    /// <summary>Stays visible after the checks finish: the list is incomplete (over the limit, or a folder could not be read).</summary>
    public string ListWarning { get => _warnings.Count == 0 ? _listWarning : string.Join(" ", _warnings.Select(w => Tx(w.Key, w.Args))); private set { _warnings.Clear(); if (Set(ref _listWarning, value)) Raise(nameof(HasListWarning)); } }
    public bool HasListWarning => _listWarning.Length > 0;
    public bool IsEmpty => Rows.Count == 0 && !_listing;
    public string EmptyText => Folders.Count == 0
        ? Tx("import.empty.no_folders")
        : Tx("import.empty.no_pdf");

    private void SetStatus(string key, params object?[] args) { _statusKey = key; _statusArgs = args; _status = Tx(key, args); Raise(nameof(StatusText)); Raise(nameof(HasStatus)); }
    private void SetResult(PdfNoteResult result) { _resultMessage = result; _result = TxMessage(result.Text, result.Message); Raise(nameof(ResultText)); Raise(nameof(HasResult)); }
    private void AddWarning(string key, params object?[] args) { _warnings.Add((key, args)); _listWarning = ListWarning; Raise(nameof(ListWarning)); Raise(nameof(HasListWarning)); }
    protected override void OnLanguageChanged() { foreach (var row in Rows) row.Language = Language; }

    /// <summary>Raised on the UI thread when the list text is on screen (N2 ⑤: the 1 s check).</summary>
    public event Action? ListShown;

    // ------------------------------------------------------------ listing
    public Task RefreshAsync(IEnumerable<string>? extraFiles = null) => ListAsync(extraFiles?.ToList() ?? []);

    internal Task RefreshPreselectedAsync(string path)
    {
        _selectWhenChecked = Path.GetFullPath(path);
        return RefreshAsync([_selectWhenChecked]);
    }

    private async Task ListAsync(List<string> extraFiles)
    {
        _scan.Cancel();
        _scan = new CancellationTokenSource();
        var token = _scan.Token;
        IsListing = true;
        SetStatus("import.status.listing");
        var folders = Folders.ToList();
        var keepSelected = _selected?.Path;
        try
        {
            var (rows, isTruncated, totalCount, unreadable) = await Task.Run(() =>
            {
                var result = PdfImportPreflight.ListWithDetails(folders);
                var list = result.Candidates.ToList();
                foreach (string f in extraFiles)
                {
                    int existing = list.FindIndex(r => string.Equals(r.Path, f, StringComparison.OrdinalIgnoreCase));
                    if (existing >= 0)
                    {
                        var candidate = list[existing];
                        list.RemoveAt(existing);
                        list.Insert(0, candidate);
                        continue;
                    }
                    var info = new FileInfo(f);
                    if (!info.Exists) continue;
                    list.Insert(0, new PdfCandidate(info.FullName, info.Name, new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero), info.Length, PdfImportPreflight.QuickCheck(info.Length)));
                }
                return (list.Select(c => new PdfRowViewModel(c)).ToList(), result.IsTruncated, result.TotalFound, result.UnreadableFolders);
            }, token);
            if (token.IsCancellationRequested) return;
            Rows.Clear();
            foreach (var r in rows) { r.Language = Language; Rows.Add(r); }
            Selected = null;
            IsTruncated = isTruncated;
            _selectWhenChecked ??= keepSelected;
            if (rows.Count == 0) StatusText = ""; else SetStatus("import.status.checking", rows.Count);
            ListWarning = "";
            if (isTruncated) AddWarning("import.warning.truncated", PdfImportPreflight.MaxListed, totalCount);
            if (unreadable > 0) AddWarning("import.warning.unreadable", unreadable);
            ListShown?.Invoke();
            StartChecks(rows, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetStatus("import.status.list_failed"); ListWarning = ""; }
        finally { IsListing = false; Raise(nameof(IsEmpty)); Raise(nameof(EmptyText)); }
    }

    /// <summary>Path to select as soon as its check passes (瀏覽…, or the selection kept across a refresh).</summary>
    private string? _selectWhenChecked;
    private int _pending;

    /// <summary>Engine check + thumbnail, one PDF at a time (the shared engine is single-threaded anyway).</summary>
    private void StartChecks(List<PdfRowViewModel> rows, CancellationToken token)
    {
        var todo = rows.ToList();
        Interlocked.Exchange(ref _pending, todo.Count);
        if (todo.Count == 0) { StatusText = ""; return; }
        _ = Task.Run(() =>
        {
            var engine = _env.Engine.Get();
            foreach (var row in todo)
            {
                if (token.IsCancellationRequested) return;
                PdfImportVerdict verdict;
                Engine.PdfFacts? facts = null;
                if (row.Verdict is { } quick) verdict = quick;
                else if (engine is null) verdict = new(false, "E_ENGINE", NotesText.Get(DuplexScanPDF.Dsp.ShellText.Zh, "core.import.engine_unavailable")) { Text = NoteMessage.Of("core.import.engine_unavailable", NotesText.Get(DuplexScanPDF.Dsp.ShellText.Zh, "core.import.engine_unavailable")) };
                else verdict = PdfImportPreflight.Check(row.Path, engine, out facts);
                PagePreviewModel? thumb = null;
                if (engine is not null && facts is { NeedsPassword: false, Pages: > 0 } && facts.PageSizes.Count > 0 && !token.IsCancellationRequested)
                    thumb = Thumbnail(engine, row.Path, facts);
                Dispatcher.UIThread.Post(() =>
                {
                    if (token.IsCancellationRequested) return;
                    row.Verdict = verdict;
                    if (thumb is not null) row.Thumbnail = thumb;
                    if (_selectWhenChecked is { } want && string.Equals(row.Path, want, StringComparison.OrdinalIgnoreCase)) { _selectWhenChecked = null; if (row.CanSelect) Selected = row; }
                    if (Interlocked.Decrement(ref _pending) <= 0) StatusText = "";
                });
            }
        }, token).ContinueWith(_ => { }, TaskScheduler.Default);
    }

    private PagePreviewModel? Thumbnail(Engine.IPdfEngine engine, string path, Engine.PdfFacts facts)
    {
        try
        {
            var s = facts.PageSizes[0];
            var (w, h) = ThumbnailCache.Fit(s.Width, s.Height, ThumbBox);
            string key = ThumbnailCache.MakeKey(facts.Sha256, 0, w, h);
            var page = _thumbs.TryGet(key);
            if (page is null)
            {
                page = engine.Render(path, 0, w, h);
                try { _thumbs.Put(key, page); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
            }
            return new PagePreviewModel { Width = s.Width, Height = s.Height, PdfBackground = page };
        }
        catch (Exception ex) when (ex is Engine.EngineException or IOException or ArgumentException or InvalidDataException) { return null; }
    }

    // ------------------------------------------------------------ folders
    public string? AddFolder(string folder)
    {
        var list = Folders.Append(folder).ToList();
        if (PdfSourceFolders.Normalize(list) is not { } ok) return FolderError("import.folder.duplicate");
        if (!Directory.Exists(folder)) return FolderError("import.folder.missing");
        try { PdfSourceFolders.Save(_env.PdfSourcesPath, ok); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return FolderError("import.folder.save_failed", ErrorLabel(ex, "error.write")); }
        Folders.Clear();
        foreach (var f in ok) Folders.Add(f);
        _folderProblemKey = null; Raise(nameof(FolderProblem)); Raise(nameof(HasFolderProblem));
        _ = RefreshAsync();
        return null;
    }

    private void RemoveFolder(string folder)
    {
        var list = Folders.Where(f => !string.Equals(f, folder, StringComparison.OrdinalIgnoreCase)).ToList();
        try { PdfSourceFolders.Save(_env.PdfSourcesPath, list); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { SetStatus("import.folder.save_failed", ErrorLabel(ex, "error.write")); return; }
        Folders.Remove(folder);
        _ = RefreshAsync();
    }

    /// <summary>瀏覽…: one PDF from anywhere, shown at the top of the list and selected when it passes the check.</summary>
    public async Task AddFileAsync(string path)
    {
        string full = System.IO.Path.GetFullPath(path);
        _selectWhenChecked = full;
        await RefreshAsync([full]);
        if (Rows.FirstOrDefault(r => string.Equals(r.Path, full, StringComparison.OrdinalIgnoreCase)) is { CanSelect: true } row)
        {
            _selectWhenChecked = null;
            Selected = row;
        }
    }

    // ------------------------------------------------------------ import
    public async Task<PdfNoteResult?> ImportAsync()
    {
        if (_selected is not { CanSelect: true } row || _busy) return null;
        IsBusy = true;
        ResultText = "";
        SetStatus("import.status.creating");
        try
        {
            var engine = _env.Engine.Get();
            var result = engine is null
                ? new PdfNoteResult(false, "E_ENGINE", NotesText.Get(DuplexScanPDF.Dsp.ShellText.Zh, "core.import.engine_unavailable")) { Text = NoteMessage.Of("core.import.engine_unavailable", NotesText.Get(DuplexScanPDF.Dsp.ShellText.Zh, "core.import.engine_unavailable")) }
                : await Task.Run(() => PdfNoteBuilder.Create(row.Path, TargetFolder, engine, _env.Now), _life.Token);
            StatusText = "";
            if (!result.Ok)
            {
                SetResult(result);
                if (result.Code is not "E_WRITE" and not "E_TARGET" and not "E_VERIFY") row.Verdict = new PdfImportVerdict(false, result.Code, result.Message);
                if (!row.CanSelect) Selected = null;
                return result;
            }
            _owner.ImportFinished(result);
            return result;
        }
        catch (OperationCanceledException) { return null; }
        finally { IsBusy = false; }
    }

    public void Dispose()
    {
        _life.Cancel();
        _scan.Cancel();
    }
}
