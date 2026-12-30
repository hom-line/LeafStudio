using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Notes.UI.Views;

public partial class MainView : UserControl
{
    /// <summary>Set by the host before the first visual attachment.</summary>
    public UiPrefs? Prefs { get; set; }
    public Func<Task<string?>>? PickFolder { get; set; }

    private AllNotesViewModel? _subscribed;
    private ActionRail? _rail;
    private RadioButton? _all, _graph, _boards, _tasksPill, _tablePill;
    private bool _syncingViews;
    internal Action? RailChoicesChanged { get; set; }
    internal Action? RebuildRootRows { get; set; }
    internal TextBlock? RootMessage { get; set; }

    public MainView()
    {
        InitializeComponent();
        ContentArea.SizeChanged += (_, e) => (DataContext as AllNotesViewModel)?.SetAvailableWidth(e.NewSize.Width);
        // S6.83j J9 A: Alt+← and the mouse's back button go from a note opened in the graph back to the graph
        // (in Leaf the shell asks TryInnerBack first; the notes centre on its own handles them here)
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Left && TryInnerBack()) e.Handled = true;
            // S6.83l (K10 A): a new note (in Leaf the shell takes the key first, wherever the person is)
            else if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.M && DataContext is AllNotesViewModel notes)
            {
                e.Handled = true;
                notes.StartDraft();
            }
            else if (DataContext is AllNotesViewModel n && OnMdKey(n, e)) e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsXButton1Pressed && TryInnerBack()) e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    /// <summary>LN2: Alt+D 今日筆記, Alt+T 範本 (E8, E9 A); on a Markdown note Ctrl+E 源碼／閱讀 and Ctrl+S 儲存 (E2, E3 A).</summary>
    internal static bool OnMdKey(AllNotesViewModel n, KeyEventArgs e)
    {
        if (n.Draft is not null || n.IsTemplatesOpen && e.Key != Key.Escape) return false;
        if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.D) { n.DailyCommand.Execute(null); return true; }
        if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.T) { n.NewFromTemplateCommand.Execute(null); return true; }
        if (e.Key == Key.Escape && n.IsTemplatesOpen) { n.CloseTemplates(); return true; }
        if (n.Detail is not { IsMarkdown: true } d || d.IsWindowCopy) return false;
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.E) { d.ToggleMdMode(); return true; }
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.S && d.IsEditing) { d.SaveCommand.Execute(null); return true; }
        return false;
    }

    /// <summary>S6.83j J9 A: back from a note opened in the graph to the graph; false when there is no such step.</summary>
    public bool TryInnerBack() => DataContext is AllNotesViewModel vm && (vm.TryLeaveDraft() || vm.TryBackToGraph());          // S6.83l: the new note first

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is not AllNotesViewModel vm) return;
        vm.Language = NotesScreenLeaf.Lang(Prefs);
        FontFamily = new Avalonia.Media.FontFamily(DuplexScanPDF.Shell.UI.Design.UiFonts.For(vm.Language));   // S6.58
        if (_rail is null) { BuildLeaf(vm); vm.OpenRememberedPage(); }          // LN3 (T11 A): the page left open last time
        NotesScreenLeaf.Relabel(this, vm.Language);
        // S6.58 (agy #6): the language changed while the notes centre was not shown (e.g. on the settings page)
        if (_shownLanguage is not null && _shownLanguage != vm.Language) LanguageChanged?.Invoke(vm.Language);
        _shownLanguage = vm.Language;
        if (Prefs is not null) { Prefs.Changed -= PrefsChanged; Prefs.Changed += PrefsChanged; }
        SearchRow.Transitions = Prefs?.AnimationsEnabled == false ? null : new Transitions
        {
            new DoubleTransition { Property = HeightProperty, Duration = TimeSpan.FromSeconds(0.2) },
        };
        SearchRow.Height = vm.IsSearchOpen ? 52 : 0;
        if (!ReferenceEquals(_subscribed, vm))
        {
            Unsubscribe();
            vm.PropertyChanged += VmChanged;
            vm.Roots.CollectionChanged += RootsChanged;
            _subscribed = vm;
        }
        SyncViewPills(vm);
        RailChoicesChanged?.Invoke();
        RebuildRootRows?.Invoke();
        UpdateEmptyHint(vm);
        vm.SetAvailableWidth(ContentArea.Bounds.Width > 0 ? ContentArea.Bounds.Width : Bounds.Width);
        if (vm.Entries.Count == 0 && !vm.IsLoading) _ = vm.LoadAsync();
        _ = vm.LoadDocumentsAsync();
    }

    /// <summary>S4.10 R6 (D146 A): a language change re-labels in place - the view models (bound texts), the keyed
    /// controls built in code, the rail - without rebuilding anything.</summary>
    private void PrefsChanged()
    {
        if (DataContext is not AllNotesViewModel vm) return;
        string lang = NotesScreenLeaf.Lang(Prefs);
        if (vm.Language == lang) return;
        vm.Language = lang;
        FontFamily = new Avalonia.Media.FontFamily(DuplexScanPDF.Shell.UI.Design.UiFonts.For(lang));   // S6.58
        NotesScreenLeaf.Relabel(this, lang);
        LanguageChanged?.Invoke(lang);
        _shownLanguage = lang;
        if (RootMessage?.IsVisible == true) RootMessage.Text = vm.RootProblemText;
    }

    /// <summary>S4.10 R6: raised after a language change, for the parts that are not keyed controls (the rail's
    /// segment names and status, the empty hint).</summary>
    internal event Action<string>? LanguageChanged;
    private string? _shownLanguage;

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (Prefs is not null) Prefs.Changed -= PrefsChanged;
        Unsubscribe();
        base.OnDetachedFromVisualTree(e);
    }

    private void Unsubscribe()
    {
        if (_subscribed is null) return;
        _subscribed.PropertyChanged -= VmChanged;
        _subscribed.Roots.CollectionChanged -= RootsChanged;
        _subscribed = null;
    }

    private void BuildLeaf(AllNotesViewModel vm)
    {
        BuildNewQuick(vm);          // S6.83l (K10 A); named by NameNew
        BuildNew(vm);
        NotesScreenLeaf.Add(ImportPdfHost, LeafButtonKind.Primary, NotesNames.ImportPdf, "notes.import", "import-pdf", Prefs,
            "ImportPdfCommand", tipKey: "notes.import.tip");
        NotesScreenLeaf.Add(ImportPdfHost, LeafButtonKind.Secondary, ExchangeNames.Open, "notes.xchg", "format", Prefs,
            "OpenExchangeCommand", tipKey: "notes.xchg.tip");
        // LN2 (E8, E9 A): 今日筆記 (Alt+D) and a new Markdown note from a template (Alt+T)
        NotesScreenLeaf.Add(ImportPdfHost, LeafButtonKind.Icon, NotesNames.Daily, "md.daily", "doc-note", Prefs,
            "DailyCommand", tipKey: "md.daily.tip");
        NotesScreenLeaf.Add(ImportPdfHost, LeafButtonKind.Icon, NotesNames.NewFromTemplate, "md.templates.new", "add-file", Prefs,
            "NewFromTemplateCommand", tipKey: "md.templates.new.tip");
        // LN4 (H13 A): 工具 → 筆記健檢…, 備份成 ZIP…
        var tools = NotesScreenLeaf.Add(ImportPdfHost, LeafButtonKind.Secondary, ToolsNames.Menu, "notes.tools", "settings", Prefs, tipKey: "notes.tools.tip");          // not "more": the header has no 更多 button (T89)
        MenuItem ToolItem(string name, string key, System.Windows.Input.ICommand command)
        {
            var item = new MenuItem { Name = name, Command = command };
            item.Bind(MenuItem.HeaderProperty, new Avalonia.Data.Binding("T[" + key + "]") { Source = vm });
            item.Bind(Avalonia.Automation.AutomationProperties.NameProperty, new Avalonia.Data.Binding("T[" + key + "]") { Source = vm });
            return item;
        }
        var toolsMenu = new MenuFlyout { Items = { ToolItem(ToolsNames.MenuDoctor, "notes.tools.doctor", vm.OpenDoctorCommand), ToolItem(ToolsNames.MenuBackup, "notes.tools.backup", vm.OpenBackupCommand) } };
        // the open list itself is named too (a screen reader says 工具; T190)
        toolsMenu.Opened += (_, _) =>
        {
            if (toolsMenu.Items.OfType<MenuItem>().FirstOrDefault()?.GetVisualAncestors().OfType<MenuFlyoutPresenter>().FirstOrDefault() is { } presenter)
                Avalonia.Automation.AutomationProperties.SetName(presenter, vm.T["notes.tools"]);
        };
        tools.Flyout = toolsMenu;

        var search = NotesScreenLeaf.Add(SearchToggleHost, LeafButtonKind.Icon, NotesNames.SearchToggle, "notes.search", "search", Prefs);
        search.Click += (_, _) =>
        {
            vm.ToggleSearchCommand.Execute(null);
            if (vm.IsSearchOpen) Dispatcher.UIThread.Post(() => SearchBox.Focus(), DispatcherPriority.Input);
        };
        _all = ViewChoice(NotesNames.ViewAll, "notes.view.all");
        _graph = ViewChoice(NotesNames.ViewGraph, "notes.view.graph");
        _boards = ViewChoice(NotesNames.ViewBoards, "notes.view.boards");
        _all.IsCheckedChanged += (_, _) =>
        {
            if (_syncingViews || _all.IsChecked != true) return;
            vm.Graph?.BackCommand.Execute(null);
            vm.Boards?.BackCommand.Execute(null);
            vm.CloseKnowledge();          // LN3 (and LN4's 筆記健檢)
            SyncViewPills(vm);
        };
        _graph.IsCheckedChanged += (_, _) =>
        {
            if (_syncingViews || _graph.IsChecked != true) return;
            vm.Boards?.BackCommand.Execute(null);
            vm.CloseDoctor();
            if (!vm.IsGraphOpen) vm.OpenGraphCommand.Execute(null);
            SyncViewPills(vm);
        };
        _boards.IsCheckedChanged += (_, _) =>
        {
            if (_syncingViews || _boards.IsChecked != true) return;
            vm.Graph?.BackCommand.Execute(null);
            vm.CloseDoctor();
            if (!vm.IsBoardsOpen) vm.OpenBoardsCommand.Execute(null);
            SyncViewPills(vm);
        };
        // LN3 (T1 A): 待辦 and 表格 (表格 holds 狀態看板 too)
        _tasksPill = ViewChoice(KnowledgeNames.ViewTasks, "notes.view.tasks");
        _tablePill = ViewChoice(KnowledgeNames.ViewTable, "notes.view.table");
        _tasksPill.IsCheckedChanged += (_, _) =>
        {
            if (_syncingViews || _tasksPill.IsChecked != true) return;
            vm.Leave(() => { vm.Graph?.BackCommand.Execute(null); vm.Boards?.BackCommand.Execute(null); if (!vm.IsTasksOpen) vm.OpenTasks(); });
            SyncViewPills(vm);
        };
        _tablePill.IsCheckedChanged += (_, _) =>
        {
            if (_syncingViews || _tablePill.IsChecked != true) return;
            vm.Leave(() => { vm.Graph?.BackCommand.Execute(null); vm.Boards?.BackCommand.Execute(null); if (!vm.IsLeafbaseOpen) vm.OpenLeafbase(); });
            SyncViewPills(vm);
        };
        var views = LeafSegments.Group(_all, _graph, _boards, _tasksPill, _tablePill);
        views.Name = NotesNames.ViewPills;
        ViewPillsHost.Children.Add(views);

        RecordingFilterIconHost.Children.Add(new LeafIcon { Glyph = "mic", Width = 16, Height = 16,
            IsHitTestVisible = false });
        _rail = NotesRail.Create(this, vm, Prefs);
        NotesRailHost.Children.Add(_rail);
    }

    private RadioButton ViewChoice(string name, string key) => NotesScreenLeaf.Keyed(new RadioButton
    { Name = name, GroupName = "NotesViews" }, key, NotesScreenLeaf.Lang(Prefs));

    private void SyncViewPills(AllNotesViewModel vm)
    {
        if (_all is null || _graph is null || _boards is null || _tasksPill is null || _tablePill is null) return;
        _syncingViews = true;
        _all.IsChecked = !vm.IsGraphOpen && !vm.IsBoardsOpen && !vm.IsTasksOpen && !vm.IsLeafbaseOpen && !vm.IsDoctorOpen;
        _graph.IsChecked = vm.IsGraphOpen;
        _boards.IsChecked = vm.IsBoardsOpen;
        _tasksPill.IsChecked = vm.IsTasksOpen;
        _tablePill.IsChecked = vm.IsLeafbaseOpen;
        _syncingViews = false;
    }

    private void VmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not AllNotesViewModel vm) return;
        if (e.PropertyName is nameof(AllNotesViewModel.IsListMode) or nameof(AllNotesViewModel.SortText))
            RailChoicesChanged?.Invoke();
        if (e.PropertyName is nameof(AllNotesViewModel.IsGridOpen) or nameof(AllNotesViewModel.IsGraphOpen)
            or nameof(AllNotesViewModel.IsBoardsOpen) or nameof(AllNotesViewModel.IsTasksOpen) or nameof(AllNotesViewModel.IsLeafbaseOpen)
            or nameof(AllNotesViewModel.IsDoctorOpen)) SyncViewPills(vm);
        if (e.PropertyName == nameof(AllNotesViewModel.IsBackupOpen) && vm.Backup is { } backup) backup.PickTarget = PickZipAsync;
        if (e.PropertyName == nameof(AllNotesViewModel.IsExchangeOpen))
        {
            ExchangeHost.Children.Clear();
            if (vm.Exchange is { } x)
            {
                var view = new NoteExchangeView(x);
                ExchangeHost.Children.Add(view);
                Dispatcher.UIThread.Post(() => view.Focus(), DispatcherPriority.Input);
            }
        }
        if (e.PropertyName == nameof(AllNotesViewModel.IsSearchOpen)) SearchRow.Height = vm.IsSearchOpen ? 52 : 0;
        if (e.PropertyName is nameof(AllNotesViewModel.EmptyText) or nameof(AllNotesViewModel.IsEmpty)) UpdateEmptyHint(vm);
    }

    private void RootsChanged(object? sender, NotifyCollectionChangedEventArgs e) => RebuildRootRows?.Invoke();

    private void UpdateEmptyHint(AllNotesViewModel vm) => EmptyHint.Text = vm.EmptyHintText;

    private void SearchBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || DataContext is not AllNotesViewModel vm) return;
        if (vm.IsSearchOpen) vm.ToggleSearchCommand.Execute(null);
        e.Handled = true;
    }

    /// <summary>Asks for a folder and adds it; a problem appears in the rail.</summary>
    public async Task AddRootAsync()
    {
        if (DataContext is not AllNotesViewModel vm) return;
        var current = ViewContinuation.Capture(this, () => DataContext);
        string? path = await (PickFolder ?? SystemPickFolder)();
        if (path is null || !current()) return;
        string? problem = vm.AddRoot(path);
        if (RootMessage is null) return;
        RootMessage.Text = problem ?? "";
        RootMessage.IsVisible = problem is not null;
    }

    /// <summary>LN4: where the ZIP goes (tests set <see cref="PickZip"/>).</summary>
    public Func<string, Task<string?>>? PickZip { get; set; }

    private async Task<string?> PickZipAsync(string suggested)
    {
        if (PickZip is { } pick) return await pick(suggested);
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } sp) return null;
        var file = await sp.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = NotesText.Get(NotesScreenLeaf.Lang(Prefs), "backup.picker"), SuggestedFileName = suggested, DefaultExtension = "zip",
            ShowOverwritePrompt = false,
            FileTypeChoices = [new FilePickerFileType("ZIP") { Patterns = ["*.zip"] }],
        });
        return file?.TryGetLocalPath();
    }

    private async Task<string?> SystemPickFolder()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanPickFolder: true } sp) return null;
        var picked = await sp.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = NotesText.Get(NotesScreenLeaf.Lang(Prefs), "notes.root.picker"), AllowMultiple = false });
        return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
    }
}
