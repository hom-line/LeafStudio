using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using DuplexScanPDF.Notes.UI.ViewModels;

namespace DuplexScanPDF.Notes.UI.Views;

/// <summary>LN4 control names (tests find the controls by these).</summary>
public static class ToolsNames
{
    public const string Menu = "NotesToolsMenu", MenuDoctor = "NotesToolsDoctor", MenuBackup = "NotesToolsBackup";
    public const string History = "HistoryPanel", HistoryOpen = "MdHistoryButton", HistoryList = "HistoryList", HistoryRow = "HistoryRow",
        HistoryDiff = "HistoryDiff", HistoryFold = "HistoryFold", HistoryRestore = "HistoryRestore", HistoryClose = "HistoryClose",
        HistoryStatus = "HistoryStatus", HistoryEmpty = "HistoryEmpty", HistoryExcess = "HistoryExcess", HistoryMoveExcess = "HistoryMoveExcess",
        HistoryUndo = "MdHistoryUndo";
    public const string Doctor = "DoctorView", DoctorScore = "DoctorScore", DoctorSummary = "DoctorSummary", DoctorRescan = "DoctorRescan",
        DoctorCancel = "DoctorCancel", DoctorBack = "DoctorBack", DoctorProgress = "DoctorProgress", DoctorStatus = "DoctorStatus",
        DoctorMore = "DoctorMore", DoctorMove = "DoctorMove", DoctorAddYaml = "DoctorAddYaml", DoctorAsk = "DoctorAsk", DoctorAskOk = "DoctorAskOk", DoctorAskCancel = "DoctorAskCancel",
        DoctorItemCheck = "DoctorItemCheck", DoctorItemOpen = "DoctorItemOpen";
    public static string DoctorGroup(string kind) => "DoctorGroup_" + kind;
    public const string Backup = "BackupDialog", BackupFolder = "BackupFolder", BackupPick = "BackupPick", BackupTarget = "BackupTarget",
        BackupStart = "BackupStart", BackupCancel = "BackupCancel", BackupProgress = "BackupProgress", BackupStatus = "BackupStatus";
}

internal static class ToolsUi
{
    internal static readonly IBrush Removed = new SolidColorBrush(Color.FromArgb(0x38, 0xE5, 0x48, 0x4D));
    internal static readonly IBrush Added = new SolidColorBrush(Color.FromArgb(0x38, 0x30, 0xA4, 0x6C));

    internal static Button Btn(string name, string textKey, string command, bool primary = false)
    {
        var b = KnowledgeUi.Btn(name, textKey, command);
        if (primary) b.Classes.Add("primary");
        return b;
    }

    internal static TextBlock Status(string? name, string text, string visible, bool warn = false)
    {
        var t = KnowledgeUi.Text(name, new Binding(text));
        t.Bind(Visual.IsVisibleProperty, new Binding(visible));
        if (warn) t[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("NcWarn");
        return t;
    }

    internal static Border Card(Control content) => new()
    {
        [!Border.BackgroundProperty] = new DynamicResourceExtension("NcCard"),
        [!Border.BorderBrushProperty] = new DynamicResourceExtension("NcBorder"),
        BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(12), Child = content,
    };

    internal sealed class Pick(IBrush? ifTrue, IBrush? ifFalse = null) : Avalonia.Data.Converters.IValueConverter
    {
        public object? Convert(object? v, Type t, object? p, System.Globalization.CultureInfo c) => v is true ? ifTrue : ifFalse;
        public object? ConvertBack(object? v, Type t, object? p, System.Globalization.CultureInfo c) => BindingOperations.DoNothing;
    }
}

/// <summary>LN4 (H3, H4 A): the 版本歷史 panel on the right of a Markdown note's page.</summary>
public sealed class HistoryPanel : UserControl
{
    public HistoryPanel()
    {
        Name = ToolsNames.History;
        var close = ToolsUi.Btn(ToolsNames.HistoryClose, "history.close", nameof(HistoryViewModel.CloseCommand));
        var head = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        head.Children.Add(KnowledgeUi.Heading("history.title"));

        var total = KnowledgeUi.Text(null, new Binding(nameof(HistoryViewModel.TotalText)), muted: true);
        var excess = ToolsUi.Status(ToolsNames.HistoryExcess, nameof(HistoryViewModel.ExcessText), nameof(HistoryViewModel.HasExcess), warn: true);
        var move = ToolsUi.Btn(ToolsNames.HistoryMoveExcess, "history.excess.move", nameof(HistoryViewModel.MoveExcessCommand));
        move.Bind(Visual.IsVisibleProperty, new Binding(nameof(HistoryViewModel.HasExcess)));
        var empty = ToolsUi.Status(ToolsNames.HistoryEmpty, nameof(HistoryViewModel.EmptyText), nameof(HistoryViewModel.IsEmpty));
        empty.Classes.Add("muted");
        var loading = new ProgressBar { IsIndeterminate = true, Height = 4, IsHitTestVisible = false };
        loading.Bind(Visual.IsVisibleProperty, new Binding(nameof(HistoryViewModel.IsLoading)));

        var list = new ListBox { Name = ToolsNames.HistoryList, MaxHeight = 220, Background = Brushes.Transparent, SelectionMode = SelectionMode.Single };
        list.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(HistoryViewModel.Rows)));
        list.Bind(AutomationProperties.NameProperty, new Binding("T[history.title]"));
        list.Bind(Visual.IsVisibleProperty, new Binding(nameof(HistoryViewModel.HasRows)));
        list.ItemTemplate = new FuncDataTemplate<HistoryRowViewModel>((_, _) => Row(), supportsRecycling: false);
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is HistoryRowViewModel r && DataContext is HistoryViewModel vm && !ReferenceEquals(vm.Selected, r)) vm.SelectCommand.Execute(r);
        };

        var diffHeading = KnowledgeUi.Text(null, new Binding(nameof(HistoryViewModel.DiffHeading)));
        diffHeading.FontWeight = FontWeight.SemiBold;
        var legend = KnowledgeUi.Text(null, new Binding(nameof(HistoryViewModel.LegendText)), muted: true);
        var restore = ToolsUi.Btn(ToolsNames.HistoryRestore, "history.restore", nameof(HistoryViewModel.RestoreCommand), primary: true);
        var status = ToolsUi.Status(ToolsNames.HistoryStatus, nameof(HistoryViewModel.StatusText), nameof(HistoryViewModel.HasStatus));
        var chunks = new ItemsControl { Name = ToolsNames.HistoryDiff };
        chunks.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(HistoryViewModel.Chunks)));
        chunks.Bind(AutomationProperties.NameProperty, new Binding("T[history.diff]"));
        chunks.ItemTemplate = new FuncDataTemplate<DiffChunkViewModel>((_, _) => Chunk(), supportsRecycling: false);
        var diff = new StackPanel
        {
            Spacing = 6,
            Children = { new WrapPanel { ItemSpacing = 8, LineSpacing = 4, Children = { diffHeading, restore } }, legend, chunks },
        };
        diff.Bind(Visual.IsVisibleProperty, new Binding(nameof(HistoryViewModel.HasSelected)));

        var stack = new StackPanel { Spacing = 8, Children = { head, total, excess, move, loading, empty, list, status, diff } };
        var scroll = new ScrollViewer { Content = stack, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Content = new Border
        {
            [!Border.BackgroundProperty] = new DynamicResourceExtension("NcCard"),
            [!Border.BorderBrushProperty] = new DynamicResourceExtension("NcBorder"),
            BorderThickness = new Thickness(1, 0, 0, 0), Padding = new Thickness(12), Child = scroll,
        };
    }

    private static Control Row()
    {
        var time = KnowledgeUi.Text(null, new Binding(nameof(HistoryRowViewModel.TimeText)));
        var size = KnowledgeUi.Text(null, new Binding(nameof(HistoryRowViewModel.SizeText)), muted: true);
        var change = KnowledgeUi.Text(null, new Binding(nameof(HistoryRowViewModel.ChangeText)), muted: true);
        var source = KnowledgeUi.Text(null, new Binding(nameof(HistoryRowViewModel.SourceText)));
        source.Bind(Visual.IsVisibleProperty, new Binding(nameof(HistoryRowViewModel.HasSource)));
        source[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("NcAccent");
        var panel = new WrapPanel { Name = ToolsNames.HistoryRow, ItemSpacing = 8, Children = { time, size, change, source } };
        panel.Bind(AutomationProperties.NameProperty, new Binding(nameof(HistoryRowViewModel.AccessibleName)));
        return panel;
    }

    private static Control Chunk()
    {
        var fold = new Button { Name = ToolsNames.HistoryFold, Padding = new Thickness(8, 2), Classes = { "link" } };
        fold.Bind(ContentControl.ContentProperty, new Binding(nameof(DiffChunkViewModel.FoldText)));
        fold.Bind(AutomationProperties.NameProperty, new Binding(nameof(DiffChunkViewModel.FoldText)));
        fold.Bind(Button.CommandProperty, new Binding(nameof(DiffChunkViewModel.ToggleCommand)));
        fold.Bind(Visual.IsVisibleProperty, new Binding(nameof(DiffChunkViewModel.IsFoldable)));
        var lines = new ItemsControl();
        lines.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(DiffChunkViewModel.Lines)));
        lines.Bind(Visual.IsVisibleProperty, new Binding(nameof(DiffChunkViewModel.IsOpen)));
        lines.ItemTemplate = new FuncDataTemplate<DiffLineViewModel>((_, _) => Line(), supportsRecycling: false);
        return new StackPanel { Children = { fold, lines } };
    }

    private static Control Line()
    {
        var mono = new FontFamily("Cascadia Mono, Consolas, Microsoft JhengHei UI, monospace");
        var number = new TextBlock { FontFamily = mono, MinWidth = 40, TextAlignment = TextAlignment.Right, Opacity = 0.6, Margin = new Thickness(0, 0, 6, 0) };
        number.Bind(TextBlock.TextProperty, new Binding(nameof(DiffLineViewModel.NumberText)));
        var sign = new TextBlock { FontFamily = mono, Width = 14, FontWeight = FontWeight.SemiBold };
        sign.Bind(TextBlock.TextProperty, new Binding(nameof(DiffLineViewModel.Sign)));
        var text = new TextBlock { FontFamily = mono, TextWrapping = TextWrapping.Wrap };
        text.Bind(TextBlock.TextProperty, new Binding(nameof(DiffLineViewModel.Text)));
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*") };
        Grid.SetColumn(sign, 1); Grid.SetColumn(text, 2);
        g.Children.Add(number); g.Children.Add(sign); g.Children.Add(text);
        var b = new Border { Child = g, Padding = new Thickness(2, 0) };
        b.Bind(Border.BackgroundProperty, new MultiBinding
        {
            Bindings = { new Binding(nameof(DiffLineViewModel.IsAdded)), new Binding(nameof(DiffLineViewModel.IsRemoved)) },
            Converter = new FuncMultiValueConverter<object?, IBrush?>(v => { var a = v.ToArray(); return a[0] is true ? ToolsUi.Added : a[1] is true ? ToolsUi.Removed : Brushes.Transparent; }),
        });
        return b;
    }
}

/// <summary>LN4 (H8～H10 A): 筆記健檢 — the score, the four kinds of problems, and their fixes.</summary>
public sealed class DoctorView : UserControl
{
    public DoctorView()
    {
        Name = ToolsNames.Doctor;
        this[!BackgroundProperty] = new DynamicResourceExtension("NcPage");
        var back = ToolsUi.Btn(ToolsNames.DoctorBack, "doctor.back", nameof(DoctorViewModel.BackCommand));
        var rescan = ToolsUi.Btn(ToolsNames.DoctorRescan, "doctor.rescan", nameof(DoctorViewModel.ScanCommand));
        var cancel = ToolsUi.Btn(ToolsNames.DoctorCancel, "doctor.cancel", nameof(DoctorViewModel.CancelScanCommand));
        cancel.Bind(Visual.IsVisibleProperty, new Binding(nameof(DoctorViewModel.IsScanning)));
        var score = KnowledgeUi.Text(ToolsNames.DoctorScore, new Binding(nameof(DoctorViewModel.ScoreText)));
        score[!TextBlock.FontSizeProperty] = new DynamicResourceExtension("LeafFont20");
        score.FontWeight = FontWeight.SemiBold;
        score[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("NcAccent");
        var how = KnowledgeUi.Text(null, new Binding(nameof(DoctorViewModel.ScoreHow)), muted: true);
        how.Bind(Visual.IsVisibleProperty, new Binding(nameof(DoctorViewModel.HasReport)));
        var summary = KnowledgeUi.Text(ToolsNames.DoctorSummary, new Binding(nameof(DoctorViewModel.SummaryText)));
        var progress = ToolsUi.Status(ToolsNames.DoctorProgress, nameof(DoctorViewModel.ProgressText), nameof(DoctorViewModel.IsScanning));
        var skipped = ToolsUi.Status(null, nameof(DoctorViewModel.LinksSkippedText), nameof(DoctorViewModel.LinksSkipped), warn: true);
        var status = ToolsUi.Status(ToolsNames.DoctorStatus, nameof(DoctorViewModel.StatusText), nameof(DoctorViewModel.HasStatus));

        var askText = KnowledgeUi.Text(null, new Binding(nameof(DoctorViewModel.AskText)));
        var ask = ToolsUi.Card(new StackPanel
        {
            Spacing = 8,
            Children =
            {
                askText,
                new WrapPanel { ItemSpacing = 8, Children = { ToolsUi.Btn(ToolsNames.DoctorAskOk, "doctor.ask.ok", nameof(DoctorViewModel.ConfirmCommand), primary: true),
                    ToolsUi.Btn(ToolsNames.DoctorAskCancel, "detail.cancel", nameof(DoctorViewModel.CancelAskCommand)) } },
            },
        });
        ask.Name = ToolsNames.DoctorAsk;
        ask.Bind(Visual.IsVisibleProperty, new Binding(nameof(DoctorViewModel.IsAsking)));

        var top = new StackPanel
        {
            Spacing = 8, Margin = new Thickness(14, 10, 14, 6),
            Children =
            {
                new WrapPanel { ItemSpacing = 10, LineSpacing = 6, Children = { back, KnowledgeUi.Heading("doctor.title"), rescan, cancel } },
                new WrapPanel { ItemSpacing = 12, Children = { score, summary } },
                how, progress, skipped, status, ask,
            },
        };
        var groups = new ItemsControl { Margin = new Thickness(14, 0, 14, 14) };
        groups.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(DoctorViewModel.Groups)));
        groups.ItemTemplate = new FuncDataTemplate<DoctorGroupViewModel>((g, _) => Group(), supportsRecycling: false);
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        grid.Children.Add(top);
        var scroll = new ScrollViewer { Content = groups };
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);
        Content = grid;
    }

    private Control Group()
    {
        var heading = KnowledgeUi.Text(null, new Binding(nameof(DoctorGroupViewModel.Heading)));
        heading.FontWeight = FontWeight.SemiBold;
        var why = KnowledgeUi.Text(null, new Binding(nameof(DoctorGroupViewModel.Why)), muted: true);
        var items = new ItemsControl();
        items.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(DoctorGroupViewModel.Shown)));
        items.ItemTemplate = new FuncDataTemplate<DoctorItemViewModel>((_, _) => Item(), supportsRecycling: false);
        var more = new Button { Name = ToolsNames.DoctorMore, Padding = new Thickness(10, 4), Classes = { "link" } };
        more.Bind(ContentControl.ContentProperty, new Binding(nameof(DoctorGroupViewModel.MoreText)));
        more.Bind(AutomationProperties.NameProperty, new Binding(nameof(DoctorGroupViewModel.MoreText)));
        more.Bind(Button.CommandProperty, new Binding(nameof(DoctorGroupViewModel.ShowMoreCommand)));
        more.Bind(Visual.IsVisibleProperty, new Binding(nameof(DoctorGroupViewModel.HasMore)));
        var actions = new WrapPanel { ItemSpacing = 8 };
        var stack = new StackPanel { Spacing = 6, Children = { heading, why, actions, items, more } };
        var card = ToolsUi.Card(stack);
        card.Margin = new Thickness(0, 0, 0, 10);
        card.DataContextChanged += (_, _) =>
        {
            actions.Children.Clear();
            if (card.DataContext is not DoctorGroupViewModel g) return;
            card.Name = ToolsNames.DoctorGroup(g.Kind);
            if (g.HasItems && g.Kind == "attachment") actions.Children.Add(GroupButton(ToolsNames.DoctorMove, "doctor.move", nameof(DoctorViewModel.MoveCommand)));
            if (g.HasItems && g.Kind == "yaml") actions.Children.Add(GroupButton(ToolsNames.DoctorAddYaml, "doctor.add_yaml", nameof(DoctorViewModel.AddYamlCommand)));
        };
        return card;
    }

    /// <summary>A group's button works on the page's view model (the button's own context is the group).</summary>
    private Button GroupButton(string name, string key, string command)
    {
        var b = new Button { Name = name, Padding = new Thickness(10, 4) };
        b.Bind(ContentControl.ContentProperty, new Binding("T[" + key + "]"));
        b.Bind(AutomationProperties.NameProperty, new Binding("T[" + key + "]"));
        b.Bind(Button.CommandProperty, new Binding("DataContext." + command) { Source = this });
        return b;
    }

    private Control Item()
    {
        var check = new CheckBox { Name = ToolsNames.DoctorItemCheck, VerticalAlignment = VerticalAlignment.Center };
        check.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(DoctorItemViewModel.IsChecked)) { Mode = BindingMode.TwoWay });
        check.Bind(Visual.IsVisibleProperty, new Binding(nameof(DoctorItemViewModel.CanCheck)));
        check.Bind(AutomationProperties.NameProperty, new Binding(nameof(DoctorItemViewModel.AccessibleName)));
        var text = KnowledgeUi.Text(null, new Binding(nameof(DoctorItemViewModel.Text)));
        var detail = KnowledgeUi.Text(null, new Binding(nameof(DoctorItemViewModel.Detail)), muted: true);
        var open = new Button { Name = ToolsNames.DoctorItemOpen, Padding = new Thickness(8, 2), Classes = { "link" } };
        open.Bind(ContentControl.ContentProperty, new Binding(nameof(DoctorItemViewModel.OpenText)));
        open.Bind(AutomationProperties.NameProperty, new Binding(nameof(DoctorItemViewModel.AccessibleName)));
        open.Bind(Visual.IsVisibleProperty, new Binding(nameof(DoctorItemViewModel.CanOpen)));
        open.Click += (_, _) => { if (open.DataContext is DoctorItemViewModel i && DataContext is DoctorViewModel vm) vm.OpenCommand.Execute(i); };
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), Margin = new Thickness(2, 1) };
        Control[] cells = [check, text, detail, open];
        for (int i = 0; i < cells.Length; i++)
        {
            cells[i].Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0);
            Grid.SetColumn(cells[i], i);
            g.Children.Add(cells[i]);
        }
        return g;
    }
}

/// <summary>LN4 (H11, H12 A): 備份成 ZIP — which folder, where to, progress and the outcome.</summary>
public sealed class BackupDialog : UserControl
{
    public BackupDialog()
    {
        Name = ToolsNames.Backup;
        var folder = new ComboBox { Name = ToolsNames.BackupFolder, MinWidth = 320, HorizontalAlignment = HorizontalAlignment.Stretch };
        folder.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(BackupViewModel.Folders)));
        folder.Bind(SelectingItemsControl.SelectedItemProperty, new Binding(nameof(BackupViewModel.Folder)) { Mode = BindingMode.TwoWay });
        folder.Bind(AutomationProperties.NameProperty, new Binding("T[backup.folder]"));
        folder.Bind(IsEnabledProperty, new Binding(nameof(BackupViewModel.IsRunning)) { Converter = Avalonia.Data.Converters.BoolConverters.Not });
        var target = KnowledgeUi.Text(ToolsNames.BackupTarget, new Binding(nameof(BackupViewModel.TargetText)), muted: true);
        var what = KnowledgeUi.Text(null, new Binding(nameof(BackupViewModel.WhatText)), muted: true);
        var bar = new ProgressBar { Name = ToolsNames.BackupProgress, Minimum = 0, Maximum = 100, Height = 6 };
        bar.Bind(RangeBase.ValueProperty, new Binding(nameof(BackupViewModel.ProgressValue)));
        bar.Bind(Visual.IsVisibleProperty, new Binding(nameof(BackupViewModel.IsRunning)));
        var progress = ToolsUi.Status(null, nameof(BackupViewModel.ProgressText), nameof(BackupViewModel.IsRunning));
        var status = ToolsUi.Status(ToolsNames.BackupStatus, nameof(BackupViewModel.StatusText), nameof(BackupViewModel.HasStatus));
        var body = new StackPanel
        {
            Spacing = 8, MinWidth = 380, MaxWidth = 560,
            Children =
            {
                KnowledgeUi.Heading("backup.title"),
                KnowledgeUi.Text(null, new Binding("T[backup.folder]")), folder, what,
                new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Children = { ToolsUi.Btn(ToolsNames.BackupPick, "backup.pick", nameof(BackupViewModel.PickCommand)), target } },
                bar, progress, status,
                new WrapPanel { ItemSpacing = 8, Children = { ToolsUi.Btn(ToolsNames.BackupStart, "backup.start", nameof(BackupViewModel.StartCommand), primary: true),
                    ToolsUi.Btn(ToolsNames.BackupCancel, "backup.close", nameof(BackupViewModel.CancelCommand)) } },
            },
        };
        var card = ToolsUi.Card(body);
        card.HorizontalAlignment = HorizontalAlignment.Center;
        card.VerticalAlignment = VerticalAlignment.Center;
        card.Margin = new Thickness(16);
        Content = new Border { Background = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0)), Child = card };
    }
}
