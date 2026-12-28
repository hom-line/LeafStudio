using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.Edit;

/// <summary>Signing form over ③; all certificate and PDF work belongs to the view model.</summary>
public sealed class SignPanel : UserControl
{
    public static class Names
    {
        public const string Panel = "SignPanel", Title = "SignTitle", Scope = "SignScope", Note = "SignNote";
        public const string Source = "SignSource", ChoosePdf = "SignChoosePdf";
        public const string FromPfx = "SignFromPfx", FromStore = "SignFromStore";
        public const string PfxPath = "SignPfxPath", BrowsePfx = "SignBrowsePfx", Password = "SignPassword", Check = "SignCheck";
        public const string StoreLoad = "SignStoreLoad", StoreList = "SignStoreList", CertInfo = "SignCertInfo";
        public const string Reason = "SignReason", Location = "SignLocation";
        public const string Invisible = "SignInvisible", Box = "SignBox", Page = "SignPage", Corner = "SignCorner";
        public const string OutputFolder = "SignOutputFolder", OutputName = "SignOutputName", BrowseFolder = "SignBrowseFolder";
        public const string Sign = "SignGo", Cancel = "SignCancel", Close = "SignClose";
        /// <summary>S4.10 R2: the Leaf frame's close icon (the text button <see cref="Close"/> stays).</summary>
        public const string CloseIcon = "SignCloseIcon";
        public const string Status = "SignStatus", Result = "SignResult";
    }

    private readonly PdfToolsViewModel _vm;
    private readonly Func<string, string> _t;
    private readonly TextBlock _source, _certInfo, _status, _result;
    private readonly TextBox _pfxPath, _password, _reason, _location, _folder, _name;
    private readonly RadioButton _fromPfx, _fromStore, _invisible, _box;
    private readonly ListBox _storeList;
    private readonly NumericUpDown _page;
    private readonly ComboBox _corner;
    private readonly Button _sign, _cancel, _check, _storeLoad;
    private Task _pending = Task.CompletedTask;

    public SignPanel(PdfToolsViewModel vm, Func<string, string> text)
    {
        _vm = vm; _t = text;
        Name = Names.Panel;
        IsVisible = false;
        Width = 560; MaxHeight = 680;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        _source = new TextBlock { Name = Names.Source, TextWrapping = TextWrapping.Wrap };
        _certInfo = new TextBlock { Name = Names.CertInfo, TextWrapping = TextWrapping.Wrap };
        _status = new TextBlock { Name = Names.Status, TextWrapping = TextWrapping.Wrap };
        _result = new TextBlock { Name = Names.Result, TextWrapping = TextWrapping.Wrap };
        _fromPfx = new RadioButton { Name = Names.FromPfx, Content = _t("sign.source.pfx"), GroupName = "SignCertificateSource", IsChecked = true };
        _fromStore = new RadioButton { Name = Names.FromStore, Content = _t("sign.source.store"), GroupName = "SignCertificateSource" };
        _pfxPath = new TextBox { Name = Names.PfxPath, IsReadOnly = true, Width = 375 };
        _password = new TextBox { Name = Names.Password, PasswordChar = '●', RevealPassword = false };
        _password.CopyingToClipboard += (_, e) => e.Handled = true;
        _password.CuttingToClipboard += (_, e) => e.Handled = true;
        _reason = new TextBox { Name = Names.Reason };
        _location = new TextBox { Name = Names.Location };
        _invisible = new RadioButton { Name = Names.Invisible, Content = _t("sign.look.invisible"), GroupName = "SignAppearance", IsChecked = true };
        _box = new RadioButton { Name = Names.Box, Content = _t("sign.look.box"), GroupName = "SignAppearance" };
        _page = new NumericUpDown { Name = Names.Page, Minimum = 1, Maximum = 9999, Value = 1, Increment = 1, FormatString = "0", Width = 90 };
        _corner = new ComboBox { Name = Names.Corner, ItemsSource = Signing.Corners, SelectedIndex = 0,
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((corner, _) =>
                new TextBlock { Text = corner is null ? "" : _t("sign.corner." + corner) }) };
        _folder = new TextBox { Name = Names.OutputFolder, Width = 375 };
        _name = new TextBox { Name = Names.OutputName };
        _storeList = new ListBox { Name = Names.StoreList, Height = 100,
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<CertRow>((row, _) =>
                new TextBlock { Text = row is null ? "" : _vm.CertSummary(row), TextWrapping = TextWrapping.Wrap }) };
        foreach (var (control, key) in new (Control, string)[]
        {
            (_pfxPath, "sign.pfx"), (_password, "sign.password"), (_storeList, "sign.store.choose"),
            (_reason, "sign.reason"), (_location, "sign.location"), (_page, "pdftools.text.page"),
            (_corner, "sign.appearance.corner"), (_folder, "pdftools.output_folder"), (_name, "pdftools.output_name"),
        })
            AutomationProperties.SetName(control, _t(key));
        _check = Button(Names.Check, "sign.check", () => Fire(CheckCertificate));
        _storeLoad = Button(Names.StoreLoad, "sign.store_load", () => Fire(LoadStore));
        _sign = Button(Names.Sign, "sign.go", () => Fire(Sign));
        _cancel = Button(Names.Cancel, "sign.cancel", _vm.Cancel);
        var content = new StackPanel { Spacing = 7, Margin = new Thickness(0, 0, 0, 4) };
        content.Children.Add(new TextBlock { Name = Names.Scope, Text = _t("sign.scope"), TextWrapping = TextWrapping.Wrap });
        content.Children.Add(new TextBlock { Name = Names.Note, Text = _t("sign.note"), TextWrapping = TextWrapping.Wrap });
        content.Children.Add(Row(_source, Button(Names.ChoosePdf, "sign.pick_pdf", () => Fire(ChoosePdf))));
        content.Children.Add(Label("sign.source")); content.Children.Add(Row(_fromPfx, _fromStore));
        content.Children.Add(Label("sign.pfx")); content.Children.Add(Row(_pfxPath, Button(Names.BrowsePfx, "sign.browse", () => Fire(BrowsePfx))));
        content.Children.Add(Label("sign.password")); content.Children.Add(_password);
        content.Children.Add(Row(_check, _storeLoad)); content.Children.Add(_storeList); content.Children.Add(_certInfo);
        content.Children.Add(Label("sign.reason")); content.Children.Add(_reason);
        content.Children.Add(Label("sign.location")); content.Children.Add(_location);
        content.Children.Add(Label("sign.look")); content.Children.Add(Row(_invisible, _box, _page, new TextBlock { Text = _t("sign.look.page_of") }, _corner));
        content.Children.Add(Label("sign.output")); content.Children.Add(Row(_folder, Button(Names.BrowseFolder, "sign.folder", () => Fire(BrowseFolder))));
        content.Children.Add(_name);
        content.Children.Add(Row(_sign, _cancel, Button(Names.Close, "sign.close", Close)));
        content.Children.Add(_status); content.Children.Add(_result);
        // S4.10 R2 (D119 A): the Leaf floating-panel frame; the title moves into its title bar
        Frame = new LeafFrame(content, new TextBlock { Name = Names.Title, Text = _t("sign.title") }, Close, Names.CloseIcon, _t("sign.close"));
        this[!ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("NcText");
        Content = Frame;
        _fromPfx.IsCheckedChanged += (_, _) => UpdateButtons();
        _fromStore.IsCheckedChanged += (_, _) => UpdateButtons();
        _box.IsCheckedChanged += (_, _) => UpdateButtons();
        _storeList.SelectionChanged += (_, _) =>
        {
            _certInfo.Text = _storeList.SelectedItem is CertRow row ? _vm.CertSummary(row) : "";
            UpdateButtons();
        };
        _pfxPath.TextChanged += (_, _) => UpdateButtons();
        UpdateSource(); UpdateButtons();
    }

    public PdfToolsViewModel ViewModel => _vm;
    /// <summary>S4.10 R2: the Leaf frame (title bar, close icon, fade in).</summary>
    public LeafFrame Frame { get; }
    public Task Pending => _pending;

    public Task Open(string? pdf)
    {
        if (!IsVisible) Frame.PlayOpen();
        IsVisible = true; _password.Text = ""; _result.Text = ""; _certInfo.Text = "";
        if (pdf is null) { _vm.SignSource = null; UpdateSource(); _folder.Text = ""; _name.Text = ""; }
        else SetPdf(pdf);
        UpdateButtons();
        return _pending = Task.CompletedTask;
    }

    public void Close()
    {
        if (IsVisible && _vm.Busy) _vm.Cancel();
        _password.Text = "";
        IsVisible = false;
    }

    public void SetPdf(string pdf)
    {
        _vm.SignSource = pdf; UpdateSource();
        _folder.Text = Path.GetDirectoryName(Path.GetFullPath(pdf));
        _name.Text = Path.GetFileName(_vm.DefaultSignOutput(pdf));
        _page.Maximum = 9999; _page.Value = 1;
        UpdateButtons();
    }

    public void SetPfx(string path)
    {
        _pfxPath.Text = path; _password.Text = ""; _certInfo.Text = "";
        UpdateButtons();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _vm.PropertyChanged += OnVmChanged;
        UpdateButtons();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _vm.PropertyChanged -= OnVmChanged;
        _password.Text = "";
        base.OnDetachedFromVisualTree(e);
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PdfToolsViewModel.Status)) _status.Text = _vm.Status;
        if (e.PropertyName == nameof(PdfToolsViewModel.Busy)) UpdateButtons();
    }

    private void UpdateSource() => _source.Text = _t("sign.pdf") + " " +
        (_vm.SignSource is { } pdf ? Path.GetFileName(pdf) : _t("sign.pick"));

    private void UpdateButtons()
    {
        bool pfx = _fromPfx.IsChecked == true;
        _pfxPath.IsEnabled = pfx; _password.IsEnabled = pfx;
        _check.IsEnabled = pfx && !_vm.Busy && !string.IsNullOrWhiteSpace(_pfxPath.Text);
        _storeLoad.IsEnabled = !pfx && !_vm.Busy; _storeList.IsEnabled = !pfx && !_vm.Busy;
        _page.IsEnabled = _corner.IsEnabled = _box.IsChecked == true && !_vm.Busy;
        _sign.IsEnabled = _vm.SignSource is not null && !_vm.Busy;
        _cancel.IsEnabled = _vm.Busy;
    }

    private async Task CheckCertificate()
    {
        var current = CaptureSource();
        string password = _password.Text ?? ""; _password.Text = "";
        await _vm.CheckCertificate(SignSigner.Pfx(_pfxPath.Text ?? "", password));
        if (current()) _certInfo.Text = _vm.Status;
    }

    private async Task LoadStore()
    {
        if (_fromStore.IsChecked != true) return;
        var current = CaptureSource();
        await _vm.LoadStoreCertificates();
        if (!current()) return;
        _storeList.ItemsSource = _vm.Certificates;
        _certInfo.Text = _vm.Status;
    }

    private async Task Sign()
    {
        string password = _password.Text ?? ""; _password.Text = "";
        SignSigner signer;
        if (_fromPfx.IsChecked == true) signer = SignSigner.Pfx(_pfxPath.Text ?? "", password);
        else if (_storeList.SelectedItem is CertRow cert) signer = SignSigner.Store(cert.Thumbprint);
        else { _certInfo.Text = string.Format(_t("sign.cert.count"), _vm.Certificates.Count); return; }
        string? corner = _invisible.IsChecked == true ? null : Signing.Corners.ElementAtOrDefault(_corner.SelectedIndex);
        var current = CaptureSource();
        string? folder = _folder.Text, name = _name.Text;
        var result = await _vm.SignPdf(signer, _reason.Text ?? "", _location.Text ?? "", corner,
            (int)(_page.Value ?? 1), Path.Combine(folder ?? "", name ?? ""));
        if (!current()) return;
        _result.Text = result.Ok ? string.Join(Environment.NewLine, result.Lines) : result.Message;
        if (result.Ok && _vm.SignSource is { } pdf && _folder.Text == folder && _name.Text == name)
            _name.Text = Path.GetFileName(_vm.DefaultSignOutput(pdf, folder));
    }

    private async Task ChoosePdf()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var current = CaptureSource();
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = _t("sign.pick_pdf"),
            AllowMultiple = false, FileTypeFilter = [new FilePickerFileType("PDF") { Patterns = ["*.pdf"] }] });
        if (current() && files.FirstOrDefault()?.TryGetLocalPath() is { } pdf) SetPdf(pdf);
    }

    private async Task BrowsePfx()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var current = CaptureSource();
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = _t("sign.browse"),
            AllowMultiple = false, FileTypeFilter = [new FilePickerFileType(_t("sign.source.pfx")) { Patterns = ["*.pfx", "*.p12"] }] });
        if (current() && files.FirstOrDefault()?.TryGetLocalPath() is { } path) SetPfx(path);
    }

    private async Task BrowseFolder()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var current = CaptureSource();
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = _t("sign.folder"), AllowMultiple = false });
        if (current() && folders.FirstOrDefault()?.TryGetLocalPath() is { } path) _folder.Text = path;
    }

    private Func<bool> CaptureSource() =>
        ViewContinuation.Capture(this, () => (_vm.DocumentPdf, _vm.SignSource, _vm.Document.Revision));

    private void Fire(Func<Task> action) => _pending = action();
    private TextBlock Label(string key) => new() { Text = _t(key) };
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
