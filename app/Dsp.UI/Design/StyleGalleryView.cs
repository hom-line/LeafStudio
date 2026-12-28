using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Branding;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>S4.10 R0 spec 0 / 3 (D107 A: opened with --style-gallery, not from a menu): the style gallery of Leaf
/// design language v1, for acceptance (M13) and development. It shows the colours, type, icons, state icons, pills,
/// buttons, panel and action rail in light and dark, and changes the two interface choices (animation, text labels).
/// It does nothing to documents. Its few texts are kept here (zh / en) rather than in ShellText, as it is not part of
/// the product's pages.</summary>
public sealed class StyleGalleryView : UserControl
{
    public static class Names
    {
        public const string Root = "GalleryRoot", Colours = "GalleryColours", Glyphs = "GalleryGlyphs", States = "GalleryStates",
            Pills = "GalleryPills", Buttons = "GalleryButtons", Panels = "GalleryPanels", Rail = "GalleryRail",
            ThemeLight = "GalleryThemeLight", ThemeDark = "GalleryThemeDark", Animations = "GalleryAnimations",
            Labels = "GalleryLabels", Language = "GalleryLanguage";
    }

    private readonly ThemeVariantScope _scope = new() { Name = Names.Root };
    private readonly UiPrefs _prefs;
    private bool _english;
    private Color _penColour = LeafColors.Light["Text"];
    private double _penWidth = 3;

    public StyleGalleryView(UiPrefs prefs, bool english = false, ThemeVariant? theme = null)
    {
        _prefs = prefs;
        _english = english;
        _scope.Resources.MergedDictionaries.Add(LeafColors.Resources());
        _scope.RequestedThemeVariant = theme ?? ThemeVariant.Default;
        Content = _scope;
        Build();
    }

    public UiPrefs Prefs => _prefs;
    public bool English => _english;
    public ThemeVariant? GalleryTheme => _scope.RequestedThemeVariant;
    public ActionRail? Rail { get; private set; }
    public DuplexOrderIcon? DuplexIcon { get; private set; }
    public CornerModeIcon? CornerIcon { get; private set; }
    public IReadOnlyList<LeafPanel> DemoPanels { get; private set; } = [];
    public IReadOnlyList<LeafButton> DemoButtons { get; private set; } = [];

    public static Window CreateWindow(ShellServices services)
    {
        var prefs = new UiPrefs(services.Settings, services.ReducedMotion);
        bool english = ShellText.EnglishBase(ShellText.Resolve(services.Settings.LoadLanguageChoice()));
        var view = new StyleGalleryView(prefs, english);
        var window = new Window { Title = english ? "Leaf design language v1 — style gallery" : "Leaf 設計語言 v1 — 樣式總覽", Width = 1180, Height = 860, Content = view };
        if (ShellApp.LoadIcon(services.IconPath) is { } icon) window.Icon = icon;
        return window;
    }

    public void SetTheme(ThemeVariant theme)
    {
        _scope.RequestedThemeVariant = theme;
        _penColour = LeafColors.For(theme)["Text"];
        Build();
    }

    public void SetEnglish(bool english)
    {
        _english = english;
        Build();
    }

    private string L(string zh, string en) => _english ? en : zh;

    private void Build()
    {
        var page = new StackPanel { Spacing = LeafMetrics.S6, Margin = new Thickness(LeafMetrics.S8, LeafMetrics.S6) };
        page.Children.Add(Header());
        page.Children.Add(Section(L("顏色", "Colours"), Colours(), Names.Colours));
        page.Children.Add(Section(L("字", "Type"), TypeScale(), null));
        page.Children.Add(Section(L("操作流軌（創新點）", "Action rail (the new idea)"), RailDemo(), Names.Rail));
        page.Children.Add(Section(L("狀態圖示", "State icons"), States(), Names.States));
        page.Children.Add(Section(L("圖示家族（16／24／48 px）", "Icon family (16 / 24 / 48 px)"), Glyphs(), Names.Glyphs));
        page.Children.Add(Section(L("膠囊標籤", "Pills"), Pills(), Names.Pills));
        page.Children.Add(Section(L("按鈕", "Buttons"), Buttons(), Names.Buttons));
        page.Children.Add(Section(L("浮動面板", "Floating panel"), Panels(), Names.Panels));
        var scroll = new ScrollViewer { Content = page, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var back = new Border { Child = scroll };
        back[!Border.BackgroundProperty] = Leaf.Res("Page");
        back.SetValue(Avalonia.Controls.Documents.TextElement.FontFamilyProperty, new FontFamily(LeafMetrics.FontFamily));
        _scope.Child = back;
    }

    private Control Header()
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
        brand.Children.Add(new LeafMarkView { Width = 40, Height = 40 });
        var titles = new StackPanel { Spacing = 2 };
        titles.Children.Add(Leaf.Text(L("Leaf 設計語言 v1", "Leaf design language v1"), LeafMetrics.Hero, "Text", FontWeight.SemiBold));
        titles.Children.Add(Leaf.Text(L("樣式總覽：只看，不處理任何文件", "Style gallery: for looking only, it touches no document"), LeafMetrics.Small, "Muted"));
        brand.Children.Add(titles);
        grid.Children.Add(brand);
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var light = new LeafButton(GalleryTheme == ThemeVariant.Light ? LeafButtonKind.Primary : LeafButtonKind.Secondary, L("淺色", "Light")) { Name = Names.ThemeLight };
        light.Click += (_, _) => SetTheme(ThemeVariant.Light);
        var dark = new LeafButton(GalleryTheme == ThemeVariant.Dark ? LeafButtonKind.Primary : LeafButtonKind.Secondary, L("深色", "Dark")) { Name = Names.ThemeDark };
        dark.Click += (_, _) => SetTheme(ThemeVariant.Dark);
        string anim = _prefs.Animations switch
        {
            ShellSettings.AnimationsOn => L("介面動畫：開", "Animation: on"),
            ShellSettings.AnimationsOff => L("介面動畫：關", "Animation: off"),
            _ => L("介面動畫：跟隨 Windows", "Animation: as Windows"),
        };
        var animations = new LeafButton(LeafButtonKind.Secondary, anim) { Name = Names.Animations };
        animations.Click += (_, _) =>
        {
            _prefs.Animations = _prefs.Animations switch
            {
                ShellSettings.AnimationsSystem => ShellSettings.AnimationsOn,
                ShellSettings.AnimationsOn => ShellSettings.AnimationsOff,
                _ => ShellSettings.AnimationsSystem,
            };
            Build();
        };
        var labels = new LeafButton(LeafButtonKind.Secondary, _prefs.ShowLabels ? L("文字標籤：開", "Text labels: on") : L("文字標籤：關", "Text labels: off")) { Name = Names.Labels };
        labels.Click += (_, _) => { _prefs.ShowLabels = !_prefs.ShowLabels; Build(); };
        var lang = new LeafButton(LeafButtonKind.Secondary, _english ? "中文" : "English") { Name = Names.Language };
        lang.Click += (_, _) => SetEnglish(!_english);
        foreach (var b in new[] { light, dark, animations, labels, lang }) tools.Children.Add(b);
        Grid.SetColumn(tools, 2);
        grid.Children.Add(tools);
        return grid;
    }

    private static Control Section(string title, Control body, string? name)
    {
        var stack = new StackPanel { Spacing = LeafMetrics.S3 };
        stack.Children.Add(Leaf.Text(title, LeafMetrics.Title, "Text", FontWeight.SemiBold));
        stack.Children.Add(body);
        var card = new LeafCard(stack);
        if (name is not null) card.Name = name;
        return card;
    }

    private Control Colours()
    {
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        var table = LeafColors.For(GalleryTheme == ThemeVariant.Dark ? ThemeVariant.Dark : ThemeVariant.Light);
        foreach (string token in LeafColors.Tokens)
        {
            var swatch = new Border { Width = 120, Height = 44, CornerRadius = new CornerRadius(LeafMetrics.RowRadius), BorderThickness = new Thickness(1) };
            swatch[!Border.BackgroundProperty] = Leaf.Res(token);
            swatch[!Border.BorderBrushProperty] = Leaf.Res("Border");
            var cell = new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 12, 12), Width = 120 };
            cell.Children.Add(swatch);
            cell.Children.Add(Leaf.Text(token, LeafMetrics.Small, "Text", FontWeight.SemiBold));
            cell.Children.Add(Leaf.Text($"#{table[token].R:X2}{table[token].G:X2}{table[token].B:X2}", LeafMetrics.Small, "Muted"));
            wrap.Children.Add(cell);
        }
        return wrap;
    }

    private Control TypeScale()
    {
        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(Leaf.Text(L("大標 26：把掃描變成整齊的 PDF", "Hero 26: scans into tidy PDFs"), LeafMetrics.Hero, "Text", FontWeight.SemiBold));
        stack.Children.Add(Leaf.Text(L("標題 16：輸出設定", "Title 16: export settings"), LeafMetrics.Title, "Text", FontWeight.SemiBold));
        stack.Children.Add(Leaf.Text(L("內文 14：選好頁面後按輸出，原本的檔案不會被改動。", "Body 14: pick the pages and export; your original files are not changed."), LeafMetrics.Body));
        stack.Children.Add(Leaf.Text(L("小字 12：上次輸出 3 分鐘前", "Small 12: last export 3 minutes ago"), LeafMetrics.Small, "Muted"));
        stack.Children.Add(new LeafPill(L("標籤 11：雙面", "Label 11: two-sided"), PillKind.Status));
        return stack;
    }

    private Control RailDemo()
    {
        var swatches = new[] { "Text", "Accent", "Danger", "Success", "Warn", "Info" };
        var colours = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0, Margin = new Thickness(0, 0, 4, 0) };
        var penIcon = new LeafIcon { Glyph = "edit", English = _english, Width = 24, Height = 24, Foreground = new SolidColorBrush(_penColour) };
        ActionRail? rail = null;
        var table = LeafColors.For(GalleryTheme == ThemeVariant.Dark ? ThemeVariant.Dark : ThemeVariant.Light);
        foreach (string s in swatches)
        {
            // Copilot R0 review 5: a 40 x 40 target around the 28 px swatch
            var swatch = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Background = new SolidColorBrush(table[s]), BorderThickness = new Thickness(2) };
            swatch[!Border.BorderBrushProperty] = Leaf.Res("Card");
            var dot = new Button
            {
                Width = 40, Height = 40, MinWidth = 40, MinHeight = 40, Padding = new Thickness(0), CornerRadius = new CornerRadius(20),
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Content = swatch,
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetName(dot, s);
            ToolTip.SetTip(dot, s);
            string token = s;
            dot.Click += (_, _) => { _penColour = table[token]; penIcon.Foreground = new SolidColorBrush(_penColour); rail?.Refresh(); rail?.Collapse(); };
            colours.Children.Add(dot);
        }
        var widthSlider = new Slider { Minimum = 1, Maximum = 12, Value = _penWidth, Width = 160, SmallChange = 1, TickFrequency = 1, IsSnapToTickEnabled = true, Margin = new Thickness(4, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(widthSlider, L("粗細", "Width"));
        widthSlider.PropertyChanged += (_, e) => { if (e.Property == RangeBase.ValueProperty) { _penWidth = widthSlider.Value; rail?.Refresh(); } };
        DuplexIcon = new DuplexOrderIcon { English = _english, AnimationsEnabled = () => _prefs.AnimationsEnabled };
        var sides = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(4, 0, 8, 0) };
        var one = new LeafButton(LeafButtonKind.Secondary, L("單面", "One-sided"));
        one.Click += (_, _) => { DuplexIcon.Duplex = false; rail?.Refresh(); };
        var two = new LeafButton(LeafButtonKind.Secondary, L("雙面", "Two-sided"));
        two.Click += (_, _) => { DuplexIcon.Duplex = true; rail?.Refresh(); };
        var order = new LeafButton(LeafButtonKind.Secondary, L("反向順序", "Reverse order"));
        order.Click += (_, _) => { DuplexIcon.Reverse = !DuplexIcon.Reverse; rail?.Refresh(); };
        sides.Children.Add(one);
        sides.Children.Add(two);
        sides.Children.Add(order);
        rail = new ActionRail(
        [
            new RailSegment("pen", L("畫筆和顏色", "Pen and colour"), penIcon, () => L("原子筆", "Pen"), colours),
            new RailSegment("width", L("粗細", "Width"), new LeafIcon { Glyph = "more", English = _english }, () => $"{_penWidth:0} px", widthSlider),
            new RailSegment("sides", L("單雙面和順序", "Sides and order"), DuplexIcon, () => DuplexIcon.Describe(_english), sides),
        ], _prefs, L("操作流軌示範", "Action rail demo"));
        Rail = rail;
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(Leaf.Text(L("點一段，選項在原處展開；Tab 移到流軌，左右鍵換段，Enter 展開，Esc 收回。",
            "Click a segment to open its options in place. Tab reaches the rail; Left / Right move, Enter opens, Esc closes."), LeafMetrics.Small, "Muted"));
        var stage = new Border { Height = 140, CornerRadius = new CornerRadius(LeafMetrics.CardRadius), Padding = new Thickness(16) };
        stage[!Border.BackgroundProperty] = Leaf.Res("Page");
        rail.VerticalAlignment = VerticalAlignment.Bottom;
        stage.Child = rail;
        stack.Children.Add(stage);
        return stack;
    }

    private Control States()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 32 };
        var duplex = new DuplexOrderIcon { English = _english, Width = 48, Height = 48, AnimationsEnabled = () => _prefs.AnimationsEnabled };
        var toggleSides = new LeafButton(LeafButtonKind.Secondary, L("換單雙面", "Switch sides"));
        toggleSides.Click += (_, _) => duplex.Duplex = !duplex.Duplex;
        var toggleOrder = new LeafButton(LeafButtonKind.Secondary, L("換順序", "Switch order"));
        toggleOrder.Click += (_, _) => duplex.Reverse = !duplex.Reverse;
        row.Children.Add(StateDemo(duplex, toggleSides, toggleOrder));
        CornerIcon = new CornerModeIcon { English = _english, Width = 48, Height = 48, AnimationsEnabled = () => _prefs.AnimationsEnabled };
        var toggleCorner = new LeafButton(LeafButtonKind.Secondary, L("換角點模式", "Switch corner mode"));
        toggleCorner.Click += (_, _) => CornerIcon.Manual = !CornerIcon.Manual;
        row.Children.Add(StateDemo(CornerIcon, toggleCorner));
        return row;
    }

    private static Control StateDemo(StateIcon icon, params Control[] buttons)
    {
        var stack = new StackPanel { Spacing = 8 };
        var seat = new Border { Width = 72, Height = 72, CornerRadius = new CornerRadius(20), Child = icon, HorizontalAlignment = HorizontalAlignment.Left };
        seat[!Border.BackgroundProperty] = Leaf.Res("AccentSoft");
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.VerticalAlignment = VerticalAlignment.Center;
        stack.Children.Add(seat);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var b in buttons) row.Children.Add(b);
        stack.Children.Add(row);
        return stack;
    }

    private Control Glyphs()
    {
        var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var g in LeafGlyphs.All)
        {
            var sizes = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Bottom, Height = 48 };
            foreach (double s in LeafMetrics.IconSizes)
                sizes.Children.Add(new LeafIcon { Glyph = g.Id, English = _english, Width = s, Height = s, VerticalAlignment = VerticalAlignment.Bottom });
            var cell = new StackPanel { Spacing = 6, Width = 150, Margin = new Thickness(0, 0, 8, 16) };
            cell.Children.Add(sizes);
            cell.Children.Add(Leaf.Text(_english ? g.En : g.Zh, LeafMetrics.Small, "Muted"));
            wrap.Children.Add(cell);
        }
        return wrap;
    }

    private Control Pills()
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var (text, kind) in new[]
        {
            (L("V1.0　32 頁", "V1.0  32 pages"), PillKind.Info), (L("雙面", "Two-sided"), PillKind.Status),
            (L("已輸出", "Exported"), PillKind.Success), (L("頁數是單數", "Odd page count"), PillKind.Warn), (L("簽章無效", "Signature invalid"), PillKind.Danger),
        })
        {
            var p = new LeafPill(text, kind) { Margin = new Thickness(0, 0, 8, 8) };
            row.Children.Add(p);
        }
        return row;
    }

    private Control Buttons()
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        var list = new List<LeafButton>
        {
            new(LeafButtonKind.Primary, L("輸出 PDF", "Export PDF"), "export", _prefs, _english),
            new(LeafButtonKind.Secondary, L("加入圖片", "Add pictures"), "add", _prefs, _english),
        };
        foreach (string g in new[] { "open", "save", "undo", "redo", "rotate", "zoom-in", "zoom-out", "delete" })
            list.Add(new LeafButton(LeafButtonKind.Icon, LeafGlyphs.Name(g, _english), g, _prefs, _english));
        foreach (var b in list) { b.Margin = new Thickness(0, 0, 8, 8); row.Children.Add(b); }
        DemoButtons = list;
        return row;
    }

    private Control Panels()
    {
        var host = new Grid { Height = 260 };
        var a = new LeafPanel(L("浮水印", "Watermark"), PanelBody(L("文字、大小、角度和透明度放在這裡。", "Text, size, angle and opacity go here.")), _prefs, _english)
        { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        var b = new LeafPanel(L("簽署", "Sign"), PanelBody(L("一次只開一個面板：打開這個會關掉另一個。", "One panel at a time: opening this closes the other.")), _prefs, _english)
        { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left };
        var openA = new LeafButton(LeafButtonKind.Secondary, L("打開「浮水印」", "Open \"Watermark\""));
        openA.Click += (_, _) => a.Open();
        var openB = new LeafButton(LeafButtonKind.Secondary, L("打開「簽署」", "Open \"Sign\""));
        openB.Click += (_, _) => b.Open();
        buttons.Children.Add(openA);
        buttons.Children.Add(openB);
        host.Children.Add(buttons);
        host.Children.Add(a);
        host.Children.Add(b);
        DemoPanels = [a, b];
        return host;
    }

    private static Control PanelBody(string text)
    {
        var stack = new StackPanel { Spacing = 12 };
        stack.Children.Add(Leaf.Text(text, LeafMetrics.Body, "Muted"));
        stack.Children.Add(new LeafPill("Leaf", PillKind.Status));
        return stack;
    }
}
