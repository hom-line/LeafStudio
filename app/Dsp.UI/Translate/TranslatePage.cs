using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Workspace;
using DuplexScanPDF.Translate;

namespace DuplexScanPDF.Shell.UI.Translate;

/// <summary>S4.11 ④ 全文翻譯 page (spec section 2). Part C contract (Claude, 2026-11-20): <see cref="Names"/>, the
/// constructor and the public members are what T102/T103 use; the implementing branch builds the page and may add
/// private members, but does not change these.
/// <para>Layout: one header row (title, document name, progress; target language pills; "翻譯全部" + "這一頁", which
/// become "停止" while translating); three columns (page strip with a status dot per page; source paragraphs, read
/// only, an issue mark with the reasons as tooltip; translation paragraphs, one editable box per paragraph); the flow
/// rail at the bottom with four segments (engine, glossary, layout, export). With no work an empty state offers
/// "開啟" and "從合集帶入". Leaf buttons (icon buttons: accessible name, tooltip, 40 px target), Leaf icons, no emoji,
/// dark mode and the interface animation preference followed, every text from ShellText.</para></summary>
public sealed class TranslatePage : UserControl
{
    public static class Names
    {
        public const string Page = "TranslatePage", Header = "TranslateHeader", Title = "TranslateTitle", DocName = "TranslateDocName";
        public const string Progress = "TranslateProgress", Languages = "TranslateLanguages", LangPrefix = "TranslateLang_";
        public const string TranslateAll = "TranslateAll", TranslatePage = "TranslateThisPage", Stop = "TranslateStop";
        /// <summary>The page strip (a ListBox; one item per page whose dot is <see cref="DotPrefix"/> + page index).</summary>
        public const string Pages = "TranslatePages", DotPrefix = "TranslateDot_";
        public const string Columns = "TranslateColumns", Source = "TranslateSource", Target = "TranslateTarget";
        /// <summary>Per row of the current page: the source text (TextBlock or read-only TextBox), the issue mark (shown
        /// only when the paragraph has issues; tooltip = the reasons) and the translation box (an editable TextBox).</summary>
        public const string SourcePrefix = "TranslateSource_", IssuePrefix = "TranslateIssue_", TargetPrefix = "TranslateTarget_";
        public const string Info = "TranslateInfo", Ocr = "TranslateOcr", Open = "TranslateOpen", FromCollection = "TranslateFromCollection";
        public const string Empty = "TranslateEmpty", Status = "TranslateStatus", Busy = "TranslateBusy";
        public const string Rail = "TranslateRail";
        // engine segment
        public const string EngineKind = "TranslateEngineKind", EngineKindPrefix = "TranslateEngine_", EngineUrl = "TranslateEngineUrl";
        public const string EngineModel = "TranslateEngineModel", EngineTest = "TranslateEngineTest", EngineSave = "TranslateEngineSave";
        // glossary segment
        public const string Glossary = "TranslateGlossary", GlossarySave = "TranslateGlossarySave";
        // layout segment
        public const string PreviewPage = "TranslatePreviewPage", Frames = "TranslateFrames", Placeholders = "TranslatePlaceholders";
        public const string Grow = "TranslateGrow", Mirror = "TranslateMirror";
        /// <summary>The preview replaces the two text columns until closed: picture, calibration text, close button.</summary>
        public const string Preview = "TranslatePreview", PreviewInfo = "TranslatePreviewInfo", PreviewClose = "TranslatePreviewClose";
        // export segment: one button per TranslateOutput (ExportPrefix + OutputKey), and open work
        public const string ExportPrefix = "TranslateExport_", OpenWork = "TranslateOpenWork";
        public const int RailEngine = 0, RailGlossary = 1, RailLayout = 2, RailExport = 3;
        /// <summary>Strip width at 1280 px and at most this at 1024 px (dots and page numbers only).</summary>
        public const double StripWide = 160, StripNarrow = 64;

        public static string OutputKey(TranslateOutput kind) => kind switch
        {
            TranslateOutput.Markdown => "md", TranslateOutput.Text => "txt", TranslateOutput.Pdf => "pdf",
            TranslateOutput.Mirror => "mirror", TranslateOutput.Work => "work", _ => "note",
        };

        public static readonly IReadOnlyDictionary<string, int> SegmentOf = new Dictionary<string, int>
        {
            [EngineKind] = RailEngine, [EngineUrl] = RailEngine, [EngineModel] = RailEngine, [EngineTest] = RailEngine, [EngineSave] = RailEngine,
            [Glossary] = RailGlossary, [GlossarySave] = RailGlossary,
            [PreviewPage] = RailLayout, [Frames] = RailLayout, [Placeholders] = RailLayout, [Grow] = RailLayout, [Mirror] = RailLayout,
            [ExportPrefix + "md"] = RailExport, [ExportPrefix + "txt"] = RailExport, [ExportPrefix + "pdf"] = RailExport,
            [ExportPrefix + "mirror"] = RailExport, [ExportPrefix + "work"] = RailExport, [ExportPrefix + "note"] = RailExport,
            [OpenWork] = RailExport,
        };
    }

    private sealed class PageEntry(int index, PageItem item)
    {
        public int Index { get; } = index;
        public PageItem Item { get; } = item;
        public char Mark { get; set; }
        public Border? Dot { get; set; }
        public Image? Thumbnail { get; set; }
        public bool Requested { get; set; }
    }

    private readonly Func<string, string> _text;
    private readonly ListBox _pages;
    private readonly List<PageEntry> _entries = [];
    private readonly List<(SelectableTextBlock Original, LeafIcon Issue, TextBox Target)> _editors = [];
    private readonly Dictionary<string, RadioButton> _languages = [];
    private readonly ContentControl _emptyActions = new(), _workActions = new();
    private readonly Grid _body, _columns, _preview, _textColumns;
    private readonly Control _empty, _openActions;
    private readonly StackPanel _translateActions;
    private readonly BusyMark _working;
    private readonly TextBlock _document, _progress, _info, _status, _busy, _previewInfo;
    private readonly LeafButton _open, _fromCollection, _all, _thisPage, _stop, _ocr;
    private readonly Image _previewImage = new() { Stretch = Stretch.Uniform };
    private readonly ScrollViewer _paragraphScroll;
    private readonly StackPanel _paragraphs = new() { Spacing = 8 };
    private readonly RadioButton _local, _manual;
    private readonly TextBox _url, _glossary;
    private readonly ComboBox _model;
    private readonly CheckBox _frames, _placeholders, _grow, _mirror;
    private readonly ActionRail _rail;
    private ThumbnailCache? _thumbnails;
    private TranslationWork? _shownWork;
    private PageWork? _shownPage;
    private bool _syncing, _wide = true, _picking, _workOnlyPicker;

    public TranslatePage(TranslateViewModel vm, Func<string, string> text, string title, UiPrefs? prefs = null, bool english = false)
    {
        ViewModel = vm;
        Prefs = prefs;
        English = english;
        _text = text;
        Name = Names.Page;
        DataContext = vm;
        Confirm = question => ConfirmLeave(this, question, text, prefs, english);
        PickOpen = () => PickFiles(_workOnlyPicker);
        PickSave = SaveFile;

        _document = Label(Names.DocName);
        _document.TextTrimming = TextTrimming.CharacterEllipsis;
        _progress = Label(Names.Progress);
        var mode = Label(Names.Title, title, 19);
        mode.FontWeight = FontWeight.SemiBold;
        var left = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10 };
        left.Children.Add(mode);
        Place(left, _document, column: 1);
        Place(left, _progress, column: 2);
        foreach (string code in Languages.Codes)
        {
            var radio = Radio(Names.LangPrefix + code, "translate.lang." + code, "TranslateLanguages");
            radio.Click += (_, _) => ViewModel.SetTargetLang(code);
            _languages.Add(code, radio);
        }
        var languages = LeafSegments.Group(_languages.Values.ToArray());
        languages.Name = Names.Languages;
        languages.HorizontalAlignment = HorizontalAlignment.Center;
        AutomationProperties.SetName(languages, T("translate.languages"));
        _all = Button(Names.TranslateAll, "translate.all", vm.TranslateAll, LeafButtonKind.Primary);
        _thisPage = Button(Names.TranslatePage, "translate.page", vm.TranslateThisPage, tipKey: "translate.page.tip");
        _stop = Button(Names.Stop, "translate.stop", () => { vm.Stop(); return Task.CompletedTask; }, LeafButtonKind.Secondary);
        _translateActions = Row(_all, _thisPage);
        var actions = new Panel { Children = { _translateActions, _stop } };
        _stop.HorizontalAlignment = HorizontalAlignment.Right;
        var header = new Grid { Name = Names.Header, ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 12 };
        header.Children.Add(left);
        Place(header, languages, column: 1);
        Place(header, actions, column: 2);

        _open = Button(Names.Open, "translate.open", Open, LeafButtonKind.Primary, "translate.open.tip");
        _fromCollection = Button(Names.FromCollection, "translate.fromcollection",
            () => Pick(async current => { if (await ConfirmReplace() && current()) await vm.OpenFromCollection(); }));
        _openActions = Row(_open, _fromCollection);
        _empty = new LeafCard(new StackPanel
        {
            Spacing = 16, HorizontalAlignment = HorizontalAlignment.Center,
            Children = { Label("", T("translate.empty"), wrap: true), _emptyActions },
        })
        {
            Name = Names.Empty, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        _pages = new ListBox
        {
            Name = Names.Pages, Width = Names.StripWide, Padding = new Thickness(0),
            ItemTemplate = new FuncDataTemplate<PageEntry>((entry, _) => BuildPageEntry(entry)),
        };
        _pages[!ListBox.BackgroundProperty] = Leaf.Res("Card");
        ScrollViewer.SetHorizontalScrollBarVisibility(_pages, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(_pages, T("translate.pages"));
        _pages.SelectionChanged += (_, _) => { if (!_syncing && _pages.SelectedIndex >= 0) vm.Select(_pages.SelectedIndex); };

        _info = Label(Names.Info, wrap: true);
        _info.MaxLines = 3;
        _ocr = Button(Names.Ocr, "translate.ocr", vm.OcrThisPage, tipKey: "translate.ocr.tip");
        var source = new Grid { Name = Names.Source, ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        source.Children.Add(Label("", T("translate.source"), 16));
        Place(source, _ocr, column: 1);
        var headings = TextColumns();
        headings.Children.Add(source);
        Place(headings, Label(Names.Target, T("translate.target"), 16), column: 1);
        _paragraphScroll = new ScrollViewer
        {
            Content = _paragraphs,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        _textColumns = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 8 };
        _textColumns.Children.Add(headings);
        Place(_textColumns, _paragraphScroll, row: 1);
        Place(_textColumns, _info, row: 2);
        _previewInfo = Label(Names.PreviewInfo, wrap: true);
        var previewFooter = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        previewFooter.Children.Add(new ScrollViewer { Content = _previewInfo, MaxHeight = 112 });
        Place(previewFooter, Button(Names.PreviewClose, "translate.preview.close", () =>
        {
            vm.ClosePreview();
            return Task.CompletedTask;
        }), column: 1);
        _preview = new Grid { Name = Names.Preview, RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = 8, IsVisible = false };
        _preview.Children.Add(_previewImage);
        Place(_preview, previewFooter, row: 1);
        _columns = new Grid { Name = Names.Columns, ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 12 };
        _columns.Children.Add(_pages);
        Place(_columns, new Panel { Children = { _textColumns, _preview } }, column: 1);
        _body = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 8 };
        _body.Children.Add(_workActions);
        Place(_body, _columns, row: 1);
        Place(_body, _empty, row: 1);

        _manual = Radio(Names.EngineKindPrefix + TranslateEngineSettings.Manual, "translate.engine.chip.manual", "TranslateEngineKind");
        _local = Radio(Names.EngineKindPrefix + TranslateEngineSettings.Local, "translate.engine.local.short", "TranslateEngineKind");
        ToolTip.SetTip(_manual, T("translate.engine.manual"));
        ToolTip.SetTip(_local, T("translate.engine.local"));
        var kind = LeafSegments.Group(_manual, _local);
        kind.Name = Names.EngineKind;
        _url = new TextBox { Name = Names.EngineUrl, Width = 180, PlaceholderText = T("translate.engine.address") };
        _model = new ComboBox { Name = Names.EngineModel, Width = 138, IsEditable = true, PlaceholderText = T("translate.engine.model") };
        Describe(_url, "translate.engine.url");
        Describe(_model, "translate.engine.model");
        var engineOptions = Row(kind, _url, _model,
            Button(Names.EngineTest, "translate.engine.test", TestEngine),
            Button(Names.EngineSave, "translate.engine.save", () => vm.SaveSettingsInBackground(ReadSettings())));

        _glossary = new TextBox
        {
            Name = Names.Glossary, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            PlaceholderText = T("translate.glossary.hint"), Width = 420, Height = 128,
        };
        Describe(_glossary, "translate.glossary.hint");
        var glossaryOptions = Row(_glossary, Button(Names.GlossarySave, "translate.glossary.save", () =>
        {
            vm.SetGlossary(_glossary.Text ?? "");
            return Task.CompletedTask;
        }));
        _frames = Toggle(Names.Frames, "translate.frames", true);
        _placeholders = Toggle(Names.Placeholders, "translate.placeholders");
        _grow = Toggle(Names.Grow, "translate.grow.short", tipKey: "translate.grow");
        _mirror = Toggle(Names.Mirror, "translate.mirror");
        _grow.Click += async (_, _) => await vm.SaveSettingsInBackground(vm.EngineSettings with { Grow = _grow.IsChecked == true });
        var layoutOptions = Row(_frames, _placeholders, _grow, _mirror,
            Button(Names.PreviewPage, "translate.preview", () =>
                vm.Preview(_mirror.IsChecked == true ? PageLayout.Mirror : PageLayout.Translated,
                    _frames.IsChecked == true, _placeholders.IsChecked == true)));

        var exportOptions = Row(Enum.GetValues<TranslateOutput>().Select(output =>
        {
            string key = Names.OutputKey(output);
            return Button(Names.ExportPrefix + key, "translate.export.short." + key, () => Export(output), tipKey: "translate.export." + key);
        }).Append(Button(Names.OpenWork, "translate.openwork", OpenWork)).ToArray());
        _rail = new ActionRail(
        [
            Segment("engine", "settings", EngineChip, engineOptions),
            Segment("glossary", "notes", () => T("translate.rail.glossary"), glossaryOptions),
            Segment("layout", "frame", () => T("translate.rail.layout"), layoutOptions),
            Segment("export", "open", () => T("translate.rail.export"), exportOptions),
        ], prefs) { Name = Names.Rail, CompactWhenOpen = true };
        _rail.ExpandedChanged += () => _rail.Height = _rail.ExpandedIndex == Names.RailGlossary ? 144 : LeafMetrics.RailHeight;

        _status = Label(Names.Status, wrap: true);
        _status.MaxLines = 3;
        _busy = Label(Names.Busy, T("translate.busy"));
        var feedback = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        feedback.Children.Add(_status);
        _working = new BusyMark(prefs, _busy);
        Place(feedback, _working, column: 1);
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"), RowSpacing = 8, Margin = new Thickness(12, 6, 12, 10) };
        root.Children.Add(header);
        Place(root, _body, row: 1);
        Place(root, feedback, row: 2);
        Place(root, _rail, row: 3);
        Content = root;
        RefreshWork();
        RefreshSettings();
        RefreshState();
    }

    public TranslateViewModel ViewModel { get; }
    public UiPrefs? Prefs { get; }
    public bool English { get; }

    /// <summary>Asks a yes / no question (default: a Leaf dialog over the window). Tests replace it.</summary>
    public Func<string, Task<bool>> Confirm { get; set; }
    /// <summary>Chooses files to open (PDF, pictures, work file); empty = cancelled (default: the storage picker).</summary>
    public Func<Task<IReadOnlyList<string>>> PickOpen { get; set; }
    internal bool PickerPending => _picking;

    /// <summary>S6.41 (after agy's review): a file is being picked, or the glossary was typed and not saved.</summary>
    internal bool Holds => _picking || ViewModel.Work is not null && (_glossary.Text ?? "") != ViewModel.GlossaryText;
    /// <summary>Chooses where to save one output, starting from the suggested path; null = cancelled (default: the
    /// storage save picker, which asks before replacing a file).</summary>
    public Func<TranslateOutput, string, Task<string?>> PickSave { get; set; }

    /// <summary>The open / open work / from collection buttons: when the work has unsaved translations, asks
    /// <see cref="Confirm"/> with ShellText "translate.leave" first and does nothing on "no".</summary>
    public Task<bool> ConfirmReplace() => ViewModel.HasUnsaved ? Confirm(T("translate.leave")) : Task.FromResult(true);

    internal static async Task<bool> ConfirmLeave(Control host, string question, Func<string, string> text, UiPrefs? prefs, bool english,
        string titleKey = "translate.confirm.title")
    {
        if (TopLevel.GetTopLevel(host) is not Window owner) return false;
        var dialog = new Window
        {
            Title = text(titleKey), Width = 440, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        };
        dialog[!Window.BackgroundProperty] = Leaf.Res("Page");
        var yes = new LeafButton(LeafButtonKind.Primary, text("translate.confirm.yes"), prefs: prefs, english: english);
        var no = new LeafButton(LeafButtonKind.Secondary, text("translate.confirm.no"), prefs: prefs, english: english)
        {
            IsDefault = true, IsCancel = true,
        };
        yes.Click += (_, _) => dialog.Close(true);
        no.Click += (_, _) => dialog.Close(false);
        var buttons = Row(no, yes);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        dialog.Content = new StackPanel { Margin = new Thickness(20), Spacing = 16, Children = { Label("", question, wrap: true), buttons } };
        return await dialog.ShowDialog<bool>(owner);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ViewModel.WorkChanged += RefreshWork;
        ViewModel.PropertyChanged += OnViewModelChanged;
        RefreshSettings();
        RefreshWork();
        RefreshState();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ViewModel.WorkChanged -= RefreshWork;
        ViewModel.PropertyChanged -= OnViewModelChanged;
        ResetThumbnails();
        base.OnDetachedFromVisualTree(e);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        bool wide = availableSize.Width > 1060;
        if (_wide != wide)
        {
            _wide = wide;
            _pages.Width = wide ? Names.StripWide : Names.StripNarrow;
            foreach (var entry in _entries) RefreshThumbnail(entry);
        }
        return base.MeasureOverride(availableSize);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TranslateViewModel.EngineSettings): RefreshSettings(); break;
            case nameof(TranslateViewModel.GlossaryText): _glossary.Text = ViewModel.GlossaryText; break;
            case nameof(TranslateViewModel.PreviewImage):
            case nameof(TranslateViewModel.PreviewInfo): RefreshPreview(); break;
            case nameof(TranslateViewModel.Busy):
            case nameof(TranslateViewModel.Translating):
            case nameof(TranslateViewModel.Status): RefreshState(); break;
        }
    }

    private void RefreshWork()
    {
        var vm = ViewModel;
        _syncing = true;
        try
        {
            bool hasWork = vm.Work is not null;
            _empty.IsVisible = !hasWork;
            _columns.IsVisible = hasWork;
            if (hasWork && _workActions.Content is null)
            {
                _emptyActions.Content = null;
                _workActions.Content = _openActions;
            }
            else if (!hasWork && _emptyActions.Content is null)
            {
                _workActions.Content = null;
                _emptyActions.Content = _openActions;
            }
            _document.Text = vm.DocumentName;
            ToolTip.SetTip(_document, vm.DocumentName);
            _progress.Text = vm.ProgressText;
            _info.Text = vm.PageInfo;
            ToolTip.SetTip(_info, _info.Text);
            SelectLanguage();
            var marks = vm.PageMarks;
            if (!ReferenceEquals(_shownWork, vm.Work))
            {
                ResetThumbnails();
                _shownWork = vm.Work;
                _glossary.Text = vm.GlossaryText;
                _shownPage = null;
                _entries.Clear();
                if (_shownWork is not null)
                    _entries.AddRange(_shownWork.Pages.Select((page, i) => new PageEntry(i, vm.GetPageItem(page)) { Mark = marks[i] }));
                _pages.ItemsSource = _entries.ToArray();
            }
            int index = hasWork && _entries.Count > 0 ? vm.PageIndex : -1;
            if (_pages.SelectedIndex != index)
            {
                _pages.SelectedIndex = index;
                if (index >= 0) _pages.ScrollIntoView(index);
            }
            for (int i = 0; i < _entries.Count; i++)
            {
                var entry = _entries[i];
                if (entry.Mark == marks[i]) continue;
                entry.Mark = marks[i];
                PaintDot(entry);
            }
            RefreshRows();
        }
        finally { _syncing = false; }
        RefreshPreview();
        RefreshState();
    }

    private void RefreshRows()
    {
        var rows = ViewModel.Rows;
        bool samePage = ReferenceEquals(_shownPage, ViewModel.CurrentPage);
        if (!samePage || _editors.Count != rows.Count || _paragraphs.Children.Count == 0)
        {
            _shownPage = ViewModel.CurrentPage;
            _editors.Clear();
            _paragraphs.Children.Clear();
            if (!samePage) _paragraphScroll.Offset = default;
            if (rows.Count == 0 && _shownPage is not null) _paragraphs.Children.Add(Label("", T("translate.notext")));
            foreach (var row in rows)
            {
                int index = row.Index;
                var pair = TextColumns();
                var issue = new LeafIcon { Name = Names.IssuePrefix + index, Glyph = "warning", English = English, Height = 20, Width = 20 };
                issue[!LeafIcon.ForegroundProperty] = Leaf.Res("Warn");
                var original = new SelectableTextBlock
                {
                    Name = Names.SourcePrefix + index, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Body),
                    VerticalAlignment = VerticalAlignment.Top, TextWrapping = TextWrapping.Wrap,
                };
                original[!SelectableTextBlock.ForegroundProperty] = Leaf.Res("Text");
                var card = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
                card.Children.Add(original);
                Place(card, issue, column: 1);
                var source = new StackPanel { Children = { new LeafCard(card) { Padding = new Thickness(12, 8) } } };
                var target = new TextBox
                {
                    Name = Names.TargetPrefix + index, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                    MinHeight = 48, MaxHeight = 180, VerticalAlignment = VerticalAlignment.Stretch,
                };
                AutomationProperties.SetName(target, string.Format(T("translate.target.n"), index + 1));
                target.TextChanged += (_, _) =>
                {
                    if (!_syncing && !ViewModel.Busy && _editors.Count > index && _editors[index].Target == target)
                        ViewModel.EditTranslation(index, target.Text ?? "", trim: false);
                };
                target.LostFocus += (_, _) =>
                {
                    if (ReferenceEquals(_shownPage, ViewModel.CurrentPage) && _editors.Count > index && _editors[index].Target == target)
                        ViewModel.SetTranslation(index, target.Text ?? "");
                };
                pair.Children.Add(source);
                Place(pair, target, column: 1);
                _paragraphs.Children.Add(pair);
                _editors.Add((original, issue, target));
            }
        }
        foreach (var row in rows)
        {
            var (original, issue, target) = _editors[row.Index];
            if (original.Text != row.Source) original.Text = row.Source;
            if (target.Text != row.Translation) target.Text = row.Translation;
            issue.IsVisible = row.Issues.Count > 0;
            string reason = ViewModel.IssueText(row.Issues);
            AutomationProperties.SetName(issue, reason);
            ToolTip.SetTip(issue, reason);
        }
    }

    private Control BuildPageEntry(PageEntry? entry)
    {
        if (entry is null) return new Border();
        var dot = new Border { Name = Names.DotPrefix + entry.Index, Width = 9, Height = 9, CornerRadius = new CornerRadius(5) };
        var number = Label("", (entry.Index + 1).ToString());
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { dot, number } };
        var image = new Image { Height = 62, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center };
        var item = new StackPanel { Spacing = 4, Children = { row, image } };
        AutomationProperties.SetName(item, string.Format(T("translate.page.n"), entry.Index + 1));
        item.AttachedToVisualTree += (_, _) =>
        {
            entry.Dot = dot;
            entry.Thumbnail = image;
            PaintDot(entry);
            RefreshThumbnail(entry);
        };
        item.DetachedFromVisualTree += (_, _) =>
        {
            if (entry.Thumbnail != image) return;
            entry.Dot = null;
            entry.Thumbnail = null;
            entry.Requested = false;
            image.Source = null;
        };
        return item;
    }

    private void PaintDot(PageEntry entry)
    {
        if (entry.Dot is not { } dot) return;
        var (key, color) = entry.Mark switch
        {
            '∅' => ("none", "Border"),
            '✓' => ("done", "Success"),
            '⚠' => ("check", "Warn"),
            _ => ("todo", "Muted"),
        };
        dot[!Border.BackgroundProperty] = Leaf.Res(color);
        Describe(dot, "translate.mark." + key);
    }

    private void RefreshThumbnail(PageEntry entry)
    {
        if (entry.Thumbnail is not { } image) return;
        image.IsVisible = _wide;
        if (!_wide || ViewModel.Busy || entry.Requested || !this.IsAttachedToVisualTree()) return;
        _thumbnails ??= new ThumbnailCache(ViewModel.Services.Engine, ViewModel.Services.ImageAlgo);
        entry.Requested = true;
        _ = SetThumbnail(entry, image, _thumbnails);
    }

    private async Task SetThumbnail(PageEntry entry, Image image, ThumbnailCache cache)
    {
        var bitmap = await cache.Get(entry.Item);
        if (ReferenceEquals(_thumbnails, cache) && ReferenceEquals(entry.Thumbnail, image)) image.Source = bitmap;
    }

    private void ResetThumbnails()
    {
        foreach (var entry in _entries)
        {
            if (entry.Thumbnail is { } image) image.Source = null;
            entry.Requested = false;
        }
        _thumbnails?.Dispose();
        _thumbnails = null;
    }

    private void RefreshSettings()
    {
        var settings = ViewModel.EngineSettings;
        _manual.IsChecked = settings.Kind == TranslateEngineSettings.Manual;
        _local.IsChecked = settings.Kind == TranslateEngineSettings.Local;
        _url.Text = settings.Url;
        _model.Text = settings.Model;
        _grow.IsChecked = settings.Grow;
        SelectLanguage();
        _rail.Refresh();
    }

    private void SelectLanguage()
    {
        if (_languages.TryGetValue(ViewModel.TargetLang, out var radio)) radio.IsChecked = true;
    }

    private void RefreshPreview()
    {
        _previewImage.Source = ViewModel.PreviewImage;
        _previewInfo.Text = ViewModel.PreviewInfo;
        _preview.IsVisible = _previewImage.Source is not null;
        _textColumns.IsVisible = !_preview.IsVisible;
    }

    private void RefreshState()
    {
        var vm = ViewModel;
        bool idle = !vm.Busy && !_picking;
        _working.Set(vm.Busy, vm.Finished);
        string status = vm.Status;
        if (_status.Text != status)
        {
            _status.Text = status;
            ToolTip.SetTip(_status, status);
        }
        _stop.IsVisible = vm.Translating;
        _translateActions.IsVisible = !vm.Translating;
        _all.IsEnabled = _thisPage.IsEnabled = _ocr.IsEnabled = idle && vm.CurrentPage is not null;
        _open.IsEnabled = idle;
        _fromCollection.IsEnabled = idle && vm.CanOpenFromCollection;
        foreach (var radio in _languages.Values) radio.IsEnabled = idle;
        foreach (var (_, _, target) in _editors) target.IsReadOnly = !idle;
        _rail.IsEnabled = idle;
        _rail.Segments[Names.RailGlossary].Options.IsEnabled = _rail.Segments[Names.RailLayout].Options.IsEnabled = vm.Work is not null;
        foreach (var button in ((Panel)_rail.Segments[Names.RailExport].Options).Children.OfType<LeafButton>())
            button.IsEnabled = button.Name == Names.OpenWork || vm.Work is not null;
        if (!vm.Busy)
            foreach (var entry in _entries) RefreshThumbnail(entry);
    }

    private TranslateEngineSettings ReadSettings() => ViewModel.EngineSettings with
    {
        Kind = _local.IsChecked == true ? TranslateEngineSettings.Local : TranslateEngineSettings.Manual,
        Url = _url.Text ?? "", Model = _model.Text ?? "",
    };

    private async Task TestEngine()
    {
        string model = _model.Text ?? "";
        var models = await ViewModel.TestEngine(ReadSettings());
        _model.ItemsSource = models;
        _model.Text = model.Length == 0 ? models.FirstOrDefault() ?? "" : model;
    }

    private string EngineChip() => ViewModel.EngineSettings.Kind == TranslateEngineSettings.Local
        ? string.Format(T("translate.engine.chip.local"), ViewModel.EngineSettings.Model is { Length: > 0 } model
            ? model : T("translate.engine.defaultmodel"))
        : T("translate.engine.chip.manual");

    private Task Open() => Pick(async current =>
    {
        if (!await ConfirmReplace() || !current()) return;
        var paths = await PickOpen();
        if (!current()) return;
        if (paths.Count == 1 && paths[0].EndsWith(TranslateFiles.Extension(TranslateOutput.Work), StringComparison.OrdinalIgnoreCase))
            await ViewModel.OpenWork(paths[0]);
        else if (paths.Count > 0)
            await ViewModel.OpenSources(paths);
    });

    private Task OpenWork() => Pick(async current =>
    {
        if (!await ConfirmReplace() || !current()) return;
        _workOnlyPicker = true;
        try
        {
            if ((await PickOpen()).FirstOrDefault() is { } path && current()) await ViewModel.OpenWork(path);
        }
        finally { _workOnlyPicker = false; }
    });

    private Task Export(TranslateOutput kind) => Pick(async current =>
    {
        if (ViewModel.Work is not null && await PickSave(kind, ViewModel.SuggestedPath(kind)) is { } path && current())
            await ViewModel.Export(kind, path);
    });

    private async Task Pick(Func<Func<bool>, Task> operation)
    {
        if (_picking || ViewModel.Busy) return;
        _picking = true;
        var current = ViewContinuation.Capture(this, () => ViewModel.Work);
        // Keep the active control in place until the picker is actually shown.
        try { await operation(current); }
        catch (Exception ex) { if (current()) ViewModel.ReportPickerError(ex); }
        finally
        {
            _picking = false;
            RefreshState();
        }
    }

    private async Task<IReadOnlyList<string>> PickFiles(bool workOnly)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage) return [];
        string workPattern = "*" + TranslateFiles.Extension(TranslateOutput.Work);
        var work = new FilePickerFileType(T("translate.openwork")) { Patterns = [workPattern] };
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = T(workOnly ? "translate.openwork" : "translate.pick.open"), AllowMultiple = !workOnly,
            FileTypeFilter = workOnly ? [work] :
                [new FilePickerFileType(T("translate.pick.open"))
                {
                    Patterns = SourceList.SupportedInputs.Select(ext => "*" + ext).Append(workPattern).ToArray(),
                }, work],
        });
        return files.Select(file => file.TryGetLocalPath()).OfType<string>().ToArray();
    }

    private async Task<string?> SaveFile(TranslateOutput kind, string suggested)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } storage) return null;
        string label = T("translate.export." + Names.OutputKey(kind));
        string extension = TranslateFiles.Extension(kind);
        string? directory = Path.GetDirectoryName(suggested);
        var options = new FilePickerSaveOptions
        {
            Title = string.Format(T("translate.pick.save"), label), SuggestedFileName = Path.GetFileName(suggested),
            DefaultExtension = extension[1..],
            ShowOverwritePrompt = kind is TranslateOutput.Markdown or TranslateOutput.Text or TranslateOutput.Work,
            FileTypeChoices = [new FilePickerFileType(label) { Patterns = ["*" + extension] }],
        };
        if (!string.IsNullOrEmpty(directory))
            options.SuggestedStartLocation = await storage.TryGetFolderFromPathAsync(directory);
        return (await storage.SaveFilePickerAsync(options))?.TryGetLocalPath();
    }

    private RailSegment Segment(string id, string glyph, Func<string> status, Control options) =>
        new(id, T("translate.rail." + id), new LeafIcon { Glyph = glyph, Width = 22, Height = 22, English = English }, status, options);

    private LeafButton Button(string name, string key, Func<Task> action, LeafButtonKind kind = LeafButtonKind.Secondary, string? tipKey = null)
    {
        var button = new LeafButton(kind, T(key), prefs: Prefs, english: English) { Name = name };
        if (tipKey is not null) ToolTip.SetTip(button, T(tipKey));
        button.Click += async (_, _) => await action();
        return button;
    }

    private CheckBox Toggle(string name, string key, bool value = false, string? tipKey = null)
    {
        var box = new CheckBox { Name = name, Content = T(key), IsChecked = value, MinHeight = 40, Padding = new Thickness(3, 0) };
        Describe(box, tipKey ?? key);
        return box;
    }

    private RadioButton Radio(string name, string key, string group)
    {
        var radio = new RadioButton { Name = name, Content = T(key), GroupName = group, MinHeight = 40 };
        Describe(radio, key);
        return radio;
    }

    private void Describe(Control control, string key)
    {
        string text = T(key);
        ToolTip.SetTip(control, text);
        AutomationProperties.SetName(control, text);
    }

    private static TextBlock Label(string name, string text = "", double size = LeafMetrics.Body, bool wrap = false)
    {
        var label = new TextBlock
        {
            Text = text, [!TextBlock.FontSizeProperty] = LeafType.Of(size), VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        };
        if (name.Length > 0) label.Name = name;
        label[!TextBlock.ForegroundProperty] = Leaf.Res("Text");
        return label;
    }

    private static Grid TextColumns() => new() { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 12 };

    private static StackPanel Row(params Control[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        foreach (var child in children) row.Children.Add(child);
        return row;
    }

    private static void Place(Grid grid, Control control, int row = 0, int column = 0)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        grid.Children.Add(control);
    }

    private string T(string key) => _text(key);
}
