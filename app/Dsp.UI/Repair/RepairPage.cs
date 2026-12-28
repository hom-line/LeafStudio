using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using AvaloniaGrid = Avalonia.Controls.Grid;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Shell.UI.Collection;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Workspace;

namespace DuplexScanPDF.Shell.UI.Repair;

/// <summary>② 補缺與編輯 (S4_2_REPAIR_SPEC 4): sources, order and history at the top; the document's thumbnails and
/// the supplement thumbnails on the left; the current page with its objects in the middle; the object panel and the
/// output settings on the right; the status line at the bottom. The view model keeps the state, so a language
/// change rebuilds this page without losing the work.
/// Stage 2 contract: the constructor, <see cref="ViewModel"/>, <see cref="Grid"/>, <see cref="SupplementGrid"/>,
/// <see cref="Canvas"/>, the control's Name and the names in <see cref="Names"/> are fixed (Shell.Tests T27-T31);
/// the layout is the work of branch gemini/s4.2-ui.</summary>
public sealed class RepairPage : UserControl
{
    /// <summary>Names of the controls the tests look for.</summary>
    public static class Names
    {
        public const string Page = "RepairPage";
        public const string ChooseFolder = "RepairChooseFolder", AddFiles = "RepairAddFiles", ChooseSupplement = "RepairChooseSupplement";
        public const string OrderDuplex = "RepairOrderDuplex", OrderDirect = "RepairOrderDirect", AllowOdd = "RepairAllowOdd";
        public const string Undo = "RepairUndo", Redo = "RepairRedo", Reset = "RepairReset";
        public const string Pages = "RepairPages", Supplement = "RepairSupplement", InsertAfterCurrent = "RepairInsertAfterCurrent";
        public const string DeletePages = "RepairDeletePages", DuplicatePages = "RepairDuplicatePages";
        public const string Canvas = "RepairCanvas", AddPicture = "RepairAddPicture", AddShape = "RepairAddShape";
        public const string Stroke = "RepairStroke", Fill = "RepairFill", StrokeWidth = "RepairStrokeWidth", StrokeStyle = "RepairStrokeStyle";
        public const string Opacity = "RepairOpacity", RemoveObject = "RepairRemoveObject";
        public const string OutputFolder = "RepairOutputFolder", OutputName = "RepairOutputName", Export = "RepairExport", Cancel = "RepairCancel";
        public const string Status = "RepairStatus";
        // S4.10 R4 (contract _handoff/S4_10_R4_CODEX_DISPATCH_zh_TW.md 3): the flow layout's new parts
        public const string SourceBar = "RepairSourceBar", Tools = "RepairTools", PageActions = "RepairPageActions";
        public const string SupplementActions = "RepairSupplementActions", CanvasArea = "RepairCanvasArea";
        public const string Rail = "RepairRail", OrderIcon = "RepairOrderIcon", StyleIcon = "RepairStyleIcon";
        public const string Busy = "RepairBusy", Progress = "RepairProgress", ProgressText = "RepairProgressText";
        /// <summary>The rail's segments, left to right.</summary>
        public const int RailOrder = 0, RailStyle = 1, RailOutput = 2;
        /// <summary>The source bar's buttons, in Tab order.</summary>
        public static readonly IReadOnlyList<string> SourceItems = [ChooseFolder, AddFiles, ChooseSupplement];
        /// <summary>The tool pill's icon buttons, in Tab order.</summary>
        public static readonly IReadOnlyList<string> ToolItems = [Undo, Redo, Reset, AddPicture, AddShape, RemoveObject];
        /// <summary>The icon buttons under the two lists, in Tab order.</summary>
        public static readonly IReadOnlyList<string> PageItems = [DeletePages, DuplicatePages, InsertAfterCurrent];
        /// <summary>Which segment holds which old control.</summary>
        public static readonly IReadOnlyDictionary<string, int> SegmentOf = new Dictionary<string, int>
        {
            [OrderDuplex] = RailOrder, [OrderDirect] = RailOrder, [AllowOdd] = RailOrder,
            [Stroke] = RailStyle, [Fill] = RailStyle, [StrokeWidth] = RailStyle, [StrokeStyle] = RailStyle, [Opacity] = RailStyle,
            [OutputFolder] = RailOutput, [OutputName] = RailOutput,
        };
    }

    private readonly Func<string, string> _t;
    private readonly Button _chooseFolderBtn, _addFilesBtn, _chooseSupplementBtn;
    private readonly RadioButton _orderDuplex, _orderDirect;
    private readonly CheckBox _allowOdd;
    private readonly Button _undoBtn, _redoBtn, _resetBtn;

    private readonly Button _insertAfterCurrentBtn, _deletePagesBtn, _duplicatePagesBtn;

    private readonly Button _addPictureBtn, _addShapeBtn, _removeObjectBtn;
    private readonly ComboBox _strokeBox, _fillBox, _strokeStyleBox;
    private readonly NumericUpDown _strokeWidthBox, _opacityBox;

    private readonly TextBox _outputFolderBox, _outputNameBox;
    private readonly Button _exportBtn, _cancelBtn;
    private readonly TextBlock _status;
    private readonly ProgressBar _progress;
    private readonly TextBlock _progressText;
    private readonly ActionRail _rail;
    private readonly OrderStateIcon _orderIcon;
    private readonly ShapeStyleIcon _styleIcon;
    private readonly Control _busyStrip;
    private readonly StackPanel _optionParking = new() { Width = 0, Height = 0, ClipToBounds = true };
    private readonly List<(Border Host, Control Options)> _parkedOptions = [];

    private readonly List<Control> _busyControls = [];
    private bool _syncing;

    public RepairPage(RepairViewModel vm, Func<string, string> text, string title, ThumbnailCache thumbnails,
        UiPrefs? prefs = null, bool english = false)
        : this(vm, text, title, thumbnails, prefs, english, null) { }

    internal RepairPage(RepairViewModel vm, Func<string, string> text, string title, ThumbnailCache thumbnails,
        UiPrefs? prefs, bool english, ShellViewModel? shell)
    {
        ViewModel = vm;
        _t = text;
        Prefs = prefs;
        English = english;
        Name = Names.Page;

        Grid = new PageGrid(thumbnails) { Name = Names.Pages, Text = _t, Width = 300 };
        SupplementGrid = new PageGrid(thumbnails) { Name = Names.Supplement, Text = _t, Width = 300 };
        AutomationProperties.SetName(Grid, _t("workspace.pages"));
        AutomationProperties.SetName(SupplementGrid, _t("workspace.supplement"));
        Canvas = new PageCanvas(vm.EngineSource, vm.AlgoSource) { Name = Names.Canvas };
        AutomationProperties.SetName(Canvas, _t("workspace.page_canvas"));

        // ---- Top panel (Sources, order, supplement, history)
        var top = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 12) };

        var titleBlock = new TextBlock
        {
            Text = title,
            [!TextBlock.FontSizeProperty] = LeafType.Of(24),
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 6),
        };
        top.Children.Add(titleBlock);

        // Source buttons and the editing tools share one horizontal row.
        var row1 = new AvaloniaGrid { Name = Names.SourceBar, ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var sources = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        _chooseFolderBtn = new LeafButton(LeafButtonKind.Primary, _t("collection.choose_folder"), "open", Prefs, English) { Name = Names.ChooseFolder };
        _chooseFolderBtn.Click += async (_, _) => await ChooseFolderClicked();
        sources.Children.Add(_chooseFolderBtn);
        _busyControls.Add(_chooseFolderBtn);

        _addFilesBtn = new LeafButton(LeafButtonKind.Icon, _t("repair.r4.add_files"), "add-file", Prefs, English) { Name = Names.AddFiles };
        _addFilesBtn.Click += async (_, _) => await AddFilesClicked();
        sources.Children.Add(_addFilesBtn);
        _busyControls.Add(_addFilesBtn);

        _orderDuplex = new RadioButton { Name = Names.OrderDuplex, Content = _t("collection.order.duplex"), GroupName = "RepairOrderGroup", IsChecked = ViewModel.Shared.Order == CollectionOrder.Duplex };
        _orderDirect = new RadioButton { Name = Names.OrderDirect, Content = _t("collection.order.direct"), GroupName = "RepairOrderGroup", IsChecked = ViewModel.Shared.Order == CollectionOrder.Direct };
        _orderDuplex.IsCheckedChanged += async (_, _) =>
        {
            if (_syncing || _orderDuplex.IsChecked != true || ViewModel.Shared.Order == CollectionOrder.Duplex) return;
            var current = CaptureDocument();
            if (await MayRebuild() && current()) await ViewModel.Shared.SetOrder(CollectionOrder.Duplex);
            else ResetChoices();
        };
        _orderDirect.IsCheckedChanged += async (_, _) =>
        {
            if (_syncing || _orderDirect.IsChecked != true || ViewModel.Shared.Order == CollectionOrder.Direct) return;
            var current = CaptureDocument();
            if (await MayRebuild() && current()) await ViewModel.Shared.SetOrder(CollectionOrder.Direct);
            else ResetChoices();
        };
        _busyControls.Add(_orderDuplex);
        _busyControls.Add(_orderDirect);

        _allowOdd = new CheckBox { Name = Names.AllowOdd, Content = _t("collection.allow_odd"), IsChecked = ViewModel.Shared.AllowOdd };
        _allowOdd.IsCheckedChanged += async (_, _) =>
        {
            if (_syncing || (_allowOdd.IsChecked == true) == ViewModel.Shared.AllowOdd) return;
            var current = CaptureDocument();
            if (await MayRebuild() && current()) await ViewModel.Shared.SetAllowOdd(_allowOdd.IsChecked == true);
            else ResetChoices();
        };
        _busyControls.Add(_allowOdd);

        // Order controls are placed in the first rail segment below.

        _undoBtn = new LeafButton(LeafButtonKind.Icon, _t("repair.undo"), "undo", Prefs, English) { Name = Names.Undo };
        _undoBtn.Click += (_, _) => ViewModel.Undo();
        _redoBtn = new LeafButton(LeafButtonKind.Icon, _t("repair.redo"), "redo", Prefs, English) { Name = Names.Redo };
        _redoBtn.Click += (_, _) => ViewModel.Redo();
        _resetBtn = new LeafButton(LeafButtonKind.Icon, _t("repair.reset"), "reset", Prefs, English) { Name = Names.Reset };
        _resetBtn.Click += (_, _) => ViewModel.Reset();
        _busyControls.Add(_undoBtn);
        _busyControls.Add(_redoBtn);
        _busyControls.Add(_resetBtn);
        _chooseSupplementBtn = new LeafButton(LeafButtonKind.Icon, _t("repair.choose_supplement"), "supplement", Prefs, English) { Name = Names.ChooseSupplement };
        _chooseSupplementBtn.Click += async (_, _) => await ChooseSupplementClicked();
        sources.Children.Add(_chooseSupplementBtn);
        _busyControls.Add(_chooseSupplementBtn);
        row1.Children.Add(sources);
        top.Children.Add(row1);

        // ---- Left panel: Pages grid and Supplement grid
        var left = new AvaloniaGrid
        {
            Width = 300,
            RowDefinitions = new RowDefinitions("3*,Auto,*,Auto"),
        };

        AvaloniaGrid.SetRow(Grid, 0);
        left.Children.Add(Grid);

        var pageActions = new StackPanel { Name = Names.PageActions, Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 8) };
        _deletePagesBtn = new LeafButton(LeafButtonKind.Icon, _t("repair.delete_pages"), "delete", Prefs, English) { Name = Names.DeletePages };
        _deletePagesBtn.Click += async (_, _) =>
        {
            var current = CaptureDocument();
            if (await ConfirmDelete() && current()) ViewModel.DeleteSelected();
        };
        _duplicatePagesBtn = new LeafButton(LeafButtonKind.Icon, _t("repair.duplicate_pages"), "duplicate", Prefs, English) { Name = Names.DuplicatePages };
        _duplicatePagesBtn.Click += (_, _) => ViewModel.DuplicateSelected();
        pageActions.Children.Add(_deletePagesBtn);
        pageActions.Children.Add(_duplicatePagesBtn);
        _busyControls.Add(_deletePagesBtn);
        _busyControls.Add(_duplicatePagesBtn);
        AvaloniaGrid.SetRow(pageActions, 1);
        left.Children.Add(pageActions);

        AvaloniaGrid.SetRow(SupplementGrid, 2);
        left.Children.Add(SupplementGrid);

        var suppActions = new StackPanel { Name = Names.SupplementActions, Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        _insertAfterCurrentBtn = new LeafButton(LeafButtonKind.Icon, _t("repair.insert_after"), "insert-after", Prefs, English)
        { Name = Names.InsertAfterCurrent };
        _insertAfterCurrentBtn.Click += (_, _) => ViewModel.InsertSupplementAfterCurrent();
        suppActions.Children.Add(_insertAfterCurrentBtn);
        _busyControls.Add(_insertAfterCurrentBtn);
        AvaloniaGrid.SetRow(suppActions, 3);
        left.Children.Add(suppActions);

        // ---- Center panel: PageCanvas
        var centreBorder = new Border
        {
            Name = Names.CanvasArea,
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(12, 0),
            ClipToBounds = true,
            Child = Canvas,
        };
        centreBorder[!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("NcBar");
        // S4.13b: the document-info panel lies over the canvas area; the canvas stays the area's direct child (T79)
        var overlay = new Panel { Children = { centreBorder } };

        // ---- Tool capsule and the three rail option groups
        var tools = new StackPanel { Name = Names.Tools, Orientation = Orientation.Horizontal, Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        _addPictureBtn = new LeafButton(LeafButtonKind.Icon, _t("repair.add_picture"), "picture", Prefs, English) { Name = Names.AddPicture };
        _addPictureBtn.Click += async (_, _) => await AddPictureClicked();
        _addShapeBtn = new LeafButton(LeafButtonKind.Icon, _t("repair.r4.add_shape"), "shape", Prefs, English) { Name = Names.AddShape };

        // Shape Menu Flyout
        var shapeFlyout = new LeafMenuFlyout();
        string[] shapes = ["rect", "roundrect", "ellipse", "circle", "triangle", "diamond", "arrow", "line"];
        foreach (var shape in shapes)
        {
            string s = shape;
            var item = new MenuItem { Header = _t("repair.shape." + s) };
            item.Click += (_, _) => Canvas.BeginShape(s);
            shapeFlyout.Items.Add(item);
        }
        _addShapeBtn.Flyout = shapeFlyout;

        _busyControls.Add(_addPictureBtn);
        _busyControls.Add(_addShapeBtn);

        var styleOptions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var strokeColumn = new StackPanel { Spacing = 2 };
        var widthColumn = new StackPanel { Spacing = 2 };
        var opacityColumn = new StackPanel { Spacing = 2 };

        // Stroke and Fill
        string[] colors = ["#000000", "#ffffff", "#e53935", "#fb8c00", "#fdd835", "#43a047", "#1976d2", "#8e24aa", "#757575"];

        var strokeLabel = Label("repair.stroke");
        _strokeBox = new ComboBox
        {
            Name = Names.Stroke,
            Width = 128,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = colors,
            ItemTemplate = ColourTemplate(),
            SelectedItem = ViewModel.Style.Stroke
        };
        _strokeBox.SelectionChanged += (_, _) =>
        {
            if (_syncing || _strokeBox.SelectedItem is not string color) return;
            ViewModel.SetStroke(color);
        };
        _busyControls.Add(_strokeBox);

        var fillLabel = Label("repair.fill");
        var fillOptions = new List<string> { "" };
        fillOptions.AddRange(colors);
        _fillBox = new ComboBox
        {
            Name = Names.Fill,
            Width = 128,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = fillOptions,
            ItemTemplate = ColourTemplate(),
            SelectedItem = ViewModel.Style.Fill
        };
        _fillBox.SelectionChanged += (_, _) =>
        {
            if (_syncing || _fillBox.SelectedItem is not string color) return;
            ViewModel.SetFill(color);
        };
        _busyControls.Add(_fillBox);

        // StrokeWidth and Style
        var widthLabel = Label("repair.stroke_width");
        _strokeWidthBox = new NumericUpDown
        {
            Name = Names.StrokeWidth,
            Width = 100,
            Minimum = 1,
            Maximum = 50,
            Value = (decimal)ViewModel.Style.StrokeWidth,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _strokeWidthBox.ValueChanged += (_, _) =>
        {
            if (_syncing || !_strokeWidthBox.Value.HasValue) return;
            ViewModel.SetStrokeWidth((double)_strokeWidthBox.Value.Value);
        };
        _busyControls.Add(_strokeWidthBox);

        var styleLabel = Label("repair.stroke_style");
        _strokeStyleBox = new ComboBox
        {
            Name = Names.StrokeStyle,
            Width = 100,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = new[] { "solid", "dash", "dot" },
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((style, _) =>
                new TextBlock { Text = _t("repair.stroke_style." + style) }),
            SelectedItem = ViewModel.Style.StrokeStyle
        };
        _strokeStyleBox.SelectionChanged += (_, _) =>
        {
            if (_syncing || _strokeStyleBox.SelectedItem is not string style) return;
            ViewModel.SetStrokeStyle(style);
        };
        _busyControls.Add(_strokeStyleBox);

        var opacityLabel = Label("repair.opacity");
        _opacityBox = new NumericUpDown
        {
            Name = Names.Opacity,
            Width = 100,
            Minimum = 0,
            Maximum = 100,
            Value = ViewModel.Style.Opacity,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _opacityBox.ValueChanged += (_, _) =>
        {
            if (_syncing || !_opacityBox.Value.HasValue) return;
            ViewModel.SetOpacity((int)_opacityBox.Value.Value);
        };
        _busyControls.Add(_opacityBox);

        strokeColumn.Children.Add(OptionRow(strokeLabel, _strokeBox));
        strokeColumn.Children.Add(OptionRow(fillLabel, _fillBox));
        widthColumn.Children.Add(OptionRow(widthLabel, _strokeWidthBox));
        widthColumn.Children.Add(OptionRow(styleLabel, _strokeStyleBox));
        opacityColumn.Children.Add(OptionRow(opacityLabel, _opacityBox));

        _removeObjectBtn = new LeafButton(LeafButtonKind.Icon, _t("repair.remove_object"), "delete", Prefs, English) { Name = Names.RemoveObject };
        _removeObjectBtn.Click += (_, _) => ViewModel.RemoveSelectedObject();
        _busyControls.Add(_removeObjectBtn);
        foreach (var button in new[] { _undoBtn, _redoBtn, _resetBtn, _addPictureBtn, _addShapeBtn, _removeObjectBtn })
            tools.Children.Add(button);
        if (shell is not null)
        {
            tools.Children.Add(Components.DocumentInfoView.Attach(this, overlay, Grid, vm.Shared, shell, ShellViewModel.RepairKey));
            SupplementGrid.UseDocumentInfo(shell.DocInfo);
        }
        AvaloniaGrid.SetColumn(tools, 1);
        row1.Children.Add(tools);
        styleOptions.Children.Add(strokeColumn);
        styleOptions.Children.Add(widthColumn);
        styleOptions.Children.Add(opacityColumn);

        // Output settings
        var outputOptions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var outputFolderColumn = new StackPanel { Spacing = 2 };
        outputFolderColumn.Children.Add(Label("collection.output_folder"));
        _outputFolderBox = new TextBox { Name = Names.OutputFolder, Text = ViewModel.Shared.OutputFolder, Width = 185 };
        _outputFolderBox.LostFocus += (_, _) =>
        {
            if (_syncing) return;
            ViewModel.Shared.SetOutput(_outputFolderBox.Text ?? "", ViewModel.Shared.OutputName);
        };
        outputFolderColumn.Children.Add(_outputFolderBox);
        _busyControls.Add(_outputFolderBox);

        var outputNameColumn = new StackPanel { Spacing = 2 };
        outputNameColumn.Children.Add(Label("collection.output_name"));
        _outputNameBox = new TextBox { Name = Names.OutputName, Text = ViewModel.Shared.OutputName, Width = 140 };
        _outputNameBox.LostFocus += (_, _) =>
        {
            if (_syncing) return;
            ViewModel.Shared.SetOutput(ViewModel.Shared.OutputFolder, _outputNameBox.Text ?? "");
        };
        outputNameColumn.Children.Add(_outputNameBox);
        _busyControls.Add(_outputNameBox);
        outputOptions.Children.Add(outputFolderColumn);
        outputOptions.Children.Add(outputNameColumn);

        var orderOptions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        orderOptions.Children.Add(LeafSegments.Group(_orderDuplex, _orderDirect));
        orderOptions.Children.Add(_allowOdd);
        _orderIcon = new OrderStateIcon { Name = Names.OrderIcon, Width = 32, Height = 32, English = English,
            AnimationsEnabled = () => Prefs?.AnimationsEnabled ?? true };
        _orderIcon.SetState(ViewModel.Shared.Order, ViewModel.Shared.AllowOdd, animate: false);
        _styleIcon = new ShapeStyleIcon { Name = Names.StyleIcon, Width = 32, Height = 32, English = English,
            AnimationsEnabled = () => Prefs?.AnimationsEnabled ?? true };
        SyncStyleIcon(false);
        _rail = RepairRail.Create(ViewModel, _t, Prefs, _orderIcon, _styleIcon, orderOptions, styleOptions, outputOptions);

        _exportBtn = new LeafButton(LeafButtonKind.Primary, _t("collection.export"), "export", Prefs, English) { Name = Names.Export };
        _exportBtn.Click += async (_, _) => await ViewModel.Shared.Export();

        // ---- Bottom status bar
        var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };

        var busyPanel = new StackPanel { Name = Names.Busy, Orientation = Orientation.Horizontal, Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _progress = new ProgressBar { Name = Names.Progress, Minimum = 0, Maximum = 100, Width = 200, VerticalAlignment = VerticalAlignment.Center };
        _progressText = new TextBlock { Name = Names.ProgressText, Text = string.Format(_t("collection.r3.progress"), 0), VerticalAlignment = VerticalAlignment.Center };
        _progressText[!TextBlock.ForegroundProperty] = Leaf.Res("Text");
        _cancelBtn = new Button { Name = Names.Cancel, Content = _t("collection.cancel") };
        _cancelBtn.Click += (_, _) => ViewModel.Shared.Cancel();
        busyPanel.Children.Add(_progress);
        busyPanel.Children.Add(_progressText);
        busyPanel.Children.Add(_cancelBtn);
        _busyStrip = busyPanel;

        _status = new TextBlock
        {
            Name = Names.Status,
            Text = ViewModel.Status,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        bottom.Children.Add(_status);

        // ---- Assemble grid
        var body = new AvaloniaGrid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"),
            Margin = new Thickness(28, 24),
        };

        AvaloniaGrid.SetColumnSpan(top, 2);
        body.Children.Add(top);

        AvaloniaGrid.SetRow(left, 1);
        body.Children.Add(left);

        AvaloniaGrid.SetRow(overlay, 1);
        AvaloniaGrid.SetColumn(overlay, 1);
        body.Children.Add(overlay);

        var flow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 12, 0, 0) };
        flow.Children.Add(_rail);
        flow.Children.Add(_exportBtn);
        AvaloniaGrid.SetRow(flow, 2);
        AvaloniaGrid.SetColumnSpan(flow, 2);
        body.Children.Add(flow);

        AvaloniaGrid.SetRow(bottom, 3);
        AvaloniaGrid.SetColumnSpan(bottom, 2);
        body.Children.Add(bottom);
        body.Children.Add(_optionParking);

        Content = body;

        // ---- Event wire-up
        Grid.MoveRequested += (uids, slot) => ViewModel.MovePages(uids, slot);
        Grid.SelectionChanged += (_, _) =>
        {
            if (_syncing) return;
            ViewModel.SelectPages(Grid.SelectedUids);
        };
        SupplementGrid.SelectionChanged += (_, _) =>
        {
            if (_syncing) return;
            ViewModel.SelectSupplement(SupplementGrid.SelectedUids);
        };

        Canvas.ShapeDrawn += (shape, x, y, w, h, pts) => ViewModel.AddShape(shape, x, y, w, h, pts);
        Canvas.ObjectChanged += obj => ViewModel.UpdateObject(obj);
        Canvas.SelectionChanged += id => ViewModel.SelectObject(id);
        Canvas.DeleteRequested += id =>
        {
            ViewModel.SelectObject(id);
            ViewModel.RemoveSelectedObject();
        };

        OnDocumentChanged();
        Refresh();
    }

    // The page is rebuilt on a language change while the view models live on: it listens only while it is shown.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ViewModel.Document.Changed += OnDocumentChanged;
        ViewModel.PropertyChanged += OnVmChanged;
        ViewModel.Shared.PropertyChanged += OnSharedVmChanged;
        _orderIcon.SetState(ViewModel.Shared.Order, ViewModel.Shared.AllowOdd, animate: false);
        SyncStyleIcon(false);
        OnDocumentChanged();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ViewModel.Document.Changed -= OnDocumentChanged;
        ViewModel.PropertyChanged -= OnVmChanged;
        ViewModel.Shared.PropertyChanged -= OnSharedVmChanged;
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>Selections made through the view model (or kept across undo) show in the grids.</summary>
    private void SyncGridSelection()
    {
        bool was = _syncing;
        _syncing = true;
        try
        {
            if (!Grid.SelectedUids.SequenceEqual(ViewModel.SelectedPages)) Grid.SelectUids(ViewModel.SelectedPages);
            if (!SupplementGrid.SelectedUids.SequenceEqual(ViewModel.SelectedSupplement)) SupplementGrid.SelectUids(ViewModel.SelectedSupplement);
        }
        finally
        {
            _syncing = was;
        }
    }

    public RepairViewModel ViewModel { get; }
    public UiPrefs? Prefs { get; }
    public bool English { get; }
    /// <summary>The document's pages.</summary>
    public PageGrid Grid { get; }
    /// <summary>The supplement pages.</summary>
    public PageGrid SupplementGrid { get; }
    /// <summary>The current page with its objects.</summary>
    public PageCanvas Canvas { get; }

    /// <summary>A colour as a swatch and its code; "" (no fill) as words.</summary>
    private Avalonia.Controls.Templates.FuncDataTemplate<string> ColourTemplate() => new((colour, _) =>
    {
        if (string.IsNullOrEmpty(colour)) return new TextBlock { Text = _t("repair.fill.none") };
        var swatch = new Border
        {
            Width = 16, Height = 16, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)),
            Background = Color.TryParse(colour, out var c) ? new SolidColorBrush(c) : null,
        };
        return new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { swatch, new TextBlock { Text = colour, VerticalAlignment = VerticalAlignment.Center } },
        };
    });

    private TextBlock Label(string key)
    {
        var t = new TextBlock { Text = _t(key), Margin = new Thickness(0, 4, 0, 0) };
        t.Classes.Add("muted");
        return t;
    }

    private static StackPanel OptionRow(TextBlock label, Control control)
    {
        label.VerticalAlignment = VerticalAlignment.Center;
        label.Margin = new Thickness(0);
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center, Children = { label, control } };
    }

    private void OnDocumentChanged()
    {
        _syncing = true;
        try
        {
            Grid.SetPages(ViewModel.Document.Pages);
            SupplementGrid.SetPages(ViewModel.Document.Supplement);
            SyncGridSelection();

            var cur = ViewModel.Document.Pages.Count > 0 ?
                ViewModel.Document.Pages[Math.Clamp(ViewModel.Document.CurrentPage, 1, ViewModel.Document.Pages.Count) - 1] : null;
            Canvas.Show(cur, ViewModel.Document.Objects);
            Canvas.SelectObject(ViewModel.SelectedObject);
        }
        finally
        {
            _syncing = false;
        }

        Refresh();
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(RepairViewModel.Status):
                _status.Text = ViewModel.Status;
                break;
            case nameof(RepairViewModel.SelectedPages):
            case nameof(RepairViewModel.SelectedSupplement):
                SyncGridSelection();
                break;
            case nameof(RepairViewModel.SelectedObject):
                Canvas.SelectObject(ViewModel.SelectedObject);
                SyncStyleControls();
                break;
            case nameof(RepairViewModel.Style):
                SyncStyleControls();
                SyncStyleIcon();
                break;
            case nameof(RepairViewModel.CanUndo):
                _undoBtn.IsEnabled = !ViewModel.Shared.Busy && ViewModel.CanUndo;
                break;
            case nameof(RepairViewModel.CanRedo):
                _redoBtn.IsEnabled = !ViewModel.Shared.Busy && ViewModel.CanRedo;
                break;
        }

        Refresh();
    }

    private void OnSharedVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(CollectionViewModel.Status):
                if (!string.IsNullOrEmpty(ViewModel.Shared.Status))
                {
                    _status.Text = ViewModel.Shared.Status;
                }
                break;
            case nameof(CollectionViewModel.OutputFolder):
                if (!_syncing) _outputFolderBox.Text = ViewModel.Shared.OutputFolder;
                break;
            case nameof(CollectionViewModel.OutputName):
                if (!_syncing) _outputNameBox.Text = ViewModel.Shared.OutputName;
                break;
            case nameof(CollectionViewModel.Progress):
                if (ViewModel.Shared.Progress.Total > 0)
                {
                    _progress.Value = (double)ViewModel.Shared.Progress.Done / ViewModel.Shared.Progress.Total * 100;
                }
                else
                {
                    _progress.Value = 0;
                }
                _progressText.Text = string.Format(_t("collection.r3.progress"), (int)Math.Round(_progress.Value));
                if ((ViewModel.Shared.Busy && ViewModel.Shared.Progress.Total > 0) != (_rail.Busy is not null)) Refresh();
                break;
            case nameof(CollectionViewModel.Order):
                if (!_syncing)
                {
                    _orderDuplex.IsChecked = ViewModel.Shared.Order == CollectionOrder.Duplex;
                    _orderDirect.IsChecked = ViewModel.Shared.Order == CollectionOrder.Direct;
                }
                _orderIcon.SetState(ViewModel.Shared.Order, ViewModel.Shared.AllowOdd);
                break;
            case nameof(CollectionViewModel.AllowOdd):
                if (!_syncing) _allowOdd.IsChecked = ViewModel.Shared.AllowOdd;
                _orderIcon.SetState(ViewModel.Shared.Order, ViewModel.Shared.AllowOdd);
                break;
        }

        Refresh();
    }

    private void SyncStyleControls()
    {
        _syncing = true;
        try
        {
            _strokeBox.SelectedItem = ViewModel.Style.Stroke;
            _fillBox.SelectedItem = ViewModel.Style.Fill;
            _strokeWidthBox.Value = (decimal)ViewModel.Style.StrokeWidth;
            _strokeStyleBox.SelectedItem = ViewModel.Style.StrokeStyle;
            _opacityBox.Value = ViewModel.Style.Opacity;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void SyncStyleIcon(bool animate = true)
    {
        var s = ViewModel.Style;
        _styleIcon.SetState(new ShapeStyle(s.Stroke, s.Fill, s.StrokeWidth, s.StrokeStyle, s.Opacity), animate);
        _rail?.Refresh();
    }

    private void Refresh()
    {
        bool busy = ViewModel.Busy || ViewModel.Shared.Busy;
        bool exporting = ViewModel.Shared.Busy && ViewModel.Shared.Progress.Total > 0;
        if (exporting && !ReferenceEquals(_rail.Busy, _busyStrip))
        {
            foreach (var segment in _rail.Segments)
            {
                if (segment.Options.Parent is not Border host) continue;
                host.Child = null;
                _optionParking.Children.Add(segment.Options);
                _parkedOptions.Add((host, segment.Options));
            }
            _rail.ShowBusy(_busyStrip);
        }
        else if (!exporting && _rail.Busy is not null)
        {
            _rail.ShowBusy(null);
            foreach (var (host, options) in _parkedOptions)
            {
                _optionParking.Children.Remove(options);
                host.Child = options;
            }
            _parkedOptions.Clear();
        }
        _rail.Refresh();

        foreach (var c in _busyControls)
        {
            c.IsEnabled = !busy;
        }
        // a picture has no line or fill: only its opacity can be changed
        bool picture = ViewModel.SelectedObject is { } id && ViewModel.Document.Objects.Any(o => o.Id == id && o.Kind == "image");
        foreach (var c in new Control[] { _strokeBox, _fillBox, _strokeWidthBox, _strokeStyleBox }) c.IsEnabled = !busy && !picture;

        _undoBtn.IsEnabled = !busy && ViewModel.CanUndo;
        _redoBtn.IsEnabled = !busy && ViewModel.CanRedo;
        _exportBtn.IsEnabled = ViewModel.Shared.CanExport;
    }

    private Func<bool> CaptureDocument() => ViewContinuation.Capture(this, () => ViewModel.Shared.Document.Revision);

    private async Task<bool> MayRebuild()
    {
        if (!ViewModel.Shared.ManualOrder) return true;
        if (TopLevel.GetTopLevel(this) is not Window owner) return true;
        var current = CaptureDocument();
        bool yes = false;
        var dialog = new Window
        {
            Title = _t("collection.confirm.title"),
            Width = 420,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var ok = new Button { Name = "CollectionConfirmYes", Content = _t("collection.confirm.yes") };
        var no = new Button { Name = "CollectionConfirmNo", Content = _t("collection.confirm.no"), IsDefault = true, IsCancel = true };
        ok.Click += (_, _) => { yes = true; dialog.Close(); };
        no.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 16,
            Children =
            {
                new TextBlock { Text = _t("collection.confirm.discard"), TextWrapping = TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, no } },
            },
        };
        await dialog.ShowDialog(owner);
        return yes && current();
    }

    private async Task<bool> ConfirmDelete()
    {
        if (ViewModel.SelectedPages.Count == 0) return false;
        if (TopLevel.GetTopLevel(this) is not Window owner) return true;
        bool yes = false;
        var dialog = new Window
        {
            Title = _t("repair.confirm.delete_title"),
            Width = 400,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var ok = new Button { Content = _t("repair.confirm.yes") };
        var no = new Button { Content = _t("repair.confirm.no"), IsDefault = true, IsCancel = true };
        ok.Click += (_, _) => { yes = true; dialog.Close(); };
        no.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 16,
            Children =
            {
                new TextBlock { Text = _t("repair.confirm.delete_body"), TextWrapping = TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, no } },
            },
        };
        await dialog.ShowDialog(owner);
        return yes;
    }

    private void ResetChoices()
    {
        _syncing = true;
        try
        {
            _orderDuplex.IsChecked = ViewModel.Shared.Order == CollectionOrder.Duplex;
            _orderDirect.IsChecked = ViewModel.Shared.Order == CollectionOrder.Direct;
            _allowOdd.IsChecked = ViewModel.Shared.AllowOdd;
        }
        finally
        {
            _syncing = false;
        }
    }

    private async Task ChooseFolderClicked()
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;
        var current = CaptureDocument();
        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = _t("collection.choose_folder"),
            AllowMultiple = false,
        });
        if (current() && folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
        {
            if (!await MayRebuild() || !current()) return; // D81: a new folder reloads the shared document
            await ViewModel.Shared.SetFolder(path);
        }
    }

    private async Task AddFilesClicked()
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;
        var current = CaptureDocument();
        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = _t("collection.add_files"),
            AllowMultiple = true,
        });
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (current() && paths.Count > 0)
        {
            if (!await MayRebuild() || !current()) return; // D81: adding files reloads the shared document
            await ViewModel.Shared.AddFiles(paths);
        }
    }

    private async Task ChooseSupplementClicked()
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;
        var current = CaptureDocument();
        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = _t("repair.choose_supplement"),
            AllowMultiple = false,
        });
        if (current() && folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
        {
            await ViewModel.SetSupplementFolder(path);
        }
    }

    private async Task AddPictureClicked()
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;
        var current = CaptureDocument();
        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = _t("repair.add_picture"),
            AllowMultiple = false,
        });
        if (current() && files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            await ViewModel.AddPicture(path, current);
        }
    }
}
