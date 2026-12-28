using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.Edit;

// S4.14b: the page side of recognition (spec 2.2; names in S414bNames.cs). Contract by Claude; the implementing branch
// fills it in and builds the controls (EditPage.cs / EditPage.SmartInk.cs may change).
public sealed partial class EditPage
{
    /// <summary>The open handwriting board's view model, or null when the board is closed. ✍ 手寫文字 (and
    /// EditViewModel.HandwritingRequested) opens it on the current page: no page → status "edit.hw.no_page" and no
    /// board (Tk); otherwise a new HandwritingBoardViewModel whose insert is EditViewModel.InsertHandwriting bound to
    /// the current page's uid, whose page size is Canvas.PictureSize (850 x 1100 before the picture is shown), its Ask
    /// shown in the board's strip, and OpenAsync() started. A second click while open just keeps it.</summary>
    public HandwritingBoardViewModel? Board => _board;

    /// <summary>True while 局部 OCR runs (RegionNames.Busy shown, 取消辨識 cancels it).</summary>
    public bool RegionBusy => ViewModel.RegionRecognitionActive;

    private HandwritingBoardViewModel? _board;
    private HandwritingBoardView? _boardView;
    private Avalonia.Controls.Grid _recognitionRoot = null!;
    private Panel _recognitionCenter = null!;
    private ShellViewModel? _recognitionShell;
    private MenuItem _regionHeader = null!, _regionText = null!, _regionOcr = null!;
    private Control? _regionStrip;
    private bool _regionTextDialog;
    private (double Left, double Top, double Right, double Bottom)? _regionDialogArea;
    private string? _regionDialogUid;
    private string? _recognitionPageUid;
    private PageItem? _keyboardPage;

    private void BuildRegionMenu(ContextMenu menu)
    {
        _regionHeader = new MenuItem { Name = RegionNames.Header, IsEnabled = false, IsVisible = false };
        _regionText = SmartItem(RegionNames.Text, "edit.region.text", () => OpenRegionText(""));
        _regionOcr = new MenuItem { Name = RegionNames.Ocr, Header = _t("edit.region.ocr"), IsVisible = false };
        _regionOcr.Click += async (_, _) => await StartRegionOcr();
        _regionText.IsVisible = false;
        menu.Items.Insert(0, _regionOcr);
        menu.Items.Insert(0, _regionText);
        menu.Items.Insert(0, _regionHeader);
        BuildRepairMenu(menu);
    }

    private void RefreshRegionMenu()
    {
        bool show = ViewModel.RegionTextInfo() is not null;
        _regionHeader.IsVisible = _regionText.IsVisible = _regionOcr.IsVisible = show;
        _regionHeader.Header = string.Format(_t("edit.region.header"), ViewModel.SelectedIds.Count, 0);
        _regionOcr.IsEnabled = ViewModel.CanRecognizeRegion;
        _repairRegion.IsVisible = ViewModel.HasPatchStore && ViewModel.MarqueeArea is not null;
        _repairRegion.IsEnabled = ViewModel.CanRepairSelection;
        _replaceRegion.IsVisible = ViewModel.MarqueeArea is not null;
        _replaceRegion.IsEnabled = ViewModel.EditRepairIdle;
        _replaceCanvasLine.IsVisible = ViewModel.SelectedOcrLine is not null;
        _replaceCanvasLine.IsEnabled = ViewModel.CanApplyOcrLine;
    }

    private void RecognitionAttach()
    {
        _recognitionPageUid = ViewModel.CurrentPage?.Uid;
        ViewModel.HandwritingRequested += HandleHandwritingRequest;
        ViewModel.PropertyChanged += OnRecognitionChanged;
        ViewModel.OcrStatusAnnounced += AnnounceEditOcr;
        ResetKeyboardMarquee();
        OnRecognitionChanged(null, new(nameof(EditViewModel.MarqueeArea)));
        HandleHandwritingRequest();
        _ = ViewModel.RefreshOcrPreset();
    }

    private void RecognitionDetach()
    {
        ViewModel.HandwritingRequested -= HandleHandwritingRequest;
        ViewModel.PropertyChanged -= OnRecognitionChanged;
        ViewModel.OcrStatusAnnounced -= AnnounceEditOcr;
        Board?.Cancel();
        ViewModel.CancelRecognition();
        CloseRepairPane(restoreFocus: false);
        CloseRegionStrip();
        CloseFormula();
    }

    private void OnRecognitionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EditViewModel.EditRepairActive) or nameof(EditViewModel.CanRecognize) or
            nameof(EditViewModel.MarqueeArea) or nameof(EditViewModel.CurrentPage) or nameof(EditViewModel.CurrentOcrPreset))
            RefreshRepairUi();
        if (e.PropertyName == nameof(EditViewModel.MarqueeArea))
        {
            var area = ViewModel.MarqueeArea;
            OcrCanvas.SelectionBounds = area is { } b ? new(b.Left, b.Top, b.Right, b.Bottom) : null;
            OcrCanvas.InvalidateVisual();
            if (!RegionBusy && _regionStrip?.Name == RegionNames.Busy) RemoveRegionStrip();
            if (_regionTextDialog && ViewModel.MarqueeArea != _regionDialogArea) CloseTextDialog();
        }
        if (e.PropertyName == nameof(EditViewModel.MarqueeMode) ||
            e.PropertyName == nameof(EditViewModel.CurrentPage) && _keyboardPage != ViewModel.CurrentPage)
            ResetKeyboardMarquee();
        if (e.PropertyName is nameof(EditViewModel.CurrentPage) or nameof(EditViewModel.CurrentOcrPreset) &&
            _regionDraft is { } draft && !ViewModel.IsCurrentDraft(draft))
            CloseTextDialog();
        if (e.PropertyName is nameof(EditViewModel.CurrentPage) or nameof(EditViewModel.CurrentOcrPreset) or
            nameof(EditViewModel.ShowOcrOverlay) or nameof(EditViewModel.VisibleOcrLines) or nameof(EditViewModel.SelectedOcrLine) or
            nameof(EditViewModel.CanRecognize) or nameof(EditViewModel.CanRecognizeRegion) or nameof(EditViewModel.MarqueeArea))
            RefreshPageOcr();
        if (e.PropertyName != nameof(EditViewModel.CurrentPage) || ViewModel.CurrentPage?.Uid == _recognitionPageUid) return;
        _recognitionPageUid = ViewModel.CurrentPage?.Uid;
        Board?.StopLiveForPageChange();
        CloseRegionStrip();
        CloseFormula();
        if (_regionTextDialog) CloseTextDialog();
    }

    private void HandleHandwritingRequest()
    {
        if (ViewModel.TakeHandwritingRequest()) OpenHandwritingBoard();
    }

    private void OpenHandwritingBoard()
    {
        if (Board is not null) return;
        if (ViewModel.CurrentPage is not { } page)
        {
            ViewModel.ReportNoHandwritingPage();
            return;
        }
        ClosePanels();
        CloseRegionStrip();
        if (_dialog.IsVisible) CloseTextDialog();
        _textGroupFrame.IsVisible = _splitFrame.IsVisible = false;
        CloseFormula();

        var board = new HandwritingBoardViewModel(_t, () => English,
            ViewModel.HandwritingService ?? (_ => Task.FromException<HandwritingOps>(new AlgoException("ALGO_NOT_RUNNING"))),
            (value, size, ink) => ViewModel.InsertHandwriting(page.Uid, value, size, ink),
            () => Canvas.PictureSize);
        var view = new HandwritingBoardView(board, _t, English, PickInk, Animations);
        board.Closed += CloseBoard;
        _board = board;
        _boardView = view;
        Avalonia.Controls.Grid.SetRowSpan(view, _recognitionRoot.RowDefinitions.Count);
        Avalonia.Controls.Grid.SetColumnSpan(view, _recognitionRoot.ColumnDefinitions.Count);
        _recognitionRoot.Children.Add(view);
        view.Show();
        _ = board.OpenAsync();
    }

    private void CloseBoard()
    {
        if (_board is not { } board || _boardView is not { } view) return;
        board.Closed -= CloseBoard;
        _board = null;
        _boardView = null;
        view.Stop();
        _recognitionRoot.Children.Remove(view);
        Canvas.Focus();
    }

    private async Task<string?> PickInk(bool save, string suggestedName)
    {
        var current = ViewContinuation.Capture(this, () => (_board, ViewModel.Document.Revision));
        if (_recognitionShell?.Services.PickInkFile is { } pick)
        {
            var path = await pick(save, suggestedName);
            return current() ? path : null;
        }
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return null;
        var format = new FilePickerFileType(_t("edit.hw.pick.filter")) { Patterns = ["*.json"] };
        if (save)
        {
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = _t("edit.hw.pick.save"), SuggestedFileName = suggestedName, DefaultExtension = "json",
                FileTypeChoices = [format], ShowOverwritePrompt = true,
            });
            return current() ? file?.TryGetLocalPath() : null;
        }
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = _t("edit.hw.pick.open"), FileTypeFilter = [format],
        });
        return current() ? files.FirstOrDefault()?.TryGetLocalPath() : null;
    }

    private void OpenRegionText(string text, RegionTextDraft? result = null, Control? trigger = null)
    {
        var draft = result ?? ViewModel.MakeRegionDraft();
        if (draft is not null && ViewModel.IsCurrentDraft(draft))
        {
            _regionDraftTrigger = trigger ?? Canvas;
            OpenTextDialog(null, text.Length == 0 ? draft.Text : text, draft);
        }
    }

    private async Task StartRegionOcr(Control? trigger = null)
    {
        if (!ViewModel.CanRecognizeRegion) return;
        CloseRegionStrip();
        if (_dialog.IsVisible) CloseTextDialog();
        var row = new WrapPanel { ItemSpacing = 6 };
        row.Children.Add(Note(_t("edit.region.working")));
        var stop = Button(RegionNames.BusyCancel, "edit.region.cancel", () => CancelOcrFromUi());
        row.Children.Add(stop);
        var busy = new Border
        {
            Name = RegionNames.Busy, Child = row, Padding = new Thickness(12), Margin = new Thickness(8),
            CornerRadius = new CornerRadius(LeafMetrics.PanelRadius), VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Center, BorderThickness = new Thickness(1),
        };
        busy[!Border.BackgroundProperty] = Leaf.Res("Card");
        busy[!Border.BorderBrushProperty] = Leaf.Res("Border");
        _regionStrip = busy;
        _recognitionCenter.Children.Add(busy);
        stop.Focus();

        var result = await ViewModel.OcrRegion(CancellationToken.None);
        if (_regionStrip != busy) return;
        RemoveRegionStrip();
        if (result.Code == "CANCELLED") return;
        if (result.Text is not null)
        {
            OpenRegionText(result.Text, result.Draft, trigger);
            return;
        }
        if (result.Code == "OCR_EMPTY") { Canvas.Focus(); return; }
        ShowRegionFailure(result.Code ?? "OCR_UNAVAILABLE");
    }

    private void CloseRegionStrip()
    {
        if (RegionBusy) CancelOcrFromUi();
        RemoveRegionStrip();
    }

    private void RemoveRegionStrip()
    {
        if (_regionStrip is not { } strip) return;
        _regionStrip = null;
        _recognitionCenter.Children.Remove(strip);
    }

    private void ShowRegionFailure(string code)
    {
        string key = "edit.region.code." + code;
        string reason = _t(key);
        if (reason == key) reason = string.Format(_t("edit.region.code.other"), code);
        var body = new StackPanel { Spacing = 6 };
        var text = Note(string.Format(_t("edit.region.failed"), reason));
        text.Name = RegionNames.FailedText;
        body.Children.Add(text);
        var close = Button(RegionNames.FailedClose, "edit.hw.close", CloseRegionStrip);
        body.Children.Add(close);
        var frame = SmartFrame(RegionNames.Failed, "edit.region.failed.title", body, CloseRegionStrip, "RegionFailedCloseIcon", 385);
        _regionStrip = frame;
        _recognitionCenter.Children.Add(frame);
        frame.IsVisible = true;
        frame.PlayOpen();
        close.Focus();
    }
}
