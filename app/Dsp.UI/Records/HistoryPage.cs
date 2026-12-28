using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.Records;

/// <summary>One row of the history page: the stored record refreshed from the disk (or, until the background refresh
/// reaches it, the stored record with Exists null).</summary>
public sealed record HistoryRow(HistoryItem Item, string KindText, string NameText, string CreatedText, string ModifiedText, string PagesText, string SizeText);

/// <summary>S4.13a spec 2.4 (history_ui._history_window): search, kind filter, the record switch, the rows, the status
/// line and the actions. The rows appear at once from the stored records; reading every file's dates runs off the UI
/// thread and fills them in (T112: 500 records, longest UI slice under 0.1 s). Contract and body by Claude (D173 B).</summary>
public sealed class HistoryViewModel : ViewModelBase
{
    /// <summary>The kind filter values, in order (全部, 匯出 PDF, 開啟的來源, 翻譯匯出): null = all.</summary>
    public static readonly IReadOnlyList<string?> KindFilters = [null, "export", "open", "translate"];

    private readonly AppRecords? _records;
    private readonly Func<string, string> _t;
    private readonly Action<string> _openInSystem;
    private string _search = "";
    private int _kindIndex;
    private IReadOnlyList<HistoryRow> _rows = [];
    private HistoryRow? _selected;
    private bool _refreshing;
    private int _generation;

    /// <summary><paramref name="records"/> null = no records at all (an empty, enabled-looking page; tests and builds
    /// without records). <paramref name="openInSystem"/> opens a file or folder with Windows' default program.</summary>
    public HistoryViewModel(AppRecords? records, Func<string, string> text, Action<string> openInSystem)
    {
        _records = records;
        _t = text;
        _openInSystem = openInSystem;
        Requery();
    }

    public string Search
    {
        get => _search;
        set { if (Set(ref _search, value ?? "")) Requery(); }
    }

    /// <summary>Index into <see cref="KindFilters"/>.</summary>
    public int KindIndex
    {
        get => _kindIndex;
        set { if (Set(ref _kindIndex, Math.Clamp(value, 0, KindFilters.Count - 1))) Requery(); }
    }

    /// <summary>The 記錄歷史 switch (History.enabled).</summary>
    public bool Enabled
    {
        get => _records?.History.Enabled ?? true;
        set
        {
            if (_records is null || value == Enabled) return;
            try { _records.History.SetEnabled(value); }
            catch (Exception e) when (AppRecords.IsDiskProblem(e)) { }
            _records.RaiseHistoryChanged();
            Raise(nameof(Enabled));
            Raise(nameof(Status));
        }
    }

    public IReadOnlyList<HistoryRow> Rows => _rows;

    public HistoryRow? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value)) return;
            Raise(nameof(CanOpen));
            Raise(nameof(CanOpenFolder));
            Raise(nameof(CanReuse));
            Raise(nameof(CanRemove));
        }
    }

    /// <summary>"N 筆紀錄" + "，M 筆檔案已移動或刪除" + "；目前沒有記錄新的歷史".</summary>
    public string Status
    {
        get
        {
            int missing = _rows.Count(r => r.Item.Exists == false);
            return string.Format(CultureInfo.InvariantCulture, _t("history.count"), _rows.Count)
                   + (missing > 0 ? string.Format(CultureInfo.InvariantCulture, _t("history.count.missing"), missing) : "")
                   + (Enabled ? "" : _t("history.count.off"));
        }
    }

    /// <summary>True while the dates of the shown rows are being read.</summary>
    public bool Refreshing
    {
        get => _refreshing;
        private set => Set(ref _refreshing, value);
    }

    public bool CanOpen => _selected?.Item.Exists == true;
    public bool CanOpenFolder => _selected?.Item.Exists == true;
    public bool CanReuse => _selected?.Item.Exists == true;
    public bool CanRemove => _selected is not null;

    /// <summary>Reads the history file again and the rows (the page calls it each time it is shown).</summary>
    public void Refresh()
    {
        try { _records?.History.Reload(); }
        catch (Exception e) when (AppRecords.IsDiskProblem(e)) { }
        Raise(nameof(Enabled));
        Requery();
    }

    /// <summary>開啟: the selected file with the system program; a message (returned) when it is gone, else null.</summary>
    public string? Open()
    {
        if (_selected?.Item is not { } item) return null;
        bool exists = item.Exists ?? (File.Exists(item.Path) || Directory.Exists(item.Path));
        if (!exists) return Format("history.missing.file", item.Path);
        return Launch(item.Path);
    }

    /// <summary>開啟所在資料夾: a folder record's own folder, else the file's folder; a message when it is gone.</summary>
    public string? OpenFolder()
    {
        if (_selected?.Item is not { } item) return null;
        string folder = item.IsFolder ? item.Path : item.Folder;
        if (!Directory.Exists(folder)) return Format("history.missing.folder", folder);
        return Launch(folder);
    }

    /// <summary>用它重新開始: (mode, path) for the shell: a folder → "collection" (or the recorded ① ② ③ mode of an
    /// "open" folder record), a file → "edit"; null when nothing usable is selected.</summary>
    public (string Mode, string Path)? Reuse()
    {
        if (_selected?.Item is not { Exists: true } item) return null;
        string mode = item.IsFolder ? "collection" : "edit";
        if (item.Kind == "open" && item.IsFolder && item.Mode is "collection" or "repair" or "edit") mode = item.Mode;
        return (mode, item.Path);
    }

    public void Remove()
    {
        if (_records is null || _selected?.Item is not { } item) return;
        try { _records.History.Remove(item.Id); }
        catch (Exception e) when (AppRecords.IsDiskProblem(e)) { }
        _records.RaiseHistoryChanged();
        _records.RaiseSyncWorthy();
        Requery();
    }

    /// <summary>Clears everything (the page asks first).</summary>
    public void ClearAll()
    {
        if (_records is null) return;
        try { _records.History.Clear(); }
        catch (Exception e) when (AppRecords.IsDiskProblem(e)) { }
        _records.RaiseHistoryChanged();
        Requery();
    }

    private string? Launch(string path)
    {
        try
        {
            _openInSystem(path);
            return null;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            Diagnostics.Record(e);
            return _t("error.operation");
        }
    }

    private string Format(string key, string value) => string.Format(CultureInfo.InvariantCulture, _t(key), value);

    /// <summary>The stored records that match at once, then their dates and sizes from the disk in the background.</summary>
    private void Requery()
    {
        var history = _records?.History;
        var items = history?.Search(_search, KindFilters[_kindIndex]) ?? [];
        int generation = ++_generation;
        SetRows(items.Select(MakeRow).ToList());
        if (history is null || items.Count == 0)
        {
            Refreshing = false;
            return;
        }
        Refreshing = true;
        Task.Run(() => items.Select(i => MakeRow(history.Refresh(i))).ToList()).ContinueWith(t =>
        {
            if (t.IsFaulted) _ = t.Exception;
            Dispatcher.UIThread.Post(() =>
            {
                if (generation != _generation) return;
                if (t.IsCompletedSuccessfully) SetRows(t.Result);
                Refreshing = false;
            });
        }, TaskScheduler.Default);
    }

    private void SetRows(IReadOnlyList<HistoryRow> rows)
    {
        string? keep = _selected?.Item.Id;
        _rows = rows;
        Raise(nameof(Rows));
        Selected = keep is null ? null : rows.FirstOrDefault(r => r.Item.Id == keep);
        // the same item refreshed is a new row object: the buttons follow its new state
        Raise(nameof(CanOpen));
        Raise(nameof(CanOpenFolder));
        Raise(nameof(CanReuse));
        Raise(nameof(CanRemove));
        Raise(nameof(Status));
    }

    private HistoryRow MakeRow(HistoryItem i)
    {
        string kind = _t("history.kind." + i.Kind);
        if (kind.Length == 0 || kind == "history.kind." + i.Kind) kind = i.Kind;
        return new HistoryRow(i, kind, i.Name + (i.Exists == false ? _t("history.gone") : ""), AppStore.Iso(i.Created), AppStore.Iso(i.Modified),
            i.Pages?.ToString(CultureInfo.InvariantCulture) ?? "", i.IsFolder ? "" : AppStore.HumanSize(i.Size));
    }
}

/// <summary>S4.13a spec 2.4: the history page (nav entry 歷史, D169 A). Leaf look: a header row (title, search box,
/// kind filter, 記錄歷史 switch), the table (seven columns; gone files grey with "（已不存在）"), the status line, the
/// action row and the note. Double-click or Enter on a row = 開啟. Messages show in the page (a status bar or a Leaf
/// dialog), never a blocking Windows box. Contract and body by Claude (D173 B).</summary>
public sealed class HistoryPage : UserControl, IStandardKeys
{
    public static class Names
    {
        public const string Page = "HistoryPage", Search = "HistorySearch", Kind = "HistoryKind", Enabled = "HistoryEnabled",
            Table = "HistoryTable", Status = "HistoryStatus", Message = "HistoryMessage", Open = "HistoryOpen", Folder = "HistoryFolder",
            Reuse = "HistoryReuse", Remove = "HistoryRemove", Clear = "HistoryClear", Note = "HistoryNote";
        /// <summary>Row i of the table (in the shown order): RowPrefix + i.</summary>
        public const string RowPrefix = "HistoryRow";
    }

    private const string Columns = "110,2*,3*,150,150,56,86";

    private sealed record RowView(int Index, HistoryRow Row);

    private readonly Func<string, string> _text;
    private readonly TextBox _search;
    private readonly ComboBox _kind;
    private readonly CheckBox _enabled;
    private readonly ListBox _table;
    private readonly TextBlock _status, _message;
    private readonly LeafButton _open, _folder, _reuse, _remove, _clear, _chatLog;
    private bool _updating;

    public HistoryPage(HistoryViewModel vm, Func<string, string> text, UiPrefs? prefs = null, bool english = false)
    {
        ViewModel = vm;
        _text = text;
        Name = Names.Page;
        Confirm = q => RecordsUi.Ask(this, T("history.heading"), q, text, prefs, english);

        var title = RecordsUi.Label("", T("history.heading"), 19);
        title.FontWeight = FontWeight.SemiBold;
        _search = new TextBox { Name = Names.Search, PlaceholderText = T("history.search"), Width = 260, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(_search, T("history.search"));
        _kind = new ComboBox
        {
            Name = Names.Kind, MinWidth = 150, VerticalAlignment = VerticalAlignment.Center,
            ItemsSource = HistoryViewModel.KindFilters.Select(k => T("history.kind." + (k ?? "all"))).ToList(),
            SelectedIndex = vm.KindIndex,
        };
        AutomationProperties.SetName(_kind, T("history.col.kind"));
        _enabled = RecordsUi.Check(Names.Enabled, T("history.enabled"));
        var header = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 12, LineSpacing = 8 };
        header.Children.Add(title);
        header.Children.Add(_search);
        header.Children.Add(_kind);
        header.Children.Add(_enabled);
        _chatLog = RecordsUi.Button(DuplexScanPDF.Shell.UI.Chat.ChatLogView.Open, T("chat.log"), LeafButtonKind.Secondary, prefs, english, () =>
        {
            _own ??= Content;
            Content = new DuplexScanPDF.Shell.UI.Chat.ChatLogView(Chat!, text, prefs, english, () => Content = _own, ShowWaiting);
        });
        _waiting = () => new DuplexScanPDF.Shell.UI.Chat.ChatWaitingView(Chat!, text, prefs, english, () => Content = _own, ShowRequest);
        _request = task => new DuplexScanPDF.Shell.UI.Chat.ChatRequestView(Chat!, task, text, prefs, english, ShowWaiting);
        _chatLog.IsVisible = false;
        header.Children.Add(_chatLog);

        var heads = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), Margin = new Thickness(12, 0, 12, 0) };
        string[] keys = ["history.col.kind", "history.col.name", "history.col.folder", "history.col.created", "history.col.modified", "history.col.pages", "history.col.size"];
        for (int i = 0; i < keys.Length; i++)
        {
            var h = RecordsUi.Label("", T(keys[i]), LeafMetrics.Small, token: "Muted");
            h.FontWeight = FontWeight.SemiBold;
            h.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetColumn(h, i);
            heads.Children.Add(h);
        }
        _table = new ListBox
        {
            Name = Names.Table, SelectionMode = SelectionMode.Single,
            ItemTemplate = new FuncDataTemplate<RowView>((rv, _) => BuildRow(rv), supportsRecycling: false),
        };
        _table[!ListBox.BackgroundProperty] = Leaf.Res("Card");
        AutomationProperties.SetName(_table, T("history.heading"));
        _table.SelectionChanged += (_, _) =>
        {
            if (_updating) return;
            ViewModel.Selected = (_table.SelectedItem as RowView)?.Row;
        };
        _table.DoubleTapped += (_, _) => DoOpen();
        _table.KeyDown += (_, e) => { if (e.Key == Key.Enter) { DoOpen(); e.Handled = true; } };
        var tableCard = new Border { CornerRadius = new CornerRadius(LeafMetrics.RowRadius), ClipToBounds = true, Child = _table };

        _status = RecordsUi.Label(Names.Status, "", LeafMetrics.Small, token: "Muted");
        _message = RecordsUi.Label(Names.Message, "", LeafMetrics.Small, wrap: true, token: "Warn");
        _open = RecordsUi.Button(Names.Open, T("history.open"), LeafButtonKind.Primary, prefs, english, DoOpen);
        _folder = RecordsUi.Button(Names.Folder, T("history.folder"), LeafButtonKind.Secondary, prefs, english, () => Show(ViewModel.OpenFolder()));
        _reuse = RecordsUi.Button(Names.Reuse, T("history.reuse"), LeafButtonKind.Secondary, prefs, english, () =>
        {
            if (ViewModel.Reuse() is { } r) ReuseRequested?.Invoke(r.Mode, r.Path);
        });
        _remove = RecordsUi.Button(Names.Remove, T("history.remove"), LeafButtonKind.Secondary, prefs, english, () => { Show(null); ViewModel.Remove(); });
        _clear = RecordsUi.Button(Names.Clear, T("history.clear"), LeafButtonKind.Secondary, prefs, english, async () =>
        {
            var current = ViewContinuation.Capture(this);
            if (await Confirm(T("history.clear.ask")) && current()) { Show(null); ViewModel.ClearAll(); }
        });
        var actions = RecordsUi.Wrap(_open, _folder, _reuse, _remove, _clear);
        var note = RecordsUi.Label(Names.Note, T("history.note"), LeafMetrics.Small, wrap: true, token: "Muted");

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto,Auto,Auto"), RowSpacing = 6, Margin = new Thickness(12, 6, 12, 10) };
        Control[] rows = [header, heads, tableCard, _status, _message, actions, note];
        for (int i = 0; i < rows.Length; i++)
        {
            Grid.SetRow(rows[i], i);
            root.Children.Add(rows[i]);
        }
        Content = root;

        _search.TextChanged += (_, _) => { if (!_updating) ViewModel.Search = _search.Text ?? ""; };
        _kind.SelectionChanged += (_, _) => { if (!_updating && _kind.SelectedIndex >= 0) ViewModel.KindIndex = _kind.SelectedIndex; };
        _enabled.IsCheckedChanged += (_, _) => { if (!_updating) ViewModel.Enabled = _enabled.IsChecked == true; };
        Sync(rowsChanged: true);
    }

    public HistoryViewModel ViewModel { get; }

    /// <summary>Puts text on the clipboard (tests replace it). Default: the window's clipboard.</summary>
    public Func<string, Task>? CopyText { get; set; }

    // ------------------------------------------------------------------ S6.83g (G3 A): the standard keys of this page

    public bool Can(StandardKey key) => key is StandardKey.Copy or StandardKey.Delete or StandardKey.Refresh or StandardKey.Find;

    public string? Press(StandardKey key)
    {
        switch (key)
        {
            case StandardKey.Refresh:
                ViewModel.Refresh();
                return null;
            case StandardKey.Find:
                _search.Focus();
                _search.SelectAll();
                return null;
        }
        if (ViewModel.Selected?.Item is not { } item) return T("history.pick_first");
        if (key == StandardKey.Copy)
        {
            var copy = CopyText ?? (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard ? new Func<string, Task>(text => clipboard.SetTextAsync(text)) : null);
            if (copy is null) return null;
            _ = copy(item.Path);
            return T("history.copied");
        }
        Show(null);
        ViewModel.Remove();          // 從清單移除: the record, not the file
        return T("history.removed");
    }

    /// <summary>Asks a yes / no question (清除全部歷史); tests replace it. Default: a Leaf dialog.</summary>
    public Func<string, Task<bool>> Confirm { get; set; }
    /// <summary>用它重新開始 hands (mode, path) to the shell.</summary>
    public Action<string, string>? ReuseRequested { get; set; }
    /// <summary>S6.34 (H6 A): once Leaf Chat was turned on, a button shows what it did.</summary>
    public Chat.ChatBridge? Chat { get; init; }

    private readonly Func<Control> _waiting;
    private readonly Func<Chat.ChatTask, Control> _request;
    private object? _own;

    /// <summary>S6.37 (Y4 A): one request of Leaf Chat.</summary>
    public void ShowRequest(Chat.ChatTask task)
    {
        _own ??= Content;
        Content = _request(task);
    }

    /// <summary>S6.35 (Q4 A): 等你決定.</summary>
    public void ShowWaiting()
    {
        _own ??= Content;
        Content = _waiting();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ViewModel.PropertyChanged += OnViewModelChanged;
        _chatLog.IsVisible = Chat?.Used == true;
        ViewModel.Refresh();
        Sync(rowsChanged: true);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        ViewModel.PropertyChanged -= OnViewModelChanged;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e) =>
        Sync(rowsChanged: e.PropertyName is nameof(HistoryViewModel.Rows) or "" or null);

    private void Sync(bool rowsChanged)
    {
        _updating = true;
        try
        {
            if (_search.Text != ViewModel.Search) _search.Text = ViewModel.Search;
            if (_kind.SelectedIndex != ViewModel.KindIndex) _kind.SelectedIndex = ViewModel.KindIndex;
            _enabled.IsChecked = ViewModel.Enabled;
            if (rowsChanged)
                _table.ItemsSource = ViewModel.Rows.Select((r, i) => new RowView(i, r)).ToList();
            var selected = ViewModel.Selected;
            int index = -1;
            if (selected is not null)
                for (int i = 0; i < ViewModel.Rows.Count; i++)
                    if (ReferenceEquals(ViewModel.Rows[i], selected)) { index = i; break; }
            if (_table.SelectedIndex != index) _table.SelectedIndex = index;
            _status.Text = ViewModel.Status;
            _open.IsEnabled = ViewModel.CanOpen;
            _folder.IsEnabled = ViewModel.CanOpenFolder;
            _reuse.IsEnabled = ViewModel.CanReuse;
            _remove.IsEnabled = ViewModel.CanRemove;
        }
        finally { _updating = false; }
    }

    private void DoOpen() => Show(ViewModel.Open());

    private void Show(string? message)
    {
        _message.Text = message ?? "";
        _message.IsVisible = !string.IsNullOrEmpty(message);
    }

    private Control BuildRow(RowView? rv)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions(Columns), Background = Brushes.Transparent };
        if (rv is null) return grid;
        grid.Name = Names.RowPrefix + rv.Index;
        var r = rv.Row;
        bool gone = r.Item.Exists == false;
        string[] cells = [r.KindText, r.NameText, r.Item.Folder, r.CreatedText, r.ModifiedText, r.PagesText, r.SizeText];
        for (int i = 0; i < cells.Length; i++)
        {
            var cell = RecordsUi.Label("", cells[i], LeafMetrics.Small, token: gone ? "Muted" : "Text");
            cell.TextTrimming = TextTrimming.CharacterEllipsis;
            cell.Margin = new Thickness(0, 0, 8, 0);
            if (i == 2) ToolTip.SetTip(cell, r.Item.Path);
            Grid.SetColumn(cell, i);
            grid.Children.Add(cell);
        }
        AutomationProperties.SetName(grid, r.NameText);
        return grid;
    }

    private string T(string key) => _text(key);
}
