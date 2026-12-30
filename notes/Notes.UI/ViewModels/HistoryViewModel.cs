using System.Collections.ObjectModel;
using System.Globalization;
using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.History;
using DuplexScanPDF.Notes.Markdown;

namespace DuplexScanPDF.Notes.UI.ViewModels;

// ============================================================ LN4 (H3～H6 A): 版本歷史
public sealed class HistoryRowViewModel : NotesViewModelBase
{
    private bool _selected;
    public HistoryRowViewModel(HistorySnapshot snapshot, string language, int added, int removed, bool broken)
    {
        Language = language;
        Snapshot = snapshot; Added = added; Removed = removed; IsBroken = broken;
    }
    public HistorySnapshot Snapshot { get; }
    public int Added { get; }
    public int Removed { get; }
    public bool IsBroken { get; }
    public bool IsLeafnote => Snapshot.IsLeafnote;
    public string TimeText => Snapshot.Time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    public string SizeText => Snapshot.Size < 1024 ? Tx("history.size.bytes", Snapshot.Size)
        : Tx("history.size.kb", (Snapshot.Size / 1024.0).ToString("0.0", CultureInfo.InvariantCulture));
    /// <summary>What the save after this version changed: +lines −lines.</summary>
    public string ChangeText => IsBroken ? Tx("history.broken") : Tx("history.change", Added, Removed);
    public string SourceText => IsLeafnote ? Tx("history.source.leafnote") : "";
    public bool HasSource => IsLeafnote;
    public string AccessibleName => string.Join(" ", new[] { TimeText, SizeText, ChangeText, SourceText }.Where(s => s.Length > 0));
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
}

public sealed class DiffLineViewModel(DiffLine line)
{
    public DiffLine Line { get; } = line;
    public bool IsAdded => Line.Kind == DiffKind.Added;
    public bool IsRemoved => Line.Kind == DiffKind.Removed;
    /// <summary>H4 A: not by colour only — every line says + or −.</summary>
    public string Sign => Line.Kind switch { DiffKind.Added => "+", DiffKind.Removed => "−", _ => " " };
    public string Text => Line.Text.Length == 0 ? " " : Line.Text;
    public string NumberText => Line.Kind == DiffKind.Added ? Line.NewLine.ToString(CultureInfo.InvariantCulture)
        : Line.OldLine.ToString(CultureInfo.InvariantCulture);
}

public sealed class DiffChunkViewModel : NotesViewModelBase
{
    private bool _open;
    public DiffChunkViewModel(DiffChunk chunk, string language)
    {
        Language = language;
        Chunk = chunk;
        _open = !chunk.Folded;
        Lines = chunk.Lines.Select(l => new DiffLineViewModel(l)).ToList();
        ToggleCommand = new RelayCommand(() => IsOpen = !IsOpen);
    }
    public DiffChunk Chunk { get; }
    public IReadOnlyList<DiffLineViewModel> Lines { get; }
    public bool IsFoldable => Chunk.Folded;
    public bool IsOpen { get => _open; set { if (Set(ref _open, value)) Raise(nameof(FoldText)); } }
    public string FoldText => _open ? Tx("history.fold.hide", Lines.Count) : Tx("history.fold.show", Lines.Count);
    public RelayCommand ToggleCommand { get; }
}

/// <summary>LN4 (H3～H6 A): the 版本歷史 panel of one Markdown note: Leaf's versions and (read only) Leafnote's, newest
/// first; a version against the note as it is now, with unchanged lines folded; 還原 writes the whole version back
/// through <see cref="MdNoteWriter"/> (asking first when the editor has typed text not saved).</summary>
public sealed class HistoryViewModel : NotesViewModelBase
{
    private readonly NoteDetailViewModel _detail;
    private readonly AllNotesViewModel _owner;
    private readonly NoteHistory _history;
    private ObservableCollection<HistoryRowViewModel> _rows = [];
    private IReadOnlyList<DiffChunkViewModel> _chunks = [];
    private HistoryRowViewModel? _selected;
    private string _status = "", _diffHeading = "";
    private bool _loading, _busy;
    private int _excess, _generation;
    private long _total;
    private string? _selectedText;

    public HistoryViewModel(NoteDetailViewModel detail, AllNotesViewModel owner, NoteHistory history)
    {
        _detail = detail; _owner = owner; _history = history;
        Language = detail.Language;
        SelectCommand = new RelayCommand(p => { if (p is HistoryRowViewModel r) LastWork = SelectAsync(r); });
        RestoreCommand = new RelayCommand(() => Restore(), () => _selected is { IsBroken: false } && _selectedText is not null && !_busy && !_detail.IsWindowCopy);
        MoveExcessCommand = new RelayCommand(() => LastWork = MoveExcessAsync(), () => _excess > 0 && !_busy);
        CloseCommand = new RelayCommand(detail.CloseHistory);
    }

    public string Path => _detail.Entry.Path;
    /// <summary>Leaf's history folder (tests check it is Leaf's own data, not the notes folder).</summary>
    public string HistoryRoot => _history.Root;
    public ObservableCollection<HistoryRowViewModel> Rows { get => _rows; private set { if (Set(ref _rows, value)) { Raise(nameof(IsEmpty)); Raise(nameof(HasRows)); } } }
    public bool HasRows => _rows.Count > 0;
    public bool IsEmpty => !_loading && _rows.Count == 0;
    public bool IsLoading { get => _loading; private set { if (Set(ref _loading, value)) Raise(nameof(IsEmpty)); } }
    public HistoryRowViewModel? Selected => _selected;
    public bool HasSelected => _selected is not null;
    public IReadOnlyList<DiffChunkViewModel> Chunks { get => _chunks; private set => Set(ref _chunks, value); }
    public string DiffHeading { get => _diffHeading; private set => Set(ref _diffHeading, value); }
    public string StatusText { get => _status; private set { if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
    public bool HasStatus => _status.Length > 0;
    public string EmptyText => Tx("history.empty");
    /// <summary>H2 A: past 50 versions, only a suggestion.</summary>
    public bool HasExcess => _excess > 0;
    public string ExcessText => Tx("history.excess", NoteHistory.Keep, _excess);
    public string TotalText => Tx("history.total", (_total / 1024.0 / 1024.0).ToString("0.0", CultureInfo.InvariantCulture));
    public string LegendText => Tx("history.legend");
    public RelayCommand SelectCommand { get; }
    public RelayCommand RestoreCommand { get; }
    public RelayCommand MoveExcessCommand { get; }
    public RelayCommand CloseCommand { get; }
    /// <summary>The last background work started from this panel (tests wait for it).</summary>
    public Task LastWork { get; private set; } = Task.CompletedTask;

    private void Commands() { RestoreCommand.NotifyCanExecuteChanged(); MoveExcessCommand.NotifyCanExecuteChanged(); }

    private static string? Decode(byte[]? bytes) => bytes is not null && MdParser.TryDecode(bytes, out string t, out _) ? t : null;

    /// <summary>The list, newest first, each with what the save after it changed (counted in the background).</summary>
    public Task ReloadAsync()
    {
        LastWork = Run();
        return LastWork;
        async Task Run()
        {
            int gen = ++_generation;
            IsLoading = true;
            string path = Path, root = _owner.RootOf(Path);
            string now = _detail.MdText;
            string lang = Language;
            (List<HistoryRowViewModel> Rows, int Excess, long Total) result;
            try
            {
                result = await Task.Run(() =>
                {
                    var list = _history.List(path, root);
                    var rows = new List<HistoryRowViewModel>(list.Count);
                    string newer = now;
                    foreach (var s in list)
                    {
                        string? text = Decode(NoteHistory.Read(s));
                        if (text is null) { rows.Add(new HistoryRowViewModel(s, lang, 0, 0, broken: true)); continue; }
                        var d = LineDiff.Compare(text, newer);
                        rows.Add(new HistoryRowViewModel(s, lang, d.Added, d.Removed, broken: false));
                        newer = text;
                    }
                    return (rows, _history.Excess(path).Count, _history.TotalBytes());
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                DuplexScanPDF.Dsp.Diagnostics.Record(ex);
                if (gen != _generation) return;
                IsLoading = false;
                StatusText = Tx("history.read_failed");
                return;
            }
            if (gen != _generation) return;
            Rows = new ObservableCollection<HistoryRowViewModel>(result.Rows);
            IsLoading = false;
            _excess = result.Excess; _total = result.Total;
            Raise(nameof(HasExcess)); Raise(nameof(ExcessText)); Raise(nameof(TotalText));
            Commands();
        }
    }

    /// <summary>A version against the note as it is now (H4 A: changed lines with 3 lines each side).</summary>
    public Task SelectAsync(HistoryRowViewModel row)
    {
        foreach (var r in _rows) r.IsSelected = ReferenceEquals(r, row);
        _selected = row;
        _selectedText = null;
        Raise(nameof(Selected)); Raise(nameof(HasSelected));
        Chunks = [];
        DiffHeading = Tx("history.diff.heading", row.TimeText);
        Commands();
        if (row.IsBroken) { StatusText = Tx("history.broken.why"); return Task.CompletedTask; }
        StatusText = "";
        return Run();
        async Task Run()
        {
            int gen = ++_generation;
            string now = _detail.HasUnsavedMd ? _detail.MdEditText : _detail.MdText;
            string lang = Language;
            var (text, chunks, same) = await Task.Run(() =>
            {
                string? t = Decode(NoteHistory.Read(row.Snapshot));
                if (t is null) return (null, (IReadOnlyList<DiffChunkViewModel>)[], false);
                var d = LineDiff.Compare(t, now);
                return ((string?)t, (IReadOnlyList<DiffChunkViewModel>)LineDiff.Fold(d.Lines).Select(c => new DiffChunkViewModel(c, lang)).ToList(), d.Same);
            });
            if (gen != _generation || !ReferenceEquals(_selected, row)) return;
            if (text is null) { StatusText = Tx("history.broken.why"); return; }
            _selectedText = text;
            Chunks = chunks;
            if (same) StatusText = Tx("history.same");
            Commands();
        }
    }

    /// <summary>H5 A: typed text not saved → 儲存／不儲存／取消 first; then the whole version is written back.</summary>
    private void Restore()
    {
        if (_selected is not { } row || _selectedText is not { } text) return;
        void Go() => LastWork = RestoreNowAsync(row, text);
        if (_detail.MayLeave(Go)) Go();
    }

    private async Task RestoreNowAsync(HistoryRowViewModel row, string text)
    {
        _busy = true; Commands();
        try { await _owner.RestoreVersionAsync(Path, text, row.TimeText); }
        finally { _busy = false; Commands(); }
    }

    private async Task MoveExcessAsync()
    {
        _busy = true; Commands();
        string path = Path;
        try
        {
            var (moved, folder) = await Task.Run(() => _history.MoveExcessToDeleted(path, _owner.NowLocal));
            StatusText = moved > 0 ? Tx("history.excess.moved", moved, folder ?? "") : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DuplexScanPDF.Dsp.Diagnostics.Record(ex);
            StatusText = Tx("history.excess.failed");
        }
        finally { _busy = false; }
        await ReloadAsync();
    }
}
