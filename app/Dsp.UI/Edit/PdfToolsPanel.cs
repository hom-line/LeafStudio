using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.Edit;

/// <summary>The four PDF tools, shown over the page. The view model owns all reads and writes.</summary>
public sealed class PdfToolsPanel : UserControl
{
    public static class Names
    {
        public const string Panel = "PdfToolsPanel", Title = "PdfToolsTitle", Intro = "PdfToolsIntro", Notice = "PdfToolsNotice";
        public const string Source = "PdfToolsSource", ChoosePdf = "PdfToolsChoosePdf";
        public const string OutputFolder = "PdfToolsOutputFolder", OutputName = "PdfToolsOutputName", Browse = "PdfToolsBrowse";
        public const string Save = "PdfToolsSave", Cancel = "PdfToolsCancel", Close = "PdfToolsClose";
        /// <summary>S4.10 R2: the Leaf frame's close icon (the text button <see cref="Close"/> stays).</summary>
        public const string CloseIcon = "PdfToolsCloseIcon";
        public const string Status = "PdfToolsStatus", Result = "PdfToolsResult";
        public const string ReviewList = "PdfReviewList", ReviewSearch = "PdfReviewSearch", ReviewAuthorFilter = "PdfReviewAuthorFilter";
        public const string ReviewAuthor = "PdfReviewAuthor", ReviewState = "PdfReviewState", ReviewReply = "PdfReviewReply";
        public const string FormFields = "PdfFormFields", FormValuePrefix = "PdfFormValue_", FormReasonPrefix = "PdfFormReason_";
        public const string TextPage = "PdfTextPage", TextList = "PdfTextList", TextReplacement = "PdfTextReplacement";
    }

    private readonly PdfToolsViewModel _vm;
    private readonly Func<string, string> _t;
    private readonly TextBlock _title, _intro, _notice, _source, _status, _result;
    private readonly TextBox _folder, _name, _reviewSearch, _reviewAuthor, _reviewReply, _replacement;
    private readonly Button _choose, _save, _cancel;
    private readonly ComboBox _authorFilter, _reviewState;
    private readonly ListBox _reviewList, _textList;
    private readonly NumericUpDown _textPage;
    private readonly StackPanel _tools, _formFields;
    private readonly Dictionary<string, Control> _formEditors = new(StringComparer.Ordinal);
    private bool _settingPage, _saving;
    private Task _pending = Task.CompletedTask;
    // one load or write at a time: a later open waits for the earlier one, so the view model's sources always match
    // what the panel shows (Copilot review of the UI)
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _sourcePath;

    public PdfToolsPanel(PdfToolsViewModel vm, Func<string, string> text)
    {
        _vm = vm;
        _t = text;
        Name = Names.Panel;
        IsVisible = false;
        Width = 560;
        MaxHeight = 680;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;

        _title = new TextBlock { Name = Names.Title, [!TextBlock.FontSizeProperty] = LeafType.Of(20), FontWeight = FontWeight.SemiBold };
        _intro = new TextBlock { Name = Names.Intro, TextWrapping = TextWrapping.Wrap };
        _notice = new TextBlock { Name = Names.Notice, TextWrapping = TextWrapping.Wrap };
        _source = new TextBlock { Name = Names.Source, TextTrimming = TextTrimming.CharacterEllipsis };
        _status = new TextBlock { Name = Names.Status, TextWrapping = TextWrapping.Wrap };
        _result = new TextBlock { Name = Names.Result, TextWrapping = TextWrapping.Wrap };
        _choose = MakeButton(Names.ChoosePdf, "pdftools.choose_pdf", () => Fire(ChoosePdf));
        _save = MakeButton(Names.Save, "pdftools.save", () => Fire(() => Gated(Save)));
        _cancel = MakeButton(Names.Cancel, "pdftools.cancel", vm.Cancel);
        var close = MakeButton(Names.Close, "pdftools.close", Close);
        _folder = new TextBox { Name = Names.OutputFolder, Width = 385 };
        _name = new TextBox { Name = Names.OutputName };
        var browse = MakeButton(Names.Browse, "pdftools.browse", () => Fire(Browse));

        _reviewSearch = new TextBox { Name = Names.ReviewSearch };
        _reviewSearch.TextChanged += (_, _) => FilterReview();
        _authorFilter = new ComboBox { Name = Names.ReviewAuthorFilter,
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((value, _) =>
                new TextBlock { Text = string.IsNullOrEmpty(value) ? _t("pdftools.review.all_authors") : value }) };
        _authorFilter.SelectionChanged += (_, _) => FilterReview();
        _reviewList = new ListBox { Name = Names.ReviewList, Height = 180,
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<ReviewRow>((row, _) =>
                new TextBlock { Text = row is null ? "" : $"{row.Page + 1}  {row.Author}  {row.Subtype}  {row.Parent}  {Short(row.Contents)}  {row.State}",
                    TextTrimming = TextTrimming.CharacterEllipsis }) };
        _reviewAuthor = new TextBox { Name = Names.ReviewAuthor, Text = PdfTools.DefaultAuthor };
        _reviewState = new ComboBox { Name = Names.ReviewState, ItemsSource = PdfToolsViewModel.ReviewStateChoices,
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((value, _) =>
                new TextBlock { Text = _t("pdftools.state." + value) }) };
        _reviewState.SelectedItem = "";
        _reviewList.SelectionChanged += (_, _) => UpdateButtons();
        _reviewReply = new TextBox { Name = Names.ReviewReply, AcceptsReturn = true, Height = 72, TextWrapping = TextWrapping.Wrap };
        _formFields = new StackPanel { Name = Names.FormFields, Spacing = 5 };
        _textPage = new NumericUpDown { Name = Names.TextPage, Minimum = 1, Maximum = 10000, Value = 1 };
        _textPage.ValueChanged += (_, _) =>
        {
            if (!_settingPage && Tool == PdfToolsViewModel.Text && _sourcePath is not null && _textPage.Value is { } page)
                Fire(() => Gated(() => Tool == PdfToolsViewModel.Text && _sourcePath is { } pdf ? LoadText(pdf, (int)page - 1) : Task.CompletedTask));
        };
        _textList = new ListBox { Name = Names.TextList, Height = 180,
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<TextObjectRow>((row, _) =>
                new TextBlock { Text = row is null ? "" : $"{Short(row.Text)}  {row.Font}  {_t(row.Editable ? "pdftools.text.yes" : "pdftools.text.no")}",
                    TextTrimming = TextTrimming.CharacterEllipsis }) };
        _replacement = new TextBox { Name = Names.TextReplacement };
        _textList.SelectionChanged += (_, _) =>
        {
            _replacement.Text = (_textList.SelectedItem as TextObjectRow)?.Text ?? "";
            UpdateButtons();
        };

        foreach (var (control, key) in new (Control, string)[]
        {
            (_folder, "pdftools.output_folder"), (_name, "pdftools.output_name"),
            (_reviewSearch, "pdftools.review.search"), (_authorFilter, "pdftools.review.author_filter"),
            (_reviewList, "pdftools.title.review"), (_reviewAuthor, "pdftools.review.author"),
            (_reviewState, "pdftools.review.state"), (_reviewReply, "pdftools.review.reply"),
            (_textPage, "pdftools.text.page"), (_textList, "pdftools.text.col.text"),
            (_replacement, "pdftools.text.replacement"),
        })
            AutomationProperties.SetName(control, _t(key));

        _tools = new StackPanel { Spacing = 5 };
        var content = new StackPanel { Spacing = 7, Margin = new Thickness(0, 0, 0, 4) };
        content.Children.Add(_intro);
        content.Children.Add(_notice);
        content.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _source, _choose } });
        content.Children.Add(_tools);
        content.Children.Add(Label("pdftools.output_folder"));
        content.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _folder, browse } });
        content.Children.Add(Label("pdftools.output_name"));
        content.Children.Add(_name);
        content.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _cancel, _save, close } });
        content.Children.Add(_status);
        content.Children.Add(_result);
        // S4.10 R2 (D119 A): the Leaf floating-panel frame; the title moves into its title bar
        Frame = new LeafFrame(new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 10, 0) },
            _title, Close, Names.CloseIcon, _t("pdftools.close"), scroll: false);
        this[!ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("NcText");
        Content = Frame;
        UpdateButtons();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _vm.PropertyChanged += OnVmChanged;
        _vm.Document.Changed += UpdateButtons;
        UpdateButtons();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _vm.PropertyChanged -= OnVmChanged;
        _vm.Document.Changed -= UpdateButtons;
        base.OnDetachedFromVisualTree(e);
    }

    public PdfToolsViewModel ViewModel => _vm;
    /// <summary>S4.10 R2: the Leaf frame (title bar, close icon, fade in).</summary>
    public LeafFrame Frame { get; }
    public string? Tool { get; private set; }
    public Task Pending => _pending;

    /// <summary>Opens <paramref name="tool"/> on <paramref name="pdf"/> (default: the document's PDF). Waits for a load
    /// or write still running; <see cref="Pending"/> follows it.</summary>
    public Task Open(string tool, string? pdf = null)
    {
        if (!PdfToolsViewModel.ToolKeys.Contains(tool)) throw new ArgumentException("Unknown PDF tool", nameof(tool));
        var open = Gated(() => OpenCore(tool, pdf));
        _pending = Observe(open);
        return open;
    }

    private async Task OpenCore(string tool, string? pdf)
    {
        Tool = tool;
        ClearToolControls();
        if (!IsVisible) { IsVisible = true; Frame.PlayOpen(); }
        _title.Text = _t("pdftools.title." + tool);
        _intro.Text = _t("pdftools.intro." + tool);
        _notice.Text = _t("pdftools.notice_original");
        _notice.IsVisible = tool != PdfToolsViewModel.Annotate;
        _choose.IsVisible = tool != PdfToolsViewModel.Annotate;
        _result.Text = "";
        _status.Text = _vm.Status;
        _sourcePath = pdf ?? _vm.DocumentPdf;
        ShowSource();
        BuildToolControls();
        var current = CaptureSource();
        if (_sourcePath is { } source)
        {
            SetDefaultOutput(source);
            switch (tool)
            {
                case PdfToolsViewModel.Review:
                    await _vm.LoadReview(source);
                    if (!current()) return;
                    _authorFilter.ItemsSource = new[] { "" }.Concat(_vm.ReviewAuthors).ToList();
                    _authorFilter.SelectedItem = "";
                    FilterReview();
                    break;
                case PdfToolsViewModel.Form:
                    await _vm.LoadForm(source);
                    if (!current()) return;
                    BuildFormFields();
                    break;
                case PdfToolsViewModel.Text:
                    await LoadText(source, _vm.StartTextPage(source));
                    break;
            }
        }
        else
        {
            _folder.Text = "";
            _name.Text = "";
            _status.Text = _t(tool switch
            {
                PdfToolsViewModel.Review => "pdftools.review.pick",
                PdfToolsViewModel.Form => "pdftools.form.pick",
                PdfToolsViewModel.Text => "pdftools.text.pick",
                _ => "pdftools.no_objects",
            });
        }
        UpdateButtons();
    }

    public void Close() { Tool = null; IsVisible = false; }

    /// <summary>Nothing of the previous tool or PDF is left (also when the new one has no source or fails to load).</summary>
    private void ClearToolControls()
    {
        _reviewSearch.Text = "";
        _reviewList.ItemsSource = null;
        _authorFilter.ItemsSource = null;
        _reviewReply.Text = "";
        _formFields.Children.Clear();
        _formEditors.Clear();
        _textList.ItemsSource = null;
        _replacement.Text = "";
    }

    private async Task Gated(Func<Task> run)
    {
        await _gate.WaitAsync();
        try { await run(); }
        finally { _gate.Release(); UpdateButtons(); }
    }

    private void Fire(Func<Task> run) => _pending = Observe(run());

    /// <summary>A click's task: an unexpected error shows on the status line instead of being lost.</summary>
    private async Task Observe(Task task)
    {
        try { await task; }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            DuplexScanPDF.Dsp.Diagnostics.Record(ex);
            _status.Text = _t("error.operation");
            UpdateButtons();
        }
    }

    private void BuildToolControls()
    {
        _tools.Children.Clear();
        if (Tool == PdfToolsViewModel.Review)
        {
            _tools.Children.Add(Label("pdftools.review.search")); _tools.Children.Add(_reviewSearch);
            _tools.Children.Add(Label("pdftools.review.author_filter")); _tools.Children.Add(_authorFilter);
            _tools.Children.Add(new TextBlock { Text = string.Join("  ", new[] { "page", "author", "type", "parent", "content", "state" }.Select(k => _t("pdftools.review.col." + k))) });
            _tools.Children.Add(_reviewList);
            _tools.Children.Add(Label("pdftools.review.author")); _tools.Children.Add(_reviewAuthor);
            _tools.Children.Add(Label("pdftools.review.state")); _tools.Children.Add(_reviewState);
            _tools.Children.Add(Label("pdftools.review.reply")); _tools.Children.Add(_reviewReply);
        }
        else if (Tool == PdfToolsViewModel.Form)
        {
            _tools.Children.Add(new TextBlock { Text = string.Join("  ", new[] { "name", "kind", "value" }.Select(k => _t("pdftools.form.col." + k))) });
            _tools.Children.Add(_formFields);
        }
        else if (Tool == PdfToolsViewModel.Text)
        {
            _tools.Children.Add(Label("pdftools.text.page")); _tools.Children.Add(_textPage);
            _tools.Children.Add(new TextBlock { Text = string.Join("  ", new[] { "text", "font", "editable" }.Select(k => _t("pdftools.text.col." + k))) });
            _tools.Children.Add(_textList);
            _tools.Children.Add(Label("pdftools.text.replacement")); _tools.Children.Add(_replacement);
        }
    }

    private void BuildFormFields()
    {
        _formFields.Children.Clear();
        _formEditors.Clear();
        foreach (var row in _vm.FormRows)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            line.Children.Add(new TextBlock { Text = row.Name, Width = 120, TextTrimming = TextTrimming.CharacterEllipsis });
            line.Children.Add(new TextBlock { Text = _t("pdftools.form.kind." + row.Kind), Width = 95 });
            if (!row.Fillable)
                line.Children.Add(new TextBlock { Name = Names.FormReasonPrefix + row.Name,
                    Text = string.Format(_t("pdftools.form.cannot"), WmMessages.Message(row.Reason, Language())) });
            else
            {
                Control editor = row.Kind switch
                {
                    "CheckBox" => new CheckBox { IsChecked = row.Value == PdfToolsViewModel.CheckedValue(row) },
                    "RadioButton" => new ComboBox { ItemsSource = row.Widgets.Select(w => w.Export).ToList(), SelectedItem = row.Value },
                    "ComboBox" or "ListBox" => new ComboBox { ItemsSource = row.Options, SelectedItem = row.Value },
                    _ => new TextBox { Text = row.Value, Width = 260 },
                };
                editor.Name = Names.FormValuePrefix + row.Name;
                AutomationProperties.SetName(editor, row.Name);
                _formEditors[row.Name] = editor;
                line.Children.Add(editor);
            }
            _formFields.Children.Add(line);
        }
    }

    private async Task LoadText(string pdf, int page)
    {
        var current = CaptureSource();
        await _vm.LoadText(pdf, page);
        if (!current()) return;
        _settingPage = true;
        try { _textPage.Value = _vm.TextPage + 1; } finally { _settingPage = false; }
        _textList.ItemsSource = _vm.TextRows;
        _textList.SelectedItem = null;
        _replacement.Text = "";
        UpdateButtons();
    }

    private void FilterReview() => _reviewList.ItemsSource = _vm.FilterReview(_reviewSearch.Text, _authorFilter.SelectedItem as string);

    private async Task ChoosePdf()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var current = CaptureSource();
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = _t("pdftools.choose_pdf"), AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("PDF") { Patterns = ["*.pdf"] }],
        });
        if (current() && files.FirstOrDefault()?.TryGetLocalPath() is { } pdf) await Open(Tool!, pdf);
    }

    private async Task Browse()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var current = CaptureSource();
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = _t("pdftools.browse"), AllowMultiple = false });
        if (current() && folders.FirstOrDefault()?.TryGetLocalPath() is { } path) _folder.Text = path;
    }

    private async Task Save()
    {
        if (Tool is not { } tool || _vm.Busy) return;
        _saving = true;
        UpdateButtons();
        try { await SaveCore(tool); }
        finally { _saving = false; }
    }

    private async Task SaveCore(string tool)
    {
        var current = CaptureSource();
        string name = _name.Text ?? "";
        if (!name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) name += ".pdf";
        string output = Path.Combine(_folder.Text ?? "", name);
        PdfToolResult? result = tool switch
        {
            PdfToolsViewModel.Annotate => await _vm.SaveAnnotations(output),
            PdfToolsViewModel.Review when _reviewList.SelectedItem is ReviewRow row =>
                await _vm.Reply(row, _reviewReply.Text, _reviewAuthor.Text ?? "", _reviewState.SelectedItem as string ?? "", output),
            PdfToolsViewModel.Form => await _vm.FillForm(FormValues(), output),
            PdfToolsViewModel.Text when _textList.SelectedItem is TextObjectRow row => await _vm.EditText(row, _replacement.Text ?? "", output),
            _ => null,
        };
        if (!current()) return;
        if (result is null)
            _status.Text = _t(tool == PdfToolsViewModel.Review ? "pdftools.review.pick" : "pdftools.text.pick");
        else
        {
            _result.Text = string.Join(Environment.NewLine, _vm.LastResult?.Lines ?? []);
            if (result.Ok && _sourcePath is { } source) SetDefaultOutput(source);
        }
    }

    private Func<bool> CaptureSource() =>
        ViewContinuation.Capture(this, () => (Tool, _sourcePath, _vm.DocumentPdf, _vm.Document.Revision));

    private Dictionary<string, string> FormValues()
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in _vm.FormRows)
        {
            if (!_formEditors.TryGetValue(row.Name, out var editor)) continue;
            values[row.Name] = editor switch
            {
                TextBox box => box.Text ?? "",
                CheckBox check => check.IsChecked == true ? PdfToolsViewModel.CheckedValue(row) : "Off",
                ComboBox combo => combo.SelectedItem as string ?? "",
                _ => row.Value,
            };
        }
        return values;
    }

    private void SetDefaultOutput(string pdf)
    {
        string path = _vm.DefaultOutput(pdf, Tool!);
        _folder.Text = Path.GetDirectoryName(path);
        _name.Text = Path.GetFileName(path);
    }

    private void ShowSource() => _source.Text = _t("pdftools.source") + " " + (_sourcePath is null ? "" : Path.GetFileName(_sourcePath));
    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PdfToolsViewModel.Status)) _status.Text = _vm.Status;
        if (e.PropertyName == nameof(PdfToolsViewModel.LastResult)) _result.Text = string.Join(Environment.NewLine, _vm.LastResult?.Lines ?? []);
        if (e.PropertyName == nameof(PdfToolsViewModel.Busy)) UpdateButtons();
    }
    private void UpdateButtons()
    {
        // Cancel stops a write; the reads (lists) cannot be cancelled
        _cancel.IsEnabled = _vm.Busy && _saving;
        // Save only for what was loaded from the PDF shown, with something to save
        _save.IsEnabled = !_vm.Busy && (Tool switch
        {
            PdfToolsViewModel.Annotate => _vm.State(PdfToolsViewModel.Annotate).Enabled,
            PdfToolsViewModel.Review => _sourcePath is not null && _vm.ReviewSource == _sourcePath && _reviewList.SelectedItem is ReviewRow,
            PdfToolsViewModel.Form => _sourcePath is not null && _vm.FormSource == _sourcePath && _vm.FormRows.Any(r => r.Fillable),
            PdfToolsViewModel.Text => _sourcePath is not null && _vm.TextSource == _sourcePath && _textList.SelectedItem is TextObjectRow { Editable: true },
            _ => false,
        });
    }
    private string Language() => _vm.Language;
    private TextBlock Label(string key) => new() { Text = _t(key) };
    private Button MakeButton(string name, string key, Action action)
    {
        var button = new Button { Name = name, Content = _t(key) };
        button.Click += (_, _) => action();
        return button;
    }
    private static string Short(string value) => value.Length <= 200 ? value : value[..200];
}
