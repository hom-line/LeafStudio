using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Records;
using DuplexScanPDF.Shell.UI.Workspace;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>A heading row in 快速存取's start view.</summary>
public sealed record ExplorerHeading(string Key, string Text);

/// <summary>One row of the large-icon view: the cards side by side (the rows are virtualized, E8 A).</summary>
public sealed record ExplorerIconRow(int Index, IReadOnlyList<ExplorerItem> Items);

/// <summary>Shows the end of what is in it when there is no room for all: the folder that is open, not the drive.</summary>
internal sealed class TailPanel : Panel
{
    public TailPanel() => ClipToBounds = true;

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = 0, height = 0;
        foreach (var c in Children)
        {
            c.Measure(new Size(double.PositiveInfinity, availableSize.Height));
            width = Math.Max(width, c.DesiredSize.Width);
            height = Math.Max(height, c.DesiredSize.Height);
        }
        return new Size(Math.Min(width, availableSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var c in Children)
            c.Arrange(new Rect(Math.Min(0, finalSize.Width - c.DesiredSize.Width), 0, Math.Max(finalSize.Width, c.DesiredSize.Width), finalSize.Height));
        return finalSize;
    }
}

/// <summary>S6.21 (E1-E9 A): the 檔案總管 page, laid out like Windows 10's File Explorer in the Leaf look. Top:
/// 返回／往前／上一層／重新整理, the breadcrumb address bar (each part opens; ▸ lists the folders beside it; a click in
/// the empty part makes it a path to type) and the search box. Left: 快速存取, 常用資料夾, 專案, 本機 (S6.28, P2 A). Middle: the list
/// (詳細資料 or 大圖示). Right: the preview pane. Bottom: the status bar and the floating action rail, which shows only
/// the actions that work now; a folder that cannot be changed says so there, with 「允許在這裡修改…」. No ribbon.
/// S6.28 (P3 A): with a view model of the project view it is the 檔案 tab of the 專案 page, which places
/// <see cref="NavPane"/>, <see cref="PreviewBody"/>, <see cref="Questions"/> and <see cref="Rail"/> itself.</summary>
public sealed partial class ExplorerPage : UserControl
{
    public static class Names
    {
        public const string Page = "ExplorerPage";
        public const string Back = "Explorer_Back", Forward = "Explorer_Forward", Up = "Explorer_Up", Refresh = "Explorer_Refresh";
        public const string Address = "Explorer_Address", Crumbs = "Explorer_Crumbs", AddressBox = "Explorer_AddressBox";
        public const string SearchBox = "Explorer_Search", SearchProject = "Explorer_SearchProject", Hits = "Explorer_Hits";
        public const string Nav = "Explorer_Nav", Quick = "Explorer_Quick", Recording = "Explorer_Recording", ClearHistory = "Explorer_ClearHistory";
        public const string List = "Explorer_List", Header = "Explorer_Header", Icons = "Explorer_Icons", HomeList = "Explorer_Home";
        public const string ViewDetails = "Explorer_ViewDetails", ViewIcons = "Explorer_ViewIcons", ShowHidden = "Explorer_ShowHidden", PreviewToggle = "Explorer_PreviewToggle";
        public const string Preview = "Explorer_Preview", PreviewInfo = "Explorer_PreviewInfo", PreviewImage = "Explorer_PreviewImage", PreviewText = "Explorer_PreviewText";
        public const string Status = "Explorer_Status", Working = "Explorer_Working", Message = "Explorer_Message", Rail = "Explorer_Rail", ReadOnly = "Explorer_ReadOnly";
        public const string AskPanel = "Explorer_AskPanel", RenameBox = "Explorer_RenameBox", Commands = "Explorer_Commands", DragHint = "Explorer_DragHint";
        public const string Marquee = "Explorer_Marquee", Toast = "Explorer_Toast";          // S6.83g
        // S6.83h: the 詳細資料窗格 (H2 A), 全選 (H3 A), the left pane's ▸ and 顯示更多 (H6 A)
        public const string Details = "Explorer_Details", DetailsText = "Explorer_DetailsText", DetailsImage = "Explorer_DetailsImage", CheckAll = "Explorer_CheckAll";
        public static string Check(ExplorerItem item) => "Explorer_Check_" + item.Name;
        public static string Expand(string row) => row + "_Expand";
        public static string More(string row) => row + "_More";
        public const string SourceProject = "Explorer_SourceProject", SourceFolder = "Explorer_SourceFolder";
        public const string OpenProject = "Explorer_OpenProject", NewProject = "Explorer_NewProject", ShowArchived = "Explorer_ShowArchived";
        // the headings of the left pane; their state is kept under these names
        public const string NavQuick = "ExplorerNavQuick", NavFrequent = "ExplorerNavFrequent", NavProjects = "ExplorerNavProjects", NavPc = "ExplorerNavPc";
        public const string Menu = "Explorer_Menu", MenuBar = "Explorer_MenuBar";          // S6.83e
        public static string MenuItem(string key) => "Explorer_Menu_" + key;
        public static string Filter(ExplorerFilter f) => "Explorer_Filter_" + f;
        public static string Action(string key) => "Explorer_Act_" + key;
        public static string Sort(string by) => "Explorer_Sort_" + by;
        public static string NavRow(string section, int i) => "Explorer_Nav_" + section + "_" + i.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>The left pane is as wide in both views, so that it stays in place.</summary>
    public const double NavWidth = 240;

    public const double MinFilesHeight = 400;

    public const double CardWidth = 116, CardHeight = 136, CardGap = 8;

    private readonly ExplorerViewModel _vm;
    private readonly UiPrefs? _prefs;
    private readonly bool _english;
    private readonly Func<ThumbnailCache?> _thumbnails;
    private readonly LeafButton _back, _forward, _up, _refresh;
    private readonly Border _address;
    private readonly StackPanel _crumbs;
    private readonly TextBox _addressBox, _search, _renameBox;
    private readonly LeafButton _searchProject;
    private readonly ListBox _hits;
    private readonly StackPanel _nav;
    private readonly ListBox _list, _icons, _home;
    private readonly Grid _header;
    private readonly Panel _center;
    private readonly Border _previewPane;
    private readonly TextBlock _previewInfo, _previewText, _status, _message;
    private readonly BusyMark _working;
    private readonly Image _previewImage;
    private readonly Dictionary<ExplorerFilter, RadioButton> _filters = new();
    private readonly RadioButton _viewDetails, _viewIcons;
    private readonly CheckBox _showHidden;
    private readonly CheckBox _checkAll;          // S6.83h (H3 A)
    private readonly Border _detailsPane;          // S6.83h (H2 A)
    private readonly LeafButton _previewToggle;
    private readonly Border _rail;
    private readonly WrapPanel _railItems;
    private readonly Border _commands;          // S6.83f (Q7 A): the 檔案總管's own page
    private readonly StackPanel _commandItems;
    private readonly StackPanel _commandNotes;
    private readonly StackPanel _ask;
    private readonly Grid _main;
    private readonly Panel _openProject;
    private readonly Control? _projectSection;
    private bool _syncing, _editingAddress;
    private string _searchShown = "";
    private int _iconColumns = 4;
    private string? _shownFolder = "\0";
    private int _shownItemsVersion = -1;
    private IReadOnlyList<ExplorerItem>? _shownItems;
    private string? _railState;
    private string? _askState;
    private readonly Queue<(Image Image, ExplorerItem Item)> _thumbQueue = new();
    private int _thumbRunning;
    // dragging items onto a folder (E4 A): pressed on a row, moved far enough, released over a folder
    private (Point Start, IReadOnlyList<ExplorerItem> Items)? _press;
    private bool _dragging;

    public ExplorerPage(ExplorerViewModel vm, UiPrefs? prefs = null, bool english = false, Func<ThumbnailCache?>? thumbnails = null, Control? projectSection = null)
    {
        _vm = vm;
        _projectSection = projectSection;
        _prefs = prefs;
        _english = english;
        _thumbnails = thumbnails ?? (() => null);
        Name = Names.Page;
        Focusable = true;

        // ---- top: back, forward, up, refresh, the address bar, search
        _back = Icon(Names.Back, "explorer.back", "back", () => vm.Back());
        _forward = Icon(Names.Forward, "explorer.forward", "page-next", () => vm.Forward());
        _up = Icon(Names.Up, "explorer.up", "up", () => vm.Up());
        _refresh = Icon(Names.Refresh, "explorer.refresh", "rescan", () => vm.Refresh());
        _crumbs = new StackPanel { Name = Names.Crumbs, Orientation = Orientation.Horizontal, Spacing = 0, VerticalAlignment = VerticalAlignment.Center };
        _addressBox = new TextBox { Name = Names.AddressBox, IsVisible = false, MaxLength = 1024, VerticalAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(0) };
        AutomationProperties.SetName(_addressBox, T("explorer.address"));
        _addressBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { string text = _addressBox.Text ?? ""; EndAddress(); _ = vm.Go(text); e.Handled = true; }
            else if (e.Key == Key.Escape) { EndAddress(); e.Handled = true; }
        };
        _addressBox.LostFocus += (_, _) => EndAddress();
        var addressGrid = new Grid();
        addressGrid.Children.Add(new TailPanel { Children = { _crumbs } });
        addressGrid.Children.Add(_addressBox);
        _address = new Border
        {
            Name = Names.Address, Child = addressGrid, MinHeight = LeafMetrics.MinTarget, Padding = new Thickness(8, 0),
            CornerRadius = new CornerRadius(LeafMetrics.ButtonRadius), BorderThickness = new Thickness(1), Cursor = new Cursor(StandardCursorType.Ibeam),
        };
        _address[!Border.BackgroundProperty] = Leaf.Res("Card");
        _address[!Border.BorderBrushProperty] = Leaf.Res("Border");
        AutomationProperties.SetName(_address, T("explorer.address"));
        _address.PointerPressed += (_, e) => { if (ReferenceEquals(e.Source, _address) || ReferenceEquals(e.Source, addressGrid) || ReferenceEquals(e.Source, _crumbs)) StartAddress(); };
        _search = new TextBox { Name = Names.SearchBox, PlaceholderText = T("explorer.search"), MaxLength = 200, MinWidth = 200, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(_search, T("explorer.search"));
        _search.TextChanged += (_, _) => { if (!_syncing) { _searchShown = _search.Text ?? ""; vm.SetSearch(_searchShown); } };
        _search.KeyDown += (_, e) => { if (e.Key == Key.Enter && vm.CanSearchProject) { _ = vm.SearchProject(); e.Handled = true; } };
        _searchProject = Btn(Names.SearchProject, "explorer.search.project", LeafButtonKind.Secondary, () => vm.SearchProject());
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,Auto,*,Auto,Auto"), ColumnSpacing = 6 };
        Place(top, 0, _back); Place(top, 1, _forward); Place(top, 2, _up); Place(top, 3, _refresh); Place(top, 4, _address); Place(top, 5, _search); Place(top, 6, _searchProject);
        if (vm.InProject)
        {
            // no room beside the address (a small window): the search box goes below it
            top.RowDefinitions = new RowDefinitions("Auto,Auto");
            top.SizeChanged += (_, e) =>
            {
                bool below = e.NewSize.Width < 560;
                if (Grid.GetRow(_search) == (below ? 1 : 0)) return;
                Grid.SetRow(_search, below ? 1 : 0);
                Grid.SetRow(_searchProject, below ? 1 : 0);
                Grid.SetColumn(_search, below ? 0 : 5);
                Grid.SetColumnSpan(_search, below ? 5 : 1);
                Grid.SetColumn(_searchProject, below ? 5 : 6);
                _search.Margin = new Thickness(0, below ? 6 : 0, 0, 0);
            };
        }

        // ---- the second row: filter chips, the two views, hidden items, the preview pane
        var chips = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
        foreach (var f in Enum.GetValues<ExplorerFilter>())
        {
            var chip = new RadioButton { Name = Names.Filter(f), GroupName = "ExplorerFilter", Content = T("explorer.filter." + f.ToString().ToLowerInvariant()), IsChecked = f == ExplorerFilter.All };
            var filter = f;
            chip.IsCheckedChanged += (_, _) => { if (!_syncing && chip.IsChecked == true) vm.SetFilter(filter); };
            _filters[f] = chip;
            chips.Children.Add(chip);
        }
        _viewDetails = new RadioButton { Name = Names.ViewDetails, GroupName = "ExplorerView", Content = T("explorer.view.details"), IsChecked = true };
        _viewIcons = new RadioButton { Name = Names.ViewIcons, GroupName = "ExplorerView", Content = T("explorer.view.icons") };
        _viewDetails.IsCheckedChanged += (_, _) => { if (!_syncing && _viewDetails.IsChecked == true) vm.SetViewMode("details"); };
        _viewIcons.IsCheckedChanged += (_, _) => { if (!_syncing && _viewIcons.IsChecked == true) vm.SetViewMode("icons"); };
        _showHidden = RecordsUi.Check(Names.ShowHidden, T("explorer.show_hidden"));
        _showHidden.IsCheckedChanged += (_, _) => { if (!_syncing) _ = vm.SetShowHidden(_showHidden.IsChecked == true); };
        _previewToggle = Btn(Names.PreviewToggle, "explorer.preview.toggle", LeafButtonKind.Secondary, () => { vm.TogglePreview(); return Task.CompletedTask; });
        // S6.83h (H1 A): in the files view these are in 檢視 ▾ and 檢視選項 ▾ of the command bar; the 專案 page has no command bar
        Panel viewRow = vm.InProject ? RecordsUi.Wrap(_viewDetails, _viewIcons, _showHidden) : new Panel();
        // between the tree and the details there is not much room: the two groups one below the other when needed
        Panel second = vm.InProject ? new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 12, LineSpacing = 4 } : new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        _previewToggle.IsVisible = !vm.InProject;
        _openProject = new Panel { HorizontalAlignment = HorizontalAlignment.Left };
        Grid.SetColumn(viewRow, 1);
        second.Children.Add(chips);
        second.Children.Add(viewRow);

        // ---- left: 快速存取, 常用資料夾, 專案, 本機
        _nav = new StackPanel { Name = Names.Nav, Spacing = 2, Margin = new Thickness(0, 0, 6, 0) };
        var navScroll = new ScrollViewer { Content = _nav, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        NavPane = Card(navScroll, padding: 6);

        // ---- middle: the list in its two views (and the start view)
        _header = new Grid { Name = Names.Header, ColumnDefinitions = Columns(), Margin = new Thickness(8, 0, 8, 2) };
        _checkAll = new CheckBox { Name = Names.CheckAll, IsVisible = false, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(_checkAll, T("explorer.check.all"));
        ToolTip.SetTip(_checkAll, T("explorer.check.all"));
        _checkAll.Click += (_, _) => { if (_vm.Selected.Count == _vm.Items.Count && _vm.Items.Count > 0) _vm.Select([]); else _vm.SelectAll(); };
        Place(_header, 0, new StackPanel { Orientation = Orientation.Horizontal, Children = { _checkAll, SortButton("name", "explorer.col.name") } });
        Place(_header, 1, SortButton("date", "explorer.col.modified"));
        Place(_header, 2, SortButton("type", "explorer.col.type"));
        Place(_header, 3, SortButton("size", "explorer.col.size"));
        _list = new ListBox
        {
            Name = Names.List, SelectionMode = SelectionMode.Multiple,
            AutoScrollToSelectedItem = false,          // S6.83h check: 全選 or a box does not move the list (one item is brought into sight below)
            ItemTemplate = new FuncDataTemplate<ExplorerItem>((item, _) => item is null ? new TextBlock() : Row(item), supportsRecycling: true),
        };
        _list[!ListBox.BackgroundProperty] = Leaf.Res("Card");
        AutomationProperties.SetName(_list, T("explorer.list"));
        _list.SelectionChanged += (_, _) => { if (!_syncing) vm.Select((_list.SelectedItems?.OfType<ExplorerItem>() ?? []).ToList()); };
        _list.DoubleTapped += (_, e) => { if (ItemFrom(e.Source) is { } item) { _ = vm.Open(item); e.Handled = true; } };
        HookDrag(_list);
        _icons = new ListBox
        {
            Name = Names.Icons, SelectionMode = SelectionMode.Single, IsVisible = false,
            ItemTemplate = new FuncDataTemplate<ExplorerIconRow>((row, _) => row is null ? new TextBlock() : IconRowView(row), supportsRecycling: false),
        };
        _icons[!ListBox.BackgroundProperty] = Leaf.Res("Card");
        AutomationProperties.SetName(_icons, T("explorer.view.icons"));
        _icons.SizeChanged += (_, e) =>
        {
            int cols = Columns(e.NewSize.Width);
            if (cols != _iconColumns) { _iconColumns = cols; ShowIcons(force: true); }
        };
        HookDrag(_icons);
        _home = new ListBox
        {
            Name = Names.HomeList, SelectionMode = SelectionMode.Multiple, IsVisible = false,
            ItemTemplate = new FuncDataTemplate<object>((o, _) => o switch
            {
                ExplorerHeading h => Heading(h.Text),
                ExplorerItem i => HomeRow(i),
                _ => new TextBlock(),
            }, supportsRecycling: false),
        };
        _home[!ListBox.BackgroundProperty] = Leaf.Res("Card");
        AutomationProperties.SetName(_home, T("explorer.quick"));
        _home.SelectionChanged += (_, _) =>
        {
            if (_syncing) return;
            foreach (var h in (_home.SelectedItems?.OfType<ExplorerHeading>() ?? []).ToList()) _home.SelectedItems!.Remove(h);
            vm.Select((_home.SelectedItems?.OfType<ExplorerItem>() ?? []).ToList());
        };
        _home.DoubleTapped += (_, e) => { if (ItemFrom(e.Source) is { } item) { _ = vm.Open(item); e.Handled = true; } };
        var detailsView = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(_list, 1);
        detailsView.Children.Add(_header);
        detailsView.Children.Add(_list);
        _center = new Panel();
        _center.Children.Add(detailsView);
        _center.Children.Add(_icons);
        _center.Children.Add(_home);
        _center.ContextRequested += (_, e) => { OpenContextMenu(e.Source); e.Handled = true; };
        _hits = new ListBox
        {
            Name = Names.Hits, MaxHeight = 180, IsVisible = false,
            ItemTemplate = new FuncDataTemplate<ExplorerHit>((h, _) => h is null ? new TextBlock()
                : Line(T("explorer.hit." + h.Kind) + "  " + h.Title, h.Snippet), supportsRecycling: false),
        };
        AutomationProperties.SetName(_hits, T("explorer.search.project"));
        _hits.Tapped += (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is ExplorerHit h) vm.OpenHit(h);
        };
        var centerColumn = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 6 };
        centerColumn.Children.Add(_hits);
        var centerCard = Card(_center);
        Grid.SetRow(centerCard, 1);
        centerColumn.Children.Add(centerCard);

        // ---- right: the preview pane
        _previewInfo = RecordsUi.Label(Names.PreviewInfo, "", LeafMetrics.Small, wrap: true, token: "Muted");
        _previewText = RecordsUi.Label(Names.PreviewText, "", LeafMetrics.Small, wrap: true);
        _previewText.FontFamily = new FontFamily("Consolas, Microsoft JhengHei UI, monospace");
        _previewText.FlowDirection = Avalonia.Media.FlowDirection.LeftToRight;   // S6.58 (L4 A): code keeps its direction
        _previewImage = new Image { Name = Names.PreviewImage, Stretch = Stretch.Uniform, MaxWidth = 236, MaxHeight = 236, HorizontalAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetName(_previewImage, T("explorer.preview"));
        var previewHeading = RecordsUi.Label("", T("explorer.preview"), LeafMetrics.Small);
        previewHeading.FontWeight = FontWeight.SemiBold;
        PreviewBody = new StackPanel { Spacing = 8, Children = { previewHeading, _previewImage, _previewInfo, _previewText } };
        previewHeading.IsVisible = !vm.InProject;
        _previewPane = Card(vm.InProject ? new Panel() : new ScrollViewer { Content = PreviewBody, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, padding: 10);
        _previewPane.Name = Names.Preview;

        _detailsPane = DetailsPane();          // S6.83h (H2 A)

        _main = new Grid { ColumnDefinitions = new ColumnDefinitions("*,260"), ColumnSpacing = 8 };
        Place(_main, 0, centerColumn);
        if (!vm.InProject)
        {
            Place(_main, 1, _previewPane);
            Place(_main, 1, _detailsPane);
        }

        // ---- bottom: questions, the status bar, the action rail
        _status = RecordsUi.Label(Names.Status, "", LeafMetrics.Small, token: "Muted");
        _working = new BusyMark(_prefs) { Name = Names.Working };
        _message = RecordsUi.Label(Names.Message, "", LeafMetrics.Small, wrap: true);
        _renameBox = new TextBox { Name = Names.RenameBox, MaxLength = 200, MinWidth = 260 };
        AutomationProperties.SetName(_renameBox, T("explorer.rename.box"));
        _renameBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { _ = vm.Rename(_renameBox.Text ?? ""); e.Handled = true; }
            else if (e.Key == Key.Escape) { vm.CancelRename(); e.Handled = true; }
        };
        _ask = new StackPanel { Name = Names.AskPanel, Spacing = 6, IsVisible = false };
        _rail = RecordsUi.RailPill(Names.Rail, T("explorer.rail"));
        _railItems = (WrapPanel)_rail.Child!;
        _commandItems = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        _commandNotes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var commandGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        // one line: sideways when there is no room, so the list keeps its rows in a small window
        Place(commandGrid, 0, new ScrollViewer { Content = _commandItems, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Place(commandGrid, 1, _commandNotes);
        _commands = new Border { Name = Names.Commands, Child = commandGrid, Padding = new Thickness(4, 2), MinHeight = LeafMetrics.MinTarget, IsVisible = !vm.InProject };
        AutomationProperties.SetName(_commands, T("explorer.cmd.bar"));

        var files = vm.InProject
            ? Lines("Auto,Auto,Auto,*,Auto,Auto", _openProject, top, second, _main, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _working, _status } }, _message)
            : Lines("Auto,Auto,Auto,Auto,*,Auto,Auto", _openProject, top, _commands, second, _main, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _working, _status } }, _message);
        if (vm.InProject)
        {
            // a small window: the list keeps a few rows, and the tab scrolls
            var scroll = new ScrollViewer { Content = files, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            scroll.SizeChanged += (_, e) => files.Height = Math.Max(MinFilesHeight, e.NewSize.Height);
            Content = scroll;
        }
        else
        {
            var columns = new Grid { ColumnDefinitions = new ColumnDefinitions(NavWidth.ToString(CultureInfo.InvariantCulture) + ",*"), ColumnSpacing = 8 };
            Place(columns, 0, NavPane);
            Place(columns, 1, files);
            var root = Lines("*,Auto", columns, _ask);          // S6.83f (Q7 A): the command bar took the rail's place
            root.Margin = new Thickness(12, 6, 12, 10);
            Content = root;
        }
        this[!BackgroundProperty] = Leaf.Res("Page");
        // S6.83f (Q5 A): what a drag will do, beside the pointer
        _dragLabel = new Border { Name = Names.DragHint, IsVisible = false, Padding = new Thickness(8, 4), CornerRadius = new CornerRadius(LeafMetrics.ButtonRadius), BorderThickness = new Thickness(1),
            Child = new TextBlock { [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) } };
        _dragLabel[!Border.BackgroundProperty] = Leaf.Res("Card");
        _dragLabel[!Border.BorderBrushProperty] = Leaf.Res("Border");
        var body = (Control)Content!;
        Content = null;
        Content = Overlay(body);          // S6.83g: the box of G2 and the line that fades away (G7)

        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        TakeFromWindows(this);
        if (vm.InProject)
        {
            TakeFromWindows(NavPane);
            foreach (var part in new Control[] { _ask, _rail })
                part.KeyDown += (_, e) => { if (e.Key == Key.Escape && e.Source is not TextBox) { vm.Escape(); e.Handled = true; } };
        }
        vm.FocusRequested += where =>
        {
            if (where == "address") StartAddress();
            else if (where == "search") { _search.Focus(); _search.SelectAll(); }
        };
    }

    public ExplorerViewModel ViewModel => _vm;

    // S6.28 (P2, P3 A): the parts the 專案 page places itself
    public Border NavPane { get; }
    public StackPanel PreviewBody { get; }
    public Control Questions => _ask;
    public Control Rail => _rail;

    /// <summary>S6.23 (H4 A): files dragged in from Windows are copied.</summary>
    private void TakeFromWindows(Control part)
    {
        DragDrop.SetAllowDrop(part, true);
        DragDrop.AddDragOverHandler(part, (_, e) => OverFromWindows(e));
        DragDrop.AddDropHandler(part, (_, e) =>
        {
            if (OverFromWindows(e) is not { } folder) return;
            var paths = (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
            if (paths.Count > 0) _ = _vm.DropFromWindows(paths, folder);
        });
    }

    private static Grid Lines(string rows, params Control[] children)
    {
        var g = new Grid { RowDefinitions = new RowDefinitions(rows), RowSpacing = 8 };
        for (int i = 0; i < children.Length; i++)
        {
            Grid.SetRow(children[i], i);
            g.Children.Add(children[i]);
        }
        return g;
    }

    /// <summary>Copies text to the clipboard (複製路徑); tests give their own.</summary>
    public Func<string, Task>? CopyText { get; set; }

    // ------------------------------------------------------------------ life

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) CopyText ??= new Func<string, Task>(text => clipboard.SetTextAsync(text));
        if (TopLevel.GetTopLevel(this) is Window window)
        {
            _vm.SetWindow(window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
            _window = window;
            window.Activated += OnWindowActivated;
        }
        _vm.Changed += Sync;
        _vm.Toasted += OnToasted;          // S6.83g (G7 A)
        _vm.FoundToast += OnFoundToast;          // VW0a (W2 A)
        _vm.Listed += OnListedTree;          // S6.83h (H6 A)
        _ = _vm.Activate();
        Sync();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_window is { } window) window.Activated -= OnWindowActivated;
        _window = null;
        _vm.Changed -= Sync;
        _vm.Toasted -= OnToasted;
        _vm.FoundToast -= OnFoundToast;
        _vm.Listed -= OnListedTree;
        EndBox(null);
        _vm.Deactivate();
    }

    private Window? _window;

    private void OnWindowActivated(object? sender, EventArgs e) => _vm.CheckClipboard();

    // ------------------------------------------------------------------ showing the state

    private void Sync()
    {
        _syncing = true;
        try
        {
            _back.IsEnabled = _vm.CanBack;
            _forward.IsEnabled = _vm.CanForward;
            _up.IsEnabled = _vm.CanUp;
            _refresh.IsEnabled = true;
            if (!_editingAddress) ShowCrumbs();
            // only when the view model changed it (going to another folder clears it): never over what is being typed
            if (_vm.Search != _searchShown)
            {
                _searchShown = _vm.Search;
                if ((_search.Text ?? "") != _vm.Search) _search.Text = _vm.Search;
            }
            _searchProject.IsVisible = _vm.CanSearchProject && _vm.Search.Trim().Length > 0;
            _hits.ItemsSource = _vm.Hits;
            _hits.IsVisible = _vm.Hits.Count > 0;
            foreach (var (f, chip) in _filters) chip.IsChecked = f == _vm.Filter;
            _viewDetails.IsChecked = _vm.ViewMode == "details";
            _viewIcons.IsChecked = _vm.IconView;
            _viewDetails.IsVisible = _viewIcons.IsVisible = !_vm.IsHome;
            _showHidden.IsChecked = _vm.ShowHidden;
            bool preview = _vm.PreviewOpen && !_vm.InProject, details = _vm.DetailsOpen;
            _main.ColumnDefinitions[1].Width = new GridLength(preview || details ? 260 : 0);
            _main.ColumnSpacing = preview || details ? 8 : 0;
            _previewPane.IsVisible = preview;
            _detailsPane.IsVisible = details;          // S6.83h (H2 A): one or the other, or neither (the list is wider)
            // S6.28 (P3 A): walking into a project's folder does not open the project
            var project = _vm.ProjectHere;
            _openProject.IsVisible = project is not null;
            if (!Equals(project, _openProject.Tag))
            {
                _openProject.Tag = project;
                _openProject.Children.Clear();
                if (project is not null)
                    _openProject.Children.Add(RecordsUi.Button(Names.OpenProject, string.Format(CultureInfo.CurrentCulture, T("explorer.open_project"), project.Name),
                        LeafButtonKind.Secondary, _prefs, _english, () => _vm.OpenProject(project.Id)));
            }
            FollowTree();          // S6.83h (H6 A): the folder open is lit, the way to it opened
            ShowNav();
            ShowList();
            ShowPreview();
            ShowDetails();
            _status.Text = _vm.Loading && !_vm.Partial ? T("explorer.status.loading")
                : _vm.ListError is { } err ? T("explorer.error." + err) : _vm.StatusText;
            _status.Text += _vm.Working > 0 ? T("explorer.status.working") : "";
            _working.Set(_vm.Working > 0, _vm.Finished);
            _message.Text = _vm.Message;
            _message[!TextBlock.ForegroundProperty] = Leaf.Res(_vm.MessageIsError ? "Danger" : "Muted");
            _message.IsVisible = _vm.Message.Length > 0;
            ShowAsk();
            ShowRail();
        }
        finally { _syncing = false; }
    }

    private void ShowCrumbs()
    {
        string? folder = _vm.Folder;
        if (_shownFolder == (folder ?? "")) return;
        _shownFolder = folder ?? "";
        _crumbs.Children.Clear();
        // an open project: from its folder on
        string? top = folder is null ? null : _vm.Scope?.RootOf(folder)?.Path;
        if (top is null) _crumbs.Children.Add(Crumb(T("explorer.quick"), null));
        if (folder is null) return;
        foreach (var (name, path) in ExplorerPaths.Crumbs(folder))
        {
            if (top is not null && !ExplorerPaths.Within(path, top)) continue;
            if (_crumbs.Children.Count == 0)
            {
                _crumbs.Children.Add(Crumb(name, path));
                continue;
            }
            _crumbs.Children.Add(Siblings(ExplorerPaths.Parent(path)));
            _crumbs.Children.Add(Crumb(name, path));
        }
        _crumbs.Children.Add(Siblings(folder));
    }

    private Button Crumb(string text, string? path)
    {
        // an underscore is not a letter mark here: 20261225_S683f keeps it (S6.83f)
        var b = new Button { Content = text.Replace("_", "__", StringComparison.Ordinal), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(6, 4), MinHeight = 32, VerticalAlignment = VerticalAlignment.Center };
        b[!Button.ForegroundProperty] = Leaf.Res("Text");
        AutomationProperties.SetName(b, text);
        b.Tag = path;
        b.Click += (_, e) => { _ = _vm.Go(path); e.Handled = true; };
        ToolTip.SetTip(b, path ?? T("explorer.quick"));
        if (path is not null) MakeDropTarget(b, path);          // S6.83f (Q5 A): onto a folder of the address
        return b;
    }

    /// <summary>The ▸ after a breadcrumb part: the folders inside it, read when it is opened.</summary>
    private Button Siblings(string? folder)
    {
        var b = new Button { Content = "▸", Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(4), MinHeight = 32, MinWidth = 22, VerticalAlignment = VerticalAlignment.Center };
        b[!Button.ForegroundProperty] = Leaf.Res("Muted");
        AutomationProperties.SetName(b, T("explorer.crumb.menu"));
        ToolTip.SetTip(b, T("explorer.crumb.menu"));
        b.Click += async (_, e) =>
        {
            e.Handled = true;
            var flyout = new MenuFlyout();
            if (folder is null)
            {
                foreach (var (root, label) in _vm.Drives) flyout.Items.Add(Menu(label, () => _vm.Go(root)));
                foreach (var (key, path) in _vm.Places.Own) flyout.Items.Add(Menu(T("explorer.place." + key), () => _vm.Go(path)));
            }
            else
            {
                var subs = await Task.Run(() => ExplorerLister.SubFolders(folder));
                foreach (string s in subs) flyout.Items.Add(Menu(Path.GetFileName(s), () => _vm.Go(s)));
                if (subs.Count == 0) flyout.Items.Add(new MenuItem { Header = T("explorer.crumb.none"), IsEnabled = false });
            }
            flyout.ShowAt(b);
        };
        return b;
    }

    private void StartAddress()
    {
        if (_editingAddress) return;
        _editingAddress = true;
        _crumbs.IsVisible = false;
        _addressBox.IsVisible = true;
        _addressBox.Text = _vm.Folder ?? "";
        _addressBox.Focus();
        _addressBox.SelectAll();
    }

    private void EndAddress()
    {
        if (!_editingAddress) return;
        _editingAddress = false;
        _addressBox.IsVisible = false;
        _crumbs.IsVisible = true;
        _shownFolder = "\0";
        ShowCrumbs();
    }

    /// <summary>Whether the address bar is being typed in (tests).</summary>
    public bool EditingAddress => _editingAddress;

    // ---- left pane

    private string? _navState;

    private void ShowNav()
    {
        var pinned = _vm.Quick.Pinned;
        var frequent = _vm.Quick.Frequent.Select(f => f.Path).ToList();
        var tree = _vm.InProject ? [] : _vm.ProjectTree;
        string state = string.Join("|", pinned) + "#" + string.Join("|", frequent) + "#" + string.Join("|", tree) + "#" + string.Join("|", _vm.ProjectFolders)
                       + "#" + _vm.Folder + "#" + _vm.Quick.Recording + _vm.ArchivedShown + "#" + _treeVersion + _vm.ShowHidden
                       + string.Concat(new[] { Names.NavQuick, Names.NavFrequent, Names.NavProjects, Names.NavPc }.Select(s => _vm.Sections.IsOpen(s)));
        if (state == _navState) return;
        _navState = state;
        List<Control> above = [], below = [];
        bool Section(List<Control> to, string name, string key)
        {
            to.Add(NavHeading(name, T(key)));
            return _vm.Sections.IsOpen(name);
        }
        // 快速存取 is a place too: its name goes there, the arrow folds it
        var quick = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var place = NavRow(Names.Quick, T("explorer.quick"), null, bold: true, glyph: "star");
        AutomationProperties.SetName(place, T("explorer.quick.go"));
        Place(quick, 0, place);
        Place(quick, 1, NavFold(Names.NavQuick, T("explorer.quick"), _vm.Sections.IsOpen(Names.NavQuick) ? "▾" : "▸"));
        above.Add(quick);
        if (_vm.Sections.IsOpen(Names.NavQuick))
            for (int i = 0; i < pinned.Count; i++) above.AddRange(TreeOf(NavFolder(Names.NavRow("pinned", i), pinned[i], "pinned", i), pinned[i], 0));          // S6.83h (H6 A): ▸
        if (frequent.Count > 0 && Section(above, Names.NavFrequent, "explorer.frequent"))
            for (int i = 0; i < frequent.Count; i++) above.Add(NavFolder(Names.NavRow("frequent", i), frequent[i], "frequent", i));
        if (_projectSection is not null) _projectSection.IsVisible = Section(above, Names.NavProjects, "nav.projects");
        else if ((tree.Count > 0 || _vm.CanMakeProject) && Section(above, Names.NavProjects, "nav.projects")) above.AddRange(ProjectRows(tree));
        if (Section(below, Names.NavPc, "explorer.this_pc"))
        {
            int own = 0;
            foreach (var (key, path) in _vm.Places.Own)
                if (Directory.Exists(path)) { below.AddRange(TreeOf(NavFolder(Names.NavRow("own", own), path, "own", own, label: T("explorer.place." + key)), path, 0)); own++; }
            int d = 0;
            foreach (var (root, label) in _vm.Drives)
            {
                var drive = InSection(NavRow(Names.NavRow("drive", d++), label, root, glyph: "drive"), label, "explorer.this_pc");
                drive.ContextMenu = FolderMenu(root, "drive", d - 1);
                below.AddRange(TreeOf(drive, root, 0));
                WithSpace(drive, root, d - 1);          // V1.0.0 X4 A: after the tree put its ▸ in, so the bar is under the whole row
            }
        }
        var recording = RecordsUi.Check(Names.Recording, T("explorer.recording"));
        recording.IsChecked = _vm.Quick.Recording;
        recording.Margin = new Thickness(0, 12, 0, 0);
        recording.IsCheckedChanged += (_, _) => { if (!_syncing) _ = _vm.SetRecording(recording.IsChecked == true); };
        below.Add(recording);
        below.Add(Btn(Names.ClearHistory, "explorer.clear_history", LeafButtonKind.Secondary, () => _vm.ClearHistory()));

        // the project tree of the 專案 page stays in place: it keeps the focus and what is being typed
        for (int i = _nav.Children.Count - 1; i >= 0; i--)
            if (!ReferenceEquals(_nav.Children[i], _projectSection)) _nav.Children.RemoveAt(i);
        if (_projectSection is not null && _nav.Children.Count == 0) _nav.Children.Add(_projectSection);
        _nav.Children.InsertRange(0, above);
        _nav.Children.AddRange(below);
    }

    /// <summary>S6.28 (P2 A): the 專案 section of the files view. A project opens the project view; nothing is opened, made or
    /// started before that.</summary>
    private IEnumerable<Control> ProjectRows(IReadOnlyList<ExplorerTreeRow> tree)
    {
        for (int i = 0; i < tree.Count; i++)
        {
            var row = tree[i];
            if (row.Project is not { } id)
            {
                var group = RecordsUi.Label("", row.Name, LeafMetrics.Small);
                group.FontWeight = FontWeight.SemiBold;
                group.TextTrimming = TextTrimming.CharacterEllipsis;
                var line = RecordsUi.WithIcon("project-group", group);
                line.Margin = new Thickness(8, 6, 8, 2);
                yield return line;
                continue;
            }
            var folders = _vm.ProjectFolders.Where(f => f.ProjectId == id).ToList();
            var b = NavButton(Names.NavRow("project", i), row.Name + (row.Archived ? T("projects.archived.mark") : ""), false, false, () => _vm.OpenProject(id), "projects");
            InSection(b, row.Name + (row.Archived ? T("projects.archived.mark") : ""), "nav.projects");
            b.Padding = new Thickness(8 + row.Depth * 14, 4, 8, 4);
            if (folders.Count > 0) ToolTip.SetTip(b, string.Join("\n", folders.Select(f => f.Path + "  " + T(f.Writable ? "explorer.project.writable" : "explorer.project.read_only"))));
            if (folders.Count == 1) MakeDropTarget(b, folders[0].Path);
            yield return b;
        }
        if (_vm.CanMakeProject)
            yield return Btn(Names.NewProject, "projects.new", LeafButtonKind.Secondary, () => { _vm.NewProject(); return Task.CompletedTask; });
        if (tree.Count == 0) yield break;
        var archived = RecordsUi.Check(Names.ShowArchived, T("projects.show_archived"));
        archived.IsChecked = _vm.ArchivedShown;
        archived.IsCheckedChanged += (_, _) => { if (!_syncing) _ = _vm.SetArchivedShown(archived.IsChecked == true); };
        yield return archived;
    }

    private Button NavHeading(string section, string text)
    {
        var b = NavFold(section, text, (_vm.Sections.IsOpen(section) ? "▾  " : "▸  ") + text);
        b.Margin = new Thickness(0, 8, 0, 0);
        return b;
    }

    /// <summary>Opens or closes a section of the left pane; the choice is kept.</summary>
    private Button NavFold(string section, string title, string shown)
    {
        bool open = _vm.Sections.IsOpen(section);
        var b = NavButton(section, shown, false, true, () =>
        {
            _vm.SetSection(section, !open);
            // the pane was drawn again: the focus stays on the heading
            Post(() => _nav.GetVisualDescendants().OfType<Button>().FirstOrDefault(x => x.Name == section)?.Focus());
        });
        AutomationProperties.SetName(b, title + ", " + T(open ? "projects.section.open" : "projects.section.closed"));
        ToolTip.SetTip(b, string.Format(CultureInfo.CurrentCulture, T(open ? "explorer.nav.close" : "explorer.nav.open"), title));
        return b;
    }

    private static Button NavButton(string name, string text, bool here, bool bold, Action? click, string? glyph = null)
    {
        var label = RecordsUi.Label("", text, LeafMetrics.Small);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        if (bold) label.FontWeight = FontWeight.SemiBold;
        var b = new Button
        {
            Name = name, Content = glyph is null ? label : RecordsUi.WithIcon(glyph, label, token: here ? "Accent" : "Muted"),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            MinHeight = 34, Padding = new Thickness(8, 4), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(LeafMetrics.RowRadius),
        };
        b[!Button.BackgroundProperty] = Leaf.Res(here ? "AccentSoft" : "Card");
        if (here) label[!TextBlock.ForegroundProperty] = Leaf.Res("Accent");
        AutomationProperties.SetName(b, text);
        if (click is not null) b.Click += (_, _) => click();
        return b;
    }

    /// <summary>A row is read out with the section it is in: the same folder can be in two sections, and 圖片 is also a filter.</summary>
    private Button InSection(Button row, string text, string section)
    {
        AutomationProperties.SetName(row, text + ", " + T(section));
        return row;
    }

    private Button NavFolder(string name, string path, string section, int index, string? label = null)
    {
        // 桌面, 下載… by their usual names everywhere, not the folder name on disk
        if (label is null && _vm.Places.Own.Where(o => string.Equals(o.Item2, path, StringComparison.OrdinalIgnoreCase)).Select(o => o.Item1).FirstOrDefault() is { } key)
            label = T("explorer.place." + key);
        string text = label ?? (Path.GetFileName(path) is { Length: > 0 } n ? n : path);
        var row = NavRow(name, text, path, glyph: section == "pinned" ? "pin" : "open");
        InSection(row, text, section switch { "pinned" => "explorer.quick", "frequent" => "explorer.frequent", _ => "explorer.this_pc" });
        ToolTip.SetTip(row, path);
        row.ContextMenu = FolderMenu(path, section, index);          // S6.83h (H7 A)
        if (section == "pinned")
        {
            // dragging a pinned folder up or down the list puts it there (E3 A)
            row.PointerReleased += (_, e) =>
            {
                if (!_dragPin.HasValue || _dragPin.Value.Path == path) return;
                _vm.Quick.MovePinned(_dragPin.Value.Path, index);
                _dragPin = null;
            };
            row.PointerPressed += (_, e) => { if (e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) _dragPin = (path, index); };
        }
        return row;
    }

    private (string Path, int Index)? _dragPin;

    private Button NavRow(string name, string text, string? path, bool bold = false, string? glyph = null)
    {
        bool here = path is null ? _vm.IsHome && !_vm.InProject : string.Equals(path, _vm.Folder, StringComparison.OrdinalIgnoreCase);
        var b = NavButton(name, text, here, bold, null, glyph);
        b.Tag = path;
        b.Click += (_, _) =>
        {
            if (_dragPin is { } d && d.Path != path) { _dragPin = null; return; }
            _dragPin = null;
            _ = _vm.Go(path);
        };
        if (path is not null) MakeDropTarget(b, path);
        return b;
    }

    // ---- the list

    private void ShowList()
    {
        bool home = _vm.IsHome, icons = !home && _vm.IconView;
        _home.IsVisible = home;
        _icons.IsVisible = icons;
        ((Control)_list.Parent!).IsVisible = !home && !icons;
        foreach (var b in _header.Children.OfType<Button>())
        {
            string by = (string)b.Tag!;
            b.Content = T(by switch { "name" => "explorer.col.name", "date" => "explorer.col.modified", "type" => "explorer.col.type", _ => "explorer.col.size" })
                        + (_vm.SortBy == by ? (_vm.SortDescending ? "  ▼" : "  ▲") : "");
        }
        string look = _vm.ShowChecks + "|" + _vm.ShowExtensions;          // S6.83h (H3, H4 A): the rows are made again
        if (look != _shownLook)
        {
            _shownLook = look;
            _shownItems = null;
            _list.ItemsSource = null;
            _checkAll.IsVisible = _vm.ShowChecks;
        }
        if (!ReferenceEquals(_shownItems, _vm.Items))
        {
            _shownItems = _vm.Items;
            _shownItemsVersion++;
            if (home)
            {
                var rows = new List<object>();
                foreach (var group in _vm.Items.GroupBy(_vm.SectionOf))
                {
                    if (group.Key == "recent")
                    {
                        var now = DateTimeOffset.Now;
                        var recent = _vm.Quick.Recent.ToDictionary(r => r.Path, r => r.Last, StringComparer.OrdinalIgnoreCase);
                        foreach (var byDay in group.GroupBy(i => QuickAccessStore.Group(recent.TryGetValue(i.FullPath, out var at) ? at : now, now)))
                        {
                            rows.Add(new ExplorerHeading("recent." + byDay.Key, T("explorer.recent") + " · " + T("explorer.when." + byDay.Key)));
                            rows.AddRange(byDay);
                        }
                    }
                    else
                    {
                        rows.Add(new ExplorerHeading(group.Key, T("explorer." + group.Key)));
                        rows.AddRange(group);
                    }
                }
                if (rows.Count == 0) rows.Add(new ExplorerHeading("empty", T("explorer.quick.empty")));
                _home.ItemsSource = rows;
            }
            else
            {
                _list.ItemsSource = _vm.Items;
                ShowIcons(force: true);
            }
        }
        if (icons && _cardMode != _vm.ViewMode) ShowIcons(force: true);          // S6.83f (F4 A): another size of cards
        // the selection as the view model has it
        var list = home ? _home : icons ? null : _list;
        if (list is not null)
        {
            var want = _vm.Selected;
            var have = list.SelectedItems?.OfType<ExplorerItem>().ToList() ?? [];
            if (!want.SequenceEqual(have))
            {
                list.SelectedItems?.Clear();
                foreach (var w in want) list.SelectedItems?.Add(w);
                if (want.Count == 1) list.ScrollIntoView(want[0]);          // S6.83h check: not when many are chosen (全選, a box)
            }
        }
        else PaintCards();
        PaintChecks();
    }

    /// <summary>S6.83f (F4 A): a card's size in 大圖示, 中圖示 and 小圖示.</summary>
    internal static (double Width, double Height, double Glyph, double Picture) CardSizeOf(string mode) => mode switch
    {
        "medium" => (92, 108, 32, 56),
        "small" => (220, 30, 16, 0),
        _ => (CardWidth, CardHeight, 48, 80),
    };

    private int Columns(double width) => Math.Max(1, (int)((width - 24) / (CardSizeOf(_vm.ViewMode).Width + CardGap)));

    private string _cardMode = "icons";
    private string _shownLook = "";

    private void ShowIcons(bool force)
    {
        if (_cardMode != _vm.ViewMode)
        {
            _cardMode = _vm.ViewMode;
            if (_icons.Bounds.Width > 0) _iconColumns = Columns(_icons.Bounds.Width);
            force = true;
        }
        if (!_icons.IsVisible && !force) return;
        var items = _vm.Items;
        var rows = new List<ExplorerIconRow>();
        for (int i = 0; i < items.Count; i += _iconColumns) rows.Add(new ExplorerIconRow(i / _iconColumns, items.Skip(i).Take(_iconColumns).ToList()));
        _icons.ItemsSource = rows;
    }

    private Control Row(ExplorerItem item)
    {
        var g = new Grid { ColumnDefinitions = Columns(), Background = Brushes.Transparent, MinHeight = 30, Tag = item };
        var name = RecordsUi.Label("", _vm.DisplayName(item) + (item.IsLink ? "  ↪" : ""), LeafMetrics.Small);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        Control named = RecordsUi.WithIcon(ExplorerKinds.Glyph(item), name);
        if (item.IsHidden) named.Opacity = 0.6;
        if (_vm.ShowChecks) named = new StackPanel { Orientation = Orientation.Horizontal, Children = { ItemCheck(item), named } };          // S6.83h (H3 A)
        Place(g, 0, named);
        Place(g, 1, RecordsUi.Label("", item.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), LeafMetrics.Small, token: "Muted"));
        var type = RecordsUi.Label("", _vm.TypeText(item), LeafMetrics.Small, token: "Muted");
        type.TextTrimming = TextTrimming.CharacterEllipsis;
        Place(g, 2, type);
        var size = RecordsUi.Label("", item.IsFolder ? "" : ExplorerLister.Size(item.Length), LeafMetrics.Small, token: "Muted");
        size.HorizontalAlignment = HorizontalAlignment.Right;
        Place(g, 3, size);
        AutomationProperties.SetName(g, item.Name);
        if (item.IsLink) ToolTip.SetTip(g, T("explorer.link"));
        if (item.IsFolder) MakeDropTarget(g, item.FullPath);
        return g;
    }

    private Control HomeRow(ExplorerItem item)
    {
        var line = Line(item.Name, item.FullPath, ExplorerKinds.Glyph(item));
        ToolTip.SetTip(line, item.FullPath);
        line.Tag = item;
        var menu = new ContextMenu();
        menu.Items.Add(Menu(T("explorer.act.open"), () => _vm.Open(item)));
        if (item.IsFolder)
            menu.Items.Add(_vm.Quick.IsPinned(item.FullPath) ? Menu(T("explorer.unpin"), () => { _vm.Unpin(item.FullPath); return _vm.Refresh(); })
                : Menu(T("explorer.pin"), () => { _vm.Pin(item.FullPath); return _vm.Refresh(); }));
        if (!_vm.Quick.IsPinned(item.FullPath)) menu.Items.Add(Menu(T("explorer.remove_from_list"), () => _vm.RemoveFromQuick(item)));
        menu.Items.Add(Menu(T("explorer.act.open_folder"), () => _vm.Go(item.IsFolder ? item.FullPath : Path.GetDirectoryName(item.FullPath))));
        line.ContextMenu = menu;
        return line;
    }

    private Control IconRowView(ExplorerIconRow row)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = CardGap, Margin = new Thickness(4, 4) };
        foreach (var item in row.Items) panel.Children.Add(IconCard(item));
        return panel;
    }

    private Control IconCard(ExplorerItem item)
    {
        var size = CardSizeOf(_vm.ViewMode);
        bool small = _vm.ViewMode == "small";
        var image = new Image { Width = size.Width - 16, Height = Math.Max(0, size.Picture - 4), Stretch = Stretch.Uniform };
        var glyph = RecordsUi.Icon(ExplorerKinds.Glyph(item), size.Glyph);
        glyph.HorizontalAlignment = small ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        var picture = new Grid { Height = small ? size.Glyph : size.Picture, Width = small ? size.Glyph : double.NaN, VerticalAlignment = VerticalAlignment.Center };
        picture.Children.Add(glyph);
        if (!small) picture.Children.Add(image);
        if (_vm.ShowChecks)          // S6.83h (H3 A): top left of the picture; beside the icon in 小圖示
        {
            var check = ItemCheck(item);
            check.HorizontalAlignment = HorizontalAlignment.Left;
            check.VerticalAlignment = small ? VerticalAlignment.Center : VerticalAlignment.Top;
            if (small)
            {
                picture.Width = double.NaN;
                picture.ColumnDefinitions = new ColumnDefinitions("Auto,Auto");
                Grid.SetColumn(glyph, 1);
            }
            picture.Children.Add(check);
        }
        var name = new TextBlock
        {
            Text = _vm.DisplayName(item) + (item.IsLink ? " ↪" : ""), [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small), TextWrapping = small ? TextWrapping.NoWrap : TextWrapping.Wrap,
            MaxLines = small ? 1 : 2, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = small ? TextAlignment.Left : TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        name[!TextBlock.ForegroundProperty] = Leaf.Res("Text");
        var card = new Border
        {
            Width = size.Width, Height = size.Height, CornerRadius = new CornerRadius(LeafMetrics.ButtonRadius), Padding = new Thickness(small ? 4 : 6), Tag = item,
            Child = new StackPanel { Spacing = small ? 6 : 4, Orientation = small ? Orientation.Horizontal : Orientation.Vertical, Children = { picture, name } }, BorderThickness = new Thickness(1),
        };
        AutomationProperties.SetName(card, item.Name);
        card.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount == 2) { _ = _vm.Open(item); e.Handled = true; return; }
            ClickCard(item, e.KeyModifiers);
        };
        if (item.IsFolder) MakeDropTarget(card, item.FullPath);
        if (!small && (item.Kind is ExplorerKind.Image or ExplorerKind.Pdf || _vm.HasPreviews && !item.IsFolder && Preview.PreviewService.KindOf(item.FullPath) == "windows"))
        {
            image.AttachedToVisualTree += (_, _) => { _thumbQueue.Enqueue((image, item)); PumpThumbs(); };
        }
        PaintCard(card);
        return card;
    }

    private void ClickCard(ExplorerItem item, KeyModifiers mods)
    {
        var sel = _vm.Selected.ToList();
        if ((mods & KeyModifiers.Control) != 0)
        {
            if (sel.Remove(item) == false) sel.Add(item);
        }
        else if ((mods & KeyModifiers.Shift) != 0 && sel.Count > 0)
        {
            int a = _vm.Items.ToList().IndexOf(sel[0]), b = _vm.Items.ToList().IndexOf(item);
            if (a >= 0 && b >= 0) sel = _vm.Items.Skip(Math.Min(a, b)).Take(Math.Abs(a - b) + 1).ToList();
        }
        else sel = [item];
        _vm.Select(sel);
    }

    private void PaintCards()
    {
        foreach (var card in _icons.GetVisualDescendants().OfType<Border>().Where(b => b.Tag is ExplorerItem)) PaintCard(card);
    }

    private void PaintCard(Border card)
    {
        bool on = card.Tag is ExplorerItem item && _vm.Selected.Contains(item);
        card[!Border.BackgroundProperty] = Leaf.Res(on ? "AccentSoft" : "Card");
        card[!Border.BorderBrushProperty] = Leaf.Res(on ? "Accent" : "Card");
    }

    /// <summary>Thumbnails one or two at a time; a card that scrolled out of sight before its turn is dropped (E8 A).</summary>
    private void PumpThumbs()
    {
        var cache = _thumbnails();
        if (cache is null && !_vm.HasPreviews) return;
        while (_thumbRunning < 2 && _thumbQueue.Count > 0)
        {
            var (image, item) = _thumbQueue.Dequeue();
            if (!image.IsAttachedToVisualTree() || image.Source is not null) continue;
            _thumbRunning++;
            _ = Thumb(cache, image, item);
        }
    }

    private async Task Thumb(ThumbnailCache? cache, Image image, ExplorerItem item)
    {
        try
        {
            // VW0b (B3 A): 大圖示 from the preview service (videos and Office files too); else the page's cache, as before
            var bmp = _vm.HasPreviews ? await _vm.Picture(item, Preview.PreviewService.Thumb)
                : cache is null ? null : await cache.Get(new PageItem("explorer:" + item.FullPath, item.Kind == ExplorerKind.Pdf ? "pdf" : "image", item.FullPath));
            if (image.IsAttachedToVisualTree()) image.Source = bmp;
        }
        finally
        {
            _thumbRunning--;
            PumpThumbs();
        }
    }

    /// <summary>How many thumbnails are waiting (tests).</summary>
    public int ThumbnailsWaiting => _thumbQueue.Count;

    // ---- the preview pane

    private ExplorerPreview? _shownPreview;

    private void ShowPreview()
    {
        var p = _vm.Preview;
        if (_vm.PropertiesText is { } props)
        {
            _previewInfo.Text = props;
            return;
        }
        if (p is not null && ReferenceEquals(p, _shownPreview)) return;
        _shownPreview = p;
        _previewImage.Source = p?.Picture;
        _previewImage.IsVisible = p?.Picture is not null || !_vm.HasPreviews && p?.Kind is "image" or "pdf";
        _previewText.Text = "";
        _previewText.IsVisible = false;
        _previewInfo.Text = p?.Info ?? (_vm.Selected.Count > 1 ? string.Format(CultureInfo.CurrentCulture, T("explorer.preview.many"), _vm.Selected.Count) : T("explorer.preview.none"));
        if (p is null) return;
        if (p.Kind == "text")
        {
            _previewText.Text = p.Text ?? "";
            _previewText.IsVisible = true;
        }
        else if (p.Picture is null && p.Kind is "image" or "pdf" && !_vm.HasPreviews && _thumbnails() is { } cache)
        {
            var item = p.Item;
            _ = cache.Get(new PageItem("explorer:" + item.FullPath, p.Kind == "pdf" ? "pdf" : "image", item.FullPath)).ContinueWith(t =>
            {
                if (ReferenceEquals(_shownPreview, p)) _previewImage.Source = t.Result;
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }

    // ---- questions and the action rail

    private void ShowAsk()
    {
        string state = _vm.AskingForever is { } fe ? "forever" + fe.Step + "|" + fe.Items.Count + "|" + fe.Size
            : _vm.AskingDelete is { } d ? "delete" + d.Count
            : _vm.AskingConflict is { } c ? "conflict" + c.Items.Count + c.Target
            : _vm.AskingGrant is { } g ? "grant" + g
            : _vm.AskingRun is { } r ? "run" + r.FullPath
            : _vm.AskingSource is { } s ? "source" + s.Items.Count + "|" + s.Items[0].FullPath + "|" + s.Project.Id + "|" + s.Folder?.Path
            : _vm.AskingUnsource is { } u ? "unsource" + string.Join("|", u.Sources.Select(x => x.SourceId)) + "|" + u.Artifacts + "|" + u.Notes
            : _vm.Renaming is { } n ? "rename" + n.FullPath
            : _vm.AskingExtension is { } x ? "extension" + x.Item.FullPath + "|" + x.Name
            : "";
        if (state == _askState) return;
        _askState = state;
        EndInlineRename();
        _ask.Children.Clear();
        _ask.IsVisible = state.Length > 0;
        if (_vm.AskingForever is { } forever) AskForever(forever);
        else if (_vm.AskingDelete is { } del)
        {
            string what = del.Count == 1 ? del[0].Name : string.Format(CultureInfo.CurrentCulture, T("explorer.n_items"), del.Count);
            AskRow(string.Format(CultureInfo.CurrentCulture, T("explorer.ask.delete"), what),
                Btn(Names.Action("delete_yes"), "explorer.ask.delete.yes", LeafButtonKind.Primary, () => _vm.ConfirmDelete(true)),
                Btn(Names.Action("delete_no"), "explorer.ask.cancel", LeafButtonKind.Secondary, () => _vm.ConfirmDelete(false)));
        }
        else if (_vm.AskingConflict is { } con)
        {
            string what = con.Items.Count == 1 ? con.Items[0].Name : string.Format(CultureInfo.CurrentCulture, T("explorer.n_items"), con.Items.Count);
            AskRow(string.Format(CultureInfo.CurrentCulture, T("explorer.ask.conflict"), what),
                Btn(Names.Action("keep_both"), "explorer.conflict.keep_both", LeafButtonKind.Primary, () => _vm.ResolveConflict(ExplorerConflict.KeepBoth)),
                Btn(Names.Action("replace"), "explorer.conflict.replace", LeafButtonKind.Secondary, () => _vm.ResolveConflict(ExplorerConflict.Replace)),
                Btn(Names.Action("skip"), "explorer.conflict.skip", LeafButtonKind.Secondary, () => _vm.ResolveConflict(ExplorerConflict.Skip)),
                Btn(Names.Action("conflict_cancel"), "explorer.ask.cancel", LeafButtonKind.Secondary, () => _vm.ResolveConflict(ExplorerConflict.Ask)));
        }
        else if (_vm.AskingGrant is { } grant)
        {
            AskRow(string.Format(CultureInfo.CurrentCulture, T("explorer.ask.grant"), grant),
                Btn(Names.Action("grant_yes"), "explorer.ask.grant.yes", LeafButtonKind.Primary, () => { _vm.ConfirmGrant(true); return Task.CompletedTask; }),
                Btn(Names.Action("grant_no"), "explorer.ask.cancel", LeafButtonKind.Secondary, () => { _vm.ConfirmGrant(false); return Task.CompletedTask; }));
        }
        else if (_vm.AskingRun is { } run)
        {
            AskRow(string.Format(CultureInfo.CurrentCulture, T("explorer.ask.run"), run.Name),
                Btn(Names.Action("run_yes"), "explorer.ask.run.yes", LeafButtonKind.Secondary, () => { _vm.ConfirmRun(true); return Task.CompletedTask; }),
                Btn(Names.Action("run_no"), "explorer.ask.cancel", LeafButtonKind.Primary, () => { _vm.ConfirmRun(false); return Task.CompletedTask; }));
        }
        else if (_vm.AskingSource is { } source) AskSource(source);
        else if (_vm.AskingUnsource is { } unsource) AskUnsource(unsource);
        else if (_vm.AskingExtension is { } ext)          // S6.83h (H4 A)
        {
            AskRow(string.Format(CultureInfo.CurrentCulture, T("explorer.ask.extension"), ext.Name),
                Btn(Names.Action("extension_yes"), "explorer.ask.extension.yes", LeafButtonKind.Secondary, () => _vm.ConfirmExtension(true)),
                Btn(Names.Action("extension_no"), "explorer.ask.cancel", LeafButtonKind.Primary, () => _vm.ConfirmExtension(false)));
        }
        else if (_vm.Renaming is { } ren)
        {
            (_renameBox.Parent as Panel)?.Children.Remove(_renameBox);          // still in the last question (S6.24)
            _renameBox.Text = _vm.RenameText(ren);          // S6.83h (H4 A): without the extension when it is not shown
            var ok = Btn(Names.Action("rename_ok"), "explorer.rename.ok", LeafButtonKind.Primary, () => _vm.Rename(_renameBox.Text ?? ""));
            var cancel = Btn(Names.Action("rename_cancel"), "explorer.ask.cancel", LeafButtonKind.Secondary, () => { _vm.CancelRename(); return Task.CompletedTask; });
            // S6.83f: on the item's own row (or card) when it is shown; else below, as before
            if (!StartInlineRename(ren, ok, cancel))
            {
                (ok.Parent as Panel)?.Children.Remove(ok);
                (cancel.Parent as Panel)?.Children.Remove(cancel);
                (_renameBox.Parent as Panel)?.Children.Remove(_renameBox);
                AskRow(T("explorer.rename.title"), _renameBox, ok, cancel);
            }
            else _ask.IsVisible = false;
            Post(() =>
            {
                _renameBox.Focus();
                string shown = _vm.RenameText(ren);
                int dot = ren.IsFolder || shown != ren.Name ? -1 : shown.LastIndexOf('.');
                _renameBox.SelectionStart = 0;
                _renameBox.SelectionEnd = dot > 0 ? dot : shown.Length;
            });
        }
    }

    /// <summary>加成專案來源 (S6.23, H1 A): which project, which of its folders, and what it means.</summary>
    private void AskSource(ExplorerSourceAsk ask)
    {
        string what = ask.Items.Count == 1 ? ask.Items[0].Name : string.Format(CultureInfo.CurrentCulture, T("explorer.n_items"), ask.Items.Count);
        string text = string.Format(CultureInfo.CurrentCulture,
            T(ask.Inside ? "explorer.source.ask" : ask.Folder is null ? "explorer.source.no_folder" : "explorer.source.ask_copy"), what, ask.Project.Name);
        if (ask.Left > 0) text += string.Format(CultureInfo.CurrentCulture, T("explorer.source.left"), ask.Left);
        var controls = new List<Control>();
        if (!ask.Inside || ask.Projects.Count > 1)
            controls.Add(Choice(Names.SourceProject, "explorer.source.project", ask.Projects, p => p.Name, ask.Project, _vm.ChooseSourceProject));
        if (ask.Folder is { } folder)
            controls.Add(Choice(Names.SourceFolder, "explorer.source.folder", ask.Folders, f => Path.GetFileName(f.Path) + "  (" + f.Path + ")", folder, _vm.ChooseSourceFolder));
        controls.Add(ask.Inside || ask.Folder is not null
            ? Btn(Names.Action("source_yes"), ask.Inside ? "explorer.source.yes" : "explorer.source.yes_copy", LeafButtonKind.Primary, () => _vm.ConfirmSource(true))
            : Btn(Names.Action("source_project"), "explorer.source.open_project", LeafButtonKind.Primary, () => { _vm.OpenSourceProject(); return Task.CompletedTask; }));
        controls.Add(Btn(Names.Action("source_no"), "explorer.ask.cancel", LeafButtonKind.Secondary, () => _vm.ConfirmSource(false)));
        AskRow(text, controls.ToArray());
    }

    /// <summary>取消來源登記 (S6.24, N4 A): of which project, and what stays.</summary>
    private void AskUnsource(ExplorerUnsourceAsk ask)
    {
        string what = ask.Sources.Count == 1 ? Path.GetFileName(ask.Sources[0].Path) : string.Format(CultureInfo.CurrentCulture, T("explorer.n_items"), ask.Sources.Count);
        string text = string.Format(CultureInfo.CurrentCulture, T("projects.unsource.ask"), what, ask.Artifacts, ask.Notes);
        if (ask.Left > 0) text += string.Format(CultureInfo.CurrentCulture, T("explorer.unsource.left"), ask.Left);
        var controls = new List<Control>();
        if (ask.Projects.Count > 1)
            controls.Add(Choice(Names.SourceProject, "explorer.source.project", ask.Projects, p => p.Name, ask.Project, p => _ = _vm.ChooseUnsourceProject(p)));
        controls.Add(Btn(Names.Action("unsource_yes"), "projects.unsource.yes", LeafButtonKind.Primary, () => _vm.ConfirmUnsource(true)));
        controls.Add(Btn(Names.Action("unsource_no"), "projects.unsource.no", LeafButtonKind.Secondary, () => _vm.ConfirmUnsource(false)));
        AskRow(text, controls.ToArray());
    }

    private ComboBox Choice<TItem>(string name, string key, IReadOnlyList<TItem> items, Func<TItem, string> text, TItem chosen, Action<TItem> choose)
    {
        var box = new ComboBox { Name = name, ItemsSource = items.Select(text).ToList(), SelectedIndex = items.ToList().IndexOf(chosen), MinWidth = 160, MaxWidth = 420 };
        AutomationProperties.SetName(box, T(key));
        // the question is drawn again after a choice, so not while the box is still handling it
        box.SelectionChanged += (_, _) => { if (box.SelectedIndex is >= 0 and var i) Post(() => choose(items[i])); };
        return box;
    }

    /// <summary>S6.83e (R2-R4 A): the two questions of 永久刪除. Their buttons take no focus: Enter goes through the page's own
    /// handling, which waits a second in step 2 (R3 A).</summary>
    private void AskForever(ExplorerForeverAsk ask)
    {
        LeafButton B(string key, string textKey, LeafButtonKind kind, Func<Task> action, bool enabled = true)
        {
            var b = Btn(Names.Action(key), textKey, kind, action);
            b.Focusable = false;
            b.IsEnabled = enabled;
            return b;
        }
        string what = ask.Items.Count == 1 ? ask.Items[0].Name : string.Format(CultureInfo.CurrentCulture, T("explorer.n_items"), ask.Items.Count);
        if (ask.Step == 1)
        {
            AskRow(string.Format(CultureInfo.CurrentCulture, T("explorer.ask.forever"), what),
                B("forever_yes", "explorer.ask.forever.yes", LeafButtonKind.Primary, () => _vm.ConfirmForever(true)),
                B("forever_no", "explorer.ask.cancel", LeafButtonKind.Secondary, () => _vm.ConfirmForever(false)));
            return;
        }
        var names = string.Join("、", ask.Items.Take(10).Select(i => i.Name));
        if (ask.Items.Count > 10) names += string.Format(CultureInfo.CurrentCulture, T("explorer.ask.forever.more"), ask.Items.Count - 10);
        string size = ask.Size is { } s
            ? string.Format(CultureInfo.CurrentCulture, T("explorer.ask.forever.size"), s.Files, ExplorerLister.Size(s.Bytes))
            : T("explorer.ask.forever.counting");
        AskRow(T("explorer.ask.forever.final") + "\n" + names + "\n" + size,
            B("forever_final", "explorer.ask.forever.final.yes", LeafButtonKind.Primary, () => _vm.ConfirmForever(true), ask.Size is not null),
            B("forever_final_no", "explorer.ask.cancel", LeafButtonKind.Secondary, () => _vm.ConfirmForever(false)));
    }

    private void AskRow(string question, params Control[] controls)
    {
        var q = RecordsUi.Label("", question, LeafMetrics.Body, wrap: true, token: "Text");
        var box = new Border
        {
            CornerRadius = new CornerRadius(LeafMetrics.ButtonRadius), Padding = new Thickness(12, 8), BorderThickness = new Thickness(1),
            Child = new StackPanel { Spacing = 8, Children = { q, RecordsUi.Wrap(controls) } },
        };
        box[!Border.BackgroundProperty] = Leaf.Res("WarnSoft");
        box[!Border.BorderBrushProperty] = Leaf.Res("Border");
        _ask.Children.Add(box);
    }

    /// <summary>The action rail shows only what works now (E6 A).</summary>
    private void ShowRail()
    {
        if (!_vm.InProject)
        {
            ShowCommands();
            return;
        }
        var sel = _vm.Selected;
        string state = string.Join("|", sel.Select(s => s.FullPath)) + "#" + _vm.Folder + "#" + _vm.Access + _vm.Scope?.Archived + "#" + _vm.CanPaste + "#" + _vm.CanAddSource + "#" + _vm.CanCancelSource + "#" + _vm.IsHome + "#" + _vm.Grants.Folders.Count + "#" + string.Join("|", _vm.Quick.Pinned);
        if (state == _railState) return;
        _railState = state;
        _railItems.Children.Clear();
        foreach (var c in RailControls()) _railItems.Children.Add(c);
        _rail.IsVisible = _railItems.Children.Count > 0;
    }

    private IEnumerable<Control> RailControls()
    {
        var sel = _vm.Selected;
        bool change = _vm.CanChange;
        if (sel.Count > 0)
        {
            yield return Action("open", sel.Count == 1 && sel[0].IsFolder ? "explorer.act.open_here" : "explorer.act.open", () => _vm.Open(sel[0]), sel.Count == 1);
            if (_vm.OpenWithChoices() is { Count: > 0 } choices)
            {
                var with = Btn(Names.Action("open_with"), "explorer.act.open_with", LeafButtonKind.Secondary, () => Task.CompletedTask);
                var flyout = new MenuFlyout();
                foreach (string w in choices) flyout.Items.Add(Menu(T("explorer.with." + w), () => { _vm.OpenWith(w); return Task.CompletedTask; }));
                with.Flyout = flyout;
                yield return with;
            }
            if (_vm.CanAddSource) yield return Action("source", "explorer.act.source", () => _vm.AskSource());
            if (_vm.CanCancelSource) yield return Action("unsource", "explorer.act.unsource", () => _vm.AskUnsource());
            if (!_vm.IsHome && change) yield return Action("cut", "explorer.act.cut", () => { _vm.Cut(); return Task.CompletedTask; });
            yield return Action("copy", "explorer.act.copy", () => { _vm.Copy(); return Task.CompletedTask; });
            if (_vm.CanPaste && change) yield return Action("paste", "explorer.act.paste", () => _vm.Paste());
            if (!_vm.IsHome && change && sel.Count == 1) yield return Action("rename", "explorer.act.rename", () => { _vm.StartRename(); return Task.CompletedTask; });
            if (!_vm.IsHome && change) yield return Action("delete", "explorer.act.delete", () => { _vm.AskDelete(); return Task.CompletedTask; });
            if (_vm.CanDeleteForever) yield return Action("forever", "explorer.act.forever", () => { _vm.AskForever(); return Task.CompletedTask; });          // S6.83e (R1 A)
            yield return Action("copy_path", "explorer.act.copy_path", CopyPaths);
            if (sel.Count == 1 && sel[0].IsFolder && !_vm.Quick.IsPinned(sel[0].FullPath))
                yield return Action("pin", "explorer.pin", () => { _vm.Pin(sel[0].FullPath); return Task.CompletedTask; });
            if (sel.Count == 1) yield return Action("properties", "explorer.act.properties", () => _vm.ShowProperties());
        }
        else if (!_vm.IsHome)
        {
            if (change)
            {
                yield return Action("new_folder", "explorer.act.new_folder", () => _vm.NewFolder());
                if (_vm.CanPaste) yield return Action("paste", "explorer.act.paste", () => _vm.Paste());
            }
            if (_vm.Folder is { } f && !_vm.Quick.IsPinned(f)) yield return Action("pin_here", "explorer.pin.here", () => { _vm.Pin(f); return Task.CompletedTask; });
        }
        if (_vm.IsHome) yield break;
        // E6 A: say why changes do not work here, and how to allow them
        switch (_vm.Access)
        {
            case FolderAccess.ReadOnly when _vm.Scope is { } scope:
                yield return Note(Names.ReadOnly, T(scope.Archived ? "explorer.scope.archived.short" : "explorer.scope.read_only.short"));
                break;
            case FolderAccess.ReadOnly:
                yield return Note(Names.ReadOnly, T("explorer.read_only"));
                yield return Action("grant", "explorer.grant.ask", () => { _vm.AskGrant(); return Task.CompletedTask; });
                break;
            case FolderAccess.Blocked:
                yield return Note(Names.ReadOnly, T("explorer.blocked"));
                break;
            case FolderAccess.Granted:
                yield return Note("", T("explorer.granted"));
                yield return Action("revoke", "explorer.grant.revoke", () => { _vm.Revoke(); return Task.CompletedTask; });
                break;
            case FolderAccess.Project:
                yield return Note("", T("explorer.project_writable"));
                break;
        }
    }

    private Control Note(string name, string text)
    {
        var t = RecordsUi.Label(name, text, LeafMetrics.Small, token: "Muted");
        t.Margin = new Thickness(6, 0);
        return t;
    }

    private LeafButton Action(string key, string textKey, Func<Task> action, bool enabled = true)
    {
        var b = Btn(Names.Action(key), textKey, LeafButtonKind.Secondary, action);
        b.IsVisible = enabled;
        return b;
    }

    private async Task CopyPaths()
    {
        string text = string.Join(Environment.NewLine, _vm.Selected.Select(s => s.FullPath));
        if (CopyText is { } copy) await copy(text);
    }

    /// <summary>S6.83e (Q6, Q8 A): right click. On an item (selected first when it was not): a row of buttons for 剪下, 複製, 貼上,
    /// 改名 and 刪除, then the actions in groups with their keys; on the empty part: 新增, 貼上, 檢視, 排序, 重新整理 and the folder's
    /// own. Only what works now is there (E6 A).</summary>
    private void OpenContextMenu(object? source)
    {
        var item = ItemFrom(source);
        if (item is not null && !_vm.Selected.Contains(item)) _vm.Select([item]);
        if (item is null && _vm.Selected.Count > 0) _vm.Select([]);
        var menu = MenuFor(item is not null);
        if (menu.Items.Count == 0) return;
        LastMenu = menu;
        menu.Open(_center);
    }

    /// <summary>The last menu opened by a right click (tests).</summary>
    internal ContextMenu? LastMenu { get; private set; }

    /// <summary>Opens the right-click menu as a right click on <paramref name="item"/> would (null: the empty part) (tests).</summary>
    internal ContextMenu? RightClick(ExplorerItem? item)
    {
        if (item is not null && !_vm.Selected.Contains(item)) _vm.Select([item]);
        if (item is null && _vm.Selected.Count > 0) _vm.Select([]);
        var menu = MenuFor(item is not null);
        LastMenu = menu.Items.Count == 0 ? null : menu;
        return LastMenu;
    }

    // ------------------------------------------------------------------ dragging (E4 A)

    private void HookDrag(Control list)
    {
        list.AddHandler(PointerPressedEvent, (_, e) =>
        {
            _dragging = false;
            if (list is ListBox box && PressForBox(box, e)) { _press = null; return; }          // S6.83g (G2 A)
            if ((e.Source as Visual)?.FindAncestorOfType<TextBox>(includeSelf: true) is not null) { _press = null; return; }          // the name box of a rename
            if ((e.Source as Visual)?.FindAncestorOfType<CheckBox>(includeSelf: true) is not null) { _press = null; return; }          // S6.83h (H3 A): the box of an item
            _press = e.GetCurrentPoint(list).Properties.IsLeftButtonPressed && ItemFrom(e.Source) is { } item
                ? (e.GetPosition(this), _vm.Selected.Contains(item) ? _vm.Selected : [item]) : null;
            _pressArgs = _press is null ? null : e;          // VW0b (B6 A): Windows' drag needs the press
        }, RoutingStrategies.Tunnel);
        list.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (_box is { } drawn) { MoveBox(e.GetPosition(drawn.List)); return; }
            if (_press is not { } p || _vm.IsHome) return;
            var d = e.GetPosition(this) - p.Start;
            if (!_dragging && Math.Abs(d.X) + Math.Abs(d.Y) > 12)
            {
                _dragging = true;
                Cursor = new Cursor(StandardCursorType.DragMove);
            }
            if (!_dragging) return;
            _dragPointer = e.Pointer;          // V1.0.0 X3 A: kept by the list when a held folder opens
            _dragList = list;
            var inWindow = e.GetPosition(TopLevel.GetTopLevel(this) ?? (Visual)this);
            DragOutIfOutside(inWindow, p.Items);          // VW0b (B6 A)
            if (!_draggingOut) DragOver(inWindow, e.GetPosition(this), p.Items, e.KeyModifiers);
        }, RoutingStrategies.Tunnel);
        list.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (_box is not null) { EndBox(e.Pointer); return; }
            EndDrag(e);
        }, RoutingStrategies.Tunnel);
    }

    private void EndDrag(PointerReleasedEventArgs e)
    {
        var press = _press;
        bool dragging = _dragging;
        _press = null;
        _dragging = false;
        Cursor = Cursor.Default;
        EndDragLook();
        if (!dragging || press is null) return;
        // the whole window: the left pane of the project view is not inside this control
        var all = TopLevel.GetTopLevel(this) ?? (InputElement)this;
        var hit = all.InputHitTest(e.GetPosition(all)) as Visual;
        for (var v = hit; v is not null; v = v.GetVisualParent())
        {
            if (v is Control c && DropFolder(c) is { } folder)
            {
                if (CanDropOn(press.Value.Items, folder, (e.KeyModifiers & KeyModifiers.Control) != 0))
                    _ = _vm.Drop(press.Value.Items, folder, copy: (e.KeyModifiers & KeyModifiers.Control) != 0);
                return;
            }
        }
    }

    /// <summary>The folder under a drag from Windows, when it can take a copy (null: it cannot). The answer is only ever
    /// "copy", so the other program never removes its files.</summary>
    private string? OverFromWindows(DragEventArgs e)
    {
        string? folder = null;
        var all = TopLevel.GetTopLevel(this) ?? (InputElement)this;
        if (e.DataTransfer.Contains(DataFormat.File) && (e.DragEffects & DragDropEffects.Copy) != 0)
            for (var v = all.InputHitTest(e.GetPosition(all)) as Visual; v is not null && folder is null; v = v.GetVisualParent())
                folder = v is Control c && DropFolder(c) is { } f ? f : ReferenceEquals(v, _center) ? _vm.Folder : null;
        if (folder is not null && !_vm.Policy.CanWrite(folder)) folder = null;
        e.DragEffects = folder is null ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
        return folder;
    }

    private readonly Dictionary<Control, string> _dropTargets = new();

    private void MakeDropTarget(Control c, string folder)
    {
        _dropTargets[c] = folder;
        c.DetachedFromVisualTree += (_, _) => _dropTargets.Remove(c);
        c.PointerReleased += (_, e) => { if (_dragging) EndDrag(e); };
    }

    private string? DropFolder(Control c) => _dropTargets.TryGetValue(c, out var f) ? f : null;

    /// <summary>Drops <paramref name="items"/> on <paramref name="folder"/> as a drag would (tests).</summary>
    public Task DropForTest(IReadOnlyList<ExplorerItem> items, string folder, bool copy) => _vm.Drop(items, folder, copy);

    // ------------------------------------------------------------------ keyboard (E6 A)

    /// <summary>S6.69: the mouse's side buttons go through the folders gone through, as Alt+←／→.</summary>
    internal void SideButton(bool back) => _ = back ? _vm.Back() : _vm.Forward();

    private void OnKey(object? sender, KeyEventArgs e)
    {
        bool inText = e.Source is TextBox;
        bool ctrl = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Alt)) == KeyModifiers.Control, alt = (e.KeyModifiers & KeyModifiers.Alt) != 0;
        bool handled = true;
        switch (e.Key)
        {
            case Key.Left when alt: _ = _vm.Back(); break;
            case Key.Right when alt: _ = _vm.Forward(); break;
            case Key.Up when alt: _ = _vm.Up(); break;
            case Key.L when ctrl: StartAddress(); break;
            case Key.F when ctrl: _search.Focus(); _search.SelectAll(); break;
            case Key.F5: _ = _vm.Refresh(); break;
            case Key.C when ctrl && (e.KeyModifiers & KeyModifiers.Shift) != 0 && !inText: _ = CopyPaths("full"); break;          // S6.83h (H8 A)
            case Key.Escape when _dragging: CancelDrag(); break;          // S6.83f (Q5 A)
            case Key.Escape when _box is not null: EndBox(null); break;          // S6.83g (G2 A)
            case Key.Escape when !inText: _vm.Escape(); break;
            case Key.Back when !inText: _ = _vm.Up(); break;
            case Key.F2 when !inText: _vm.StartRename(); break;
            case Key.Enter when _vm.AskingForever is not null: _ = _vm.EnterForever(); break;          // S6.83e (R2, R3 A)
            case Key.Delete when !inText && (e.KeyModifiers & KeyModifiers.Shift) != 0: _vm.AskForever(); break;
            case Key.Delete when !inText: _vm.AskDelete(); break;
            case Key.Enter when _hits.IsKeyboardFocusWithin: _vm.OpenHit(_hits.SelectedItem as ExplorerHit); break;
            case Key.Enter when !inText && e.Source is not Button && _vm.Selected.Count == 1: _ = _vm.Open(_vm.Selected[0]); break;
            case Key.A when ctrl && !inText: _vm.SelectAll(); break;
            case Key.C when ctrl && !inText: _vm.Copy(); break;
            case Key.X when ctrl && !inText: _vm.Cut(); break;
            case Key.V when ctrl && !inText: _ = _vm.Paste(); break;
            case Key.N when ctrl && (e.KeyModifiers & KeyModifiers.Shift) != 0: _ = _vm.NewFolder(); break;
            case Key.Z when ctrl && !inText: _ = _vm.Undo(); break;          // S6.83f (F5 A)
            case Key.Y when ctrl && !inText: _ = _vm.Redo(); break;          // S6.83g (G4 A)
            default: handled = false; break;
        }
        if (handled) e.Handled = true;
    }

    // ------------------------------------------------------------------ helpers

    private static ColumnDefinitions Columns() => new("*,140,130,80");

    private ExplorerItem? ItemFrom(object? source)
    {
        for (var v = source as Visual; v is not null; v = v.GetVisualParent())
        {
            if (v is Control { Tag: ExplorerItem item }) return item;
            if (v is ListBoxItem { DataContext: ExplorerItem di }) return di;
        }
        return null;
    }

    private Button SortButton(string by, string key)
    {
        var b = new Button { Name = Names.Sort(by), Content = T(key), Tag = by, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0, 4), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = by == "size" ? HorizontalAlignment.Right : HorizontalAlignment.Left };
        b[!Button.ForegroundProperty] = Leaf.Res("Muted");
        AutomationProperties.SetName(b, T(key));
        b.Click += (_, _) => _vm.Sort(by);
        return b;
    }

    private TextBlock Heading(string text)
    {
        var h = RecordsUi.Label("", text, LeafMetrics.Label, token: "Muted");
        h.FontWeight = FontWeight.SemiBold;
        h.Margin = new Thickness(8, 10, 0, 2);
        return h;
    }

    /// <summary>Two lines. With a picture the second one is a path: its last folders stay when it is too long (D3 A).</summary>
    private static Panel Line(string main, string sub, string? glyph = null)
    {
        var a = RecordsUi.Label("", main, LeafMetrics.Small);
        a.FontWeight = FontWeight.SemiBold;
        a.TextTrimming = TextTrimming.CharacterEllipsis;
        var b = RecordsUi.Label("", sub, LeafMetrics.Small, token: "Muted");
        b.TextTrimming = glyph is null ? TextTrimming.CharacterEllipsis : TextTrimming.LeadingCharacterEllipsis;
        Panel panel = new StackPanel { Spacing = 1, Children = { a, b } };
        if (glyph is not null) panel = RecordsUi.WithIcon(glyph, panel, 20);
        panel.Background = Brushes.Transparent;
        AutomationProperties.SetName(panel, main);
        return panel;
    }

    private static Border Card(Control child, double padding = 0)
    {
        var b = new Border { CornerRadius = new CornerRadius(LeafMetrics.RowRadius * 2), ClipToBounds = true, Child = child, Padding = new Thickness(padding) };
        b[!Border.BackgroundProperty] = Leaf.Res("Card");
        return b;
    }

    private static void Place(Grid g, int column, Control c)
    {
        Grid.SetColumn(c, column);
        g.Children.Add(c);
    }

    private MenuItem Menu(string text, Func<Task> action)
    {
        var item = new MenuItem { Header = text.Replace("_", "__", StringComparison.Ordinal) };
        item.Click += (_, _) => _ = action();
        return item;
    }

    private LeafButton Icon(string name, string key, string glyph, Func<Task> action)
    {
        var b = new LeafButton(LeafButtonKind.Icon, T(key), glyph, _prefs, _english) { Name = name };
        AutomationProperties.SetName(b, T(key));
        b.Click += (_, _) => _ = action();
        return b;
    }

    private LeafButton Btn(string name, string key, LeafButtonKind kind, Func<Task> action) =>
        RecordsUi.Button(name, T(key), kind, _prefs, _english, () => _ = action());

    private static void Post(Action a) => Avalonia.Threading.Dispatcher.UIThread.Post(a);

    private string T(string key) => _vm.T(key);
}
