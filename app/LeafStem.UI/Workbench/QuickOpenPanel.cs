using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Shell.UI.Design;

namespace LeafStem.UI.Workbench;

/// <summary>S6.61: 快速開檔 (Ctrl+P): a part of a name finds files of the open folder. The folder is read beside the interface, once
/// for each time the panel opens, not for each letter.</summary>
internal sealed class QuickOpenPanel : Border
{
    public const string PanelName = "WorkbenchQuick", BoxName = "WorkbenchQuickBox", ListName = "WorkbenchQuickList", NoteName = "WorkbenchQuickNote";
    private readonly WorkbenchViewModel _vm;
    private readonly TextBox _box;
    private readonly ListBox _list;
    private readonly TextBlock _note;
    private FileIndex? _index;
    private CancellationTokenSource? _reading, _finding;
    private IInputElement? _before;
    private string? _listed;          // the list is the answer to these words
    private string? _entered;          // Enter came before the answer to these words

    public QuickOpenPanel(WorkbenchViewModel vm)
    {
        _vm = vm;
        Name = PanelName;
        IsVisible = false;
        (HorizontalAlignment, VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Top);
        Margin = new Thickness(16, 8);
        MaxWidth = 720;
        MinWidth = 300;
        Padding = new Thickness(12);
        CornerRadius = new CornerRadius(LeafMetrics.ButtonRadius);
        BorderThickness = new Thickness(1);
        BoxShadow = BoxShadows.Parse("0 6 24 0 #50000000");
        this[!BackgroundProperty] = Leaf.Res("Card");
        this[!BorderBrushProperty] = Leaf.Res("Border");
        AutomationProperties.SetName(this, vm.T("workbench.quick"));
        _box = new TextBox { Name = BoxName, PlaceholderText = vm.T("workbench.quick.hint"), MaxLength = 400 };
        AutomationProperties.SetName(_box, vm.T("workbench.quick.hint"));
        _list = new ListBox { Name = ListName, MaxHeight = 420, Background = Brushes.Transparent, ItemTemplate = new FuncDataTemplate<string>((path, _) => Row(path), false) };
        AutomationProperties.SetName(_list, vm.T("workbench.quick"));
        _note = new TextBlock { Name = NoteName, TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
        _note[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        AutomationProperties.SetLiveSetting(_note, AutomationLiveSetting.Polite);
        Child = new StackPanel { Spacing = 8, Children = { _box, _list, _note } };
        _box.TextChanged += (_, _) => _ = Find();
        _list.Tapped += (_, e) => { if ((e.Source as Control)?.DataContext is string path) Choose(path); };
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
    }

    internal bool Busy { get; private set; }
    /// <summary>A file was chosen and has been read.</summary>
    public event Action? Opened;

    private Control? Row(string? path)
    {
        if (path is null) return null;
        string root = _vm.Root ?? "", folder = Path.GetRelativePath(root.Length > 0 ? root : path, Path.GetDirectoryName(path) ?? path);
        var name = new TextBlock { Text = Path.GetFileName(path), TextTrimming = TextTrimming.CharacterEllipsis };
        var where = new TextBlock
        {
            Text = folder == "." ? "" : folder, TextTrimming = TextTrimming.PrefixCharacterEllipsis, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small),
            FlowDirection = FlowDirection.LeftToRight, VerticalAlignment = VerticalAlignment.Center,
        };
        where[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        var row = new DockPanel { HorizontalSpacing = 12, Children = { name, where } };
        AutomationProperties.SetName(row, name.Text + (where.Text.Length > 0 ? ", " + where.Text : ""));
        return row;
    }

    public void Open()
    {
        if (_vm.Root is not { } root) return;
        if (!IsVisible) _before = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        IsVisible = true;
        _box.Text = "";
        _box.Focus();
        if (_index?.Root != root) _index = null;
        _ = ReadFolder(root);
    }

    public void Close(bool back = true)
    {
        if (!IsVisible) return;
        IsVisible = false;
        _reading?.Cancel();
        _finding?.Cancel();
        _entered = null;
        if (back) _before?.Focus();
        _before = null;
    }

    private async Task ReadFolder(string root)
    {
        _reading?.Cancel();
        var mine = _reading = new CancellationTokenSource();
        bool all = _vm.ShowAll;
        Busy = true;
        _ = Find();          // with what was read the last time
        try
        {
            var index = await Task.Run(() => FileIndex.Build(root, all, mine.Token), mine.Token);
            if (mine.IsCancellationRequested || !IsVisible) return;
            _index = index;
            await Find();
        }
        catch (OperationCanceledException) { }
        finally { if (ReferenceEquals(mine, _reading)) Busy = false; }
    }

    private async Task Find()
    {
        _finding?.Cancel();
        _listed = null;
        var mine = _finding = new CancellationTokenSource();
        if (_index is not { } index)
        {
            _list.ItemsSource = null;
            _note.Text = _vm.T("workbench.quick.reading");
            return;
        }
        string words = _box.Text ?? "";
        var opened = _vm.OpenedFiles.ToList();
        try
        {
            var found = await Task.Run(() => index.Find(words, opened, cancel: mine.Token), mine.Token);
            if (mine.IsCancellationRequested) return;
            _list.ItemsSource = found;
            _list.SelectedIndex = found.Count > 0 ? 0 : -1;
            _listed = words;
            if (_entered == words && _list.SelectedItem is string first)
            {
                Choose(first);
                return;
            }
            _entered = null;
            var notes = new List<string>();
            if (found.Count == 0) notes.Add(_vm.T("workbench.quick.none"));
            if (index.Cut) notes.Add(string.Format(CultureInfo.CurrentCulture, _vm.T("workbench.quick.cut"), FileIndex.Limit.ToString("N0", CultureInfo.CurrentCulture)));
            if (index.Unreadable > 0) notes.Add(string.Format(CultureInfo.CurrentCulture, _vm.T("workbench.quick.unreadable"), index.Unreadable));
            _note.Text = string.Join("  ", notes);
            _note.IsVisible = notes.Count > 0;
        }
        catch (OperationCanceledException) { }
    }

    private async void Choose(string path)
    {
        Close(back: false);
        await _vm.OpenFile(path);          // says itself what goes wrong
        Opened?.Invoke();
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Enter when _listed != (_box.Text ?? ""): _entered = _box.Text ?? ""; break;
            case Key.Enter when _list.SelectedItem is string path: Choose(path); break;
            case Key.Down or Key.Up when _list.ItemCount > 0:
                _list.SelectedIndex = Math.Clamp(_list.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, _list.ItemCount - 1);
                _list.ScrollIntoView(_list.SelectedIndex);
                break;
            default: return;
        }
        e.Handled = true;
    }
}
