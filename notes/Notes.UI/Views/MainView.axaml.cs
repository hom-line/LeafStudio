using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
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
    private RadioButton? _all, _graph, _boards;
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
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsXButton1Pressed && TryInnerBack()) e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    /// <summary>S6.83j J9 A: back from a note opened in the graph to the graph; false when there is no such step.</summary>
    public bool TryInnerBack() => DataContext is AllNotesViewModel vm && (vm.TryLeaveDraft() || vm.TryBackToGraph());          // S6.83l: the new note first

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (DataContext is not AllNotesViewModel vm) return;
        vm.Language = NotesScreenLeaf.Lang(Prefs);
        FontFamily = new Avalonia.Media.FontFamily(DuplexScanPDF.Shell.UI.Design.UiFonts.For(vm.Language));   // S6.58
        if (_rail is null) BuildLeaf(vm);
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
            SyncViewPills(vm);
        };
        _graph.IsCheckedChanged += (_, _) =>
        {
            if (_syncingViews || _graph.IsChecked != true) return;
            vm.Boards?.BackCommand.Execute(null);
            if (!vm.IsGraphOpen) vm.OpenGraphCommand.Execute(null);
            SyncViewPills(vm);
        };
        _boards.IsCheckedChanged += (_, _) =>
        {
            if (_syncingViews || _boards.IsChecked != true) return;
            vm.Graph?.BackCommand.Execute(null);
            if (!vm.IsBoardsOpen) vm.OpenBoardsCommand.Execute(null);
            SyncViewPills(vm);
        };
        var views = LeafSegments.Group(_all, _graph, _boards);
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
        if (_all is null || _graph is null || _boards is null) return;
        _syncingViews = true;
        _all.IsChecked = !vm.IsGraphOpen && !vm.IsBoardsOpen;
        _graph.IsChecked = vm.IsGraphOpen;
        _boards.IsChecked = vm.IsBoardsOpen;
        _syncingViews = false;
    }

    private void VmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not AllNotesViewModel vm) return;
        if (e.PropertyName is nameof(AllNotesViewModel.IsListMode) or nameof(AllNotesViewModel.SortText))
            RailChoicesChanged?.Invoke();
        if (e.PropertyName is nameof(AllNotesViewModel.IsGridOpen) or nameof(AllNotesViewModel.IsGraphOpen)
            or nameof(AllNotesViewModel.IsBoardsOpen)) SyncViewPills(vm);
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

    private async Task<string?> SystemPickFolder()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanPickFolder: true } sp) return null;
        var picked = await sp.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = NotesText.Get(NotesScreenLeaf.Lang(Prefs), "notes.root.picker"), AllowMultiple = false });
        return picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
    }
}
