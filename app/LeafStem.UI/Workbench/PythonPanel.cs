using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI.Design;
using LeafStem.Engine.Python;
using LeafStem.Engine.Terminal;

namespace LeafStem.UI.Workbench;

/// <summary>S6.76: 終端機 and Python, the two tabs of the panel under the files.</summary>
internal static class BottomTabs
{
    public const string TerminalName = "WorkbenchBottomTerminal", PythonName = "WorkbenchBottomPython";

    public static Control Strip(Func<string, string> t, WorkbenchViewModel vm, bool python)
    {
        Button Tab(string name, string key, bool chosen, bool toPython)
        {
            var text = new TextBlock { Text = t(key), FontWeight = chosen ? FontWeight.SemiBold : FontWeight.Normal };
            text[!TextBlock.ForegroundProperty] = Leaf.Res(chosen ? "Text" : "Muted");
            var tab = new Button { Name = name, Content = text, Padding = new Thickness(6, 2), MinHeight = 0, Background = Brushes.Transparent, BorderThickness = new Thickness(0, 0, 0, chosen ? 2 : 0) };
            tab[!Button.BorderBrushProperty] = Leaf.Res("Accent");
            AutomationProperties.SetName(tab, t(key));
            tab.Click += (_, _) => vm.ShowPython(toPython);
            return tab;
        }
        return new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center,
            Children = { Tab(TerminalName, "workbench.terminal", !python, false), Tab(PythonName, "workbench.python", python, true) },
        };
    }
}


/// <summary>S6.76 (P2, P3 A): the 「Python」 tab: [n] and the first line of each run, what it said (errors marked, their files as buttons), its
/// value and pictures; 中斷, 重新開始, 清除, the python used and its menu; the variables at the right, a table of one under them.</summary>
internal sealed class PythonPanel : Border
{
    public const string PanelName = "WorkbenchPython", CellsName = "WorkbenchPythonCells", VariablesName = "WorkbenchPythonVariables",
        StateName = "WorkbenchPythonState", InterruptName = "WorkbenchPythonInterrupt", RestartName = "WorkbenchPythonRestart",
        ClearName = "WorkbenchPythonClear", CloseName = "WorkbenchPythonClose", ProgramName = "WorkbenchPythonProgram", OffName = "WorkbenchPythonOff",
        AllowName = "WorkbenchPythonAllow", LinkName = "WorkbenchPythonLink", TableName = "WorkbenchPythonTable", HintName = "WorkbenchPythonHint",
        PlotName = "WorkbenchPythonPlot";

    /// <summary>Lines of one run drawn; the rest stay in the run.</summary>
    public const int ShownLines = 2000;

    private readonly Func<string, string> _t;
    private readonly WorkbenchViewModel _vm;
    private readonly TextBlock _state, _hint;
    private readonly LeafButton _interrupt, _restart;
    private readonly Button _program;
    private readonly ListBox _cells, _variables;
    private readonly Control _off;
    private readonly ContentControl _table;
    private readonly Grid _side;
    private readonly Avalonia.Collections.AvaloniaList<PythonCell> _shown = [];
    private readonly DispatcherTimer _clock;
    private int _cleared = -1;
    private bool _queued;

    public event Action<TerminalFileLink>? Chosen;
    public event Action? Closing;
    /// <summary>The person asked to choose a python (the page has the window's file picker).</summary>
    public event Action? Choose;

    public PythonPanel(Func<string, string> t, WorkbenchViewModel vm, UiPrefs? prefs, bool english)
    {
        (_t, _vm) = (t, vm);
        Name = PanelName;
        BorderThickness = new Thickness(0, 1, 0, 0);
        this[!BorderBrushProperty] = Leaf.Res("Border");
        this[!BackgroundProperty] = Leaf.Res("Bar");
        AutomationProperties.SetName(this, t("workbench.python"));

        _state = new TextBlock { Name = StateName, VerticalAlignment = VerticalAlignment.Center, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
        _state[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        AutomationProperties.SetLiveSetting(_state, AutomationLiveSetting.Polite);
        LeafButton Word(string name, string key, LeafButtonKind kind, Action click)
        {
            var b = new LeafButton(kind, t(key), prefs: prefs, english: english) { Name = name };
            b.Click += (_, _) => click();
            return b;
        }
        _interrupt = Word(InterruptName, "workbench.python.interrupt", LeafButtonKind.Secondary, () => _ = _vm.RestartPython());
        _restart = Word(RestartName, "workbench.python.restart", LeafButtonKind.Secondary, () => _ = _vm.RestartPython());
        var clear = Word(ClearName, "workbench.python.clear", LeafButtonKind.Secondary, () => _vm.ClearPython());
        var close = new LeafButton(LeafButtonKind.Icon, t("workbench.terminal.close"), "close", prefs, english) { Name = CloseName };
        close.Click += (_, _) => Closing?.Invoke();
        var programText = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 360, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
        programText[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        _program = new Button { Name = ProgramName, Content = programText, Padding = new Thickness(4, 0), MinHeight = 0, Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        AutomationProperties.SetName(_program, t("workbench.python.menu"));
        ToolTip.SetTip(_program, t("workbench.python.menu"));
        _program.Flyout = Menu();
        var head = new DockPanel { Margin = new Thickness(10, 4, 6, 2) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _program, _interrupt, _restart, clear, close } };
        DockPanel.SetDock(right, Dock.Right);
        head.Children.Add(right);
        head.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { BottomTabs.Strip(t, vm, python: true), _state } });

        _cells = new ListBox
        {
            Name = CellsName, Background = Brushes.Transparent, Padding = new Thickness(6, 0), FlowDirection = FlowDirection.LeftToRight,
            ItemTemplate = new FuncDataTemplate<PythonCell?>((cell, _) => cell is null ? new TextBlock() : new PythonCellBox(cell, this), supportsRecycling: false),
            ItemsSource = _shown,
        };
        AutomationProperties.SetName(_cells, t("workbench.python.output"));
        _hint = new TextBlock { Name = HintName, Text = t("workbench.python.hint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 8), IsHitTestVisible = false };
        _hint[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");

        var varsTitle = new TextBlock { Text = t("workbench.python.variables"), FontWeight = FontWeight.SemiBold, Margin = new Thickness(8, 4) };
        _variables = new ListBox
        {
            Name = VariablesName, Background = Brushes.Transparent, FlowDirection = FlowDirection.LeftToRight,
            ItemTemplate = new FuncDataTemplate<PythonVariableEntry?>((v, _) => Variable(v), supportsRecycling: false),
        };
        AutomationProperties.SetName(_variables, t("workbench.python.variables"));
        _variables.DoubleTapped += (_, _) => ShowTable(_variables.SelectedItem as PythonVariableEntry);
        _variables.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) ShowTable(_variables.SelectedItem as PythonVariableEntry); };
        _table = new ContentControl { Name = TableName, IsVisible = false };
        var side = _side = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), Children = { varsTitle, _variables, _table } };
        Grid.SetRow(_variables, 1);
        Grid.SetRow(_table, 2);
        var sideBorder = new Border { BorderThickness = new Thickness(1, 0, 0, 0), Child = side };
        sideBorder[!BorderBrushProperty] = Leaf.Res("Border");

        var split = new GridSplitter { Width = 5, Background = Brushes.Transparent, ResizeDirection = GridResizeDirection.Columns };
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,300"), Children = { _cells, _hint, split, sideBorder } };
        Grid.SetColumn(split, 1);
        Grid.SetColumn(sideBorder, 2);

        var allow = Word(AllowName, "workbench.run.allow", LeafButtonKind.Primary, () => _ = _vm.AskToRun());
        var offText = new TextBlock { Text = t("workbench.run.offline"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        _off = new StackPanel { Name = OffName, Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(10, 4, 10, 6), Children = { offText, allow } };

        var all = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), Children = { head, body, _off } };
        Grid.SetRow(body, 1);
        Grid.SetRow(_off, 2);
        Child = all;

        _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clock.Tick += (_, _) => ShowState();
        AttachedToVisualTree += (_, _) =>
        {
            _vm.PythonChanged -= Soon;
            _vm.PythonChanged += Soon;
            _vm.TerminalChanged -= ShowSwitch;          // the switch (not all of it: the 終端機 says much)
            _vm.TerminalChanged += ShowSwitch;
            Show();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _vm.PythonChanged -= Soon;
            _vm.TerminalChanged -= ShowSwitch;
            _clock.Stop();
        };
        Show();
    }

    internal ListBox Cells => _cells;
    internal ListBox Variables => _variables;
    internal ContentControl Table => _table;

    public void FocusList() => Dispatcher.UIThread.Post(() => (_shown.Count > 0 ? _cells : (Control)_program).Focus(), DispatcherPriority.Input);

    private void Soon()
    {
        if (_queued) return;
        _queued = true;
        Dispatcher.UIThread.Post(() => { _queued = false; Show(); }, DispatcherPriority.Background);
    }

    private void ShowSwitch() => _off.IsVisible = !_vm.RunAllowed && !_vm.PythonBusy;

    public void Show()
    {
        _off.IsVisible = !_vm.RunAllowed && !_vm.PythonBusy;
        _interrupt.IsVisible = _vm.PythonBusy;
        _restart.IsVisible = !_vm.PythonBusy && _vm.PythonProcess is not null;
        ShowState();
        if (_vm.PythonBusy) _clock.Start();
        else _clock.Stop();
        Follow();
        _hint.IsVisible = _shown.Count == 0;
        if (!ReferenceEquals(_variables.ItemsSource, _vm.PythonVariables))
        {
            _variables.ItemsSource = _vm.PythonVariables;
            SetTable(false);
        }
        if (_programFor != (_vm.Root, _vm.PythonChoice))
        {
            _programFor = (_vm.Root, _vm.PythonChoice);
            _ = ShowProgram();
        }
    }

    private (string?, int) _programFor = ("", -1);

    private async Task ShowProgram()
    {
        string name = await _vm.PythonName();
        ((TextBlock)_program.Content!).Text = string.Format(CultureInfo.InvariantCulture, _t("workbench.python.using"), name.Length == 0 ? "—" : name);
        ToolTip.SetTip(_program, name.Length == 0 ? _t("workbench.python.menu") : name);
    }

    private void ShowState()
    {
        if (_vm.PythonSince is { } since)
        {
            var took = DateTimeOffset.Now - since;
            _state.Text = string.Format(CultureInfo.InvariantCulture, _t("workbench.python.running"), took.ToString(took.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture));
        }
        else _state.Text = "";
    }

    /// <summary>New runs are added; the last run (which may still change) is drawn again; after 清除 all again.</summary>
    private void Follow()
    {
        var cells = _vm.PythonCells;
        if (_cleared != _vm.PythonCleared || _shown.Count > cells.Count || _shown.Count > 0 && cells.Count > 0 && !ReferenceEquals(_shown[0], cells[Math.Max(0, cells.Count - _shown.Count)]))
        {
            _cleared = _vm.PythonCleared;
            _shown.Clear();
        }
        bool atEnd = _cells.Scroll is not { } scroll || scroll.Offset.Y + scroll.Viewport.Height >= scroll.Extent.Height - 4;
        // the runs drawn add what is new (the list itself does not draw them again: 1 MB of output would take a while each time)
        foreach (var box in _cells.GetVisualDescendants().OfType<PythonCellBox>()) box.Refresh();
        for (int i = _shown.Count; i < cells.Count; i++) _shown.Add(cells[i]);
        if (atEnd && _shown.Count > 0) Dispatcher.UIThread.Post(ToEnd, DispatcherPriority.Background);
    }

    /// <summary>To the end of the last run, not to its top (a run taller than the panel would jump up otherwise).</summary>
    private void ToEnd()
    {
        if (_cells.ItemCount == 0) return;
        _cells.ScrollIntoView(_cells.ItemCount - 1);          // made, so that its height counts
        Dispatcher.UIThread.Post(() => (_cells.Scroll as ScrollViewer)?.ScrollToEnd(), DispatcherPriority.Background);
    }

    /// <summary>The table and the variables share the column: each half while the table is open.</summary>
    private void SetTable(bool open)
    {
        _table.IsVisible = open;
        _side.RowDefinitions[2].Height = open ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
    }

    internal string Text(string key) => _t(key);

    internal void GoTo(TerminalFileLink link) => Chosen?.Invoke(link);

    private Control Variable(PythonVariableEntry? v)
    {
        if (v is null) return new TextBlock();
        var name = new TextBlock { Text = v.Name, FontFamily = CodeView.Font, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var kind = new TextBlock { Text = v.TypeName + (v.ShapeOrLength is { Length: > 0 } shape && shape != "-" && shape != "1" ? "  " + shape : ""), TextTrimming = TextTrimming.CharacterEllipsis, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
        kind[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        var value = new TextBlock { Text = v.SummaryValue, FontFamily = CodeView.Font, TextTrimming = TextTrimming.CharacterEllipsis, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
        var row = new StackPanel { Spacing = 0, Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { name, kind } }, value } };
        AutomationProperties.SetName(row, v.Name + " " + v.TypeName + " " + v.SummaryValue);
        ToolTip.SetTip(row, v.SummaryValue);
        return row;
    }

    /// <summary>The first rows and columns of a list, a dict, an array or a table; only to read.</summary>
    internal void ShowTable(PythonVariableEntry? v)
    {
        if (v?.TablePreview is not { } table || table.Columns.Count == 0)
        {
            SetTable(false);
            return;
        }
        var grid = new Grid { Margin = new Thickness(8, 4) };
        int columns = table.Columns.Count;
        for (int c = 0; c < columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        int rows = table.Rows.Count + 1;
        for (int r = 0; r < rows; r++) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        void Put(string text, int r, int c, bool head)
        {
            var cell = new TextBlock { Text = text, FontFamily = CodeView.Font, Margin = new Thickness(0, 0, 12, 0), FontWeight = head ? FontWeight.SemiBold : FontWeight.Normal, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
            Grid.SetRow(cell, r);
            Grid.SetColumn(cell, c);
            grid.Children.Add(cell);
        }
        for (int c = 0; c < columns; c++) Put(table.Columns[c], 0, c, true);
        for (int r = 0; r < table.Rows.Count; r++)
            for (int c = 0; c < Math.Min(columns, table.Rows[r].Count); c++) Put(table.Rows[r][c], r + 1, c, false);
        var title = new TextBlock
        {
            Text = string.Format(CultureInfo.InvariantCulture, _t("workbench.python.table"), v.Name, table.Rows.Count, table.TotalRows), Margin = new Thickness(8, 4, 8, 0),
            [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small),
        };
        title[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        var close = new Button { Content = "×", Padding = new Thickness(6, 0), MinHeight = 0, Background = Brushes.Transparent };
        AutomationProperties.SetName(close, _t("workbench.python.table.close"));
        close.Click += (_, _) => SetTable(false);
        var top = new DockPanel { Children = { close, title } };
        DockPanel.SetDock(close, Dock.Right);
        var scroll = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Content = grid };
        var all = new DockPanel { Children = { top, scroll } };
        DockPanel.SetDock(top, Dock.Top);
        var frame = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = all };
        frame[!BorderBrushProperty] = Leaf.Res("Border");
        _table.Content = frame;
        SetTable(true);
    }

    /// <summary>選擇 Python…, the PATH's, and every Python found (S6.79): at the top of the panel it opens upwards, over the text (the window's own
    /// placement can go wrong near its bottom).</summary>
    private LeafMenuFlyout Menu() => PythonMenu.Make(_t, _vm, () => Choose?.Invoke(), PlacementMode.TopEdgeAlignedRight);
}

/// <summary>S6.79: the menu that chooses the folder's Python, for the panel and the notebooks (one Python for each folder, as the person chose).</summary>
internal static class PythonMenu
{
    public const string ItemName = "WorkbenchPythonChoice";

    public static LeafMenuFlyout Make(Func<string, string> t, WorkbenchViewModel vm, Action choose, PlacementMode placement)
    {
        var menu = new LeafMenuFlyout { Placement = placement, CustomPopupPlacementCallback = null };
        var pick = new MenuItem { Header = t("workbench.python.choose") };
        pick.Click += (_, _) => choose();
        var auto = new MenuItem { Header = t("workbench.python.auto") };
        auto.Click += (_, _) => _ = vm.ChoosePython(null);
        menu.Items.Add(pick);
        menu.Items.Add(auto);
        int fixedItems = menu.Items.Count;
        bool open = false;
        void Fill()
        {
            while (menu.Items.Count > fixedItems) menu.Items.RemoveAt(menu.Items.Count - 1);
            bool can = vm.Root is not null && vm.PythonChoices is not null;
            pick.IsEnabled = auto.IsEnabled = can;
            if (!can || vm.Root is not { } root) return;
            string? now = vm.PythonChosen(root);
            var found = vm.PythonEnvironments;
            if (found.Count == 0)
            {
                menu.Items.Add(new MenuItem { Header = t("workbench.python.finding"), IsEnabled = false });
                return;
            }
            menu.Items.Add(new Separator());
            foreach (var env in found)
            {
                string exe = env.PythonExecutablePath;
                bool chosen = now is not null && string.Equals(Path.GetFullPath(exe), now, StringComparison.OrdinalIgnoreCase);
                var item = new MenuItem { Name = ItemName, Header = (chosen ? "✓ " : "") + vm.PythonLabel(env) };
                ToolTip.SetTip(item, exe);
                AutomationProperties.SetName(item, vm.PythonLabel(env) + (chosen ? ", " + t("workbench.python.current") : ""));
                item.Click += (_, _) => _ = vm.ChoosePython(exe);
                menu.Items.Add(item);
            }
        }
        menu.Opening += async (_, _) =>
        {
            open = true;
            Fill();
            await vm.FindPythons();          // looked for again each time: one may have been made meanwhile
            if (open) Fill();
        };
        menu.Closed += (_, _) => open = false;
        return menu;
    }
}

/// <summary>S6.76: one run in the 「Python」 tab. Its output is drawn in blocks (200 lines or 8,000 characters): what is new is added and only the
/// last block is drawn again, so a run that says much does not make the window wait. The rest (links, value, pictures, note) is drawn again
/// only when it changed.</summary>
internal sealed class PythonCellBox : StackPanel
{
    public const int BlockLines = 200, BlockChars = 8_000, ShownChars = 1000;

    private readonly PythonCell _cell;
    private readonly PythonPanel _panel;
    private readonly TextBlock _head;
    private readonly StackPanel _blocks = new() { Spacing = 0 }, _tail = new() { Spacing = 2 };
    private readonly List<int> _starts = [];          // the first line of each block, of all the run's lines
    private int _dropped;          // blocks left out at the front (ShownLines)
    private string _tailSeen = "";
    private (int Count, int Last) _linesSeen = (-1, -1);          // the lines when the last block was drawn

    public PythonCellBox(PythonCell cell, PythonPanel panel)
    {
        (_cell, _panel) = (cell, panel);
        Spacing = 2;
        Margin = new Thickness(0, 2, 0, 6);
        _head = new TextBlock
        {
            Text = "[" + cell.Number.ToString(CultureInfo.InvariantCulture) + "]  " + cell.Title, FontFamily = CodeView.Font, FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small),
        };
        Children.Add(_head);
        Children.Add(_blocks);
        Children.Add(_tail);
        Refresh();
    }

    internal int Blocks => _blocks.Children.Count;

    public void Refresh()
    {
        _head[!TextBlock.ForegroundProperty] = Leaf.Res(_cell.Failed ? "Danger" : "Accent");
        var lines = _cell.Lines;
        if (_starts.Count == 0 && lines.Count > 0) _starts.Add(0);
        // where the blocks end: the last one is open until it is full
        while (_starts.Count > 0)
        {
            int start = _starts[^1], chars = 0, i = start;
            for (; i < lines.Count && i - start < BlockLines && chars < BlockChars; i++) chars += lines[i].Text.Length + 1;
            if (i < lines.Count) _starts.Add(i);
            else break;
        }
        // blocks drawn: all but the last stay as they are; the last one too when no line came or changed
        var now = (lines.Count, lines.Count > 0 ? lines[^1].Text.Length : 0);
        bool changed = now != _linesSeen;
        _linesSeen = now;
        int have = _dropped + _blocks.Children.Count;
        if (changed && _blocks.Children.Count > 0)
        {
            _blocks.Children.RemoveAt(_blocks.Children.Count - 1);
            have--;
        }
        for (int b = changed ? have : _starts.Count; b < _starts.Count; b++)
        {
            int from = _starts[b], to = b + 1 < _starts.Count ? _starts[b + 1] : lines.Count;
            _blocks.Children.Add(Block(lines, from, to, last: b + 1 == _starts.Count));
        }
        // the last ShownLines lines are drawn (a run that says much)
        while (_blocks.Children.Count > 1 && lines.Count - _starts[_dropped + 1] >= PythonPanel.ShownLines)
        {
            _blocks.Children.RemoveAt(0);
            _dropped++;
        }
        string seen = string.Join("|", _cell.Running, _cell.Failed, _cell.Note, _cell.Result?.Length ?? -1, _cell.Plots.Count, lines.Sum(l => l.Links.Count));
        if (seen != _tailSeen)
        {
            _tailSeen = seen;
            Tail();
        }
    }

    private static Control Block(IReadOnlyList<PythonLine> lines, int from, int to, bool last)
    {
        var text = new SelectableTextBlock { FontFamily = CodeView.Font, TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
        var inlines = new InlineCollection();
        for (int i = from; i < to; i++)
        {
            string said = lines[i].Text.Length > ShownChars ? lines[i].Text[..ShownChars] + " …" : lines[i].Text;          // wrapping a very long line takes a while
            var run = new Run(said + (i < to - 1 || !last ? "\n" : ""));
            if (lines[i].IsError) run[!TextElement.ForegroundProperty] = Leaf.Res("Danger");
            inlines.Add(run);
        }
        text.Inlines = inlines;
        return text;
    }

    private void Tail()
    {
        _tail.Children.Clear();
        var links = _cell.Lines.SelectMany(l => l.Links).GroupBy(l => (l.ResolvedPath, l.LineNumber)).Select(g => g.First()).Take(6).ToList();
        if (links.Count > 0)
        {
            var row = new WrapPanel { ItemSpacing = 8 };
            foreach (var link in links)
            {
                string where = Path.GetFileName(link.ResolvedPath) + ":" + link.LineNumber.ToString(CultureInfo.InvariantCulture);
                var go = new Button { Name = PythonPanel.LinkName, Content = "→ " + where, Padding = new Thickness(6, 0), MinHeight = 0, FontSize = 12, Background = Brushes.Transparent };
                go[!Button.ForegroundProperty] = Leaf.Res("Accent");
                AutomationProperties.SetName(go, string.Format(CultureInfo.InvariantCulture, _panel.Text("workbench.terminal.link"), where));
                ToolTip.SetTip(go, link.ResolvedPath);
                go.Click += (_, _) => _panel.GoTo(link);
                row.Children.Add(go);
            }
            _tail.Children.Add(row);
        }
        if (_cell.Result is { } result)
        {
            var value = new SelectableTextBlock { Text = result, FontFamily = CodeView.Font, TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
            value[!TextBlock.ForegroundProperty] = Leaf.Res("Accent");
            _tail.Children.Add(value);
        }
        foreach (var png in _cell.Plots)
        {
            try
            {
                using var stream = new MemoryStream(png);
                var picture = new Image { Name = PythonPanel.PlotName, Source = new Bitmap(stream), MaxWidth = 520, MaxHeight = 400, HorizontalAlignment = HorizontalAlignment.Left, Stretch = Stretch.Uniform };
                AutomationProperties.SetName(picture, _panel.Text("workbench.python") + " " + _cell.Number.ToString(CultureInfo.InvariantCulture));
                _tail.Children.Add(picture);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or NotSupportedException or IOException) { }          // not a picture
        }
        if (_cell.Note.Length > 0)
        {
            var note = new TextBlock { Text = string.Join("\n", _cell.Note.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(_panel.Text)), TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
            note[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
            _tail.Children.Add(note);
        }
    }
}
