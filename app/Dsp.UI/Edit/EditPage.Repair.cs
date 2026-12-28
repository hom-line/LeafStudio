using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Workspace;

namespace DuplexScanPDF.Shell.UI.Edit;

public sealed partial class EditPage
{
    internal static class RepairNames
    {
        internal const string Region = "EditRepairRegion", Replace = "EditOcrReplaceLine", ReplaceRegion = "EditRepairReplaceRegion",
            Pane = "EditRepairPane", Original = "EditRepairOriginal", Text = "EditRepairText", Size = "EditRepairSize",
            Cover = "EditRepairCover", Preview = "EditRepairPreview", Apply = "EditRepairApply", Close = "EditRepairClose",
            Warning = "EditRepairWarning", Cancel = "EditRepairCancel";
    }

    private LeafFrame _repairFrame = null!;
    private StackPanel _replacementFields = null!;
    private TextBlock _repairTitle = null!, _repairWarning = null!;
    private TextBox _originalRecognition = null!, _replacement = null!;
    private NumericUpDown _replacementSize = null!;
    private ComboBox _replacementCover = null!, _localReplace = null!;
    private Button _previewRepair = null!, _applyRepair = null!, _replaceLine = null!, _repairCancel = null!;
    private MenuItem _repairRegion = null!, _replaceRegion = null!, _replaceCanvasLine = null!;
    private EditRepairDraft? _repairDraft;
    private EditRepairPreview? _repairPreview;
    private Control? _repairTrigger;
    private bool _settingRepair, _applyingRepair;
    private string _repairFamily = EditViewModel.DefaultCorrectionFamily, _repairColor = EditViewModel.DefaultCorrectionColor,
        _repairInputText = "";
    private long _repairForm;

    private void BuildRepairMenu(ContextMenu context)
    {
        _repairRegion = SmartItem(RepairNames.Region, "edit.repair.action", () => OpenRepairSelection(Canvas));
        _replaceRegion = SmartItem(RepairNames.ReplaceRegion, "edit.repair.replace", () => OpenCorrection(Canvas, selection: true));
        _replaceCanvasLine = SmartItem("EditRepairReplaceCanvasLine", "edit.repair.replace", () => OpenCorrection(Canvas));
        context.Items.Insert(3, _repairRegion);
        context.Items.Insert(4, _replaceRegion);
        context.Items.Insert(5, _replaceCanvasLine);
    }

    private void BuildRepairPane(Panel center)
    {
        _repairTitle = Label("edit.repair.preview");
        _originalRecognition = new() { Name = RepairNames.Original, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, TabIndex = 1 };
        _replacement = new() { Name = RepairNames.Text, TabIndex = 2 };
        _replacementSize = new() { Name = RepairNames.Size, Minimum = 6, Maximum = 144, Increment = 1, TabIndex = 3 };
        _replacementCover = new() { Name = RepairNames.Cover, TabIndex = 4 };
        _previewRepair = Button(RepairNames.Preview, "edit.repair.preview", () => _ = PreviewRepairFromUi());
        _applyRepair = Button(RepairNames.Apply, "edit.repair.apply", ApplyRepairFromUi);
        _repairCancel = Button(RepairNames.Cancel, "edit.ocr.cancel_action", () => CancelRepairFromUi());
        _repairWarning = new() { Name = RepairNames.Warning, Text = _t("edit.repair.pdf_warning"), TextWrapping = TextWrapping.Wrap, IsVisible = false };
        _previewRepair.TabIndex = 5;
        _repairCancel.TabIndex = 6;
        _applyRepair.TabIndex = 7;
        _replacementFields = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                Label("edit.repair.original"), _originalRecognition, Label("edit.repair.replacement"), _replacement,
                Label("edit.repair.size"), _replacementSize, Label("edit.ocr.cover"), _replacementCover, _previewRepair,
            },
        };
        var fields = new StackPanel { Spacing = 6, Children = { _replacementFields, _repairWarning, _repairCancel, _applyRepair } };
        _repairFrame = new LeafFrame(fields, _repairTitle, () => CloseRepairPane(restoreFocus: true), RepairNames.Close, _t("edit.cancel"))
        {
            Name = RepairNames.Pane, IsVisible = false, Width = 308, Margin = new Thickness(6),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, AnimationsEnabled = Animations,
        };
        _repairFrame.CloseButton.TabIndex = 8;
        KeyboardNavigation.SetTabNavigation(_repairFrame, KeyboardNavigationMode.Local);
        center.Children.Add(_repairFrame);
        center.SizeChanged += (_, _) =>
        {
            _repairFrame.MaxWidth = Math.Max(0, center.Bounds.Width - 12);
            _repairFrame.MaxHeight = Math.Max(0, center.Bounds.Height - 12);
        };
        AutomationProperties.SetName(_originalRecognition, _t("edit.repair.original"));
        AutomationProperties.SetName(_replacement, _t("edit.repair.replacement"));
        AutomationProperties.SetName(_replacementSize, _t("edit.repair.size"));
        AutomationProperties.SetName(_replacementCover, _t("edit.ocr.cover"));
        _replacement.TextChanged += (_, _) =>
        {
            string text = _replacement.Text?.Trim() ?? "";
            if (text == _repairInputText) return;
            _repairInputText = text;
            RepairInputsChanged();
        };
        _replacementSize.ValueChanged += (_, _) => RepairInputsChanged();
        _replacementCover.SelectionChanged += (_, _) => RepairInputsChanged();
    }

    private void BuildLocalReplacement(Panel options)
    {
        _localReplace = new ComboBox
        {
            Name = "EditOcrLocalReplacement", IsVisible = false,
            ItemTemplate = new FuncDataTemplate<EditOcrLine>((line, _) => new TextBlock { Text = line?.Text }),
        };
        AutomationProperties.SetName(_localReplace, _t("edit.repair.replace"));
        _localReplace.SelectionChanged += (_, _) =>
        {
            if (_localReplace.SelectedItem is not EditOcrLine line || _regionDraft is not { } local) return;
            OpenCorrection(_regionDraftTrigger ?? Canvas, local: local, localLine: line);
        };
        options.Children.Add(_localReplace);
    }

    private void ConfigureLocalReplacement(RegionTextDraft? draft)
    {
        if (_localReplace is null) return;
        _localReplace.ItemsSource = draft?.Lines;
        _localReplace.SelectedIndex = -1;
        _localReplace.IsVisible = draft?.Lines.Count > 0;
    }

    internal async void OpenRepairSelection(Control trigger)
    {
        long form = ++_repairForm;
        if (await ViewModel.PrepareRepairSelection() is not { } draft || form != _repairForm ||
            TopLevel.GetTopLevel(this) is null || !IsEffectivelyVisible) return;
        OpenRepairPane(draft, trigger);
        await PreviewRepairFromUi();
    }

    private void OpenCorrection(Control trigger, bool selection = false, RegionTextDraft? local = null, EditOcrLine? localLine = null)
    {
        if (ViewModel.DraftCorrection(selection, local, localLine) is not { } draft) return;
        OpenRepairPane(draft, trigger);
    }

    private void OpenRepairPane(EditRepairDraft draft, Control trigger, string? initialText = null,
        int initialSize = EditViewModel.DefaultCorrectionSize,
        string? initialFamily = null, string? initialColor = null)
    {
        CloseRepairPane(restoreFocus: false);
        if (_dialog.IsVisible) CloseTextDialog();
        Board?.Cancel();
        CloseRegionStrip();
        CloseFormula();
        _repairDraft = draft;
        _repairTrigger = trigger;
        _settingRepair = true;
        _replacementFields.IsVisible = draft.Correction is not null || draft.RegionText;
        _repairFamily = draft.Previous?.FontFamily ?? initialFamily ?? EditViewModel.DefaultCorrectionFamily;
        _repairColor = draft.Previous?.TextColor ?? initialColor ?? EditViewModel.DefaultCorrectionColor;
        _repairTitle.Text = _t(draft.Correction is null ? "edit.repair.preview" : "edit.repair.replace");
        _originalRecognition.Text = draft.Correction?.OriginalText ?? "";
        _replacement.Text = draft.Previous?.Text ?? initialText ?? _originalRecognition.Text;
        _repairInputText = _replacement.Text?.Trim() ?? "";
        _replacementSize.Value = draft.Previous?.FontSize ?? initialSize;
        _replacementCover.ItemsSource = ViewModel.HasPatchStore
            ? new[] { _t("edit.repair.cover"), _t("edit.ocr.white"), _t("edit.ocr.no_cover") }
            : new[] { _t("edit.ocr.white"), _t("edit.ocr.no_cover") };
        _replacementCover.SelectedIndex = 0;
        _applyRepair.Content = _t(draft.Correction is null && !draft.RegionText ? "edit.repair.apply" : "edit.ocr.apply");
        _repairWarning.IsVisible = false;
        _repairFrame.IsVisible = true;
        _repairFrame.PlayOpen();
        _settingRepair = false;
        RefreshRepairUi();
        Dispatcher.UIThread.Post(() =>
        {
            if (_repairDraft == draft && _repairFrame.IsVisible)
                (_replacementFields.IsVisible ? (Control)_replacement : _repairFrame.CloseButton).Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    private EditCover SelectedRepairCover() => _replacementFields.IsVisible
        ? (EditCover)(_replacementCover.SelectedIndex + (ViewModel.HasPatchStore ? 0 : 1)) : EditCover.Repair;

    private async Task PreviewRepairFromUi()
    {
        if (_repairDraft is not { } draft) return;
        ClearRepairPreview();
        await PreviewRepairFromUi(draft, SelectedRepairCover(), _replacement.Text ?? "",
            (int)(_replacementSize.Value ?? EditViewModel.DefaultCorrectionSize), _repairFamily, _repairColor);
    }

    private async Task PreviewRepairFromUi(EditRepairDraft draft, EditCover cover, string value, int size, string family, string color)
    {
        long revision = ++_repairForm;
        var preview = await ViewModel.PreviewEditRepair(draft, cover, value, size, family, color);
        if (revision != _repairForm || _repairDraft != draft)
        {
            preview?.Dispose();
            ViewModel.Shared.CollectPatches();
            return;
        }
        _repairPreview = preview;
        RefreshRepairUi();
        if (preview is not null)
        {
            _repairWarning.IsVisible = preview.Warn;
            OcrCanvas.SetRepairPreview(preview, draft.Correction?.LineKey);
            // The pending job may have disabled the focused button. Focus only while this pane owns focus.
            if (_repairFrame.IsKeyboardFocusWithin && (draft.Correction is null || _previewRepair.IsFocused || _repairCancel.IsFocused))
                _applyRepair.Focus(NavigationMethod.Tab);
        }
    }

    private async void ApplyRepairFromUi()
    {
        if (_applyingRepair || _repairDraft is not { } draft || _repairPreview is not { } preview) return;
        _applyingRepair = true;
        try
        {
            await ViewModel.RefreshRepairSource(draft);
            if (_repairDraft == draft && ReferenceEquals(_repairPreview, preview) && ViewModel.ApplyEditRepair(draft, preview))
                CloseRepairPane(restoreFocus: true);
        }
        finally { _applyingRepair = false; }
    }

    private void RepairInputsChanged()
    {
        if (_settingRepair || _repairDraft is null || !_replacementFields.IsVisible) return;
        ++_repairForm;
        ViewModel.CancelEditRepair();
        ClearRepairPreview();
        RefreshRepairUi();
    }

    private void ClearRepairPreview()
    {
        OcrCanvas.SetRepairPreview(null, null);
        _repairPreview?.Dispose();
        _repairPreview = null;
        _repairWarning.IsVisible = false;
        ViewModel.Shared.CollectPatches();
    }

    private bool CancelRepairFromUi()
    {
        if (!ViewModel.EditRepairActive && !_repairFrame.IsVisible) return false;
        CloseRepairPane(restoreFocus: true);
        return true;
    }

    private void CloseRepairPane(bool restoreFocus)
    {
        if (_repairFrame is null || !_repairFrame.IsVisible) return;
        ++_repairForm;
        var trigger = _repairTrigger;
        _repairDraft = null;
        _repairTrigger = null;
        _repairFrame.IsVisible = false;
        ViewModel.CancelEditRepair();
        ClearRepairPreview();
        if (restoreFocus && (trigger is null || !trigger.IsEffectivelyVisible || !trigger.Focus(NavigationMethod.Tab)))
            Canvas.Focus(NavigationMethod.Tab);
    }

    private void RefreshRepairUi()
    {
        if (_repairFrame is null) return;
        if (_repairDraft is { } draft && !ViewModel.IsRepairDraftCurrent(draft))
            CloseRepairPane(restoreFocus: _repairFrame.IsKeyboardFocusWithin);
        _repairCancel.IsVisible = ViewModel.EditRepairActive;
        _previewRepair.IsEnabled = ViewModel.CanPreviewRepair;
        _applyRepair.IsEnabled = ViewModel.CanPreviewRepair && _repairPreview is not null;
        _repairRegion.IsEnabled = ViewModel.CanRepairSelection;
        _regionText.IsEnabled = ViewModel.EditRepairIdle;
    }

    private async Task ExportWithRepairNotice()
    {
        if (!await ViewModel.RepairExportNeedsNotice())
        {
            await ViewModel.ExportEditedDocument();
            return;
        }
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var text = new TextBlock { Text = _t("edit.repair.pdf_warning"), TextWrapping = TextWrapping.Wrap };
        var export = new Button { Content = _t("edit.export") };
        var cancel = new Button { Content = _t("edit.cancel"), IsCancel = true };
        var buttons = Row();
        buttons.Children.Add(export);
        buttons.Children.Add(cancel);
        var content = new StackPanel { Margin = new Thickness(16), Spacing = 12, Children = { text, buttons } };
        var confirm = new Window { Title = _t("edit.export"), Content = content, Width = 420, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        export.Click += (_, _) => confirm.Close(true);
        cancel.Click += (_, _) => confirm.Close(false);
        confirm.Opened += (_, _) => cancel.Focus();
        var current = ViewContinuation.Capture(this, () => ViewModel.Document.Revision);
        if (await confirm.ShowDialog<bool>(owner) && current()) await ViewModel.ExportEditedDocument();
    }
}
