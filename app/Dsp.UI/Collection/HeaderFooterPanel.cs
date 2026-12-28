using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.Collection;

/// <summary>S4.3c1 (S4_3C_WM_SIGN_SPEC 3.2, 4; C-D3 A): ①'s header / footer / page number settings
/// (header_footer_ui._hf_dialog), a panel floating over the page (not a window), with a preview of the selected page.
/// All logic is in <see cref="CollectionViewModel"/> (<see cref="CollectionViewModel.MakeHeaderFooter"/>,
/// <see cref="CollectionViewModel.SetHeaderFooter"/>, <see cref="CollectionViewModel.Preview"/>).
/// Contract (Claude, Shell.Tests T47-T48): the type, the constructor, the public members and <see cref="Names"/> are
/// fixed; the layout is Codex's (codex/s4.3c1-ui).</summary>
public sealed class HeaderFooterPanel : UserControl
{
    public static class Names
    {
        public const string Panel = "HeaderFooterPanel", Title = "HeaderFooterTitle", Intro = "HeaderFooterIntro";
        public const string CloseIcon = "HeaderFooterCloseIcon";
        public const string TextPrefix = "HeaderFooterText_";
        public const string Size = "HeaderFooterSize", Margin = "HeaderFooterMargin";
        public const string Pages = "HeaderFooterPages";
        public const string SkipFirst = "HeaderFooterSkipFirst";
        public const string PageNumbers = "HeaderFooterPageNumbers";
        public const string Preview = "HeaderFooterPreview", PreviewProblem = "HeaderFooterPreviewProblem";
        public const string Error = "HeaderFooterError";
        public const string Ok = "HeaderFooterOk", Cancel = "HeaderFooterCancel";
    }

    public const string PageNumberTemplate = "{page} / {totalPages}";

    private readonly CollectionViewModel _vm;
    private readonly Func<string, string> _t;
    private readonly Dictionary<string, TextBox> _texts = new(StringComparer.Ordinal);
    private readonly NumericUpDown _size, _margin;
    private readonly ComboBox _pages;
    private readonly CheckBox _skipFirst;
    private readonly Image _preview;
    private readonly TextBlock _problem, _error;
    private readonly Button _ok;
    private bool _loading;
    private int _version;
    private Task _pending = Task.CompletedTask;
    /// <summary>fix-tests F7 (user 2026-12-27): what the preview pending or shown was made of. Opening the panel sets six boxes, and
    /// each tells of its text a moment later: the same picture was made seven times over, beside the page. The same again is not made.</summary>
    private string? _previewOf;

    public HeaderFooterPanel(CollectionViewModel vm, Func<string, string> text)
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
        body.Children.Add(new TextBlock { Name = Names.Intro, Text = _t("hf.intro"), TextWrapping = TextWrapping.Wrap });
        bool english = _vm.IsEnglish();
        for (int row = 0; row < 2; row++)
        {
            var places = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*"), ColumnSpacing = 8 };
            for (int col = 0; col < 3; col++)
            {
                string place = DuplexScanPDF.Collection.HeaderFooter.Positions[row * 3 + col];
                string label = DuplexScanPDF.Collection.HeaderFooter.PositionLabels[place];
                if (english) label = DuplexScanPDF.Dsp.ShellText.Pick(true, label, DuplexScanPDF.Collection.HeaderFooter.English[label]);   // S6.59 (agy659 #1)
                var cell = new StackPanel { Spacing = 3 };
                cell.Children.Add(new TextBlock { Text = label });
                var box = new TextBox { Name = Names.TextPrefix + place };
                AutomationProperties.SetName(box, label);
                box.TextChanged += (_, _) => Changed();
                _texts[place] = box;
                cell.Children.Add(box);
                Grid.SetColumn(cell, col);
                places.Children.Add(cell);
            }
            body.Children.Add(places);
        }

        _size = Number(Names.Size, 6, 36, 1);
        _margin = Number(Names.Margin, 6, 144, 2);
        AutomationProperties.SetName(_size, _t("hf.size"));
        AutomationProperties.SetName(_margin, _t("hf.margin"));
        body.Children.Add(NumberRow("hf.size", _size));
        body.Children.Add(NumberRow("hf.margin", _margin));
        _size.ValueChanged += (_, _) => Changed();
        _margin.ValueChanged += (_, _) => Changed();
        _pages = new ComboBox { Name = Names.Pages, HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = DuplexScanPDF.Collection.HeaderFooter.PageSets.Select(p =>
            {
                string label = DuplexScanPDF.Collection.HeaderFooter.PageSetLabels[p];
                return english ? DuplexScanPDF.Dsp.ShellText.Pick(true, label, DuplexScanPDF.Collection.HeaderFooter.English[label]) : label;
            }).ToList() };
        AutomationProperties.SetName(_pages, _t("hf.apply_pages"));
        _pages.SelectionChanged += (_, _) => Changed();
        body.Children.Add(_pages);
        _skipFirst = new CheckBox { Name = Names.SkipFirst, Content = _t("hf.skip_first") };
        _skipFirst.IsCheckedChanged += (_, _) => Changed();
        body.Children.Add(_skipFirst);
        var numbers = Button(Names.PageNumbers, "hf.page_numbers");
        numbers.Click += (_, _) => _texts["bottom-center"].Text = PageNumberTemplate;
        body.Children.Add(numbers);
        body.Children.Add(new TextBlock { Text = _t("hf.preview") });
        _preview = new Image { Name = Names.Preview, Height = 190, Stretch = Stretch.Uniform };
        body.Children.Add(_preview);
        _problem = new TextBlock { Name = Names.PreviewProblem, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        body.Children.Add(_problem);
        _error = new TextBlock { Name = Names.Error, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        body.Children.Add(_error);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        _ok = Button(Names.Ok, "hf.ok");
        _ok.Click += (_, _) => Ok();
        var cancel = Button(Names.Cancel, "hf.cancel");
        cancel.Click += (_, _) => Close();
        actions.Children.Add(_ok);
        actions.Children.Add(cancel);
        body.Children.Add(actions);
        // S4.10 R3 (spec 0): the Leaf floating-panel frame, as R2's panels; the title moves into its title bar
        body.Margin = new Thickness(0, 0, 6, 4);
        Frame = new LeafFrame(body, new TextBlock { Name = Names.Title, Text = _t("hf.title") }, Close, Names.CloseIcon, _t("sign.close"));
        this[!ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("NcText");
        Content = Frame;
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
    public Task Pending => _pending;

    /// <summary>S4.10 R3: the Leaf frame (title bar, close icon, fade in).</summary>
    public LeafFrame Frame { get; }

    public Task Open()
    {
        if (!IsVisible) Frame.PlayOpen();
        _loading = true;
        var saved = _vm.HeaderFooter;
        foreach (var (place, box) in _texts)
            box.Text = saved.Texts.TryGetValue(place, out var value) ? value : "";
        _size.Value = (decimal)saved.Size;
        _margin.Value = (decimal)saved.Margin;
        _pages.SelectedIndex = Math.Max(0, DuplexScanPDF.Collection.HeaderFooter.PageSets.ToList().IndexOf(saved.Pages));
        _skipFirst.IsChecked = saved.SkipFirst;
        _error.IsVisible = false;
        _error.Text = "";
        _loading = false;
        IsVisible = true;
        return StartPreview();
    }

    public bool Ok()
    {
        if (_vm.Busy) return false;
        var (config, error) = MakeConfig();
        if (config is null)
        {
            _error.Text = error;
            _error.IsVisible = true;
            return false;
        }
        _vm.SetHeaderFooter(config);
        Close();
        return true;
    }

    public void Close()
    {
        ++_version;
        _previewOf = null;
        IsVisible = false;
        var old = _preview.Source as IDisposable;
        _preview.Source = null;
        old?.Dispose();
    }

    private (HeaderFooterConfig? Config, string Error) MakeConfig() =>
        _vm.MakeHeaderFooter(_texts.ToDictionary(x => x.Key, x => x.Value.Text ?? "", StringComparer.Ordinal),
            (double)(_size.Value ?? 10), (double)(_margin.Value ?? 28), _skipFirst.IsChecked == true,
            DuplexScanPDF.Collection.HeaderFooter.PageSets[Math.Max(0, _pages.SelectedIndex)]);

    private void Changed()
    {
        if (_loading || !IsVisible) return;
        _error.IsVisible = false;
        _ = StartPreview();
    }

    private Task StartPreview()
    {
        var (config, _) = MakeConfig();
        string? of = config is null ? null : PreviewOf(config);
        if (of is not null && of == _previewOf) return _pending;          // the same picture is on its way or shown
        int version = ++_version;
        _previewOf = of;
        if (config is null) return _pending = Task.CompletedTask;
        _pending = Render(version, config);
        return _pending;
    }

    private string PreviewOf(HeaderFooterConfig config) => string.Join("\u0001",
        new object[] { _vm.SelectedIndex, _vm.Document.Revision, _vm.Watermark, config.Enabled, config.Size, config.Margin, config.SkipFirst, config.Pages,
            string.Join(",", config.Color ?? []) }
        .Select(o => Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture))
        .Concat(config.Texts.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => t.Key + "=" + t.Value)));

    private async Task Render(int version, HeaderFooterConfig config)
    {
        var current = ViewContinuation.Capture(this, () => _vm.Document.Revision);
        var (picture, problem) = await _vm.Preview(Math.Max(0, _vm.SelectedIndex), _vm.Watermark, config, 900);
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

    private Button Button(string name, string key) => new() { Name = name, Content = _t(key) };
    private static NumericUpDown Number(string name, decimal min, decimal max, decimal step) => new()
    {
        Name = name, Minimum = min, Maximum = max, Increment = step, FormatString = "0.##", Width = 100,
    };
    private Control NumberRow(string key, NumericUpDown number) => new StackPanel
    {
        Orientation = Orientation.Horizontal, Spacing = 8,
        Children = { new TextBlock { Text = _t(key), Width = 120, VerticalAlignment = VerticalAlignment.Center }, number },
    };
}
