using System.Text.Json;
using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Knowledge;
using DuplexScanPDF.Notes.Markdown;

namespace DuplexScanPDF.Notes.UI.ViewModels;

/// <summary>LN3 (T11 A): what the 待辦 and 表格 screens remember, in Leaf's own data folder (never in a notes folder).</summary>
public sealed class KnowledgeViewSettings
{
    public string Page { get; set; } = "";              // "" (全部) | "tasks" | "table"
    public bool Board { get; set; }
    public string TaskFilter { get; set; } = nameof(Knowledge.TaskFilter.Open);
    public string? TaskFolder { get; set; }
    public string Sort { get; set; } = nameof(LeafbaseSort.Modified);
    public bool Ascending { get; set; }
    public string? Folder { get; set; }
    public string? Tag { get; set; }
    public List<string> Columns { get; set; } = [];

    public static KnowledgeViewSettings Load(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 64 * 1024) return new();
            return JsonSerializer.Deserialize<KnowledgeViewSettings>(File.ReadAllText(path)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public void Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { DuplexScanPDF.Dsp.Diagnostics.Record(ex); }
    }
}

public sealed partial class AllNotesViewModel
{
    private readonly MdFactsCache _facts = new();
    private KnowledgeViewSettings? _knowSettings;
    private TasksViewModel? _tasks;
    private LeafbaseViewModel? _leafbase;

    internal string KnowledgeSettingsPath => Path.Combine(_env.DataDirectory, "knowledge_view.json");
    /// <summary>Where T11 keeps the screens' choices (tests check it is Leaf's own data folder).</summary>
    public string KnowledgeSettingsPathForTests => KnowledgeSettingsPath;
    internal KnowledgeViewSettings KnowSettings => _knowSettings ??= KnowledgeViewSettings.Load(KnowledgeSettingsPath);
    internal void SaveKnowSettings() => KnowSettings.Save(KnowledgeSettingsPath);
    internal MdFactsCache Facts => _facts;
    internal DateOnly Today => DateOnly.FromDateTime(_env.Now().LocalDateTime);

    /// <summary>T1 A: 待辦 (a note opened from it shows on top; back returns to it).</summary>
    public TasksViewModel? Tasks
    {
        get => _tasks;
        private set { if (Set(ref _tasks, value)) { Raise(nameof(IsGridOpen)); RaiseKnowledgeFlags(); } }
    }
    /// <summary>T1 A: 表格 and 狀態看板.</summary>
    public LeafbaseViewModel? Leafbase
    {
        get => _leafbase;
        private set { if (Set(ref _leafbase, value)) { Raise(nameof(IsGridOpen)); RaiseKnowledgeFlags(); } }
    }
    private bool NothingAbove => _detail is null && _import is null && _exchange is null && _graphVm is null && _boards is null && _canvas is null && _draft is null;
    public bool IsTasksOpen => _tasks is not null && NothingAbove;
    public bool IsLeafbaseOpen => _leafbase is not null && NothingAbove;

    private void RaiseKnowledgeFlags() { Raise(nameof(IsTasksOpen)); Raise(nameof(IsLeafbaseOpen)); }

    public TasksViewModel OpenTasks()
    {
        Detail = null; Graph = null; Boards = null; Leafbase = null; Doctor = null;
        IsMenuOpen = false;
        var vm = new TasksViewModel(this) { Language = Language };
        Tasks = vm;
        RememberPage("tasks");
        vm.Reload();
        return vm;
    }

    public LeafbaseViewModel OpenLeafbase()
    {
        Detail = null; Graph = null; Boards = null; Tasks = null; Doctor = null;
        IsMenuOpen = false;
        var vm = new LeafbaseViewModel(this) { Language = Language };
        Leafbase = vm;
        RememberPage("table");
        vm.Reload();
        return vm;
    }

    /// <summary>Back to all notes (the 全部 pill).</summary>
    public void CloseKnowledge()
    {
        Tasks = null; Leafbase = null; Doctor = null;
        RememberPage("");
    }

    private void RememberPage(string page)
    {
        if (KnowSettings.Page == page) return;
        KnowSettings.Page = page;
        SaveKnowSettings();
    }

    /// <summary>T11 A: the page left open last time (called once when the notes screen is first shown).</summary>
    public void OpenRememberedPage()
    {
        if (!IsGridOpen) return;
        if (KnowSettings.Page == "tasks") OpenTasks();
        else if (KnowSettings.Page == "table") OpenLeafbase();
    }

    /// <summary>After every rescan: the open 待辦 / 表格 follow the new notes.</summary>
    private void KnowledgeEntriesChanged()
    {
        _tasks?.Reload();
        _leafbase?.Reload();
    }

    /// <summary>T3 A: the note of a task, in the editor with the cursor on that line.</summary>
    internal async Task OpenAtLineAsync(NoteIndexEntry entry, int line)
    {
        if (_entries.FirstOrDefault(e => e.IsMarkdownNote && string.Equals(e.Path, entry.Path, StringComparison.OrdinalIgnoreCase)) is not { } now) return;
        OpenEntry(now);
        if (Detail is { } d && string.Equals(d.Entry.Path, now.Path, StringComparison.OrdinalIgnoreCase))
        {
            d.GoToLine = line;
            await d.EditWhenLoadedAsync();
        }
    }

    /// <summary>One or more changes through <see cref="MdNoteWriter"/> with one restore point, then a rescan.</summary>
    internal async Task<NoteWriteResult> WriteMdJobsAsync(string reason, IReadOnlyList<MdTextJob> jobs)
    {
        NoteWriteResult r;
        var store = new RestorePointStore(_env.RestoreDirectory);
        try { r = await Task.Run(() => MdNoteWriter.Apply(store, reason, jobs)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            DuplexScanPDF.Dsp.Diagnostics.Record(ex);
            r = new NoteWriteResult(null, jobs.Select(j => new NoteWriteItem(j.Entry.Path, j.Entry.Title, "FAILED", ex.Message)).ToList(), []);
        }
        LastSave = r;
        await RescanAsync();
        RaiseSaveFinished(r);
        return r;
    }

    /// <summary>復原: the files of <paramref name="point"/> put back, then a rescan.</summary>
    internal async Task<IReadOnlyList<RestoreResult>> RestoreAsync(RestorePoint point)
    {
        var store = new RestorePointStore(_env.RestoreDirectory);
        IReadOnlyList<RestoreResult> results;
        try { results = await Task.Run(() => store.Restore(point)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            DuplexScanPDF.Dsp.Diagnostics.Record(ex);
            results = [new RestoreResult(point.Directory, "FAILED", ex.Message)];
        }
        await RescanAsync();
        RaiseRestoreFinished(results);
        return results;
    }

    /// <summary>T5 A: today's note (made first when there is none), then <paramref name="line"/> as its last line.</summary>
    internal async Task<(NoteWriteResult? Result, string? Problem, string Name)> AppendToDailyAsync(string line)
    {
        string folder = ImportTargetFolder;
        var now = _env.Now();
        var culture = Culture();
        var (path, _, problem) = await Task.Run(() => MdTemplates.OpenOrCreateDaily(folder, now, culture));
        if (path is null) return (null, problem is null ? "" : TxMessage(problem.Text, problem.Message), "");
        await RescanAsync();
        if (_entries.FirstOrDefault(e => e.IsMarkdownNote && string.Equals(Path.GetFullPath(e.Path), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)) is not { } entry)
            return (null, Tx("tasks.add.not_note", Path.GetFileName(path)), Path.GetFileName(path));
        var r = await WriteMdJobsAsync("task add: " + Path.GetFileName(path), [MdEdits.AppendLineJob(entry, line)]);
        return (r, null, Path.GetFileNameWithoutExtension(path));
    }

    /// <summary>T10 A: a new .md in a board column, opened in the editor.</summary>
    internal async Task<string?> CreateInColumnAsync(string status, string? tag)
    {
        string folder = ImportTargetFolder;
        string title = Tx("leafbase.new.title", _env.Now().ToString("yyyy-MM-dd HHmm", System.Globalization.CultureInfo.InvariantCulture));
        string text = Knowledge.Leafbase.NewNoteText(MdNoteFiles.FileTitle(title), status, tag, Today);
        var made = await Task.Run(() => MdNoteFiles.Create(folder, title, text));
        if (!made.Ok) return TxMessage(made.Text, made.Message);
        await OpenPathAsync(made.Path!, edit: true);
        RaiseNoteCreated(made);
        return null;
    }

    internal string DescribeWrite(NoteWriteResult r) => string.Join("\n", RenameDialogViewModel.Describe(r, Language));
}
