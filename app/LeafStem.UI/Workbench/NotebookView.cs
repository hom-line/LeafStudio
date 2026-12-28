using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI.Design;
using LeafStem.Core.Models;

namespace LeafStem.UI.Workbench;

/// <summary>S6.79 (spec _handoff/S6_79_PHASE4_SPEC_zh_TW.md §5, N2-N6 A): a notebook as cells. 程式 and 說明 cells, [n], the output under each;
/// Shift+Enter runs a cell and goes to the next, Ctrl+Enter runs it. Only the cells that can be seen are drawn, so a long notebook does not
/// make the window wait (also when it is made wider). Nothing in an output is run: HTML and scripts are shown as their text, pictures as pictures.</summary>
internal sealed class NotebookView : DockPanel
{
    public const string ViewName = "WorkbenchNotebook", CellsName = "WorkbenchNotebookCells", AddCodeName = "WorkbenchNotebookAddCode",
        AddTextName = "WorkbenchNotebookAddText", RunAllName = "WorkbenchNotebookRunAll", InterruptName = "WorkbenchNotebookInterrupt",
        RestartName = "WorkbenchNotebookRestart", ClearName = "WorkbenchNotebookClear", ExportName = "WorkbenchNotebookExport",
        ProgramName = "WorkbenchNotebookProgram", StateName = "WorkbenchNotebookState", EmptyName = "WorkbenchNotebookEmpty";


    private readonly Func<string, string> _t;
    private readonly WorkbenchViewModel _vm;
    private readonly UiPrefs? _prefs;
    private readonly bool _english;
    private readonly Avalonia.Collections.AvaloniaList<NotebookCell> _cells = [];
    private readonly ItemsControl _list;
    private readonly ScrollViewer _scroll;
    private readonly LeafButton _addCode, _addText, _runAll, _interrupt, _restart, _clear, _export;
    private readonly Button _program;
    private readonly TextBlock _programText, _state, _empty;
    private readonly Dictionary<NotebookCell, NotebookCellBox> _boxes = [];
    private DocumentTab? _tab;
    private NotebookDocument? _model;
    private bool _editing;

    /// <summary>The person asked to choose a python (the page has the window's file picker).</summary>
    public event Action? Choose;

    public NotebookView(Func<string, string> t, WorkbenchViewModel vm, UiPrefs? prefs, bool english)
    {
        (_t, _vm, _prefs, _english) = (t, vm, prefs, english);
        Name = ViewName;
        AutomationProperties.SetName(this, t("workbench.nb"));
        LeafButton Word(string name, string key, Action click)
        {
            var b = new LeafButton(LeafButtonKind.Secondary, t(key), prefs: prefs, english: english) { Name = name };
            b.Click += (_, _) => click();
            return b;
        }
        _addCode = Word(AddCodeName, "workbench.nb.addcode", () => Add(NotebookCellKind.Code));
        _addText = Word(AddTextName, "workbench.nb.addtext", () => Add(NotebookCellKind.Markdown));
        _runAll = Word(RunAllName, "workbench.nb.runall", () => { if (_tab is { } tab) _ = Said(_vm.RunAll(tab)); });
        _interrupt = Word(InterruptName, "workbench.python.interrupt", () => { if (_tab is { } tab) _ = _vm.RestartNotebook(tab); });
        _restart = Word(RestartName, "workbench.python.restart", () => { if (_tab is { } tab) _ = _vm.RestartNotebook(tab); });
        _clear = Word(ClearName, "workbench.nb.clear", () => { if (_tab is { } tab) _vm.ClearOutputs(tab); });
        _export = Word(ExportName, "workbench.nb.export", () => { if (_tab is { } tab) _ = _vm.ExportPython(tab); });
        _programText = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 320, VerticalAlignment = VerticalAlignment.Center, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
        _programText[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        _program = new Button { Name = ProgramName, Content = _programText, Padding = new Thickness(4, 0), MinHeight = 0, Background = Brushes.Transparent, BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(_program, t("workbench.python.menu"));
        ToolTip.SetTip(_program, t("workbench.python.menu"));
        _program.Flyout = PythonMenu.Make(t, vm, () => Choose?.Invoke(), PlacementMode.BottomEdgeAlignedRight);
        _state = new TextBlock { Name = StateName, VerticalAlignment = VerticalAlignment.Center, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
        _state[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        AutomationProperties.SetLiveSetting(_state, AutomationLiveSetting.Polite);
        var bar = new WrapPanel
        {
            ItemSpacing = 6, LineSpacing = 4, Margin = new Thickness(12, 6),
            Children = { _addCode, _addText, _runAll, _interrupt, _restart, _clear, _export, _program, _state },
        };
        var top = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = bar };
        top[!Border.BorderBrushProperty] = Leaf.Res("Border");
        SetDock(top, Dock.Top);
        _empty = new TextBlock { Name = EmptyName, Text = t("workbench.nb.empty"), Margin = new Thickness(16), TextWrapping = TextWrapping.Wrap, IsVisible = false };
        _empty[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        _list = new ItemsControl
        {
            Name = CellsName, Margin = new Thickness(16, 12, 16, 48), ItemsSource = _cells,
            ItemsPanel = new Avalonia.Controls.Templates.FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<NotebookCell?>((cell, _) => cell is null ? new TextBlock() : new NotebookCellBox(cell, this), supportsRecycling: false),
        };
        AutomationProperties.SetName(_list, t("workbench.nb"));
        _scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = new StackPanel { Children = { _empty, _list } } };
        Children.Add(top);
        Children.Add(_scroll);
        AttachedToVisualTree += (_, _) =>
        {
            _vm.NotebookChanged -= OnChanged;
            _vm.NotebookChanged += OnChanged;
            _vm.PythonChanged -= ShowProgram;
            _vm.PythonChanged += ShowProgram;
            ShowProgram();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _vm.NotebookChanged -= OnChanged;
            _vm.PythonChanged -= ShowProgram;
        };
    }

    internal Func<string, string> T => _t;
    internal WorkbenchViewModel Vm => _vm;
    internal DocumentTab? Tab => _tab;
    internal UiPrefs? Prefs => _prefs;
    internal bool English => _english;
    internal ItemsControl List => _list;
    /// <summary>The cells listed (drawn only where they can be seen).</summary>
    internal int Count => _cells.Count;
    /// <summary>The boxes drawn now.</summary>
    internal int Drawn => _boxes.Count;
    internal bool Built => true;
    internal NotebookCellBox? BoxOf(NotebookCell cell) => _boxes.GetValueOrDefault(cell);
    internal void Drew(NotebookCellBox box, bool on)
    {
        if (on) _boxes[box.Cell] = box;
        else if (_boxes.TryGetValue(box.Cell, out var had) && ReferenceEquals(had, box)) _boxes.Remove(box.Cell);
    }

    private async Task Said(Task<string?> run)
    {
        if (await run is "workbench.python.busy") _vm.Say(_t("workbench.python.busy"));
    }

    /// <summary>The page shows this tab's cells.</summary>
    public void Show(DocumentTab tab, NotebookState state)
    {
        bool other = !ReferenceEquals(tab, _tab);
        _tab = tab;
        if (other || !ReferenceEquals(state.Model, _model)) Rebuild(state);
        else Sync(state);
        if (_editing != tab.Editing)          // 唯讀 ↔ 編輯
        {
            _editing = tab.Editing;
            foreach (var box in _boxes.Values) box.Refresh();
        }
        ShowState(state);
        ShowProgram();
    }

    public void Clear()
    {
        _tab = null;
        _model = null;
        _cells.Clear();
    }

    private void OnChanged(DocumentTab tab, NotebookCell? cell)
    {
        if (!ReferenceEquals(tab, _tab) || _vm.Notebook(tab) is not { } state) return;
        if (cell is null)
        {
            if (!ReferenceEquals(state.Model, _model)) Rebuild(state);
            else
            {
                Sync(state);
                foreach (var box in _boxes.Values) box.Refresh();
            }
        }
        else _boxes.GetValueOrDefault(cell)?.Refresh();
        ShowState(state);
    }

    private void ShowState(NotebookState state)
    {
        bool editing = _tab is { Editing: true }, model = state.Model is not null;
        _addCode.IsEnabled = _addText.IsEnabled = editing && model;
        _runAll.IsEnabled = model && !state.Busy;
        _interrupt.IsVisible = state.Busy;
        _restart.IsVisible = !state.Busy;
        _restart.IsEnabled = state.HasPython;
        _clear.IsEnabled = model && !state.Busy;
        _export.IsEnabled = model;
        _state.Text = state.Busy ? _t("workbench.nb.running") : "";
        _empty.IsVisible = model && state.Model!.Cells.Count == 0;
    }

    private async void ShowProgram()
    {
        string name = await _vm.PythonName();
        _programText.Text = name.Length == 0 ? _t("workbench.python.noprogram") : "Python: " + name;
        ToolTip.SetTip(_program, name.Length == 0 ? _t("workbench.python.menu") : name);
    }

    /// <summary>All cells again (another notebook, or the file was read again).</summary>
    private void Rebuild(NotebookState state)
    {
        _model = state.Model;
        _editing = _tab is { Editing: true };
        _cells.Clear();
        if (_model is { } model) _cells.AddRange(model.Cells);
        _scroll.Offset = default;
    }

    /// <summary>Cells added, deleted or moved: the list follows the cells (the boxes of the others stay as they are).</summary>
    private void Sync(NotebookState state)
    {
        if (state.Model is not { } model) return;
        var wanted = model.Cells;
        for (int i = 0; i < wanted.Count; i++)
        {
            if (i < _cells.Count && ReferenceEquals(_cells[i], wanted[i])) continue;
            int at = -1;
            for (int k = i; k < _cells.Count && at < 0; k++) if (ReferenceEquals(_cells[k], wanted[i])) at = k;
            if (at > i) _cells.Move(at, i);
            else _cells.Insert(i, wanted[i]);
        }
        if (_cells.Count > wanted.Count) _cells.RemoveRange(wanted.Count, _cells.Count - wanted.Count);
    }

    private void Add(NotebookCellKind kind)
    {
        if (_tab is not { } tab || _vm.Notebook(tab)?.Model is not { } model) return;
        var current = _boxes.Values.FirstOrDefault(b => b.IsKeyboardFocusWithin)?.Cell;
        int at = current is null ? model.Cells.Count : model.Cells.IndexOf(current) + 1;
        if (_vm.AddCell(tab, at, kind) is { } made) FocusCell(made);
    }

    internal void FocusCell(NotebookCell cell) => Dispatcher.UIThread.Post(() =>
    {
        int at = _cells.IndexOf(cell);
        if (at < 0) return;
        if (!_boxes.ContainsKey(cell)) _list.ScrollIntoView(at);          // drawn first
        Dispatcher.UIThread.Post(() =>
        {
            if (_boxes.GetValueOrDefault(cell) is not { } box) return;
            box.BringIntoView();
            box.FocusSource();
        }, DispatcherPriority.Input);
    }, DispatcherPriority.Input);

    /// <summary>Shift+Enter: runs the cell (說明: shows it) and goes to the next one; after the last, a new 程式 cell while 編輯 is on.</summary>
    internal void RunAndNext(NotebookCell cell)
    {
        if (_tab is not { } tab || _vm.Notebook(tab)?.Model is not { } model) return;
        if (cell.CellKind == NotebookCellKind.Code) _ = Said(_vm.RunCell(tab, cell));
        int at = model.Cells.IndexOf(cell);
        if (at + 1 < model.Cells.Count) FocusCell(model.Cells[at + 1]);
        else if (tab.Editing && _vm.AddCell(tab, at + 1, NotebookCellKind.Code) is { } made) FocusCell(made);
    }

    internal void Run(NotebookCell cell)
    {
        if (_tab is { } tab) _ = Said(_vm.RunCell(tab, cell));
    }
}

/// <summary>S6.79: one cell: [n], its text (說明 shown laid out until it is edited), its buttons, its output.</summary>
internal sealed partial class NotebookCellBox : Border
{
    public const string CellName = "WorkbenchNotebookCell", SourceName = "WorkbenchNotebookSource", PromptName = "WorkbenchNotebookPrompt",
        RunName = "WorkbenchNotebookRun", UpName = "WorkbenchNotebookUp", DownName = "WorkbenchNotebookDown", KindName = "WorkbenchNotebookKind",
        DeleteName = "WorkbenchNotebookDelete", OutputName = "WorkbenchNotebookOutput", PlotName = "WorkbenchNotebookPlot",
        RenderedName = "WorkbenchNotebookRendered", NoteName = "WorkbenchNotebookNote";

    /// <summary>Characters of one output drawn (the end of it); all of it stays in the file.</summary>
    public const int ShownChars = 20_000;

    private readonly NotebookView _view;
    private readonly TextBlock _prompt;
    private readonly TextBox _source;
    private readonly ContentControl _rendered;
    private readonly StackPanel _outputs = new() { Name = OutputName, Spacing = 4 };
    private readonly Button _run, _up, _down, _kind, _delete;
    private readonly StackPanel _buttons;
    private bool _syncing, _writing;
    private string _seen = "", _renderedFor = "\0";

    public NotebookCell Cell { get; }

    public NotebookCellBox(NotebookCell cell, NotebookView view)
    {
        (Cell, _view) = (cell, view);
        Name = CellName;
        Margin = new Thickness(0, 0, 0, 6);
        Padding = new Thickness(4, 4, 8, 4);
        AttachedToVisualTree += (_, _) =>
        {
            view.Drew(this, true);
            Refresh();          // it may have changed while it was not drawn
        };
        DetachedFromVisualTree += (_, _) => view.Drew(this, false);
        CornerRadius = new CornerRadius(6);
        BorderThickness = new Thickness(1);
        this[!BorderBrushProperty] = Leaf.Res("Card");
        _prompt = new TextBlock { Name = PromptName, FontFamily = CodeView.Font, Width = 52, TextAlignment = TextAlignment.Right, Margin = new Thickness(0, 6, 8, 0), VerticalAlignment = VerticalAlignment.Top, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
        _prompt[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        _source = new TextBox
        {
            Name = SourceName, AcceptsReturn = true, AcceptsTab = true, FontFamily = CodeView.Font, MinHeight = 32, Text = cell.Source,
            TextWrapping = cell.CellKind == NotebookCellKind.Code ? TextWrapping.NoWrap : TextWrapping.Wrap, FlowDirection = FlowDirection.LeftToRight,
        };
        _source[!TextBox.BackgroundProperty] = Leaf.Res("Bar");
        AutomationProperties.SetName(_source, view.T(cell.CellKind == NotebookCellKind.Markdown ? "workbench.nb.text" : "workbench.nb.code"));
        _source.TextChanged += (_, _) =>
        {
            if (_syncing || view.Tab is not { } tab) return;
            _writing = true;
            try { view.Vm.SetCellSource(tab, Cell, _source.Text ?? ""); }
            finally { _writing = false; }
        };
        _source.AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        _source.LostFocus += (_, _) => { if (Cell.CellKind == NotebookCellKind.Markdown) ShowSource(false); };
        _rendered = new ContentControl { Name = RenderedName, Padding = new Thickness(6, 2), Background = Brushes.Transparent, Focusable = true };
        AutomationProperties.SetName(_rendered, view.T("workbench.nb.text"));
        _rendered.DoubleTapped += (_, _) => EditText();
        _rendered.KeyDown += (_, e) => { if (e.Key == Key.Enter) { EditText(); e.Handled = true; } };

        Button Small(string name, string symbol, string key, Action click)
        {
            var b = new Button { Name = name, Content = symbol, Padding = new Thickness(6, 0), MinHeight = 22, MinWidth = 26, Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
            AutomationProperties.SetName(b, view.T(key));
            ToolTip.SetTip(b, view.T(key));
            b.Click += (_, _) => click();
            return b;
        }
        _run = Small(RunName, "▶", "workbench.nb.run", () => view.Run(Cell));
        _up = Small(UpName, "↑", "workbench.nb.up", () => { if (view.Tab is { } tab) { view.Vm.MoveCell(tab, Cell, -1); view.FocusCell(Cell); } });
        _down = Small(DownName, "↓", "workbench.nb.down", () => { if (view.Tab is { } tab) { view.Vm.MoveCell(tab, Cell, 1); view.FocusCell(Cell); } });
        _kind = Small(KindName, "⇄", "workbench.nb.kind", () =>
        {
            if (view.Tab is not { } tab) return;
            view.Vm.SetCellKind(tab, Cell, Cell.CellKind == NotebookCellKind.Code ? NotebookCellKind.Markdown : NotebookCellKind.Code);
        });
        _delete = Small(DeleteName, "✕", "workbench.nb.delete", () => { if (view.Tab is { } tab) view.Vm.DeleteCell(tab, Cell); });
        _buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right, Children = { _run, _up, _down, _kind, _delete } };

        var body = new StackPanel { Spacing = 4, Children = { _buttons, new Panel { Children = { _source, _rendered } }, _outputs } };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { _prompt, body } };
        Grid.SetColumn(body, 1);
        Child = row;
        Refresh();
        ShowSource(cell.CellKind != NotebookCellKind.Markdown || cell.Source.Length == 0);
    }

    internal TextBox Source => _source;
    internal ContentControl Rendered => _rendered;
    internal StackPanel Outputs => _outputs;
    internal TextBlock Prompt => _prompt;

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter && e.Key != Key.Escape) return;
        if (e.Key == Key.Escape)
        {
            if (Cell.CellKind == NotebookCellKind.Markdown) { ShowSource(false); _rendered.Focus(); e.Handled = true; }
            return;
        }
        if (e.KeyModifiers == KeyModifiers.Shift)
        {
            e.Handled = true;
            if (Cell.CellKind == NotebookCellKind.Markdown) ShowSource(false);
            _view.RunAndNext(Cell);
        }
        else if (e.KeyModifiers == KeyModifiers.Control)
        {
            e.Handled = true;
            if (Cell.CellKind == NotebookCellKind.Markdown) ShowSource(false);
            else _view.Run(Cell);
        }
    }

    private void EditText()
    {
        if (_view.Tab is not { Editing: true }) return;
        ShowSource(true);
        _source.Focus();
    }

    public void FocusSource()
    {
        if (Cell.CellKind == NotebookCellKind.Markdown && !_source.IsVisible)
        {
            if (_view.Tab is { Editing: true } && Cell.Source.Length == 0) EditText();
            else _rendered.Focus();
            return;
        }
        _source.Focus();
    }

    /// <summary>說明: its text while it is edited, else laid out. 程式 and 原始: always the text.</summary>
    private void ShowSource(bool source)
    {
        bool markdown = Cell.CellKind == NotebookCellKind.Markdown;
        _source.IsVisible = !markdown || source;
        _rendered.IsVisible = markdown && !source;
        if (_rendered.IsVisible && _renderedFor != Cell.Source)
        {
            _renderedFor = Cell.Source;
            _rendered.Content = Cell.Source.Trim().Length == 0
                ? new TextBlock { Text = _view.T("workbench.nb.textempty"), Foreground = Brushes.Gray, FontStyle = FontStyle.Italic }
                : _view.Vm.Services.Markdown is { } markdownView ? markdownView(Cell.Source) : new SelectableTextBlock { Text = Cell.Source, TextWrapping = TextWrapping.Wrap };
        }
    }

    public void Refresh()
    {
        var tab = _view.Tab;
        var state = tab is null ? null : _view.Vm.Notebook(tab);
        bool editing = tab is { Editing: true }, code = Cell.CellKind == NotebookCellKind.Code;
        bool running = state is not null && ReferenceEquals(state.Running, Cell);
        _prompt.Text = !code ? "" : running ? "[*]" : Cell.ExecutionCount is { } n ? "[" + n.ToString(CultureInfo.InvariantCulture) + "]" : "[ ]";
        _source.IsReadOnly = !editing;
        _source.TextWrapping = code ? TextWrapping.NoWrap : TextWrapping.Wrap;
        AutomationProperties.SetName(_source, _view.T(Cell.CellKind == NotebookCellKind.Markdown ? "workbench.nb.text" : "workbench.nb.code"));
        if (!_writing && (_source.Text ?? "") != Cell.Source)
        {
            _syncing = true;
            try { _source.Text = Cell.Source; }
            finally { _syncing = false; }
        }
        _run.IsVisible = code;
        _run.IsEnabled = state is { Busy: false };
        _up.IsEnabled = _down.IsEnabled = _kind.IsEnabled = _delete.IsEnabled = editing && !running;
        this[!BorderBrushProperty] = Leaf.Res(running ? "Accent" : "Card");
        if (!code) ShowSource(_source.IsVisible && _source.IsKeyboardFocusWithin);
        else ShowSource(true);
        string note = state?.NoteOf(Cell) ?? "";
        string seen = string.Join("|", Cell.CellKind, Cell.Outputs.Count, Cell.Outputs.Sum(o => o.Text.Length), note);
        if (seen == _seen) return;
        _seen = seen;
        ShowOutputs(note);
    }

    [GeneratedRegex(@"\x1B\[[0-9;?]*[ -/]*[@-~]")]
    private static partial Regex Ansi();

    private void ShowOutputs(string note)
    {
        _outputs.Children.Clear();
        foreach (var output in Cell.Outputs)
        {
            if (Output(output) is { } shown) _outputs.Children.Add(shown);
        }
        if (note.Length > 0)
        {
            var said = new TextBlock { Name = NoteName, Text = string.Join("\n", note.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(_view.T)), TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
            said[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
            _outputs.Children.Add(said);
        }
        _outputs.IsVisible = _outputs.Children.Count > 0;
    }

    private Control? Output(NotebookCellOutput output)
    {
        if (output.Kind is NotebookOutputKind.ExecuteResult or NotebookOutputKind.DisplayData && output.ImagePngBase64 is { Length: > 0 } png)
        {
            try
            {
                using var stream = new MemoryStream(Convert.FromBase64String(png));
                var picture = new Image { Name = PlotName, Source = new Bitmap(stream), MaxWidth = 640, MaxHeight = 480, HorizontalAlignment = HorizontalAlignment.Left, Stretch = Stretch.Uniform };
                AutomationProperties.SetName(picture, _view.T("workbench.nb.picture"));
                return picture;
            }
            catch (Exception e) when (e is FormatException or ArgumentException or InvalidOperationException or NotSupportedException or IOException) { }          // not a picture: its text
        }
        string text = output.Kind == NotebookOutputKind.Error ? string.Join("\n", output.Traceback.Count > 0 ? output.Traceback : [output.ErrorName + ": " + output.ErrorValue]) : output.Text;
        text = Ansi().Replace(text, "");
        if (text.Length == 0)
        {
            if (output.ExtraMimeData is not { Count: > 0 }) return null;
            var hidden = new TextBlock { Text = _view.T("workbench.nb.output.hidden"), FontStyle = FontStyle.Italic, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
            hidden[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
            return hidden;
        }
        bool cut = text.Length > ShownChars;
        if (cut) text = _view.T("workbench.nb.output.cut") + "\n" + text[^ShownChars..];
        var block = new SelectableTextBlock { Text = text.TrimEnd('\n'), FontFamily = CodeView.Font, TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
        bool error = output.Kind == NotebookOutputKind.Error || output is { Kind: NotebookOutputKind.Stream, StreamName: "stderr" };
        if (error) block[!TextBlock.ForegroundProperty] = Leaf.Res("Danger");
        else if (output.Kind == NotebookOutputKind.ExecuteResult) block[!TextBlock.ForegroundProperty] = Leaf.Res("Accent");
        return block;
    }
}
