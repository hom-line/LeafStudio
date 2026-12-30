using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Markdown;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>LN4 (H5, H8～H13 A): putting a version back, 筆記健檢 and 備份成 ZIP.</summary>
public sealed partial class AllNotesViewModel
{
    private DoctorViewModel? _doctor;
    private BackupViewModel? _backup;
    private RelayCommand? _openDoctor, _openBackup;

    internal DateTime NowLocal => _env.Now().LocalDateTime;
    /// <summary>Leaf's history folder (tests).</summary>
    public string HistoryDirectoryForTests => _env.HistoryDirectory;

    /// <summary>H5 A: <paramref name="text"/> (a version) written back as the whole note, through MdNoteWriter (restore point,
    /// SHA-256, not open elsewhere); the text before it becomes a version itself. The page opens again with 復原.</summary>
    internal async Task<NoteWriteResult?> RestoreVersionAsync(string path, string text, string when)
    {
        if (_entries.FirstOrDefault(e => e.IsMarkdownNote && string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase)) is not { } entry) return null;
        NoteWriteResult r;
        var store = new RestorePointStore(_env.RestoreDirectory);
        try { r = await Task.Run(() => MdNoteWriter.Apply(store, "history: restore " + Path.GetFileName(path), [MdEdits.WholeTextJob(entry, text)])); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            DuplexScanPDF.Dsp.Diagnostics.Record(ex);
            r = new NoteWriteResult(null, [new NoteWriteItem(entry.Path, entry.Title, "FAILED", ex.Message)], []);
        }
        LastSave = r;
        string notice = r.Completed && r.Written > 0 ? Tx("history.restored", when)
            : r.Completed ? Tx("history.same")
            : string.Join("\n", RenameDialogViewModel.Describe(r, Language));
        await ReopenAfterSaveAsync(entry.DocumentId, notice, r, stayIfMissing: true);
        if (Detail is { } d && string.Equals(d.Entry.Path, entry.Path, StringComparison.OrdinalIgnoreCase))
        {
            if (r.Completed && r.Written > 0) d.SetHistoryUndo(r.Point);
            d.OpenHistory();
        }
        return r;
    }

    // ------------------------------------------------------------ H8～H10 A: 筆記健檢
    public DoctorViewModel? Doctor
    {
        get => _doctor;
        private set { if (Set(ref _doctor, value)) { Raise(nameof(IsGridOpen)); Raise(nameof(IsDoctorOpen)); } }
    }
    public bool IsDoctorOpen => _doctor is not null && NothingAbove;
    public RelayCommand OpenDoctorCommand => _openDoctor ??= new RelayCommand(() => Leave(() => OpenDoctor()));

    public DoctorViewModel OpenDoctor()
    {
        Detail = null; Graph = null; Boards = null; Tasks = null; Leafbase = null;
        IsMenuOpen = false;
        var vm = new DoctorViewModel(this) { Language = Language };
        Doctor = vm;
        _ = vm.ScanAsync();
        return vm;
    }

    public void CloseDoctor() => Doctor = null;

    // ------------------------------------------------------------ H11, H12 A: 備份成 ZIP
    public BackupViewModel? Backup
    {
        get => _backup;
        private set { if (Set(ref _backup, value)) Raise(nameof(IsBackupOpen)); }
    }
    public bool IsBackupOpen => _backup is not null;
    public RelayCommand OpenBackupCommand => _openBackup ??= new RelayCommand(() => OpenBackup());

    /// <summary>H12 A: one folder at a time; the open note's folder (or the first one) is chosen first.</summary>
    public BackupViewModel OpenBackup()
    {
        string? current = Detail is { } d ? RootOf(d.Entry.Path) : null;
        var vm = new BackupViewModel(this, current) { Language = Language };
        Backup = vm;
        return vm;
    }

    public void CloseBackup() => Backup = null;
}
