using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.Restore;

public sealed partial class RestorePage
{
    public static partial class Names
    {
        public const string BgRemove = "RestoreBgRemove", BgOpen = "RestoreBgOpen", BgHint = "RestoreBgHint";
        public const string BgCanvas = "RestoreBgCanvas", BgOriginal = "RestoreBgOriginal", BgTools = "RestoreBgTools";
        public const string BgKeep = "RestoreBgKeep", BgErase = "RestoreBgErase", BgSize = "RestoreBgSize";
        public const string BgSmaller = "RestoreBgSmaller", BgLarger = "RestoreBgLarger";
        public const string BgUndo = "RestoreBgUndo", BgRedo = "RestoreBgRedo", BgExport = "RestoreBgExport", BgBack = "RestoreBgBack";
    }

    private RestoreBackgroundCanvas _bgCanvas = null!;
    private Button _bgRemove = null!, _bgOpen = null!, _bgUndo = null!, _bgRedo = null!, _bgExport = null!, _bgBack = null!;
    private Button _bgSmaller = null!, _bgLarger = null!;
    private CheckBox _bgOriginal = null!;
    private RadioButton _bgKeep = null!, _bgErase = null!;
    private RestoreStatusRegion _bgHint = null!, _bgSize = null!;
    private WrapPanel _bgTools = null!;
    internal Func<Task<string?>>? PickBackgroundFolder { get; set; }

    private void AddBackgroundTools(WrapPanel tools)
    {
        _bgRemove = Action(Names.BgRemove, "restore.bg.remove", "picture", LeafButtonKind.Secondary, async () =>
        {
            Focus(); // The trigger disables itself while the job runs. Keep Esc routed through this page.
            if (!await _vm.RemoveBackground() || !IsFocused) return;
            if (_bgCanvas.IsVisible) _bgCanvas.Focus(NavigationMethod.Tab);
            else _bgRemove.Focus(NavigationMethod.Tab);
        });
        _bgOpen = BgButton(Names.BgOpen, "open", 24);
        _bgOpen.Click += async (_, _) =>
        {
            if (await _vm.OpenBackgroundEdit()) _bgCanvas.Focus(NavigationMethod.Tab);
        };
        _bgRemove.TabIndex = 23;
        _bgHint = new RestoreStatusRegion { Name = Names.BgHint, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetLiveSetting(_bgHint, AutomationLiveSetting.Polite);
        tools.Children.Add(_bgRemove);
        tools.Children.Add(_bgOpen);
        tools.Children.Add(_bgHint);
    }

    private Control CreateBackgroundToolbar()
    {
        _bgKeep = Brush(Names.BgKeep, "keep", true, 25);
        _bgErase = Brush(Names.BgErase, "erase", false, 26);
        _bgSmaller = BgButton(Names.BgSmaller, "smaller", 27, () => _bgCanvas.ChangeRadius(-4), "−");
        _bgLarger = BgButton(Names.BgLarger, "larger", 28, () => _bgCanvas.ChangeRadius(4), "+");
        _bgSize = new RestoreStatusRegion { Name = Names.BgSize, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetLiveSetting(_bgSize, AutomationLiveSetting.Polite);
        _bgUndo = BgButton(Names.BgUndo, "undo", 31, () => _bgCanvas.Undo(false));
        _bgRedo = BgButton(Names.BgRedo, "redo", 32, () => _bgCanvas.Undo(true));
        _bgOriginal = new CheckBox { Name = Names.BgOriginal, Content = _t("restore.bg.original"), TabIndex = 33 };
        AutomationProperties.SetName(_bgOriginal, _t("restore.bg.original"));
        _bgOriginal.IsCheckedChanged += (_, _) =>
        {
            _bgCanvas.ShowOriginal = _bgOriginal.IsChecked == true;
            RefreshBackgroundBrush();
        };
        _bgExport = BgButton(Names.BgExport, "export", 34);
        _bgExport.Click += async (_, _) => await ExportBackground();
        _bgBack = BgButton(Names.BgBack, "back", 35, () =>
        {
            _vm.CloseBackgroundEdit();
            _bgOpen.Focus(NavigationMethod.Tab);
        });
        _bgTools = new WrapPanel { Name = Names.BgTools, ItemSpacing = 6, LineSpacing = 4,
            Children = { _bgKeep, _bgErase, _bgSmaller, _bgSize, _bgLarger, _bgUndo, _bgRedo, _bgOriginal, _bgExport, _bgBack } };
        return _bgTools;
    }

    private Button BgButton(string name, string key, int tabIndex, Action? click = null, string? content = null)
    {
        string label = _t("restore.bg." + key);
        var button = new Button { Name = name, Content = content ?? label, TabIndex = tabIndex };
        AutomationProperties.SetName(button, label);
        if (content is not null) ToolTip.SetTip(button, label);
        if (click is not null) button.Click += (_, _) => click();
        return button;
    }

    private RadioButton Brush(string name, string key, bool keep, int tabIndex)
    {
        var button = new RadioButton { Name = name, Content = _t("restore.bg." + key), IsChecked = keep,
            GroupName = "RestoreBackgroundBrush", TabIndex = tabIndex };
        AutomationProperties.SetName(button, _t("restore.bg." + key));
        button.IsCheckedChanged += (_, _) =>
        {
            if (button.IsChecked != true) return;
            _bgCanvas.FinishStroke();
            _bgCanvas.Keep = keep;
        };
        return button;
    }

    private Control CreateBackgroundCanvas()
    {
        _bgCanvas = new RestoreBackgroundCanvas(_t) { Name = Names.BgCanvas, TabIndex = 41 };
        _bgCanvas.BrushChanged += RefreshBackgroundBrush;
        return _bgCanvas;
    }

    private void RefreshBackground()
    {
        bool available = _vm.BackgroundService is not null;
        bool show = _vm.BackgroundVisible && _vm.HasBackgroundEdit;
        _bgRemove.IsVisible = available;
        _bgRemove.IsEnabled = !_vm.Busy && _vm.BackgroundModelReady == true && _vm.SelectedSource is not null;
        _bgOpen.IsVisible = available && !show && _vm.HasBackgroundEdit;
        _bgOpen.IsEnabled = !_vm.Busy;
        string hint = _vm.BackgroundModelReady switch
        {
            false => _t("restore.err.BG_MODEL_MISSING"),
            null => _t("restore.bg.checking"),
            _ => "",
        };
        _bgHint.IsVisible = available && hint.Length > 0;
        _bgHint.Show(available ? hint : "", false);
        AutomationProperties.SetHelpText(_bgRemove, hint);
        _bgCanvas.IsVisible = _bgTools.IsVisible = show;
        if (!ReferenceEquals(_bgCanvas.Edit, show ? _vm.BackgroundEdit : null))
        {
            _bgCanvas.Show(show ? _vm.BackgroundEdit : null);
            _bgOriginal.IsChecked = false;
        }
        if (show)
        {
            _editor.IsVisible = _result.IsVisible = _compare.IsVisible = _regionEditor.IsVisible = false;
            _centreHint.IsVisible = _hint.IsVisible = false;
        }
        RefreshBackgroundBrush();
    }

    private void RefreshBackgroundBrush()
    {
        bool ready = _bgCanvas.IsVisible && !_vm.Busy;
        _bgCanvas.Editable = ready;
        if (!ready) _bgCanvas.FinishStroke();
        bool paint = ready && !_bgCanvas.ShowOriginal;
        _bgKeep.IsEnabled = _bgErase.IsEnabled = paint;
        _bgSmaller.IsEnabled = paint && _bgCanvas.Radius > 1;
        _bgLarger.IsEnabled = paint && _bgCanvas.Radius < 128;
        bool settled = !_bgCanvas.BrushActive;
        _bgUndo.IsEnabled = paint && settled && _bgCanvas.Edit?.Mask.CanUndo == true;
        _bgRedo.IsEnabled = paint && settled && _bgCanvas.Edit?.Mask.CanRedo == true;
        _bgExport.IsEnabled = ready && settled;
        _bgOriginal.IsEnabled = _bgBack.IsEnabled = ready;
        _bgSize.Show(string.Format(CultureInfo.InvariantCulture, _t("restore.bg.size"), _bgCanvas.Radius), false);
        _bgCanvas.InvalidateVisual();
    }

    private bool BackgroundKey(KeyEventArgs e)
    {
        if (!_bgCanvas.IsVisible || _vm.Busy) return false;
        if (e.Key is Key.OemOpenBrackets or Key.OemCloseBrackets)
            _bgCanvas.ChangeRadius(e.Key == Key.OemOpenBrackets ? -4 : 4);
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key is Key.Z or Key.Y)
            _bgCanvas.Undo(e.Key == Key.Y || e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        else return false;
        return true;
    }

    private async Task ExportBackground()
    {
        var current = ViewContinuation.Capture(this, () => (_vm.SelectedSource, _vm.SelectedDoc, _vm.View));
        string? folder;
        if (PickBackgroundFolder is { } pick) folder = await pick();
        else if (Storage is { } storage)
        {
            var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
                { Title = _t("restore.pick.folder"), AllowMultiple = false });
            folder = folders.Select(f => f.TryGetLocalPath()).OfType<string>().FirstOrDefault();
        }
        else return;
        if (folder is not null && current())
        {
            Focus();
            await _vm.ExportBackground(folder);
            if (current() && _bgExport.IsVisible) _bgExport.Focus(NavigationMethod.Tab);
        }
    }
}
