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

/// <summary>Read only signature details from the view model.</summary>
public sealed class SignatureListPanel : UserControl
{
    public static class Names
    {
        public const string Panel = "SignaturesPanel", Title = "SignaturesTitle", Note = "SignaturesNote";
        public const string Source = "SignaturesSource", ChoosePdf = "SignaturesChoosePdf", Summary = "SignaturesSummary";
        public const string List = "SignaturesList", Detail = "SignaturesDetail", Trust = "SignaturesTrust";
        public const string Close = "SignaturesClose", Status = "SignaturesStatus";
        /// <summary>S4.10 R2: the Leaf frame's close icon (the text button <see cref="Close"/> stays).</summary>
        public const string CloseIcon = "SignaturesCloseIcon";
    }

    private readonly PdfToolsViewModel _vm;
    private readonly Func<string, string> _t;
    private readonly TextBlock _source, _summary, _none, _detail, _status;
    private readonly ListBox _list;
    private long _loadRevision;
    private Task _pending = Task.CompletedTask;

    public SignatureListPanel(PdfToolsViewModel vm, Func<string, string> text)
    {
        _vm = vm; _t = text;
        Name = Names.Panel; IsVisible = false; Width = 560; MaxHeight = 680;
        HorizontalAlignment = HorizontalAlignment.Center; VerticalAlignment = VerticalAlignment.Center;
        _source = new TextBlock { Name = Names.Source, TextWrapping = TextWrapping.Wrap };
        _summary = new TextBlock { Name = Names.Summary, TextWrapping = TextWrapping.Wrap };
        _none = new TextBlock { Text = _t("sigs.none") };
        _detail = new TextBlock { Name = Names.Detail, TextWrapping = TextWrapping.Wrap };
        _status = new TextBlock { Name = Names.Status, TextWrapping = TextWrapping.Wrap };
        _list = new ListBox { Name = Names.List, Height = 180,
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<SignatureRow>((row, _) =>
                new TextBlock { Text = row is null ? "" :
                    $"{row.Number}  {row.Field}  {row.Signer}  {row.Time}  {row.Integrity}  {row.Trust}  {row.Revocation}  {row.Timestamp}",
                    TextWrapping = TextWrapping.Wrap }) };
        AutomationProperties.SetName(_list, _t("sigs.title"));
        _list.SelectionChanged += (_, _) => _detail.Text = string.Join(Environment.NewLine, _vm.SignatureDetail(_list.SelectedIndex));
        var content = new StackPanel { Spacing = 7, Margin = new Thickness(0, 0, 0, 4) };
        content.Children.Add(new TextBlock { Name = Names.Note, Text = _vm.OfflineNote, TextWrapping = TextWrapping.Wrap });
        content.Children.Add(Row(_source, Button(Names.ChoosePdf, "sign.pick_pdf", () => Fire(ChoosePdf))));
        content.Children.Add(_summary);
        content.Children.Add(new TextBlock { Text = string.Join("  ", new[] { "number", "field", "signer", "time", "integrity", "trust", "revocation", "timestamp" }
            .Select(key => _t("sigs.col." + key))), TextWrapping = TextWrapping.Wrap });
        content.Children.Add(_list); content.Children.Add(_none);
        content.Children.Add(_detail);
        content.Children.Add(Row(Button(Names.Trust, "sigs.trust", RaiseTrust), Button(Names.Close, "sign.close", Close)));
        content.Children.Add(_status);
        // S4.10 R2 (D119 A): the Leaf floating-panel frame; the title moves into its title bar
        Frame = new LeafFrame(content, new TextBlock { Name = Names.Title, Text = _t("sigs.title") }, Close, Names.CloseIcon, _t("sign.close"));
        this[!ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("NcText");
        Content = Frame;
        UpdateRows();
    }

    public PdfToolsViewModel ViewModel => _vm;
    /// <summary>S4.10 R2: the Leaf frame (title bar, close icon, fade in).</summary>
    public LeafFrame Frame { get; }
    public Task Pending => _pending;
    public event EventHandler? TrustRequested;

    public Task Open(string? pdf)
    {
        if (!IsVisible) Frame.PlayOpen();
        IsVisible = true;
        if (pdf is null)
        {
            _source.Text = _t("sign.pick"); _summary.Text = ""; _list.ItemsSource = null;
            _detail.Text = ""; UpdateRows();
            return _pending = Task.CompletedTask;
        }
        return SetPdf(pdf);
    }

    public void Close() => IsVisible = false;

    public Task SetPdf(string pdf)
    {
        _pending = Load(pdf);
        return _pending;
    }

    private async Task Load(string pdf)
    {
        _loadRevision++;
        var current = ViewContinuation.Capture(this, () => (_loadRevision, _vm.Document.Revision));
        _source.Text = _t("sign.pdf") + " " + Path.GetFileName(pdf);
        await _vm.LoadSignatures(pdf);
        if (!current()) return;
        _list.ItemsSource = _vm.SignatureRows;
        _summary.Text = _vm.SignaturesSummary;
        _detail.Text = "";
        _status.Text = _vm.Status;
        UpdateRows();
    }

    private void UpdateRows() => _none.IsVisible = _list.ItemCount == 0;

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
        if (e.PropertyName == nameof(PdfToolsViewModel.Status)) _status.Text = _vm.Status;
    }

    private async Task ChoosePdf()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var current = ViewContinuation.Capture(this, () => (_loadRevision, _vm.Document.Revision));
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = _t("sign.pick_pdf"),
            AllowMultiple = false, FileTypeFilter = [new FilePickerFileType("PDF") { Patterns = ["*.pdf"] }] });
        if (current() && files.FirstOrDefault()?.TryGetLocalPath() is { } pdf) await SetPdf(pdf);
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
    private void RaiseTrust() => TrustRequested?.Invoke(this, EventArgs.Empty);
}
