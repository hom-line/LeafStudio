using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Knowledge;
using DuplexScanPDF.Notes.Markdown;

namespace DuplexScanPDF.Notes.UI.ViewModels;

// ============================================================ LN3 (T3-T5 A): 待辦
public sealed class TaskRowViewModel(MdTaskItem item, string language, DateOnly today) : NotesViewModelBase
{
    private bool _busy;
    public MdTaskItem Item { get; } = item;
    public bool IsDone => Item.Done;
    public string Text => Item.CleanText;
    public string NoteText => Item.Title;
    public string FolderText => Item.Folder;
    public bool IsOverdue => TaskFilters.IsOverdue(Item, today);
    public bool HasDue => Item.Due is not null;
    public string DueText => Item.Due is { } d ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "";
    public bool HasPriority => Item.Priority != TaskPriority.None;
    public string PriorityText => Item.Priority switch
    {
        TaskPriority.High => MdTasks.High + " " + Tx("tasks.priority.high"),
        TaskPriority.Medium => MdTasks.Medium + " " + Tx("tasks.priority.medium"),
        TaskPriority.Low => MdTasks.Low + " " + Tx("tasks.priority.low"),
        _ => "",
    };
    public string CheckName => Tx("tasks.check.name", Item.CleanText);
    public bool IsBusy { get => _busy; set => Set(ref _busy, value); }
    public string LanguageAtStart { get; } = language;
}

public sealed class TasksViewModel : NotesViewModelBase
{
    private readonly AllNotesViewModel _owner;
    private IReadOnlyList<MdTaskItem> _all = [];
    private ObservableCollection<TaskRowViewModel> _rows = [];
    private TaskFilter _filter;
    private string? _folder;
    private string _search = "", _newText = "", _status = "";
    private DateTime? _newDue;
    private int _newPriority;
    private TaskCounts _counts = new(0, 0, 0, 0, 0);
    private bool _loaded, _busy;
    private int _reloads, _generation;

    public TasksViewModel(AllNotesViewModel owner)
    {
        _owner = owner;
        var s = owner.KnowSettings;
        _filter = Enum.TryParse<TaskFilter>(s.TaskFilter, out var f) ? f : TaskFilter.Open;
        _folder = s.TaskFolder;
        SetFilterCommand = new RelayCommand(p => { if (p is TaskFilter t) Filter = t; else if (Enum.TryParse<TaskFilter>(p as string, out var u)) Filter = u; });
        ToggleCommand = new RelayCommand(p => { if (p is TaskRowViewModel r) _ = ToggleAsync(r); });
        OpenCommand = new RelayCommand(p =>
        {
            if (p is TaskRowViewModel r && owner.Entries.FirstOrDefault(e => string.Equals(e.Path, r.Item.Path, StringComparison.OrdinalIgnoreCase)) is { } entry)
                LastWork = owner.OpenAtLineAsync(entry, r.Item.Line);
        });
        AddCommand = new RelayCommand(() => _ = AddAsync());
        BackCommand = new RelayCommand(owner.CloseKnowledge);
    }

    public ObservableCollection<TaskRowViewModel> Rows { get => _rows; private set => Set(ref _rows, value); }
    public ObservableCollection<string> Folders { get; } = [];
    public IReadOnlyList<MdTaskItem> All => _all;
    public TaskCounts Counts { get => _counts; private set { if (Set(ref _counts, value)) RaiseCounts(); } }
    public string CountsText => Tx("tasks.counts", _counts.Open, _counts.Overdue, _counts.Done);
    public bool HasOverdue => _counts.Overdue > 0;
    public string FilterText(TaskFilter f) => f switch
    {
        TaskFilter.Open => Tx("tasks.filter.open", _counts.Open),
        TaskFilter.Today => Tx("tasks.filter.today", _counts.Today),
        TaskFilter.Overdue => Tx("tasks.filter.overdue", _counts.Overdue),
        TaskFilter.High => Tx("tasks.filter.high", _counts.High),
        _ => Tx("tasks.filter.done", _counts.Done),
    };
    public string FilterOpenText => FilterText(TaskFilter.Open);
    public string FilterTodayText => FilterText(TaskFilter.Today);
    public string FilterOverdueText => FilterText(TaskFilter.Overdue);
    public string FilterHighText => FilterText(TaskFilter.High);
    public string FilterDoneText => FilterText(TaskFilter.Done);

    public TaskFilter Filter
    {
        get => _filter;
        set { if (Set(ref _filter, value)) { _owner.KnowSettings.TaskFilter = value.ToString(); _owner.SaveKnowSettings(); ApplyView(); } }
    }
    /// <summary>Null: every folder.</summary>
    public string? Folder
    {
        get => _folder;
        set
        {
            string? v = string.IsNullOrEmpty(value) || value == Tx("tasks.folder.all") ? null : value;
            if (!Set(ref _folder, v)) return;
            _owner.KnowSettings.TaskFolder = v; _owner.SaveKnowSettings();
            Raise(nameof(FolderChoice));
            ApplyView();
        }
    }
    /// <summary>The folder menu's text (全部資料夾 for null).</summary>
    /// <remarks>Null (the menu while its list is refilled) is ignored.</remarks>
    public string FolderChoice { get => _folder ?? Tx("tasks.folder.all"); set { if (value is not null) Folder = value; } }
    public string Search { get => _search; set { if (Set(ref _search, value ?? "")) ApplyView(); } }

    public string NewText { get => _newText; set => Set(ref _newText, value ?? ""); }
    public DateTime? NewDue { get => _newDue; set => Set(ref _newDue, value); }
    /// <summary>0 一般, 1 高, 2 中, 3 低.</summary>
    public int NewPriority { get => _newPriority; set => Set(ref _newPriority, Math.Clamp(value, 0, 3)); }
    public IReadOnlyList<string> PriorityChoices => [Tx("tasks.add.priority.none"), MdTasks.High + " " + Tx("tasks.priority.high"),
        MdTasks.Medium + " " + Tx("tasks.priority.medium"), MdTasks.Low + " " + Tx("tasks.priority.low")];

    public string StatusText { get => _status; set { if (Set(ref _status, value ?? "")) Raise(nameof(HasStatus)); } }
    public bool HasStatus => _status.Length > 0;
    public bool IsBusy { get => _busy; private set => Set(ref _busy, value); }
    public bool IsLoaded { get => _loaded; private set { if (Set(ref _loaded, value)) Raise(nameof(IsEmpty)); } }
    public bool IsEmpty => _loaded && _rows.Count == 0;
    public string EmptyText => Tx(_all.Count == 0 ? "tasks.empty.none" : "tasks.empty");
    /// <summary>How many reloads finished (tests wait for it).</summary>
    public int Reloads => _reloads;
    /// <summary>The last write, open or add (tests wait for it); <see cref="LoadTask"/> is the last reading.</summary>
    public Task? LastWork { get; private set; }
    public Task? LoadTask { get; private set; }

    public RelayCommand SetFilterCommand { get; }
    public RelayCommand ToggleCommand { get; }
    public RelayCommand OpenCommand { get; }
    public RelayCommand AddCommand { get; }
    public RelayCommand BackCommand { get; }

    /// <summary>The tasks of every Markdown note, read in the background (only notes that changed are read again).</summary>
    public void Reload()
    {
        var entries = _owner.Entries;
        var facts = _owner.Facts;
        LoadTask = Run();
        async Task Run()
        {
            int gen = ++_generation;
            var tasks = await Task.Run(() => facts.Update(entries).SelectMany(f => f.Tasks).ToList());
            if (gen != _generation) return;          // a newer reading is on its way
            _all = tasks;
            var folders = TaskFilters.Folders(tasks);
            Folders.Clear();
            Folders.Add(Tx("tasks.folder.all"));
            foreach (var f in folders) Folders.Add(f);
            if (_folder is not null && !folders.Contains(_folder, StringComparer.OrdinalIgnoreCase)) { _folder = null; }
            Raise(nameof(FolderChoice));
            ApplyView();
            IsLoaded = true;
            _reloads++;
            Raise(nameof(Reloads));
        }
    }

    private void ApplyView()
    {
        var today = _owner.Today;
        Counts = TaskFilters.Count(_all, today);
        var list = TaskFilters.Apply(_all, _filter, _folder, _search, today);
        Rows = new ObservableCollection<TaskRowViewModel>(list.Select(t => new TaskRowViewModel(t, Language, today) { Language = Language }));
        Raise(nameof(IsEmpty)); Raise(nameof(EmptyText));
    }

    private void RaiseCounts()
    {
        Raise(nameof(CountsText)); Raise(nameof(HasOverdue));
        Raise(nameof(FilterOpenText)); Raise(nameof(FilterTodayText)); Raise(nameof(FilterOverdueText));
        Raise(nameof(FilterHighText)); Raise(nameof(FilterDoneText));
    }

    /// <summary>T4 A: only the box of that line, checked to be still the line shown.</summary>
    public Task ToggleAsync(TaskRowViewModel row)
    {
        if (_busy) return Task.CompletedTask;
        return LastWork = Run();
        async Task Run()
        {
            if (_owner.Entries.FirstOrDefault(e => e.IsMarkdownNote && string.Equals(e.Path, row.Item.Path, StringComparison.OrdinalIgnoreCase)) is not { } entry) return;
            IsBusy = true; row.IsBusy = true;
            try
            {
                var r = await _owner.WriteMdJobsAsync("task: " + Path.GetFileName(entry.Path), [MdEdits.ToggleTaskJob(entry, row.Item.Line, row.Item.RawLine)]);
                var item = r.Items.FirstOrDefault();
                StatusText = r.Completed && r.Written > 0 ? Tx("tasks.saved", entry.Title)
                    : item?.Error?.Contains(MdEdits.TaskMoved, StringComparison.Ordinal) == true ? Tx("tasks.moved")
                    : _owner.DescribeWrite(r);
            }
            finally { IsBusy = false; row.IsBusy = false; }
        }
    }

    /// <summary>T5 A: 快速新增 into today's note.</summary>
    public Task AddAsync()
    {
        string text = NewText.Trim();
        if (text.Length == 0) { StatusText = Tx("tasks.add.empty"); return Task.CompletedTask; }
        if (_busy) return Task.CompletedTask;
        var priority = _newPriority switch { 1 => TaskPriority.High, 2 => TaskPriority.Medium, 3 => TaskPriority.Low, _ => TaskPriority.None };
        DateOnly? due = _newDue is { } d ? DateOnly.FromDateTime(d) : null;
        string line = MdTasks.NewLine(text, priority, due);
        return LastWork = Run();
        async Task Run()
        {
            IsBusy = true;
            try
            {
                var (r, problem, name) = await _owner.AppendToDailyAsync(line);
                if (problem is not null) { StatusText = problem; return; }
                if (r is { Completed: true, Written: > 0 })
                {
                    StatusText = Tx("tasks.add.done", name);
                    NewText = ""; NewDue = null; NewPriority = 0;
                }
                else if (r is not null) StatusText = _owner.DescribeWrite(r);
            }
            finally { IsBusy = false; }
        }
    }

    protected override void OnLanguageChanged()
    {
        foreach (var r in _rows) r.Language = Language;
        if (Folders.Count > 0) Folders[0] = Tx("tasks.folder.all");
        Raise(nameof(PriorityChoices));
    }
}

// ============================================================ LN3 (T6-T10 A): 表格、狀態看板
public sealed record StatusChoice(string Value, string Label)
{
    public override string ToString() => Label;
}

public sealed class LeafbaseRowViewModel(LeafbaseRow row, LeafbaseViewModel owner) : NotesViewModelBase
{
    private bool _selected;
    public LeafbaseRow Row { get; } = row;
    public string Title => Row.Title;
    public string Status => Row.Status;
    public string StatusLabel => owner.StatusLabel(Row.Status);
    public bool StatusEditable => Row.Facts.StatusEditable;
    public string FolderText => Row.Folder;
    public string TagsText => string.Join(" ", Row.Tags.Select(t => "#" + t));
    public string BacklinksText => Row.Backlinks.ToString(CultureInfo.InvariantCulture);
    public string WordsText => Row.Facts.Words.ToString(CultureInfo.InvariantCulture);
    public string TasksText => Row.Facts.TasksTotal == 0 ? "" : Row.Facts.TasksDone.ToString(CultureInfo.InvariantCulture) + "/" + Row.Facts.TasksTotal.ToString(CultureInfo.InvariantCulture);
    public string ModifiedText => Row.Entry.ModifiedUtc is { } m ? m.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "";
    public string Field(string key) => Row.Field(key);
    /// <summary>狀態看板: chosen with Ctrl+click (several move together).</summary>
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
    public string CardName => Tx("leafbase.card.name", Title, StatusLabel);
}

public sealed class BoardColumnViewModel(string status, string label, IReadOnlyList<LeafbaseRowViewModel> cards) : NotesViewModelBase
{
    public string Status { get; } = status;
    public string Label { get; } = label;
    public IReadOnlyList<LeafbaseRowViewModel> Cards { get; } = cards;
    public string Heading => Label + " (" + Cards.Count.ToString(CultureInfo.InvariantCulture) + ")";
}

/// <summary>One planned move of the 狀態看板 (several cards: listed first, written on 確定).</summary>
public sealed record BoardMove(LeafbaseRowViewModel Card, string To);

public sealed class LeafbaseViewModel : NotesViewModelBase
{
    public static readonly IReadOnlyList<string> FixedColumns = ["title", "status", "folder", "tags", "backlinks", "words", "tasks", "modified"];
    private readonly AllNotesViewModel _owner;
    private IReadOnlyList<LeafbaseRow> _all = [];
    private IReadOnlyList<MdFacts> _facts = [];
    private ObservableCollection<LeafbaseRowViewModel> _rows = [];
    private ObservableCollection<BoardColumnViewModel> _columns = [];
    private readonly HashSet<string> _selected = new(StringComparer.OrdinalIgnoreCase);
    private bool _board, _ascending, _loaded, _busy;
    private LeafbaseSort _sort;
    private string? _folder, _tag;
    private string _search = "", _status = "";
    private RestorePoint? _undo;
    private IReadOnlyList<BoardMove> _pending = [];
    private int _reloads, _generation;

    public LeafbaseViewModel(AllNotesViewModel owner)
    {
        _owner = owner;
        var s = owner.KnowSettings;
        _board = s.Board;
        _sort = Enum.TryParse<LeafbaseSort>(s.Sort, out var so) ? so : LeafbaseSort.Modified;
        _ascending = s.Ascending;
        _folder = s.Folder; _tag = s.Tag;
        ExtraColumns = new ObservableCollection<string>(s.Columns);
        SortCommand = new RelayCommand(p => { if (Enum.TryParse<LeafbaseSort>(p as string, out var x) || p is LeafbaseSort) SortBy(p is LeafbaseSort y ? y : x); });
        ShowTableCommand = new RelayCommand(() => IsBoard = false);
        ShowBoardCommand = new RelayCommand(() => IsBoard = true);
        OpenCommand = new RelayCommand(p => { if (p is LeafbaseRowViewModel r) owner.OpenEntry(r.Row.Entry); });
        ToggleColumnCommand = new RelayCommand(p => { if (p is string k) ToggleColumn(k); });
        UndoCommand = new RelayCommand(() => _ = UndoAsync());
        ConfirmMoveCommand = new RelayCommand(() => _ = ConfirmMovesAsync());
        CancelMoveCommand = new RelayCommand(() => Pending = []);
        NewCommand = new RelayCommand(p => _ = NewInColumnAsync(p as string ?? ""));
        BackCommand = new RelayCommand(owner.CloseKnowledge);
    }

    public ObservableCollection<LeafbaseRowViewModel> Rows { get => _rows; private set => Set(ref _rows, value); }
    public ObservableCollection<BoardColumnViewModel> Columns { get => _columns; private set => Set(ref _columns, value); }
    public ObservableCollection<string> ExtraColumns { get; }
    public ObservableCollection<string> Folders { get; } = [];
    public ObservableCollection<string> TagChoices { get; } = [];
    public IReadOnlyList<string> AvailableFields { get; private set; } = [];
    public IReadOnlyList<StatusChoice> StatusChoices { get; private set; } = [];
    public IReadOnlyList<LeafbaseRow> AllRows => _all;

    public bool IsBoard
    {
        get => _board;
        set { if (Set(ref _board, value)) { Raise(nameof(IsTable)); _owner.KnowSettings.Board = value; _owner.SaveKnowSettings(); ClearSelection(); } }
    }
    public bool IsTable => !_board;
    public LeafbaseSort Sort => _sort;
    public bool Ascending => _ascending;
    public string? Folder
    {
        get => _folder;
        set
        {
            string? v = string.IsNullOrEmpty(value) || value == Tx("leafbase.folder.all") ? null : value;
            if (!Set(ref _folder, v)) return;
            _owner.KnowSettings.Folder = v; _owner.SaveKnowSettings(); Raise(nameof(FolderChoice)); ApplyView();
        }
    }
    public string FolderChoice { get => _folder ?? Tx("leafbase.folder.all"); set { if (value is not null) Folder = value; } }
    public string? Tag
    {
        get => _tag;
        set
        {
            string? v = string.IsNullOrEmpty(value) || value == Tx("leafbase.tag.all") ? null : value.TrimStart('#');
            if (!Set(ref _tag, v)) return;
            _owner.KnowSettings.Tag = v; _owner.SaveKnowSettings(); Raise(nameof(TagChoice)); ApplyView();
        }
    }
    public string TagChoice { get => _tag is null ? Tx("leafbase.tag.all") : "#" + _tag; set { if (value is not null) Tag = value; } }
    public string Search { get => _search; set { if (Set(ref _search, value ?? "")) ApplyView(); } }
    public string StatusText { get => _status; set { if (Set(ref _status, value ?? "")) Raise(nameof(HasStatus)); } }
    public bool HasStatus => _status.Length > 0;
    public bool CanUndo => _undo is not null;
    public bool IsBusy { get => _busy; private set => Set(ref _busy, value); }
    public bool IsLoaded { get => _loaded; private set { if (Set(ref _loaded, value)) Raise(nameof(IsEmpty)); } }
    public bool IsEmpty => _loaded && _all.Count == 0;
    public int Reloads => _reloads;
    /// <summary>The last write, open or add (tests wait for it); <see cref="LoadTask"/> is the last reading.</summary>
    public Task? LastWork { get; private set; }
    public Task? LoadTask { get; private set; }

    public IReadOnlyList<BoardMove> Pending { get => _pending; private set { _pending = value; Raise(nameof(Pending)); Raise(nameof(IsAsking)); Raise(nameof(PendingText)); } }
    public bool IsAsking => _pending.Count > 0;
    public string PendingText => _pending.Count == 0 ? "" : Tx("leafbase.move.ask", _pending.Count) + "\n" +
        string.Join("\n", _pending.Select(m => Tx("leafbase.move.line", m.Card.Title, StatusLabel(m.Card.Status), StatusLabel(m.To))));

    public RelayCommand SortCommand { get; }
    public RelayCommand ShowTableCommand { get; }
    public RelayCommand ShowBoardCommand { get; }
    public RelayCommand OpenCommand { get; }
    public RelayCommand ToggleColumnCommand { get; }
    public RelayCommand UndoCommand { get; }
    public RelayCommand ConfirmMoveCommand { get; }
    public RelayCommand CancelMoveCommand { get; }
    public RelayCommand NewCommand { get; }
    public RelayCommand BackCommand { get; }

    public string StatusLabel(string status) => status.ToLowerInvariant() switch
    {
        "" => Tx("leafbase.status.none"),
        "idea" => Tx("leafbase.status.idea"),
        "active" => Tx("leafbase.status.active"),
        "in-progress" => Tx("leafbase.status.in-progress"),
        "done" => Tx("leafbase.status.done"),
        _ => status,
    };

    public string ColumnHeading(string key) => FixedColumns.Contains(key) ? Tx("leafbase.col." + key) : key;

    public void Reload()
    {
        var entries = _owner.Entries;
        var cache = _owner.Facts;
        LoadTask = Run();
        async Task Run()
        {
            int gen = ++_generation;
            var (facts, rows) = await Task.Run(() => { var f = cache.Update(entries); return (f, Knowledge.Leafbase.Rows(f, entries)); });
            if (gen != _generation) return;          // a newer reading is on its way
            _facts = facts;
            _all = rows;
            AvailableFields = Knowledge.Leafbase.FieldKeys(facts).Where(k => !FixedColumns.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList();
            Raise(nameof(AvailableFields));
            Folders.Clear(); Folders.Add(Tx("leafbase.folder.all"));
            foreach (var f in Knowledge.Leafbase.Folders(rows)) Folders.Add(f);
            TagChoices.Clear(); TagChoices.Add(Tx("leafbase.tag.all"));
            foreach (var t in Knowledge.Leafbase.AllTags(rows)) TagChoices.Add("#" + t);
            Raise(nameof(FolderChoice)); Raise(nameof(TagChoice));
            ApplyView();
            IsLoaded = true;
            _reloads++;
            Raise(nameof(Reloads));
        }
    }

    private void ApplyView()
    {
        var filtered = Knowledge.Leafbase.Filter(_all, _folder, _tag, _search);
        var vms = new Dictionary<string, LeafbaseRowViewModel>(StringComparer.OrdinalIgnoreCase);
        LeafbaseRowViewModel Vm(LeafbaseRow r)
        {
            if (vms.TryGetValue(r.Entry.Path, out var v)) return v;
            v = new LeafbaseRowViewModel(r, this) { Language = Language, IsSelected = _selected.Contains(r.Entry.Path) };
            vms[r.Entry.Path] = v;
            return v;
        }
        Rows = new ObservableCollection<LeafbaseRowViewModel>(Knowledge.Leafbase.Sort(filtered, _sort, _ascending).Select(Vm));
        var cols = Knowledge.Leafbase.Columns(filtered);
        Columns = new ObservableCollection<BoardColumnViewModel>(cols.Select(c => new BoardColumnViewModel(c.Status, StatusLabel(c.Status), c.Rows.Select(Vm).ToList()) { Language = Language }));
        StatusChoices = Knowledge.Leafbase.Columns(_all).Select(c => new StatusChoice(c.Status, StatusLabel(c.Status))).ToList();
        Raise(nameof(StatusChoices)); Raise(nameof(IsEmpty));
        _selected.IntersectWith(vms.Keys);
    }

    public void SortBy(LeafbaseSort sort)
    {
        if (_sort == sort) _ascending = !_ascending;
        else { _sort = sort; _ascending = sort is LeafbaseSort.Title or LeafbaseSort.Folder or LeafbaseSort.Status; }
        _owner.KnowSettings.Sort = _sort.ToString(); _owner.KnowSettings.Ascending = _ascending; _owner.SaveKnowSettings();
        Raise(nameof(Sort)); Raise(nameof(Ascending));
        ApplyView();
    }

    /// <summary>T6 A: add or take away a frontmatter column (shown only).</summary>
    public void ToggleColumn(string key)
    {
        var have = ExtraColumns.FirstOrDefault(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
        if (have is not null) ExtraColumns.Remove(have); else ExtraColumns.Add(key);
        _owner.KnowSettings.Columns = ExtraColumns.ToList(); _owner.SaveKnowSettings();
        Raise(nameof(ExtraColumns));
    }

    // ------------------------------------------------------------ selection (狀態看板)
    public IReadOnlyList<LeafbaseRowViewModel> SelectedCards => Columns.SelectMany(c => c.Cards).Where(c => c.IsSelected).ToList();

    /// <summary>A click: with Ctrl the card joins (or leaves) the chosen ones; without, it is the only one.</summary>
    public void Select(LeafbaseRowViewModel card, bool add)
    {
        if (!add) ClearSelection();
        card.IsSelected = !add || !card.IsSelected;
        if (card.IsSelected) _selected.Add(card.Row.Entry.Path); else _selected.Remove(card.Row.Entry.Path);
    }

    public void ClearSelection()
    {
        foreach (var c in Columns.SelectMany(c => c.Cards)) c.IsSelected = false;
        _selected.Clear();
    }

    // ------------------------------------------------------------ T7, T9 A: writes
    /// <summary>T7 A: the table's status menu (one note: written at once, with 復原).</summary>
    public Task SetStatusAsync(LeafbaseRowViewModel row, string status) => Move([row], status, ask: false);

    /// <summary>T9 A: cards dropped on (or moved with Alt+←/→ to) the column of <paramref name="status"/>. One card is
    /// written at once (with 復原); several are listed first and written on 確定.</summary>
    public Task MoveAsync(IReadOnlyList<LeafbaseRowViewModel> cards, string status) => Move(cards, status, ask: cards.Count > 1);

    private Task Move(IReadOnlyList<LeafbaseRowViewModel> cards, string status, bool ask)
    {
        var moves = cards.Where(c => !string.Equals(c.Status, status, StringComparison.Ordinal)).Select(c => new BoardMove(c, status)).ToList();
        if (moves.Count == 0 || _busy) return Task.CompletedTask;
        if (moves.FirstOrDefault(m => !m.Card.StatusEditable) is { } locked) { StatusText = Tx("leafbase.status.readonly", locked.Card.Title); return Task.CompletedTask; }
        if (ask) { Pending = moves; return Task.CompletedTask; }
        return LastWork = Write(moves);
    }

    /// <summary>Alt+← / Alt+→: the chosen cards to the column on the left / right.</summary>
    public Task MoveSelected(int direction)
    {
        var chosen = SelectedCards;
        if (chosen.Count == 0) return Task.CompletedTask;
        var cols = Columns.ToList();
        int at = cols.FindIndex(c => c.Cards.Contains(chosen[0]));
        int to = at + Math.Sign(direction);
        if (at < 0 || to < 0 || to >= cols.Count) return Task.CompletedTask;
        return MoveAsync(chosen, cols[to].Status);
    }

    private Task ConfirmMovesAsync()
    {
        var moves = _pending;
        Pending = [];
        return moves.Count == 0 ? Task.CompletedTask : LastWork = Write(moves);
    }

    private async Task Write(IReadOnlyList<BoardMove> moves)
    {
        IsBusy = true;
        try
        {
            var r = await _owner.WriteMdJobsAsync(moves.Count == 1 ? "status: " + Path.GetFileName(moves[0].Card.Row.Entry.Path) : "status: " + moves.Count,
                moves.Select(m => MdEdits.SetStatusJob(m.Card.Row.Entry, m.To)).ToList());
            _undo = r.Written > 0 ? r.Point : null;
            Raise(nameof(CanUndo));
            if (r.Completed && r.Written > 0)
                StatusText = moves.Count == 1 ? Tx("leafbase.status.set", moves[0].Card.Title, StatusLabel(moves[0].To)) : Tx("leafbase.move.done", r.Written);
            else StatusText = _owner.DescribeWrite(r);
        }
        finally { IsBusy = false; }
    }

    private Task UndoAsync()
    {
        if (_undo is not { } point || _busy) return Task.CompletedTask;
        return LastWork = Run();
        async Task Run()
        {
            IsBusy = true;
            try
            {
                var results = await _owner.RestoreAsync(point);
                _undo = null;
                Raise(nameof(CanUndo));
                var bad = results.Where(x => x.Status is not ("RESTORED" or "NOT_NEEDED")).ToList();
                StatusText = bad.Count == 0 ? Tx("leafbase.undone") : Tx("leafbase.undo.failed", string.Join("、", bad.Select(b => Path.GetFileName(b.Path) + " " + b.Status)));
            }
            finally { IsBusy = false; }
        }
    }

    /// <summary>T10 A: 新增 in a column.</summary>
    public Task NewInColumnAsync(string status)
    {
        if (_busy) return Task.CompletedTask;
        return LastWork = Run();
        async Task Run()
        {
            IsBusy = true;
            try { if (await _owner.CreateInColumnAsync(status, _tag) is { } problem) StatusText = problem; }
            finally { IsBusy = false; }
        }
    }

    protected override void OnLanguageChanged()
    {
        if (_loaded) { ApplyView(); if (Folders.Count > 0) Folders[0] = Tx("leafbase.folder.all"); if (TagChoices.Count > 0) TagChoices[0] = Tx("leafbase.tag.all"); }
    }
}
