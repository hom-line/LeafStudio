extern alias leafcore;

using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Branding;
using DuplexScanPDF.Shell.UI.Collection;
using DuplexScanPDF.Shell.UI.Components;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Edit;
using DuplexScanPDF.Shell.UI.Repair;
using DuplexScanPDF.Shell.UI.Restore;
using DuplexScanPDF.Shell.UI.Report;
using DuplexScanPDF.Shell.UI.Translate;

namespace DuplexScanPDF.Shell.UI;

/// <summary>The one window's content. S4.10 R1 (spec _handoff/S4_10_R1_FRAME_HOME_SETTINGS_SPEC_zh_TW.md, D110-D115 A):
/// a capsule navigation bar across the top (Leaf mark, one glyph per page, the current page's text beside its glyph)
/// and the current page below it at full width. Pages are made the first time they are shown and then kept (switching
/// away from notes and back keeps its state). A language change rebuilds the shell's own pages; the notes page is kept
/// as it is. The appearance choice (system / light / dark) is applied to the whole application. S4.0b: the start-up
/// animation lies over all of it while the shell loads, and is removed when it ends (a click, a key or leaving the
/// window ends it early).</summary>
public sealed partial class ShellView : UserControl
{
    /// <summary>S6.69: the bar's mark (to the home page) and 上一頁／下一頁.</summary>
    public static class Names
    {
        public const string BarHome = "NavBarHome", GoBack = "NavBack", GoForward = "NavForward";
    }

    private readonly ShellViewModel _vm;
    private readonly ListBox _nav;
    private readonly ContentControl _page, _tabs;
    private readonly Dictionary<string, (Control Strip, RadioButton[] Tabs)> _strips = [];
    private readonly Dictionary<string, Control> _pages = [];
    private TextBlock? _settingsMessage;
    private Control? _componentsCard, _chatCard;
    private readonly Button _chatMark;
    private bool _syncing;
    private readonly Panel _root;
    private SplashOverlay? _splash;
    private Window? _window;
    private bool _closePending, _closeApproved;

    public ShellView(ShellViewModel vm)
    {
        _vm = vm;
        ConfirmClose = question => TranslatePage.ConfirmLeave(this, question, vm.T, vm.Prefs, ShellText.EnglishBase(vm.Language),
            question == vm.T("notes.ink_leave") || question == vm.T("notes.audio_leave") ? "notes.ink_leave.title" : question == vm.T("workbench.kept.ask") ? "workbench.kept.title" : "translate.confirm.title");
        DataContext = vm;
        FontFamily = new FontFamily(UiFonts.For(vm.Language));   // S6.58: each language its own font
        foreach (var keep in KeepLeftToRight()) Styles.Add(keep);
        if (Interlocked.Exchange(ref _dressing, 1) == 0) Window.WindowOpenedEvent.AddClassHandler<Window>((w, _) => Dress(w));
        this[!BackgroundProperty] = Res("NcPage");
        this[!ForegroundProperty] = Res("NcText");
        _nav = new ListBox
        {
            Name = "Nav", Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            ItemsPanel = new FuncTemplate<Panel?>(() => new DockPanel { LastChildFill = false }),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_nav, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(_nav, ScrollBarVisibility.Disabled);
        NavStyles(_nav);
        AutomationProperties.SetName(_nav, vm.T("nav.bar"));
        // the bar's panel (a dock panel, settings at the right end) has no arrow-key navigation of its own
        _nav.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is ListBoxItem focused)
            {
                int at = _nav.IndexFromContainer(focused);
                if (at >= 0) _nav.SelectedIndex = at;
                BackToSettings(_nav.SelectedItem);
                e.Handled = true;
                return;
            }
            int step = e.Key switch { Key.Right => 1, Key.Left => -1, _ => 0 } * (FlowDirection == FlowDirection.RightToLeft ? -1 : 1);   // S6.58: right to left
            if (step == 0 || _nav.ItemCount == 0) return;
            int next = Math.Clamp(_nav.SelectedIndex + step, 0, _nav.ItemCount - 1);
            e.Handled = true;
            if (next == _nav.SelectedIndex) return;
            _nav.SelectedIndex = next;
            (_nav.ContainerFromIndex(next) as Control)?.Focus(NavigationMethod.Directional);
        }, RoutingStrategies.Tunnel);
        _nav.SelectionChanged += (_, _) =>
        {
            PaintNav();
            if (!_syncing && _nav.SelectedItem is LeafNavChip chip) _vm.Navigate(chip.Key);
        };
        _nav.Tapped += (_, e) => BackToSettings((e.Source as Visual)?.FindAncestorOfType<LeafNavChip>(includeSelf: true));
        var barMark = new LeafMarkView { Name = "BarMark", Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        // S6.69 (spec 2.5, K5 A): the mark goes to the home page (the conversation there stays as it is)
        _barHome = BarButton(Names.BarHome, _vm.T("shell.mark.home"), barMark, () => _vm.Navigate(ShellViewModel.Home));
        _barHome.Margin = new Thickness(2, 0, 2, 0);
        // S6.69 (spec 2.4, K4 A): 上一頁／下一頁 (drawn with the shell's colours; they turn in a right-to-left language)
        _goBack = BarButton(Names.GoBack, _vm.T("shell.back") + " (Alt+←)", Chevron("M14,7 L9,12 L14,17"), _vm.GoBack);
        _goForward = BarButton(Names.GoForward, _vm.T("shell.forward") + " (Alt+→)", Chevron("M10,7 L15,12 L10,17"), _vm.GoForward);
        var history = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), Children = { _goBack, _goForward } };
        ShowHistory();
        var barGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto") };
        barGrid.Children.Add(_barHome);
        Grid.SetColumn(history, 1);
        barGrid.Children.Add(history);
        Grid.SetColumn(_nav, 2);
        barGrid.Children.Add(_nav);
        _bar = barGrid;
        var bar = new Border
        {
            Name = "NavBar", Child = barGrid, MinHeight = LeafMetrics.RailHeight, CornerRadius = new CornerRadius(LeafMetrics.RailRadius),
            Padding = new Thickness(8, 4), Margin = new Thickness(12, 10, 12, 6), BorderThickness = new Thickness(1),
        };
        bar[!Border.BackgroundProperty] = Res("NcBar");
        bar[!Border.BorderBrushProperty] = Res("NcBorder");
        _page = new ContentControl { Name = "Page" };
        _tabs = new ContentControl { Name = "PageTabs", Margin = new Thickness(12, 0, 12, 4), IsVisible = false };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto") };
        grid.Children.Add(bar);
        Grid.SetRow(_tabs, 1);
        grid.Children.Add(_tabs);
        var pageArea = FloatArea(_page);          // S6.83n (P1 A): the floating Leaf Chat goes over it, or pinned at its right
        Grid.SetRow(pageArea, 2);
        grid.Children.Add(pageArea);
        // S6.34 (H1 A): a line of its own, so that it covers nothing; only there while the bridge is on
        _chatMark = new Button
        {
            Name = Chat.ChatCard.Names.Mark, IsVisible = false, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(12, 0, 12, 6), Padding = new Thickness(10, 3),
            Background = Brushes.Transparent, [!TemplatedControl.FontSizeProperty] = LeafType.Of(LeafMetrics.Small),
        };
        _chatMark.Click += (_, _) =>
        {
            if (_vm.Chat is { Asking: null, Pending: { } request })          // S6.37 (Y4 A)
            {
                _vm.Navigate(ShellViewModel.HistoryKey);
                (CurrentPage as Records.HistoryPage)?.ShowRequest(request);
                return;
            }
            if (_vm.Chat is not { Asking: null, Error: null, ToDecide: > 0 })
            {
                _vm.Chat.ShowSettings();
                return;
            }
            _vm.Navigate(ShellViewModel.HistoryKey);          // S6.35 (Q4 A)
            (CurrentPage as Records.HistoryPage)?.ShowWaiting();
        };
        // S6.42 (Z1 A): on the other pages, back to the conversation on the home page
        _chatReturn = new Button
        {
            Name = HomeChat.HomeChatView.Names.Return, IsVisible = false, Margin = new Thickness(12, 0, 0, 6), Padding = new Thickness(10, 3),
            [!TemplatedControl.FontSizeProperty] = LeafType.Of(LeafMetrics.Small), Content = vm.T("chat.home.return"),
            Command = vm.NavigateCommand, CommandParameter = ShellViewModel.Home,
        };
        _chatReturn[!TemplatedControl.ForegroundProperty] = Res("NcAccent");
        _chatMark.Margin = new Thickness(6, 0, 12, 6);
        _updateGetting = UpdateGettingMark();          // V1.0.1 (U1 A): the download at the bottom left
        var foot = new StackPanel { Orientation = Orientation.Horizontal, Children = { _updateGetting, _chatReturn, _chatMark } };
        Grid.SetRow(foot, 3);
        grid.Children.Add(foot);
        _root = new Panel();
        _root.Children.Add(grid);
        if (vm.ShowSplashAtStart)
        {
            _splash = new SplashOverlay(vm.T("app.title"), vm.ReducedMotion);
            _splash.Finished += OnSplashFinished;
            _splash.DockTarget = BrandMarkRect;
            _root.Children.Add(_splash);
        }
        Content = _root;
        ApplyDirection();
        ApplyTheme();
        _vm.PropertyChanged += OnVmChanged;
        _vm.LanguageChanged += Rebuild;
        _vm.OpenWorkbenchWindow = OpenSecondWindow;
        // S6.82: 設定 → AI 程式 (the view knows the windows the AI programs may ask about)
        _vm.Ai ??= new AiPrograms.AiPrograms(_vm.Services.Settings, _vm.Services.AiData, _vm.Services.AiPipe, new ShellAiDesk(() => _vm.Workbench,
            () => CurrentPage as LeafStem.UI.Workbench.WorkbenchPage, () => _benchesNow, ShowForAi, _vm.AiPdf, _vm.T,
            () => _window?.TryGetPlatformHandle()?.Handle ?? 0, _vm.Services.AiData is { } ai ? Path.Combine(ai, "pins.json") : null, _vm.Services.StemData),
            AiPrograms.AiPrograms.Forbidden(DataFolders.Kit())) { LeafBase = _vm.Services.LeafBase };
        _vm.Ai.AskPerson = (name, code, folders, cancel) => _window is { } owner
            ? AiPrograms.AiPairDialog.Choose(owner, string.Format(System.Globalization.CultureInfo.InvariantCulture, _vm.T("ai.pair.ask"), name), code, folders, [],
                _vm.T, _vm.Prefs, ShellText.EnglishBase(_vm.Language), cancel, _vm.Ai.WhyNot, _vm.Ai.HoldPairing)          // S6.83d
            : Task.FromResult<IReadOnlyList<string>?>(null);
        // S6.82c: the small window 允許／取消, and the AI task manager's button beside 設定 (F1 A)
        _vm.Ai.AskAllow = (kind, name, cancel) => _window is { } owner
            ? AiPrograms.AiAllowDialog.Ask(kind == AiPrograms.AiAllowKind.Program ? owner : AskingWindow(owner), kind, name, _vm.T, _vm.Prefs, ShellText.EnglishBase(_vm.Language), cancel)
            : Task.FromResult(AiPrograms.AiAllowAnswer.No);
        _vm.Ai.CouldNotSave += () => ShowToast(_vm.T("error.write"), 5000);
        // S6.83: the Leaf projects of the AI programs: the words of a file as the search reads them, the small window for a project, the 專案 page looks again
        _vm.Ai.ReadText = (file, cancel) => _vm.Texts?.ReadText(file, cancel) is { } read ? new leafcore::Leaf.Bridge.FileText(read.Text, read.Whole) : null;
        _vm.Ai.Texts = () => _vm.Texts is { On: true } texts ? texts.Cache : null;
        _vm.Ai.AskProjectAllow = (name, project, edit, cancel) => _window is { } asker
            ? AiPrograms.AiAllowDialog.AskProject(AskingWindow(asker), name, project, edit, _vm.T, _vm.Prefs, ShellText.EnglishBase(_vm.Language), cancel)
            : Task.FromResult((AiPrograms.AiAllowAnswer.No, false));
        // S6.83b: a program asks to propose changes in a folder; 看提案 in the AI task manager
        _vm.Ai.AskFolderAllow = (name, folder, cancel) => _window is { } asker
            ? AiPrograms.AiAllowDialog.AskFolder(AskingWindow(asker), name, folder, _vm.T, _vm.Prefs, ShellText.EnglishBase(_vm.Language), cancel)
            : Task.FromResult((AiPrograms.AiAllowAnswer.No, false));
        _vm.Ai.ShowProposals = ShowProposals;
        _vm.Ai.Wrote += () => _ = _vm.Projects?.ChatWrote();
        _vm.Ai.Changed += () => { if (!_vm.Ai.ManagerOn) _manager?.Close(); };          // turned off in 設定: at once
        if (_vm.Ai.Available)
        {
            _aiIcon = new AiPrograms.AiManagerIcon(_vm.Ai, _vm.T, _vm.Prefs);
            var open = BarButton(AiPrograms.AiManagerIcon.Button, _vm.T("ai.mgr.title"), _aiIcon, () => _ = OpenAiManager());
            open.Margin = new Thickness(4, 0, 2, 0);
            Grid.SetColumn(open, 3);
            _bar.Children.Add(open);
        }
        // S6.83n (P2 A): Leaf Chat floating over the page (not on the home page)
        _floatButton = FloatButton();
        AddHandler(GotFocusEvent, (_, e) => OnFocusForChat(e.Source), RoutingStrategies.Bubble, handledEventsToo: true);          // S6.83o (P8 A)
        AddHandler(ContextRequestedEvent, OnContextForChat, RoutingStrategies.Tunnel);          // S6.83o (P6 A)
        Grid.SetColumn(_floatButton, 4);
        _bar.Children.Add(_floatButton);
        _vm.ChatAsked += () => { if (TopLevel.GetTopLevel(this) is Window main) main.Activate(); };          // S6.74
        _vm.NewExplorerWindowAt = folder => _ = OpenExplorerWindow(folder);          // S6.83h (H7 A)
        _vm.NoteWindowRequested = entry => OpenNoteWindow(entry);          // S6.83j (J8 A)
        _vm.SecondHolds = () => _benches.Any(b => b.Vm.Holds);
        _vm.NewProjectRequested += () => (CurrentPage as Projects.ProjectsPage)?.OpenNew();
        _vm.ComponentsRequested += () => ScrollTo(() => _componentsCard);
        _vm.Notice += text => ShowToast(text, 5000);
        _vm.Chat.Changed += ShowChat;
        _vm.HomeChat.Changed += _ => { ShowChatReturn(); ShowWaiting(); };
        _vm.Chat.Requested += () => ScrollTo(() => _chatCard);
        _vm.Chat.PersonBusy = PersonBusy;
        _vm.Chat.Selection = () => (CurrentPage as Projects.ProjectsPage)?.Editor.SelectedText();
        _vm.Search.Changed += ShowSearch;
        _vm.Search.Commands = FindCommands;
        _vm.Quick.Changed += () => Dispatcher.UIThread.Post(() => { if (_vm.CurrentKey == ShellViewModel.Home) RefreshRecent(); });
        _vm.Prefs.Changed += OnPrefsChanged;
        Rebuild();
    }

    private readonly Grid _bar;
    private AiPrograms.AiManagerIcon? _aiIcon;
    private AiPrograms.AiManagerWindow? _manager;
    internal AiPrograms.AiManagerWindow? AiManager => _manager;

    /// <summary>S6.82c (spec 1): the AI task manager: asked about the first time; when it is open already, it is brought to the front.</summary>
    internal async Task OpenAiManager()
    {
        if (_vm.Ai is not { } ai || !await ai.TurnManagerOn()) return;
        if (_manager is { } open)
        {
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            return;
        }
        var w = _manager = new AiPrograms.AiManagerWindow(ai, _vm.Services.Settings, _vm.Prefs, _vm.T, ShellText.EnglishBase(_vm.Language), () =>
        {
            _vm.Navigate(ShellViewModel.SettingsKey);
            ScrollTo(() => _aiCard);
            _window?.Activate();
        }) { Icon = _window?.Icon };
        w.Closed += (_, _) => { if (ReferenceEquals(_manager, w)) _manager = null; };
        w.Show();
    }

    /// <summary>The window the person pressed in: the AI task manager's own questions come over it.</summary>
    private Window AskingWindow(Window main) => _manager is { IsActive: true } m ? m : main;

    private Border? _aiCard;

    private static DynamicResourceExtension Res(string key) => new(key);

    private LeafMarkView? _brandMark;

    /// <summary>The home page's brand mark in the splash layer's coordinates, where the animation ends (null while the
    /// home page is not shown or not laid out).</summary>
    internal Rect? BrandMarkRect()
    {
        if (_brandMark is null || _splash is null || _brandMark.Bounds.Width <= 0) return null;
        var p = _brandMark.TranslatePoint(new Point(0, 0), _splash);
        return p is { } q ? new Rect(q, _brandMark.Bounds.Size) : null;
    }

    /// <summary>The start-up animation while it is shown, else null (tests).</summary>
    public SplashOverlay? Splash => _splash;

    private void OnSplashFinished(double ms)
    {
        _vm.SplashEnded(ms);
        if (_splash is not null) _root.Children.Remove(_splash);
        _splash = null;
        if (_brandMark is not null) _brandMark.Opacity = 1;
        DetachSplashEvents();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TopLevel.GetTopLevel(this) is not Window w) return;
        _window = w;
        w.Closing += OnWindowClosing;
        AttachUpdate(w);          // S6.83q
        w.AddHandler(KeyDownEvent, OnActionKey, RoutingStrategies.Tunnel);
        w.AddHandler(KeyDownEvent, OnInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        w.AddHandler(TextInputEvent, OnInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        w.AddHandler(PointerPressedEvent, OnInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        w.AddHandler(PointerReleasedEvent, OnInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        w.AddHandler(PointerWheelChangedEvent, OnInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        w.AddHandler(PointerPressedEvent, OnSideButton, RoutingStrategies.Tunnel);          // S6.69 (spec 2.4)
        w.AddHandler(KeyDownEvent, OnNavKey, RoutingStrategies.Tunnel);
        w.AddHandler(KeyDownEvent, OnStandardKey, RoutingStrategies.Bubble);          // S6.83g (G3 A)
        if (_vm.Records is { } records)
        {
            records.HistoryChanged -= OnHistoryChanged;
            records.HistoryChanged += OnHistoryChanged;
            _vm.SupportPromptRequested -= OnSupportPrompt;
            _vm.SupportPromptRequested += OnSupportPrompt;
            if (w.IsVisible) Dispatcher.UIThread.Post(() => { if (_window == w) CheckNotice(); });
            else w.Opened += OnOpenedCheckNotice;
        }
        if (_vm.Sync is { } sync && !_syncStarted)
        {
            // S4.15 (D199 A): one quiet sync 3 s after start, only when sync is on
            _syncStarted = true;
            sync.Finished -= OnSyncFinished;
            sync.Finished += OnSyncFinished;
            if (w.IsVisible) sync.Startup();
            else { w.Opened -= OnOpenedStartSync; w.Opened += OnOpenedStartSync; }
        }
        if (!_migrationShown && _vm.MigrationMessage is { } moved)
        {
            // S6.20 (R5 A): the first-run copy, said once (12 s: a failure's reason is long)
            _migrationShown = true;
            Dispatcher.UIThread.Post(() => ShowToast(moved, 12000));
        }
        if (_splash is null) return;
        w.Deactivated += OnWindowDeactivated;
        w.AddHandler(KeyDownEvent, OnWindowKey, RoutingStrategies.Tunnel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        DetachWindow();
        base.OnDetachedFromVisualTree(e);
    }

    private bool _syncStarted;
    private HomeChat.HomeAccount? _account;
    private bool _migrationShown;

    private void OnOpenedCheckNotice(object? sender, EventArgs e)
    {
        if (sender is not Window window) return;
        window.Opened -= OnOpenedCheckNotice;
        if (_window == window) CheckNotice();
    }

    private void OnOpenedStartSync(object? sender, EventArgs e)
    {
        if (sender is Window w) w.Opened -= OnOpenedStartSync;
        _vm.Sync?.Startup();
    }
    private FadeToast? _toast;

    /// <summary>S4.15: a quiet sync that did not finish shows a short notice (Tk's show_toast, 1.8 s).</summary>
    private void OnSyncFinished(Sync.SyncOutcome outcome)
    {
        if (!outcome.Quiet || outcome.Code is null) return;
        ShowToast(_vm.T("sync.quiet_failed"), 1800);
    }

    /// <summary>The notice at the bottom of the window (tests read <see cref="ToastText"/>).</summary>
    /// <summary>S6.83g (G7 A): it fades in and out (not with 減少動態效果); an error is in the warning colours and stays while the mouse is on it.</summary>
    internal void ShowToast(string text, int ms, bool error = false, Action? click = null)
    {
        if (_toast is null)
        {
            _toast = new FadeToast("ShellToast", _vm.Prefs);
            _root.Children.Add(_toast);
        }
        _toast.Show(text, error, ms, click);
    }

    internal string? ToastText => _toast?.Text;

    internal FadeToast? Toast => _toast;

    private void DetachWindow()
    {
        _manager?.Close();          // S6.82c: it lives with the main window
        CloseExtras();          // S6.64: the main window went; the other windows were asked about while it closed (S6.83g: all of them)
        if (_vm.Sync is { } sync) sync.Finished -= OnSyncFinished;
        DetachUpdate();          // S6.83q
        _syncStarted = false;
        if (_vm.Records is { } records) records.HistoryChanged -= OnHistoryChanged;
        _vm.SupportPromptRequested -= OnSupportPrompt;
        if (_window is null) return;
        _window.Opened -= OnOpenedStartSync;
        _window.Opened -= OnOpenedCheckNotice;
        DetachSplashEvents();
        _window.Closing -= OnWindowClosing;
        _window.RemoveHandler(KeyDownEvent, OnActionKey);
        _window.RemoveHandler(KeyDownEvent, OnInput);
        _window.RemoveHandler(TextInputEvent, OnInput);
        _window.RemoveHandler(PointerPressedEvent, OnInput);
        _window.RemoveHandler(PointerReleasedEvent, OnInput);
        _window.RemoveHandler(PointerWheelChangedEvent, OnInput);
        _window.RemoveHandler(PointerPressedEvent, OnSideButton);
        _window.RemoveHandler(KeyDownEvent, OnNavKey);
        _window.RemoveHandler(KeyDownEvent, OnStandardKey);
        _window = null;
    }

    private void DetachSplashEvents()
    {
        if (_window is null) return;
        _window.Deactivated -= OnWindowDeactivated;
        _window.RemoveHandler(KeyDownEvent, OnWindowKey);
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeApproved || sender is not Window window) return;
        // S4.6a: unsaved handwriting asks too (test_notes asks before closing a changed note)
        // S4.6d1: a recording is stopped and saved first (test_notes refuses to close while recording); then the
        // unsaved handwriting question comes as before
        string? question = _vm.Translate?.HasUnsaved == true ? _vm.T("translate.leave")
            : _vm.Notes?.Detail?.IsRecording == true ? _vm.T("notes.audio_leave")
            : _vm.Notes?.Detail?.HasUnsavedInk == true ? _vm.T("notes.ink_leave")
            // LN2 (E2 A): a Markdown note with typed text not saved
            : _vm.Notes?.Detail?.HasUnsavedMd == true ? _vm.T("notes.md_leave")
            // S6.11 E4 A: a block note with changes not saved yet
            : _vm.Projects?.NoteDirty == true ? _vm.T("projects.note.leave") : null;
        // what is not saved on the other pages; each is asked about as before
        (bool, bool, bool, bool, bool) Others() => (_vm.Translate?.HasUnsaved == true, _vm.Notes?.Detail?.IsRecording == true, _vm.Notes?.Detail?.HasUnsavedInk == true, _vm.Projects?.NoteDirty == true, _vm.Notes?.Detail?.HasUnsavedMd == true);
        // S6.83l (K12 A): a new note with something typed is saved first, without asking
        bool draft = _vm.Notes?.Draft?.HasText == true;
        // S6.62: files of the 工作台 that are not saved; asked last, in the page itself
        if (question is null && !draft && _vm.Restore?.BackgroundRemovalInProgress != true && _vm.Workbench?.HasUnsaved != true && !_benches.Any(b => b.Vm.HasUnsaved)) return;
        e.Cancel = true;
        if (_closePending) return;
        _closePending = true;
        Uncover();
        var recordingCurrent = question == _vm.T("notes.audio_leave")
            ? ViewContinuation.Capture(this, () => (_vm.Language, _vm.Translate?.Work, _vm.Notes?.Detail))
            : null;
        Task? backgroundCleanup = question is null ? _vm.Restore?.CancelBackgroundRemoval() : null;
        Dispatcher.UIThread.Post(async () =>
        {
            bool again = false;
            try
            {
                if (!window.IsVisible || (question is not null && !await ConfirmClose(question))) return;
                if (!window.IsVisible) return;
                if (recordingCurrent is not null)
                {
                    if (recordingCurrent() && _vm.Notes?.Detail is { } detail)
                    {
                        // a recording that could not be saved keeps the window open, so its message is seen (Copilot review)
                        again = await detail.StopRecordingAsync() && recordingCurrent() && !detail.IsRecording;
                    }
                    return;
                }
                if ((backgroundCleanup ?? _vm.Restore?.CancelBackgroundRemoval()) is { } cleanup) await cleanup;
                if (!window.IsVisible) return;
                if (_vm.Notes is { IsDraftOpen: true } notes && !await notes.LeaveDraftAsync())
                {
                    _vm.Navigate(ShellViewModel.NotesKey);          // not saved: it stays, with the reason
                    return;
                }
                if (_vm.Workbench is { HasUnsaved: true } workbench)
                {
                    _vm.Navigate(ShellViewModel.WorkbenchKey);
                    var before = Others();
                    _nav.IsEnabled = _tabs.IsEnabled = false;          // nothing is begun on another page while it asks
                    LockBar(true);          // S6.69: nor with the mark, 上一頁／下一頁
                    try { if (!await workbench.MayLeave() || !window.IsVisible) return; }
                    finally { _nav.IsEnabled = _tabs.IsEnabled = true; LockBar(false); }
                    if (Others() != before)          // something else is not saved now: ask again
                    {
                        again = true;
                        return;
                    }
                }
                // S6.64 (G7 A): then the other windows of the 工作台, each in itself
                foreach (var second in _benches.Where(b => b.Vm.HasUnsaved).ToList())
                {
                    second.Activate();
                    IsEnabled = false;          // nothing is changed here while the other window asks
                    try { if (!await second.Vm.MayLeave() || !window.IsVisible) return; }
                    finally { IsEnabled = true; }
                }
                _closeApproved = true;
                window.Close();
            }
            finally
            {
                _closeApproved = false;
                _closePending = false;
                if (again) Dispatcher.UIThread.Post(() => { if (window.IsVisible) window.Close(); });
            }
        });
    }

    private void OnWindowDeactivated(object? sender, EventArgs e) => _splash?.Skip();

    private void OnWindowKey(object? sender, KeyEventArgs e)
    {
        if (_splash is null) return;
        _splash.Skip();
        e.Handled = true;
    }

    // ------------------------------------------------------------------ S6.34: Leaf Chat
    private long? _lastInput;
    private bool _pressed;

    private void OnInput(object? sender, RoutedEventArgs e)
    {
        _lastInput = Environment.TickCount64;
        if (e is PointerPressedEventArgs) _pressed = true;
        else if (e is PointerReleasedEventArgs) _pressed = false;
    }

    /// <summary>H5 A: the person typed or used the mouse within two seconds, holds a button down, or has a dialog, a menu or 搜尋全部
    /// open (a Windows file dialog turns the window off).</summary>
    internal bool PersonBusy()
    {
        if (_pressed || _lastInput is { } at && Environment.TickCount64 - at < 2000 || _splash is not null || _searchPanel is not null || _card is not null || _closePending) return true;
        if (_window is not { } w) return true;
        if (CurrentPage is Translate.TranslatePage { Holds: true }) return true;
        if (w.OwnedWindows.Any(o => o.IsVisible) || OverlayLayer.GetOverlayLayer(this) is { Children.Count: > 0 }) return true;
        // S6.64: the second window of the 工作台 is no dialog; what is done in it counts as input (below)
        if ((Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Windows.Any(o => o != w && o.IsVisible && o is not LeafStem.UI.Workbench.WorkbenchWindow) == true) return true;
        return w.GetVisualDescendants().OfType<Control>().Any(c => c is ComboBox { IsDropDownOpen: true } || c is Button { Flyout.IsOpen: true } || c.ContextMenu is { IsOpen: true } || c.ContextFlyout is { IsOpen: true })
            || OperatingSystem.IsWindows() && w.TryGetPlatformHandle() is { HandleDescriptor: "HWND" } h && !IsWindowEnabled(h.Handle);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
    private static extern bool IsWindowEnabled(IntPtr window);

    /// <summary>H1 A: while it is on, the small label under the page says how it stands.</summary>
    private Button _chatReturn = null!;

    /// <summary>S6.42: the button back to the conversation, on the other pages while there is one.</summary>
    private void ShowChatReturn() => _chatReturn.IsVisible = _vm.CurrentKey != ShellViewModel.Home && _vm.HomeChat.Active;

    /// <summary>S6.70 (spec 3.4, J6 A): a card of the home page's conversation waits and another page is shown: a dot on 首頁 (apart from 等你決定).</summary>
    private void ShowWaiting()
    {
        bool waits = _vm.CurrentKey != ShellViewModel.Home && _vm.HomeChat.WaitsForYou;
        if (_nav.ItemsSource is IEnumerable<LeafNavChip> chips && chips.FirstOrDefault(c => c.Key == ShellViewModel.Home) is { } home && home.Attending != waits)
            home.Attend(waits ? _vm.T("chat.wait.tip") : null);
    }

    private void ShowChat()
    {
        var chat = _vm.Chat;
        _chatMark.IsVisible = chat.On;
        if (!chat.On) return;
        bool asks = chat is { Asking: null, Pending: not null };
        string text = _vm.T(chat.Asking is not null ? "chat.mark.asking" : asks ? chat.Pending!.Request.Export is null ? "chat.mark.files" : "chat.mark.export" : chat.Error is not null ? "chat.mark.error" : chat.Connected > 0 ? "chat.mark.connected" : "chat.mark.waiting");
        bool decide = !asks && chat is { Asking: null, Error: null, ToDecide: > 0 };
        if (decide) text += " · " + string.Format(System.Globalization.CultureInfo.InvariantCulture, _vm.T("chat.mark.decide"), chat.ToDecide);
        _chatMark.Content = text;
        AutomationProperties.SetName(_chatMark, text);
        ToolTip.SetTip(_chatMark, _vm.T(asks ? "chat.mark.request.tip" : decide ? "chat.mark.decide.tip" : "chat.mark.tip"));
        _chatMark[!TemplatedControl.ForegroundProperty] = Res(chat.Asking is not null || asks || chat.Error is not null ? "NcWarn" : chat.Connected > 0 ? "NcAccent" : "NcMuted");
    }

    // ------------------------------------------------------------------ S6.30 (G1 A): 搜尋全部
    private Search.SearchPanel? _searchPanel;
    private IInputElement? _beforeSearch;

    /// <summary>S6.61: Ctrl+P, on every page: 快速開檔 of the 工作台.</summary>
    private void QuickOpen()
    {
        _vm.Navigate(ShellViewModel.WorkbenchKey);
        (CurrentPage as LeafStem.UI.Workbench.WorkbenchPage)?.OpenQuick();
    }

    /// <summary>S6.63: the actions of the 工作台; also before it was opened the first time, so that 快捷鍵 can list its keys.</summary>
    private IEnumerable<LeafAction> EditorActions() => LeafStem.UI.Workbench.WorkbenchPage.Actions(_vm.T, ShellViewModel.WorkbenchKey, LabelOf(ShellViewModel.WorkbenchKey),
        () => CurrentPage as LeafStem.UI.Workbench.WorkbenchPage);

    private LeafStem.UI.Workbench.WorkbenchPage EditorPage()
    {
        var page = new LeafStem.UI.Workbench.WorkbenchPage(_vm.Workbench!, _vm.Prefs, ShellText.EnglishBase(_vm.Language));
        page.Asks += Uncover;
        page.ChatAskRequested += AskFloatingChat;          // S6.83o (P6 A)
        return page;
    }

    private void OpenSearch()
    {
        if (_vm.Search.IsOpen) _searchPanel?.FocusBox();
        else
        {
            CloseCard();
            _vm.Search.Open();
        }
    }

    private void ShowSearch()
    {
        if (_vm.Search.IsOpen == _searchPanel is not null) return;
        if (_searchPanel is { } shown)
        {
            _searchPanel = null;
            _root.Children.Remove(shown);
            _beforeSearch?.Focus();
            _beforeSearch = null;
            return;
        }
        _vm.EndTalk();   // S6.66 (Codex #2)
        _beforeSearch = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        _searchPanel = new Search.SearchPanel(_vm.Search, _vm.T, _vm.Prefs, ShellText.EnglishBase(_vm.Language));
        _root.Children.Insert(1, _searchPanel);
    }

    private LeafButton SearchButton(string name)
    {
        var button = new LeafButton(LeafButtonKind.Secondary, _vm.T("search.all.open"), "search", _vm.Prefs, ShellText.EnglishBase(_vm.Language)) { Name = name, VerticalAlignment = VerticalAlignment.Center };
        button.Click += (_, _) => OpenSearch();
        return button;
    }

    /// <summary>Current page control (tests).</summary>
    public Control? CurrentPage => _page.Content as Control;

    /// <summary>S4.13a spec 2.3: the names of the home page's 最近 row. Each recent PDF is a small button (file name,
    /// at most 12 characters then "…"; tooltip the full path) whose <c>Flyout</c> is a MenuFlyout: a disabled item with
    /// the file name, then <see cref="RecentOpen"/> and <see cref="RecentReport"/> (S4.13b adds 交給筆記).</summary>
    public static class HomeNames
    {
        public const string Recent = "HomeRecent", RecentLabel = "HomeRecentLabel", RecentEmpty = "HomeRecentEmpty",
            RecentPrefix = "HomeRecent", RecentOpen = "HomeRecentOpen", RecentReport = "HomeRecentReport", RecentMessage = "HomeRecentMessage";
    }

    /// <summary>S4.13a spec 2.9: the first-launch notice while it is shown (null otherwise). Shown when the window has
    /// opened, <see cref="ShellViewModel.Records"/> exists and the notice was not accepted; declining closes Leaf's window.</summary>
    public Records.NoticeWindow? Notice { get; private set; }

    /// <summary>S4.13a spec 2.8: the support prompt while it is shown (null otherwise; at most one).</summary>
    public Records.SupportPromptWindow? SupportPrompt { get; private set; }

    /// <summary>How the shell shows its small windows (notice: modal over the main window; prompt: owned, not modal).
    /// Tests keep the default.</summary>
    internal void SetRecordWindows(Records.NoticeWindow? notice, Records.SupportPromptWindow? prompt)
    {
        Notice = notice;
        SupportPrompt = prompt;
    }

    /// <summary>S4.11 part C contract: asks a yes / no question before the window closes (default: a Leaf dialog;
    /// tests replace it). When the window is closing and <see cref="ShellViewModel.Translate"/> has unsaved
    /// translations, the close is cancelled and this asks ShellText "translate.leave" once; "yes" closes the window,
    /// "no" keeps it open with the work as it was. Nothing is asked without unsaved translations.</summary>
    public Func<string, Task<bool>> ConfirmClose { get; set; }
    public IReadOnlyList<NavItem> NavItems => NavChips.Select(c => _vm.Bar.First(n => n.Key == c.Key)).ToList();
    /// <summary>S4.10 R1: the navigation bar's entries (tests).</summary>
    public IReadOnlyList<LeafNavChip> NavChips => _nav.Items.OfType<LeafNavChip>().ToList();
    public ListBox NavList => _nav;

    /// <summary>Applies the appearance choice to the application (Default follows Windows).</summary>
    private void ApplyTheme()
    {
        if (Application.Current is { } app && app.RequestedThemeVariant != _vm.Prefs.ThemeVariant)
            app.RequestedThemeVariant = _vm.Prefs.ThemeVariant;
        if (Application.Current is { } sized) LeafType.ApplyTo(sized.Resources, _vm.Prefs.LargeText);
        if (Application.Current is { } coloured && LeafColors.PaletteIn(coloured.Resources) != _vm.Prefs.Palette) LeafColors.UsePalette(coloured.Resources, _vm.Prefs.Palette);
    }

    private void OnPrefsChanged()
    {
        ApplyTheme();
        foreach (var chip in NavChips) chip.Refresh();
    }

    /// <summary>S6.26 (U4 A): 設定 always opens the settings, also from 說明, where its entry is selected already.</summary>
    private void BackToSettings(object? chip)
    {
        if (chip is LeafNavChip { Key: ShellViewModel.SettingsKey } && _vm.CurrentKey == ShellViewModel.HelpKey) _vm.Navigate(ShellViewModel.SettingsKey);
    }

    /// <summary>S6.26 (U2, U4 A): the tabs under the bar for the pages of one bar entry; Left and Right move between them.</summary>
    private (Control, RadioButton[]) PageTabs(string barKey)
    {
        var tabs = ShellViewModel.Tabs(barKey).Select(key =>
        {
            var tab = new RadioButton { Name = "PageTab_" + key, Tag = key, GroupName = "PageTabs_" + barKey, Content = _vm.TabLabel(key) };
            tab.IsCheckedChanged += (_, _) => { if (!_syncing && tab.IsChecked == true) _vm.OpenTab(key); };
            return tab;
        }).ToArray();
        var strip = LeafSegments.Group(tabs);
        AutomationProperties.SetName(strip, _vm.Bar.First(n => n.Key == barKey).Label);
        strip.AddHandler(KeyDownEvent, (_, e) =>
        {
            int step = e.Key switch { Key.Right => 1, Key.Left => -1, _ => 0 } * (FlowDirection == FlowDirection.RightToLeft ? -1 : 1);   // S6.58: right to left
            int at = Array.FindIndex(tabs, t => t.IsFocused);
            if (step == 0 || at < 0) return;
            e.Handled = true;
            var next = tabs[Math.Clamp(at + step, 0, tabs.Length - 1)];
            next.IsChecked = true;
            next.Focus(NavigationMethod.Directional);
        }, RoutingStrategies.Tunnel);
        if (barKey != ShellViewModel.WorkspaceKey) return (strip, tabs);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        row.Children.Add(strip);
        var search = SearchButton(DuplexScanPDF.Shell.UI.Search.SearchPanel.Names.Open);
        Grid.SetColumn(search, 1);
        row.Children.Add(search);
        return (row, tabs);
    }

    private void PaintNav()
    {
        foreach (var chip in NavChips) chip.Selected = ReferenceEquals(chip, _nav.SelectedItem);
    }

    /// <summary>The entries carry their own look (LeafNavChip); the list items only lay them out. The last entry
    /// (settings) docks to the right end of the bar.</summary>
    private static void NavStyles(ListBox nav)
    {
        nav.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(TemplatedControl.PaddingProperty, new Thickness(0)),
                new Setter(Layoutable.MarginProperty, new Thickness(2, 0)),
                new Setter(Layoutable.MinHeightProperty, 0.0),
                new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent),
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(20)),
            },
        });
        nav.Styles.Add(new Style(x => x.OfType<ListBoxItem>().NthLastChild(0, 1))
        {
            Setters = { new Setter(DockPanel.DockProperty, Dock.Right) },
        });
        // S6.26 (U1 A): a thin line between 工作區 and the first mode
        nav.Styles.Add(new Style(x => x.OfType<ListBoxItem>().NthChild(0, 4))
        {
            Setters =
            {
                new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(1, 0, 0, 0)),
                new Setter(TemplatedControl.BorderBrushProperty, Res("NcBorder")),
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(0)),
                new Setter(TemplatedControl.PaddingProperty, new Thickness(6, 0, 0, 0)),
                new Setter(Layoutable.MarginProperty, new Thickness(6, 0, 2, 0)),
            },
        });
        foreach (string state in new[] { ":pointerover", ":selected", ":pressed" })
            nav.Styles.Add(new Style(x => x.OfType<ListBoxItem>().Class(state).Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))
            {
                Setters = { new Setter(ContentPresenter.BackgroundProperty, Brushes.Transparent) },
            });
    }

    // ------------------------------------------------------------------ S6.64 (G7 A): the second window of the 工作台
    // S6.83g (G1 A): as many as wanted
    private readonly List<LeafStem.UI.Workbench.WorkbenchWindow> _benches = [];
    private LeafStem.UI.Workbench.WorkbenchWindow[] _benchesNow = [];          // read by AI programs from another thread

    internal LeafStem.UI.Workbench.WorkbenchWindow? SecondWindow => _benches.FirstOrDefault();

    /// <summary>The other windows of the 工作台 (tests).</summary>
    internal IReadOnlyList<LeafStem.UI.Workbench.WorkbenchWindow> WorkbenchWindows => _benches;

    private void BenchesChanged() => _benchesNow = [.. _benches];

    private void CloseBenches()
    {
        foreach (var b in _benches.ToList()) b.CloseNow();
    }

    private bool OnBench => _vm.CurrentKey == ShellViewModel.WorkbenchKey;

    /// <summary>The 工作台 has its own keys (G3 A leaves it alone).</summary>
    private static bool HasOwnKeys(Control page) => page is LeafStem.UI.Workbench.WorkbenchPage;


    /// <summary>S6.82: an AI program's leaf_show: the file in the main window's 工作台, which comes to the front. Only opened.</summary>
    /// <summary>S6.83b: the 工作台 with the folder of the changes, and its AI 提案.</summary>
    private async Task ShowProposals(string folder)
    {
        if (_benches.FirstOrDefault(b => b.Vm.Root is { } root && LeafStem.UI.Workbench.WorkbenchFile.In(folder, root) && b.Vm.Proposals.Count > 0) is { } w)
        {
            w.Vm.ShowProposals(true);
            w.Activate();
            return;
        }
        _vm.Navigate(ShellViewModel.WorkbenchKey);
        if (_vm.Workbench is not { } wb) return;
        if (wb.Root is not { } open || !LeafStem.UI.Workbench.WorkbenchFile.In(folder, open)) await wb.OpenFolder(folder);
        wb.LookAtProposals();
        wb.ShowProposals(true);
        _window?.Activate();
    }

    private async Task<bool> ShowForAi(string path)
    {
        _vm.Navigate(ShellViewModel.WorkbenchKey);
        if (_vm.Workbench is not { } wb) return false;
        await wb.OpenFile(path);
        _window?.Activate();
        return wb.Active?.FullPath is { } a && string.Equals(a, path, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Ctrl+Shift+N in the 工作台, Ctrl+N (S6.83g, G1 A): one more window with only a 工作台, each with its own PDF engine folder.</summary>
    private void OpenSecondWindow()
    {
        int number = 2;
        while (_benches.Any(b => (int)b.Tag! == number)) number++;
        var w = new LeafStem.UI.Workbench.WorkbenchWindow(_vm.SecondWorkbench(number), _vm.Prefs, ShellText.EnglishBase(_vm.Language), Dress) { Icon = _window?.Icon, Tag = number };
        _benches.Add(w);
        BenchesChanged();
        w.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!e.Handled && e.KeyModifiers == KeyModifiers.Control && e.Key == Key.N) { e.Handled = true; OpenSecondWindow(); }
        }, RoutingStrategies.Tunnel);
        w.AddHandler(KeyDownEvent, OnInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        w.AddHandler(TextInputEvent, OnInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        w.AddHandler(PointerPressedEvent, OnInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        w.AddHandler(PointerReleasedEvent, OnInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        w.AddHandler(PointerWheelChangedEvent, OnInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        w.Closed += (_, _) =>
        {
            _benches.Remove(w);
            BenchesChanged();
            _pressed = false;
        };
        w.Show();
    }

    private void Rebuild()
    {
        ApplyDirection();
        foreach (var b in _benches) b.Rebuild(ShellText.EnglishBase(_vm.Language));
        RebuildExtras();
        _manager?.Rebuild(ShellText.EnglishBase(_vm.Language));
        _aiIcon?.Show();
        _chatReturn.Content = _vm.T("chat.home.return");   // S6.58 (agy #6)
        // S6.83n: the floating Leaf Chat in the new language (shown again where it was shown)
        bool floated = FloatingChat is not null;
        HideFloatingChat();
        _float = null;
        foreach (var (w, f) in _floatsElsewhere.ToList()) { (f.Parent as Panel)?.Children.Remove(f); _floatsElsewhere.Remove(w); }
        ToolTip.SetTip(_floatButton, _vm.T("chat.float.open") + " (Ctrl+Shift+L)");
        AutomationProperties.SetName(_floatButton, _vm.T("chat.float.open") + " (Ctrl+Shift+L)");
        if (floated) Dispatcher.UIThread.Post(ShowFloatingChat);
        foreach (string key in _pages.Keys.Where(k => k != ShellViewModel.NotesKey).ToList()) _pages.Remove(key);
        _settingsMessage = null;
        _componentsCard = _chatCard = _aiCard = null;
        ShowChat();
        _syncing = true;
        bool english = ShellText.EnglishBase(_vm.Language);
        _vm.Search.Close();
        FillActions();
        _strips.Clear();
        foreach (string barKey in ShellViewModel.TabPages.Keys) _strips[barKey] = PageTabs(barKey);
        _nav.ItemsSource = _vm.Bar.Select(n => new LeafNavChip(n.Key, LeafNavChip.GlyphFor(n.Key), n.Label, _vm.Prefs, english)).ToList();
        AutomationProperties.SetName(_nav, _vm.T("nav.bar"));
        NameBar();
        ShowWaiting();
        _syncing = false;
        ShowCurrent();
    }

    private Button? _goBack, _goForward, _barHome;
    private bool _barLocked;

    private void LockBar(bool locked)
    {
        _barLocked = locked;
        if (_barHome is not null) _barHome.IsEnabled = !locked;
        ShowHistory();
    }

    /// <summary>The bar's three buttons in the language shown (Codex review 8).</summary>
    private void NameBar()
    {
        foreach (var (b, tip) in new[] { (_barHome, _vm.T("shell.mark.home")), (_goBack, _vm.T("shell.back") + " (Alt+←)"), (_goForward, _vm.T("shell.forward") + " (Alt+→)") })
            if (b is not null)
            {
                ToolTip.SetTip(b, tip);
                AutomationProperties.SetName(b, tip);
            }
    }

    /// <summary>S6.69 (K4, K6 A): Alt+←／→ go back and forward (檔案總管 keeps them for its folders); Ctrl+B folds the home page's side bar
    /// wherever the focus is on that page.</summary>
    private void OnNavKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _splash is not null || _closePending || _barLocked || _card is not null || Covered) return;
        if (e.KeyModifiers == KeyModifiers.Alt && e.Key is Key.Left or Key.Right && CurrentPage is not UI.Explorer.ExplorerPage)
        {
            bool back = e.Key == Key.Left;
            // S6.83j J9 A: a note opened in the notes graph goes back to the graph first
            if (back && CurrentPage is DuplexScanPDF.Notes.UI.Views.MainView notesPage && notesPage.TryInnerBack()) { e.Handled = true; return; }
            if (back ? !_vm.CanGoBack : !_vm.CanGoForward) return;          // nothing there: the key goes on
            e.Handled = true;
            if (back) _vm.GoBack();
            else _vm.GoForward();
        }
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.B && CurrentPage is HomeChat.HomeChatView chat)
        {
            e.Handled = true;
            chat.ToggleSide();
        }
    }

    private static Avalonia.Controls.Shapes.Path Chevron(string data)
    {
        var p = new Avalonia.Controls.Shapes.Path
        {
            Data = Avalonia.Media.Geometry.Parse(data), Width = 18, Height = 18, Stretch = Stretch.None, StrokeThickness = 1.8,
            StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = new ScaleTransform(0.75, 0.75),
        };
        p[!Avalonia.Controls.Shapes.Shape.StrokeProperty] = Leaf.Res("Text");
        return p;
    }

    /// <summary>A round button of the bar: no frame; faint while it cannot be pressed.</summary>
    private static Button BarButton(string name, string tip, Control content, Action act)
    {
        var b = new Button
        {
            Name = name, Content = content, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(6),
            CornerRadius = new CornerRadius(16), VerticalAlignment = VerticalAlignment.Center, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            MinWidth = 32, MinHeight = 32, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        b.Resources["ButtonBackgroundDisabled"] = Brushes.Transparent;          // faint, not a grey disc
        ToolTip.SetTip(b, tip);
        AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => act();
        b.PropertyChanged += (_, e) => { if (e.Property == IsEnabledProperty) content.Opacity = b.IsEnabled ? 1 : 0.3; };
        return b;
    }

    private void ShowHistory()
    {
        if (_goBack is not null) _goBack.IsEnabled = _vm.CanGoBack && !_barLocked;
        if (_goForward is not null) _goForward.IsEnabled = _vm.CanGoForward && !_barLocked;
    }

    /// <summary>S6.69 (spec 2.4): the mouse's side buttons are 上一頁／下一頁 (檔案總管 keeps them for its folders, as Alt+←／→).</summary>
    private void OnSideButton(object? sender, PointerPressedEventArgs e)
    {
        var p = e.GetCurrentPoint(this).Properties;
        if (!(p.IsXButton1Pressed || p.IsXButton2Pressed) || _splash is not null || _closePending || _barLocked || _card is not null || Covered) return;
        e.Handled = true;
        if (CurrentPage is UI.Explorer.ExplorerPage explorer) explorer.SideButton(p.IsXButton1Pressed);          // its folders (Copilot review 1)
        else if (p.IsXButton1Pressed && CurrentPage is DuplexScanPDF.Notes.UI.Views.MainView notesPage && notesPage.TryInnerBack()) { }          // S6.83j J9 A
        else if (p.IsXButton1Pressed) _vm.GoBack();
        else _vm.GoForward();
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ShellViewModel.CurrentKey): ShowCurrent(); ShowChatReturn(); ShowWaiting(); break;
            case nameof(ShellViewModel.CanGoBack) or nameof(ShellViewModel.CanGoForward): ShowHistory(); break;
            case nameof(ShellViewModel.SettingsMessage): if (_settingsMessage is not null) _settingsMessage.Text = _vm.SettingsMessage; break;
        }
    }

    /// <summary>ACCOUNT_MENU segment 2: Leaf Chat · 一般's 工作台檔案 box. Kept here, in a file T610 names, because it knows the
    /// 工作台 (the user chose 「照建議搬回」).</summary>
    private static Control ChatBenchCheck(HomeChat.ChatPrefs p, Func<string, string, bool, Action<bool>, CheckBox> check, Action save) =>
        check(HomeChat.HomeChatView.Names.SetWorkbench, "chat.wb.on", p.WorkbenchFiles, on => { p.WorkbenchFiles = on; save(); });

    private void ShowCurrent()
    {
        string key = _vm.CurrentKey;
        _syncing = true;
        string barKey = ShellViewModel.BarKeyOf(key);
        _nav.SelectedItem = NavChips.FirstOrDefault(c => c.Key == barKey);
        bool tabbed = _strips.TryGetValue(barKey, out var strip);
        if (tabbed)
        {
            _tabs.Content = strip.Strip;
            foreach (var tab in strip.Tabs) tab.IsChecked = (string)tab.Tag! == ShellViewModel.TabOf(key);
        }
        _tabs.IsVisible = tabbed;
        _syncing = false;
        PaintNav();
        if (!_pages.TryGetValue(key, out var page))
        {
            page = key switch
            {
                ShellViewModel.Home => HomePage(),
                ShellViewModel.NotesKey => _vm.NotesView ?? throw new InvalidOperationException("The notes page was not created."),
                ShellViewModel.SettingsKey => SettingsPage(),
                ShellViewModel.CollectionKey => new CollectionPage(_vm.Collection!, _vm.T, _vm.CurrentItem.Symbol + "  " + _vm.CurrentItem.Label, _vm.Thumbnails, _vm.Prefs, ShellText.EnglishBase(_vm.Language), _vm),
                ShellViewModel.RepairKey => new RepairPage(_vm.Repair!, _vm.T, _vm.CurrentItem.Symbol + "  " + _vm.CurrentItem.Label, _vm.Thumbnails, _vm.Prefs, ShellText.EnglishBase(_vm.Language), _vm),
                ShellViewModel.EditKey => new EditPage(_vm.Edit!, _vm.T, _vm.CurrentItem.Symbol + "  " + _vm.CurrentItem.Label, _vm.Thumbnails, _vm.Prefs, ShellText.EnglishBase(_vm.Language), _vm),
                ShellViewModel.TranslateKey => new TranslatePage(_vm.Translate!, _vm.T, _vm.CurrentItem.Label, _vm.Prefs, ShellText.EnglishBase(_vm.Language)),
                ShellViewModel.ReportKey => new ReportPage(_vm.Report!, _vm.T, _vm.CurrentItem.Label, _vm.Prefs, ShellText.EnglishBase(_vm.Language), _vm),
                ShellViewModel.HistoryKey => new Records.HistoryPage(_vm.History!, _vm.T, _vm.Prefs, ShellText.EnglishBase(_vm.Language))
                {
                    ReuseRequested = (mode, path) => _vm.StartFrom(mode, path), Chat = _vm.Chat,
                },
                ShellViewModel.HelpKey => new Records.HelpPage(HelpServices(), _vm.Prefs),
                ShellViewModel.ExplorerKey => new Explorer.ExplorerPage(_vm.Explorer!, _vm.Prefs, ShellText.EnglishBase(_vm.Language), _vm.ExplorerThumbnails),
                ShellViewModel.WorkbenchKey => EditorPage(),
                ShellViewModel.ProjectsKey => new Projects.ProjectsPage(_vm.Projects!, _vm.T, _vm.Prefs, ShellText.EnglishBase(_vm.Language), _vm.ExplorerThumbnails),
                ShellViewModel.RestoreKey => new RestorePage(_vm.Restore!, _vm.T, _vm.CurrentItem.Symbol + "  " + _vm.CurrentItem.Label, _vm.Prefs, ShellText.EnglishBase(_vm.Language)),
                _ => throw new InvalidOperationException($"No Leaf page is registered for navigation key {key}."),
            };
            _pages[key] = page;
        }
        else if (key == ShellViewModel.SettingsKey) RefreshChatCards();          // ACCOUNT_MENU segment 2: what they show is read again
        _page.Content = page;
        if (key == ShellViewModel.Home) RefreshRecent();
        ShowFloatButton();          // S6.83n (P4 A): the home page has Leaf Chat itself
        if (key == ShellViewModel.Home) HideFloatingChat();
    }

    /// <summary>S6.83n (P5 A): what a page shows, for the floating Leaf Chat: in the 工作台 the selection (its lines) or the whole
    /// text, or the PDF page's text; else <see cref="ShownElsewhere"/>. It goes on a card first; only 送出 sends it.</summary>
    private async Task<HomeChat.ChatAttachment?> ShownForChat(Control? page, bool main)
    {
        if (page is not LeafStem.UI.Workbench.WorkbenchPage bench) return ShownElsewhere(page, main);
        if (await bench.ShownForChat() is not { } s) return main ? _vm.PageAttachment() : null;
        string name = s.Page > 0 ? Said("chat.float.page", s.File, s.Page) : s.From == 0 ? s.File
            : s.From == s.To ? Said("chat.float.line", s.File, s.From) : Said("chat.float.lines", s.File, s.From, s.To);
        return CutForChat(name, s.Text);
    }

    /// <summary>S4.13a: what the help page, the feedback window and the support prompt get. Contract by Claude; the
    /// body is the implementing branch's (clipboard, folders, save dialog from <see cref="ShellServices"/> or the window).</summary>
    internal Records.HelpServices HelpServices()
    {
        bool english = ShellText.EnglishBase(_vm.Language);
        return new Records.HelpServices
        {
            Text = _vm.T,
            English = english,
            Records = _vm.Records,
            Version = AppInfo.ProductVersion,
            UiLanguage = _vm.Language,
            SystemLanguage = System.Globalization.CultureInfo.InstalledUICulture.Name,
            EngineStatus = _vm.EngineCode,
            AlgoStatus = _vm.AlgoCode,
            CopyText = _vm.Services.CopyText ?? (text => TopLevel.GetTopLevel(this)?.Clipboard is { } clip ? clip.SetTextAsync(text) : Task.CompletedTask),
            OpenFolder = folder =>
            {
                // community_ui._open_folder_safe: made first when missing
                try { Directory.CreateDirectory(folder); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                _vm.OpenInSystem(folder);
            },
            PickFeedbackFile = _vm.Services.PickFeedbackFile ?? PickFeedbackFile,
        };
    }

    private async Task<string?> PickFeedbackFile()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } storage) return null;
        var file = await storage.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = _vm.T("feedback.save.title"),
            SuggestedFileName = "DuplexScanPDF_feedback.json",
            DefaultExtension = "json",
            FileTypeChoices = [new Avalonia.Platform.Storage.FilePickerFileType("JSON") { Patterns = ["*.json"] }],
        });
        return file?.TryGetLocalPath();
    }

    // ------------------------------------------------------------------ S4.13a: 最近, the support prompt, the notice
    private WrapPanel? _recent;
    private TextBlock? _recentMessage;
    private int _recentGeneration;
    private bool _noticeChecked;

    /// <summary>Spec 2.3: the 最近 row under the cards (only with records). Filled in the background.</summary>
    private Control RecentRow()
    {
        _recent = new WrapPanel { Name = HomeNames.Recent, Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        _recentMessage = new TextBlock { Name = HomeNames.RecentMessage, TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small), IsVisible = false, Margin = new Thickness(0, 6, 0, 0) };
        _recentMessage[!TextBlock.ForegroundProperty] = Res("NcWarn");
        FillRecent([], loading: true);
        return new StackPanel { Children = { _recent, _recentMessage } };
    }

    private void RefreshRecent()
    {
        if (_vm.Records is not { } records || _recent is null) return;
        int generation = ++_recentGeneration;
        var history = records.History;
        var search = _vm.Search.Search;
        Task.Run(() =>
        {
            history.Reload();
            // S6.30 (G5 A): 快速存取's record; with the history off nothing is shown here, as before
            return history.Enabled ? search.Recent(5) : [];
        }).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            if (generation != _recentGeneration) return;
            FillRecent(t.IsCompletedSuccessfully ? t.Result : [], loading: false);
        }), TaskScheduler.Default);
    }

    private void FillRecent(IReadOnlyList<Search.FoundItem> items, bool loading)
    {
        if (_recent is null) return;
        _recent.Children.Clear();
        var label = new TextBlock { Name = HomeNames.RecentLabel, Text = _vm.T("recent.label"), [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small), FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        _recent.Children.Add(label);
        if (loading) return;
        bool english = ShellText.EnglishBase(_vm.Language);
        if (items.Count == 0)
        {
            var empty = Muted(_vm.Records?.History.Enabled == false ? _vm.T("recent.off") : _vm.T("recent.none"), LeafMetrics.Small);
            empty.Name = HomeNames.RecentEmpty;
            empty.VerticalAlignment = VerticalAlignment.Center;
            _recent.Children.Add(empty);
            return;
        }
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            string name = item.Title;
            // home_recent: name[:11] + '…' beyond 12 characters
            string shown = name.Length <= 12 ? name : name[..11] + "…";
            var button = new LeafButton(LeafButtonKind.Secondary, shown, DuplexScanPDF.Shell.UI.Search.SearchPanel.Glyph(item), _vm.Prefs, english) { Name = HomeNames.RecentPrefix + i };
            ToolTip.SetTip(button, item.Path ?? name + "\n" + _vm.T("search.kind." + item.Kind.ToString().ToLowerInvariant()) + "・" + item.Place);
            AutomationProperties.SetName(button, name);
            var menu = new LeafMenuFlyout();
            menu.Items.Add(new MenuItem { Header = name, IsEnabled = false });
            var open = new MenuItem { Name = HomeNames.RecentOpen, Header = _vm.T("recent.open") };
            menu.Items.Add(open);
            button.Flyout = menu;
            _recent.Children.Add(button);
            if (item.Kind != DuplexScanPDF.Shell.UI.Search.FoundKind.File)
            {
                open.Click += (_, _) => _vm.OpenFound(item);
                continue;
            }
            string path = item.Path!;
            open.Click += (_, _) => OpenRecent(path, report: false);
            if (!path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) continue;
            var report = new MenuItem { Name = HomeNames.RecentReport, Header = _vm.T("recent.report") };
            report.Click += (_, _) => OpenRecent(path, report: true);
            menu.Items.Add(report);
            var notes = new MenuItem { Name = HandoffNames.RecentGiveToNotes, Header = _vm.T("recent.notes") };
            notes.Click += (_, _) =>
            {
                if (File.Exists(path)) _vm.GiveToNotes(path);
                else OpenRecent(path, report: false);
            };
            menu.Items.Add(notes);
        }
    }

    private void OpenRecent(string path, bool report)
    {
        if (!File.Exists(path))
        {
            if (_recentMessage is not null)
            {
                _recentMessage.Text = string.Format(System.Globalization.CultureInfo.InvariantCulture, _vm.T("recent.missing"), path);
                _recentMessage.IsVisible = true;
            }
            RefreshRecent();
            return;
        }
        if (_recentMessage is not null) _recentMessage.IsVisible = false;
        if (report) _ = _vm.PresentFile(path);
        else _vm.OpenRecentFile(path);
    }

    private void OnHistoryChanged() => RefreshRecent();

    private void OnSupportPrompt(string reason)
    {
        if (SupportPrompt is { IsVisible: true }) return;
        var prompt = new Records.SupportPromptWindow(HelpServices(), reason, _vm.Prefs);
        prompt.MoreRequested = () =>
        {
            prompt.Close();
            _vm.Navigate(ShellViewModel.HelpKey);
            (CurrentPage as Records.HelpPage)?.SelectTab(3);
        };
        prompt.FeedbackRequested = () =>
        {
            prompt.Close();
            var feedback = new Records.FeedbackWindow(HelpServices(), _vm.Prefs);
            if (_window is { IsVisible: true } owner) feedback.Show(owner); else feedback.Show();
        };
        prompt.Closed += (_, _) => { if (ReferenceEquals(SupportPrompt, prompt)) SetRecordWindows(Notice, null); };
        SetRecordWindows(Notice, prompt);
        if (_window is { IsVisible: true } w) prompt.Show(w); else prompt.Show();
    }

    /// <summary>Spec 2.9: once the window is open, the notice when it was not accepted; declining closes Leaf.</summary>
    private async void CheckNotice()
    {
        if (_noticeChecked || _vm.Records is not { } records || _window is not { } owner) return;
        _noticeChecked = true;
        bool accepted;
        try { accepted = records.Community.NoticeAccepted; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { accepted = false; }
        if (accepted) return;
        var notice = new Records.NoticeWindow(records.Community, _vm.T, ShellText.EnglishBase(_vm.Language), () => DateTimeOffset.UtcNow, _vm.Prefs);
        SetRecordWindows(notice, SupportPrompt);
        await notice.ShowDialog(owner);
        if (Notice == notice) SetRecordWindows(null, SupportPrompt);
        if (_window == owner && owner.IsVisible && !notice.Accepted) owner.Close();
    }

    // ------------------------------------------------------------------ pages
    private static TextBlock Muted(string text, double size = LeafMetrics.Body)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(size) };
        t[!TextBlock.ForegroundProperty] = Res("NcMuted");
        return t;
    }

    /// <summary>S4.10 R1 spec 1.2 (D113 A): brand line, then one card per workspace page (S6.26) and mode: a 48 px glyph,
    /// the title and one line of description; preview modes carry a pill. A faint leaf vein is the only ornament.</summary>
    private Control HomePage()
    {
        bool english = ShellText.EnglishBase(_vm.Language);
        var cards = new WrapPanel { Orientation = Orientation.Horizontal };
        // S6.26 (U5 A): the workspace pages first
        foreach (string key in new[] { ShellViewModel.ExplorerKey, ShellViewModel.ProjectsKey, ShellViewModel.NotesKey })
            cards.Children.Add(Card(key, _vm.T("nav." + key), _vm.T($"home.{key}.detail"), null, english));
        foreach (var m in ModeCatalog.All)
            cards.Children.Add(Card(m.Id, m.TitleFor(_vm.Language), m.DetailFor(_vm.Language), m.IsPreview ? ModeCatalog.PreviewLabelFor(_vm.Language) : null, english));
        // S6.44 (V3 A): the brand goes to the side bar; the page is V10's hero, then Leaf Studio's tools (smaller), then 最近
        // While the start-up animation runs, its mark flies into this spot; the real one shows when it ends.
        _brandMark = new LeafMarkView { Name = "BrandMark", Width = 40, Height = 40, Opacity = _splash is null ? 1 : 0 };
        var title = new TextBlock { Name = "AppTitle", Text = _vm.T("app.title"), [!TextBlock.FontSizeProperty] = LeafType.Of(20), FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center };
        Control Idle(Control hero)
        {
            var body = new StackPanel { Margin = new Thickness(32, 0, 32, 32), MaxWidth = 1180, HorizontalAlignment = HorizontalAlignment.Center };
            body.Children.Add(hero);
            var toolsRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 8, 0, 10) };
            toolsRow.Children.Add(Muted(_vm.T("home.heading"), LeafMetrics.Body + 1));
            var search = SearchButton(DuplexScanPDF.Shell.UI.Search.SearchPanel.Names.HomeOpen);
            Grid.SetColumn(search, 1);
            toolsRow.Children.Add(search);
            body.Children.Add(toolsRow);
            body.Children.Add(cards);
            if (_vm.Records is not null) body.Children.Add(RecentRow());
            var page = new Panel();
            page.Children.Add(new LeafVein { IsHitTestVisible = false });
            page.Children.Add(body);
            return new ScrollViewer { Name = HomeChat.HomeChatView.Names.Cards, Content = page };
        }
        // S6.42 (Z1 A), S6.43 (spec 3): with a conversation, the cards are small, under 工具 in the side bar
        var compact = new WrapPanel { Name = "HomeCompact", Orientation = Orientation.Horizontal };
        foreach (string key in new[] { ShellViewModel.ExplorerKey, ShellViewModel.ProjectsKey, ShellViewModel.NotesKey }.Concat(ModeCatalog.All.Select(m => m.Id)))
            compact.Children.Add(Compact(key, key.Length > 0 && ModeCatalog.All.FirstOrDefault(m => m.Id == key) is { } mode ? mode.TitleFor(_vm.Language) : _vm.T("nav." + key), english));
        if (_vm.Sync is { } sync) _account ??= Sync.HomeAccountLink.Make(_vm, sync);          // ACCOUNT_MENU
        var host = new HomeChat.HomeChatHost(() => _vm.Prefs.Theme, t => _vm.Prefs.Theme = t, () => _vm.Navigate(ShellViewModel.SettingsKey),
            UiLanguages.Find(_vm.Language)?.Native ?? "English", _account, OpenChatSettings);
        return new HomeChat.HomeChatView(_vm.HomeChat, _vm.T, _vm.Prefs, english, Idle, compact, _vm.PageAttachment, _brandMark, title, host);
    }

    private Button Compact(string key, string title, bool english)
    {
        var icon = new LeafIcon { Glyph = LeafNavChip.GlyphFor(key), English = english, Width = 18, Height = 18 };
        icon[!LeafIcon.ForegroundProperty] = Res("NcAccent");
        var button = new Button
        {
            Name = "Compact_" + key, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(8, 4), CornerRadius = new CornerRadius(LeafMetrics.ButtonRadius),
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { icon, new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center } } },
            Command = _vm.NavigateCommand, CommandParameter = key,
        };
        AutomationProperties.SetName(button, title);
        ToolTip.SetTip(button, title);
        return button;
    }

    private Button Card(string key, string title, string detail, string? badge, bool english)
    {
        var icon = new LeafIcon { Glyph = LeafNavChip.GlyphFor(key), English = english, Width = 48, Height = 48, HorizontalAlignment = HorizontalAlignment.Left };
        icon[!LeafIcon.ForegroundProperty] = Res("NcAccent");
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        head.Children.Add(icon);
        if (badge is not null)
        {
            var pill = new LeafPill(badge, PillKind.Status) { VerticalAlignment = VerticalAlignment.Top };
            Grid.SetColumn(pill, 1);
            head.Children.Add(pill);
        }
        var content = new StackPanel { Spacing = 6 };
        content.Children.Add(head);
        content.Children.Add(new TextBlock { Text = title, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Title), FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap });
        content.Children.Add(Muted(detail, LeafMetrics.Small));
        var card = new Button
        {
            Name = "Card_" + key, Tag = key, Width = 248, Height = double.NaN, MinHeight = 168, Margin = new Thickness(0, 0, 16, 16),
            Padding = new Thickness(20, 18), CornerRadius = new CornerRadius(LeafMetrics.CardRadius), BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top,
            Content = content, Command = _vm.NavigateCommand, CommandParameter = key,
        };
        card.Classes.Add("card");
        AutomationProperties.SetName(card, title);
        ToolTip.SetTip(card, detail);
        return card;
    }

    /// <summary>S4.10 R1 spec 1.3: cards of segmented choices (radio buttons drawn as pills): appearance, interface
    /// animation and text labels; language; start-up animation; about. Names of R0 and earlier are kept.
    /// S6.26: no heading of its own, the 設定 tab above it says it.</summary>
    /// <summary>S6.62 (G6 A): how much the 工作台's older versions and unsaved texts take, and deleting them.</summary>
    private Border WorkbenchSettingsCard(LeafStem.UI.Workbench.WorkbenchStorage kept)
    {
        var card = SettingsCard(_vm.T("nav.workbench"));
        card.Add(Muted(_vm.T("workbench.kept.about"), LeafMetrics.Small));
        var size = Muted("", LeafMetrics.Small);
        size.Name = "WorkbenchKeptSize";
        var clear = new LeafButton(LeafButtonKind.Secondary, _vm.T("workbench.kept.clear"), "delete", _vm.Prefs, ShellText.EnglishBase(_vm.Language)) { Name = "WorkbenchKeptClear", HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = false };
        async Task Look()
        {
            long bytes = await Task.Run(kept.Size);
            size.Text = string.Format(System.Globalization.CultureInfo.CurrentCulture, _vm.T("workbench.kept.size"), bytes / 1048576.0);
            clear.IsEnabled = bytes > 0;
        }
        clear.Click += async (_, _) =>
        {
            if (!await ConfirmClose(_vm.T("workbench.kept.ask"))) return;
            clear.IsEnabled = false;
            await Task.Run(() =>
            {
                try { kept.Clear(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }          // the size says what is still there
            });
            await Look();
        };
        card.Add(size);
        card.Add(clear);
        card.Card.AttachedToVisualTree += (_, _) => _ = Look();          // the page is kept: look each time it is shown
        return card.Card;
    }

    /// <summary>VW0b (B2, B8 A): how much the preview cache holds, and 清除預覽快取. There is no 儲存空間 card in the settings, so it
    /// is its own card next to the 工作台's kept files.</summary>
    private Border PreviewSettingsCard(Preview.PreviewService previews)
    {
        var card = SettingsCard(_vm.T("settings.previews.card"));
        card.Card.Name = "SettingsPreviewsCard";
        card.Add(Muted(_vm.T("settings.previews.about"), LeafMetrics.Small));
        var size = Muted("", LeafMetrics.Small);
        size.Name = "PreviewCacheSize";
        var clear = new LeafButton(LeafButtonKind.Secondary, _vm.T("settings.previews.clear"), "delete", _vm.Prefs, ShellText.EnglishBase(_vm.Language)) { Name = "PreviewCacheClear", HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = false };
        async Task Look()
        {
            long bytes = await Task.Run(previews.DiskBytes);
            size.Text = string.Format(System.Globalization.CultureInfo.CurrentCulture, _vm.T("settings.previews.size"), bytes / 1048576.0);
            clear.IsEnabled = bytes > 0 || previews.MemoryCount > 0;
        }
        clear.Click += async (_, _) =>
        {
            if (!await ConfirmClose(_vm.T("settings.previews.ask"))) return;
            clear.IsEnabled = false;
            await Task.Run(previews.Clear);
            await Look();
        };
        card.Add(size);
        card.Add(clear);
        card.Card.AttachedToVisualTree += (_, _) => _ = Look();          // the page is kept: look each time it is shown
        return card.Card;
    }

    /// <summary>S6.78: the settings column's widest.</summary>
    internal const double SettingsWidth = 900;

    private Control SettingsPage()
    {
        // S6.78 (user 2026-12-23「一起改」): wider and in the middle (it was 720 on the left, the right part of a wide window empty)
        var body = new StackPanel { Margin = new Thickness(32, 24, 32, 32), Spacing = 16, MaxWidth = SettingsWidth, HorizontalAlignment = HorizontalAlignment.Center };
        var prefs = _vm.Prefs;

        var look = SettingsCard(_vm.T("settings.look"));
        look.Add(Choice(_vm.T("settings.theme"), "theme", new[]
        {
            ("Theme_" + ShellSettings.ThemeSystem, _vm.T("settings.choice.system"), prefs.Theme == ShellSettings.ThemeSystem, (Action)(() => prefs.Theme = ShellSettings.ThemeSystem)),
            ("Theme_" + ShellSettings.ThemeLight, _vm.T("settings.theme.light"), prefs.Theme == ShellSettings.ThemeLight, () => prefs.Theme = ShellSettings.ThemeLight),
            ("Theme_" + ShellSettings.ThemeDark, _vm.T("settings.theme.dark"), prefs.Theme == ShellSettings.ThemeDark, () => prefs.Theme = ShellSettings.ThemeDark),
        }));
        look.Add(Choice(_vm.T("settings.palette"), "palette", new[]
        {
            ("Palette_" + ShellSettings.PaletteLeaf, _vm.T("settings.palette.leaf"), prefs.Palette == ShellSettings.PaletteLeaf, (Action)(() => prefs.Palette = ShellSettings.PaletteLeaf)),
            ("Palette_" + ShellSettings.PaletteStem, _vm.T("settings.palette.stem"), prefs.Palette == ShellSettings.PaletteStem, () => prefs.Palette = ShellSettings.PaletteStem),
        }));
        look.Add(Choice(_vm.T("settings.anim"), "anim", new[]
        {
            ("Anim_" + ShellSettings.AnimationsSystem, _vm.T("settings.choice.system"), prefs.Animations == ShellSettings.AnimationsSystem, (Action)(() => prefs.Animations = ShellSettings.AnimationsSystem)),
            ("Anim_" + ShellSettings.AnimationsOn, _vm.T("settings.on"), prefs.Animations == ShellSettings.AnimationsOn, () => prefs.Animations = ShellSettings.AnimationsOn),
            ("Anim_" + ShellSettings.AnimationsOff, _vm.T("settings.off"), prefs.Animations == ShellSettings.AnimationsOff, () => prefs.Animations = ShellSettings.AnimationsOff),
        }));
        look.Add(Choice(_vm.T("settings.text"), "text", new[]
        {
            ("Text_normal", _vm.T("settings.text.normal"), !prefs.LargeText, (Action)(() => prefs.LargeText = false)),
            ("Text_large", _vm.T("settings.text.large"), prefs.LargeText, () => prefs.LargeText = true),
        }));
        look.Add(Choice(_vm.T("settings.labels"), "labels", new[]
        {
            ("Labels_on", _vm.T("settings.on"), prefs.ShowLabels, (Action)(() => prefs.ShowLabels = true)),
            ("Labels_off", _vm.T("settings.off"), !prefs.ShowLabels, () => prefs.ShowLabels = false),
        }));
        look.Add(CodeColoursSettings());          // S6.83k (K7 A)
        body.Children.Add(look.Card);

        var components = SettingsCard(_vm.T("component.card"));
        components.Card.Name = ComponentNames.Card;
        _componentsCard = components.Card;
        _ = new ComponentCard(_vm, components.Body);
        body.Children.Add(components.Card);

        // S6.33 (F3 A)
        var search = SettingsCard(_vm.T("search.all"));
        search.Add(Choice(_vm.T("settings.search"), "search", new[]
        {
            ("SearchText_on", _vm.T("settings.on"), _vm.SearchText, (Action)(() => _ = _vm.SetSearchText(true))),
            ("SearchText_off", _vm.T("settings.off"), !_vm.SearchText, () => _ = _vm.SetSearchText(false)),
        }));
        search.Add(Muted(_vm.T("settings.search.about"), LeafMetrics.Small));
        body.Children.Add(search.Card);

        // canvas preview (spec CANVAS_PREVIEW, P1 A): 實驗功能, off unless turned on
        var lab = SettingsCard(_vm.T("settings.lab"));
        lab.Card.Name = "SettingsLabCard";
        lab.Add(Choice(_vm.T("settings.lab.canvas"), "lab_canvas", new[]
        {
            ("LabCanvas_on", _vm.T("settings.on"), prefs.CanvasPreview, (Action)(() => prefs.CanvasPreview = true)),
            ("LabCanvas_off", _vm.T("settings.off"), !prefs.CanvasPreview, () => prefs.CanvasPreview = false),
        }));
        lab.Add(Muted(_vm.T("settings.lab.canvas.about"), LeafMetrics.Small));
        body.Children.Add(lab.Card);

        // S6.43 (spec 4.6): Leaf Chat on the home page
        body.Children.Add(ChatSettings());
        body.Children.AddRange(ChatCards());          // ACCOUNT_MENU segment 2 (B1 A): the old 系統設定 window's tabs

        // S6.34 (H1 A)
        if (_vm.Chat.Available)
        {
            var chat = SettingsCard(_vm.T("chat.card"));
            chat.Card.Name = Chat.ChatCard.Names.Card;
            _chatCard = chat.Card;
            chat.Add(Muted(_vm.T("chat.about"), LeafMetrics.Small));
            var on = Choice(_vm.T("chat.switch"), "chat", new[]
            {
                (Chat.ChatCard.Names.On, _vm.T("settings.on"), _vm.Chat.On, (Action)(() => _ = _vm.Chat.SetOn(true))),
                (Chat.ChatCard.Names.Off, _vm.T("settings.off"), !_vm.Chat.On, () => _ = _vm.Chat.SetOn(false)),
            });
            // 停止 also moves the switch
            Action follow = () =>
            {
                foreach (var r in on.GetLogicalDescendants().OfType<RadioButton>()) r.IsChecked = r.Name == Chat.ChatCard.Names.On == _vm.Chat.On;
            };
            on.AttachedToVisualTree += (_, _) => { follow(); _vm.Chat.Changed += follow; };
            on.DetachedFromVisualTree += (_, _) => _vm.Chat.Changed -= follow;
            chat.Add(on);
            chat.Add(new Chat.ChatCard(_vm.Chat, _vm.T, _vm.Prefs, ShellText.EnglishBase(_vm.Language)));
            body.Children.Add(chat.Card);
        }

        // S6.82 (K5 A): 設定 → AI 程式
        if (_vm.Ai is { Available: true } ai)
        {
            var aiCard = SettingsCard(_vm.T("ai.card"));
            aiCard.Card.Name = AiPrograms.AiProgramsCard.Names.Card;
            aiCard.Add(new AiPrograms.AiProgramsCard(ai, _vm.T, _vm.Prefs, ShellText.EnglishBase(_vm.Language), Environment.ProcessPath ?? "Leaf Studio.exe", () => _ = OpenAiManager()));
            _aiCard = aiCard.Card;
            // S6.82b (K6 A, K7 A): Leaf written into the AI programs' settings; the right-click menu's 快速編輯
            if (_vm.Services is { AiData: { } aiData, AiHome: { } aiHome, AiAppData: { } aiAppData })
            {
                string exe = Environment.ProcessPath ?? "Leaf Studio.exe";
                var registrar = new AiPrograms.AiRegistrar(aiHome, aiAppData, exe, Path.Combine(aiData, "backups"))
                {
                    Isolated = !string.Equals(Path.GetFullPath(aiHome).TrimEnd('\\'), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase),
                };
                aiCard.Add(new AiPrograms.AiRegisterCard(registrar, OperatingSystem.IsWindows() ? new AiPrograms.QuickEditMenu(exe) : null,
                    _vm.T, _vm.Prefs, ShellText.EnglishBase(_vm.Language)));
            }
            body.Children.Add(aiCard.Card);
        }

        if (_vm.WorkbenchStorage is { } kept) body.Children.Add(WorkbenchSettingsCard(kept));          // S6.62 (G6 A)
        body.Children.Add(PreviewSettingsCard(_vm.Previews));          // VW0b (B2, B8 A)

        var lang = SettingsCard(_vm.T("settings.language"));
        lang.Add(Choice(null, "lang", new[] { (ShellText.System, "settings.language.system"), (ShellText.Zh, "settings.language.zh"), (ShellText.En, "settings.language.en") }
            .Select(c => ("Lang_" + c.Item1, _vm.T(c.Item2), _vm.LanguageChoice == c.Item1, (Action)(() => { if (_vm.LanguageChoice != c.Item1) _vm.SetLanguage(c.Item1); }))).ToArray()));
        lang.Add(MoreLanguages());
        if (UiLanguages.Machine(_vm.Language)) lang.Add(Muted(_vm.T("settings.language.machine"), LeafMetrics.Small));
        if (_vm.LanguageFromEnvironment) lang.Add(Muted(_vm.T("settings.language.env"), LeafMetrics.Small));
        body.Children.Add(lang.Card);

        var splash = SettingsCard(_vm.T("settings.splash"));
        splash.Add(Choice(null, "splash", new[] { (true, "settings.splash.on"), (false, "settings.splash.off") }
            .Select(c => (c.Item1 ? "Splash_on" : "Splash_off", _vm.T(c.Item2), _vm.SplashEnabled == c.Item1, (Action)(() => { if (_vm.SplashEnabled != c.Item1) _vm.SetSplash(c.Item1); }))).ToArray()));
        _settingsMessage = Muted(_vm.SettingsMessage, LeafMetrics.Small);
        _settingsMessage.Name = "SettingsMessage";
        splash.Add(_settingsMessage);
        body.Children.Add(splash.Card);

        if (_vm.Updates is { } updates) body.Children.Add(UpdateCard(updates));          // S6.83p (U1-U4 A)

        var about = SettingsCard(_vm.T("about.heading"));
        var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        name.Children.Add(new LeafMarkView { Width = 32, Height = 32 });
        name.Children.Add(new TextBlock { Name = "AboutName", Text = _vm.T("about.name"), VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold });
        about.Add(name);
        about.Add(Row(_vm.T("about.version"), new TextBlock { Text = ShellViewModel.Version }));
        // S4.13a, D169 A: 關於 links to the help page
        var help = new LeafButton(LeafButtonKind.Secondary, _vm.T("about.help"), prefs: _vm.Prefs, english: ShellText.EnglishBase(_vm.Language))
        {
            Name = "AboutHelp", HorizontalAlignment = HorizontalAlignment.Left,
        };
        help.Click += (_, _) => _vm.Navigate(ShellViewModel.HelpKey);
        about.Add(help);
        about.Add(SupportRow());
        body.Children.Add(about.Card);
        return new ScrollViewer { Name = "SettingsPage", Content = body };
    }

    private static void ScrollTo(Func<Control?> part) => Dispatcher.UIThread.Post(() =>
    {
        if (part() is { } card) card.BringIntoView(new Rect(0, 0, card.Bounds.Width, Math.Min(card.Bounds.Height, 300)));
    }, DispatcherPriority.Loaded);

    private sealed record SettingsBlock(Border Card, StackPanel Body)
    {
        public void Add(Control c) => Body.Children.Add(c);
    }

    /// <summary>S6.43 (spec 4.6): the model (only registered ones), the context length, the default thinking, the threads. Saved in the
    /// chat folder's config\leaf-chat.json; the model starts again with them at the next question.</summary>
    private Control ChatSettings()
    {
        var chat = _vm.HomeChat;
        var prefs = chat.Prefs;
        // ACCOUNT_MENU segment 2 (B1 A): the first of Leaf Chat's cards
        var card = SettingsCard(_vm.T("settings.chat") + " · " + _vm.T("chat.v10.models"));
        card.Card.Name = ChatCardNames.Model;
        _chatCards[""] = card.Card;
        var problem = Muted("", LeafMetrics.Small);
        problem.IsVisible = false;
        void Save()
        {
            problem.Text = _vm.T("settings.chat.savefailed");
            _ = Show();
            async Task Show()
            {
                bool ok;
                try { ok = await chat.SavePrefs(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { ok = false; }
                problem.IsVisible = !ok;
            }
        }
        // S6.44 (V4 A): and the models the person added (files; one in an added folder when it is the one in use; folders are scanned in 模型管理 only)
        var models = HomeChat.ChatRuntimePins.Registered.Select(p => (Id: p.ModelFile, Name: Path.GetFileNameWithoutExtension(p.ModelFile)))
            .Concat(prefs.ModelFiles.Append(prefs.Model).Where(prefs.Added).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(f => (Id: f, Name: HomeChat.ChatModels.NameOf(Path.GetFileName(f)) + " · " + _vm.T("chat.v10.model.added")))).ToList();
        card.Add(Choice(_vm.T("settings.chat.model"), "chatmodel", [.. models.Select((m, i) =>
            ("ChatModel_" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), m.Name, prefs.Model == m.Id, (Action)(() => { prefs.Model = m.Id; Save(); })))]));
        card.Add(Choice(_vm.T("settings.chat.context"), "chatcontext", [.. HomeChat.ChatPrefs.Contexts.Select(n =>
            ("ChatContext_" + n.ToString(System.Globalization.CultureInfo.InvariantCulture), n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), prefs.Context == n, (Action)(() => { prefs.Context = n; Save(); })))]));
        card.Add(Choice(_vm.T("settings.chat.thinking"), "chatthinking", [.. Enum.GetValues<HomeChat.ChatThinking>().Select(level =>
            ("ChatThinking_" + level, _vm.T("chat.home.think." + level), prefs.Thinking == level, (Action)(() =>
            {
                prefs.Thinking = level;
                if (!chat.Active) chat.Thinking = level;
                Save();
            })))]));
        card.Add(Choice(_vm.T("settings.chat.threads"), "chatthreads", [.. HomeChat.ChatPrefs.ThreadChoices.Select(n =>
            ("ChatThreads_" + n.ToString(System.Globalization.CultureInfo.InvariantCulture), n == 0 ? _vm.T("settings.chat.threads.auto") : n.ToString(System.Globalization.CultureInfo.InvariantCulture), prefs.Threads == n,
                (Action)(() => { prefs.Threads = n; Save(); })))]));
        // S6.45 (U3 A): 讓 Leaf Chat 使用工具 (on; still only for the projects chosen under Leaf Chat 對接)
        card.Add(Choice(_vm.T("settings.chat.tools"), "chattools", [
            ("ChatTools_On", _vm.T("settings.on"), prefs.Tools, (Action)(() => { prefs.Tools = true; Save(); })),
            ("ChatTools_Off", _vm.T("settings.off"), !prefs.Tools, () => { prefs.Tools = false; Save(); })]));
        card.Add(Muted(_vm.T("settings.chat.tools.hint"), LeafMetrics.Small));
        card.Add(Muted(_vm.T("settings.chat.note"), LeafMetrics.Small));
        card.Add(problem);
        return card.Card;
    }

    private static SettingsBlock SettingsCard(string title)
    {
        var stack = new StackPanel { Spacing = 12 };
        stack.Children.Add(new TextBlock { Text = title, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Title), FontWeight = FontWeight.SemiBold });
        var card = new Border { Child = stack, CornerRadius = new CornerRadius(LeafMetrics.CardRadius), Padding = new Thickness(22, 18) };
        card[!Border.BackgroundProperty] = Res("NcCard");
        return new SettingsBlock(card, stack);
    }

    /// <summary>One segmented choice: a caption (optional) and pill-shaped radio buttons; the checked one is filled.</summary>
    /// <summary>S6.58 (L4 A): Arabic, Hebrew, Persian and Urdu lay the whole window out right to left; every other
    /// language left to right. Pages, notes and code that must keep their own direction set it themselves. Also the
    /// language's own font (<see cref="UiFonts"/>).</summary>
    /// <summary>S6.58 (L4 A): what keeps left to right in a right-to-left window, so it is not drawn mirrored: pictures,
    /// PDF pages and their grids, the edit, restore and report surfaces, the notes centre's canvases, ink pages, graph,
    /// page previews and note text, and the Leaf mark. Code and file previews set it where they are made.</summary>
    internal static IEnumerable<Style> KeepLeftToRight()
    {
        static Style Ltr(Func<Selector?, Selector> pick) => new(pick) { Setters = { new Setter(FlowDirectionProperty, FlowDirection.LeftToRight) } };
        yield return Ltr(x => x.Is<Image>());
        yield return Ltr(x => x.Is<Workspace.PageCanvas>());
        yield return Ltr(x => x.OfType<Restore.CornerEditor>());
        yield return Ltr(x => x.OfType<Restore.CompareView>());
        yield return Ltr(x => x.OfType<Restore.RestoreRegionEditor>());
        yield return Ltr(x => x.OfType<Restore.RestoreBackgroundCanvas>());
        yield return Ltr(x => x.OfType<Restore.RestorePage.CameraOutline>());
        yield return Ltr(x => x.OfType<Edit.HandwritingPadControl>());
        yield return Ltr(x => x.OfType<Branding.LeafMarkView>());
        yield return Ltr(x => x.OfType<global::DuplexScanPDF.Notes.UI.Controls.CanvasSurface>());
        yield return Ltr(x => x.OfType<global::DuplexScanPDF.Notes.UI.Controls.GraphSurface>());
        yield return Ltr(x => x.OfType<global::DuplexScanPDF.Notes.UI.Controls.InkPageCanvas>());
        yield return Ltr(x => x.OfType<global::DuplexScanPDF.Notes.UI.Controls.NotePagePreview>());
        yield return Ltr(x => x.OfType<global::DuplexScanPDF.Notes.UI.Controls.AudioWaveformControl>());
        yield return Ltr(x => x.OfType<Branding.SplashOverlay>());
    }

    private static int _dressing;

    /// <summary>S6.58 (L4 A, agy #4): a window other than the main one (dialogs, 報告, 帳號與同步, 說明) takes the
    /// interface language's font and direction when it opens, and keeps pictures and pages left to right.</summary>
    /// <summary>S6.82b (E2 A): the 快速編輯 window of --quick-edit (its own process; no shell window).</summary>
    internal static Window QuickEditWindow(ShellViewModel vm, string file, Action<string> openFull) =>
        new LeafStem.UI.Workbench.QuickEditWindow(vm.QuickWorkbench(), file, vm.Prefs, ShellText.EnglishBase(vm.Language), Dress, openFull,
            Environment.GetFolderPath(Environment.SpecialFolder.Windows))
        {
            Icon = vm.Services.IconPath is { } icon && File.Exists(icon) ? new WindowIcon(icon) : null,
        };

    /// <summary>S6.82b (E5 A): --quickedit-selftest drives the 快速編輯 window.</summary>
    internal static void QuickEditSelfTest(Window w, ShellViewModel vm, string resultPath)
    {
        if (w is LeafStem.UI.Workbench.QuickEditWindow quick && vm.Services.StemData is { } stem)
            LeafStem.UI.Workbench.QuickEditSelfTest.Start(quick, resultPath, LeafStem.UI.Workbench.WorkbenchStorage.HistoryIn(stem));
    }

    /// <summary>S6.82c (spec 7): --aimanager-selftest drives the small window and the AI task manager.</summary>
    internal void AiManagerSelfTest(string resultPath) => AiPrograms.AiManagerSelfTest.Start(this, _window!, _vm, resultPath);

    internal static void Dress(Window w)
    {
        if (w.Content is ShellView) return;
        string lang = UiFonts.Current;
        w.FontFamily = new FontFamily(UiFonts.For(lang));
        bool rtl = UiLanguages.IsRtl(lang);
        w.FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        if (rtl) foreach (var keep in KeepLeftToRight()) w.Styles.Add(keep);
    }

    private void ApplyDirection()
    {
        FlowDirection = UiLanguages.IsRtl(_vm.Language) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        FontFamily = new FontFamily(UiFonts.For(_vm.Language));
    }

    /// <summary>S6.78 (L1-L4 A): the interface languages translated far enough (<see cref="ListedShare"/>), by their own names only;
    /// 繁體中文 and English have their buttons above. Picking one saves it like the buttons above. (S6.58 listed all 55 with their shares.)</summary>
    private Control MoreLanguages()
    {
        var box = new ComboBox { Name = "LangPicker", MinWidth = 260, PlaceholderText = _vm.T("settings.language.pick") };
        AutomationProperties.SetName(box, _vm.T("settings.language.more"));
        foreach (var l in ListedLanguages())
        {
            string text = l.Native;
            // L2 A: every line from the left; a right-to-left name is still written its own way inside it
            var item = new ComboBoxItem { Content = text, Tag = l.Code, Name = "LangItem_" + l.Code, FlowDirection = FlowDirection.LeftToRight, HorizontalContentAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetName(item, text);
            box.Items.Add(item);
            if (_vm.LanguageChoice == l.Code) box.SelectedItem = item;
        }
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedItem is ComboBoxItem { Tag: string code } && code != _vm.LanguageChoice) _vm.SetLanguage(code);
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("140,*") };
        var label = Muted(_vm.T("settings.language.more"));
        label.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(label);
        Grid.SetColumn(box, 1);
        grid.Children.Add(box);
        return grid;
    }

    /// <summary>S6.78 (L4 A): a language with less of the interface than this is not listed (half the screen would be English).</summary>
    internal const double ListedShare = 0.8;

    /// <summary>S6.78 (L1, L3, L4 A): the languages <see cref="MoreLanguages"/> lists, in the order of <see cref="UiLanguages.All"/>. A language chosen
    /// before (from sync or an old setting) that is not listed stays in use; the picker then shows nothing chosen (codex678 #9).</summary>
    internal static IReadOnlyList<UiLanguage> ListedLanguages() =>
        [.. UiLanguages.All.Where(l => l.Code != ShellText.Zh && !l.Code.StartsWith("en", StringComparison.Ordinal) && LanguageShare(l.Code) >= ListedShare)];

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, double> Shares = new(StringComparer.Ordinal);

    /// <summary>S6.58: how much of the shell's and the notes centre's texts a language has (0–1).</summary>
    internal static double LanguageShare(string code) =>
        Shares.GetOrAdd(code, c => UiLanguages.Completion(c, ShellText.English, global::DuplexScanPDF.Notes.UI.NotesText.English));

    private static Control Choice(string? caption, string group, IReadOnlyList<(string Name, string Text, bool Checked, Action Pick)> options)
    {
        // a narrow window wraps the pills instead of cutting them off (Copilot R1 review)
        var row = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 4, LineSpacing = 4 };
        var segments = new Border { Child = row, CornerRadius = new CornerRadius(22), Padding = new Thickness(4), HorizontalAlignment = HorizontalAlignment.Left };
        segments[!Border.BackgroundProperty] = Res("NcBar");
        foreach (var o in options)
        {
            var radio = new RadioButton { Name = o.Name, GroupName = group, Content = o.Text, IsChecked = o.Checked, Template = LeafSegments.Template };
            radio.Classes.Add("segment");
            AutomationProperties.SetName(radio, (caption is null ? "" : caption + "：") + o.Text);
            var pick = o.Pick;
            radio.IsCheckedChanged += (_, _) => { if (radio.IsChecked == true) pick(); };
            row.Children.Add(radio);
        }
        LeafSegments.AddStyles(segments);
        if (caption is null) return segments;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("140,*") };
        var label = Muted(caption);
        label.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(label);
        Grid.SetColumn(segments, 1);
        grid.Children.Add(segments);
        return grid;
    }

    private static Control Row(string label, Control value)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("140,*") };
        g.Children.Add(Muted(label));
        Grid.SetColumn(value, 1);
        g.Children.Add(value);
        return g;
    }

    /// <summary>V1.0.1 (U5 A): a second window's 工作台 is running something (目前工作完成後更新 waits for it). Here, not in
    /// ShellView.Update.cs, so the files that know the 工作台 stay the ones T610 names.</summary>
    private bool BenchesBusy() => _benches.Any(b => b.Vm.Busy);

    /// <summary>V1.0.1 (U5 A): saves every 工作台 (this window's and the second windows') before updating; false when one could not
    /// be saved.</summary>
    private async Task<bool> SaveBenches()
    {
        foreach (var bench in new[] { _vm.Workbench }.Concat(_benches.Select(b => b.Vm)))
        {
            if (bench is { HasUnsaved: true } && (!await bench.SaveAll() || bench.HasUnsaved)) return false;
        }
        return true;
    }
}
