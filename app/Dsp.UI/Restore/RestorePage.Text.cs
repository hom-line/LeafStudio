using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.Restore;

public sealed partial class RestorePage
{
    public static partial class Names
    {
        public const string ExtractText = "RestoreExtractText", RecognitionLanguage = "RestoreRecognitionLanguage";
        public const string Recognize = "RestoreRecognize", RecognizedText = "RestoreRecognizedText";
        public const string CopyText = "RestoreCopyText", SaveText = "RestoreSaveText", CloseText = "RestoreCloseText";
    }

    private LeafButton? _extractText, _recognizeText, _copyText, _saveText;
    private ComboBox? _recognitionLanguage;
    private TextBox? _recognizedText;
    private Border? _textPane;
    private TextBlock? _textLanguage;
    private Border? _recognitionBusyHost;
    private bool _textOpen, _syncingLanguage;

    private void AddExtractTool(Panel tools)
    {
        if (_vm.Ocr is null) return;
        _extractText = Action(Names.ExtractText, "restore.ocr.extract", "text", LeafButtonKind.Icon, () =>
        {
            _vm.CloseBackgroundEdit();
            _rail.Select(Names.RailText);
            if (_rail.ExpandedIndex != Names.RailText) _rail.Expand(Names.RailText);
            if (_vm.RecognizedText is not null) _textOpen = true;
            RefreshText();
            return Task.CompletedTask;
        });
        _extractText.TabIndex = 23;
        tools.Children.Add(_extractText);
    }

    private Control? CreateTextOptions()
    {
        if (_vm.Ocr is null) return null;
        _recognitionLanguage = new ComboBox
        {
            Name = Names.RecognitionLanguage, TabIndex = 65, Width = 202, VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(_recognitionLanguage, _t("restore.ocr.language"));
        foreach (var preset in RestoreViewModel.RecognitionPresets)
            _recognitionLanguage.Items.Add(new ComboBoxItem { Content = preset.Shown(English), Tag = preset.Label });
        _recognitionLanguage.SelectionChanged += (_, _) =>
        {
            if (!_syncingLanguage && _recognitionLanguage.SelectedItem is ComboBoxItem { Tag: string label })
                _vm.ChooseRecognitionPreset(label);
        };
        _recognizeText = TextAction(Names.Recognize, "recognize", 66, _vm.RecognizeText, LeafButtonKind.Primary);
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6,
            Children = { _recognitionLanguage, _recognizeText } };
    }

    private void AddTextPane(Grid preview, Grid body)
    {
        if (_vm.Ocr is null) return;
        _recognitionBusyHost = new Border();
        Grid.SetRow(_recognitionBusyHost, 5);
        Grid.SetColumnSpan(_recognitionBusyHost, 2);
        body.Children.Add(_recognitionBusyHost);

        _textLanguage = Leaf.Text("");
        _recognizedText = new TextBox
        {
            Name = Names.RecognizedText, TabIndex = 67, IsReadOnly = true, AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, VerticalContentAlignment = VerticalAlignment.Top,
        };
        AutomationProperties.SetName(_recognizedText, _t("restore.ocr.result"));
        ScrollViewer.SetVerticalScrollBarVisibility(_recognizedText, ScrollBarVisibility.Auto);
        _recognizedText.CopyingToClipboard += (_, e) => { if (!_vm.CanOutputText) e.Handled = true; };
        _copyText = TextAction(Names.CopyText, "copy", 68, CopyRecognizedText);
        _saveText = TextAction(Names.SaveText, "save", 69, PickTextFolder);
        var close = TextAction(Names.CloseText, "close", 70, () =>
        {
            CloseTextPane();
            return Task.CompletedTask;
        }, LeafButtonKind.Icon, "close");
        var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 6), Children = { close, _textLanguage } };
        DockPanel.SetDock(close, Dock.Right);
        var buttons = new WrapPanel { ItemSpacing = 4, LineSpacing = 4, Margin = new Thickness(0, 6, 0, 0),
            Children = { _copyText, _saveText } };
        var content = new DockPanel { Children = { heading, buttons, _recognizedText } };
        DockPanel.SetDock(heading, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        _textPane = new Border { Child = content, Width = 282, Padding = new Thickness(10), Margin = new Thickness(8, 0, 0, 0),
            CornerRadius = new CornerRadius(8), IsVisible = false };
        _textPane[!BackgroundProperty] = Leaf.Res("Bar");
        Grid.SetColumn(_textPane, 1);
        preview.Children.Add(_textPane);
    }

    private LeafButton TextAction(string name, string key, int index, Func<Task> run,
        LeafButtonKind kind = LeafButtonKind.Secondary, string? glyph = null)
    {
        var button = new LeafButton(kind, _t("restore.ocr." + key), glyph, Prefs, English) { Name = name, TabIndex = index };
        button.Click += async (_, _) => await run();
        return button;
    }

    private bool CloseTextPane()
    {
        if (!_textOpen) return false;
        _textOpen = false;
        RefreshText();
        _extractText?.Focus(NavigationMethod.Tab);
        return true;
    }

    private bool IsRecognitionFocused =>
        _recognitionLanguage?.IsKeyboardFocusWithin == true || _recognizeText?.IsKeyboardFocusWithin == true ||
        _textPane?.IsKeyboardFocusWithin == true || _rail.IsFocused && _rail.SelectedIndex == Names.RailText;

    private void FocusRecognitionTrigger()
    {
        if (!_vm.Busy && _rail.ExpandedIndex != Names.RailText)
        {
            _rail.Select(Names.RailText);
            _rail.Expand(Names.RailText);
        }
        if (_vm.CanRecognize && _recognizeText?.Focus(NavigationMethod.Tab) == true) return;
        if (_recognitionLanguage?.Focus(NavigationMethod.Tab) == true) return;
        if (_vm.RecognitionActive && _cancel.Focus(NavigationMethod.Tab)) return;
        _rail.Focus(NavigationMethod.Tab);
    }

    private void SyncRecognitionControls()
    {
        _recognitionLanguage!.IsEnabled = !_vm.Busy;
        if (!_vm.CanRecognize && _recognizeText!.IsFocused) FocusRecognitionTrigger();
        _recognizeText!.IsEnabled = _vm.CanRecognize;
    }

    private void RefreshText()
    {
        if (_textPane is null || _recognitionLanguage is null) return;
        var preset = _vm.RecognitionPreset;
        _syncingLanguage = true;
        _recognitionLanguage.SelectedItem = _recognitionLanguage.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, preset.Label));
        _syncingLanguage = false;
        SyncRecognitionControls();
        _copyText!.IsEnabled = _saveText!.IsEnabled = _vm.CanOutputText;
        _textPane.IsVisible = _textOpen && !_vm.BackgroundVisible;
        _textLanguage!.Text = preset.Shown(English);
        AutomationProperties.SetHelpText(_recognizedText!, _textLanguage.Text);
        string text = _textOpen ? _vm.RecognizedText?.Text ?? "" : "";
        if (_recognizedText!.Text != text) _recognizedText.Text = text;
    }

    private async Task CopyRecognizedText()
    {
        if (!_vm.CanOutputText || _vm.RecognizedText is not { } result) return;
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(result.Text);
            else _vm.ReportTextCopyFailure();
        }
        catch (Exception) { _vm.ReportTextCopyFailure(); }
    }

    private async Task PickTextFolder()
    {
        if (!_vm.CanOutputText || _vm.RecognizedText is not { } result || Storage is not { } storage) return;
        var current = ViewContinuation.Capture(this, () => (_vm.RecognizedText, _vm.SelectedDoc, _vm.View));
        IReadOnlyList<IStorageFolder> folders;
        try
        {
            folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = _t("restore.ocr.save"), AllowMultiple = false });
        }
        catch (Exception) { if (current()) _vm.ReportTextSaveFailure(); return; }
        using var picked = folders.FirstOrDefault();
        if (!current()) return;
        if (picked?.TryGetLocalPath() is { } path) await _vm.SaveRecognizedText(path, result);
        else if (picked is not null) _vm.ReportTextSaveFailure();
    }
}
