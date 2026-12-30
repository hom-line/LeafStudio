using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Records;

namespace DuplexScanPDF.Shell.UI.Search;

/// <summary>S6.30 (G1 A): 搜尋全部, a card over the page. The cursor stays in the box: up and down choose, Enter opens, Esc
/// or a click outside closes.</summary>
public sealed class SearchPanel : Panel
{
    public static class Names
    {
        public const string Panel = "SearchPanel", Card = "SearchCard", Box = "SearchAllBox", Close = "SearchClose", List = "SearchList", Scroll = "SearchScroll",
            Open = "SearchAllOpen", HomeOpen = "SearchAllHome", RowPrefix = "SearchRow_", MorePrefix = "SearchMore_", SayPrefix = "SearchSay_", Nothing = "SearchNothing",
            Unread = "SearchUnread";
    }

    private readonly SearchViewModel _vm;
    private readonly Func<string, string> _t;
    private readonly UiPrefs _prefs;
    private readonly bool _english;
    private readonly TextBox _box;
    private readonly StackPanel _list = new() { Name = Names.List, Spacing = 2 };
    private readonly List<(Button Row, FoundItem Item)> _rows = [];
    private TextBlock? _reading;
    private object? _drawn;

    public SearchPanel(SearchViewModel vm, Func<string, string> text, UiPrefs prefs, bool english)
    {
        (_vm, _t, _prefs, _english) = (vm, text, prefs, english);
        Name = Names.Panel;
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        var shade = new Border { Background = new SolidColorBrush(Colors.Black, 0.35) };
        shade.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            vm.Close();
        };
        Children.Add(shade);
        _box = new TextBox { Name = Names.Box, PlaceholderText = text("search.all.hint"), MaxLength = GlobalSearch.MaxQuery, Text = vm.Query, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(_box, text("search.all"));
        // not TextChanged, which comes later: a list drawn in between must not put an older text back
        _box.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) vm.SetQuery(_box.Text); };
        var close = RecordsUi.Button(Names.Close, text("search.all.close"), LeafButtonKind.Secondary, prefs, english, vm.Close);
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        top.Children.Add(_box);
        Grid.SetColumn(close, 1);
        top.Children.Add(close);
        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 10 };
        body.Children.Add(top);
        var scroll = new ScrollViewer { Name = Names.Scroll, Content = _list };
        Grid.SetRow(scroll, 1);
        body.Children.Add(scroll);
        var card = new Border
        {
            Name = Names.Card, Child = body, MaxWidth = 720, MaxHeight = 620, Margin = new Thickness(24, 64, 24, 24), Padding = new Thickness(18, 16),
            VerticalAlignment = VerticalAlignment.Top, CornerRadius = new CornerRadius(LeafMetrics.CardRadius), BorderThickness = new Thickness(1),
        };
        card[!Border.BackgroundProperty] = Leaf.Res("Card");
        card[!Border.BorderBrushProperty] = Leaf.Res("Border");
        Children.Add(card);
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Draw();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _vm.Changed += Draw;
        Draw();
        Dispatcher.UIThread.Post(FocusBox, DispatcherPriority.Input);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _vm.Changed -= Draw;
        base.OnDetachedFromVisualTree(e);
    }

    public void FocusBox()
    {
        _box.Focus();
        _box.SelectAll();
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: _vm.Close(); break;
            case Key.Down: _vm.Move(+1); break;
            case Key.Up: _vm.Move(-1); break;
            // Enter on a button presses that button
            case Key.Enter when _box.IsFocused && e.KeyModifiers.HasFlag(KeyModifiers.Control): _vm.ChooseSelectedInCanvas(); break;          // VW2a (D5 A)
            case Key.Enter when _box.IsFocused: _vm.ChooseSelected(); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Draw()
    {
        if (!_vm.IsOpen) return;
        if ((_box.Text ?? "") != _vm.Query) _box.Text = _vm.Query;
        var now = (_vm.Found, _vm.Recent, _vm.ShowsRecent, string.Join(",", Enum.GetValues<FoundGroup>().Select(g => _vm.Shown(g).Count())));
        if (!now.Equals(_drawn))
        {
            _drawn = now;
            _rows.Clear();
            _reading = null;
            _list.Children.Clear();
            if (_vm.ShowsRecent) DrawRecent();
            else DrawFound();
        }
        if (_reading is not null) _reading.Text = ReadingText();
        for (int i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i].Row;
            bool chosen = i == _vm.Selected;
            if (chosen == row.Classes.Contains("chosen")) continue;
            row.Classes.Set("chosen", chosen);
            if (chosen) row[!BackgroundProperty] = Leaf.Res("AccentSoft");
            else row.Background = Brushes.Transparent;
            AutomationProperties.SetItemStatus(row, chosen ? _t("search.all.chosen") : "");
            if (chosen) Dispatcher.UIThread.Post(() => row.BringIntoView(), DispatcherPriority.Loaded);
        }
    }

    private void DrawRecent()
    {
        Heading(_t("recent.title"));
        foreach (var item in _vm.Recent ?? []) Row(item);
        if (_vm.Recent is { Count: 0 }) Say(Names.Nothing, _t("search.all.no_recent"));
    }

    private void DrawFound()
    {
        foreach (var group in Enum.GetValues<FoundGroup>())
        {
            if (!_vm.Found.TryGetValue(group, out var f) || f is { Items.Count: 0, Done: true, Failed: false, Partial: false }) continue;
            string name = _t("search.group." + group.ToString().ToLowerInvariant());
            Heading(f.Items.Count == 0 ? name : name + " (" + f.Items.Count.ToString(CultureInfo.InvariantCulture) + (f.Partial || !f.Done ? "+" : "") + ")");
            foreach (var item in _vm.Shown(group)) Row(item);
            string say = !f.Done ? "search.all.looking" : f.Failed ? "search.all.failed" : f.Partial ? "search.all.partial" : "";
            // the count goes on by itself, without being read out each time
            if (f is { Done: false, Reading: not null }) _reading = Say(Names.SayPrefix + group, ReadingText(), live: false);
            else if (say.Length > 0) Say(Names.SayPrefix + group, _t(say));
            if (!_vm.HasMore(group)) continue;
            var more = RecordsUi.Button(Names.MorePrefix + group, _t("search.all.more"), LeafButtonKind.Secondary, _prefs, _english, () =>
            {
                _vm.More(group);
                _box.Focus();
            });
            AutomationProperties.SetName(more, name + "：" + _t("search.all.more"));
            more.HorizontalAlignment = HorizontalAlignment.Left;
            _list.Children.Add(more);
        }
        if (_vm.Done && _list.Children.Count == 0) Say(Names.Nothing, _t("search.all.nothing"));
        if (_vm.Found.TryGetValue(FoundGroup.Content, out var content) && content is { Done: true, Reading.Unread: > 0 })
            Say(Names.Unread, string.Format(CultureInfo.InvariantCulture, _t("search.all.unread"), content.Reading.Unread));
    }

    private string ReadingText() => _vm.Reading is { All: > 0 } r ? string.Format(CultureInfo.InvariantCulture, _t("search.all.reading"), r.Read, r.All) : _t("search.all.looking");

    private void Heading(string text)
    {
        var heading = RecordsUi.Label("", text, LeafMetrics.Small, token: "Muted");
        heading.FontWeight = FontWeight.SemiBold;
        heading.Margin = new Thickness(10, 8, 0, 2);
        _list.Children.Add(heading);
    }

    private TextBlock Say(string name, string text, bool live = true)
    {
        var say = RecordsUi.Label(name, text, LeafMetrics.Small, wrap: true, token: "Muted");
        say.Margin = new Thickness(10, 2, 0, 4);
        if (live) AutomationProperties.SetLiveSetting(say, AutomationLiveSetting.Polite);
        _list.Children.Add(say);
        return say;
    }

    /// <summary>S6.31 (D2 A): the picture of a result, and of 最近 on the home page.</summary>
    public static string Glyph(FoundItem item) => item.Kind switch
    {
        FoundKind.Project => "projects", FoundKind.Document => "doc-note", FoundKind.Handwritten => "notes", FoundKind.Command => "program",
        _ => Explorer.ExplorerKinds.Glyph(System.IO.Path.GetExtension(item.Path ?? item.Title)),
    };

    private void Row(FoundItem item)
    {
        string kind = _t("search.kind." + item.Kind.ToString().ToLowerInvariant());
        string place = item.Place.Length == 0 ? kind : kind + "・" + item.Place;
        var title = RecordsUi.Label("", item.Title);
        title.FontWeight = FontWeight.SemiBold;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        // S6.31 (D3 A): a long folder keeps its last names
        var where = new DockPanel();
        void Where(string text, TextTrimming trimming)
        {
            var part = RecordsUi.Label("", text, LeafMetrics.Small, token: "Muted");
            part.TextTrimming = trimming;
            where.Children.Add(part);
        }
        if (item.Path is not null && item.Place.Length > 0 && item.Snippet.Length == 0)
        {
            Where(kind + "・", TextTrimming.None);
            Where(item.Place, TextTrimming.LeadingCharacterEllipsis);
        }
        else Where(item.Snippet.Length == 0 ? place : place + "　" + (item.Page > 0 ? string.Format(CultureInfo.InvariantCulture, _t("search.all.page"), item.Page) : "") + "「" + item.Snippet + "」", TextTrimming.CharacterEllipsis);
        var row = new Button
        {
            Name = Names.RowPrefix + _rows.Count, Content = RecordsUi.WithIcon(Glyph(item), new StackPanel { Children = { title, where } }, 20), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 5), MinHeight = LeafMetrics.MinTarget, CornerRadius = new CornerRadius(LeafMetrics.RowRadius),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(row, item.Title + "，" + place);
        ToolTip.SetTip(row, item.Path ?? item.Title);
        row.Click += (_, _) => _vm.Choose(item);
        _rows.Add((row, item));
        _list.Children.Add(row);
    }
}
