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

namespace DuplexScanPDF.Shell.UI.Collection;

/// <summary>S4.3c1 (S4_3C_WM_SIGN_SPEC 3.1, 4; C-D3 A): ①'s watermark settings, a panel floating over the page (not a
/// window), with a preview of the selected page. All logic is in <see cref="CollectionViewModel"/>
/// (<see cref="CollectionViewModel.Watermark"/>, <see cref="CollectionViewModel.SetWatermark"/>,
/// <see cref="CollectionViewModel.Preview"/>); the panel only shows the values being edited and calls it.
/// Contract (Claude, Shell.Tests T47-T48): the type, the constructor, the public members and <see cref="Names"/> are
/// fixed; the layout is Codex's (codex/s4.3c1-ui).</summary>
public sealed class WatermarkPanel : UserControl
{
    public static class Names
    {
        public const string Panel = "WatermarkPanel", Title = "WatermarkTitle";
        public const string CloseIcon = "WatermarkCloseIcon";
        public const string Source = "WatermarkSource";
        public const string ChooseImage = "WatermarkChooseImage", DefaultImage = "WatermarkDefaultImage";
        public const string Color = "WatermarkColor", Gray = "WatermarkGray";
        public const string Opacity = "WatermarkOpacity", Angle = "WatermarkAngle", Size = "WatermarkSize";
        public const string Preview = "WatermarkPreview", PreviewProblem = "WatermarkPreviewProblem";
        public const string Ok = "WatermarkOk", Cancel = "WatermarkCancel";
    }

    private readonly CollectionViewModel _vm;
    private readonly Func<string, string> _t;
    private readonly TextBlock _source, _problem;
    private readonly RadioButton _color, _gray;
    private readonly NumericUpDown _opacity, _angle, _size;
    private readonly Image _preview;
    private readonly Button _ok;
    private bool _loading;
    private int _version;
    private Task _pending = Task.CompletedTask;

    public WatermarkPanel(CollectionViewModel vm, Func<string, string> text)
    {
        _vm = vm;
        _t = text;
        Name = Names.Panel;
        IsVisible = false;
        Width = 560;
        MaxHeight = 680;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;

        var body = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
        body.Children.Add(new TextBlock { Text = _t("wm.source") });
        _source = new TextBlock { Name = Names.Source, TextWrapping = TextWrapping.Wrap };
        body.Children.Add(_source);
        var sourceButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var choose = Button(Names.ChooseImage, "wm.choose");
        choose.Click += async (_, _) => await ChooseImage();
        var useDefault = Button(Names.DefaultImage, "wm.default");
        useDefault.Click += async (_, _) => await SetImage("");
        sourceButtons.Children.Add(choose);
        sourceButtons.Children.Add(useDefault);
        body.Children.Add(sourceButtons);
        body.Children.Add(new TextBlock { Text = _t("wm.color") });
        var colors = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        _color = new RadioButton { Name = Names.Color, Content = _t("wm.color.color"), GroupName = "WatermarkColorMode" };
        _gray = new RadioButton { Name = Names.Gray, Content = _t("wm.color.gray"), GroupName = "WatermarkColorMode" };
        _color.IsCheckedChanged += (_, _) => { if (!_loading && _color.IsChecked == true) Change(Editing with { ColorMode = "color" }); };
        _gray.IsCheckedChanged += (_, _) => { if (!_loading && _gray.IsChecked == true) Change(Editing with { ColorMode = "gray" }); };
        colors.Children.Add(_color);
        colors.Children.Add(_gray);
        body.Children.Add(colors);

        _opacity = Number(Names.Opacity, 0, 100, 2);
        _angle = Number(Names.Angle, -180, 180, 5);
        _size = Number(Names.Size, 10, 85, 5);
        AutomationProperties.SetName(_opacity, _t("wm.opacity"));
        AutomationProperties.SetName(_angle, _t("wm.angle"));
        AutomationProperties.SetName(_size, _t("wm.size"));
        body.Children.Add(NumberRow("wm.opacity", _opacity, "%"));
        body.Children.Add(NumberRow("wm.angle", _angle, "°"));
        body.Children.Add(NumberRow("wm.size", _size, "%"));
        _opacity.ValueChanged += (_, _) => { if (!_loading) Change(Editing with { Opacity = (int)(_opacity.Value ?? 0) }); };
        _angle.ValueChanged += (_, _) => { if (!_loading) Change(Editing with { Angle = (int)(_angle.Value ?? 0) }); };
        _size.ValueChanged += (_, _) => { if (!_loading) Change(Editing with { SizePercent = (int)(_size.Value ?? 10) }); };
        body.Children.Add(new TextBlock { Text = _t("wm.preview") });
        _preview = new Image { Name = Names.Preview, Height = 220, Stretch = Stretch.Uniform };
        body.Children.Add(_preview);
        _problem = new TextBlock { Name = Names.PreviewProblem, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        body.Children.Add(_problem);
        body.Children.Add(new TextBlock { Text = _t("wm.note"), TextWrapping = TextWrapping.Wrap });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        _ok = Button(Names.Ok, "wm.ok");
        _ok.Click += (_, _) => Ok();
        var cancel = Button(Names.Cancel, "wm.cancel");
        cancel.Click += (_, _) => Close();
        actions.Children.Add(_ok);
        actions.Children.Add(cancel);
        body.Children.Add(actions);
        // S4.10 R3 (spec 0): the Leaf floating-panel frame, as R2's panels; the title moves into its title bar
        body.Margin = new Thickness(0, 0, 6, 4);
        Frame = new LeafFrame(body, new TextBlock { Name = Names.Title, Text = _t("wm.title") }, Close, Names.CloseIcon, _t("sign.close"));
        this[!ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("NcText");
        Content = Frame;
        Editing = _vm.Watermark;
        _ok.IsEnabled = !_vm.Busy;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _vm.PropertyChanged += OnVmChanged;
        _ok.IsEnabled = !_vm.Busy;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _vm.PropertyChanged -= OnVmChanged;
        Close();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CollectionViewModel.Busy)) _ok.IsEnabled = !_vm.Busy;
        // Copilot UI review 5: another page selected while the panel is open
        if (e.PropertyName == nameof(CollectionViewModel.SelectedIndex) && IsVisible) _ = StartPreview();
    }

    public CollectionViewModel ViewModel => _vm;
    public WatermarkConfig Editing { get; private set; } = new();
    public Task Pending => _pending;

    /// <summary>S4.10 R3: the Leaf frame (title bar, close icon, fade in).</summary>
    public LeafFrame Frame { get; }

    public Task Open()
    {
        if (!IsVisible) Frame.PlayOpen();
        _loading = true;
        Editing = _vm.Watermark;
        _color.IsChecked = Editing.ColorMode != "gray";
        _gray.IsChecked = Editing.ColorMode == "gray";
        _opacity.Value = Editing.Opacity;
        _angle.Value = Editing.Angle;
        _size.Value = Editing.SizePercent;
        _loading = false;
        ShowSource();
        IsVisible = true;
        return StartPreview();
    }

    public Task SetImage(string path)
    {
        Editing = Editing with { ImagePath = path ?? "" };
        ShowSource();
        return StartPreview();
    }

    public void Ok()
    {
        if (_vm.Busy) return;
        _vm.SetWatermark(Editing with { Enabled = _vm.Watermark.Enabled });
        Close();
    }

    public void Close()
    {
        ++_version;
        IsVisible = false;
        var old = _preview.Source as IDisposable;
        _preview.Source = null;
        old?.Dispose();
    }

    private void Change(WatermarkConfig value)
    {
        Editing = value;
        _ = StartPreview();
    }

    private Task StartPreview()
    {
        int version = ++_version;
        _pending = Render(version, Editing);
        return _pending;
    }

    private async Task Render(int version, WatermarkConfig value)
    {
        var current = ViewContinuation.Capture(this, () => _vm.Document.Revision);
        var (picture, problem) = await _vm.Preview(Math.Max(0, _vm.SelectedIndex), value, HeaderFooterConfig.Off, 900);
        if (version != _version || !current())
        {
            picture?.Dispose();
            return;
        }
        var old = _preview.Source as IDisposable;
        _preview.Source = picture;
        old?.Dispose();
        _problem.Text = problem;
        _problem.IsVisible = problem.Length > 0;
    }

    private void ShowSource() => _source.Text = Editing.ImagePath.Length == 0 ? _t("wm.builtin") : Path.GetFileName(Editing.ImagePath);

    private async Task ChooseImage()
    {
        var provider = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (provider is null) return;
        var current = ViewContinuation.Capture(this, () => _vm.Document.Revision);
        var files = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = _t("wm.choose.title"), AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(_t("wm.ui.images")) { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp", "*.tif", "*.tiff"] }],
        });
        if (current() && files.Count > 0 && files[0].TryGetLocalPath() is { } path) await SetImage(path);
    }

    private Button Button(string name, string key) => new() { Name = name, Content = _t(key) };
    private static NumericUpDown Number(string name, decimal min, decimal max, decimal step) => new()
    {
        Name = name, Minimum = min, Maximum = max, Increment = step, FormatString = "0", Width = 100,
    };
    private Control NumberRow(string key, NumericUpDown number, string suffix) => new StackPanel
    {
        Orientation = Orientation.Horizontal, Spacing = 8,
        Children = { new TextBlock { Text = _t(key), Width = 120, VerticalAlignment = VerticalAlignment.Center },
            number, new TextBlock { Text = suffix, VerticalAlignment = VerticalAlignment.Center } },
    };
}
