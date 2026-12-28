using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.Edit;

/// <summary>Trusted roots over ③; mutations are delegated to the view model.</summary>
public sealed class TrustRootsPanel : UserControl
{
    public static class Names
    {
        public const string Panel = "TrustPanel", Title = "TrustTitle", Note = "TrustNote";
        public const string List = "TrustList", Windows = "TrustWindows", Status = "TrustStatus";
        public const string Import = "TrustImport", Remove = "TrustRemove", Close = "TrustClose";
        /// <summary>S4.10 R2: the Leaf frame's close icon (the text button <see cref="Close"/> stays).</summary>
        public const string CloseIcon = "TrustCloseIcon";
        public const string Confirm = "TrustConfirm", ConfirmYes = "TrustConfirmYes", ConfirmNo = "TrustConfirmNo";
    }

    private readonly PdfToolsViewModel _vm;
    private readonly Func<string, string> _t;
    private readonly TextBlock _note, _status;
    private readonly ListBox _list;
    private readonly CheckBox _windows;
    private readonly StackPanel _confirm;
    private readonly Button _remove;
    private Task _pending = Task.CompletedTask;
    private bool _syncing;

    public TrustRootsPanel(PdfToolsViewModel vm, Func<string, string> text)
    {
        _vm = vm; _t = text;
        Name = Names.Panel; IsVisible = false; Width = 560; MaxHeight = 680;
        HorizontalAlignment = HorizontalAlignment.Center; VerticalAlignment = VerticalAlignment.Center;
        _note = new TextBlock { Name = Names.Note, TextWrapping = TextWrapping.Wrap };
        _status = new TextBlock { Name = Names.Status, TextWrapping = TextWrapping.Wrap };
        _list = new ListBox { Name = Names.List, Height = 180,
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<TrustRootRow>((row, _) =>
                new TextBlock { Text = row is null ? "" :
                    $"{row.Name}  {row.NotAfter}  {_t(row.IsCa ? "trust.yes" : "trust.no")}  {row.Sha256}",
                    TextWrapping = TextWrapping.Wrap }) };
        AutomationProperties.SetName(_list, _t("trust.title"));
        _windows = new CheckBox { Name = Names.Windows, Content = _t("trust.windows") };
        _confirm = new StackPanel { Name = Names.Confirm, Spacing = 5, IsVisible = false };
        _remove = Button(Names.Remove, "trust.remove", () => _confirm.IsVisible = _list.SelectedItem is TrustRootRow);
        _confirm.Children.Add(new TextBlock { Text = _t("trust.remove_ask"), TextWrapping = TextWrapping.Wrap });
        _confirm.Children.Add(Row(Button(Names.ConfirmYes, "trust.yes", () => Fire(Remove)),
            Button(Names.ConfirmNo, "trust.no", () => _confirm.IsVisible = false)));
        var content = new StackPanel { Spacing = 7, Margin = new Thickness(0, 0, 0, 4) };
        content.Children.Add(_note);
        content.Children.Add(new TextBlock { Text = string.Join("  ", new[] { "name", "until", "ca", "sha" }.Select(k => _t("trust.col." + k))), TextWrapping = TextWrapping.Wrap });
        content.Children.Add(_list); content.Children.Add(_windows); content.Children.Add(_status);
        content.Children.Add(Row(Button(Names.Import, "trust.import", () => Fire(ChooseFile)), _remove,
            Button(Names.Close, "sign.close", Close)));
        content.Children.Add(_confirm);
        // S4.10 R2 (D119 A): the Leaf floating-panel frame; the title moves into its title bar
        Frame = new LeafFrame(content, new TextBlock { Name = Names.Title, Text = _t("trust.title") }, Close, Names.CloseIcon, _t("sign.close"));
        this[!ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("NcText");
        Content = Frame;
        _windows.IsCheckedChanged += (_, _) =>
        {
            if (_syncing) return;
            _vm.UseWindowsRoots = _windows.IsChecked == true;
            Fire(Load);
        };
        _list.SelectionChanged += (_, _) => _remove.IsEnabled = _list.SelectedItem is TrustRootRow;
        _remove.IsEnabled = false;
    }

    public PdfToolsViewModel ViewModel => _vm;
    /// <summary>S4.10 R2: the Leaf frame (title bar, close icon, fade in).</summary>
    public LeafFrame Frame { get; }
    public Task Pending => _pending;
    public Task Open()
    {
        if (!IsVisible) Frame.PlayOpen();
        IsVisible = true; _confirm.IsVisible = false;
        _note.Text = _vm.TrustFolderNote;
        _syncing = true;
        try { _windows.IsChecked = _vm.UseWindowsRoots; }
        finally { _syncing = false; }
        return _pending = Load();
    }
    public void Close() { _confirm.IsVisible = false; IsVisible = false; }
    public Task ImportFile(string path) => _pending = Import(path);

    private async Task Load()
    {
        bool ok = await _vm.LoadTrust();
        if (ok) _list.ItemsSource = _vm.TrustRows;
        _status.Text = ok ? _vm.TrustStatus : _vm.Status;
    }
    private async Task Import(string path)
    {
        bool ok = await _vm.ImportRoot(path);
        if (ok) _list.ItemsSource = _vm.TrustRows;
        _status.Text = ok ? _vm.TrustStatus : _vm.Status;
    }
    private async Task Remove()
    {
        var row = _list.SelectedItem as TrustRootRow;
        _confirm.IsVisible = false;
        if (row is null) return;
        bool ok = await _vm.RemoveRoot(row);
        if (ok) _list.ItemsSource = _vm.TrustRows;
        _status.Text = ok ? _vm.TrustStatus : _vm.Status;
    }
    private async Task ChooseFile()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var current = ViewContinuation.Capture(this);
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = _t("trust.import_title"),
            AllowMultiple = false, FileTypeFilter = [new FilePickerFileType(_t("trust.files")) { Patterns = ["*.cer", "*.crt", "*.pem", "*.der"] }] });
        if (current() && files.FirstOrDefault()?.TryGetLocalPath() is { } path) await ImportFile(path);
    }
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _vm.PropertyChanged += OnVmChanged;
    }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _vm.PropertyChanged -= OnVmChanged;
        base.OnDetachedFromVisualTree(e);
    }
    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PdfToolsViewModel.TrustStatus)) _status.Text = _vm.TrustStatus;
        if (e.PropertyName == nameof(PdfToolsViewModel.Status) && _vm.TrustStatus.Length == 0) _status.Text = _vm.Status;
    }
    private void Fire(Func<Task> action) => _pending = action();
    private Button Button(string name, string key, Action action)
    {
        var button = new Button { Name = name, Content = _t(key) };
        button.Click += (_, _) => action();
        return button;
    }
    private static StackPanel Row(params Control[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var child in children) row.Children.Add(child);
        return row;
    }
}
