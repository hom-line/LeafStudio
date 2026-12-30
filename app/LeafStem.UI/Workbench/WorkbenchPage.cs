using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI.Design;

namespace LeafStem.UI.Workbench;

/// <summary>S6.61: the page 工作台: the open folder's files, tabs, the text of one file, its state. S6.62: also to write in.</summary>
public sealed partial class WorkbenchPage : UserControl
{
    public static class Names
    {
        public const string Page = "WorkbenchPage", Open = "WorkbenchOpen", OpenFolder = "WorkbenchOpenFolder", OpenFile = "WorkbenchOpenFile", CloseFolder = "WorkbenchCloseFolder",
            Recent = "WorkbenchRecent", ClearRecent = "WorkbenchClearRecent", Folder = "WorkbenchFolder", Message = "WorkbenchMessage", Welcome = "WorkbenchWelcome",
            WelcomeFolder = "WorkbenchWelcomeFolder", Quick = "WorkbenchQuickOpen", Find = "WorkbenchFindOpen", Preview = "WorkbenchPreview", PreviewText = "WorkbenchPreviewText",
            Tabs = "WorkbenchTabs", CloseTab = "WorkbenchCloseTab", Notice = "WorkbenchNotice", FolderOfFile = "WorkbenchFolderOfFile", Other = "WorkbenchOther",
            OpenOutside = "WorkbenchOpenOutside", Status = "WorkbenchStatus", Place = "WorkbenchPlace",
            Edit = "WorkbenchEdit", Save = "WorkbenchSave", History = "WorkbenchHistory", Resolve = "WorkbenchResolve", Pane = "WorkbenchPane_",
            GitNote = "WorkbenchGitNote", Hunk = "WorkbenchHunk", HunkRevert = "WorkbenchHunkRevert", HunkProblem = "WorkbenchHunkProblem",
            Problems = "WorkbenchProblems", LspNote = "WorkbenchLspNote", ProblemHere = "WorkbenchProblemHere",          // S6.75
            PythonNote = "WorkbenchPythonNote",          // S6.76
            HexToggle = "WorkbenchHexToggle",          // S6.80
            AiButton = "WorkbenchAiButton";          // S6.83b
    }

    /// <summary>A longer Markdown file is shown as text only.</summary>
    public const int PreviewLimit = 300_000;

    private readonly WorkbenchViewModel _vm;
    private readonly UiPrefs? _prefs;
    private readonly bool _english;
    private readonly TextBlock _gitNote;
    private readonly GitPane _git;
    private readonly TestPane _testsPane;
    private readonly TextBlock _folder, _message, _place, _language, _encoding, _size, _notice, _otherText, _unsaved;
    private readonly LeafButton _quickButton, _findButton, _preview, _folderOfFile, _outside, _edit, _save, _historyButton, _resolve;
    private readonly LeafPill _mode;
    private readonly AskPanel _ask;
    private readonly VersionsPanel _versions;
    private readonly ProposalsPanel _proposals;          // S6.83b
    private readonly LeafButton _aiButton;
    private readonly Grid _under;
    private IInputElement? _beforeAsk;
    private readonly Control _welcome, _other, _status, _noticeRow;
    private readonly Grid _main;
    private readonly ListBox _tabs;
    private readonly ContentControl _previewHost;
    private readonly ScrollViewer _previewScroll;
    private readonly CodeView _code;
    private readonly NotebookView _notebook;          // S6.79
    private readonly FileViewerView _viewer;          // S6.80
    private readonly LeafButton _hexToggle;
    private readonly FindBar _find;
    private readonly QuickOpenPanel _quick;
    private readonly TerminalPanel _terminal;          // S6.72
    private readonly PythonPanel _python;          // S6.76
    private readonly Panel _bottom;
    private readonly GridSplitter _terminalSplit;
    private readonly RowDefinition _terminalRow = new(new GridLength(220)) { MinHeight = 90 };
    private readonly TreePane _tree;
    private readonly OutlinePane _outline;
    private readonly SearchPane _search;
    private readonly DockPanel _side;
    private readonly Dictionary<WorkbenchPane, RadioButton> _paneTabs = [];
    private (DocumentTab Tab, string Text)? _previewed;
    private bool _syncing;
    private Window? _window;

    public WorkbenchPage(WorkbenchViewModel vm, UiPrefs? prefs, bool english)
    {
        (_vm, _prefs, _english) = (vm, prefs, english);
        Name = Names.Page;
        // here, not in the program: the program's start does not read the editor's styles
        Styles.Add(new StyleInclude(new Uri("avares://LeafStem.UI/")) { Source = new Uri("avares://AvaloniaEdit/Themes/Fluent/AvaloniaEdit.xaml") });
        var t = vm.T;
        var open = Button(Names.Open, "workbench.open", "open", LeafButtonKind.Secondary, null);
        open.Flyout = OpenMenu();
        _folder = Text(Names.Folder, "Text");
        _folder.FlowDirection = FlowDirection.LeftToRight;
        _folder.TextTrimming = TextTrimming.PrefixCharacterEllipsis;
        _quickButton = Button(Names.Quick, "workbench.quick", "file", LeafButtonKind.Icon, OpenQuick);
        ToolTip.SetTip(_quickButton, t("workbench.quick") + " (Ctrl+P)");
        _findButton = Button(Names.Find, "workbench.find", "search", LeafButtonKind.Icon, OpenFind);
        ToolTip.SetTip(_findButton, t("workbench.find") + " (Ctrl+F)");
        _hexToggle = Button(Names.HexToggle, "workbench.hex.on", "file", LeafButtonKind.Secondary, () => { if (_vm.Active is { } tab) _vm.SetHex(tab, !tab.Hex); });
        _preview = Button(Names.Preview, "workbench.preview", "file-text", LeafButtonKind.Secondary, () => { if (_vm.Active is { } tab) TogglePreview(tab); });
        _mode = new LeafPill(t("workbench.readonly"), PillKind.Status) { VerticalAlignment = VerticalAlignment.Center };
        _edit = Button(Names.Edit, "workbench.edit", "edit", LeafButtonKind.Secondary, ToggleEdit);
        ToolTip.SetTip(_edit, t("workbench.edit.tip") + " (Ctrl+E)");
        _save = Button(Names.Save, "workbench.save", "save", LeafButtonKind.Icon, SaveActive);
        ToolTip.SetTip(_save, t("workbench.save") + " (Ctrl+S)");
        _historyButton = Button(Names.History, "workbench.history", "history", LeafButtonKind.Icon, OpenHistory);
        // S6.83b: AI 提案, only while one waits
        _aiButton = Button(Names.AiButton, "workbench.ai.title", "edit", LeafButtonKind.Secondary, () => _vm.ShowProposals(!_vm.ShowingProposals));
        _aiButton.IsVisible = false;
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _aiButton, _hexToggle, _preview, _findButton, _quickButton, _historyButton, _save, _edit, _mode } };
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12, Margin = new Thickness(12, 6), Children = { open, _folder, right } };
        Grid.SetColumn(_folder, 1);
        Grid.SetColumn(right, 2);
        _message = Text(Names.Message, "Warn");
        _message.TextWrapping = TextWrapping.Wrap;
        _message.Margin = new Thickness(16, 0, 16, 6);
        AutomationProperties.SetLiveSetting(_message, AutomationLiveSetting.Polite);

        _code = new CodeView(t);
        _code.HunksFor = HunksFor;          // S6.73
        _code.GitMarks.Chosen += (hunk, place) => ShowHunk(_code, hunk, place);
        _find = new FindBar(t, _code, prefs, english) { CanReplace = () => _vm.Active is { Editing: true, Preview: false } && _vm.Comparing is null };
        _ask = new AskPanel(vm, prefs, english);
        _versions = new VersionsPanel(vm, prefs, english);
        _proposals = new ProposalsPanel(vm, prefs, english);
        _quick = new QuickOpenPanel(vm);
        _terminal = new TerminalPanel(t, vm, prefs, english);
        _terminal.Chosen += link => _ = GoTo(link);
        _terminal.Closing += () => { _vm.ShowTerminal(false); if (_code.IsEffectivelyVisible) _code.FocusText(); };
        _python = new PythonPanel(t, vm, prefs, english);          // S6.76
        _python.Chosen += link => _ = GoTo(link);
        _python.Closing += () => { _vm.ShowTerminal(false); if (_code.IsEffectivelyVisible) _code.FocusText(); };
        _python.Choose += () => _ = ChoosePython();
        _bottom = new Panel { Children = { _terminal, _python } };
        _tree = new TreePane(vm, prefs, english);
        _outline = new OutlinePane(t);
        _outline.Chosen += GoTo;
        _search = new SearchPane(vm, prefs, english);
        _search.Chosen += hit => _ = GoTo(hit);
        _git = new GitPane(vm, prefs, english);          // S6.73
        _git.Chosen += change => _ = CompareHead(change);
        _testsPane = new TestPane(vm, prefs, english);          // S6.74
        _testsPane.Chosen += test => _ = GoToTest(test);
        _testsPane.Place += link => _ = GoTo(link);
        _code.TestsFor = TestsFor;
        _code.TestMarks.Chosen += test => _ = RunMarked(test);
        _code.Editor.TextChanged += (_, _) => TypedTests(_code);
        foreach (var (pane, key) in new[] { (WorkbenchPane.Files, "workbench.pane.files"), (WorkbenchPane.Outline, "workbench.outline"), (WorkbenchPane.Search, "workbench.pane.search"), (WorkbenchPane.Git, "workbench.pane.git"), (WorkbenchPane.Tests, "workbench.pane.tests") })
        {
            var tab = new RadioButton { Name = Names.Pane + pane, Content = t(key) };
            tab.IsCheckedChanged += (_, _) => { if (!_syncing && tab.IsChecked == true) ShowPane(pane); };
            _paneTabs.Add(pane, tab);
        }
        ToolTip.SetTip(_paneTabs[WorkbenchPane.Outline], t("workbench.outline") + " (Alt+7)");
        ToolTip.SetTip(_paneTabs[WorkbenchPane.Search], t("workbench.search") + " (Ctrl+Shift+F)");
        ToolTip.SetTip(_paneTabs[WorkbenchPane.Git], t("workbench.git") + " (Ctrl+Shift+G)");
        ToolTip.SetTip(_paneTabs[WorkbenchPane.Tests], t("workbench.tests") + " (Alt+8)");
        var panes = LeafSegments.Group([.. _paneTabs.Values]);
        panes.Margin = new Thickness(8, 4);
        DockPanel.SetDock(panes, Dock.Top);
        _side = new DockPanel { Children = { panes, new Panel { Children = { _tree, _outline, _search, _git, _testsPane } } } };
        _tabs = new ListBox { Name = Names.Tabs, Background = Brushes.Transparent, ItemsPanel = new FuncTemplate<Panel?>(() => new StackPanel { Orientation = Orientation.Horizontal }) };
        ScrollViewer.SetHorizontalScrollBarVisibility(_tabs, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(_tabs, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(_tabs, t("workbench.tabs"));
        _tabs.SelectionChanged += (_, _) =>
        {
            // after the list has finished choosing: choosing rebuilds the tabs, and rebuilding them inside its own
            // SelectionChanged crashed Leaf (S6.81 manual check, a tab clicked with the mouse)
            if (!_syncing && (_tabs.SelectedItem as ListBoxItem)?.Tag is DocumentTab tab)
                Dispatcher.UIThread.Post(() => { if (_vm.Tabs.Contains(tab)) _vm.Select(tab); });
        };
        _notice = Text(Names.Notice, "Text");
        _notice.TextWrapping = TextWrapping.Wrap;
        _folderOfFile = Button(Names.FolderOfFile, "workbench.folderof", "open", LeafButtonKind.Secondary, () => { if (_vm.Active is { } tab) _ = OpenFolderOf(tab); });
        _resolve = Button(Names.Resolve, "workbench.conflict.button", "warning", LeafButtonKind.Secondary, () => { if (_vm.Active is { } tab) _ = _vm.Resolve(tab); });
        _noticeRow = new WrapPanel { ItemSpacing = 12, LineSpacing = 4, Margin = new Thickness(12, 4), Children = { _notice, _folderOfFile, _resolve } };
        _otherText = Text("", "Text");
        _otherText.TextWrapping = TextWrapping.Wrap;
        _otherText.TextAlignment = TextAlignment.Center;
        _outside = Button(Names.OpenOutside, "workbench.outside", "export", LeafButtonKind.Secondary, OpenOutside);
        _outside.HorizontalAlignment = HorizontalAlignment.Center;
        _other = new StackPanel { Name = Names.Other, Spacing = 12, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24), Children = { _otherText, _outside } };
        _previewHost = new ContentControl { Name = Names.PreviewText };
        _previewScroll = new ScrollViewer { Content = _previewHost };
        _notebook = new NotebookView(t, vm, prefs, english) { IsVisible = false };
        _notebook.Choose += () => _ = ChoosePython();
        _viewer = new FileViewerView(t, vm, prefs, english) { IsVisible = false };
        _viewer.Fell += ShowHexButton;
        var body = new Panel { Children = { _code, _notebook, _viewer, _previewScroll, _other, _versions, _proposals } };
        var pair = Pair(body);
        var files = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*"), Children = { _tabs, _noticeRow, _find, pair } };
        Grid.SetRow(_noticeRow, 1);
        Grid.SetRow(_find, 2);
        Grid.SetRow(pair, 3);
        var split = new GridSplitter { Width = 5, Background = Brushes.Transparent, ResizeDirection = GridResizeDirection.Columns };
        AutomationProperties.SetName(split, t("workbench.split"));
        _main = new Grid { ColumnDefinitions = new ColumnDefinitions("260,Auto,*"), Children = { _side, split, files } };
        _main.ColumnDefinitions[2].MinWidth = 160;
        Grid.SetColumn(split, 1);
        Grid.SetColumn(files, 2);

        _place = Text(Names.Place, "Muted");
        _gitNote = Text(Names.GitNote, "Muted");          // S6.73
        _gitNote.IsVisible = false;
        _unsaved = Text("", "Warn");
        (_language, _encoding, _size) = (Text("", "Muted"), Text("", "Muted"), Text("", "Muted"));
        (_encoding.FlowDirection, _size.FlowDirection) = (FlowDirection.LeftToRight, FlowDirection.LeftToRight);
        // S6.73: the Git note is beside the file's own facts, not among them
        DockPanel.SetDock(_gitNote, Dock.Right);
        _gitNote.Margin = new Thickness(20, 0, 0, 0);
        MakeLsp();          // S6.75
        MakePythonNote();          // S6.76
        var facts = new Border { Name = Names.Status, Child = new WrapPanel { ItemSpacing = 20, Children = { _place, _problemCount, _problemHere, _language, _encoding, _size, _lspNote } } };
        var status = new Border { Padding = new Thickness(12, 4), Child = new DockPanel { Children = { _gitNote, _pyNote, facts } } };
        status[!Border.BackgroundProperty] = Leaf.Res("Bar");
        _status = status;
        _welcome = Welcome();
        var content = new Panel { Children = { _main, _welcome, _quick } };
        // S6.72: the 終端機 under the files, its height dragged by the line above it
        _terminalSplit = new GridSplitter { Height = 5, Background = Brushes.Transparent, ResizeDirection = GridResizeDirection.Rows };
        AutomationProperties.SetName(_terminalSplit, t("workbench.terminal"));
        var all = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto"), Children = { bar, _message, content, _terminalSplit, _bottom, _status } };
        all.RowDefinitions.Insert(3, new RowDefinition(GridLength.Auto));
        all.RowDefinitions.Insert(4, _terminalRow);
        all.RowDefinitions[2].MinHeight = 120;
        Grid.SetRow(_message, 1);
        Grid.SetRow(content, 2);
        Grid.SetRow(_terminalSplit, 3);
        Grid.SetRow(_bottom, 4);
        Grid.SetRow(_status, 5);
        _under = all;
        Content = new Panel { Children = { all, _ask } };

        _code.CaretMoved += ShowPlace;
        _code.CaretMoved += () => _outline.Follow(_code.Line);
        _quick.Opened += () => { if (_code.IsEffectivelyVisible) _code.FocusText(); };
        _looking.Tick += (_, _) => { if (_window is { IsActive: true }) _ = _vm.CheckUnwatched(); };
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
    }

    private readonly Avalonia.Threading.DispatcherTimer _looking = new() { Interval = TimeSpan.FromSeconds(3) };

    /// <summary>S6.63: a question comes; what lies over the page must go.</summary>
    public event Action? Asks;
    internal CodeView Code => _code;
    internal NotebookView Notebook => _notebook;
    internal FileViewerView Viewer => _viewer;
    internal LeafButton HexToggle => _hexToggle;

    /// <summary>預覽 of Markdown; for a notebook (S6.79) its text or its cells.</summary>
    internal void TogglePreview(DocumentTab tab)
    {
        if (WorkbenchViewModel.IsNotebook(tab)) _vm.SetRaw(tab, !tab.Raw);
        else _vm.SetPreview(tab, !tab.Preview);
    }
    internal FindBar Find => _find;
    internal QuickOpenPanel Quick => _quick;
    internal TreePane Tree => _tree;
    internal VersionsPanel Versions => _versions;
    internal ProposalsPanel AiPanel => _proposals;
    internal OutlinePane OutlineOf => _outline;
    internal SearchPane SearchOf => _search;
    internal TerminalPanel TerminalOf => _terminal;
    internal PythonPanel PythonOf => _python;
    internal GitPane GitOf => _git;
    internal TestPane TestsOf => _testsPane;

    private void OnPaneAsked(WorkbenchPane pane) => ShowPane(pane);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _vm.Changed += OnChanged;
        _vm.PaneAsked += OnPaneAsked;          // S6.LH5
        _vm.PythonChanged += ShowTerminal;          // S6.76: 終端機 or Python
        _vm.PythonChanged += ShowPythonNote;
        ShowPythonNote();
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is not null) _window.Activated += OnActivated;
        _looking.Start();
        ShowMessage();
        ShowFolder();
        ShowTabs();
        ShowDocument();
        ShowColumns();
        ShowSide();
        ShowAsk();
        ShowTerminal();
        _versions.Show(_vm.Comparing);
        _vm.LookAtProposals();          // S6.83b: also what was proposed while the page was away
        ShowProposals();
        _ = _vm.CheckFiles();
        _ = _vm.OfferRecovery();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_vm is { Leaving: true, Asking: { } closing }) closing.Answer(closing.Choices.Count - 1);          // gone to another page: the window stays
        _vm.Changed -= OnChanged;
        _vm.PaneAsked -= OnPaneAsked;
        _vm.PythonChanged -= ShowTerminal;
        _vm.PythonChanged -= ShowPythonNote;
        _pyClock?.Stop();
        _looking.Stop();
        if (_window is not null) _window.Activated -= OnActivated;
        _window = null;
        _quick.Close(back: false);
        base.OnDetachedFromVisualTree(e);
    }

    private void OnActivated(object? sender, EventArgs e) => _ = _vm.CheckFiles();

    private LeafButton Button(string name, string key, string glyph, LeafButtonKind kind, Action? click)
    {
        var b = new LeafButton(kind, _vm.T(key), glyph, _prefs, _english) { Name = name };
        if (click is not null) b.Click += (_, _) => click();
        return b;
    }

    private static TextBlock Text(string name, string colour)
    {
        var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
        if (name.Length > 0) text.Name = name;
        text[!TextBlock.ForegroundProperty] = Leaf.Res(colour);
        return text;
    }

    private StackPanel Welcome()
    {
        var title = new TextBlock { Text = _vm.T("workbench.welcome"), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Title) };
        var about = Text("", "Muted");
        about.Text = _vm.T("workbench.about");
        about.TextWrapping = TextWrapping.Wrap;
        var open = Button(Names.WelcomeFolder, "workbench.open.folder", "open", LeafButtonKind.Primary, () => _ = PickFolder());
        open.HorizontalAlignment = HorizontalAlignment.Left;
        return new StackPanel { Name = Names.Welcome, Spacing = 14, MaxWidth = 560, Margin = new Thickness(24), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Children = { title, about, open } };
    }

    // ------------------------------------------------------------------ opening
    private LeafMenuFlyout OpenMenu()
    {
        var menu = new LeafMenuFlyout();
        MenuItem Item(string name, string text, Action click)
        {
            var item = new MenuItem { Name = name, Header = new TextBlock { Text = text } };          // a TextBlock: "_" in a name is no shortcut
            AutomationProperties.SetName(item, text);
            item.Click += (_, _) => click();
            menu.Items.Add(item);
            return item;
        }
        void Fill()
        {
            menu.Items.Clear();
            Item(Names.OpenFolder, _vm.T("workbench.open.folder"), () => _ = PickFolder());
            Item(Names.OpenFile, _vm.T("workbench.open.file"), () => _ = PickFile());
            if (_vm.Root is not null) Item(Names.CloseFolder, _vm.T("workbench.close.folder"), () => _ = _vm.CloseFolder());
            if (_vm.Settings.Recent.Count == 0) return;
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = new TextBlock { Text = _vm.T("workbench.recent") }, IsEnabled = false });
            for (int i = 0; i < _vm.Settings.Recent.Count; i++)
            {
                string folder = _vm.Settings.Recent[i];
                var item = Item(Names.Recent + i.ToString(CultureInfo.InvariantCulture), folder, () => _ = _vm.OpenFolder(folder));
                ((TextBlock)item.Header!).FlowDirection = FlowDirection.LeftToRight;
            }
            menu.Items.Add(new Separator());
            Item(Names.ClearRecent, _vm.T("workbench.recent.clear"), () => _vm.Settings.ClearRecent());
        }
        menu.Opening += (_, _) => Fill();
        Fill();
        return menu;
    }

    private async Task PickFolder()
    {
        string? folder = _vm.Services.PickFolder is { } pick ? await pick() : TopLevel.GetTopLevel(this)?.StorageProvider is { CanPickFolder: true } system
            ? (await system.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = _vm.T("workbench.open.folder") })).FirstOrDefault()?.TryGetLocalPath() : null;
        if (folder is not null) await _vm.OpenFolder(folder);
    }

    private async Task PickFile()
    {
        string? file = _vm.Services.PickFile is { } pick ? await pick() : TopLevel.GetTopLevel(this)?.StorageProvider is { CanOpen: true } system
            ? (await system.OpenFilePickerAsync(new FilePickerOpenOptions { Title = _vm.T("workbench.open.file") })).FirstOrDefault()?.TryGetLocalPath() : null;
        if (file is not null) await _vm.OpenFile(file);
    }

    private async Task OpenFolderOf(DocumentTab tab)
    {
        if (Path.GetDirectoryName(tab.FullPath) is { } folder) await _vm.OpenFolder(folder);
    }

    private void OpenOutside()
    {
        if (_vm.Active is not { } tab) return;
        string path = _vm.Services.OpensSafely(tab.FullPath) ? tab.FullPath : Path.GetDirectoryName(tab.FullPath)!;
        try { _vm.Services.OpenInSystem(path); }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException) { _vm.Say(_vm.T("workbench.outside.failed")); }
    }

    /// <summary>Ctrl+P, also from the other pages.</summary>
    public void OpenQuick()
    {
        if (_vm.Asking is not null) return;
        if (_vm.Root is null) _vm.Say(_vm.T("workbench.quick.nofolder"));
        else _quick.Open();
    }

    private void OpenFind() => OpenFind(replace: false);

    private void OpenFind(bool replace)
    {
        if (_vm.Active is not { Document: not null, Hex: false } tab || _vm.Comparing is not null) return;
        if (tab.Preview) _vm.SetPreview(tab, false);
        if (replace && !tab.Editing) _vm.Say(_vm.T("workbench.replace.readonly"));
        _find.Open(replace);
    }

    private void ToggleEdit()
    {
        if (_vm.Active is { Hex: false } tab) _ = Toggle(tab);          // S6.80: not while it is shown as bytes
        async Task Toggle(DocumentTab one)
        {
            await _vm.SetEditing(one, !one.Editing);
            if (one.Editing && ReferenceEquals(one, _vm.Active) && _code.IsEffectivelyVisible) _code.FocusText();
        }
    }

    private void SaveActive()
    {
        if (_vm.Active is { Dirty: true } tab) _ = _vm.Save(tab);
    }

    private void OpenHistory()
    {
        if (_vm.Active is { Document: not null } tab) _vm.Compare(_vm.Comparing is { History: true } ? null : new WorkbenchCompare(tab, "", "", History: true));
    }

    private void StepTab(int by)
    {
        if (_vm.Active is not { } tab || _vm.Tabs.Count < 2) return;
        int at = _vm.Tabs.TakeWhile(x => !ReferenceEquals(x, tab)).Count();
        _vm.Select(_vm.Tabs[(at + by + _vm.Tabs.Count) % _vm.Tabs.Count]);
    }
}
