using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Records;

namespace DuplexScanPDF.Shell.UI.Search;

/// <summary>S6.63: a card over the page, as 搜尋全部 has it. Esc or a click beside it closes it.</summary>
public abstract class ActionCard : Panel
{
    protected ActionCard(string name, string title)
    {
        Name = name;
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        AutomationProperties.SetName(this, title);
        var shade = new Border { Background = new SolidColorBrush(Colors.Black, 0.35) };
        shade.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            Closing?.Invoke();
        };
        Children.Add(shade);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Closing?.Invoke();
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>The person wants it closed.</summary>
    public event Action? Closing;
    protected void AskToClose() => Closing?.Invoke();

    protected void Put(Control body)
    {
        var card = new Border
        {
            Child = body, MaxWidth = 720, MaxHeight = 620, Margin = new Thickness(24, 64, 24, 24), Padding = new Thickness(18, 16),
            VerticalAlignment = VerticalAlignment.Top, CornerRadius = new CornerRadius(LeafMetrics.CardRadius), BorderThickness = new Thickness(1),
        };
        card[!Border.BackgroundProperty] = Leaf.Res("Card");
        card[!Border.BorderBrushProperty] = Leaf.Res("Border");
        Children.Add(card);
    }

    protected static Control Row(LeafAction action, bool group)
    {
        var keys = RecordsUi.Label("", action.KeysText, LeafMetrics.Small, token: "Muted");
        keys.FlowDirection = FlowDirection.LeftToRight;
        keys.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(keys, Dock.Right);
        var title = RecordsUi.Label("", action.Title);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        var row = new DockPanel { HorizontalSpacing = 12, Children = { keys } };
        if (group)
        {
            var where = RecordsUi.Label("", action.Group, LeafMetrics.Small, token: "Muted");
            where.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(where, Dock.Right);
            row.Children.Add(where);
        }
        row.Children.Add(title);
        AutomationProperties.SetName(row, string.Join(", ", new[] { action.Title, group ? action.Group : "", action.KeysText }.Where(s => s.Length > 0)));
        return row;
    }
}

/// <summary>S6.63: 指令 (Ctrl+Shift+P): only what can be done now.</summary>
public sealed class CommandPalette : ActionCard
{
    public const string PanelName = "CommandPalette", BoxName = "CommandBox", ListName = "CommandList", NothingName = "CommandNothing";
    private readonly Func<string, IReadOnlyList<LeafAction>> _find;
    private readonly TextBox _box;
    private readonly ListBox _list;
    private readonly TextBlock _nothing;

    public CommandPalette(Func<string, string> t, Func<string, IReadOnlyList<LeafAction>> find) : base(PanelName, t("workbench.commands"))
    {
        _find = find;
        _box = new TextBox { Name = BoxName, PlaceholderText = t("workbench.commands.hint"), MaxLength = GlobalSearch.MaxQuery };
        AutomationProperties.SetName(_box, t("workbench.commands"));
        _list = new ListBox { Name = ListName, Background = Brushes.Transparent, ItemTemplate = new FuncDataTemplate<LeafAction>((a, _) => a is null ? null : Row(a, group: true), false) };
        AutomationProperties.SetName(_list, t("workbench.commands"));
        _nothing = RecordsUi.Label(NothingName, t("workbench.commands.none"), LeafMetrics.Small, wrap: true, token: "Muted");
        AutomationProperties.SetLiveSetting(_nothing, AutomationLiveSetting.Polite);
        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*"), RowSpacing = 10, Children = { _box, _nothing, _list } };
        Grid.SetRow(_nothing, 1);
        Grid.SetRow(_list, 2);
        Put(body);
        _box.PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty) Show(); };
        _list.Tapped += (_, e) => { if ((e.Source as Control)?.DataContext is LeafAction action) Chosen?.Invoke(action); };
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => _box.Focus(), DispatcherPriority.Input);
        Show();
    }

    public event Action<LeafAction>? Chosen;

    private void Show()
    {
        var found = _find(_box.Text ?? "");
        _list.ItemsSource = found;
        _list.SelectedIndex = found.Count > 0 ? 0 : -1;
        _nothing.IsVisible = found.Count == 0;
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None) return;
        switch (e.Key)
        {
            case Key.Enter when _list.SelectedItem is LeafAction action: Chosen?.Invoke(action); break;
            case Key.Down or Key.Up or Key.PageDown or Key.PageUp when _list.ItemCount > 0:
                _list.SelectedIndex = Math.Clamp(_list.SelectedIndex + e.Key switch { Key.Down => 1, Key.Up => -1, Key.PageDown => 10, _ => -10 }, 0, _list.ItemCount - 1);
                _list.ScrollIntoView(_list.SelectedIndex);
                break;
            default: return;
        }
        e.Handled = true;
    }
}

/// <summary>S6.63: 快捷鍵 (F1), made from the same list the keys are looked up in. The page that is shown comes after the keys for every page.</summary>
public sealed class ShortcutSheet : ActionCard
{
    public const string PanelName = "ShortcutSheet", ListName = "ShortcutList", CloseName = "ShortcutClose";

    public ShortcutSheet(Func<string, string> t, IReadOnlyList<LeafAction> all, string page, UiPrefs prefs, bool english) : base(PanelName, t("workbench.shortcuts"))
    {
        var title = RecordsUi.Label("", t("workbench.shortcuts"), LeafMetrics.Title);
        title.FontWeight = FontWeight.SemiBold;
        title.VerticalAlignment = VerticalAlignment.Center;
        var close = RecordsUi.Button(CloseName, t("search.all.close"), LeafButtonKind.Secondary, prefs, english, AskToClose);
        DockPanel.SetDock(close, Dock.Right);
        var list = new StackPanel { Name = ListName, Spacing = 6, Margin = new Thickness(0, 0, 14, 0) };
        foreach (var group in Groups(all, page))
        {
            var heading = RecordsUi.Label("", group.Key, LeafMetrics.Small, token: "Muted");
            heading.FontWeight = FontWeight.SemiBold;
            heading.Margin = new Thickness(0, 10, 0, 0);
            AutomationProperties.SetHeadingLevel(heading, 2);
            list.Children.Add(heading);
            foreach (var action in group) list.Children.Add(Row(action, group: false));
        }
        var scroll = new ScrollViewer { Content = list, Focusable = true };
        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 6, Children = { new DockPanel { Children = { close, title } }, scroll } };
        Grid.SetRow(scroll, 1);
        Put(body);
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() => scroll.Focus(), DispatcherPriority.Input);
    }

    internal static IEnumerable<IGrouping<string, LeafAction>> Groups(IReadOnlyList<LeafAction> all, string page) =>
        all.Where(a => a.Keys.Count > 0).OrderBy(a => a.Place == LeafAction.Everywhere ? 0 : a.Place == page ? 1 : 2).GroupBy(a => a.Group);
}
