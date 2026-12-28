using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DuplexScanPDF.Notes.UI.Controls;
using DuplexScanPDF.Notes.UI.ViewModels;

namespace DuplexScanPDF.Notes.UI.Views;

/// <summary>S6.83j: the legend with colours and hiding (J1-J5), the card under the pointer (J6, the side panel follows
/// it, J7), the right-click menu with 改名 and 加連結到… (J8) and the flash after coming back (J9).</summary>
public partial class GraphView
{
    public const string LegendName = "GraphLegend", CardName = "GraphHoverCard", RenameBoxName = "GraphRenameBox",
        LinkSearchName = "GraphLinkSearch", LinkListName = "GraphLinkList", LinkAddName = "GraphLinkAdd", MenuName = "GraphNodeMenu";

    private int _hoverTurn;          // the card waits 0.3 s; a newer pointer move cancels an older wait
    private Point _pointer;
    private Border? _card;
    private Border? _editBox;
    private bool _legendOpen = true;

    /// <summary>The menu of the last right click (tests).</summary>
    public ContextMenu? LastMenu { get; private set; }
    public Border? HoverCard => _card;
    public Border? EditBox => _editBox;

    private GraphViewModel? Vm => DataContext as GraphViewModel;
    private string Lang => Vm?.Language ?? DuplexScanPDF.Dsp.ShellText.Zh;
    private string T(string key) => NotesText.Get(Lang, key);

    private void SetUpS683j()
    {
        Surface.NodeHovered += OnHover;
        Surface.NodeContext += (id, at) => ShowMenu(id, at);
        Surface.PointerMoved += (_, e) => _pointer = e.GetPosition(GraphOverlay);
        AutomationProperties.SetName(LegendHost, "legend");
        LegendHost.Name = LegendName;
    }

    private void S683jChanged(GraphViewModel vm, string? property)
    {
        if (property is nameof(GraphViewModel.Palette) or "") RebuildLegend(vm);
        if (property == nameof(GraphViewModel.ReturnedFrom)) FlashReturn(vm);
        if (property == nameof(GraphViewModel.Scene)) FlashReturn(vm);
    }

    // ------------------------------------------------------------ J9: the flash
    private void FlashReturn(GraphViewModel vm)
    {
        if (vm.ReturnedFrom is not { } id || vm.Scene is null) return;
        vm.ReturnedFrom = null;
        Dispatcher.UIThread.Post(() => Surface.Flash(id), DispatcherPriority.Render);
    }

    // ------------------------------------------------------------ J6, J7: the card
    private void OnHover(Guid? id)
    {
        int turn = ++_hoverTurn;
        if (id is null) { HideCard(); return; }
        _ = Task.Delay(300).ContinueWith(_ => Dispatcher.UIThread.Post(() =>
        {
            if (turn == _hoverTurn && Surface.HoveredId == id) ShowCard(id);
        }), TaskScheduler.Default);
    }

    /// <summary>Shows the card for <paramref name="id"/> at the pointer and moves the side panel to it (tests call it directly).</summary>
    public void ShowCard(Guid? id)
    {
        if (id is not { } nid || Vm is not { } vm || vm.HoverInfo(nid) is not { } info) { HideCard(); return; }
        vm.Select(nid);          // J7 A: the side panel follows the pointer
        var shape = new GraphShapeIcon { Shape = info.Category?.Shape ?? -1, Fill = info.Category?.Brush, VerticalAlignment = VerticalAlignment.Center };
        var stack = new StackPanel { Spacing = 2, MaxWidth = 260 };
        stack.Children.Add(new TextBlock { Text = info.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Name = "CardTitle" });
        stack.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { shape, new TextBlock { Text = info.Folder, Name = "CardFolder" } } });
        if (info.Modified.Length > 0) stack.Children.Add(new TextBlock { Text = info.Modified, Classes = { "muted" }, Name = "CardModified" });
        stack.Children.Add(new TextBlock { Text = info.Links, Classes = { "muted" }, Name = "CardLinks" });
        if (_card is null)
        {
            _card = new Border
            {
                Name = CardName, Padding = new Thickness(10, 8), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
                IsHitTestVisible = false, BoxShadow = BoxShadows.Parse("0 4 14 0 #33000000"),
            };
            _card.Bind(Border.BackgroundProperty, _card.GetResourceObservable("NcCard"));
            _card.Bind(Border.BorderBrushProperty, _card.GetResourceObservable("NcBorder"));
            GraphOverlay.Children.Add(_card);
        }
        _card.Child = stack;
        _card.IsVisible = true;
        _card.Measure(Size.Infinity);
        var size = _card.DesiredSize;
        var at = Surface.ScreenPointOf(nid) is { } p ? p : _pointer;
        double x = at.X + 18, y = at.Y + 12;
        if (x + size.Width > GraphOverlay.Bounds.Width - 4) x = Math.Max(4, at.X - 18 - size.Width);
        if (y + size.Height > GraphOverlay.Bounds.Height - 4) y = Math.Max(4, at.Y - 12 - size.Height);
        Avalonia.Controls.Canvas.SetLeft(_card, x);
        Avalonia.Controls.Canvas.SetTop(_card, y);
    }

    private void HideCard() { if (_card is not null) _card.IsVisible = false; }

    // ------------------------------------------------------------ J1-J5: the legend
    private void RebuildLegend(GraphViewModel vm)
    {
        var p = vm.Palette;
        var root = new StackPanel { Spacing = 4 };
        var head = new ToggleButton { Content = T("graph.legend.title"), IsChecked = _legendOpen, Padding = new Thickness(6, 2), Name = "GraphLegendToggle" };
        head.IsCheckedChanged += (_, _) => { _legendOpen = head.IsChecked == true; RebuildLegend(vm); };
        AutomationProperties.SetName(head, T("graph.legend.name"));
        root.Children.Add(head);
        if (_legendOpen)
        {
            var rows = new StackPanel { Spacing = 2 };
            foreach (var item in p.Items) rows.Children.Add(LegendRow(vm, item.Key, item.Label, item.Count, item.Brush, item.Shape, item.Hidden, item.IsOther));
            root.Children.Add(new ScrollViewer { Content = rows, MaxHeight = 280, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            if (p.OtherMembers.Length > 0)
            {
                var more = new Expander { Header = T("graph.legend.more"), Padding = new Thickness(4, 0), Name = "GraphLegendMore" };
                var list = new StackPanel { Spacing = 2 };
                foreach (var (key, label, count) in p.OtherMembers)
                    list.Children.Add(LegendRow(vm, key, label, count, new SolidColorBrush(GraphCategories.OtherColor), -1, null, false));
                more.Content = new ScrollViewer { Content = list, MaxHeight = 160 };
                root.Children.Add(more);
            }
        }
        if (vm.HiddenText.Length > 0) root.Children.Add(new TextBlock { Text = vm.HiddenText, Classes = { "muted" }, Name = "GraphLegendHidden" });
        LegendHost.Child = root;
        LegendHost.IsVisible = p.Items.Length > 0;
    }

    /// <summary>One legend line: the colour button (shape in the colour), the folder, the count and 藏起來／顯示 (null: no hide button).</summary>
    private Control LegendRow(GraphViewModel vm, string key, string label, int count, IBrush brush, int shape, bool? hidden, bool isOther)
    {
        var swatch = new Button
        {
            Content = new GraphShapeIcon { Shape = shape, Fill = brush }, Padding = new Thickness(3), Background = Brushes.Transparent,
            Name = "Swatch:" + key, Tag = key,
        };
        AutomationProperties.SetName(swatch, string.Format(System.Globalization.CultureInfo.CurrentCulture, T("graph.legend.color"), label));
        swatch.Flyout = ColorFlyout(vm, key);
        var name = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 120 };
        var n = new TextBlock { Text = count.ToString("N0", System.Globalization.CultureInfo.CurrentCulture), Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center };
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { swatch, name, n } };
        if (hidden is { } h)
        {
            var eye = new Button { Content = T(h ? "graph.legend.show" : "graph.legend.hide"), Padding = new Thickness(6, 1), Name = "Hide:" + key, FontSize = 11 };
            eye.Click += (_, _) => vm.SetHidden(key, !h);
            line.Children.Add(eye);
            if (h) { name.Opacity = 0.5; swatch.Opacity = 0.5; }
        }
        ToolTip.SetTip(name, label);
        return line;
    }

    /// <summary>J4 A: 12 colours, a custom #RRGGBB and 恢復預設.</summary>
    private Flyout ColorFlyout(GraphViewModel vm, string key)
    {
        var flyout = new Flyout { Placement = PlacementMode.Right };
        var colours = new WrapPanel { MaxWidth = 180 };
        foreach (var hex in GraphCategories.Picker12)
        {
            var b = new Button
            {
                Width = 26, Height = 26, Margin = new Thickness(2), Padding = new Thickness(0), Name = "Pick:" + hex,
                Background = new SolidColorBrush(Color.Parse(hex)), CornerRadius = new CornerRadius(13),
            };
            AutomationProperties.SetName(b, hex);
            b.Click += (_, _) => { flyout.Hide(); vm.SetColor(key, hex); };
            colours.Children.Add(b);
        }
        var custom = new TextBox { PlaceholderText = "#2F7FD8", Width = 100, Name = "GraphColorCustom" };
        AutomationProperties.SetName(custom, T("graph.color.custom"));
        var problem = new TextBlock { Classes = { "muted" }, Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, IsVisible = false, MaxWidth = 180 };
        var apply = new Button { Content = T("graph.color.apply"), Name = "GraphColorApply" };
        void Apply()
        {
            if (vm.SetColor(key, custom.Text)) { flyout.Hide(); return; }
            problem.Text = T("graph.color.invalid");
            problem.IsVisible = true;
        }
        apply.Click += (_, _) => Apply();
        custom.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Apply(); e.Handled = true; } };
        var reset = new Button { Content = T("graph.color.reset"), Name = "GraphColorReset" };
        reset.Click += (_, _) => { flyout.Hide(); vm.SetColor(key, null); };
        flyout.Content = new StackPanel
        {
            Spacing = 6, Children =
            {
                colours,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { custom, apply } },
                problem, reset,
            },
        };
        return flyout;
    }

    // ------------------------------------------------------------ J8: the menu
    /// <summary>Opens the right-click menu of <paramref name="id"/> (tests call it with a point).</summary>
    public ContextMenu? ShowMenu(Guid id, Point at)
    {
        if (Vm is not { } vm || vm.CategoryOf(id) is not { } cat) return null;
        HideCard();
        _hoverTurn++;
        var menu = new ContextMenu { Name = MenuName };
        MenuItem Item(string name, string key, Action act)
        {
            var mi = new MenuItem { Header = T(key), Name = name };
            mi.Click += (_, _) => act();
            menu.Items.Add(mi);
            return mi;
        }
        Item("MenuOpen", "graph.menu.open", () => vm.Activate(id));
        if (vm.CanOpenInNewWindow) Item("MenuOpenWindow", "graph.menu.open_window", () => vm.OpenInNewWindow(id));
        menu.Items.Add(new Separator());
        Item("MenuNear1", "graph.menu.near1", () => vm.ShowNear(id, 1));
        Item("MenuNear2", "graph.menu.near2", () => vm.ShowNear(id, 2));
        menu.Items.Add(new Separator());
        Item("MenuRename", "graph.menu.rename", () => ShowRename(id));
        Item("MenuLink", "graph.menu.link", () => ShowLink(id));
        menu.Items.Add(new Separator());
        Item("MenuColor", "graph.menu.color", () =>
        {
            var anchor = LegendHost.GetVisualDescendantsNamed("Swatch:" + cat.Key);
            if (anchor is Button b) b.Flyout?.ShowAt(b); else ColorFlyout(vm, cat.Key).ShowAt(Surface);
        });
        Item("MenuHide", "graph.menu.hide", () => vm.SetHidden(cat.Key, true));
        LastMenu = menu;
        menu.Open(Surface);
        return menu;
    }

    private Border Box(string name, Guid id, Control content)
    {
        CloseEditBox();
        var box = new Border
        {
            Name = name, Padding = new Thickness(10), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
            BoxShadow = BoxShadows.Parse("0 6 20 0 #44000000"), Child = content, MinWidth = 260,
        };
        box.Bind(Border.BackgroundProperty, box.GetResourceObservable("NcCard"));
        box.Bind(Border.BorderBrushProperty, box.GetResourceObservable("NcBorder"));
        GraphOverlay.Children.Add(box);
        _editBox = box;
        var at = Surface.ScreenPointOf(id) ?? new Point(GraphOverlay.Bounds.Width / 2, GraphOverlay.Bounds.Height / 2);
        box.Measure(Size.Infinity);
        Avalonia.Controls.Canvas.SetLeft(box, Math.Clamp(at.X + 14, 4, Math.Max(4, GraphOverlay.Bounds.Width - box.DesiredSize.Width - 4)));
        Avalonia.Controls.Canvas.SetTop(box, Math.Clamp(at.Y + 10, 4, Math.Max(4, GraphOverlay.Bounds.Height - box.DesiredSize.Height - 4)));
        box.KeyDown += (_, e) => { if (e.Key == Key.Escape) { CloseEditBox(); Surface.Focus(); e.Handled = true; } };
        return box;
    }

    public void CloseEditBox()
    {
        if (_editBox is not null) GraphOverlay.Children.Remove(_editBox);
        _editBox = null;
    }

    /// <summary>J8 A 改名: a small box next to the note (as 檔案總管), Enter saves through the notes' own rename.</summary>
    public void ShowRename(Guid id)
    {
        if (Vm is not { } vm || vm.HoverInfo(id) is not { } info) return;
        var text = new TextBox { Text = info.Title, Name = "GraphRenameText", MinWidth = 220 };
        AutomationProperties.SetName(text, T("graph.rename.name"));
        var ok = new Button { Content = T("graph.rename.ok"), Classes = { "primary" }, Name = "GraphRenameOk" };
        var cancel = new Button { Content = T("graph.edit.cancel"), Name = "GraphRenameCancel" };
        var state = new TextBlock { Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, MaxWidth = 260 };
        Box(RenameBoxName, id, new StackPanel
        {
            Spacing = 6, Children = { text, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { ok, cancel } }, state },
        });
        async void Save()
        {
            ok.IsEnabled = text.IsEnabled = false;
            state.Text = T("graph.edit.saving");
            var next = await vm.RenameAsync(id, text.Text ?? "");
            if (next is null) { state.Text = vm.EditMessage; ok.IsEnabled = text.IsEnabled = true; return; }
            CloseEditBox();
        }
        ok.Click += (_, _) => Save();
        cancel.Click += (_, _) => CloseEditBox();
        text.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Save(); e.Handled = true; } };
        Dispatcher.UIThread.Post(() => { text.Focus(); text.SelectAll(); });
    }

    /// <summary>J8 A 加連結到…: search a note, see the line that will be added, 加入 saves it.</summary>
    public void ShowLink(Guid id)
    {
        if (Vm is not { } vm || vm.HoverInfo(id) is not { } info) return;
        var search = new TextBox { Name = LinkSearchName, MinWidth = 240, PlaceholderText = T("graph.link.search") };
        AutomationProperties.SetName(search, T("graph.link.search"));
        var list = new ListBox { Name = LinkListName, MaxHeight = 200 };
        var preview = new TextBlock { Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, MaxWidth = 280, Text = T("graph.link.pick") };
        var add = new Button { Content = T("graph.link.add"), Classes = { "primary" }, Name = LinkAddName, IsEnabled = false };
        var cancel = new Button { Content = T("graph.edit.cancel"), Name = "GraphLinkCancel" };
        void Fill()
        {
            list.ItemsSource = vm.LinkCandidates(id, search.Text ?? "").Select(e => new ListBoxItem { Content = e.Title, Tag = e.DocumentId }).ToList();
        }
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is ListBoxItem { Tag: Guid target } && vm.LinkText(target) is { } line)
            {
                preview.Text = string.Format(System.Globalization.CultureInfo.CurrentCulture, T("graph.link.preview"), info.Title, line);
                add.IsEnabled = true;
            }
            else { preview.Text = T("graph.link.pick"); add.IsEnabled = false; }
        };
        search.TextChanged += (_, _) => Fill();
        Fill();
        Box("GraphLinkBox", id, new StackPanel
        {
            Spacing = 6, Children = { search, list, preview, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { add, cancel } } },
        });
        add.Click += async (_, _) =>
        {
            if (list.SelectedItem is not ListBoxItem { Tag: Guid target }) return;
            add.IsEnabled = search.IsEnabled = list.IsEnabled = false;
            preview.Text = T("graph.edit.saving");
            var next = await vm.AddLinkAsync(id, target);
            if (next is null) { preview.Text = vm.EditMessage; add.IsEnabled = search.IsEnabled = list.IsEnabled = true; return; }
            CloseEditBox();
        };
        cancel.Click += (_, _) => CloseEditBox();
        Dispatcher.UIThread.Post(() => search.Focus());
    }
}

internal static class GraphViewFind
{
    public static Control? GetVisualDescendantsNamed(this Control root, string name) =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<Control>().FirstOrDefault(c => c.Name == name);
}
