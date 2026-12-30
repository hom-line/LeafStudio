using System.Collections.ObjectModel;
using System.Globalization;
using DuplexScanPDF.Notes.Exchange;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Knowledge;
using DuplexScanPDF.Notes.Markdown;

namespace DuplexScanPDF.Notes.UI.ViewModels;

// ============================================================ LN4 (H8～H10 A): 筆記健檢
public sealed class DoctorItemViewModel : NotesViewModelBase
{
    private bool _checked;
    public DoctorItemViewModel(string kind, string text, string detail, string language, NoteIndexEntry? entry = null, int? line = null, DoctorAttachment? attachment = null)
    {
        Language = language;
        Kind = kind; Text = text; Detail = detail; Entry = entry; Line = line; Attachment = attachment;
    }
    /// <summary>attachment | link | short | yaml</summary>
    public string Kind { get; }
    public string Text { get; }
    public string Detail { get; }
    public bool HasDetail => Detail.Length > 0;
    public NoteIndexEntry? Entry { get; }
    public int? Line { get; }
    public DoctorAttachment? Attachment { get; }
    public bool CanCheck => Kind is "attachment" or "yaml";
    public bool CanOpen => Entry is not null;
    public bool IsChecked { get => _checked; set { if (Set(ref _checked, value)) CheckedChanged?.Invoke(); } }
    internal Action? CheckedChanged { get; set; }
    public string OpenText => Tx("doctor.open");
    public string AccessibleName => Text + (Detail.Length > 0 ? " " + Detail : "");
}

public sealed class DoctorGroupViewModel : NotesViewModelBase
{
    public DoctorGroupViewModel(string kind, string heading, string why, IReadOnlyList<DoctorItemViewModel> items, string language)
    {
        Language = language;
        Kind = kind; Heading = heading; Why = why; Items = items;
        Shown = new ObservableCollection<DoctorItemViewModel>(items.Take(Page));
        ShowMoreCommand = new RelayCommand(ShowMore, () => HasMore);
    }
    /// <summary>Drawn a hundred at a time: a thousand rows at once would hold the window (T1239).</summary>
    public const int Page = 100;
    public ObservableCollection<DoctorItemViewModel> Shown { get; }
    public bool HasMore => Shown.Count < Items.Count;
    public string MoreText => Tx("doctor.ask.more", Items.Count - Shown.Count);
    public RelayCommand ShowMoreCommand { get; }

    private void ShowMore()
    {
        foreach (var i in Items.Skip(Shown.Count).Take(Page)) Shown.Add(i);
        Raise(nameof(HasMore)); Raise(nameof(MoreText));
        ShowMoreCommand.NotifyCanExecuteChanged();
    }
    public string Kind { get; }
    public string Heading { get; }
    public string Why { get; }
    public IReadOnlyList<DoctorItemViewModel> Items { get; }
    public bool IsEmpty => Items.Count == 0;
    public bool HasItems => Items.Count > 0;
}

/// <summary>LN4 (H8～H10 A): the health check of every notes folder. The scan reads only; 移到 _to_delete and
/// 加上基本屬性 list what they will do first and act only on 確定 (H9 A); the YAML one is one restore point.</summary>
public sealed class DoctorViewModel : NotesViewModelBase
{
    private readonly AllNotesViewModel _owner;
    private DoctorReport? _report;
    private IReadOnlyList<DoctorGroupViewModel> _groups = [];
    private string _status = "", _ask = "";
    private bool _scanning, _busy;
    private int _done, _total;
    private string? _pending;          // "move" | "yaml"
    private CancellationTokenSource? _cancel;
    private int _generation;

    public DoctorViewModel(AllNotesViewModel owner)
    {
        _owner = owner;
        ScanCommand = new RelayCommand(() => _ = ScanAsync(), () => !_scanning && !_busy);
        CancelScanCommand = new RelayCommand(() => _cancel?.Cancel(), () => _scanning);
        OpenCommand = new RelayCommand(p => { if (p is DoctorItemViewModel { Entry: { } e } i) LastWork = i.Line is { } line && e.IsMarkdownNote ? owner.OpenAtLineAsync(e, line) : Open(e); });
        MoveCommand = new RelayCommand(() => Ask("move"), () => Checked("attachment").Count > 0 && !_busy && !_scanning);
        AddYamlCommand = new RelayCommand(() => Ask("yaml"), () => Checked("yaml").Count > 0 && !_busy && !_scanning);
        ConfirmCommand = new RelayCommand(() => LastWork = ConfirmAsync(), () => _pending is not null && !_busy);
        CancelAskCommand = new RelayCommand(() => { _pending = null; AskText = ""; ConfirmCommand.NotifyCanExecuteChanged(); });
        BackCommand = new RelayCommand(owner.CloseDoctor);
    }

    private Task Open(NoteIndexEntry e) { _owner.OpenEntry(e); return Task.CompletedTask; }

    public DoctorReport? Report => _report;
    public IReadOnlyList<DoctorGroupViewModel> Groups { get => _groups; private set => Set(ref _groups, value); }
    public bool IsScanning { get => _scanning; private set { if (Set(ref _scanning, value)) { Raise(nameof(ProgressText)); Commands(); } } }
    public string ProgressText => _scanning ? Tx("doctor.scanning", _done, _total) : "";
    public bool HasReport => _report is not null;
    public int Score => _report?.Score ?? 0;
    public string ScoreText => _report is null ? "" : Tx("doctor.score", _report.Score);
    public string ScoreHow => Tx("doctor.score.how");
    public string SummaryText => _report is null ? "" : _report.Problems == 0 ? Tx("doctor.none") : TxCount("doctor.problems", _report.Problems);
    public string LinksSkippedText => _report is { LinksSkipped: true } ? Tx("doctor.links_skipped") : "";
    public bool LinksSkipped => _report?.LinksSkipped == true;
    public string StatusText { get => _status; private set { if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
    public bool HasStatus => _status.Length > 0;
    public string AskText { get => _ask; private set { if (Set(ref _ask, value)) Raise(nameof(IsAsking)); } }
    public bool IsAsking => _ask.Length > 0;
    public RelayCommand ScanCommand { get; }
    public RelayCommand CancelScanCommand { get; }
    public RelayCommand OpenCommand { get; }
    public RelayCommand MoveCommand { get; }
    public RelayCommand AddYamlCommand { get; }
    public RelayCommand ConfirmCommand { get; }
    public RelayCommand CancelAskCommand { get; }
    public RelayCommand BackCommand { get; }
    public Task LastWork { get; private set; } = Task.CompletedTask;
    public Task ScanTask { get; private set; } = Task.CompletedTask;

    private void Commands()
    {
        ScanCommand.NotifyCanExecuteChanged(); CancelScanCommand.NotifyCanExecuteChanged();
        MoveCommand.NotifyCanExecuteChanged(); AddYamlCommand.NotifyCanExecuteChanged(); ConfirmCommand.NotifyCanExecuteChanged();
    }

    private List<DoctorItemViewModel> Checked(string kind) =>
        _groups.Where(g => g.Kind == kind).SelectMany(g => g.Items).Where(i => i.IsChecked).ToList();

    public Task ScanAsync()
    {
        ScanTask = Run();
        return ScanTask;
        async Task Run()
        {
            if (_scanning) return;
            int gen = ++_generation;
            _cancel = new CancellationTokenSource();
            var token = _cancel.Token;
            var entries = _owner.Entries.ToList();
            var roots = _owner.Roots.ToList();
            _done = 0; _total = entries.Count(e => e.IsMarkdownNote);
            IsScanning = true;
            StatusText = "";
            var progress = new Progress<int>(n => { _done = n; Raise(nameof(ProgressText)); });
            DoctorReport? report = null;
            try { report = await Task.Run(() => NoteDoctor.Scan(entries, roots, progress, token), token); }
            catch (OperationCanceledException) { StatusText = Tx("doctor.cancelled"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                DuplexScanPDF.Dsp.Diagnostics.Record(ex);
                StatusText = Tx("doctor.failed");
            }
            IsScanning = false;
            if (gen != _generation || report is null) return;
            Show(report);
        }
    }

    private void Show(DoctorReport report)
    {
        _report = report;
        string lang = Language;
        DoctorItemViewModel Item(string kind, string text, string detail, NoteIndexEntry? e = null, int? line = null, DoctorAttachment? a = null)
        {
            var i = new DoctorItemViewModel(kind, text, detail, lang, e, line, a);
            i.CheckedChanged = Commands;
            return i;
        }
        string Where(NoteIndexEntry e) => Path.GetRelativePath(e.Root, e.Path);
        Groups =
        [
            new("attachment", TxCount("doctor.unused", report.UnusedAttachments.Count), Tx("doctor.unused.why"),
                report.UnusedAttachments.Select(a => Item("attachment", Path.GetRelativePath(a.Root, a.Path), SizeText(a.Size), a: a)).ToList(), lang),
            new("link", TxCount("doctor.broken", report.BrokenLinks.Count), Tx("doctor.broken.why"),
                report.BrokenLinks.Select(b => Item("link", "[[" + b.Target + "]]",
                    b.Line is { } l ? Tx("doctor.in_note_line", Where(b.Source), l + 1) : Tx("doctor.in_note", Where(b.Source)), b.Source, b.Line)).ToList(), lang),
            new("short", TxCount("doctor.short", report.ShortNotes.Count), Tx("doctor.short.why", NoteDoctor.ShortWords),
                report.ShortNotes.Select(e => Item("short", e.Title, Where(e), e)).ToList(), lang),
            new("yaml", TxCount("doctor.yaml", report.NoFrontmatter.Count), Tx("doctor.yaml.why"),
                report.NoFrontmatter.Select(e => Item("yaml", e.Title, Where(e), e)).ToList(), lang),
        ];
        Raise(nameof(Report)); Raise(nameof(HasReport)); Raise(nameof(Score)); Raise(nameof(ScoreText)); Raise(nameof(SummaryText));
        Raise(nameof(LinksSkipped)); Raise(nameof(LinksSkippedText));
        Commands();
    }

    private string SizeText(long size) => size < 1024 ? Tx("history.size.bytes", size)
        : Tx("history.size.kb", (size / 1024.0).ToString("0.0", CultureInfo.InvariantCulture));

    /// <summary>H9 A: first the list of what will happen.</summary>
    private void Ask(string what)
    {
        var items = Checked(what == "move" ? "attachment" : "yaml");
        if (items.Count == 0) return;
        _pending = what;
        string list = string.Join("\n", items.Take(20).Select(i => "• " + i.Text)) + (items.Count > 20 ? "\n" + Tx("doctor.ask.more", items.Count - 20) : "");
        AskText = (what == "move" ? TxCount("doctor.ask.move", items.Count) : TxCount("doctor.ask.yaml", items.Count)) + "\n" + list;
        ConfirmCommand.NotifyCanExecuteChanged();
    }

    private async Task ConfirmAsync()
    {
        if (_pending is not { } what) return;
        _pending = null;
        AskText = "";
        _busy = true; Commands();
        try
        {
            if (what == "move")
            {
                var items = Checked("attachment");
                DateTime now = _owner.NowLocal;
                var results = await Task.Run(() => items.Select(i => NoteDoctor.MoveAttachmentToDeleted(i.Attachment!, now)).ToList());
                int moved = results.Count(r => r.Path is not null);
                var problems = results.Where(r => r.Problem is not null).Select(r => TxMessage(r.Problem)).ToList();
                StatusText = TxCount("doctor.moved", moved) + (problems.Count > 0 ? "\n" + string.Join("\n", problems) : "");
                await _owner.RescanAsync();
            }
            else
            {
                var items = Checked("yaml");
                var paths = items.Select(i => i.Entry!.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var entries = _owner.Entries.Where(e => e.IsMarkdownNote && paths.Contains(e.Path)).ToList();
                var jobs = entries.Select(e => NoteDoctor.AddCreatedJob(e)).ToList();
                var r = await _owner.WriteMdJobsAsync("doctor: created", jobs);
                StatusText = r.Completed ? TxCount("doctor.yaml.done", r.Written) : string.Join("\n", RenameDialogViewModel.Describe(r, Language));
            }
        }
        finally { _busy = false; Commands(); }
        await ScanAsync();
    }
}

// ============================================================ LN4 (H11, H12 A): 備份成 ZIP
public sealed class BackupViewModel : NotesViewModelBase
{
    private readonly AllNotesViewModel _owner;
    private string? _root;
    private string _target = "", _status = "";
    private bool _running, _ok;
    private int _done, _total;
    private CancellationTokenSource? _cancel;

    public BackupViewModel(AllNotesViewModel owner, string? current)
    {
        _owner = owner;
        foreach (var r in owner.Roots) Folders.Add(r);
        _root = current is not null && Folders.Contains(current, StringComparer.OrdinalIgnoreCase) ? Folders.First(f => string.Equals(f, current, StringComparison.OrdinalIgnoreCase)) : Folders.FirstOrDefault();
        PickCommand = new RelayCommand(() => LastWork = PickAsync(), () => !_running && _root is not null);
        StartCommand = new RelayCommand(() => LastWork = StartAsync(), () => !_running && _root is not null && _target.Length > 0);
        CancelCommand = new RelayCommand(() => { if (_running) _cancel?.Cancel(); else owner.CloseBackup(); });
        CloseCommand = new RelayCommand(owner.CloseBackup, () => !_running);
    }

    public ObservableCollection<string> Folders { get; } = [];
    public string? Folder
    {
        get => _root;
        set { if (value is not null && Set(ref _root, value)) { Target = ""; Commands(); } }
    }
    /// <summary>Where the ZIP goes (from 選擇位置…; tests set it).</summary>
    public string Target { get => _target; set { if (Set(ref _target, value ?? "")) { Raise(nameof(TargetText)); Raise(nameof(HasTarget)); Commands(); } } }
    public bool HasTarget => _target.Length > 0;
    public string TargetText => _target.Length > 0 ? _target : Tx("backup.no_target");
    public string WhatText => Tx("backup.what");
    public bool IsRunning { get => _running; private set { if (Set(ref _running, value)) { Raise(nameof(ProgressText)); Commands(); } } }
    public string ProgressText => _running ? Tx("backup.progress", _done, _total) : "";
    public double ProgressValue => _total == 0 ? 0 : 100.0 * _done / _total;
    public string StatusText { get => _status; private set { if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
    public bool HasStatus => _status.Length > 0;
    public bool Succeeded { get => _ok; private set => Set(ref _ok, value); }
    public NotesZipResult? Result { get; private set; }
    public RelayCommand PickCommand { get; }
    public RelayCommand StartCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand CloseCommand { get; }
    public Task LastWork { get; private set; } = Task.CompletedTask;
    /// <summary>The save dialog: suggested name → chosen path (the view sets it; tests set their own).</summary>
    public Func<string, Task<string?>>? PickTarget { get; set; }

    private void Commands() { PickCommand.NotifyCanExecuteChanged(); StartCommand.NotifyCanExecuteChanged(); CloseCommand.NotifyCanExecuteChanged(); }

    private async Task PickAsync()
    {
        if (_root is null || PickTarget is null) return;
        string? path = await PickTarget(NotesZip.DefaultName(_root, _owner.NowLocal));
        if (path is null) return;
        if (NotesZip.IsInside(path, _root)) { StatusText = Tx("backup.inside"); return; }
        StatusText = "";
        Target = path;
    }

    public async Task StartAsync()
    {
        if (_root is not { } root || _target.Length == 0 || _running) return;
        string target = _target;
        _cancel = new CancellationTokenSource();
        var token = _cancel.Token;
        _done = 0; _total = 0;
        Succeeded = false;
        StatusText = "";
        IsRunning = true;
        var progress = new Progress<(int Done, int Total)>(p => { _done = p.Done; _total = p.Total; Raise(nameof(ProgressText)); Raise(nameof(ProgressValue)); });
        NotesZipResult r;
        try { r = await Task.Run(() => NotesZip.Write(root, target, progress, token)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            DuplexScanPDF.Dsp.Diagnostics.Record(ex);
            r = new NotesZipResult("FAILED", null, 0, 0, [], ex.Message);
        }
        IsRunning = false;
        Result = r;
        Succeeded = r.Ok;
        string skipped = r.Skipped.Count > 0 ? "\n" + TxCount("backup.skipped", r.Skipped.Count) + "\n" + string.Join("\n", r.Skipped.Take(10).Select(s => "• " + s)) : "";
        StatusText = r.Code switch
        {
            "OK" => Tx("backup.done", r.ZipPath ?? "", r.Files, (r.Bytes / 1024.0 / 1024.0).ToString("0.0", CultureInfo.InvariantCulture)),
            "EXISTS" => Tx("backup.exists"),
            "INSIDE_FOLDER" => Tx("backup.inside"),
            "CANCELLED" => Tx("backup.cancelled"),
            "VERIFY_FAILED" => Tx("backup.verify_failed"),
            "NO_FOLDER" => Tx("backup.no_folder"),
            _ => Tx("backup.failed"),
        } + skipped;
    }
}
