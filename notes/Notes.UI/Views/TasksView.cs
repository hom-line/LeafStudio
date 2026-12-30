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
using DuplexScanPDF.Notes.Knowledge;
using DuplexScanPDF.Notes.UI.ViewModels;

namespace DuplexScanPDF.Notes.UI.Views;

/// <summary>LN3 control names (tests find the controls by these).</summary>
public static class KnowledgeNames
{
    public const string ViewTasks = "NotesViewTasks", ViewTable = "NotesViewTable";
    public const string Tasks = "TasksView", TasksCounts = "TasksCounts", TasksAddBox = "TasksAddBox", TasksAddDue = "TasksAddDue",
        TasksAddPriority = "TasksAddPriority", TasksAdd = "TasksAddButton", TasksFolder = "TasksFolder", TasksSearch = "TasksSearch",
        TasksList = "TasksList", TasksStatus = "TasksStatus", TasksEmpty = "TasksEmpty", TaskCheck = "TaskCheck", TaskOpen = "TaskOpen";
    public static string TasksFilter(TaskFilter f) => "TasksFilter_" + f;

    public const string Leafbase = "LeafbaseView", LeafbaseTable = "LeafbaseTableButton", LeafbaseBoard = "LeafbaseBoardButton",
        LeafbaseFolder = "LeafbaseFolder", LeafbaseTag = "LeafbaseTag", LeafbaseSearch = "LeafbaseSearch", LeafbaseColumns = "LeafbaseColumnsButton",
        LeafbaseStatus = "LeafbaseStatus", LeafbaseUndo = "LeafbaseUndo", LeafbaseAsk = "LeafbaseAsk", LeafbaseAskOk = "LeafbaseAskOk",
        LeafbaseAskCancel = "LeafbaseAskCancel", LeafbaseRows = "LeafbaseRows", LeafbaseBoardPanel = "LeafbaseBoardPanel",
        LeafbaseCard = "LeafbaseCard", LeafbaseStatusMenu = "LeafbaseStatusMenu", LeafbaseOpen = "LeafbaseOpen", LeafbaseEmpty = "LeafbaseEmpty";
    public static string Sort(string key) => "LeafbaseSort_" + key;
    public static string Column(string status) => "LeafbaseColumn_" + (status.Length == 0 ? "none" : status);
    public static string New(string status) => "LeafbaseNew_" + (status.Length == 0 ? "none" : status);
}

internal static class KnowledgeUi
{
    internal static Button Btn(string name, string textKey, string command, object? parameter = null)
    {
        var b = new Button { Name = name, Padding = new Thickness(10, 4), CommandParameter = parameter };
        b.Bind(ContentControl.ContentProperty, new Binding("T[" + textKey + "]"));
        b.Bind(AutomationProperties.NameProperty, new Binding("T[" + textKey + "]"));
        b.Bind(Button.CommandProperty, new Binding(command));
        return b;
    }

    internal static TextBlock Text(string? name, Binding text, bool muted = false)
    {
        var t = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        if (name is not null) t.Name = name;
        if (muted) t.Classes.Add("muted");
        t.Bind(TextBlock.TextProperty, text);
        return t;
    }

    internal static TextBlock Heading(string key)
    {
        var t = Text(null, new Binding("T[" + key + "]"));
        t[!TextBlock.FontSizeProperty] = new DynamicResourceExtension("LeafFont20");
        t.FontWeight = FontWeight.SemiBold;
        return t;
    }

    internal sealed class Same(object value) : Avalonia.Data.Converters.IValueConverter
    {
        public object? Convert(object? v, Type t, object? p, System.Globalization.CultureInfo c) => object.Equals(v, value);
        public object? ConvertBack(object? v, Type t, object? p, System.Globalization.CultureInfo c) => BindingOperations.DoNothing;
    }
}

/// <summary>LN3 (T3-T5 A): 待辦 — every task of the Markdown notes, its filters, a tick written back to its line, and 快速新增 into today's note.</summary>
public sealed class TasksView : UserControl
{
    public TasksView()
    {
        Name = KnowledgeNames.Tasks;
        this[!BackgroundProperty] = new DynamicResourceExtension("NcPage");

        var add = new TextBox { Name = KnowledgeNames.TasksAddBox, MinWidth = 260, MaxLength = 500 };
        add.Bind(TextBox.TextProperty, new Binding(nameof(TasksViewModel.NewText)) { Mode = BindingMode.TwoWay });
        add.Bind(TextBox.PlaceholderTextProperty, new Binding("T[tasks.add.placeholder]"));
        add.Bind(AutomationProperties.NameProperty, new Binding("T[tasks.add.placeholder]"));
        add.KeyDown += (_, e) => { if (e.Key == Key.Enter && DataContext is TasksViewModel vm) { vm.AddCommand.Execute(null); e.Handled = true; } };
        var due = new CalendarDatePicker { Name = KnowledgeNames.TasksAddDue, MinWidth = 140, IsTodayHighlighted = true };
        due.Bind(CalendarDatePicker.SelectedDateProperty, new Binding(nameof(TasksViewModel.NewDue)) { Mode = BindingMode.TwoWay });
        due.Bind(CalendarDatePicker.PlaceholderTextProperty, new Binding("T[tasks.add.due]"));
        due.Bind(AutomationProperties.NameProperty, new Binding("T[tasks.add.due]"));
        var priority = new ComboBox { Name = KnowledgeNames.TasksAddPriority, MinWidth = 110 };
        priority.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(TasksViewModel.PriorityChoices)));
        priority.Bind(SelectingItemsControl.SelectedIndexProperty, new Binding(nameof(TasksViewModel.NewPriority)) { Mode = BindingMode.TwoWay });
        priority.Bind(AutomationProperties.NameProperty, new Binding("T[tasks.add.priority]"));
        var addButton = KnowledgeUi.Btn(KnowledgeNames.TasksAdd, "tasks.add", nameof(TasksViewModel.AddCommand));
        addButton.Classes.Add("primary");

        var filters = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
        foreach (var (f, text) in new[] { (TaskFilter.Open, nameof(TasksViewModel.FilterOpenText)), (TaskFilter.Today, nameof(TasksViewModel.FilterTodayText)),
            (TaskFilter.Overdue, nameof(TasksViewModel.FilterOverdueText)), (TaskFilter.High, nameof(TasksViewModel.FilterHighText)), (TaskFilter.Done, nameof(TasksViewModel.FilterDoneText)) })
        {
            var r = new RadioButton { Name = KnowledgeNames.TasksFilter(f), GroupName = "TasksFilter", CommandParameter = f };
            r.Bind(ContentControl.ContentProperty, new Binding(text));
            r.Bind(AutomationProperties.NameProperty, new Binding(text));
            r.Bind(Button.CommandProperty, new Binding(nameof(TasksViewModel.SetFilterCommand)));
            r.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(TasksViewModel.Filter)) { Converter = new KnowledgeUi.Same(f), Mode = BindingMode.OneWay });
            filters.Children.Add(r);
        }
        var folder = new ComboBox { Name = KnowledgeNames.TasksFolder, MinWidth = 160 };
        folder.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(TasksViewModel.Folders)));
        folder.Bind(SelectingItemsControl.SelectedItemProperty, new Binding(nameof(TasksViewModel.FolderChoice)) { Mode = BindingMode.TwoWay });
        folder.Bind(AutomationProperties.NameProperty, new Binding("T[tasks.folder]"));
        var search = new TextBox { Name = KnowledgeNames.TasksSearch, MinWidth = 220 };
        search.Bind(TextBox.TextProperty, new Binding(nameof(TasksViewModel.Search)) { Mode = BindingMode.TwoWay });
        search.Bind(TextBox.PlaceholderTextProperty, new Binding("T[tasks.search]"));
        search.Bind(AutomationProperties.NameProperty, new Binding("T[tasks.search]"));

        var counts = KnowledgeUi.Text(KnowledgeNames.TasksCounts, new Binding(nameof(TasksViewModel.CountsText)), muted: true);
        var status = KnowledgeUi.Text(KnowledgeNames.TasksStatus, new Binding(nameof(TasksViewModel.StatusText)));
        status.Bind(IsVisibleProperty, new Binding(nameof(TasksViewModel.HasStatus)));
        status[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("NcWarn");

        var top = new StackPanel
        {
            Spacing = 8, Margin = new Thickness(14, 10, 14, 6),
            Children =
            {
                new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 12, Children = { KnowledgeUi.Heading("tasks.title"), counts } },
                new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 6, Children = { add, due, priority, addButton } },
                filters,
                new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 6, Children = { folder, search } },
                status,
            },
        };

        var list = new ListBox { Name = KnowledgeNames.TasksList, Margin = new Thickness(8, 0, 8, 8), Background = Brushes.Transparent, SelectionMode = SelectionMode.Single };
        list.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(TasksViewModel.Rows)));
        list.Bind(AutomationProperties.NameProperty, new Binding("T[tasks.title]"));
        list.ItemTemplate = new FuncDataTemplate<TaskRowViewModel>((row, _) => Row(), supportsRecycling: false);
        var empty = KnowledgeUi.Text(KnowledgeNames.TasksEmpty, new Binding(nameof(TasksViewModel.EmptyText)), muted: true);
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        empty.Margin = new Thickness(24);
        empty.Bind(IsVisibleProperty, new Binding(nameof(TasksViewModel.IsEmpty)));

        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        grid.Children.Add(top);
        var body = new Grid { Children = { list, empty } };
        Grid.SetRow(body, 1);
        grid.Children.Add(body);
        Content = grid;
    }

    private Control Row()
    {
        var check = new CheckBox { Name = KnowledgeNames.TaskCheck, VerticalAlignment = VerticalAlignment.Center };
        check.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(TaskRowViewModel.IsDone)) { Mode = BindingMode.OneWay });
        check.Bind(AutomationProperties.NameProperty, new Binding(nameof(TaskRowViewModel.CheckName)));
        check.Bind(IsEnabledProperty, new Binding(nameof(TaskRowViewModel.IsBusy)) { Converter = Avalonia.Data.Converters.BoolConverters.Not });
        check.Click += (_, _) => { if (check.DataContext is TaskRowViewModel r && DataContext is TasksViewModel vm) vm.ToggleCommand.Execute(r); };
        var text = KnowledgeUi.Text(null, new Binding(nameof(TaskRowViewModel.Text)));
        text.TextWrapping = TextWrapping.Wrap;
        var pri = KnowledgeUi.Text(null, new Binding(nameof(TaskRowViewModel.PriorityText)), muted: true);
        pri.Bind(IsVisibleProperty, new Binding(nameof(TaskRowViewModel.HasPriority)));
        var due = KnowledgeUi.Text(null, new Binding(nameof(TaskRowViewModel.DueText)) { StringFormat = "📅 {0}" }, muted: true);
        due.Bind(IsVisibleProperty, new Binding(nameof(TaskRowViewModel.HasDue)));
        due.Bind(TextBlock.FontWeightProperty, new Binding(nameof(TaskRowViewModel.IsOverdue)) { Converter = new BoldIf() });
        due.Bind(TextBlock.ForegroundProperty, new Binding(nameof(TaskRowViewModel.IsOverdue)) { Converter = new WarnIf(this) });
        var open = new Button { Name = KnowledgeNames.TaskOpen, Padding = new Thickness(8, 2), Classes = { "link" }, VerticalAlignment = VerticalAlignment.Center };
        open.Bind(ContentControl.ContentProperty, new Binding(nameof(TaskRowViewModel.NoteText)));
        open.Bind(AutomationProperties.NameProperty, new Binding(nameof(TaskRowViewModel.NoteText)));
        open.Bind(ToolTip.TipProperty, new Binding("T[tasks.open.tip]"));
        open.Click += (_, _) => { if (open.DataContext is TaskRowViewModel r && DataContext is TasksViewModel vm) vm.OpenCommand.Execute(r); };
        var folder = KnowledgeUi.Text(null, new Binding(nameof(TaskRowViewModel.FolderText)), muted: true);
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto,Auto"), Margin = new Thickness(2, 1) };
        Control[] cells = [check, text, pri, due, open, folder];
        for (int i = 0; i < cells.Length; i++)
        {
            cells[i].Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0);
            Grid.SetColumn(cells[i], i);
            g.Children.Add(cells[i]);
        }
        return g;
    }

    private sealed class BoldIf : Avalonia.Data.Converters.IValueConverter
    {
        public object? Convert(object? v, Type t, object? p, System.Globalization.CultureInfo c) => v is true ? FontWeight.SemiBold : FontWeight.Normal;
        public object? ConvertBack(object? v, Type t, object? p, System.Globalization.CultureInfo c) => BindingOperations.DoNothing;
    }

    private sealed class WarnIf(Control host) : Avalonia.Data.Converters.IValueConverter
    {
        public object? Convert(object? v, Type t, object? p, System.Globalization.CultureInfo c) =>
            v is true && host.TryFindResource("NcWarn", host.ActualThemeVariant, out var b) ? b : AvaloniaProperty.UnsetValue;
        public object? ConvertBack(object? v, Type t, object? p, System.Globalization.CultureInfo c) => BindingOperations.DoNothing;
    }
}
