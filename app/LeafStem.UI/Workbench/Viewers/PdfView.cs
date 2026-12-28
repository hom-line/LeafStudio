using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using DuplexScanPDF.Shell.UI.Design;

namespace LeafStem.UI.Workbench;

/// <summary>S6.81 (spec _handoff/S6_81_PDF_MEDIA_SPEC_zh_TW.md, P1-P5 A): a PDF, only read, drawn by the PDF engine. Its pages one after
/// another (P1), 縮圖 on the left, the page number to type, 適合寬度, 適合整頁, 放大, 縮小 and Ctrl+wheel; 搜尋 through all its pages
/// with the places listed and framed (P2); 這頁的文字 to select and copy (P3); 目錄 when it has bookmarks (P4).</summary>
internal sealed class PdfView : DockPanel
{
    public const string ViewName = "WorkbenchPdf", PageBoxName = "WorkbenchPdfPage", OfName = "WorkbenchPdfOf", FitWidthName = "WorkbenchPdfFitWidth",
        FitPageName = "WorkbenchPdfFitPage", InName = "WorkbenchPdfIn", OutName = "WorkbenchPdfOut", ZoomName = "WorkbenchPdfZoom",
        FindBoxName = "WorkbenchPdfFindBox", FindName = "WorkbenchPdfFind", SaidName = "WorkbenchPdfSaid", TextName = "WorkbenchPdfText",
        TextPanelName = "WorkbenchPdfTextPanel", ThumbsName = "WorkbenchPdfThumbs", OutlineName = "WorkbenchPdfOutline", ResultsName = "WorkbenchPdfResults",
        ThumbsTabName = "WorkbenchPdfThumbsTab", OutlineTabName = "WorkbenchPdfOutlineTab", ResultsTabName = "WorkbenchPdfResultsTab";
    public const int ThumbWidth = 110, ThumbsKept = 300;

    private readonly Func<string, string> _t;
    private readonly bool _english;
    private readonly PdfPages _pages = new();
    private readonly TextBox _pageBox, _findBox;
    private readonly TextBlock _of, _zoomText, _said;
    private readonly LeafButton _find, _textButton, _outlineTab;
    private readonly ListBox _thumbs, _outline, _results;
    private readonly ContentControl _side = new();
    private readonly Border _textPanel;
    private readonly TextEditor _text;
    private readonly AvaloniaList<PdfHit> _hits = new();
    private readonly Dictionary<int, Bitmap> _thumbBitmaps = new();
    private readonly Dictionary<int, IReadOnlyList<PdfRun>> _runs = new();
    private readonly HashSet<int> _thumbsWanted = new();
    private int _textAsk;
    private string? _path, _query;
    private IPdfSource? _source;
    private PdfViewFacts? _facts;
    private CancellationTokenSource? _finding;
    private Task _thumbing = Task.CompletedTask;
    private int _serial, _jumps;
    private bool _quiet;

    public PdfView(Func<string, string> t, UiPrefs? prefs, bool english)
    {
        (_t, _english) = (t, english);
        Name = ViewName;
        AutomationProperties.SetName(this, t("workbench.pdf"));
        LeafButton Word(string name, string key, Action click)
        {
            var b = new LeafButton(LeafButtonKind.Secondary, t(key), prefs: prefs, english: english) { Name = name };
            b.Click += (_, _) => click();
            return b;
        }
        TextBlock Small(string name)
        {
            var b = new TextBlock { Name = name, VerticalAlignment = VerticalAlignment.Center, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
            b[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
            return b;
        }
        _pageBox = new TextBox { Name = PageBoxName, Width = 64, HorizontalContentAlignment = HorizontalAlignment.Right };
        AutomationProperties.SetName(_pageBox, t("workbench.pdf.pagebox"));
        _pageBox.AddHandler(KeyDownEvent, (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; TypedPage(); } }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _of = Small(OfName);
        _zoomText = Small(ZoomName);
        _findBox = new TextBox { Name = FindBoxName, Width = 200, PlaceholderText = t("workbench.pdf.findbox") };
        AutomationProperties.SetName(_findBox, t("workbench.pdf.findbox"));
        _findBox.AddHandler(KeyDownEvent, (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; _ = Find(); } }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _find = Word(FindName, "workbench.pdf.find", () => _ = Find());
        _textButton = Word(TextName, "workbench.pdf.text", () => ShowText(!_textPanel!.IsVisible));
        _said = Small(SaidName);
        AutomationProperties.SetLiveSetting(_said, AutomationLiveSetting.Polite);
        var bar = new WrapPanel
        {
            ItemSpacing = 6, LineSpacing = 4, Margin = new Thickness(12, 6),
            Children = { _pageBox, _of, Word(FitWidthName, "workbench.pdf.fitwidth", () => { _pages.FitWidth(); ShowZoom(); }),
                Word(FitPageName, "workbench.pdf.fitpage", () => { _pages.FitPage(); ShowZoom(); }),
                Word(InName, "workbench.image.in", () => { _pages.SetZoom(_pages.Zoom * 1.25); ShowZoom(); }),
                Word(OutName, "workbench.image.out", () => { _pages.SetZoom(_pages.Zoom / 1.25); ShowZoom(); }), _zoomText,
                _findBox, _find, _textButton, _said },
        };
        SetDock(bar, Dock.Top);

        _thumbs = new ListBox { Name = ThumbsName, ItemsSource = Array.Empty<int>(), ItemTemplate = new FuncDataTemplate<int>((_, _) => new Thumb(this)) };
        AutomationProperties.SetName(_thumbs, t("workbench.pdf.thumbs"));
        _thumbs.SelectionChanged += (_, _) => { if (!_quiet && _thumbs.SelectedItem is int page) _pages.GoTo(page); };
        _outline = new ListBox { Name = OutlineName, ItemTemplate = new FuncDataTemplate<PdfMark>((m, _) => m is null ? new TextBlock() : new TextBlock
        {
            Text = m.Title, Margin = new Thickness(Math.Max(0, m.Level - 1) * 12, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
        }) };
        AutomationProperties.SetName(_outline, t("workbench.pdf.outline"));
        _outline.SelectionChanged += (_, _) => { if (_outline.SelectedItem is PdfMark m && m.Page >= 0) _pages.GoTo(m.Page); };
        _results = new ListBox { Name = ResultsName, ItemsSource = _hits, ItemTemplate = new FuncDataTemplate<PdfHit>((h, _) => h is null ? new TextBlock() : new TextBlock
        {
            Text = string.Format(CultureInfo.InvariantCulture, t("workbench.pdf.hit"), h.Page + 1, h.Around), TextWrapping = TextWrapping.Wrap,
        }) };
        AutomationProperties.SetName(_results, t("workbench.pdf.results"));
        _results.SelectionChanged += (_, _) => { if (_results.SelectedItem is PdfHit h) _ = Jump(h); };
        var thumbsTab = Word(ThumbsTabName, "workbench.pdf.thumbs", () => _side.Content = _thumbs);
        _outlineTab = Word(OutlineTabName, "workbench.pdf.outline", () => _side.Content = _outline);
        _outlineTab.IsVisible = false;
        var resultsTab = Word(ResultsTabName, "workbench.pdf.results", () => _side.Content = _results);
        var tabs = new WrapPanel { ItemSpacing = 4, LineSpacing = 4, Margin = new Thickness(6), Children = { thumbsTab, _outlineTab, resultsTab } };
        var side = new DockPanel { Width = 200, Children = { tabs, _side } };
        SetDock(tabs, Dock.Top);
        var sideLine = new Border { BorderThickness = new Thickness(0, 0, 1, 0), Child = side };
        sideLine[!Border.BorderBrushProperty] = Leaf.Res("Border");
        SetDock(sideLine, Dock.Left);
        _side.Content = _thumbs;

        _text = new TextEditor
        {
            IsReadOnly = true, ShowLineNumbers = false, WordWrap = true, Document = new TextDocument(), FontFamily = CodeView.Font,
            [!TextEditor.FontSizeProperty] = LeafType.Of(LeafMetrics.Body),
        };
        _text[!TextEditor.BackgroundProperty] = Leaf.Res("Card");
        _text[!TextEditor.ForegroundProperty] = Leaf.Res("Text");
        AutomationProperties.SetName(_text, t("workbench.pdf.text"));
        _textPanel = new Border { Name = TextPanelName, Width = 320, BorderThickness = new Thickness(1, 0, 0, 0), Child = _text, IsVisible = false };
        _textPanel[!Border.BorderBrushProperty] = Leaf.Res("Border");
        SetDock(_textPanel, Dock.Right);

        _pages.PageChanged += page =>
        {
            _pageBox.Text = (page + 1).ToString(CultureInfo.InvariantCulture);
            _quiet = true;
            _thumbs.SelectedItem = page;
            _quiet = false;
            if (_textPanel.IsVisible) _ = TextLater();
        };
        _pages.Zoomed += ShowZoom;
        Children.Add(bar);
        Children.Add(sideLine);
        Children.Add(_textPanel);
        Children.Add(_pages);
    }

    // for the tests
    public string? Path => _path;
    public PdfViewFacts? Facts => _facts;
    internal PdfPages Pages => _pages;
    public IReadOnlyList<PdfHit> Hits => _hits;
    public Task Finding { get; private set; } = Task.CompletedTask;
    public Task Outlining { get; private set; } = Task.CompletedTask;
    public Task Texting { get; private set; } = Task.CompletedTask;
    public Task Thumbing => _thumbing;
    public string Said => _said.Text ?? "";
    public string PageText => _text.Document.Text;
    public bool TextShown => _textPanel.IsVisible;
    public bool OutlineShown => _outlineTab.IsVisible;
    public IReadOnlyList<PdfMark> Marks => _outline.ItemsSource as IReadOnlyList<PdfMark> ?? [];
    public IReadOnlyCollection<int> Thumbs => _thumbBitmaps.Keys;
    internal ListBox ThumbList => _thumbs;
    internal ListBox OutlineList => _outline;
    internal ListBox ResultList => _results;
    public object? SideShown => _side.Content;

    public void Show(string path, IPdfSource source, PdfViewFacts facts)
    {
        Clear();
        (_path, _source, _facts) = (path, source, facts);
        int serial = _serial;
        _of.Text = string.Format(CultureInfo.InvariantCulture, _t("workbench.pdf.of"), facts.Pages);
        _pageBox.Text = "1";
        _thumbs.ItemsSource = Enumerable.Range(0, facts.Pages).ToList();
        _pages.Show(path, source, facts.Sizes);
        ShowZoom();
        Outlining = Outline();

        async Task Outline()
        {
            IReadOnlyList<PdfMark> marks;
            try { marks = await Task.Run(() => source.Outline(path)); }
            catch (Exception e) when (e is ViewerProblem or IOException or InvalidOperationException or ArgumentException) { marks = []; }
            if (serial != _serial) return;
            _outline.ItemsSource = marks.ToList();
            _outlineTab.IsVisible = marks.Count > 0;
        }
    }

    public void Clear()
    {
        _serial++;
        _finding?.Cancel();
        _finding = null;
        (_path, _source, _facts, _query) = (null, null, null, null);
        _pages.Clear();
        _hits.Clear();
        _runs.Clear();
        _thumbsWanted.Clear();
        foreach (var (page, bitmap) in _thumbBitmaps) Forget(page, bitmap);
        _thumbBitmaps.Clear();
        _thumbs.ItemsSource = Array.Empty<int>();
        _outline.ItemsSource = Array.Empty<PdfMark>();
        _outlineTab.IsVisible = false;
        _side.Content = _thumbs;
        _text.Document = new TextDocument();
        _said.Text = "";
        _find.SetText(_t("workbench.pdf.find"), _english);
    }

    private void ShowZoom() => _zoomText.Text = Math.Round(_pages.Zoom * 100).ToString(CultureInfo.InvariantCulture) + "%";

    private void TypedPage()
    {
        if (_facts is null) return;
        if (int.TryParse(_pageBox.Text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= 1 && n <= _facts.Pages) _pages.GoTo(n - 1);
        else
        {
            _said.Text = string.Format(CultureInfo.InvariantCulture, _t("workbench.pdf.nopage"), _facts.Pages);
            _pageBox.Text = (_pages.Current + 1).ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>搜尋: through every page, the places listed as they are found; pressed again while it looks: it stops.</summary>
    private Task Find()
    {
        if (_finding is { } running)
        {
            running.Cancel();
            return Finding;
        }
        string query = _findBox.Text?.Trim() ?? "";
        if (_path is not { } path || _source is not { } source || _facts is not { } facts || PdfFind.Squeeze(query).Text.Length == 0) return Task.CompletedTask;
        var stop = _finding = new CancellationTokenSource();
        int serial = _serial;
        _query = query;
        _hits.Clear();
        _pages.Mark(-1, []);
        _side.Content = _results;
        _find.SetText(_t("workbench.pdf.stop"), _english);
        return Finding = Run();

        async Task Run()
        {
            bool full = false;
            try
            {
                for (int page = 0; page < facts.Pages && !stop.IsCancellationRequested; page++)
                {
                    _said.Text = string.Format(CultureInfo.InvariantCulture, _t("workbench.pdf.searching"), page + 1, facts.Pages);
                    int p = page, room = PdfFind.MostHits - _hits.Count;
                    var found = await Task.Run(() =>
                    {
                        try { return PdfFind.InPage(p, source.Text(path, p), query, room); }
                        catch (Exception e) when (e is ViewerProblem or IOException or InvalidOperationException or ArgumentException) { return []; }
                    });
                    if (serial != _serial || stop.IsCancellationRequested) return;
                    bool first = _hits.Count == 0;
                    _hits.AddRange(found);
                    if (first && _hits.Count > 0) _results.SelectedIndex = 0;
                    if (_hits.Count >= PdfFind.MostHits) { full = true; break; }
                }
            }
            finally
            {
                if (serial == _serial)
                {
                    _finding = null;
                    _find.SetText(_t("workbench.pdf.find"), _english);
                    _said.Text = stop.IsCancellationRequested ? _t("workbench.pdf.cancelled")
                        : full ? string.Format(CultureInfo.InvariantCulture, _t("workbench.pdf.many"), PdfFind.MostHits)
                        : _hits.Count == 0 ? _t("workbench.pdf.none") : string.Format(CultureInfo.InvariantCulture, _t("workbench.pdf.found"), _hits.Count);
                }
            }
        }
    }

    /// <summary>To a place found: its page, and the place framed (from the page's runs of text).</summary>
    private async Task Jump(PdfHit hit)
    {
        if (_path is not { } path || _source is not { } source || _query is not { } query) return;
        int serial = _serial, jump = ++_jumps;          // a newer jump (or another file) wins
        _pages.GoTo(hit.Page);
        _runs.TryGetValue(hit.Page, out var known);
        List<(double X, double Y, double W, double H)> boxes;
        try
        {
            (known, boxes) = await Task.Run(() =>
            {
                var runs = known ?? source.Runs(path, hit.Page);
                return (runs, PdfFind.Boxes(runs, query, hit.Nth));
            });
        }
        catch (Exception e) when (e is ViewerProblem or IOException or InvalidOperationException or ArgumentException) { (known, boxes) = ([], []); }
        if (serial != _serial || jump != _jumps) return;
        if (_runs.Count >= 32) _runs.Clear();          // the runs of the pages last found on, not of all
        _runs[hit.Page] = known;
        _pages.Mark(hit.Page, boxes);
        if (boxes.Count > 0) _pages.GoTo(hit.Page, boxes.Min(b => b.Y));
    }

    /// <summary>The page's text a moment after the page stops changing (not for each page scrolled past).</summary>
    private async Task TextLater()
    {
        int ask = ++_textAsk;
        await Task.Delay(150);
        if (ask == _textAsk && _textPanel.IsVisible) Texting = LoadText();
    }

    private void ShowText(bool on)
    {
        _textPanel.IsVisible = on;
        if (on) Texting = LoadText();
    }

    /// <summary>S6.83n (P5 A): the text of the page shown, read off this thread ("" when it has none or cannot be read).</summary>
    public async Task<string> CurrentPageText()
    {
        if (_path is not { } path || _source is not { } source) return "";
        int page = _pages.Current;
        try { return (await Task.Run(() => source.Text(path, page))).Trim(); }
        catch (Exception e) when (e is ViewerProblem or IOException or InvalidOperationException or ArgumentException) { return ""; }
    }

    /// <summary>這頁的文字: the current page's text, to select and copy.</summary>
    private async Task LoadText()
    {
        if (_path is not { } path || _source is not { } source) return;
        int serial = _serial, page = _pages.Current;
        string text;
        try { text = await Task.Run(() => source.Text(path, page)); }
        catch (Exception e) when (e is ViewerProblem or IOException or InvalidOperationException or ArgumentException) { text = ""; }
        if (serial != _serial || page != _pages.Current) return;
        _text.Document = new TextDocument(text.Trim().Length == 0 ? _t("workbench.pdf.notext") : text);
    }

    /// <summary>A thumbnail is shown: its picture, drawn small after the pages in view (at most <see cref="ThumbsKept"/> kept).</summary>
    private void WantThumb(int page, Image image)
    {
        if (_thumbBitmaps.TryGetValue(page, out var b)) { image.Source = b; return; }
        image.Source = null;
        _thumbsWanted.Add(page);
        if (_thumbing.IsCompleted || _thumbingFor != _serial) _thumbing = DrawThumbs();
    }

    private async Task DrawThumbs()
    {
        int serial = _serial;
        _thumbingFor = serial;
        while (_thumbsWanted.Count > 0 && serial == _serial && _path is { } path && _source is { } source && _facts is { } facts)
        {
            await _pages.Drawing;          // the pages in view first
            if (serial != _serial || _thumbsWanted.Count == 0) break;
            int page = _thumbsWanted.OrderBy(p => Math.Abs(p - _pages.Current)).First();
            _thumbsWanted.Remove(page);
            if (page >= facts.Sizes.Count || _thumbBitmaps.ContainsKey(page)) continue;
            var size = facts.Sizes[page];
            int w = ThumbWidth, h = Math.Clamp((int)(ThumbWidth * size.Height / Math.Max(1, size.Width)), 1, ThumbWidth * 4);
            Bitmap? bitmap;
            try { bitmap = await Task.Run(() => PdfPages.ToBitmap(source.Render(path, page, w, h))); }
            catch (Exception e) when (e is ViewerProblem or IOException or InvalidOperationException or ArgumentException) { bitmap = null; }
            if (serial != _serial) { bitmap?.Dispose(); break; }
            if (bitmap is null) continue;
            if (_thumbBitmaps.ContainsKey(page)) { bitmap.Dispose(); continue; }
            if (_thumbBitmaps.Count >= ThumbsKept)
            {
                int far = _thumbBitmaps.Keys.OrderByDescending(p => Math.Abs(p - _pages.Current)).First();
                Forget(far, _thumbBitmaps[far]);
                _thumbBitmaps.Remove(far);
            }
            _thumbBitmaps[page] = bitmap;
            ThumbDrawn?.Invoke(page);
        }
        if (serial != _serial && _thumbingFor != _serial && _thumbsWanted.Count > 0) _thumbing = DrawThumbs();          // another file asked while this one ended
    }

    private int _thumbingFor = -1;

    /// <summary>A thumbnail let go: no line shows it any more, then it is freed.</summary>
    private void Forget(int page, Bitmap bitmap)
    {
        ThumbGone?.Invoke(bitmap);
        bitmap.Dispose();
    }

    private event Action<int>? ThumbDrawn;
    private event Action<Bitmap>? ThumbGone;

    /// <summary>One line of 縮圖: the page small, its number under it.</summary>
    private sealed class Thumb : StackPanel
    {
        private readonly PdfView _view;
        private readonly Image _image = new() { Width = ThumbWidth, Stretch = Stretch.Uniform };
        private readonly TextBlock _number = new() { HorizontalAlignment = HorizontalAlignment.Center };

        public Thumb(PdfView view)
        {
            _view = view;
            Spacing = 2;
            Margin = new Thickness(0, 4);
            HorizontalAlignment = HorizontalAlignment.Center;
            Children.Add(_image);
            Children.Add(_number);
            DataContextChanged += (_, _) => Ask();
            AttachedToVisualTree += (_, _) => { _view.ThumbDrawn += Drawn; _view.ThumbGone += Gone; Ask(); };
            DetachedFromVisualTree += (_, _) => { _view.ThumbDrawn -= Drawn; _view.ThumbGone -= Gone; };
        }

        private void Ask()
        {
            if (DataContext is not int page || VisualRoot is null) return;
            _number.Text = (page + 1).ToString(CultureInfo.InvariantCulture);
            _view.WantThumb(page, _image);
        }

        private void Gone(Bitmap bitmap)
        {
            if (ReferenceEquals(_image.Source, bitmap)) _image.Source = null;
        }

        private void Drawn(int page)
        {
            if (DataContext is int mine && mine == page && _view._thumbBitmaps.TryGetValue(page, out var b)) _image.Source = b;
        }
    }
}
