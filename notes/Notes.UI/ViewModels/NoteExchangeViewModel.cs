using DuplexScanPDF.Notes.Exchange;
using DuplexScanPDF.Notes.Index;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>A verified note in 批量匯出's list.</summary>
public sealed class BatchNoteItem(NoteIndexEntry entry) : ViewModelBase
{
    private bool _checked;
    public NoteIndexEntry Entry { get; } = entry;
    public string Title => string.IsNullOrWhiteSpace(Entry.Title) ? System.IO.Path.GetFileNameWithoutExtension(Entry.Path) : Entry.Title;
    public string Path => Entry.Path;
    public bool IsChecked { get => _checked; set => Set(ref _checked, value); }
}

/// <summary>S4.6e (D222 A, D226 A, D227 A): the notes centre's 匯入與批量匯出 — test_notes' 安全匯入中心 (R5-H: preview
/// first, then a new .tnote or an isolated folder; never replaces anything) and the notes centre's 批量匯出 (R5-I).
/// Imports go to the notes centre's first folder unless the user picks another (D227 A); after an import the notes
/// centre scans again so the new note shows. The work is the vendored test_notes code.</summary>
public sealed class NoteExchangeViewModel : NotesViewModelBase
{
    private readonly AllNotesViewModel _owner;
    private SafeImportPreview? _preview;
    private string _kind = "", _source = "", _status = "", _batchStatus = "", _target, _batchFormat = "tnote";
    private bool _busy;
    private IReadOnlyList<BatchNoteItem> _notes;

    private static List<BatchNoteItem> Batchable(AllNotesViewModel owner) =>
        owner.Entries.Where(e => e.IsVerifiedNote).OrderBy(e => e.Title, StringComparer.CurrentCulture).Select(e => new BatchNoteItem(e)).ToList();

    public NoteExchangeViewModel(AllNotesViewModel owner, string target)
    {
        _owner = owner;
        _target = target;
        _notes = Batchable(owner);
        ChooseCommand = new RelayCommand(p => _ = ChooseAsync(p as string ?? ""), _ => !_busy);
        ImportCommand = new RelayCommand(() => _ = ImportAsync(), () => _preview is not null && !_busy);
        TargetCommand = new RelayCommand(() => _ = PickTargetAsync(), () => !_busy);
        BatchFormatCommand = new RelayCommand(p => BatchFormat = p as string ?? "tnote");
        BatchCommand = new RelayCommand(() => _ = BatchAsync(), () => !_busy);
        CloseCommand = new RelayCommand(() => _owner.CloseExchange(), () => !_busy);
    }

    public static readonly string[] Kinds = ["tnote", "tnpack", "text", "vault"];
    public static readonly string[] BatchFormats = ["tnote", "md", "txt"];

    public RelayCommand ChooseCommand { get; }
    public RelayCommand ImportCommand { get; }
    public RelayCommand TargetCommand { get; }
    public RelayCommand BatchFormatCommand { get; }
    public RelayCommand BatchCommand { get; }
    public RelayCommand CloseCommand { get; }

    /// <summary>The view's pickers: a file of the given patterns (title key, patterns), a folder (title key).</summary>
    public Func<string, string[], Task<string?>>? PickFile { get; set; }
    public Func<string, Task<string?>>? PickFolder { get; set; }

    /// <summary>The notes 批量匯出 can tick; rebuilt after an import (ticks kept by path).</summary>
    public IReadOnlyList<BatchNoteItem> Notes { get => _notes; private set => Set(ref _notes, value); }
    public string Source { get => _source; private set => Set(ref _source, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string BatchStatus { get => _batchStatus; private set => Set(ref _batchStatus, value); }
    public string Target { get => _target; private set { if (Set(ref _target, value)) Raise(nameof(TargetText)); } }
    public string TargetText => Tx("xchg.target", _target);
    public string BatchFormat { get => _batchFormat; set => Set(ref _batchFormat, BatchFormats.Contains(value) ? value : "tnote"); }
    public bool HasPreview => _preview is not null;
    public SafeImportPreview? Preview => _preview;
    /// <summary>The last import's output (tests).</summary>
    public string? LastImport { get; private set; }
    public string? LastBatch { get; private set; }

    public bool IsBusy
    {
        get => _busy;
        private set { if (Set(ref _busy, value)) Commands(); }
    }

    private void Commands()
    {
        foreach (var c in new[] { ChooseCommand, ImportCommand, TargetCommand, BatchCommand, CloseCommand }) c.NotifyCanExecuteChanged();
        Raise(nameof(HasPreview));
    }

    /// <summary>選取來源並預覽 for one kind: tnote, tnpack, text (.md／.txt) or vault (a folder). Tests pass the source.</summary>
    public async Task ChooseAsync(string kind, string? source = null)
    {
        if (_busy || !Kinds.Contains(kind)) return;
        _preview = null;
        Source = "";
        Status = "";
        IsBusy = true;
        try
        {
            if (source is null)
            {
                source = kind == "vault"
                    ? PickFolder is null ? null : await PickFolder("xchg.pick_vault")
                    : PickFile is null ? null : await PickFile("xchg.pick_file", kind switch
                    {
                        "tnote" => ["*.tnote"], "tnpack" => ["*.tnpack"], _ => ["*.md", "*.txt"],
                    });
                if (source is null) return;
            }
            var preview = await Task.Run(() => SafeNoteImport.Preview(source));
            if (kind == "tnote" && preview.Kind != "tnote" || kind == "tnpack" && preview.Kind != "tnpack" ||
                kind == "text" && preview.Kind is not ("md" or "txt") || kind == "vault" && preview.Kind != "vault")
            {
                Status = Tx("xchg.preview_failed", Tx("xchg.kind_mismatch"));
                return;
            }
            _preview = preview;
            _kind = kind;
            Source = preview.Source;
            Status = Tx("xchg.preview", preview.Title, preview.Kind, preview.PageCount, preview.SourceSha256, preview.Limitation);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException
                                       or ArgumentException or InvalidOperationException or System.Text.Json.JsonException)
        {
            _preview = null;
            Status = Tx("xchg.preview_failed", ErrorLabel(ex));
        }
        finally { IsBusy = false; }
    }

    private async Task PickTargetAsync()
    {
        if (_busy || PickFolder is null) return;
        IsBusy = true;
        try { if (await PickFolder("xchg.pick_target") is { } folder) Target = folder; }
        finally { IsBusy = false; }
    }

    /// <summary>匯入至新位置（不覆寫）: the previewed source into <see cref="Target"/>; the notes centre scans again.</summary>
    public async Task ImportAsync()
    {
        if (_busy || _preview is not { } preview) return;
        string target = _target;
        IsBusy = true;
        try
        {
            string output = await Task.Run(() => SafeNoteImport.CommitToNewLocation(preview, target));
            LastImport = output;
            _preview = null;
            Status = Tx("xchg.imported", output);
            await _owner.LoadAsync();
            var ticked = _notes.Where(n => n.IsChecked).Select(n => n.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var fresh = Batchable(_owner);
            foreach (var n in fresh) n.IsChecked = ticked.Contains(n.Path);
            Notes = fresh;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException
                                       or ArgumentException or InvalidOperationException or System.Text.Json.JsonException)
        {
            Status = Tx("xchg.import_failed", ErrorLabel(ex));
        }
        finally { IsBusy = false; }
    }

    /// <summary>批量匯出至新資料夾 (test_notes NotesBatchExport): the checked notes, in the chosen format. Tests pass the folder.</summary>
    public async Task BatchAsync(string? parent = null)
    {
        if (_busy) return;
        var chosen = Notes.Where(n => n.IsChecked).Select(n => n.Entry).ToList();
        if (chosen.Count == 0) { BatchStatus = Tx("xchg.batch_failed", Tx("xchg.batch_none")); return; }
        string format = _batchFormat;
        IsBusy = true;   // before the picker, so a second click cannot start another export (Copilot 7)
        try
        {
            parent ??= PickFolder is null ? null : await PickFolder("xchg.pick_batch");
            if (parent is null) return;
            string destination = await Task.Run(() => NoteExchange.BatchExport(chosen, parent, format));
            LastBatch = destination;
            BatchStatus = Tx("xchg.batch_done", destination);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException
                                       or ArgumentException or InvalidOperationException or System.Text.Json.JsonException)
        {
            BatchStatus = Tx("xchg.batch_failed", ErrorLabel(ex));
        }
        finally { IsBusy = false; }
    }
}
