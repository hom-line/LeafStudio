using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using DuplexScanPDF.Notes.Knowledge;
using DuplexScanPDF.Notes.UI.ViewModels;

namespace DuplexScanPDF.Notes.UI.Views;

/// <summary>LN3 (T6-T10 A): 表格 (one row per Markdown note, sort, the status menu, frontmatter columns) and
/// 狀態看板 (a column per status; drag a card or Alt+←/→ to change its status; Ctrl+click several).</summary>
public sealed class LeafbaseView : UserControl
{
    private static readonly IReadOnlyDictionary<string, double> Widths = new Dictionary<string, double>
    {
        ["title"] = 220, ["status"] = 150, ["folder"] = 120, ["tags"] = 160, ["backlinks"] = 90, ["words"] = 70, ["tasks"] = 70, ["modified"] = 140,
    };
    private const double ExtraWidth = 140, ColumnWidth = 260;
    private readonly StackPanel _header = new() { Orientation = Orientation.Horizontal, Name = "LeafbaseHeader" };
    private readonly ListBox _rows = new() { Name = KnowledgeNames.LeafbaseRows, Background = Brushes.Transparent, SelectionMode = SelectionMode.Single };
    private readonly StackPanel _board = new() { Name = KnowledgeNames.LeafbaseBoardPanel, Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(8) };
    private readonly Dictionary<string, Border> _columnBoxes = new(StringComparer.Ordinal);
    private LeafbaseViewModel? _vm;
    private LeafbaseRowViewModel? _pressed;
    private Point _pressAt;
    private bool _dragging;

    public LeafbaseView()
    {
        Name = KnowledgeNames.Leafbase;
        this[!BackgroundProperty] = new DynamicResourceExtension("NcPage");

        var table = new RadioButton { Name = KnowledgeNames.LeafbaseTable, GroupName = "LeafbaseKind" };
        table.Bind(ContentControl.ContentProperty, new Binding("T[leafbase.kind.table]"));
        table.Bind(AutomationProperties.NameProperty, new Binding("T[leafbase.kind.table]"));
        table.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(LeafbaseViewModel.IsTable)) { Mode = BindingMode.OneWay });
        table.Bind(Button.CommandProperty, new Binding(nameof(LeafbaseViewModel.ShowTableCommand)));
        var board = new RadioButton { Name = KnowledgeNames.LeafbaseBoard, GroupName = "LeafbaseKind" };
        board.Bind(ContentControl.ContentProperty, new Binding("T[leafbase.kind.board]"));
        board.Bind(AutomationProperties.NameProperty, new Binding("T[leafbase.kind.board]"));
        board.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(LeafbaseViewModel.IsBoard)) { Mode = BindingMode.OneWay });
        board.Bind(Button.CommandProperty, new Binding(nameof(LeafbaseViewModel.ShowBoardCommand)));

        var folder = Combo(KnowledgeNames.LeafbaseFolder, nameof(LeafbaseViewModel.Folders), nameof(LeafbaseViewModel.FolderChoice), "leafbase.folder");
        var tag = Combo(KnowledgeNames.LeafbaseTag, nameof(LeafbaseViewModel.TagChoices), nameof(LeafbaseViewModel.TagChoice), "leafbase.tag");
        var search = new TextBox { Name = KnowledgeNames.LeafbaseSearch, MinWidth = 220 };
        search.Bind(TextBox.TextProperty, new Binding(nameof(LeafbaseViewModel.Search)) { Mode = BindingMode.TwoWay });
        search.Bind(TextBox.PlaceholderTextProperty, new Binding("T[leafbase.search]"));
        search.Bind(AutomationProperties.NameProperty, new Binding("T[leafbase.search]"));
        var columns = new Button { Name = KnowledgeNames.LeafbaseColumns, Padding = new Thickness(10, 4) };
        columns.Bind(ContentControl.ContentProperty, new Binding("T[leafbase.columns]"));
        columns.Bind(AutomationProperties.NameProperty, new Binding("T[leafbase.columns]"));
        columns.Bind(IsVisibleProperty, new Binding(nameof(LeafbaseViewModel.IsTable)));
        columns.Click += (_, _) => ShowColumnMenu(columns);

        var status = KnowledgeUi.Text(KnowledgeNames.LeafbaseStatus, new Binding(nameof(LeafbaseViewModel.StatusText)));
        var undo = KnowledgeUi.Btn(KnowledgeNames.LeafbaseUndo, "leafbase.undo", nameof(LeafbaseViewModel.UndoCommand));
        undo.Bind(IsVisibleProperty, new Binding(nameof(LeafbaseViewModel.CanUndo)));
        var statusRow = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, Children = { status, undo } };
        statusRow.Bind(IsVisibleProperty, new Binding(nameof(LeafbaseViewModel.HasStatus)));

        var askOk = KnowledgeUi.Btn(KnowledgeNames.LeafbaseAskOk, "leafbase.move.ok", nameof(LeafbaseViewModel.ConfirmMoveCommand));
        askOk.Classes.Add("primary");
        var ask = new Border
        {
            Name = KnowledgeNames.LeafbaseAsk, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(12),
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    KnowledgeUi.Text(null, new Binding(nameof(LeafbaseViewModel.PendingText))),
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { askOk, KnowledgeUi.Btn(KnowledgeNames.LeafbaseAskCancel, "leafbase.move.cancel", nameof(LeafbaseViewModel.CancelMoveCommand)) } },
                },
            },
        };
        ask[!Border.BackgroundProperty] = new DynamicResourceExtension("NcCard");
        ask[!Border.BorderBrushProperty] = new DynamicResourceExtension("NcBorder");
        ask.Bind(IsVisibleProperty, new Binding(nameof(LeafbaseViewModel.IsAsking)));

        var top = new StackPanel
        {
            Spacing = 8, Margin = new Thickness(14, 10, 14, 6),
            Children =
            {
                new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 12, LineSpacing = 6, Children = { KnowledgeUi.Heading("leafbase.title"), table, board } },
                new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 6, Children = { folder, tag, search, columns } },
                statusRow,
                ask,
            },
        };

        _rows.Bind(AutomationProperties.NameProperty, new Binding("T[leafbase.kind.table]"));
        _rows.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(LeafbaseViewModel.Rows)));
        var tableArea = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(8, 0, 8, 8),
            Content = new DockPanel { LastChildFill = true, Children = { _header, _rows } },
        };
        DockPanel.SetDock(_header, Dock.Top);
        tableArea.Bind(IsVisibleProperty, new Binding(nameof(LeafbaseViewModel.IsTable)));
        var boardArea = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _board };
        boardArea.Bind(IsVisibleProperty, new Binding(nameof(LeafbaseViewModel.IsBoard)));
        var empty = KnowledgeUi.Text(KnowledgeNames.LeafbaseEmpty, new Binding("T[leafbase.empty]"), muted: true);
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        empty.Margin = new Thickness(24);
        empty.Bind(IsVisibleProperty, new Binding(nameof(LeafbaseViewModel.IsEmpty)));

        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        grid.Children.Add(top);
        var body = new Grid { Children = { tableArea, boardArea, empty } };
        Grid.SetRow(body, 1);
        grid.Children.Add(body);
        Content = grid;

        AddHandler(KeyDownEvent, OnKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private static ComboBox Combo(string name, string items, string selected, string labelKey)
    {
        var c = new ComboBox { Name = name, MinWidth = 150 };
        c.Bind(ItemsControl.ItemsSourceProperty, new Binding(items));
        c.Bind(SelectingItemsControl.SelectedItemProperty, new Binding(selected) { Mode = BindingMode.TwoWay });
        c.Bind(AutomationProperties.NameProperty, new Binding("T[" + labelKey + "]"));
        return c;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.PropertyChanged -= OnVm;
        _vm = DataContext as LeafbaseViewModel;
        if (_vm is null) return;
        _vm.PropertyChanged += OnVm;
        BuildTable();
        BuildBoard();
    }

    private void OnVm(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(LeafbaseViewModel.ExtraColumns) or nameof(LeafbaseViewModel.Sort) or nameof(LeafbaseViewModel.Ascending) or "":
                BuildTable(); if (e.PropertyName == "") BuildBoard(); break;
            case nameof(LeafbaseViewModel.Columns): BuildBoard(); break;
            case nameof(LeafbaseViewModel.StatusChoices): BuildTable(); break;
        }
    }

    // ------------------------------------------------------------ table
    private IReadOnlyList<string> Keys => _vm is null ? [] : LeafbaseViewModel.FixedColumns.Concat(_vm.ExtraColumns).ToList();
    private static double ColWidth(string key) => Widths.TryGetValue(key, out var w) ? w : ExtraWidth;

    private static LeafbaseSort? SortOf(string key) => key switch
    {
        "title" => LeafbaseSort.Title, "status" => LeafbaseSort.Status, "folder" => LeafbaseSort.Folder, "backlinks" => LeafbaseSort.Backlinks,
        "words" => LeafbaseSort.Words, "tasks" => LeafbaseSort.Tasks, "modified" => LeafbaseSort.Modified, _ => null,
    };

    private void BuildTable()
    {
        if (_vm is not { } vm) return;
        _header.Children.Clear();
        foreach (string key in Keys)
        {
            string label = vm.ColumnHeading(key);
            if (SortOf(key) is { } sort)
            {
                string arrow = vm.Sort == sort ? (vm.Ascending ? " ↑" : " ↓") : "";
                var b = new Button { Name = KnowledgeNames.Sort(key), Content = label + arrow, Width = ColWidth(key), Padding = new Thickness(6, 3), HorizontalContentAlignment = HorizontalAlignment.Left, Background = Brushes.Transparent, FontWeight = FontWeight.SemiBold };
                AutomationProperties.SetName(b, label);
                b.Click += (_, _) => vm.SortBy(sort);
                _header.Children.Add(b);
            }
            else _header.Children.Add(new TextBlock { Text = label, Width = ColWidth(key), Padding = new Thickness(6, 3), FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        }
        var keys = Keys;
        _rows.ItemTemplate = new FuncDataTemplate<LeafbaseRowViewModel>((row, _) => RowView(vm, keys), supportsRecycling: false);
    }

    private Control RowView(LeafbaseViewModel vm, IReadOnlyList<string> keys)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (string key in keys)
        {
            Control cell = key switch
            {
                "title" => TitleCell(vm),
                "status" => StatusCell(vm),
                "folder" => Cell(nameof(LeafbaseRowViewModel.FolderText)),
                "tags" => Cell(nameof(LeafbaseRowViewModel.TagsText)),
                "backlinks" => Cell(nameof(LeafbaseRowViewModel.BacklinksText)),
                "words" => Cell(nameof(LeafbaseRowViewModel.WordsText)),
                "tasks" => Cell(nameof(LeafbaseRowViewModel.TasksText)),
                "modified" => Cell(nameof(LeafbaseRowViewModel.ModifiedText)),
                _ => ExtraCell(key),
            };
            cell.Width = ColWidth(key);
            panel.Children.Add(cell);
        }
        return panel;
    }

    private static TextBlock Cell(string path)
    {
        var t = new TextBlock { Padding = new Thickness(6, 3), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        t.Bind(TextBlock.TextProperty, new Binding(path));
        t.Bind(ToolTip.TipProperty, new Binding(path));
        return t;
    }

    private static Control ExtraCell(string key)
    {
        var t = new TextBlock { Padding = new Thickness(6, 3), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        t.DataContextChanged += (_, _) => { t.Text = t.DataContext is LeafbaseRowViewModel r ? r.Field(key) : ""; ToolTip.SetTip(t, t.Text); };
        return t;
    }

    private static Control TitleCell(LeafbaseViewModel vm)
    {
        var b = new Button { Name = KnowledgeNames.LeafbaseOpen, Padding = new Thickness(6, 2), Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Left, Classes = { "link" } };
        b.Bind(ContentControl.ContentProperty, new Binding(nameof(LeafbaseRowViewModel.Title)));
        b.Bind(AutomationProperties.NameProperty, new Binding(nameof(LeafbaseRowViewModel.Title)));
        b.Click += (_, _) => { if (b.DataContext is LeafbaseRowViewModel r) vm.OpenCommand.Execute(r); };
        return b;
    }

    private static Control StatusCell(LeafbaseViewModel vm)
    {
        var c = new ComboBox { Name = KnowledgeNames.LeafbaseStatusMenu, ItemsSource = vm.StatusChoices, Margin = new Thickness(2, 1), HorizontalAlignment = HorizontalAlignment.Stretch };
        bool setting = false;
        c.DataContextChanged += (_, _) =>
        {
            if (c.DataContext is not LeafbaseRowViewModel r) return;
            setting = true;
            var choices = vm.StatusChoices;
            c.SelectedItem = choices.FirstOrDefault(s => string.Equals(s.Value, r.Status, StringComparison.OrdinalIgnoreCase)) ?? choices.LastOrDefault();
            c.IsEnabled = r.StatusEditable;
            AutomationProperties.SetName(c, vm.T["leafbase.col.status"] + " " + r.Title);
            setting = false;
        };
        c.SelectionChanged += (_, _) =>
        {
            if (setting || c.DataContext is not LeafbaseRowViewModel r || c.SelectedItem is not StatusChoice s || string.Equals(s.Value, r.Status, StringComparison.Ordinal)) return;
            _ = vm.SetStatusAsync(r, s.Value);
        };
        return c;
    }

    private void ShowColumnMenu(Control at)
    {
        if (_vm is not { } vm) return;
        var flyout = new MenuFlyout();
        if (vm.AvailableFields.Count == 0)
            flyout.Items.Add(new MenuItem { Header = vm.T["leafbase.columns.none"], IsEnabled = false });
        foreach (string key in vm.AvailableFields.Take(40))
        {
            bool on = vm.ExtraColumns.Contains(key, StringComparer.OrdinalIgnoreCase);
            var item = new MenuItem { Header = (on ? "✓ " : "   ") + key, Name = "LeafbaseField_" + key };
            item.Click += (_, _) => vm.ToggleColumn(key);
            flyout.Items.Add(item);
        }
        flyout.ShowAt(at);
    }

    // ------------------------------------------------------------ board
    private void BuildBoard()
    {
        if (_vm is not { } vm) return;
        _board.Children.Clear();
        _columnBoxes.Clear();
        foreach (var col in vm.Columns)
        {
            var cards = new StackPanel { Spacing = 6 };
            foreach (var card in col.Cards) cards.Children.Add(Card(vm, card));
            var heading = new TextBlock { Text = col.Heading, FontWeight = FontWeight.SemiBold, Margin = new Thickness(4, 0, 0, 4) };
            var add = new Button { Name = KnowledgeNames.New(col.Status), Content = "+ " + vm.T["leafbase.new"], Padding = new Thickness(8, 3), HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(add, vm.T["leafbase.new"] + " " + col.Label);
            string status = col.Status;
            add.Click += (_, _) => vm.NewCommand.Execute(status);
            var box = new Border
            {
                Name = KnowledgeNames.Column(col.Status), Width = ColumnWidth, Padding = new Thickness(8), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
                Child = new DockPanel { Children = { heading, add, new ScrollViewer { Content = cards } } },
                Tag = col.Status,
            };
            DockPanel.SetDock(heading, Dock.Top);
            DockPanel.SetDock(add, Dock.Bottom);
            box[!Border.BackgroundProperty] = new DynamicResourceExtension("NcBar");
            box[!Border.BorderBrushProperty] = new DynamicResourceExtension("NcBorder");
            AutomationProperties.SetName(box, col.Heading);
            _columnBoxes[col.Status] = box;
            _board.Children.Add(box);
        }
    }

    private Control Card(LeafbaseViewModel vm, LeafbaseRowViewModel card)
    {
        var title = new TextBlock { Text = card.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var info = new TextBlock { Classes = { "muted" }, TextWrapping = TextWrapping.Wrap,
            Text = string.Join("  ", new[] { card.FolderText, card.TagsText, card.TasksText.Length > 0 ? "☑ " + card.TasksText : "" }.Where(s => s.Length > 0)) };
        var b = new Border
        {
            Name = KnowledgeNames.LeafbaseCard, DataContext = card, Padding = new Thickness(10, 8), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2),
            Child = new StackPanel { Spacing = 2, Children = { title, info } }, Focusable = true, Cursor = new Cursor(StandardCursorType.Hand),
        };
        b[!Border.BackgroundProperty] = new DynamicResourceExtension("NcCard");
        void Paint() => b[!Border.BorderBrushProperty] = new DynamicResourceExtension(card.IsSelected ? "NcAccent" : "NcBorder");
        Paint();
        card.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(LeafbaseRowViewModel.IsSelected)) Paint(); };
        AutomationProperties.SetName(b, card.CardName);
        ToolTip.SetTip(b, vm.T["leafbase.select.tip"]);
        b.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(b).Properties.IsLeftButtonPressed) return;
            _pressed = card; _pressAt = e.GetPosition(this); _dragging = false;
            b.Focus();
            if (e.ClickCount == 2) { _pressed = null; vm.OpenCommand.Execute(card); e.Handled = true; return; }
            e.Pointer.Capture(b);
            e.Handled = true;
        };
        b.PointerMoved += (_, e) =>
        {
            if (_pressed != card) return;
            var p = e.GetPosition(this);
            if (!_dragging && (Math.Abs(p.X - _pressAt.X) > 6 || Math.Abs(p.Y - _pressAt.Y) > 6)) { _dragging = true; b.Opacity = 0.6; }
        };
        b.PointerReleased += (_, e) =>
        {
            if (_pressed != card) return;
            e.Pointer.Capture(null);
            b.Opacity = 1;
            bool ctrl = (e.KeyModifiers & KeyModifiers.Control) != 0;
            if (_dragging) { DropAt(card, e.GetPosition(this)); }
            else vm.Select(card, ctrl);
            _pressed = null; _dragging = false;
            e.Handled = true;
        };
        b.PointerCaptureLost += (_, _) => { b.Opacity = 1; if (_pressed == card) { _pressed = null; _dragging = false; } };
        return b;
    }

    /// <summary>The column under <paramref name="at"/> (this view's coordinates) gets the dragged card, or the chosen
    /// cards when the dragged one is one of them.</summary>
    private void DropAt(LeafbaseRowViewModel card, Point at)
    {
        if (_vm is not { } vm) return;
        foreach (var (status, box) in _columnBoxes)
        {
            if (box.TranslatePoint(new Point(0, 0), this) is not { } origin) continue;
            if (!new Rect(origin, box.Bounds.Size).Contains(at)) continue;
            Drop(card, status);
            return;
        }
    }

    /// <summary>What a drop does (tests call it with the card and the column's status).</summary>
    public void Drop(LeafbaseRowViewModel card, string status)
    {
        if (_vm is not { } vm) return;
        var chosen = vm.SelectedCards;
        var moving = card.IsSelected && chosen.Count > 1 ? chosen : [card];
        _ = vm.MoveAsync(moving, status);
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (_vm is not { IsBoard: true } vm || (e.KeyModifiers & KeyModifiers.Alt) == 0 || (e.KeyModifiers & KeyModifiers.Control) != 0) return;
        if (e.Key == Key.Left) { _ = vm.MoveSelected(-1); e.Handled = true; }
        else if (e.Key == Key.Right) { _ = vm.MoveSelected(1); e.Handled = true; }
    }
}
