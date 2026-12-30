using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DuplexScanPDF.Notes.UI.Views;
using DuplexScanPDF.Shell.UI.Design;
using LeafStem.UI.Controls;
using LeafStem.UI.Workbench;
using DuplexScanPDF.Notes.Markdown;
using DuplexScanPDF.Notes.UI.ViewModels;

namespace DuplexScanPDF.Notes.UI.Controls;

/// <summary>LN2 (E4 A): a Markdown note laid out for reading: headings, bold/italic/strike, ==highlight==, lists, quotes,
/// 8 kinds of callout, tables, rules, code boxes (S6.83k), clickable task boxes, [[links]] and #tags, local pictures
/// (<c>![[picture|400]]</c>) and <c>![[note]]</c> embeds (one level, at most 20). Pictures from the web are never loaded
/// (only their name shows). The text comes from <see cref="NoteDetailViewModel.ReadingText"/>.</summary>
public sealed class MdReadingView : StackPanel
{
    public const int MaxChars = 300_000, MaxEmbeds = 20, MaxPictures = 60;
    public const string LinkClass = "mdlink", TagClass = "mdtag", TaskName = "MdTask", PictureName = "MdPicture", EmbedName = "MdEmbed";
    private NoteDetailViewModel? _vm;
    private UiPrefs? _prefs;
    private int _built = -1, _embeds, _pictures;
    private readonly bool _nested;
    private string? _text;

    public MdReadingView() : this(false) { }
    private MdReadingView(bool nested) { _nested = nested; Spacing = LeafMetrics.S2; }

    /// <summary>The note being read (for links, tasks, pictures). Tests read what was laid out from the children.</summary>
    public NoteDetailViewModel? Note => _vm;
    /// <summary>How many times it was laid out (tests).</summary>
    public int Builds { get; private set; }
    /// <summary>Pictures and embeds still loading (tests).</summary>
    public int Pending { get; private set; }

    private string Lang => _vm?.Language ?? _prefs?.Language ?? DuplexScanPDF.Dsp.ShellText.Zh;
    private string T(string key) => NotesText.Get(Lang, key);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_nested) return;
        if (_vm is not null) _vm.ReadingChanged -= Rebuild;
        _vm = DataContext as NoteDetailViewModel;
        if (_vm is not null) _vm.ReadingChanged += Rebuild;
        _built = -1;
        Rebuild();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _prefs = NotesScreenLeaf.Prefs(this);
        if (!_nested) { _built = -1; Rebuild(); }
    }

    private void Rebuild()
    {
        if (_nested || _vm is null || !IsVisible && _built >= 0) return;
        if (_built == _vm.ReadingVersion && ReferenceEquals(_text, _vm.ReadingText)) return;
        _built = _vm.ReadingVersion;
        _text = _vm.ReadingText;
        Build(_text, allowEmbeds: true);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty && IsVisible) Rebuild();
    }

    private void Build(string text, bool allowEmbeds)
    {
        Children.Clear();
        _embeds = 0;
        _pictures = 0;
        Builds++;
        var blocks = MdBlocks.Parse(text, MaxChars);
        foreach (var b in blocks) Children.Add(Block(b, allowEmbeds));
        if (text.Length > MaxChars) Children.Add(Muted(T("md.read.too_long")));
        if (blocks.Count == 0 && !_nested) Children.Add(Muted(T("md.read.empty")));
    }

    // ------------------------------------------------------------ blocks
    private Control Block(MdBlock b, bool allowEmbeds) => b.Kind switch
    {
        MdBlockKind.Heading => Heading(b),
        MdBlockKind.ListItem => ListItem(b),
        MdBlockKind.Quote => Boxed(b.Children, null, "", allowEmbeds),
        MdBlockKind.Callout => Boxed(b.Children, b.Text, b.CalloutKind, allowEmbeds),
        MdBlockKind.Code => new CodeBox(b.Text, b.Language, editing: false, k => NotesText.Get(Lang, k), () => _prefs?.CodeAutoDetect ?? true),
        MdBlockKind.Math => Mono(b.Text),
        MdBlockKind.Table => Table(b),
        MdBlockKind.Rule => new Border { Height = 1, Margin = new Thickness(0, 6), [!Border.BackgroundProperty] = this.GetResourceObservable("NcBorder").ToBinding() },
        MdBlockKind.Embed => Embed(b, allowEmbeds),
        _ => Paragraph(b.Text, 14),
    };

    private Control Heading(MdBlock b)
    {
        var t = Paragraph(b.Text, b.Level switch { 1 => 22, 2 => 19, 3 => 17, _ => 15 });
        t.FontWeight = FontWeight.SemiBold;
        t.Margin = new Thickness(0, b.Level <= 2 ? 8 : 4, 0, 2);
        return t;
    }

    private Control ListItem(MdBlock b)
    {
        var row = new DockPanel { Margin = new Thickness(18 * Math.Min(b.Level, 8), 0, 0, 0) };
        if (b.Task is { } done)
        {
            var box = new CheckBox { Name = TaskName, IsChecked = done, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Top, Tag = b.Line };
            box.IsEnabled = _vm is { IsWindowCopy: false } && !_nested;
            box.Click += (_, _) => _vm?.ToggleTask(b.Line);
            ToolTip.SetTip(box, T("md.task.tip"));
            DockPanel.SetDock(box, Dock.Left);
            row.Children.Add(box);
        }
        else
        {
            var mark = new TextBlock { Text = b.Ordered ? b.Marker : "•", Margin = new Thickness(0, 0, 8, 0), MinWidth = 14 };
            mark.Bind(TextBlock.FontSizeProperty, mark.GetResourceObservable("LeafFont14"));
            DockPanel.SetDock(mark, Dock.Left);
            row.Children.Add(mark);
        }
        var body = Paragraph(b.Text, 14);
        if (b.Task == true) body.Opacity = 0.65;
        row.Children.Add(body);
        return row;
    }

    private Control Boxed(IReadOnlyList<MdBlock> children, string? title, string kind, bool allowEmbeds)
    {
        var inner = new StackPanel { Spacing = LeafMetrics.S2 };
        if (title is not null)
        {
            string head = title.Length > 0 ? title : T("md.callout." + kind.ToLowerInvariant()) is { Length: > 0 } k && !k.StartsWith("md.callout.", StringComparison.Ordinal) ? k : kind;
            var t = Paragraph(head, 14);
            t.FontWeight = FontWeight.SemiBold;
            t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable(kind.ToLowerInvariant() is "warning" or "danger" or "bug" or "caution" ? "NcWarn" : "NcAccent"));
            inner.Children.Add(t);
        }
        foreach (var c in children) inner.Children.Add(Block(c, allowEmbeds));
        var border = new Border
        {
            Child = inner, Padding = new Thickness(12, 8), CornerRadius = new CornerRadius(title is null ? 0 : 8),
            BorderThickness = new Thickness(3, 0, 0, 0), Margin = new Thickness(0, 2),
        };
        border.Bind(Border.BorderBrushProperty, border.GetResourceObservable(title is null ? "NcBorder" : "NcAccent"));
        if (title is not null) border.Bind(Border.BackgroundProperty, border.GetResourceObservable("NcAccentSoft"));
        return border;
    }

    private Control Table(MdBlock b)
    {
        int cols = b.Rows.Count == 0 ? 0 : Math.Min(20, b.Rows.Max(r => r.Count));
        var grid = new Grid();
        for (int c = 0; c < cols; c++) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        for (int r = 0; r < Math.Min(b.Rows.Count, 500); r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (int c = 0; c < cols; c++)
            {
                var t = Paragraph(c < b.Rows[r].Count ? b.Rows[r][c] : "", 13);
                if (r == 0) t.FontWeight = FontWeight.SemiBold;
                var cell = new Border { Child = t, Padding = new Thickness(8, 4), BorderThickness = new Thickness(0, 0, 1, 1), MaxWidth = 360 };
                cell.Bind(Border.BorderBrushProperty, cell.GetResourceObservable("NcBorder"));
                if (r == 0) cell.Bind(Border.BackgroundProperty, cell.GetResourceObservable("NcBar"));
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }
        return new ScrollViewer { Content = grid, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    }

    private Control Embed(MdBlock b, bool allowEmbeds)
    {
        var span = MdBlocks.Inline("![[" + b.Text + "]]").FirstOrDefault();
        if (span is null) return Paragraph(b.Text, 14);
        if (span.Kind == MdSpanKind.Image) return Picture(span);
        if (!allowEmbeds || _vm is null || ++_embeds > MaxEmbeds) return Paragraph("[[" + b.Text + "]]", 14);
        var title = new Button { Classes = { LinkClass }, Content = "↳ " + span.Target, Padding = new Thickness(0), Background = Brushes.Transparent };
        title.Click += (_, _) => _vm?.OpenMdLink(span.Target);
        var body = new StackPanel { Spacing = LeafMetrics.S2 };
        body.Children.Add(Muted(T("md.read.loading")));
        var box = new Border { Name = EmbedName, Child = new StackPanel { Spacing = 4, Children = { title, body } }, Padding = new Thickness(12, 8), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Tag = span.Target };
        box.Bind(Border.BorderBrushProperty, box.GetResourceObservable("NcBorder"));
        box.Bind(Border.BackgroundProperty, box.GetResourceObservable("NcCard"));
        var vm = _vm;
        Pending++;
        _ = Task.Run(() => vm.LoadEmbed(span.Target)).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            Pending--;
            body.Children.Clear();
            var (name, text, _) = t.IsCompletedSuccessfully ? t.Result : (span.Target, null, null);
            if (text is null) { body.Children.Add(Muted(T(t.IsCompletedSuccessfully && t.Result.Entry is null ? "md.read.embed_missing" : "md.read.embed_failed"))); return; }
            title.Content = "↳ " + name;
            var nested = new MdReadingView(nested: true) { _vm = vm, _prefs = _prefs };
            nested.Build(text, allowEmbeds: false);
            body.Children.Add(nested);
        }), TaskScheduler.Default);
        return box;
    }

    private Control Picture(MdSpan span)
    {
        string? path = _vm?.PicturePath(span.Target);
        if (path is null || ++_pictures > MaxPictures)
            return Muted(T(span.Target.Contains("://", StringComparison.Ordinal) ? "md.read.web_picture" : "md.read.no_picture") + span.Target);
        double width = MdBlocks.Width(span) ?? 640;
        var image = new Image { Name = PictureName, MaxWidth = width, HorizontalAlignment = HorizontalAlignment.Left, Stretch = Stretch.Uniform, Tag = path };
        ToolTip.SetTip(image, Path.GetFileName(path));
        Pending++;
        int decode = (int)Math.Min(2000, Math.Max(64, width * 2));
        _ = Task.Run(() =>
        {
            using var s = File.OpenRead(path);
            return Bitmap.DecodeToWidth(s, decode);
        }).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            Pending--;
            if (t.IsCompletedSuccessfully) image.Source = t.Result;
            else ToolTip.SetTip(image, T("md.read.picture_failed") + Path.GetFileName(path));
        }), TaskScheduler.Default);
        return image;
    }

    // ------------------------------------------------------------ inline
    private SelectableTextBlock Paragraph(string text, int size)
    {
        var block = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = size + 8, FlowDirection = FlowDirection.LeftToRight };
        block.Bind(TextBlock.FontSizeProperty, block.GetResourceObservable("LeafFont" + Math.Clamp(size, 12, 22)));
        var spans = MdBlocks.Inline(text);
        if (spans.All(s => s.Kind == MdSpanKind.Text)) { block.Text = text; return block; }
        foreach (var s in spans) block.Inlines!.Add(Inline(block, s));
        return block;
    }

    private Inline Inline(TextBlock owner, MdSpan s)
    {
        switch (s.Kind)
        {
            case MdSpanKind.Bold: return new Run(s.Text) { FontWeight = FontWeight.Bold };
            case MdSpanKind.Italic: return new Run(s.Text) { FontStyle = FontStyle.Italic };
            case MdSpanKind.BoldItalic: return new Run(s.Text) { FontWeight = FontWeight.Bold, FontStyle = FontStyle.Italic };
            case MdSpanKind.Strike: return new Run(s.Text) { TextDecorations = TextDecorations.Strikethrough };
            case MdSpanKind.Highlight:
            {
                var run = new Run(s.Text);
                run.Bind(TextElement.BackgroundProperty, owner.GetResourceObservable("NcAccentSoft"));
                return run;
            }
            case MdSpanKind.Code:
            {
                var run = new Run(s.Text) { FontFamily = new FontFamily("Cascadia Mono, Consolas, Microsoft JhengHei UI, monospace") };
                run.Bind(TextElement.BackgroundProperty, owner.GetResourceObservable("NcBar"));
                return run;
            }
            case MdSpanKind.Break: return new LineBreak();
            case MdSpanKind.WikiLink: return Clickable(s.Text, LinkClass, () => _vm?.OpenMdLink(s.Target), s.Target, missing: _vm?.ResolveLink(s.Target) is null);
            case MdSpanKind.Tag: return Clickable(s.Text, TagClass, () => _vm?.OpenTag(s.Target), "#" + s.Target, missing: false);
            case MdSpanKind.Link:
            {
                // a web address is never opened from here (network use stays the user's own step in a browser)
                var run = new Run(s.Text) { TextDecorations = TextDecorations.Underline };
                run.Bind(TextElement.ForegroundProperty, owner.GetResourceObservable("NcAccent"));
                return run;
            }
            case MdSpanKind.Image: return new InlineUIContainer(Picture(s));
            default: return new Run(s.Text);
        }
    }

    private InlineUIContainer Clickable(string text, string cls, Action click, string tip, bool missing)
    {
        var label = new TextBlock { Text = text, TextDecorations = missing ? null : TextDecorations.Underline };
        label.Bind(TextBlock.ForegroundProperty, label.GetResourceObservable(missing ? "NcWarn" : "NcAccent"));
        label.Bind(TextBlock.FontSizeProperty, label.GetResourceObservable("LeafFont14"));
        var button = new Button { Content = label, Padding = new Thickness(0), Margin = new Thickness(0), MinHeight = 0, MinWidth = 0, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Classes = { cls }, Tag = tip };
        button.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
        ToolTip.SetTip(button, missing ? NotesText.Format(Lang, "md.read.link_missing", tip) : tip);
        button.Click += (_, _) => click();
        return new InlineUIContainer(button) { BaselineAlignment = BaselineAlignment.TextBottom };
    }

    private TextBlock Muted(string text)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };
        t.Bind(TextBlock.FontSizeProperty, t.GetResourceObservable("LeafFont13"));
        return t;
    }

    private Control Mono(string text)
    {
        var t = new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace") };
        var b = new Border { Child = t, Padding = new Thickness(10, 6), CornerRadius = new CornerRadius(6) };
        b.Bind(Border.BackgroundProperty, b.GetResourceObservable("NcBar"));
        return b;
    }

    /// <summary>The plain text laid out (tests): every text block's text, in order.</summary>
    public string ShownText()
    {
        var parts = new List<string>();
        Walk(this, parts);
        return string.Join("\n", parts);
        static void Walk(Visual v, List<string> parts)
        {
            if (v is TextBlock tb)
            {
                string t = tb.Inlines is { Count: > 0 } ins ? string.Concat(ins.Select(i => i switch
                {
                    Run r => r.Text, LineBreak => "\n",
                    InlineUIContainer { Child: Button { Content: TextBlock l } } => l.Text,
                    InlineUIContainer { Child: TextBlock m } => m.Text, _ => "",
                })) : tb.Text ?? "";
                if (t.Length > 0) parts.Add(t);
                if (tb.Inlines is { Count: > 0 }) return;
            }
            foreach (var c in Avalonia.VisualTree.VisualExtensions.GetVisualChildren(v)) Walk(c, parts);
        }
    }
}
