using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Restore;

namespace DuplexScanPDF.Shell.UI.Edit;

public sealed partial class EditPage
{
    internal static class OcrNames
    {
        public const string Toggle = "EditOcr", Pane = "EditOcrPane", Language = "EditOcrLanguage",
            Recognize = "EditOcrRecognize", Overlay = "EditOcrOverlay", Lines = "EditOcrLines",
            Region = "EditOcrRegion", Create = "EditOcrCreateText", Accept = "EditOcrAccept", Remove = "EditOcrRemove",
            Close = "EditOcrClose", Cancel = "EditOcrCancel", Position = "EditOcrTextPosition", Cover = "EditOcrCover";
    }

    private LeafButton _ocrToggle = null!;
    private LeafFrame _ocrPane = null!;
    private TextBlock _ocrLanguage = null!, _positionNotice = null!;
    private Button _recognizePage = null!, _ocrCancel = null!, _recognizeRegion = null!, _createRegionText = null!,
        _acceptOcr = null!, _removeOcr = null!;
    private CheckBox _showOcr = null!;
    private ListBox _ocrLines = null!;
    private Control _regionOptions = null!;
    private ComboBox _ocrPosition = null!, _ocrCover = null!;
    private const int PreviewOcrPosition = 0, KeepRegionPosition = 1, AlignOcrPosition = 2;
    private RegionTextDraft? _regionDraft;
    private Control? _regionDraftTrigger;
    private IReadOnlyList<EditOcrLine>? _renderedLines;
    private Dictionary<ListBoxItem, EditOcrLine> _lineItems = [];
    private bool _syncOcr, _isOcrStatus;
    private EditOcrOverlay OcrCanvas => (EditOcrOverlay)Canvas;

    private void BuildPageOcr(Panel center)
    {
        _ocrLanguage = new TextBlock { Name = OcrNames.Language, TextWrapping = TextWrapping.Wrap };
        _recognizePage = Button(OcrNames.Recognize, "edit.ocr.recognize", () => _ = ViewModel.RecognizePage());
        _ocrCancel = Button(OcrNames.Cancel, "edit.ocr.cancel_action", () => CancelOcrFromUi());
        _showOcr = new CheckBox { Name = OcrNames.Overlay, Content = _t("edit.ocr.overlay") };
        _showOcr.IsCheckedChanged += (_, _) => { if (!_syncOcr) ViewModel.ShowOcrOverlay = _showOcr.IsChecked == true; };
        _ocrLines = new ListBox { Name = OcrNames.Lines, MinHeight = 64, MaxHeight = 180 };
        AutomationProperties.SetName(_ocrLines, _t("edit.ocr.lines"));
        _ocrLines.SelectionChanged += (_, _) =>
        {
            if (!_syncOcr)
                ViewModel.SelectOcrLine(_ocrLines.SelectedItem is ListBoxItem item ? _lineItems.GetValueOrDefault(item) : null);
        };
        _recognizeRegion = Button(OcrNames.Region, "edit.ocr.region", () => _ = StartRegionOcr(_recognizeRegion));
        _createRegionText = Button(OcrNames.Create, "edit.ocr.create", () => OpenRegionText("", trigger: _createRegionText));
        _replaceLine = Button(RepairNames.Replace, "edit.repair.replace", () => OpenCorrection(_replaceLine));
        _acceptOcr = Button(OcrNames.Accept, "edit.ocr.accept", () => _ = ViewModel.AcceptPageOcr());
        _removeOcr = Button(OcrNames.Remove, "edit.ocr.remove", ViewModel.RemovePageOcr);
        var content = new StackPanel { Spacing = 6 };
        foreach (var control in new Control[] { _ocrLanguage, _recognizePage, _ocrCancel, _showOcr,
            Label("edit.ocr.lines"), _ocrLines, _replaceLine, _recognizeRegion, _createRegionText, _acceptOcr, _removeOcr })
            content.Children.Add(control);
        if (_recognitionShell is { } shell)
            content.Children.Add(Button("EditOcrComponents", "edit.ocr.check_components", shell.ShowComponents));
        _ocrPane = new LeafFrame(content, Label("edit.ocr.title"), ClosePageOcr, OcrNames.Close, _t("edit.ocr.close"))
        {
            Name = OcrNames.Pane, IsVisible = false, Width = 310, Margin = new Thickness(6),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            AnimationsEnabled = Animations,
        };
        KeyboardNavigation.SetTabNavigation(_ocrPane, KeyboardNavigationMode.Local);
        _ocrPane.CloseButton.TabIndex = 20;
        center.Children.Insert(1, _ocrPane);
        center.SizeChanged += (_, _) =>
        {
            _ocrPane.MaxHeight = Math.Max(0, center.Bounds.Height - 12);
            _ocrPane.MaxWidth = Math.Max(0, center.Bounds.Width - 12);
        };
        AddHandler(KeyDownEvent, OcrKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OcrKeyboardMenu, RoutingStrategies.Tunnel);
        OcrCanvas.LinePressed += ViewModel.SelectOcrLine;
        OcrCanvas.PointerPressed += (_, _) =>
        {
            if (OcrCanvas.KeyboardStart is null) return;
            OcrCanvas.KeyboardStart = null;
            RefreshKeyboardHelp();
        };
        RefreshPageOcr();
    }

    private void BuildRegionTextOptions(Panel dialog)
    {
        _ocrPosition = new ComboBox
        {
            Name = OcrNames.Position,
            ItemsSource = new[] { _t("edit.ocr.preview_position"), _t("edit.ocr.keep"), _t("edit.ocr.align") },
        };
        AutomationProperties.SetName(_ocrPosition, _t("edit.ocr.position"));
        _ocrPosition.SelectionChanged += (_, _) => RefreshOcrPreview();
        _ocrCover = new ComboBox { Name = OcrNames.Cover, ItemsSource = ViewModel.HasPatchStore
            ? new[] { _t("edit.ocr.white"), _t("edit.ocr.no_cover"), _t("edit.repair.cover") }
            : new[] { _t("edit.ocr.white"), _t("edit.ocr.no_cover") } };
        AutomationProperties.SetName(_ocrCover, _t("edit.ocr.cover"));
        _ocrCover.SelectionChanged += (_, _) => _dialogCover.IsChecked = _ocrCover.SelectedIndex == 0;
        _positionNotice = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = _t("edit.ocr.no_position") };
        _regionOptions = new StackPanel
        {
            Spacing = 4, IsVisible = false, Children =
            {
                Label("edit.ocr.position"), _ocrPosition, _positionNotice, Label("edit.ocr.cover"), _ocrCover,
            },
        };
        BuildLocalReplacement((StackPanel)_regionOptions);
        dialog.Children.Add(_regionOptions);
    }

    private void ConfigureRegionText(RegionTextDraft? draft)
    {
        _regionDraft = draft;
        ConfigureLocalReplacement(draft);
        _regionOptions.IsVisible = draft is not null;
        _dialogCover.IsVisible = draft is null;
        _ocrCover.SelectedIndex = draft is not null ? 0 : -1;
        _ocrPosition.IsEnabled = draft?.SuggestedPosition is not null;
        _ocrPosition.SelectedIndex = _ocrPosition.IsEnabled ? PreviewOcrPosition : KeepRegionPosition;
        _positionNotice.IsVisible = !_ocrPosition.IsEnabled && !string.IsNullOrWhiteSpace(draft?.Text);
        RefreshOcrPreview();
    }

    private void RefreshOcrPreview()
    {
        if (_regionDraft is { } draft && _ocrPosition.SelectedIndex is PreviewOcrPosition or AlignOcrPosition)
            OcrCanvas.SetPreview(draft.Lines, draft.SuggestedPosition);
        else OcrCanvas.SetPreview([], null);
    }

    private async void TogglePageOcr()
    {
        if (_ocrPane.IsVisible) { ClosePageOcr(); return; }
        _ocrPane.IsVisible = true;
        _ocrPane.PlayOpen();
        RefreshPageOcr();
        Dispatcher.UIThread.Post(() =>
        {
            if (_ocrPane.IsEffectivelyVisible)
                (_recognizePage.IsEnabled ? (Control)_recognizePage : _showOcr).Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
        await ViewModel.RefreshOcrPreset();
    }

    private void ClosePageOcr()
    {
        bool focusWasInPane = _ocrPane.IsKeyboardFocusWithin;
        _ocrPane.IsVisible = false;
        if (focusWasInPane) _ocrToggle.Focus(NavigationMethod.Tab);
    }

    private void RefreshPageOcr()
    {
        var vm = ViewModel;
        var preset = vm.CurrentOcrPreset;
        _ocrLanguage.Text = string.Format(_t("edit.ocr.language"), preset.Shown(English));
        _recognizePage.IsEnabled = vm.CanRecognize;
        _ocrCancel.IsVisible = vm.RecognitionActive && !vm.RegionRecognitionActive;
        _recognizeRegion.IsEnabled = vm.CanRecognizeRegion;
        _createRegionText.IsEnabled = vm.RegionTextInfo() is not null && !vm.RecognitionActive && vm.EditRepairIdle;
        _replaceLine.IsEnabled = vm.CanApplyOcrLine;
        _acceptOcr.IsEnabled = vm.CanAcceptOcr;
        _removeOcr.IsEnabled = vm.CanRemovePageOcr;
        _syncOcr = true;
        try
        {
            _showOcr.IsChecked = vm.ShowOcrOverlay;
            var lines = vm.VisibleOcrLines;
            if (!ReferenceEquals(_renderedLines, lines))
            {
                _renderedLines = lines;
                _lineItems.Clear();
                for (int i = 0; i < lines.Count; i++)
                {
                    var line = lines[i];
                    var item = new ListBoxItem
                    {
                        Content = new TextBlock { Text = line.Text, TextWrapping = TextWrapping.Wrap },
                    };
                    ToolTip.SetTip(item, string.Format(CultureInfo.CurrentCulture, _t("edit.ocr.confidence"), line.Confidence));
                    AutomationProperties.SetName(item, string.Format(_t("edit.ocr.line"), i + 1, lines.Count, line.Text));
                    _lineItems.Add(item, line);
                }
                _ocrLines.ItemsSource = _lineItems.Keys.ToArray();
            }
            if (vm.SelectedOcrLine is { } selected)
                _ocrLines.SelectedItem = _lineItems.FirstOrDefault(item => item.Value == selected).Key;
            else _ocrLines.SelectedItem = null;
        }
        finally { _syncOcr = false; }
        OcrCanvas.UseOcrLines = _ocrPane.IsVisible && vm.ShowOcrOverlay && !vm.RecognitionActive;
        OcrCanvas.SetLines(_ocrPane.IsVisible && vm.ShowOcrOverlay ? vm.VisibleOcrLines : [], vm.SelectedOcrLine);
        AutomationProperties.SetName(Canvas, _ocrPane.IsVisible && vm.ShowOcrOverlay
            ? string.Format(_t("edit.ocr.overlay_page"), vm.Document.CurrentPage) : _t("edit.ocr.canvas"));
    }

    private void AnnounceEditOcr(string message)
    {
        _isOcrStatus = true;
        ((RestoreStatusRegion)_status).Show(message, announceRepeat: true);
    }

    private bool CancelOcrFromUi()
    {
        bool cancelHadFocus = _ocrCancel.IsFocused ||
            (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control)?.Name == RegionNames.BusyCancel;
        if (!ViewModel.CancelRecognition()) return false;
        RemoveRegionStrip();
        if (cancelHadFocus) _ocrToggle.Focus(NavigationMethod.Tab);
        return true;
    }

    private void ResetKeyboardMarquee()
    {
        _keyboardPage = ViewModel.CurrentPage;
        OcrCanvas.KeyboardCursor = default;
        OcrCanvas.KeyboardStart = null;
        RefreshKeyboardHelp();
    }

    private void RefreshKeyboardHelp()
    {
        var (x, y) = OcrCanvas.KeyboardCursor;
        string help = _t("edit.ocr.keyboard") + " " + string.Format(_t("edit.ocr.cursor"), x, y);
        if (OcrCanvas.KeyboardStart is { } start)
            help += " " + string.Format(_t("edit.ocr.origin"), start.X, start.Y);
        AutomationProperties.SetHelpText(Canvas, help);
        OcrCanvas.InvalidateVisual();
    }

    private static bool IsKeyboardMenuKey(KeyEventArgs e) =>
        e.Key == Key.Apps || e.Key == Key.F10 && e.KeyModifiers == KeyModifiers.Shift;

    private void OcrKeyboardMenu(object? sender, KeyEventArgs e)
    {
        if (!Canvas.IsFocused || !IsKeyboardMenuKey(e) || Canvas.ContextMenu is not { IsOpen: false } menu) return;
        e.Handled = true;
        // Without a pointer, anchor the same menu to the page instead of the mouse position.
        var pointerPlacement = menu.Placement;
        menu.Placement = PlacementMode.Center;
        void ResetPlacement(object? _, RoutedEventArgs __)
        {
            menu.Closed -= ResetPlacement;
            menu.Placement = pointerPlacement;
        }
        menu.Closed += ResetPlacement;
        menu.Open(Canvas);
    }

    private void OcrKeyDown(object? sender, KeyEventArgs e)
    {
        var vm = ViewModel;
        if (e.Key == Key.Escape)
        {
            if (CancelRepairFromUi()) { }
            else if (OcrCanvas.KeyboardStart is not null)
            {
                OcrCanvas.KeyboardStart = null;
                RefreshKeyboardHelp();
            }
            else if (_dialog.IsVisible && _regionTextDialog)
            {
                CloseTextDialog();
            }
            else if (CancelOcrFromUi()) { }
            else if (_ocrPane.IsVisible && _ocrPane.IsKeyboardFocusWithin)
                ClosePageOcr();
            else if (Canvas.IsFocused && vm.Tool == "select" && (vm.MarqueeMode || vm.MarqueeArea is not null))
                vm.MarqueeMode = false;
            else return;
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Enter && _ocrLines.IsKeyboardFocusWithin && vm.SelectedOcrLine is not null)
        {
            e.Handled = true;
            OpenCorrection(TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control ?? _ocrLines);
            return;
        }
        if (!Canvas.IsFocused || vm.Tool != "select") return;
        if (IsKeyboardMenuKey(e))
        {
            e.Handled = true;
            return;
        }
        if (!vm.MarqueeMode || !Canvas.PageShown || (e.KeyModifiers & ~KeyModifiers.Shift) != KeyModifiers.None) return;
        var (w, h) = Canvas.PictureSize;
        var (x, y) = OcrCanvas.KeyboardCursor;
        int step = e.KeyModifiers == KeyModifiers.Shift ? 10 : 1;
        switch (e.Key)
        {
            case Key.Left: x -= step; break;
            case Key.Right: x += step; break;
            case Key.Up: y -= step; break;
            case Key.Down: y += step; break;
            case Key.Enter:
                if (OcrCanvas.KeyboardStart is { } start)
                {
                    OcrCanvas.KeyboardStart = null;
                    vm.CompleteOcrMarquee(start.X / (double)w, start.Y / (double)h, x / (double)w, y / (double)h);
                }
                else OcrCanvas.KeyboardStart = (x, y);
                break;
            default: return;
        }
        OcrCanvas.KeyboardCursor = (Math.Clamp(x, 0, w), Math.Clamp(y, 0, h));
        RefreshKeyboardHelp();
        e.Handled = true;
    }
}
