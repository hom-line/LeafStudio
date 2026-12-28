using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Workspace;
using AvaloniaGrid = Avalonia.Controls.Grid;

namespace DuplexScanPDF.Shell.UI.Edit;

/// <summary>③ content editing on the document shared with collection and repair.</summary>
public sealed partial class EditPage : UserControl
{
    public static class Names
    {
        public const string Undo = "EditUndo", Redo = "EditRedo", Reset = "EditReset";
        public const string TurnRight = "EditTurnRight", TurnLeft = "EditTurnLeft", MirrorH = "EditMirrorH", MirrorV = "EditMirrorV";
        public const string Pages = "EditPages", Canvas = "EditCanvas";
        /// <summary>S4.10 R2: the text dialog's close icon (EditTextCancel stays).</summary>
        public const string TextCloseIcon = "EditTextCloseIcon";
        public const string Tool = "EditTool";
        public const string BrushColor = "EditBrushColor", BrushWidth = "EditBrushWidth", BrushOpacity = "EditBrushOpacity";
        public const string BrushStraight = "EditBrushStraight", Smoothing = "EditSmoothing", Pressure = "EditPressure", MosaicStrength = "EditMosaicStrength";
        public const string AddText = "EditAddText", AddShape = "EditAddShape", AddPicture = "EditAddPicture";
        public const string Layer = "EditLayer", RemoveObject = "EditRemoveObject";
        public const string OutputFolder = "EditOutputFolder", OutputName = "EditOutputName", Export = "EditExport", Status = "EditStatus";
        public const string MosaicNotice = "EditMosaicNotice";
        /// <summary>S4.3b contract: the "PDF tools ▾" button (a Button whose Flyout is a MenuFlyout) and its four
        /// MenuItems, named <see cref="PdfToolsItem"/>(tool) for each of <see cref="PdfToolsViewModel.ToolKeys"/>;
        /// S4.3c2: then a Separator and three more for <see cref="PdfToolsViewModel.SignToolKeys"/>.</summary>
        public const string PdfTools = "EditPdfTools";
        public static string PdfToolsItem(string tool) => "EditPdfTools_" + tool;

        // ---- S4.10 R2 contract (flow layout, _handoff/S4_10_R2_CODEX_DISPATCH_zh_TW.md 3): new names; all names above stay
        /// <summary>The icon toolbar (holds <see cref="ToolbarItems"/>).</summary>
        public const string Toolbar = "EditToolbar";
        /// <summary>The bottom <see cref="Design.ActionRail"/>: segments <see cref="RailPen"/>, <see cref="RailColor"/>,
        /// <see cref="RailWidth"/>, <see cref="RailMore"/>.</summary>
        public const string Rail = "EditRail";
        public const int RailPen = 0, RailColor = 1, RailWidth = 2, RailMore = 3;
        /// <summary>The pen state icon (<see cref="Design.ToolStateIcon"/>) on the pen segment.</summary>
        public const string ToolIcon = "EditToolIcon";
        /// <summary>The card above the rail shown while <see cref="RailMore"/> is open; holds the old brush and output controls.</summary>
        public const string MoreCard = "EditMoreCard";
        public const string OpacitySlider = "EditOpacitySlider", WidthSlider = "EditWidthSlider", WidthValue = "EditWidthValue";
        /// <summary>The pick button of a tool (<see cref="EditViewModel.Tools"/>) in the pen segment.</summary>
        public static string Pick(string tool) => "EditPick_" + tool;
        /// <summary>The button of colour <paramref name="index"/> of <see cref="Design.ToolState.Palette"/> in the colour segment.</summary>
        public static string ColorDot(int index) => "EditColor_" + index;
        /// <summary>The toolbar's items, in order (Tab order too).</summary>
        public static readonly IReadOnlyList<string> ToolbarItems =
            [Undo, Redo, Reset, TurnRight, TurnLeft, MirrorH, MirrorV, AddText, OcrNames.Toggle, AddShape, AddPicture, Layer, RemoveObject, PdfTools];
    }

    private readonly Func<string, string> _t;
    private readonly ComboBox _tool, _color, _smooth, _layer;
    private readonly NumericUpDown _width, _opacity, _strength;
    private readonly CheckBox _straight, _pressure;
    private readonly TextBox _outputFolder, _outputName;
    private readonly TextBlock _status, _notice;
    private readonly TextBlock _source;
    private readonly Button _undo, _redo, _export, _applyTextButton;
    private readonly BrushPicker _picker;
    private readonly Border _moreCard, _noticePill;
    private readonly LeafFrame _dialog;
    private readonly TextBox _dialogText, _dialogColor;
    private readonly ComboBox _dialogFamily;
    private readonly NumericUpDown _dialogSize;
    private readonly CheckBox _dialogCover;
    private string? _editingId;
    private bool _syncing;
    private TextDialogFields? _fields;
    private readonly List<MenuItem> _pdfToolItems = [];
    private readonly PdfToolsPanel? _pdfToolsPanel;
    private readonly SignPanel? _signPanel;
    private readonly SignatureListPanel? _signatureListPanel;
    private readonly TrustRootsPanel? _trustRootsPanel;

    public EditPage(EditViewModel vm, Func<string, string> text, string title, ThumbnailCache thumbnails, UiPrefs? prefs = null, bool english = false)
        : this(vm, text, title, thumbnails, prefs, english, null) { }

    internal EditPage(EditViewModel vm, Func<string, string> text, string title, ThumbnailCache thumbnails,
        UiPrefs? prefs, bool english, ShellViewModel? shell)
    {
        ViewModel = vm;
        _recognitionShell = shell;
        Prefs = prefs;
        English = english;
        _t = text;
        Name = "EditPage";
        Grid = new PageGrid(thumbnails) { Name = Names.Pages, Text = text, Width = 200 };
        AutomationProperties.SetName(Grid, _t("workspace.pages"));
        Canvas = new EditOcrOverlay(vm.Repair.EngineSource, vm.Repair.AlgoSource) { Name = Names.Canvas };
        var context = new ContextMenu
        {
            Placement = PlacementMode.Custom,
            CustomPopupPlacementCallback = LeafMenuFlyout.KeepInsideWindow,
        };
        foreach (var (key, action) in new (string, Action)[]
        {
            ("turn_right", () => vm.TurnPages(90)), ("turn_left", () => vm.TurnPages(270)),
            ("mirror_h", () => vm.TurnPages(0, "h")), ("mirror_v", () => vm.TurnPages(0, "v")),
            ("tool.pen", () => vm.SetTool("pen")), ("tool.pencil", () => vm.SetTool("pencil")),
            ("tool.highlighter", () => vm.SetTool("highlighter")), ("tool.mosaic", () => vm.SetTool("mosaic")),
            ("add_text", () => OpenTextDialog(null)),
        })
        {
            var item = new MenuItem { Header = _t("edit." + key) };
            item.Click += (_, _) => action();
            context.Items.Add(item);
        }
        if (vm.PdfTools is { } pdfTools)
        {
            _pdfToolsPanel = new PdfToolsPanel(pdfTools, text);
            _signPanel = new SignPanel(pdfTools, text);
            _signatureListPanel = new SignatureListPanel(pdfTools, text);
            _trustRootsPanel = new TrustRootsPanel(pdfTools, text);
            _signatureListPanel.TrustRequested += (_, _) => OpenPdfTool(PdfToolsViewModel.TrustRoots);
            var pdfButton = IconButton(Names.PdfTools, "pdftools.menu", "pdf-tools", () => { });
            var flyout = new LeafMenuFlyout();
            foreach (string tool in PdfToolsViewModel.ToolKeys)
            {
                var item = PdfToolItem(tool, true);
                flyout.Items.Add(item);
                _pdfToolItems.Add(item);
            }
            flyout.Items.Add(new Separator());
            foreach (string tool in PdfToolsViewModel.SignToolKeys)
            {
                var item = PdfToolItem(tool, true);
                flyout.Items.Add(item);
                _pdfToolItems.Add(item);
            }
            flyout.Opening += (_, _) => RefreshPdfToolsMenu();
            pdfButton.Flyout = flyout;
            _pdfToolsButton = pdfButton;
            var contextPdf = new MenuItem { Header = _t("pdftools.menu") };
            foreach (string tool in PdfToolsViewModel.ToolKeys)
            {
                var item = PdfToolItem(tool, false);
                contextPdf.Items.Add(item);
                _pdfToolItems.Add(item);
            }
            contextPdf.Items.Add(new Separator());
            foreach (string tool in PdfToolsViewModel.SignToolKeys)
            {
                var item = PdfToolItem(tool, false);
                contextPdf.Items.Add(item);
                _pdfToolItems.Add(item);
            }
            context.Items.Add(contextPdf);
            context.AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key != Key.Escape || !contextPdf.IsSubMenuOpen) return;
                contextPdf.IsSubMenuOpen = false;
                contextPdf.Focus();
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
        }
        AutomationProperties.SetName(context, _t("edit.context"));
        Canvas.AddHandler(ContextRequestedEvent, (_, e) =>
        {
            context.PlacementRect = e.TryGetPosition(Canvas, out var point) ? new Rect(point, new Size(1, 1)) : null;
        }, RoutingStrategies.Tunnel);
        Canvas.ContextMenu = context;

        var top = new StackPanel { Spacing = 6 };
        top.Children.Add(new TextBlock { Text = title, [!TextBlock.FontSizeProperty] = LeafType.Of(24), FontWeight = Avalonia.Media.FontWeight.SemiBold });
        _source = new TextBlock { Text = _t("edit.source") + " " + vm.Shared.SourceFolder, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
        top.Children.Add(_source);
        var toolbar = Row();
        toolbar.Name = Names.Toolbar;
        toolbar.Spacing = 2;
        toolbar.HorizontalAlignment = HorizontalAlignment.Right;
        toolbar.Margin = new Thickness(0, 0, 0, 4);
        _undo = IconButton(Names.Undo, "edit.undo", "undo", () => vm.Undo());
        _redo = IconButton(Names.Redo, "edit.redo", "redo", () => vm.Redo());
        toolbar.Children.Add(_undo); toolbar.Children.Add(_redo);
        toolbar.Children.Add(IconButton(Names.Reset, "edit.reset", "reset", () => vm.Reset()));
        toolbar.Children.Add(ToolbarDivider());
        toolbar.Children.Add(IconButton(Names.TurnRight, "edit.turn_right", "rotate", () => vm.TurnPages(90)));
        toolbar.Children.Add(IconButton(Names.TurnLeft, "edit.turn_left", "turn-left", () => vm.TurnPages(270)));
        toolbar.Children.Add(IconButton(Names.MirrorH, "edit.mirror_h", "mirror-h", () => vm.TurnPages(0, "h")));
        toolbar.Children.Add(IconButton(Names.MirrorV, "edit.mirror_v", "mirror-v", () => vm.TurnPages(0, "v")));
        toolbar.Children.Add(ToolbarDivider());
        toolbar.Children.Add(IconButton(Names.AddText, "edit.add_text", "text", () => OpenTextDialog(null)));
        _ocrToggle = IconButton(OcrNames.Toggle, "edit.ocr.title", "page-ocr", TogglePageOcr);
        toolbar.Children.Add(_ocrToggle);
        toolbar.Children.Add(Button(HandwritingNames.Button, "edit.hw.button", OpenHandwritingBoard));
        var shape = IconButton(Names.AddShape, "edit.add_shape", "shape", () => { });
        var shapeMenu = new LeafMenuFlyout();
        foreach (string key in new[] { "rect", "roundrect", "ellipse", "circle", "triangle", "diamond", "arrow", "line" })
        {
            var item = new MenuItem { Header = _t("repair.shape." + key) };
            item.Click += (_, _) => Canvas.BeginShape(key);
            shapeMenu.Items.Add(item);
        }
        shape.Flyout = shapeMenu;
        toolbar.Children.Add(shape);
        toolbar.Children.Add(IconButton(Names.AddPicture, "edit.add_picture", "picture", async () => await AddPicture()));
        _layer = new ComboBox { Name = Names.Layer, Width = 120, Height = 40, ItemsSource = new[] { "front", "up", "down", "back" }, PlaceholderText = _t("edit.layer"),
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((value, _) => new TextBlock { Text = value is null ? "" : _t("edit.layer." + value) }) };
        ToolTip.SetTip(_layer, _t("edit.layer"));
        AutomationProperties.SetName(_layer, _t("edit.layer"));
        _layer.SelectionChanged += (_, _) => { if (!_syncing && _layer.SelectedItem is string op) { vm.Reorder(op); _layer.SelectedItem = null; } };
        toolbar.Children.Add(_layer);
        toolbar.Children.Add(IconButton(Names.RemoveObject, "edit.delete", "delete", () => vm.Repair.RemoveSelectedObject()));
        if (_pdfToolsButton is not null) { toolbar.Children.Add(ToolbarDivider()); toolbar.Children.Add(_pdfToolsButton); }
        var toolbarShell = new Border { CornerRadius = new CornerRadius(28),
            Padding = new Thickness(6, 4), HorizontalAlignment = HorizontalAlignment.Right, Child = toolbar };
        toolbarShell[!Border.BackgroundProperty] = Leaf.Res("Bar");
        top.Children.Add(toolbarShell);

        var moreContent = new StackPanel { Spacing = 5 };
        moreContent.Children.Add(Label("edit.brush"));
        _tool = new ComboBox { Name = Names.Tool, ItemsSource = EditViewModel.Tools, SelectedItem = vm.Tool,
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((value, _) => new TextBlock { Text = _t("edit.tool." + value) }) };
        _tool.SelectionChanged += (_, _) => { if (!_syncing && _tool.SelectedItem is string tool) vm.SetTool(tool); };
        moreContent.Children.Add(_tool);
        moreContent.Children.Add(Label("edit.color"));
        _color = new ComboBox { Name = Names.BrushColor, ItemsSource = new[] { "#000000", "#454545", "#e53935", "#fff000", "#ffffff", "#1976d2", "#43a047" }, SelectedItem = vm.Brush.Color };
        _color.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((code, _) =>
        {
            var row = Row();
            row.Children.Add(new LeafSwatch(code ?? "#000000", English) { Width = 16, Height = 16 });
            row.Children.Add(new TextBlock { Text = LeafSwatch.ColorName(code ?? "#000000", English) });
            return row;
        });
        _color.SelectionChanged += (_, _) => { if (!_syncing && _color.SelectedItem is string c) vm.SetBrushColor(c); };
        moreContent.Children.Add(_color);
        moreContent.Children.Add(Label("edit.width"));
        _width = new NumericUpDown { Name = Names.BrushWidth, Minimum = .2m, Maximum = 24, Increment = .2m, Value = (decimal)vm.Brush.Width };
        _width.ValueChanged += (_, _) => { if (!_syncing && _width.Value is { } v) vm.SetBrushWidth((double)v); };
        moreContent.Children.Add(_width);
        moreContent.Children.Add(Label("edit.opacity"));
        _opacity = new NumericUpDown { Name = Names.BrushOpacity, Minimum = 0, Maximum = 100, Value = vm.Brush.Opacity };
        _opacity.ValueChanged += (_, _) => { if (!_syncing && _opacity.Value is { } v) vm.SetBrushOpacity((int)v); };
        moreContent.Children.Add(_opacity);
        _straight = new CheckBox { Name = Names.BrushStraight, Content = _t("edit.straight"), IsChecked = vm.Brush.Mode == "straight" };
        _straight.IsCheckedChanged += (_, _) => { if (!_syncing) vm.SetBrushMode(_straight.IsChecked == true); };
        moreContent.Children.Add(_straight);
        moreContent.Children.Add(Label("edit.smoothing"));
        _smooth = new ComboBox { Name = Names.Smoothing, ItemsSource = new[] { "off", "normal", "strong" }, SelectedItem = "normal",
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((value, _) => new TextBlock { Text = _t("edit.smoothing." + value) }) };
        _smooth.SelectionChanged += (_, _) => { if (!_syncing) vm.SetSmoothing(_smooth.SelectedItem switch { "off" => InkOps.SmoothOff, "strong" => InkOps.SmoothStrong, _ => InkOps.SmoothNormal }); };
        moreContent.Children.Add(_smooth);
        _pressure = new CheckBox { Name = Names.Pressure, Content = _t("edit.pressure"), IsChecked = vm.Brush.Pressure };
        _pressure.IsCheckedChanged += (_, _) => { if (!_syncing) vm.SetPressure(_pressure.IsChecked == true); };
        moreContent.Children.Add(_pressure);
        moreContent.Children.Add(Label("edit.mosaic_strength"));
        _strength = new NumericUpDown { Name = Names.MosaicStrength, Minimum = 1, Maximum = 3, Value = vm.Brush.MosaicStrength };
        _strength.ValueChanged += (_, _) => { if (!_syncing && _strength.Value is { } v) vm.SetMosaicStrength((int)v); };
        moreContent.Children.Add(_strength);
        _notice = new TextBlock { Name = Names.MosaicNotice, Text = _t("edit.mosaic_notice"), TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = vm.MosaicNoticeShown };
        _notice[!TextBlock.ForegroundProperty] = Leaf.Res("Warn");
        _noticePill = new Border { CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 4), Child = _notice, IsVisible = vm.MosaicNoticeShown };
        _noticePill[!Border.BackgroundProperty] = Leaf.Res("WarnSoft");
        moreContent.Children.Add(new Separator());
        moreContent.Children.Add(Label("edit.output"));
        moreContent.Children.Add(Label("edit.output_folder"));
        _outputFolder = new TextBox { Name = Names.OutputFolder, Text = vm.Shared.OutputFolder };
        _outputFolder.LostFocus += (_, _) => { if (!_syncing) vm.Shared.SetOutput(_outputFolder.Text ?? "", vm.Shared.OutputName); };
        moreContent.Children.Add(_outputFolder);
        moreContent.Children.Add(Label("edit.output_name"));
        _outputName = new TextBox { Name = Names.OutputName, Text = vm.Shared.OutputName };
        _outputName.LostFocus += (_, _) => { if (!_syncing) vm.Shared.SetOutput(vm.Shared.OutputFolder, _outputName.Text ?? ""); };
        moreContent.Children.Add(_outputName);
        var moreScroll = new ScrollViewer { Content = moreContent, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _moreCard = new Border { Name = Names.MoreCard,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(24), Padding = new Thickness(16),
            Width = 280, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Opacity = 0, IsHitTestVisible = false, Child = moreScroll };
        _moreCard[!Border.BackgroundProperty] = Leaf.Res("Card");
        _moreCard[!Border.BorderBrushProperty] = Leaf.Res("Border");
        _picker = new BrushPicker(vm, text, prefs, english);
        _moreCard.Loaded += (_, _) =>
        {
            if (_picker.Rail.ExpandedIndex == Names.RailMore) return;
            _moreCard.IsVisible = false;
            _moreCard.Opacity = 1;
            _moreCard.IsHitTestVisible = true;
        };
        _picker.Rail.ExpandedChanged += () => _moreCard.IsVisible = _picker.Rail.ExpandedIndex == Names.RailMore;
        _moreCard.KeyDown += (_, e) => { if (e.Key == Key.Escape && !e.Handled) { _picker.Rail.Collapse(); _picker.Rail.Focus(NavigationMethod.Tab); e.Handled = true; } };
        _export = new LeafButton(LeafButtonKind.Primary, _t("edit.export"), "export", Prefs, English) { Name = Names.Export };
        _export.Click += async (_, _) => await ExportWithRepairNotice();

        _dialogText = new TextBox { AcceptsReturn = true, Height = 100, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        _dialogFamily = new ComboBox { ItemsSource = EditViewModel.FontFamilies, SelectedItem = EditViewModel.FontFamilies[0] };
        _dialogSize = new NumericUpDown { Minimum = 6, Maximum = 144, Value = 20 };
        _dialogColor = new TextBox { Text = "#000000" };
        AutomationProperties.SetName(_dialogText, _t("edit.text"));
        AutomationProperties.SetName(_dialogFamily, _t("edit.font"));
        AutomationProperties.SetName(_dialogSize, _t("edit.size"));
        AutomationProperties.SetName(_dialogColor, _t("edit.color"));
        _dialogCover = new CheckBox { Content = _t("edit.cover") };
        var dialogBody = new StackPanel { Spacing = 5 };
        dialogBody.Children.Add(Label("edit.text")); dialogBody.Children.Add(_dialogText);
        dialogBody.Children.Add(Label("edit.font")); dialogBody.Children.Add(_dialogFamily);
        dialogBody.Children.Add(Label("edit.size")); dialogBody.Children.Add(_dialogSize);
        dialogBody.Children.Add(Label("edit.color")); dialogBody.Children.Add(_dialogColor);
        dialogBody.Children.Add(_dialogCover);
        BuildRegionTextOptions(dialogBody);
        var dialogButtons = Row();
        _applyTextButton = Button("EditTextApply", "edit.apply", ApplyText);
        dialogButtons.Children.Add(_applyTextButton);
        dialogButtons.Children.Add(Button("EditTextCancel", "edit.cancel", CloseTextDialog));
        dialogBody.Children.Add(dialogButtons);
        // the text dialog floats over the page (in the right column it could open below the visible part)
        // S4.10 R2 (D119 A): the Leaf floating-panel frame (theme colours, title bar, close icon, Esc, fade in)
        _dialog = new LeafFrame(dialogBody, new TextBlock { Text = _t("edit.add_text") }, CloseTextDialog, Names.TextCloseIcon, _t("edit.cancel"), scroll: false)
        {
            IsVisible = false, Width = 320,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            AnimationsEnabled = Animations,
        };
        foreach (var frame in new[] { _pdfToolsPanel?.Frame, _signPanel?.Frame, _signatureListPanel?.Frame, _trustRootsPanel?.Frame })
            if (frame is not null) frame.AnimationsEnabled = Animations;

        var body = new AvaloniaGrid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"), Margin = new Thickness(24, 20) };
        AvaloniaGrid.SetColumnSpan(top, 2); body.Children.Add(top);
        AvaloniaGrid.SetRow(Grid, 1); body.Children.Add(Grid);
        var center = new Panel { Margin = new Thickness(10, 0) };
        center.Children.Add(Canvas);
        if (shell is not null)
            toolbar.Children.Add(Components.DocumentInfoView.Attach(this, center, Grid, vm.Shared, shell, ShellViewModel.EditKey, OpenPdfTool));
        center.Children.Add(_dialog);
        if (_pdfToolsPanel is not null) center.Children.Add(_pdfToolsPanel);
        if (_signPanel is not null) center.Children.Add(_signPanel);
        if (_signatureListPanel is not null) center.Children.Add(_signatureListPanel);
        if (_trustRootsPanel is not null) center.Children.Add(_trustRootsPanel);
        center.Children.Add(_moreCard);
        _recognitionRoot = body;
        _recognitionCenter = center;
        BuildRegionMenu(context);
        BuildSmartInk(context, top, center);
        BuildPageOcr(center);
        BuildRepairPane(center);
        center.SizeChanged += (_, _) =>
        {
            _moreCard.MaxHeight = center.Bounds.Height;
            foreach (var panel in new Control?[] { _pdfToolsPanel, _signPanel, _signatureListPanel, _trustRootsPanel })
            {
                if (panel is null) continue;
                panel.MaxHeight = Math.Min(680, center.Bounds.Height);
                panel.MaxWidth = center.Bounds.Width;
            }
        };
        AvaloniaGrid.SetRow(center, 1); AvaloniaGrid.SetColumn(center, 1); body.Children.Add(center);
        var railRow = Row();
        railRow.HorizontalAlignment = HorizontalAlignment.Right;
        railRow.VerticalAlignment = VerticalAlignment.Center;
        railRow.Margin = new Thickness(0, 12, 0, 4);
        railRow.Children.Add(_picker.Rail);
        railRow.Children.Add(_export);
        AvaloniaGrid.SetRow(railRow, 2); AvaloniaGrid.SetColumnSpan(railRow, 2); body.Children.Add(railRow);
        _status = new Restore.RestoreStatusRegion { Name = Names.Status, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(_status, _t("edit.ocr.status"));
        Avalonia.Automation.AutomationProperties.SetLiveSetting(_status, Avalonia.Automation.AutomationLiveSetting.Polite);
        _status[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        var statusRow = Row();
        statusRow.Children.Add(_status);
        statusRow.Children.Add(_noticePill);
        AvaloniaGrid.SetRow(statusRow, 3); AvaloniaGrid.SetColumnSpan(statusRow, 2); body.Children.Add(statusRow);
        Content = body;

        Grid.SelectionChanged += (_, _) => { if (!_syncing) vm.SelectPages(Grid.SelectedUids); };
        Canvas.ShapeDrawn += (kind, x, y, w, h, points) => vm.Repair.AddShape(kind, x, y, w, h, points);
        Canvas.ObjectChanged += vm.Repair.UpdateObject;
        Canvas.SelectionChanged += vm.Repair.SelectObject;
        Canvas.DeleteRequested += id => { vm.Repair.SelectObject(id); vm.Repair.RemoveSelectedObject(); };
        Canvas.StrokeDrawn += stroke => { var (w, h) = Canvas.PictureSize; vm.EndStroke(stroke, w, h); };
        Canvas.BrushCancelled += () => vm.SetTool("select");
        Canvas.TextEditRequested += OpenTextDialog;
        Canvas.KeyDown += (_, e) =>
        {
            if ((e.KeyModifiers & KeyModifiers.Control) != 0 && e.Key == Key.R)
            {
                vm.TurnPages((e.KeyModifiers & KeyModifiers.Shift) != 0 ? 270 : 90); e.Handled = true;
            }
        };
        RefreshDocument(); SyncBrush(); RefreshState();
        HandleOpenRequest();
    }

    public EditViewModel ViewModel { get; }
    public PageGrid Grid { get; }
    public PageCanvas Canvas { get; }
    public TextDialogFields? TextDialog => _fields;

    public void OpenTextDialog(string? id) => OpenTextDialog(id, null);

    private void OpenTextDialog(string? id, string? regionText, RegionTextDraft? draft = null)
    {
        Board?.Cancel();
        CloseRegionStrip();
        CloseFormula();
        var obj = id is null ? null : ViewModel.Document.Objects.FirstOrDefault(o => o.Id == id && o.Kind == "text");
        _editingId = obj?.Id;
        _regionTextDialog = regionText is not null;
        _regionDialogArea = _regionTextDialog ? ViewModel.MarqueeArea : null;
        _regionDialogUid = _regionTextDialog ? ViewModel.MarqueePageUid : null;
        _dialogText.Text = obj?.Text ?? regionText ?? "";
        _dialogFamily.SelectedItem = obj?.FontFamily ?? EditViewModel.FontFamilies[0];
        _dialogSize.Value = obj?.FontSize ?? 20;
        _dialogColor.Text = obj?.TextColor ?? "#000000";
        ConfigureRegionText(draft);
        _dialogCover.IsChecked = _regionTextDialog || !string.IsNullOrEmpty(obj?.Background);
        _applyTextButton.Content = _t(_regionTextDialog ? "edit.ocr.apply" : "edit.apply");
        _fields = new TextDialogFields
        {
            GetText = () => _dialogText.Text ?? "", SetText = v => _dialogText.Text = v,
            SetFamily = v => _dialogFamily.SelectedItem = v, SetSize = v => _dialogSize.Value = v,
            SetColor = v => _dialogColor.Text = v, SetCover = v => _dialogCover.IsChecked = v,
            Apply = ApplyText, Cancel = CloseTextDialog,
        };
        ClosePanels();
        if (!_dialog.IsVisible) _dialog.PlayOpen();
        _dialog.IsVisible = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (_dialog.IsVisible) _dialogText.Focus(); });
    }

    private void ApplyText()
    {
        string value = _dialogText.Text ?? "";
        string family = _dialogFamily.SelectedItem as string ?? EditViewModel.FontFamilies[0];
        int size = (int)(_dialogSize.Value ?? 20);
        string color = _dialogColor.Text ?? "#000000";
        bool cover = _dialogCover.IsChecked == true;
        if (_editingId is { } id) ViewModel.EditText(id, value, family, size, color, cover);
        else if (_regionTextDialog)
        {
            if (_regionDialogArea != ViewModel.MarqueeArea || _regionDialogUid != ViewModel.CurrentPage?.Uid ||
                _regionDraft is { } draft && !ViewModel.IsCurrentDraft(draft))
            {
                CloseTextDialog();
                return;
            }
            var position = _ocrPosition.SelectedIndex == AlignOcrPosition ? _regionDraft?.SuggestedPosition : null;
            if (_ocrCover.SelectedIndex == 2 && _regionDraft is { } repairDraft)
            {
                if (ViewModel.DraftRegionRepair(repairDraft, position is not null) is not { } draftForRepair) return;
                OpenRepairPane(draftForRepair, _regionDraftTrigger ?? Canvas, value, size, family, color);
                _ = PreviewRepairFromUi();
                return;
            }
            if (ViewModel.AddRegionText(value, family, size, color, cover, position) is null)
            {
                ViewModel.ReportEmptyRegionText();
                _dialogText.Focus();
                return;
            }
        }
        else ViewModel.AddText(value, family, size, color, cover);
        CloseTextDialog();
    }

    /// <summary>S4.10 R2: the shell's interface choices (animation, text labels); null in a bare page.</summary>
    public UiPrefs? Prefs { get; }
    /// <summary>S4.10 R2: the interface language is English (icon tooltips, colour names).</summary>
    public bool English { get; }
    private bool Animations() => Prefs?.AnimationsEnabled ?? true;
    /// <summary>S4.10 R2: the text dialog's Leaf frame.</summary>
    public LeafFrame TextDialogFrame => _dialog;

    private void CloseTextDialog()
    {
        var trigger = _regionTextDialog && _dialog.IsKeyboardFocusWithin ? _regionDraftTrigger : null;
        _regionDraftTrigger = null;
        _dialog.IsVisible = false;
        _fields = null;
        _editingId = null;
        _regionTextDialog = false;
        _regionDialogArea = null;
        _regionDialogUid = null;
        ConfigureRegionText(null);
        if (trigger is not null && (!trigger.IsEffectivelyVisible || !trigger.Focus(NavigationMethod.Tab)))
            Canvas.Focus(NavigationMethod.Tab);
    }
    private static StackPanel Row() => new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private TextBlock Label(string key) => new() { Text = _t(key) };
    private LeafButton IconButton(string name, string key, string glyph, Action action)
    {
        var button = new LeafButton(LeafButtonKind.Icon, _t(key), glyph, Prefs, English) { Name = name };
        button.Click += (_, _) => action();
        return button;
    }

    private static Border ToolbarDivider()
    {
        var divider = new Border { Width = 1, Height = 24, Margin = new Thickness(5, 0), VerticalAlignment = VerticalAlignment.Center };
        divider[!Border.BackgroundProperty] = Leaf.Res("Border");
        return divider;
    }

    private Button Button(string name, string key, Action action)
    {
        var b = new Button { Name = name, Content = _t(key) };
        b.Click += (_, _) => action();
        return b;
    }

    private async Task AddPicture()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var current = ViewContinuation.Capture(this, () => ViewModel.Document.Revision);
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = _t("edit.add_picture") });
        if (current() && files.FirstOrDefault()?.TryGetLocalPath() is { } path) await ViewModel.Repair.AddPicture(path, current);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ViewModel.Document.Changed += RefreshDocument;
        if (ViewModel.PdfTools is { } pdfTools) pdfTools.PropertyChanged += OnPdfToolsChanged;
        ViewModel.PropertyChanged += OnEditChanged;
        ViewModel.Repair.PropertyChanged += OnRepairChanged;
        ViewModel.Shared.PropertyChanged += OnSharedChanged;
        ViewModel.MosaicNotice += ShowMosaicNotice;
        SmartAttach();
        RefreshDocument(); SyncBrush(); RefreshState();
        HandleOpenRequest();
        RecognitionAttach();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ViewModel.Document.Changed -= RefreshDocument;
        if (ViewModel.PdfTools is { } pdfTools) pdfTools.PropertyChanged -= OnPdfToolsChanged;
        ViewModel.PropertyChanged -= OnEditChanged;
        ViewModel.Repair.PropertyChanged -= OnRepairChanged;
        ViewModel.Shared.PropertyChanged -= OnSharedChanged;
        ViewModel.MosaicNotice -= ShowMosaicNotice;
        SmartDetach();
        RecognitionDetach();
        base.OnDetachedFromVisualTree(e);
    }

    private void RefreshDocument()
    {
        _syncing = true;
        try
        {
            Grid.SetPages(ViewModel.Document.Pages);
            if (!Grid.SelectedUids.SequenceEqual(ViewModel.SelectedPages)) Grid.SelectUids(ViewModel.SelectedPages);
            Canvas.Show(ViewModel.CurrentPage, ViewModel.Document.Objects);
            Canvas.SelectObject(ViewModel.Repair.SelectedObject);
        }
        finally { _syncing = false; }
        RefreshState();
        RefreshPdfToolsMenu();
    }

    private void OnEditChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EditViewModel.Tool) or nameof(EditViewModel.Brush)) SyncBrush(!_picker.SliderChanging);
        if (e.PropertyName == nameof(EditViewModel.SelectedPages))
        {
            _syncing = true;
            try { Grid.SelectUids(ViewModel.SelectedPages); } finally { _syncing = false; }
        }
        if (e.PropertyName == nameof(EditViewModel.MosaicNoticeShown)) ShowMosaicNotice();
        RefreshState();
    }

    private void OnRepairChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == "SelectedObject") Canvas.SelectObject(ViewModel.Repair.SelectedObject);
    }

    private void OnSharedChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewModel.Shared.Status)) _isOcrStatus = false;
        _syncing = true;
        try
        {
            if (e.PropertyName == "OutputFolder") _outputFolder.Text = ViewModel.Shared.OutputFolder;
            if (e.PropertyName == "OutputName") _outputName.Text = ViewModel.Shared.OutputName;
            if (e.PropertyName == "SourceFolder") _source.Text = _t("edit.source") + " " + ViewModel.Shared.SourceFolder;
        }
        finally { _syncing = false; }
        RefreshState();
    }

    private void SyncBrush(bool animate = false)
    {
        _syncing = true;
        try
        {
            var b = ViewModel.Brush;
            Canvas.Brush = ViewModel.Tool == "select" ? null : b;
            _tool.SelectedItem = ViewModel.Tool;
            _color.SelectedItem = b.Color;
            _width.Value = (decimal)b.Width;
            _opacity.Value = b.Opacity;
            _straight.IsChecked = b.Mode == "straight";
            _smooth.SelectedItem = b.Smoothing <= InkOps.SmoothOff ? "off" : b.Smoothing >= InkOps.SmoothStrong ? "strong" : "normal";
            _pressure.IsChecked = b.Pressure;
            _strength.Value = b.MosaicStrength;
            _picker.Sync(animate);
        }
        finally { _syncing = false; }
    }

    private void ShowMosaicNotice()
    {
        _notice.IsVisible = ViewModel.MosaicNoticeShown;
        _noticePill.IsVisible = ViewModel.MosaicNoticeShown;
    }
    private void RefreshState()
    {
        _undo.IsEnabled = ViewModel.CanUndo;
        _redo.IsEnabled = ViewModel.CanRedo;
        _export.IsEnabled = ViewModel.Shared.CanExport;
        _status.Text = !_isOcrStatus && !string.IsNullOrEmpty(ViewModel.Shared.Status) ? ViewModel.Shared.Status : ViewModel.Status;
    }

    private readonly Button? _pdfToolsButton;
    private MenuItem PdfToolItem(string tool, bool named)
    {
        var item = new MenuItem { Name = named ? Names.PdfToolsItem(tool) : null, Header = _t("pdftools.item." + tool) };
        item.Click += (_, _) => OpenPdfTool(tool);
        return item;
    }

    private void OnPdfToolsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PdfToolsViewModel.Busy)) RefreshPdfToolsMenu();
        if (e.PropertyName == nameof(PdfToolsViewModel.OpenRequest)) HandleOpenRequest();
    }

    private void HandleOpenRequest()
    {
        if (ViewModel.PdfTools?.TakeOpenRequest() is { } request)
            OpenPdfTool(request.Tool, request.Pdf);
    }

    private void OpenPdfTool(string tool, string? pdf = null)
    {
        ClosePanels();
        if (_dialog.IsVisible) CloseTextDialog();
        if (tool == PdfToolsViewModel.Sign) _signPanel?.Open(pdf ?? ViewModel.PdfTools?.DocumentPdf);
        else if (tool == PdfToolsViewModel.SignatureList) _signatureListPanel?.Open(pdf ?? ViewModel.PdfTools?.DocumentPdf);
        else if (tool == PdfToolsViewModel.TrustRoots) _trustRootsPanel?.Open();
        else _pdfToolsPanel?.Open(tool, pdf);
    }

    /// <summary>S4.10 R2 spec 3: one floating panel at a time (the text dialog included).</summary>
    private void ClosePanels()
    {
        _pdfToolsPanel?.Close();
        _signPanel?.Close();
        _signatureListPanel?.Close();
        _trustRootsPanel?.Close();
    }

    private void RefreshPdfToolsMenu()
    {
        if (ViewModel.PdfTools is not { } tools) return;
        foreach (var item in _pdfToolItems)
        {
            string? tool = PdfToolsViewModel.ToolKeys.Concat(PdfToolsViewModel.SignToolKeys).FirstOrDefault(k => item.Name == Names.PdfToolsItem(k)
                || Equals(item.Header, _t("pdftools.item." + k)));
            if (tool is null) continue;
            var state = tools.State(tool);
            item.IsEnabled = state.Enabled;
            ToolTip.SetTip(item, state.Enabled ? null : state.Reason);
        }
    }
}

public sealed class TextDialogFields
{
    public required Func<string> GetText { get; init; }
    public required Action<string> SetText { get; init; }
    public required Action<string> SetFamily { get; init; }
    public required Action<int> SetSize { get; init; }
    public required Action<string> SetColor { get; init; }
    public required Action<bool> SetCover { get; init; }
    public required Action Apply { get; init; }
    public required Action Cancel { get; init; }
}
