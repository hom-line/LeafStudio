using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.Restore;

/// <summary>⑥ 修復調整：來源和檢視在上方，預覽居中，處理步驟在下方流軌。</summary>
public sealed partial class RestorePage : UserControl
{
    /// <summary>S4.10 R4 contract names. The original names remain available to existing tests.</summary>
    public static partial class Names
    {
        public const string Page = "RestorePage", Add = "RestoreAdd", Pdf = "RestorePdf", Sources = "RestoreSources";
        public const string Editor = "RestoreEditor", Result = "RestoreResult", Compare = "RestoreCompare", CentreHint = "RestoreCentreHint";
        public const string Detect = "RestoreDetect", AddBox = "RestoreAddBox", Delete = "RestoreDelete", Rectify = "RestoreRectify";
        public const string Light = "RestoreLight", Output = "RestoreOutput", Export = "RestoreExport", Status = "RestoreStatus", Cancel = "RestoreCancel";
        public const string ViewFrame = "RestoreViewFrame", ViewResult = "RestoreViewResult", ViewCompare = "RestoreViewCompare";
        public const string SourceBar = "RestoreSourceBar", Views = "RestoreViews", PreviewArea = "RestorePreviewArea", Hint = "RestoreHint";
        public const string Rail = "RestoreRail", BoxesIcon = "RestoreBoxesIcon", LightIcon = "RestoreLightIcon", FormatIcon = "RestoreFormatIcon";
        public const string Busy = "RestoreBusy", Progress = "RestoreProgress";
        public const string LightPrefix = "RestoreLight_", OutputPrefix = "RestoreOutput_";
        public const string ClearStrength = "RestoreClearStrength";
        public const int RailBoxes = 0, RailLight = 1, RailRetouch = 2, RailText = 3, RailFormat = 4;
        public static readonly IReadOnlyList<string> SourceItems = [Add, Pdf];
        public static readonly IReadOnlyDictionary<string, int> SegmentOf = new Dictionary<string, int>
        {
            [Detect] = RailBoxes, [AddBox] = RailBoxes, [Delete] = RailBoxes, [Light] = RailLight,
            [RecognitionLanguage] = RailText, [Recognize] = RailText, [Output] = RailFormat,
        };
    }

    private readonly RestoreViewModel _vm;
    private readonly Func<string, string> _t;
    private readonly ListBox _list;
    private readonly CornerEditor _editor;
    private readonly Image _result;
    private readonly CompareView _compare;
    private readonly RestoreStatusRegion _status;
    private readonly TextBlock _centreHint, _hint;
    private readonly ProgressBar _progress;
    private readonly Button _cancel;
    private readonly ActionRail _rail;
    private readonly LightModeIcon _lightIcon;
    private readonly NumericUpDown _clearStrength;
    private readonly Control _busyStrip;
    private readonly StackPanel _optionParking = new() { Width = 0, Height = 0, ClipToBounds = true };
    private readonly List<(Border Host, Control Options)> _parkedOptions = [];
    private readonly Dictionary<LightMode, RadioButton> _lightButtons = [];
    private readonly Dictionary<RestoreOutput, RadioButton> _outputButtons = [];
    private readonly Dictionary<RestoreViewKind, RadioButton> _viewButtons = [];
    private readonly List<Control> _actions = [];
    private CancellationTokenSource? _busyDelay;
    private int _reopenSegment = -1;
    private RestoreOutput _output = RestoreOutput.Png;
    private bool _syncing;

    internal static readonly RestoreOutput[] Outputs = [RestoreOutput.Png, RestoreOutput.Jpeg, RestoreOutput.PdfAll, RestoreOutput.PdfEach];

    public RestorePage(RestoreViewModel vm, Func<string, string> text, string title, UiPrefs? prefs = null, bool english = false)
    {
        _vm = vm;
        _t = text;
        Prefs = prefs;
        English = english;
        Name = Names.Page;
        Focusable = true;
        IsTabStop = false;

        var top = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 12) };
        top.Children.Add(new TextBlock { Text = title, [!TextBlock.FontSizeProperty] = LeafType.Of(24), FontWeight = FontWeight.SemiBold });
        var sourceBar = new Grid { Name = Names.SourceBar, ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var sources = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        sources.Children.Add(Action(Names.Add, "restore.add", "picture", LeafButtonKind.Primary, async () => await PickImages()));
        sources.Children.Add(Action(Names.Pdf, "restore.pdf", "open", LeafButtonKind.Secondary, async () => await PickPdf()));
        sourceBar.Children.Add(sources);
        var views = new RadioButton[3];
        foreach (var (kind, key, name, index) in new[]
                 {
                     (RestoreViewKind.Frame, "restore.view.frame", Names.ViewFrame, 0),
                     (RestoreViewKind.Result, "restore.view.result", Names.ViewResult, 1),
                     (RestoreViewKind.Compare, "restore.view.compare", Names.ViewCompare, 2),
                 })
        {
            var button = new RadioButton { Name = name, Content = _t(key), GroupName = "RestoreViews", IsChecked = kind == _vm.View };
            button.IsCheckedChanged += (_, _) => { if (!_syncing && button.IsChecked == true) _vm.SetView(kind); };
            button.Click += (_, _) => _vm.SetView(kind);
            _viewButtons[kind] = button;
            views[index] = button;
        }
        var viewsGroup = LeafSegments.Group(views);
        viewsGroup.Name = Names.Views;
        Grid.SetColumn(viewsGroup, 1);
        sourceBar.Children.Add(viewsGroup);
        top.Children.Add(sourceBar);
        top.Children.Add(RetouchTools());
        top.Children.Add(CreateBackgroundToolbar());

        _list = new ListBox { Name = Names.Sources, Width = 200, TabIndex = 30 };
        AutomationProperties.SetName(_list, _t("restore.sources"));
        _list.SelectionChanged += (_, _) =>
        {
            if (_syncing || _list.SelectedItem is not ListBoxItem { Tag: { } tag }) return;
            if (tag is RestoreDoc d) _vm.Select(d);
            else if (tag is RestoreSource s) _vm.Select(s);
        };
        var left = new DockPanel { Width = 200 };
        var sourcesTitle = new TextBlock { Text = _t("restore.sources"), Margin = new Thickness(0, 0, 0, 6) };
        sourcesTitle.Classes.Add("section");
        DockPanel.SetDock(sourcesTitle, Dock.Top);
        left.Children.Add(sourcesTitle);
        AddCameraButton(left);
        left.Children.Add(_list);

        _editor = new CornerEditor(vm) { Name = Names.Editor, TabIndex = 40 };
        AutomationProperties.SetName(_editor, _t("restore.view.frame"));
        _result = new Image { Name = Names.Result, Stretch = Stretch.Uniform, Margin = new Thickness(16) };
        _compare = new CompareView(vm) { Name = Names.Compare };
        _centreHint = new TextBlock { Name = Names.CentreHint, TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 420, TextAlignment = TextAlignment.Center };
        _centreHint.Classes.Add("muted");
        _hint = new TextBlock { Name = Names.Hint, Text = _t("restore.hint"), TextWrapping = TextWrapping.Wrap,
            [!TextBlock.FontSizeProperty] = LeafType.Of(12), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(12, 0, 12, 12), IsHitTestVisible = false };
        _hint[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        var preview = new Border { Name = Names.PreviewArea, CornerRadius = new CornerRadius(8),
            Margin = new Thickness(12, 0, 0, 0), ClipToBounds = true };
        preview[!Border.BackgroundProperty] = Leaf.Res("Bar");
        var panel = new Panel();
        panel.Children.Add(_editor);
        panel.Children.Add(_result);
        panel.Children.Add(CreateRegionEditor());
        panel.Children.Add(_compare);
        panel.Children.Add(_centreHint);
        panel.Children.Add(_hint);
        panel.Children.Add(CreateBackgroundCanvas());
        _photoPreview = panel;
        preview.Child = new Panel { Children = { panel, CreateCameraPanel() } };

        var boxOptions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        boxOptions.Children.Add(Action(Names.Detect, "restore.detect", "detect", LeafButtonKind.Icon, async () => await _vm.DetectAgain()));
        boxOptions.Children.Add(Action(Names.AddBox, "restore.addbox", "add-box", LeafButtonKind.Icon,
            () => { _vm.AddBox(); return Task.CompletedTask; }));
        boxOptions.Children.Add(Action(Names.Delete, "restore.delete", "delete-box", LeafButtonKind.Icon,
            () => { if (_vm.SelectedDoc is { } d) _vm.Delete(d); return Task.CompletedTask; }));

        foreach (var button in boxOptions.Children.OfType<Button>()) button.TabIndex = 51;

        var lightPills = new RadioButton[LightModeIcon.Modes.Length];
        for (int i = 0; i < LightModeIcon.Modes.Length; i++)
        {
            var mode = LightModeIcon.Modes[i];
            var button = new RadioButton { Name = Names.LightPrefix + LightModeIcon.Key(mode),
                Content = _t("restore.light." + LightModeIcon.Key(mode)), GroupName = "RestoreLightModes",
                IsChecked = mode == (_vm.SelectedDoc?.Light ?? _vm.DefaultLight) };
            button.IsCheckedChanged += async (_, _) =>
            {
                if (_syncing || button.IsChecked != true) return;
                await _vm.SetLight(mode);
                Refresh();
            };
            lightPills[i] = button;
            _lightButtons[mode] = button;
            button.TabIndex = 52;
            _actions.Add(button);
        }
        string strengthLabel = _t("restore.light.clearStrength");
        _clearStrength = new NumericUpDown
        {
            Name = Names.ClearStrength, Minimum = 0, Maximum = 100, Increment = 1, FormatString = "0", TabIndex = 53,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(_clearStrength, strengthLabel);
        ToolTip.SetTip(_clearStrength, strengthLabel);
        _clearStrength.ValueChanged += async (_, _) =>
        {
            if (!_syncing && _clearStrength.Value is { } value && !_vm.Busy)
            {
                await _vm.SetClearStrength((int)value);
                Refresh();
            }
        };
        var lightOptions = new StackPanel { Name = Names.Light, Orientation = Orientation.Horizontal, Spacing = 6,
            Children = { LeafSegments.Group(lightPills), new Border { Width = 94, Child = _clearStrength } } };
        var formatKeys = new[] { "png", "jpeg", "pdf", "pdfeach" };
        var formatPills = new RadioButton[Outputs.Length];
        for (int i = 0; i < Outputs.Length; i++)
        {
            var output = Outputs[i];
            var button = new RadioButton { Name = Names.OutputPrefix + formatKeys[i], Content = _t("restore.r4.format." + formatKeys[i]),
                GroupName = "RestoreOutputModes", IsChecked = output == _output };
            button.IsCheckedChanged += (_, _) =>
            {
                if (_syncing || button.IsChecked != true) return;
                _output = output;
                _rail?.Refresh();
            };
            formatPills[i] = button;
            _outputButtons[output] = button;
            button.TabIndex = 75;
            _actions.Add(button);
        }
        var formatOptions = LeafSegments.Group(formatPills);
        formatOptions.Name = Names.Output;
        _lightIcon = new LightModeIcon { Name = Names.LightIcon, Width = 32, Height = 32, English = English,
            AnimationsEnabled = () => Prefs?.AnimationsEnabled ?? true };
        _lightIcon.SetState(_vm.SelectedDoc?.Light ?? _vm.DefaultLight, animate: false);
        _rail = RestoreRail.Create(_vm, _t, Prefs, _lightIcon, boxOptions, lightOptions, CreateTextOptions(), formatOptions, () => _output);

        var rectify = Action(Names.Rectify, "restore.rectify", "rectify", LeafButtonKind.Secondary, async () =>
        {
            _vm.CloseBackgroundEdit();
            await _vm.Rectify();
        });
        var export = Action(Names.Export, "restore.export", "export", LeafButtonKind.Primary, async () =>
        {
            _vm.CloseBackgroundEdit();
            await PickFolderAndExport();
        });
        rectify.TabIndex = 76;
        export.TabIndex = 77;
        _rail.TabIndex = 50;
        var flow = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 12, LineSpacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 12, 0, 0) };
        flow.Children.Add(_rail);
        flow.Children.Add(rectify);
        flow.Children.Add(export);

        _progress = new ProgressBar { Name = Names.Progress, IsIndeterminate = true, Width = 200, VerticalAlignment = VerticalAlignment.Center };
        _cancel = new Button { Name = Names.Cancel, Content = _t("restore.cancel"), TabIndex = 80 };
        _cancel.Click += (_, _) => _vm.Cancel();
        var busyPanel = new StackPanel { Name = Names.Busy, Orientation = Orientation.Horizontal, Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        busyPanel.Children.Add(_progress);
        busyPanel.Children.Add(_cancel);
        _busyStrip = busyPanel;
        _status = new RestoreStatusRegion { Name = Names.StatusText, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 0) };
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto,Auto,Auto"), Margin = new Thickness(28, 24) };
        Grid.SetColumnSpan(top, 2);
        body.Children.Add(top);
        Grid.SetRow(left, 1);
        body.Children.Add(left);
        var previewAndText = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { preview } };
        Grid.SetRow(previewAndText, 1); Grid.SetColumn(previewAndText, 1);
        body.Children.Add(previewAndText);
        Grid.SetRow(flow, 3); Grid.SetColumnSpan(flow, 2);
        body.Children.Add(flow);
        Grid.SetRow(_status, 4); Grid.SetColumnSpan(_status, 2);
        body.Children.Add(_status);
        body.Children.Add(_optionParking);
        AddTextPane(previewAndText, body);
        AddRetouchDetails(body);
        Content = body;

        RebuildList();
        Refresh();
    }

    public RestoreViewModel ViewModel => _vm;
    public UiPrefs? Prefs { get; }
    public bool English { get; }
    public RestoreOutput Output => _output;
    internal CornerEditor Editor => _editor;
    internal CompareView Compare => _compare;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _vm.PropertyChanged += OnVm;
        _vm.DocsChanged += RebuildList;
        _vm.Confirm = ConfirmChange;
        _vm.Enter();
        AttachCamera();
        _ = _vm.LoadRecognitionPreset();
        _ = _vm.CheckBackgroundModel();
        _lightIcon.SetState(_vm.SelectedDoc?.Light ?? _vm.DefaultLight, animate: false);
        RebuildList();
        SyncBusy();
        Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CancelBusyDelay();
        _vm.PropertyChanged -= OnVm;
        _vm.DocsChanged -= RebuildList;
        DetachCamera();
        _bgCanvas.Show(null);
        if (_vm.Confirm == ConfirmChange) _vm.Confirm = null;
        _vm.Leave();
        ResetRegionEditor();
        base.OnDetachedFromVisualTree(e);
    }

    private LeafButton Action(string name, string key, string glyph, LeafButtonKind kind, Func<Task> run)
    {
        var button = new LeafButton(kind, _t(key), glyph, Prefs, English) { Name = name };
        button.Click += async (_, _) => await run();
        _actions.Add(button);
        return button;
    }

    private void OnVm(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(RestoreViewModel.SelectedDoc) or nameof(RestoreViewModel.SelectedSource) or
            nameof(RestoreViewModel.BackgroundUsesSource)) SyncSelection();
        if (e.PropertyName == nameof(RestoreViewModel.View) || !ReferenceEquals(_regionDoc, _vm.SelectedDoc)) ResetRegionEditor();
        if (e.PropertyName == nameof(RestoreViewModel.Busy))
        {
            if (_vm.RecognitionActive) _textOpen = true;
            SyncBusy();
        }
        Refresh(announceStatus: e.PropertyName == nameof(RestoreViewModel.Status));
    }

    /// <summary>Busy on: the rail strip shows after 0.25 s (short jobs never flash). Busy off: the rail comes back at once.
    /// Also runs on attach, since Busy may have changed while the page was away.</summary>
    private void SyncBusy()
    {
        CancelBusyDelay();
        if (_recognitionBusyHost is not null)
        {
            if (_vm.RecognitionActive)
            {
                HideBusy();
                _recognitionBusyHost.Child = _busyStrip;
                return;
            }
            bool focusWasOnCancel = _cancel.IsFocused && _recognitionBusyHost.Child is not null;
            if (focusWasOnCancel)
            {
                SyncRecognitionControls();
                FocusRecognitionTrigger();
            }
            _recognitionBusyHost.Child = null;
        }
        if (_vm.Busy)
        {
            if (_rail.Busy is not null) return;
            _busyDelay = new CancellationTokenSource();
            _ = ShowBusyAfterDelay(_busyDelay.Token);
        }
        else HideBusy();
    }

    private async Task ShowBusyAfterDelay(CancellationToken cancellation)
    {
        try { await Task.Delay(250, cancellation); }
        catch (OperationCanceledException) { return; }
        Dispatcher.UIThread.Post(() =>
        {
            if (!cancellation.IsCancellationRequested && _vm.Busy && this.IsAttachedToVisualTree()) ShowBusy();
        });
    }

    private void CancelBusyDelay()
    {
        _busyDelay?.Cancel();
        _busyDelay?.Dispose();
        _busyDelay = null;
    }

    internal void RebuildList()
    {
        _syncing = true;
        var items = new List<ListBoxItem>();
        foreach (var s in _vm.Sources)
        {
            string sourceName = s.Docs.Any(d => d.NeedsCornerConfirmation)
                ? s.Name + "\n" + _t("restore.outline.confirmCorners") : s.Name;
            items.Add(new ListBoxItem { Tag = s, Content = new TextBlock { Text = "▸ " + sourceName,
                FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis } });
            foreach (var d in s.Docs)
                items.Add(new ListBoxItem { Tag = d, Padding = new Thickness(24, 4, 8, 4),
                    Content = new TextBlock { Text = string.Format(System.Globalization.CultureInfo.InvariantCulture, _t("restore.doc"), d.Number)
                        + (d.UpToDate ? "  ✓" : "") } });
        }
        _list.ItemsSource = items;
        _syncing = false;
        SyncSelection();
        Refresh();
    }

    private void SyncSelection()
    {
        _syncing = true;
        object? want = _vm.BackgroundService is not null && _vm.BackgroundUsesSource
            ? _vm.SelectedSource : (object?)_vm.SelectedDoc ?? _vm.SelectedSource;
        _list.SelectedItem = _list.Items.OfType<ListBoxItem>().FirstOrDefault(i => ReferenceEquals(i.Tag, want));
        var mode = _vm.SelectedDoc?.Light ?? _vm.DefaultLight;
        foreach (var (key, button) in _lightButtons) button.IsChecked = key == mode;
        SyncClearStrength(mode);
        _lightIcon.SetState(mode);
        _syncing = false;
        _rail.Refresh();
    }

    private void ShowBusy()
    {
        if (_rail.Busy is not null) return;
        _reopenSegment = _rail.ExpandedIndex;
        _reopenRetouch = _reopenSegment == Names.RailRetouch;
        foreach (var segment in _rail.Segments)
        {
            if (segment.Options.Parent is not Border host) continue;
            host.Child = null;
            _optionParking.Children.Add(segment.Options);
            _parkedOptions.Add((host, segment.Options));
        }
        _rail.ShowBusy(_busyStrip);
    }

    private void HideBusy()
    {
        if (_rail.Busy is null) return;
        _rail.ShowBusy(null);
        foreach (var (host, options) in _parkedOptions)
        {
            _optionParking.Children.Remove(options);
            host.Child = options;
        }
        _parkedOptions.Clear();
        if (_reopenSegment >= 0) _rail.Expand(_reopenSegment);
        _reopenSegment = -1;
        _reopenRetouch = false;
    }

    private void Refresh(bool announceStatus = false)
    {
        bool busy = _vm.Busy;
        _status.Show(_vm.Status, announceStatus);
        foreach (var action in _actions) action.IsEnabled = !busy;
        RefreshCameraActions();
        var view = _vm.View;
        var doc = _vm.SelectedDoc;
        bool hasSource = _vm.SelectedSource is not null;
        bool hasResult = doc?.UpToDate == true;
        _editor.IsVisible = hasSource && view == RestoreViewKind.Frame;
        AutomationProperties.SetHelpText(_editor, doc?.NeedsCornerConfirmation == true
            ? _t("restore.outline.possible") + " " + _t("restore.hint") : _t("restore.hint"));
        _result.IsVisible = hasResult && view == RestoreViewKind.Result;
        _result.Source = _result.IsVisible ? doc!.ResultBitmap : null;
        _compare.IsVisible = hasResult && view == RestoreViewKind.Compare;
        _centreHint.IsVisible = !hasSource || view != RestoreViewKind.Frame && !hasResult;
        _centreHint.Text = !hasSource ? _t("restore.empty") : _t("restore.rectify") + " →";
        _hint.IsVisible = view == RestoreViewKind.Frame;
        _syncing = true;
        foreach (var (kind, button) in _viewButtons) button.IsChecked = kind == view;
        var mode = doc?.Light ?? _vm.DefaultLight;
        foreach (var (key, button) in _lightButtons) button.IsChecked = key == mode;
        SyncClearStrength(mode);
        _syncing = false;
        _lightIcon.SetState(mode);
        _rail.Refresh();
        _editor.InvalidateVisual();
        _compare.InvalidateVisual();
        RefreshRetouch();
        RefreshText();
        RefreshBackground();
    }

    private void SyncClearStrength(LightMode mode)
    {
        _clearStrength.IsVisible = mode == LightMode.Clear;
        _clearStrength.IsEnabled = !_vm.Busy;
        if (!_vm.Busy) _clearStrength.Value = _vm.SelectedDoc?.ClearStrength ?? _vm.DefaultClearStrength;
    }

    private IStorageProvider? Storage => TopLevel.GetTopLevel(this)?.StorageProvider;

    private async Task PickImages()
    {
        if (Storage is not { } sp) return;
        var current = ViewContinuation.Capture(this, () => (_vm.SelectedSource, _vm.SelectedDoc, _vm.View));
        var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = _t("restore.pick.images"), AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("JPEG / PNG / WebP") { Patterns = ["*.jpg", "*.jpeg", "*.png", "*.webp"] }],
        });
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (current() && paths.Count > 0) await _vm.AddImages(paths);
    }

    private async Task PickPdf()
    {
        if (Storage is not { } sp) return;
        var current = ViewContinuation.Capture(this, () => (_vm.SelectedSource, _vm.SelectedDoc, _vm.View));
        var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = _t("restore.pick.pdf"), AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("PDF") { Patterns = ["*.pdf"] }],
        });
        if (current() && files.Select(f => f.TryGetLocalPath()).OfType<string>().FirstOrDefault() is { } path) await _vm.ImportPdf(path);
    }

    private async Task PickFolderAndExport()
    {
        if (!_vm.CheckExportReady() || Storage is not { } sp) return;
        var current = ViewContinuation.Capture(this, () => (_vm.SelectedSource, _vm.SelectedDoc, _vm.View));
        var folders = await sp.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = _t("restore.pick.folder"), AllowMultiple = false });
        if (current() && folders.Select(f => f.TryGetLocalPath()).OfType<string>().FirstOrDefault() is { } folder)
            await _vm.Export(folder, Output);
    }
}
