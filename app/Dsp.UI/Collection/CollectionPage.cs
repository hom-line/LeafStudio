using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Restore;
using DuplexScanPDF.Shell.UI.Workspace;

namespace DuplexScanPDF.Shell.UI.Collection;

/// <summary>① 合集轉 PDF (S4_1_COLLECTION_SPEC 4): sources and order at the top, the page list on the left, the
/// selected page in the middle, the output settings and the export button on the right, the status line at the
/// bottom. The view model keeps the state, so a language change rebuilds this page without losing the work.
/// Stage 2 contract: the constructor, <see cref="ViewModel"/>, the control's Name and the names in
/// <see cref="Names"/> are fixed (Shell.Tests T21-T23); the layout is the work of branch gemini/s4.1-collection-ui.</summary>
public sealed class CollectionPage : UserControl
{
    /// <summary>Names of the controls the tests look for.</summary>
    public static class Names
    {
        public const string Page = "CollectionPage";
        public const string ChooseFolder = "CollectionChooseFolder", AddFiles = "CollectionAddFiles";
        public const string Prefix = "CollectionPrefix", OrderDuplex = "CollectionOrderDuplex", OrderDirect = "CollectionOrderDirect";
        public const string AllowOdd = "CollectionAllowOdd", Detection = "CollectionDetection";
        public const string Pages = "CollectionPages", MoveUp = "CollectionMoveUp", MoveDown = "CollectionMoveDown", Remove = "CollectionRemove";
        public const string Preview = "CollectionPreview";
        public const string OutputFolder = "CollectionOutputFolder", OutputName = "CollectionOutputName", Quality = "CollectionQuality";
        public const string RasterScans = "CollectionRasterScans", SearchableOcr = "CollectionSearchableOcr";
        public const string Export = "CollectionExport", Cancel = "CollectionCancel", Status = "CollectionStatus";
        // S4.3c1 (S4_3C_WM_SIGN_SPEC 4): the export area's watermark and header / footer rows
        public const string WatermarkEnabled = "CollectionWatermarkEnabled", WatermarkSettings = "CollectionWatermarkSettings";
        public const string WatermarkSummary = "CollectionWatermarkSummary";
        public const string HeaderFooterEnabled = "CollectionHeaderFooterEnabled", HeaderFooterSettings = "CollectionHeaderFooterSettings";
        public const string HeaderFooterSummary = "CollectionHeaderFooterSummary";
        // S4.3c2 (C-D4 A): "簽署這個檔…" next to the export message (visible while vm.CanSignExport)
        public const string SignExport = "CollectionSignExport";
        // S4.10 R3 (contract _handoff/S4_10_R3_CODEX_DISPATCH_zh_TW.md 3): the flow layout's new parts
        public const string SourceBar = "CollectionSourceBar", PageActions = "CollectionPageActions", PreviewArea = "CollectionPreviewArea";
        public const string Rail = "CollectionRail", OrderIcon = "CollectionOrderIcon", BrowseOutput = "CollectionBrowseOutput";
        public const string Busy = "CollectionBusy", Progress = "CollectionProgress", ProgressText = "CollectionProgressText";
        /// <summary>The rail's segments, left to right.</summary>
        public const int RailOrder = 0, RailEnhance = 1, RailDecor = 2, RailOutput = 3;
        /// <summary>The source bar's items, in Tab order.</summary>
        public static readonly IReadOnlyList<string> SourceItems = [ChooseFolder, AddFiles, Prefix];
        /// <summary>The icon buttons under the page list, in Tab order.</summary>
        public static readonly IReadOnlyList<string> PageItems = [MoveUp, MoveDown, Remove];
        /// <summary>Which segment holds which old control.</summary>
        public static readonly IReadOnlyDictionary<string, int> SegmentOf = new Dictionary<string, int>
        {
            [OrderDuplex] = RailOrder, [OrderDirect] = RailOrder, [AllowOdd] = RailOrder,
            [Quality] = RailEnhance, [RasterScans] = RailEnhance, [SearchableOcr] = RailEnhance,
            [WatermarkEnabled] = RailDecor, [WatermarkSettings] = RailDecor, [WatermarkSummary] = RailDecor,
            [HeaderFooterEnabled] = RailDecor, [HeaderFooterSettings] = RailDecor, [HeaderFooterSummary] = RailDecor,
            [OutputFolder] = RailOutput, [BrowseOutput] = RailOutput, [OutputName] = RailOutput,
        };
    }

    private readonly CollectionViewModel _vm;
    private readonly Func<string, string> _t;

    private readonly Button _chooseFolderBtn, _addFilesBtn;
    private readonly TextBox _prefixBox;
    private readonly RadioButton _orderDuplex, _orderDirect;
    private readonly CheckBox _allowOdd;
    private readonly TextBlock _detection;

    private readonly ListBox _pagesList;
    private readonly Button _moveUpBtn, _moveDownBtn, _removeBtn;

    private readonly Image _previewImage;
    private readonly TextBlock _previewHint;

    private readonly TextBox _outputFolderBox, _outputNameBox;
    private readonly Button _browseOutputBtn;
    private readonly ComboBox _qualityBox;
    private readonly CheckBox _rasterScansBox, _searchableOcrBox;
    private readonly CheckBox _watermarkEnabled, _headerFooterEnabled;
    private readonly TextBlock _watermarkSummary, _headerFooterSummary;
    private readonly WatermarkPanel _watermarkPanel;
    private readonly HeaderFooterPanel _headerFooterPanel;
    private readonly Button _exportBtn, _cancelBtn, _signExportBtn;

    private readonly TextBlock _status;
    private readonly ProgressBar _progress;
    private readonly TextBlock _progressText;
    private readonly ActionRail _rail;
    private const double WideEnhance = 1200;
    private readonly OrderStateIcon _orderIcon;
    private readonly Control _busyStrip;
    private readonly StackPanel _optionParking = new() { Width = 0, Height = 0, ClipToBounds = true };
    private readonly List<(Border Host, Control Options)> _parkedOptions = [];

    private readonly List<Control> _busyControls = [];
    private bool _syncing;
    private int _previewVersion;

    /// <param name="thumbnails">S4.2 (D72): the shell's thumbnail cache; the page list is a
    /// <see cref="DuplexScanPDF.Shell.UI.Workspace.PageGrid"/> named <see cref="Names.Pages"/>.</param>
    /// <param name="prefs">S4.10 R3: the shell's interface settings (animations, text labels) for the Leaf parts.</param>
    /// <param name="english">S4.10 R3: the interface language is English (Leaf buttons, the order icon's text).</param>
    public CollectionPage(CollectionViewModel vm, Func<string, string> text, string title,
        DuplexScanPDF.Shell.UI.Workspace.ThumbnailCache? thumbnails = null, UiPrefs? prefs = null, bool english = false)
        : this(vm, text, title, thumbnails, prefs, english, null) { }

    internal CollectionPage(CollectionViewModel vm, Func<string, string> text, string title,
        ThumbnailCache? thumbnails, UiPrefs? prefs, bool english, ShellViewModel? shell)
    {
        _vm = vm;
        _t = text;
        Prefs = prefs;
        English = english;
        Name = Names.Page;

        // ---- Source bar
        var top = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 12) };

        var titleBlock = new TextBlock
        {
            Text = title,
            [!TextBlock.FontSizeProperty] = LeafType.Of(24),
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
        };
        top.Children.Add(titleBlock);

        var row1 = new StackPanel { Name = Names.SourceBar, Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        _chooseFolderBtn = new LeafButton(LeafButtonKind.Primary, _t("collection.choose_folder"), "open", Prefs, English) { Name = Names.ChooseFolder };
        _chooseFolderBtn.Click += async (_, _) => await ChooseFolderClicked();
        row1.Children.Add(_chooseFolderBtn);
        _busyControls.Add(_chooseFolderBtn);

        _addFilesBtn = new LeafButton(LeafButtonKind.Icon, _t("collection.add_files"), "add-file", Prefs, English) { Name = Names.AddFiles };
        _addFilesBtn.Click += async (_, _) => await AddFilesClicked();
        row1.Children.Add(_addFilesBtn);
        _busyControls.Add(_addFilesBtn);

        var prefixLabel = new TextBlock { Text = _t("collection.prefix"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        prefixLabel.Classes.Add("muted");
        row1.Children.Add(prefixLabel);

        _prefixBox = new TextBox { Name = Names.Prefix, Width = 120, VerticalAlignment = VerticalAlignment.Center, Text = _vm.Prefix };
        AutomationProperties.SetName(_prefixBox, _t("collection.prefix"));
        _prefixBox.LostFocus += async (_, _) =>
        {
            if (_syncing) return;
            string newPrefix = _prefixBox.Text ?? "";
            if (newPrefix != _vm.Prefix)
            {
                var current = CaptureDocument();
                if (await MayRebuild() && current()) await _vm.SetPrefix(newPrefix);
                else ResetChoices();
            }
        };
        row1.Children.Add(_prefixBox);
        _busyControls.Add(_prefixBox);
        _detection = new TextBlock { Name = Names.Detection, Text = _vm.Detection, VerticalAlignment = VerticalAlignment.Center };
        _detection.Classes.Add("muted");
        var detectionPill = new LeafPill("") { Child = _detection, VerticalAlignment = VerticalAlignment.Center };
        row1.Children.Add(detectionPill);
        top.Children.Add(row1);

        var row2 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        _orderDuplex = new RadioButton { Name = Names.OrderDuplex, Content = _t("collection.order.duplex"), GroupName = "CollectionOrderGroup", IsChecked = _vm.Order == CollectionOrder.Duplex };
        _orderDirect = new RadioButton { Name = Names.OrderDirect, Content = _t("collection.order.direct"), GroupName = "CollectionOrderGroup", IsChecked = _vm.Order == CollectionOrder.Direct };
        _orderDuplex.IsCheckedChanged += async (_, _) =>
        {
            if (_syncing || _orderDuplex.IsChecked != true || _vm.Order == CollectionOrder.Duplex) return;
            var current = CaptureDocument();
            if (await MayRebuild() && current()) await _vm.SetOrder(CollectionOrder.Duplex);
            else ResetChoices();
        };
        _orderDirect.IsCheckedChanged += async (_, _) =>
        {
            if (_syncing || _orderDirect.IsChecked != true || _vm.Order == CollectionOrder.Direct) return;
            var current = CaptureDocument();
            if (await MayRebuild() && current()) await _vm.SetOrder(CollectionOrder.Direct);
            else ResetChoices();
        };
        row2.Children.Add(LeafSegments.Group(_orderDuplex, _orderDirect));
        _busyControls.Add(_orderDuplex);
        _busyControls.Add(_orderDirect);

        _allowOdd = new CheckBox { Name = Names.AllowOdd, Content = _t("collection.allow_odd"), IsChecked = _vm.AllowOdd };
        _allowOdd.IsCheckedChanged += async (_, _) =>
        {
            if (_syncing || (_allowOdd.IsChecked == true) == _vm.AllowOdd) return;
            var current = CaptureDocument();
            if (await MayRebuild() && current()) await _vm.SetAllowOdd(_allowOdd.IsChecked == true);
            else ResetChoices();
        };
        row2.Children.Add(_allowOdd);
        _busyControls.Add(_allowOdd);

        // ---- Left panel (Page list and move/remove)
        var left = new DockPanel { Width = 200 };
        var pagesHeader = new TextBlock { Text = _t("collection.page_col"), Margin = new Thickness(0, 0, 0, 6) };
        pagesHeader.Classes.Add("section");
        DockPanel.SetDock(pagesHeader, Dock.Top);
        left.Children.Add(pagesHeader);

        var pageActions = new UniformGrid { Name = Names.PageActions, Columns = 3, Margin = new Thickness(0, 8, 0, 0) };
        AutomationProperties.SetName(pageActions, _t("collection.r3.pages_bar"));
        DockPanel.SetDock(pageActions, Dock.Bottom);
        _moveUpBtn = new LeafButton(LeafButtonKind.Icon, _t("collection.move_up"), "up", Prefs, English) { Name = Names.MoveUp };
        _moveUpBtn.Click += (_, _) => { if (_vm.SelectedIndex >= 0) _vm.MoveUp(_vm.SelectedIndex); };
        _moveDownBtn = new LeafButton(LeafButtonKind.Icon, _t("collection.move_down"), "down", Prefs, English) { Name = Names.MoveDown };
        _moveDownBtn.Click += (_, _) => { if (_vm.SelectedIndex >= 0) _vm.MoveDown(_vm.SelectedIndex); };
        _removeBtn = new LeafButton(LeafButtonKind.Icon, _t("collection.remove"), "delete", Prefs, English) { Name = Names.Remove };
        _removeBtn.Click += (_, _) => { if (_vm.SelectedIndex >= 0) _vm.Remove(_vm.SelectedIndex); };
        pageActions.Children.Add(_moveUpBtn);
        pageActions.Children.Add(_moveDownBtn);
        pageActions.Children.Add(_removeBtn);
        _busyControls.Add(_moveUpBtn);
        _busyControls.Add(_moveDownBtn);
        _busyControls.Add(_removeBtn);
        left.Children.Add(pageActions);

        if (thumbnails is not null)
        {
            var grid = new PageGrid(thumbnails) { Name = Names.Pages, Text = _t };
            AutomationProperties.SetName(grid, _t("workspace.pages"));
            grid.MoveRequested += (uids, slot) => _vm.Document.Move(uids, slot);
            _pagesList = grid;
        }
        else
        {
            _pagesList = new ListBox { Name = Names.Pages };
        }
        _pagesList.SelectionChanged += (_, _) =>
        {
            if (_syncing) return;
            _vm.Select(_pagesList.SelectedIndex);
        };
        left.Children.Add(_pagesList);

        // ---- Center panel (Preview image)
        _previewImage = new Image { Name = Names.Preview, Stretch = Stretch.Uniform, Margin = new Thickness(12) };
        _previewHint = new TextBlock
        {
            Text = _t("collection.preview.empty"),
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 400,
            TextAlignment = TextAlignment.Center,
        };
        _previewHint.Classes.Add("muted");

        var centrePanel = new Panel { Name = Names.PreviewArea };
        centrePanel.Children.Add(_previewImage);
        centrePanel.Children.Add(_previewHint);
        if (shell is not null)
            row1.Children.Add(Components.DocumentInfoView.Attach(this, centrePanel, _pagesList as PageGrid, vm, shell, ShellViewModel.CollectionKey));
        _watermarkPanel = new WatermarkPanel(_vm, _t);
        _headerFooterPanel = new HeaderFooterPanel(_vm, _t);
        _watermarkPanel.Frame.AnimationsEnabled = () => Prefs?.AnimationsEnabled ?? true;
        _headerFooterPanel.Frame.AnimationsEnabled = () => Prefs?.AnimationsEnabled ?? true;

        var centreBorder = new Border
        {
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(12, 0),
            ClipToBounds = true,
            Child = centrePanel,
        };
        centreBorder[!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("NcBar");

        // ---- Flow-rail options (the controls stay in the visual tree while folded)
        // Every segment opens as short columns side by side, so the open rail stays inside the window.
        var outputOptions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Margin = new Thickness(8, 0) };
        var outputFolderColumn = new StackPanel { Spacing = 4 };
        var outputNameColumn = new StackPanel { Spacing = 4 };
        outputOptions.Children.Add(outputFolderColumn);
        outputOptions.Children.Add(outputNameColumn);

        var outFolderLabel = Label("collection.output_folder");
        outputFolderColumn.Children.Add(outFolderLabel);

        var outFolderRow = new DockPanel { Width = 240 };
        _browseOutputBtn = new Button { Name = Names.BrowseOutput, Content = "…", Width = 40, Margin = new Thickness(6, 0, 0, 0) };
        _browseOutputBtn.Click += async (_, _) => await BrowseOutputFolderClicked();
        ToolTip.SetTip(_browseOutputBtn, _t("collection.output_folder"));
        Avalonia.Automation.AutomationProperties.SetName(_browseOutputBtn, _t("collection.output_folder"));
        DockPanel.SetDock(_browseOutputBtn, Dock.Right);
        outFolderRow.Children.Add(_browseOutputBtn);
        _busyControls.Add(_browseOutputBtn);

        _outputFolderBox = new TextBox { Name = Names.OutputFolder, Text = _vm.OutputFolder };
        _outputFolderBox.LostFocus += (_, _) =>
        {
            if (_syncing) return;
            _vm.SetOutput(_outputFolderBox.Text ?? "", _vm.OutputName);
        };
        outFolderRow.Children.Add(_outputFolderBox);
        _busyControls.Add(_outputFolderBox);
        outputFolderColumn.Children.Add(outFolderRow);

        outputNameColumn.Children.Add(Label("collection.output_name"));
        _outputNameBox = new TextBox { Name = Names.OutputName, Text = _vm.OutputName, Width = 240 };
        _outputNameBox.LostFocus += (_, _) =>
        {
            if (_syncing) return;
            _vm.SetOutput(_vm.OutputFolder, _outputNameBox.Text ?? "");
        };
        outputNameColumn.Children.Add(_outputNameBox);
        _busyControls.Add(_outputNameBox);

        var enhanceOptions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Margin = new Thickness(8, 0) };
        var qualityColumn = new StackPanel { Spacing = 4 };
        var enhanceChecks = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Bottom };
        enhanceOptions.Children.Add(qualityColumn);
        enhanceOptions.Children.Add(enhanceChecks);
        // S6.22 (Q3 A): side by side where there is room; one above the other in a narrow window (the rail grows)
        SizeChanged += (_, e) =>
        {
            var way = e.NewSize.Width >= WideEnhance ? Orientation.Horizontal : Orientation.Vertical;
            if (enhanceChecks.Orientation == way) return;
            enhanceChecks.Orientation = way;
            enhanceChecks.Spacing = way == Orientation.Horizontal ? 16 : 4;
            _rail!.Refit();
        };
        qualityColumn.Children.Add(Label("collection.quality"));
        _qualityBox = new ComboBox
        {
            Name = Names.Quality,
            Width = 200,
            ItemsSource = ExportOptions.Qualities.Select(q => _t("collection.quality." + q)).ToList(),
            SelectedIndex = Math.Max(0, ExportOptions.Qualities.ToList().IndexOf(_vm.Quality)),
        };
        _qualityBox.SelectionChanged += (_, _) =>
        {
            if (_syncing || _qualityBox.SelectedIndex < 0) return;
            _vm.SetQuality(ExportOptions.Qualities[_qualityBox.SelectedIndex]);
        };
        qualityColumn.Children.Add(_qualityBox);
        _busyControls.Add(_qualityBox);

        _rasterScansBox = new CheckBox { Name = Names.RasterScans, Content = _t("collection.raster_scans"), IsChecked = _vm.RasterScans };
        _rasterScansBox.IsCheckedChanged += (_, _) =>
        {
            if (_syncing) return;
            _vm.SetRasterScans(_rasterScansBox.IsChecked == true);
        };
        enhanceChecks.Children.Add(_rasterScansBox);
        _busyControls.Add(_rasterScansBox);

        _searchableOcrBox = new CheckBox { Name = Names.SearchableOcr, Content = _t("collection.searchable_ocr"), IsChecked = _vm.SearchableOcr };
        _searchableOcrBox.IsCheckedChanged += (_, _) =>
        {
            if (_syncing) return;
            _vm.SetSearchableOcr(_searchableOcrBox.IsChecked == true);
        };
        enhanceChecks.Children.Add(_searchableOcrBox);
        _busyControls.Add(_searchableOcrBox);

        _watermarkEnabled = new CheckBox { Name = Names.WatermarkEnabled, Content = _t("wm.enable"),
            IsChecked = _vm.Watermark.Enabled };
        ToolTip.SetTip(_watermarkEnabled, _t("wm.enable.tip"));
        _watermarkEnabled.IsCheckedChanged += (_, _) =>
        {
            if (!_syncing) _vm.SetWatermarkEnabled(_watermarkEnabled.IsChecked == true);
        };
        var watermarkSettings = new Button { Name = Names.WatermarkSettings, Content = _t("wm.settings") };
        watermarkSettings.Click += async (_, _) =>
        {
            _headerFooterPanel.Close();
            await _watermarkPanel.Open();
        };
        _watermarkSummary = new TextBlock { Name = Names.WatermarkSummary, Text = _vm.WatermarkSummary, TextWrapping = TextWrapping.Wrap };
        _watermarkSummary.Classes.Add("muted");
        // Two columns (watermark | header / footer) so the open segment stays as short as the others.
        var decorOptions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Margin = new Thickness(8, 0) };
        var watermarkColumn = new StackPanel { Spacing = 4, Width = 190 };
        watermarkColumn.Children.Add(_watermarkEnabled);
        watermarkColumn.Children.Add(watermarkSettings);
        watermarkColumn.Children.Add(_watermarkSummary);
        decorOptions.Children.Add(watermarkColumn);
        _busyControls.Add(_watermarkEnabled);
        _busyControls.Add(watermarkSettings);

        _headerFooterEnabled = new CheckBox { Name = Names.HeaderFooterEnabled, Content = _t("hf.enable"),
            IsChecked = _vm.HeaderFooter.Enabled };
        _headerFooterEnabled.IsCheckedChanged += (_, _) =>
        {
            if (!_syncing) _vm.SetHeaderFooterEnabled(_headerFooterEnabled.IsChecked == true);
        };
        var headerFooterSettings = new Button { Name = Names.HeaderFooterSettings, Content = _t("hf.settings") };
        headerFooterSettings.Click += async (_, _) =>
        {
            _watermarkPanel.Close();
            await _headerFooterPanel.Open();
        };
        _headerFooterSummary = new TextBlock { Name = Names.HeaderFooterSummary, Text = _vm.HeaderFooterSummary, TextWrapping = TextWrapping.Wrap };
        _headerFooterSummary.Classes.Add("muted");
        var headerFooterColumn = new StackPanel { Spacing = 4, Width = 190 };
        headerFooterColumn.Children.Add(_headerFooterEnabled);
        headerFooterColumn.Children.Add(headerFooterSettings);
        headerFooterColumn.Children.Add(_headerFooterSummary);
        decorOptions.Children.Add(headerFooterColumn);
        _busyControls.Add(_headerFooterEnabled);
        _busyControls.Add(headerFooterSettings);

        _orderIcon = new OrderStateIcon
        {
            Name = Names.OrderIcon, Width = 32, Height = 32, English = English,
            AnimationsEnabled = () => Prefs?.AnimationsEnabled ?? true,
        };
        _orderIcon.SetState(_vm.Order, _vm.AllowOdd, animate: false);
        _rail = CollectionRail.Create(_vm, _t, Prefs, _orderIcon, row2, enhanceOptions, decorOptions, outputOptions);

        _exportBtn = new LeafButton(LeafButtonKind.Primary, _t("collection.export"), "export", Prefs, English)
        { Name = Names.Export };
        _exportBtn.Click += async (_, _) => await _vm.Export();

        // ---- Progress in the rail, then the status line
        var busyPanel = new StackPanel { Name = Names.Busy, Orientation = Orientation.Horizontal, Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        _progress = new ProgressBar { Name = Names.Progress, Minimum = 0, Maximum = 100, Width = 200,
            VerticalAlignment = VerticalAlignment.Center };
        _progressText = new TextBlock { Name = Names.ProgressText, Text = string.Format(_t("collection.r3.progress"), 0),
            VerticalAlignment = VerticalAlignment.Center };
        _progressText[!TextBlock.ForegroundProperty] = Leaf.Res("Text");
        _cancelBtn = new Button { Name = Names.Cancel, Content = _t("collection.cancel") };
        _cancelBtn.Click += (_, _) => _vm.Cancel();
        busyPanel.Children.Add(_progress);
        busyPanel.Children.Add(_progressText);
        busyPanel.Children.Add(_cancelBtn);
        _busyStrip = busyPanel;

        var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        _signExportBtn = new Button { Name = Names.SignExport, Content = _t("collection.sign_export"),
            IsVisible = _vm.CanSignExport, Margin = new Thickness(8, 0, 0, 0) };
        _signExportBtn.Click += (_, _) => _vm.SignExport();
        DockPanel.SetDock(_signExportBtn, Dock.Right);
        bottom.Children.Add(_signExportBtn);

        _status = new TextBlock
        {
            Name = Names.Status,
            Text = _vm.Status,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        bottom.Children.Add(_status);

        // ---- Layout assembly
        var body = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"),
            Margin = new Thickness(28, 24),
        };

        Grid.SetColumnSpan(top, 2);
        body.Children.Add(top);

        Grid.SetRow(left, 1);
        body.Children.Add(left);

        Grid.SetRow(centreBorder, 1);
        Grid.SetColumn(centreBorder, 1);
        body.Children.Add(centreBorder);

        Grid.SetRow(_watermarkPanel, 1);
        Grid.SetColumnSpan(_watermarkPanel, 2);
        body.Children.Add(_watermarkPanel);
        Grid.SetRow(_headerFooterPanel, 1);
        Grid.SetColumnSpan(_headerFooterPanel, 2);
        body.Children.Add(_headerFooterPanel);

        var flow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 12, 0, 0) };
        flow.Children.Add(_rail);
        flow.Children.Add(_exportBtn);
        Grid.SetRow(flow, 2);
        Grid.SetColumnSpan(flow, 2);
        body.Children.Add(flow);

        Grid.SetRow(bottom, 3);
        Grid.SetColumnSpan(bottom, 2);
        body.Children.Add(bottom);
        body.Children.Add(_optionParking);

        Content = body;

        RebuildList();
        Refresh();
    }

    // The page is rebuilt on a language change while the view model lives on: it listens only while it is shown.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _vm.PropertyChanged += OnVmChanged;
        _vm.PagesChanged += RebuildList;
        _orderIcon.SetState(_vm.Order, _vm.AllowOdd, animate: false);
        RebuildList();
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _vm.PropertyChanged -= OnVmChanged;
        _vm.PagesChanged -= RebuildList;
        var old = _previewImage.Source as IDisposable;
        _previewImage.Source = null;
        old?.Dispose();
        base.OnDetachedFromVisualTree(e);
    }

    public CollectionViewModel ViewModel => _vm;
    /// <summary>S4.10 R3: the shell's interface settings (null in tests that build the page alone).</summary>
    public UiPrefs? Prefs { get; }
    /// <summary>S4.10 R3: the interface language is English.</summary>
    public bool English { get; }

    private TextBlock Label(string key)
    {
        var t = new TextBlock { Text = _t(key), Margin = new Thickness(0, 4, 0, 0) };
        t.Classes.Add("muted");
        return t;
    }

    private Func<bool> CaptureDocument() => ViewContinuation.Capture(this, () => _vm.Document.Revision);

    /// <summary>Spec 4: changing prefix, order or allow-odd rebuilds the list; S4.3b D81 (P-D4 A): so does a new folder or
    /// added files, and the rebuild clears every edit of the shared document (②③ objects, turns). When the document has
    /// anything to undo, ask first (Cancel is the default). True = go ahead.</summary>
    private async Task<bool> MayRebuild()
    {
        if (!_vm.ManualOrder) return true;
        if (TopLevel.GetTopLevel(this) is not Window owner) return true;
        var current = CaptureDocument();
        bool yes = false;
        var dialog = new Window
        {
            Title = _t("collection.confirm.title"), Width = 420, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var ok = new Button { Name = "CollectionConfirmYes", Content = _t("collection.confirm.yes") };
        var no = new Button { Name = "CollectionConfirmNo", Content = _t("collection.confirm.no"), IsDefault = true, IsCancel = true };
        ok.Click += (_, _) => { yes = true; dialog.Close(); };
        no.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 16,
            Children =
            {
                new TextBlock { Text = _t("collection.confirm.discard"), TextWrapping = TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, no } },
            },
        };
        await dialog.ShowDialog(owner);
        return yes && current();
    }

    /// <summary>Puts prefix, order and allow-odd back to what the view model has (the user kept the manual order).</summary>
    private void ResetChoices()
    {
        _syncing = true;
        try
        {
            _prefixBox.Text = _vm.Prefix;
            _orderDuplex.IsChecked = _vm.Order == CollectionOrder.Duplex;
            _orderDirect.IsChecked = _vm.Order == CollectionOrder.Direct;
            _allowOdd.IsChecked = _vm.AllowOdd;
        }
        finally { _syncing = false; }
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(CollectionViewModel.SelectedIndex):
                SyncSelection();
                break;
            case nameof(CollectionViewModel.Status):
                _status.Text = _vm.Status;
                break;
            case nameof(CollectionViewModel.Detection):
                _detection.Text = _vm.Detection;
                break;
            case nameof(CollectionViewModel.Progress):
                if (_vm.Progress.Total > 0)
                {
                    _progress.Value = (double)_vm.Progress.Done / _vm.Progress.Total * 100;
                }
                else
                {
                    _progress.Value = 0;
                }
                _progressText.Text = string.Format(_t("collection.r3.progress"), (int)Math.Round(_progress.Value));
                if ((_vm.Busy && _vm.Progress.Total > 0) != (_rail.Busy is not null)) Refresh();
                break;
            case nameof(CollectionViewModel.OutputFolder):
                if (!_syncing) _outputFolderBox.Text = _vm.OutputFolder;
                break;
            case nameof(CollectionViewModel.OutputName):
                if (!_syncing) _outputNameBox.Text = _vm.OutputName;
                break;
            case nameof(CollectionViewModel.Prefix):
                if (!_syncing) _prefixBox.Text = _vm.Prefix;
                break;
            case nameof(CollectionViewModel.Order):
                if (!_syncing)
                {
                    _orderDuplex.IsChecked = _vm.Order == CollectionOrder.Duplex;
                    _orderDirect.IsChecked = _vm.Order == CollectionOrder.Direct;
                }
                _orderIcon.SetState(_vm.Order, _vm.AllowOdd);
                break;
            case nameof(CollectionViewModel.AllowOdd):
                if (!_syncing) _allowOdd.IsChecked = _vm.AllowOdd;
                _orderIcon.SetState(_vm.Order, _vm.AllowOdd);
                break;
            case nameof(CollectionViewModel.Watermark):
            case nameof(CollectionViewModel.WatermarkSummary):
            case nameof(CollectionViewModel.HeaderFooter):
            case nameof(CollectionViewModel.HeaderFooterSummary):
                SyncDecorationRows();
                break;
        }

        Refresh();
    }

    private void RebuildList()
    {
        _syncing = true;
        if (_pagesList is PageGrid pg)
        {
            pg.SetPages(_vm.Pages);
            pg.SelectedIndex = _vm.SelectedIndex;
        }
        else
        {
            var items = new List<ListBoxItem>();
            for (int i = 0; i < _vm.Pages.Count; i++)
            {
                var p = _vm.Pages[i];
                items.Add(new ListBoxItem
                {
                    Tag = i,
                    Content = new TextBlock
                    {
                        Text = $"{i + 1}  {PageGrid.LabelFor(p, _t)}",
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    },
                });
            }
            _pagesList.ItemsSource = items;
            _pagesList.SelectedIndex = _vm.SelectedIndex;
        }
        _syncing = false;
        SyncSelection();
        Refresh();
    }

    private void SyncSelection()
    {
        _syncing = true;
        _pagesList.SelectedIndex = _vm.SelectedIndex;
        _syncing = false;
        LoadPreviewAsync();
    }

    private void Refresh()
    {
        SyncDecorationRows();
        bool busy = _vm.Busy;
        _status.Text = _vm.Status;
        _detection.Text = _vm.Detection;
        // D125: only an export (Busy with a page count) turns the rail into the progress strip;
        // list rebuilds after an order change keep the rail as it is.
        bool exporting = busy && _vm.Progress.Total > 0;
        if (exporting && !ReferenceEquals(_rail.Busy, _busyStrip))
        {
            // ShowBusy replaces the rail child. Keep the folded options in this page's visual tree
            // so their names and disabled state remain available throughout an export.
            foreach (var segment in _rail.Segments)
            {
                if (segment.Options.Parent is not Border host) continue;
                host.Child = null;
                _optionParking.Children.Add(segment.Options);
                _parkedOptions.Add((host, segment.Options));
            }
            _rail.ShowBusy(_busyStrip);
            // nothing can be changed while exporting, so an open settings panel closes too
            _watermarkPanel.Close();
            _headerFooterPanel.Close();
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

        _moveUpBtn.IsEnabled = !busy && _vm.SelectedIndex > 0;
        _moveDownBtn.IsEnabled = !busy && _vm.SelectedIndex >= 0 && _vm.SelectedIndex < _vm.Pages.Count - 1;
        _removeBtn.IsEnabled = !busy && _vm.SelectedIndex >= 0 && _vm.SelectedIndex < _vm.Pages.Count;

        _exportBtn.IsEnabled = _vm.CanExport;
        _signExportBtn.IsVisible = _vm.CanSignExport;
        _signExportBtn.IsEnabled = _vm.CanSignExport;
    }

    private void SyncDecorationRows()
    {
        _syncing = true;
        try
        {
            _watermarkEnabled.IsChecked = _vm.Watermark.Enabled;
            _headerFooterEnabled.IsChecked = _vm.HeaderFooter.Enabled;
            _watermarkSummary.Text = _vm.WatermarkSummary;
            _headerFooterSummary.Text = _vm.HeaderFooterSummary;
        }
        finally { _syncing = false; }
    }

    private void LoadPreviewAsync()
    {
        int version = Interlocked.Increment(ref _previewVersion);
        int idx = _vm.SelectedIndex;
        if (idx < 0 || idx >= _vm.Pages.Count)
        {
            var old = _previewImage.Source as IDisposable;
            _previewImage.Source = null;
            old?.Dispose();
            _previewHint.Text = _t("collection.preview.empty");
            _previewHint.IsVisible = true;
            return;
        }

        var page = _vm.Pages[idx];
        _previewHint.Text = _t("collection.preview.loading");
        _previewHint.IsVisible = true;

        Task.Run(() =>
        {
            // the same pictures as mode ②'s canvas: the export's decoder, rotation and mirroring applied
            var raw = PagePixels.FromPage(page, 1600, _vm.GetEngine, _vm.GetAlgo);
            Dispatcher.UIThread.Post(() =>
            {
                if (_previewVersion != version) return;
                Bitmap? bmp = null;
                try
                {
                    if (raw is not null) bmp = PagePixels.ToBitmap(raw);
                }
                catch
                {
                    bmp = null;
                }
                var old = _previewImage.Source as IDisposable;
                _previewImage.Source = bmp;
                old?.Dispose();
                if (bmp is null)
                {
                    _previewHint.Text = _t("collection.preview.unsupported");
                    _previewHint.IsVisible = true;
                }
                else
                {
                    _previewHint.IsVisible = false;
                }
            });
        });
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
            await _vm.SetFolder(path);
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
            await _vm.AddFiles(paths);
        }
    }

    private async Task BrowseOutputFolderClicked()
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;
        var current = CaptureDocument();
        var folders = await topLevel.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = _t("collection.output_folder"),
            AllowMultiple = false,
        });
        if (current() && folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
        {
            _vm.SetOutput(path, _vm.OutputName);
        }
    }
}
