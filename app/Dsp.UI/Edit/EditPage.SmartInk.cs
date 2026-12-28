using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SkiaSharp;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Workspace;

namespace DuplexScanPDF.Shell.UI.Edit;

// S4.14a (S4_14_SMART_INK_SPEC 2.1, D187 A): ③'s smart-ink controls. Written by Claude (Codex was out of quota; the
// user chose "Claude does it"). Names: SmartInkNames. A row under the toolbar holds the group menu, the marquee toggle,
// the four options and the pause; the canvas context menu gets 筆跡校準 ▸ (with 公式 ▸ 手動輸入…) and the stroke and
// formula items; three floating dialogs (group → text, split, formula) use the Leaf frame like the text dialog.
public sealed partial class EditPage
{
    private CheckBox _smartHold = null!, _axisSnap = null!, _referenceSnap = null!, _autoGroup = null!;
    private NumericUpDown _pause = null!;
    private ToggleButton _marquee = null!;
    private MenuItem _groupHeader = null!, _groupMerge = null!, _groupAuto = null!;
    private MenuItem _calibrateMenu = null!, _formulaMenu = null!, _formulaManual = null!, _strokeGroupSelect = null!, _strokeGroupText = null!, _formulaEdit = null!;
    private readonly Dictionary<string, MenuItem> _calibrateItems = new(StringComparer.Ordinal);
    private Separator _smartSeparator = null!;
    private bool _smartSyncing;
    private readonly Dictionary<string, (double W, double H)> _physicalSizes = new(StringComparer.OrdinalIgnoreCase);

    // group → text dialog
    private LeafFrame _textGroupFrame = null!;
    private Image _textGroupPreview = null!;
    private TextBox _textGroupEntry = null!;
    private CheckBox _textGroupReplace = null!;
    private TextBlock _textGroupCount = null!;
    private IReadOnlyList<string> _textGroupIds = [];
    private string _textGroupPage = "";

    // split dialog
    private LeafFrame _splitFrame = null!;
    private NumericUpDown _splitCount = null!;
    private Image _splitBefore = null!, _splitAfter = null!;
    private TextBlock _splitTitle = null!, _splitBeforeCount = null!, _splitAfterCount = null!;
    private IReadOnlyList<PageObject> _splitStrokes = [];

    // formula dialog
    private LeafFrame _formulaFrame = null!;
    private TextBox _formulaEntry = null!, _fractionTop = null!, _fractionBottom = null!;
    private Image _formulaPreview = null!;
    private TextBlock _formulaError = null!, _formulaCount = null!;
    private IReadOnlyList<string> _formulaStrokes = [];
    private string? _formulaId;
    private TextBlock _formulaTitle = null!, _formulaAutoNote = null!, _formulaAutoStatus = null!;
    private Panel _formulaAutoControls = null!, _formulaAutoActions = null!, _formulaInkPreview = null!;
    private Image _formulaOriginalInk = null!;
    private Button _formulaRetry = null!, _formulaContrast = null!, _formulaTake = null!;
    private CancellationTokenSource? _formulaRequest;
    private bool _formulaAuto, _formulaEdited, _settingFormula;
    private string _latestFormula = "";

    private void BuildSmartInk(ContextMenu context, StackPanel top, Panel center)
    {
        var vm = ViewModel;

        // ---- the row under the toolbar
        var groupButton = new Button { Name = SmartInkNames.GroupButton, Content = _t("edit.group.button") };
        var flyout = new LeafMenuFlyout();
        _groupHeader = new MenuItem { Name = SmartInkNames.GroupHeader, IsEnabled = false };
        flyout.Items.Add(_groupHeader);
        flyout.Items.Add(new Separator());
        flyout.Items.Add(SmartItem(SmartInkNames.GroupSelect, "edit.group.select", () => vm.SelectCurrentGroup()));
        flyout.Items.Add(SmartItem(SmartInkNames.GroupPrevious, "edit.group.previous", () => vm.NavigateGroup(-1)));
        flyout.Items.Add(SmartItem(SmartInkNames.GroupNext, "edit.group.next", () => vm.NavigateGroup(1)));
        flyout.Items.Add(new Separator());
        flyout.Items.Add(SmartItem(SmartInkNames.GroupText, "edit.group.text", OpenGroupText));
        flyout.Items.Add(SmartItem(HandwritingNames.GroupOpen, "edit.group.handwriting", OpenHandwritingBoard));
        flyout.Items.Add(SmartItem(SmartInkNames.GroupFormula, "edit.group.formula.auto", () => OpenFormula(null, automatic: true)));
        flyout.Items.Add(new Separator());
        _groupMerge = SmartItem(SmartInkNames.GroupMerge, "edit.group.merge", () => vm.MergeSelected());
        flyout.Items.Add(_groupMerge);
        flyout.Items.Add(SmartItem(SmartInkNames.GroupSplitAt, "edit.group.split_at", OpenSplit));
        flyout.Items.Add(SmartItem(SmartInkNames.GroupSplitAll, "edit.group.split_all", () => vm.SplitAll()));
        flyout.Items.Add(new Separator());
        _groupAuto = SmartItem(SmartInkNames.GroupAuto, "edit.group.auto", () => vm.AutoGroup = !vm.AutoGroup);
        _groupAuto.ToggleType = MenuItemToggleType.CheckBox;
        flyout.Items.Add(_groupAuto);
        flyout.Opening += (_, _) => RefreshSmartInkMenus();
        groupButton.Flyout = flyout;

        _marquee = new ToggleButton { Name = SmartInkNames.Marquee, Content = _t("edit.marquee.toggle") };
        _marquee.IsCheckedChanged += (_, _) => { if (!_smartSyncing) vm.MarqueeMode = _marquee.IsChecked == true; };

        _smartHold = SmartBox(SmartInkNames.Hold, "edit.smart.hold", vm.SmartHold, v => vm.SmartHold = v);
        _axisSnap = SmartBox(SmartInkNames.AxisSnap, "edit.smart.axis", vm.AxisSnap, v => vm.AxisSnap = v);
        _referenceSnap = SmartBox(SmartInkNames.ReferenceSnap, "edit.smart.reference", vm.ReferenceSnap, v => vm.ReferenceSnap = v);
        _autoGroup = SmartBox(SmartInkNames.AutoGroup, "edit.smart.group", vm.AutoGroup, v => vm.AutoGroup = v);
        _pause = new NumericUpDown { Name = SmartInkNames.Pause, Minimum = 300, Maximum = 5000, Increment = 100, Value = vm.GroupPauseMs, Width = 130, FormatString = "0" };
        AutomationProperties.SetName(_pause, _t("edit.smart.pause"));
        _pause.ValueChanged += (_, _) => { if (!_smartSyncing && _pause.Value is { } v) vm.GroupPauseMs = (int)v; };

        var row = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, ItemSpacing = 8, LineSpacing = 2 };
        row.Children.Add(groupButton);
        row.Children.Add(_marquee);
        foreach (var box in new[] { _smartHold, _axisSnap, _referenceSnap, _autoGroup }) row.Children.Add(box);
        var pauseRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        pauseRow.Children.Add(new TextBlock { Text = _t("edit.smart.pause"), VerticalAlignment = VerticalAlignment.Center });
        pauseRow.Children.Add(_pause);
        row.Children.Add(pauseRow);
        top.Children.Add(row);

        // ---- the canvas context menu
        _smartSeparator = new Separator();
        context.Items.Add(_smartSeparator);
        _calibrateMenu = new MenuItem { Name = SmartInkNames.Calibrate, Header = _t("edit.calibrate.menu") };
        foreach (string kind in InkCalibration.StrokeKinds)
        {
            string k = kind;
            var item = SmartItem(SmartInkNames.CalibratePrefix + k, "edit.calibrate." + k, () => Calibrate(k));
            _calibrateItems[k] = item;
            _calibrateMenu.Items.Add(item);
        }
        _calibrateMenu.Items.Add(new Separator());
        _formulaMenu = new MenuItem { Header = _t("edit.formula.menu") };
        _formulaManual = SmartItem(SmartInkNames.FormulaManual, "edit.formula.manual", () => OpenFormula(null));
        _formulaMenu.Items.Add(SmartItem(FormulaAutoNames.MenuItem, "edit.formula.auto", () => OpenFormula(null, automatic: true)));
        _formulaMenu.Items.Add(_formulaManual);
        _calibrateMenu.Items.Add(_formulaMenu);
        context.Items.Add(_calibrateMenu);
        _strokeGroupSelect = SmartItem(SmartInkNames.StrokeGroupSelect, "edit.group.stroke_select", () => vm.SelectCurrentGroup());
        _strokeGroupText = SmartItem(SmartInkNames.StrokeGroupText, "edit.group.stroke_text", OpenGroupText);
        _formulaEdit = SmartItem(SmartInkNames.FormulaEdit, "edit.formula.edit", () => OpenFormula(SelectedFormula()?.Id));
        context.Items.Add(_strokeGroupSelect);
        context.Items.Add(_strokeGroupText);
        context.Items.Add(_formulaEdit);
        context.Opening += (_, _) => RefreshSmartInkMenus();

        // ---- dialogs
        BuildGroupTextDialog(center);
        BuildSplitDialog(center);
        BuildFormulaDialog(center);

        // ---- the canvas
        Canvas.HoldFactory = vm.BeginHold;
        Canvas.SmartText = _t;
        Canvas.HoldReleased += (stroke, hold, cursor, shift) => { var (w, h) = Canvas.PictureSize; vm.EndHold(hold, stroke, cursor, shift, w, h); };
        Canvas.ToggleRequested += vm.ToggleSelected;
        Canvas.MarqueeReleased += (r, ctrl) => vm.CompleteOcrMarquee(r.X0, r.Y0, r.X1, r.Y1, ctrl);
        Canvas.SelectedIds = vm.SelectedIds;
        Canvas.MarqueeMode = vm.MarqueeMode;
        _marquee.IsChecked = vm.MarqueeMode;
    }

    private void SmartAttach()
    {
        ViewModel.GroupJoined += OnGroupJoined;
        ViewModel.PropertyChanged += OnSmartChanged;
        SyncSmart();
        _ = PhysicalSizeAsync();
    }

    private void SmartDetach()
    {
        ViewModel.GroupJoined -= OnGroupJoined;
        ViewModel.PropertyChanged -= OnSmartChanged;
    }

    private void OnGroupJoined(IReadOnlyList<string> ids)
    {
        var set = ids.ToHashSet(StringComparer.Ordinal);
        Canvas.ShowGroupHighlight(ViewModel.Document.Objects.Where(o => set.Contains(o.Id)).ToList());
    }

    private void OnSmartChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EditViewModel.SelectedIds)) Canvas.SelectedIds = ViewModel.SelectedIds;
        else if (e.PropertyName is nameof(EditViewModel.CurrentPage)) _ = PhysicalSizeAsync();   // ready before 筆跡校準 is chosen
        else if (e.PropertyName is nameof(EditViewModel.SmartHold) or nameof(EditViewModel.AxisSnap) or nameof(EditViewModel.ReferenceSnap)
            or nameof(EditViewModel.AutoGroup) or nameof(EditViewModel.GroupPauseMs) or nameof(EditViewModel.MarqueeMode)) SyncSmart();
    }

    private void SyncSmart()
    {
        _smartSyncing = true;
        try
        {
            var vm = ViewModel;
            _smartHold.IsChecked = vm.SmartHold;
            _axisSnap.IsChecked = vm.AxisSnap;
            _referenceSnap.IsChecked = vm.ReferenceSnap;
            _autoGroup.IsChecked = vm.AutoGroup;
            _pause.Value = vm.GroupPauseMs;
            _marquee.IsChecked = vm.MarqueeMode;
            Canvas.MarqueeMode = vm.MarqueeMode;
            Canvas.SelectedIds = vm.SelectedIds;
        }
        finally { _smartSyncing = false; }
    }

    private CheckBox SmartBox(string name, string key, bool value, Action<bool> set)
    {
        var box = new CheckBox { Name = name, Content = _t(key), IsChecked = value };
        box.IsCheckedChanged += (_, _) => { if (!_smartSyncing) set(box.IsChecked == true); };
        return box;
    }

    private MenuItem SmartItem(string name, string key, Action action)
    {
        var item = new MenuItem { Name = name, Header = _t(key) };
        item.Click += (_, _) => action();
        return item;
    }

    private List<PageObject> SelectedObjects()
    {
        var set = ViewModel.SelectedIds.ToHashSet(StringComparer.Ordinal);
        return ViewModel.Document.Objects.Where(o => set.Contains(o.Id)).ToList();
    }

    private PageObject? SelectedFormula() => SelectedObjects() is [{ Kind: "formula" } f] ? f : null;

    /// <summary>S4.14a contract (SmartInkNames): sets which smart-ink menu items are visible and enabled for the current
    /// selection and document (the group menu, 筆跡校準 ▸, the stroke and formula items, the header's count); runs when
    /// a menu opens and is called by Shell.Tests before clicking an item.</summary>
    public void RefreshSmartInkMenus()
    {
        var vm = ViewModel;
        var selected = SelectedObjects();
        int ink = selected.Count(o => o.Kind == "ink");
        _groupHeader.Header = string.Format(_t("edit.group.header"), vm.GroupMembers().Count);
        _groupMerge.IsEnabled = ink >= 2;
        _groupAuto.IsChecked = vm.AutoGroup;

        bool single = ink == 1 && selected.Count == 1;
        _calibrateMenu.IsVisible = ink > 0;
        foreach (var (kind, item) in _calibrateItems)
        {
            item.IsVisible = single ? InkCalibration.StrokeKinds.Contains(kind) : InkCalibration.SelectionKinds.Contains(kind);
            item.IsEnabled = ink > 0;
            // Tk's two menus label line / polyline / smooth differently
            item.Header = single && (kind is "polyline" or "smooth") ? _t("edit.calibrate.stroke." + kind) : _t("edit.calibrate." + kind);
        }
        _formulaMenu.IsVisible = ink > 0;
        _formulaManual.IsEnabled = ink > 0;
        _strokeGroupSelect.IsVisible = single;
        _strokeGroupText.IsVisible = single;
        _formulaEdit.IsVisible = SelectedFormula() is not null;
        RefreshRegionMenu();
        _smartSeparator.IsVisible = _calibrateMenu.IsVisible || _strokeGroupSelect.IsVisible || _formulaEdit.IsVisible;
    }

    /// <summary>The page's size for calibration: a PDF page's points, a picture's stored pixels (Tk:
    /// pdf_backend.page_sizes / Image.open(path).size, no rotation swap); Tk's fallback (.707, 1).</summary>
    private (double W, double H)? KnownPhysicalSize() =>
        ViewModel.CurrentPage is { } page && _physicalSizes.TryGetValue(page.Path + "|" + page.PdfPage, out var known) ? known : null;

    /// <summary>Reads the size off the UI thread (engine IPC or the picture header), caches it per page.</summary>
    private async Task<(double W, double H)> PhysicalSizeAsync()
    {
        if (ViewModel.CurrentPage is not { } page) return (.707, 1);
        string key = page.Path + "|" + page.PdfPage;
        if (_physicalSizes.TryGetValue(key, out var known)) return known;
        var engineSource = ViewModel.Repair.EngineSource;
        var size = await Task.Run(() => ReadPhysicalSize(page, engineSource));
        _physicalSizes[key] = size;
        return size;
    }

    private static (double W, double H) ReadPhysicalSize(PageItem page, Func<DuplexScanPDF.Notes.Engine.IPdfEngine?> engineSource)
    {
        (double W, double H) size = (.707, 1);
        try
        {
            if (page.Kind == "pdf")
            {
                if (engineSource() is { } engine && engine.Inspect(page.Path).PageSizes is { } sizes && page.PdfPage < sizes.Count)
                    size = (sizes[page.PdfPage].Width, sizes[page.PdfPage].Height);
            }
            else if (SKCodec.Create(page.Path) is { } codec)
            {
                using (codec) size = (codec.Info.Width, codec.Info.Height);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CollectionException or InvalidOperationException)
        {
        }
        if (!(size.W > 0 && size.H > 0)) size = (.707, 1);
        return size;
    }

    private async void Calibrate(string kind)
    {
        var (rw, rh) = Canvas.PictureSize;
        // the size is cached after the first look; the selection is read when the size is known
        var (pw, ph) = KnownPhysicalSize() ?? await PhysicalSizeAsync();
        ViewModel.CalibrateSelected(kind, rw, rh, pw, ph);
    }

    // ---- pictures for the dialogs
    private static Bitmap? StrokePicture(IReadOnlyList<PageObject> strokes, int width, int height)
    {
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        if (surface is null) return null;
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.White);
        foreach (var op in InkGroups.Preview(strokes, width, height))
        {
            var color = SKColor.TryParse(op.Color, out var c) ? c : new SKColor(0x22, 0x22, 0x22);
            using var paint = new SKPaint { Color = color, IsAntialias = true, StrokeWidth = op.Width, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
            if (op.Op == "ellipse")
            {
                paint.Style = SKPaintStyle.Fill;
                canvas.DrawOval(new SKRect(op.Points[0].X, op.Points[0].Y, op.Points[1].X, op.Points[1].Y), paint);
            }
            else
            {
                paint.Style = SKPaintStyle.Stroke;
                using var path = new SKPath();
                path.MoveTo(op.Points[0].X, op.Points[0].Y);
                for (int i = 1; i < op.Points.Count; i++) path.LineTo(op.Points[i].X, op.Points[i].Y);
                canvas.DrawPath(path, paint);
            }
        }
        return Snapshot(surface, width, height);
    }

    private static Bitmap? FormulaPicture(string text, int width, int height)
    {
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        if (surface is null) return null;
        surface.Canvas.Clear(SKColors.White);
        var o = new PageObject("preview", "preview", "formula", Text: text, FontSize: FormulaOps.FontSize, TextColor: FormulaOps.Color);
        // the preview box stands for a 650-pixel page, so the font is the object's own size
        FormulaOps.Draw(surface.Canvas, o, width, height, 650, 650, 255);
        return Snapshot(surface, width, height);
    }

    private static Bitmap Snapshot(SKSurface surface, int width, int height)
    {
        surface.Canvas.Flush();
        using var image = surface.Snapshot();
        var pixels = new byte[width * height * 4];
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try { image.ReadPixels(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul), handle.AddrOfPinnedObject(), width * 4, 0, 0); }
        finally { handle.Free(); }
        return PagePixels.ToBitmap(new RawPixels(pixels, width, height));
    }

    private LeafFrame SmartFrame(string name, string titleKey, Control body, Action close, string closeName, double width) =>
        new(body, new TextBlock { Text = _t(titleKey) }, close, closeName, _t("edit.cancel"), scroll: true)
        {
            Name = name, IsVisible = false, Width = width,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            AnimationsEnabled = Animations,
        };

    private void ShowFrame(LeafFrame frame)
    {
        ClosePanels();
        Board?.Cancel();
        CloseRegionStrip();
        if (_dialog.IsVisible) CloseTextDialog();
        foreach (var other in new[] { _textGroupFrame, _splitFrame })
            if (!ReferenceEquals(other, frame)) other.IsVisible = false;
        if (!ReferenceEquals(_formulaFrame, frame)) CloseFormula();
        if (!frame.IsVisible) frame.PlayOpen();
        frame.IsVisible = true;
    }

    private static TextBlock Note(string text) => new() { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };

    // ---- group → text
    private void BuildGroupTextDialog(Panel center)
    {
        var body = new StackPanel { Spacing = 6 };
        _textGroupCount = new TextBlock();
        body.Children.Add(_textGroupCount);
        _textGroupPreview = new Image { Name = SmartInkNames.TextPreview, Width = 440, Height = 170, Stretch = Avalonia.Media.Stretch.Uniform };
        body.Children.Add(_textGroupPreview);
        body.Children.Add(Note(_t("edit.group.text.note")));
        body.Children.Add(new TextBlock { Text = _t("edit.group.text.prompt") });
        _textGroupEntry = new TextBox { Name = SmartInkNames.TextEntry };
        body.Children.Add(_textGroupEntry);
        _textGroupReplace = new CheckBox { Name = SmartInkNames.TextReplace, Content = _t("edit.group.text.replace"), IsChecked = false };
        body.Children.Add(_textGroupReplace);
        body.Children.Add(Note(_t("edit.group.text.keep_note")));
        var buttons = Row();
        buttons.Children.Add(Button(SmartInkNames.TextConfirm, "edit.group.text.confirm", ConfirmGroupText));
        buttons.Children.Add(Button(SmartInkNames.TextCancel, "edit.cancel", () => _textGroupFrame.IsVisible = false));
        body.Children.Add(buttons);
        _textGroupFrame = SmartFrame(SmartInkNames.TextDialog, "edit.group.text.title", body, () => _textGroupFrame.IsVisible = false, "GroupTextCloseIcon", 480);
        center.Children.Add(_textGroupFrame);
    }

    private void OpenGroupText()
    {
        var members = ViewModel.GroupMembers();
        if (members.Count == 0 || ViewModel.CurrentPage is not { } page)
        {
            ViewModel.SelectCurrentGroup();
            return;
        }
        _textGroupIds = members.Select(o => o.Id).ToList();
        _textGroupPage = page.Uid;
        _textGroupCount.Text = string.Format(_t("edit.group.text.count"), members.Count);
        _textGroupPreview.Source = StrokePicture(members, 440, 170);
        _textGroupEntry.Text = "";
        _textGroupReplace.IsChecked = false;
        ShowFrame(_textGroupFrame);
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _textGroupEntry.Focus());
    }

    private void ConfirmGroupText()
    {
        if (ViewModel.GroupToText(_textGroupIds, _textGroupPage, _textGroupEntry.Text ?? "", _textGroupReplace.IsChecked == true) is not null)
            _textGroupFrame.IsVisible = false;
    }

    // ---- split
    private void BuildSplitDialog(Panel center)
    {
        var body = new StackPanel { Spacing = 6 };
        _splitTitle = new TextBlock();
        body.Children.Add(_splitTitle);
        body.Children.Add(Note(_t("edit.group.split.note")));
        var countRow = Row();
        countRow.Children.Add(new TextBlock { Text = _t("edit.group.split.from"), VerticalAlignment = VerticalAlignment.Center });
        _splitCount = new NumericUpDown { Name = SmartInkNames.SplitCount, Minimum = 1, Maximum = 1, Increment = 1, Value = 1, Width = 120, FormatString = "0" };
        _splitCount.ValueChanged += (_, _) => RefreshSplitPreview();
        countRow.Children.Add(_splitCount);
        countRow.Children.Add(new TextBlock { Text = _t("edit.group.split.after"), VerticalAlignment = VerticalAlignment.Center });
        body.Children.Add(countRow);
        var previews = Row();
        var before = new StackPanel { Spacing = 2 };
        _splitBeforeCount = new TextBlock();
        _splitBefore = new Image { Name = SmartInkNames.SplitBefore, Width = 205, Height = 108 };
        before.Children.Add(_splitBeforeCount); before.Children.Add(_splitBefore);
        var after = new StackPanel { Spacing = 2 };
        _splitAfterCount = new TextBlock();
        _splitAfter = new Image { Name = SmartInkNames.SplitAfter, Width = 205, Height = 108 };
        after.Children.Add(_splitAfterCount); after.Children.Add(_splitAfter);
        previews.Children.Add(before); previews.Children.Add(after);
        body.Children.Add(previews);
        var buttons = Row();
        buttons.Children.Add(Button(SmartInkNames.SplitConfirm, "edit.group.split.confirm", ConfirmSplit));
        buttons.Children.Add(Button(SmartInkNames.SplitCancel, "edit.cancel", () => _splitFrame.IsVisible = false));
        body.Children.Add(buttons);
        _splitFrame = SmartFrame(SmartInkNames.SplitDialog, "edit.group.split.title", body, () => _splitFrame.IsVisible = false, "GroupSplitCloseIcon", 460);
        center.Children.Add(_splitFrame);
    }

    private void OpenSplit()
    {
        if (ViewModel.SplitCandidates() is not { } strokes) return;
        _splitStrokes = strokes;
        _splitTitle.Text = string.Format(_t("edit.group.split.count"), strokes.Count);
        _splitCount.Maximum = strokes.Count - 1;
        _splitCount.Value = Math.Max(1, strokes.Count / 2);
        RefreshSplitPreview();
        ShowFrame(_splitFrame);
    }

    private void RefreshSplitPreview()
    {
        if (_splitStrokes.Count < 2) return;
        int count = (int)(_splitCount.Value ?? 1);
        if (InkGroups.Split(_splitStrokes, count) is not { } parts) return;
        _splitBefore.Source = StrokePicture(parts.First, 205, 108);
        _splitAfter.Source = StrokePicture(parts.Second, 205, 108);
        _splitBeforeCount.Text = string.Format(_t("edit.group.split.before_count"), parts.First.Count);
        _splitAfterCount.Text = string.Format(_t("edit.group.split.after_count"), parts.Second.Count);
    }

    private void ConfirmSplit()
    {
        if (ViewModel.SplitGroupAt(_splitStrokes.Select(o => o.Id).ToList(), (int)(_splitCount.Value ?? 1)))
            _splitFrame.IsVisible = false;
    }

    // ---- formula
    private void BuildFormulaDialog(Panel center)
    {
        var body = new StackPanel { Spacing = 6 };
        _formulaCount = new TextBlock();
        body.Children.Add(_formulaCount);
        BuildFormulaAutoControls();
        body.Children.Add(_formulaAutoControls);
        _formulaEntry = new TextBox { Name = SmartInkNames.FormulaEntry };
        _formulaEntry.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty) return;
            if (_formulaAuto && !_settingFormula) _formulaEdited = true;
            RefreshFormulaPreview();
        };
        body.Children.Add(_formulaEntry);

        _formulaOriginalInk = new Image { Width = 150, Height = 80 };
        _formulaInkPreview = new StackPanel { Children = { Label("edit.formula.strokes"), _formulaOriginalInk } };
        _formulaPreview = new Image { Name = SmartInkNames.FormulaPreview, Height = 110 };
        var previews = Row();
        previews.Children.Add(_formulaInkPreview);
        previews.Children.Add(new StackPanel { Children = { Label("edit.formula.result"), _formulaPreview } });
        body.Children.Add(previews);
        body.Children.Add(new TextBlock { Text = _t("edit.formula.fraction"), FontWeight = Avalonia.Media.FontWeight.SemiBold });
        body.Children.Add(Note(_t("edit.formula.fraction.note")));
        var fraction = Row();
        fraction.Children.Add(new TextBlock { Text = _t("edit.formula.fraction.top"), VerticalAlignment = VerticalAlignment.Center });
        _fractionTop = new TextBox { Name = SmartInkNames.FractionTop, Width = 90 };
        fraction.Children.Add(_fractionTop);
        fraction.Children.Add(new TextBlock { Text = _t("edit.formula.fraction.bottom"), VerticalAlignment = VerticalAlignment.Center });
        _fractionBottom = new TextBox { Name = SmartInkNames.FractionBottom, Width = 90 };
        fraction.Children.Add(_fractionBottom);
        fraction.Children.Add(Button(SmartInkNames.FractionApply, "edit.formula.fraction.apply", ApplyFraction));
        body.Children.Add(fraction);
        _formulaError = new TextBlock { Name = SmartInkNames.FormulaError, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        _formulaError[!TextBlock.ForegroundProperty] = Leaf.Res("Warn");
        body.Children.Add(_formulaError);
        body.Children.Add(Note(_t("edit.formula.note")));
        // Tk: one action row - the automatic dialog's 重新辨識 / 加強對比重試 / 採用最新候選 on the left, 確認公式 and
        // 取消 on the right
        var buttons = Row();
        buttons.Children.Add(Button(SmartInkNames.FormulaConfirm, "edit.formula.confirm", ConfirmFormula));
        buttons.Children.Add(Button(SmartInkNames.FormulaCancel, "edit.formula.cancel", CloseFormula));
        DockPanel.SetDock(buttons, Dock.Right);
        body.Children.Add(new DockPanel { LastChildFill = true, Children = { buttons, _formulaAutoActions } });
        _formulaTitle = new TextBlock { Text = _t("edit.formula.title") };
        _formulaFrame = new LeafFrame(body, _formulaTitle, CloseFormula, "FormulaCloseIcon", _t("edit.cancel"))
        {
            Name = SmartInkNames.FormulaDialog, IsVisible = false, Width = 440,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            AnimationsEnabled = Animations,
        };
        center.Children.Add(_formulaFrame);
        center.SizeChanged += (_, _) =>
        {
            _formulaFrame.MaxHeight = center.Bounds.Height;
            _formulaFrame.MaxWidth = center.Bounds.Width;
        };
    }

    private void BuildFormulaAutoControls()
    {
        _formulaAutoNote = Note("");
        _formulaAutoStatus = Note("");
        _formulaAutoStatus.Name = FormulaAutoNames.Status;
        var ai = new RadioButton { Name = FormulaAutoNames.Ai, Content = _t("edit.formula.auto.ai"), IsEnabled = false };
        ToolTip.SetTip(ai, _t("edit.formula.auto.ai_missing"));
        var legacy = new RadioButton { Name = FormulaAutoNames.Legacy, Content = _t("edit.formula.auto.legacy"), IsChecked = true };
        var engines = new WrapPanel { ItemSpacing = 12 };
        engines.Children.Add(ai);
        engines.Children.Add(legacy);
        _formulaAutoControls = new StackPanel
        {
            Spacing = 3,
            Children = { _formulaAutoNote, _formulaAutoStatus, engines, Note(_t("edit.formula.auto.ai_missing")) },
        };

        _formulaRetry = Button(FormulaAutoNames.Retry, "edit.formula.auto.retry", () => _ = RecognizeFormula("normal"));
        _formulaContrast = Button(FormulaAutoNames.Contrast, "edit.formula.auto.contrast", () => _ = RecognizeFormula("contrast"));
        _formulaTake = Button(FormulaAutoNames.Take, "edit.formula.auto.take", () =>
        {
            if (_latestFormula.Length == 0) return;
            _formulaEdited = true;
            _formulaEntry.Text = _latestFormula;
            _formulaAutoStatus.Text = _t("edit.formula.auto.taken");
        });
        _formulaAutoActions = new WrapPanel { ItemSpacing = 6, Children = { _formulaRetry, _formulaContrast, _formulaTake } };
    }

    private void OpenFormula(string? formulaId, bool automatic = false)
    {
        if (_formulaFrame.IsVisible)
        {
            _formulaEntry.Focus();
            return;
        }

        var existing = formulaId is null ? null : ViewModel.Document.Objects.FirstOrDefault(o => o.Id == formulaId && o.Kind == "formula");
        var strokes = existing is not null ? [] : automatic ? ViewModel.AutoFormulaTargets(null) : ViewModel.FormulaTargets(null);
        if (existing is null && strokes.Count == 0)
        {
            _status.Text = _t("edit.formula.need_strokes");
            return;
        }

        _formulaAuto = automatic && strokes.Count > 0;
        _formulaEdited = false;
        _latestFormula = "";
        _formulaTake.IsEnabled = false;
        _formulaRetry.IsEnabled = _formulaContrast.IsEnabled = true;
        _formulaAutoControls.IsVisible = _formulaAutoActions.IsVisible = _formulaInkPreview.IsVisible = _formulaAuto;
        _formulaAutoStatus.Text = "";
        _formulaPreview.Width = _formulaAuto ? 260 : 320;
        _formulaFrame.Width = _formulaAuto ? 530 : 440;
        _formulaTitle.Text = _t(_formulaAuto ? "edit.formula.auto.title" : "edit.formula.title");

        _formulaStrokes = strokes.Select(o => o.Id).ToList();
        _formulaId = existing?.Id;
        _formulaCount.Text = existing is not null ? _t("edit.formula.change") : string.Format(_t("edit.formula.count"), strokes.Count);
        _settingFormula = true;
        _formulaEntry.Text = existing?.Text ?? "";
        _settingFormula = false;
        if (_formulaAuto)
        {
            _formulaOriginalInk.Source = StrokePicture(strokes, 150, 80);
            _formulaAutoNote.Text = _t(FormulaOps.FractionParts(strokes) is null ? "edit.formula.auto.note" : "edit.formula.auto.fraction_note");
        }

        var parts = FormulaOps.EditParts(_formulaEntry.Text);
        _fractionTop.Text = parts?.Top ?? "";
        _fractionBottom.Text = parts?.Bottom ?? "";
        _formulaError.Text = "";
        RefreshFormulaPreview();
        ShowFrame(_formulaFrame);
        Dispatcher.UIThread.Post(() => { if (_formulaFrame.IsVisible) _formulaEntry.Focus(); });
        if (_formulaAuto) _ = RecognizeFormula("normal", delay: true);
    }

    private async Task RecognizeFormula(string variant, bool delay = false)
    {
        if (!_formulaAuto || !_formulaFrame.IsVisible || _formulaRequest is not null) return;
        var request = new CancellationTokenSource();
        _formulaRequest = request;
        try
        {
            if (delay) await Task.Delay(85, request.Token);
            _formulaRetry.IsEnabled = _formulaContrast.IsEnabled = false;
            _formulaAutoStatus.Text = _t("edit.formula.auto.working");
            var result = await ViewModel.ProposeFormula(_formulaStrokes, variant, request.Token);
            if (request.IsCancellationRequested || result.Code == "CANCELLED") return;
            _latestFormula = result.Proposal;
            _formulaTake.IsEnabled = result.Proposal.Length > 0;
            if (result.Proposal.Length > 0)
            {
                if (!_formulaEdited)
                {
                    _settingFormula = true;
                    try { _formulaEntry.Text = result.Proposal; }
                    finally { _settingFormula = false; }
                }
                int limit = _formulaEdited ? 40 : 48;
                _formulaAutoStatus.Text = string.Format(_t(_formulaEdited ? "edit.formula.auto.kept" : "edit.formula.auto.proposal"),
                    result.Proposal[..Math.Min(limit, result.Proposal.Length)]);
            }
            else if (result.Reason is { } reason)
            {
                _formulaAutoStatus.Text = _t("edit.formula.error." + reason.Code);
            }
            else
            {
                string info = result.Code switch
                {
                    "OCR_UNAVAILABLE" => _t("edit.formula.auto.no_tesseract"),
                    "ALGO_NOT_RUNNING" => _t("edit.region.code.ALGO_NOT_RUNNING"),
                    { } code => string.Format(_t("edit.region.code.other"), code),
                    null => result.Info,
                };
                _formulaAutoStatus.Text = (info.Length == 0 ? "" : info + "；") + _t("edit.formula.auto.unchanged");
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_formulaRequest, request))
            {
                _formulaRequest = null;
                _formulaRetry.IsEnabled = _formulaContrast.IsEnabled = true;
            }
            request.Dispose();
        }
    }

    private void CloseFormula()
    {
        var request = _formulaRequest;
        _formulaRequest = null;
        request?.Cancel();
        _formulaFrame.IsVisible = false;
        _formulaOriginalInk.Source = null;
    }

    private void RefreshFormulaPreview()
    {
        var (value, _) = FormulaOps.Clean(_formulaEntry.Text);
        _formulaPreview.Source = value is null ? null : FormulaPicture(value, 320, 110);
    }

    private void ApplyFraction()
    {
        var (value, error) = FormulaOps.BuildFraction(_fractionTop.Text, _fractionBottom.Text);
        if (value is null)
        {
            _formulaError.Text = _t("edit.formula.error." + error!.Code);
            return;
        }
        _formulaEntry.Text = value;
        _formulaError.Text = _t("edit.formula.fraction.filled");
    }

    private void ConfirmFormula()
    {
        var (id, error) = ViewModel.ApplyFormula(_formulaEntry.Text ?? "", _formulaStrokes, _formulaId);
        if (id is not null)
        {
            if (_formulaAuto) ViewModel.MarqueeMode = false;
            CloseFormula();
            return;
        }
        _formulaError.Text = error is not null ? _t("edit.formula.error." + error.Code) : ViewModel.Status;
    }
}
