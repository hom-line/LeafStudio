using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI.Design;
using LeafStem.Engine.Terminal;

namespace LeafStem.UI.Workbench;

/// <summary>S6.72 (K1-K3 A): the 終端機 under the files (Ctrl+J): a box for the command (Enter runs it, or sends the line to the program
/// that runs), 執行／停止, 清除, the output (errors marked), and buttons for the places in it (a file at a line, opened in the 工作台).
/// While 允許執行程式 is off it says so and offers to turn it on (a question explains it).</summary>
internal sealed class TerminalPanel : Border
{
    public const string PanelName = "WorkbenchTerminal", BoxName = "WorkbenchTerminalBox", RunName = "WorkbenchTerminalRun", StopName = "WorkbenchTerminalStop",
        ClearName = "WorkbenchTerminalClear", CloseName = "WorkbenchTerminalClose", StateName = "WorkbenchTerminalState", LinesName = "WorkbenchTerminalLines",
        OffName = "WorkbenchTerminalOff", AllowName = "WorkbenchTerminalAllow", LinkName = "WorkbenchTerminalLink";

    private readonly Func<string, string> _t;
    private readonly WorkbenchViewModel _vm;
    private readonly TextBox _box;
    private readonly TextBlock _state;
    private readonly LeafButton _run, _stop;
    private readonly ListBox _lines;
    private readonly Control _off;
    private bool _queued;
    private bool _sending;          // what is shown: a line goes to the program

    /// <summary>Lines drawn in the panel (the newest).</summary>
    public const int Shown = 1000;

    /// <summary>A place in the output was chosen: the file and its line (and column, 0: none).</summary>
    public event Action<TerminalFileLink>? Chosen;

    /// <summary>The panel asked to be closed.</summary>
    public event Action? Closing;

    public TerminalPanel(Func<string, string> t, WorkbenchViewModel vm, UiPrefs? prefs, bool english)
    {
        (_t, _vm) = (t, vm);
        Name = PanelName;
        BorderThickness = new Thickness(0, 1, 0, 0);
        this[!BorderBrushProperty] = Leaf.Res("Border");
        this[!BackgroundProperty] = Leaf.Res("Bar");
        AutomationProperties.SetName(this, t("workbench.terminal"));

        var title = BottomTabs.Strip(t, vm, python: false);          // S6.76: 終端機 | Python
        _state = new TextBlock { Name = StateName, VerticalAlignment = VerticalAlignment.Center, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
        _state[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        AutomationProperties.SetLiveSetting(_state, AutomationLiveSetting.Polite);
        LeafButton Word(string name, string key, LeafButtonKind kind, Action click)
        {
            var b = new LeafButton(kind, t(key), prefs: prefs, english: english) { Name = name };
            b.Click += (_, _) => click();
            return b;
        }
        _run = Word(RunName, "workbench.terminal.run", LeafButtonKind.Primary, () => _ = Enter());
        _stop = Word(StopName, "workbench.terminal.stop", LeafButtonKind.Secondary, () => _vm.StopRun());
        var clear = Word(ClearName, "workbench.terminal.clear", LeafButtonKind.Secondary, () => _vm.ClearTerminal());
        var close = new LeafButton(LeafButtonKind.Icon, t("workbench.terminal.close"), "close", prefs, english) { Name = CloseName };
        close.Click += (_, _) => Closing?.Invoke();
        var head = new DockPanel { Margin = new Thickness(10, 4, 6, 2) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _stop, clear, close } };
        DockPanel.SetDock(right, Dock.Right);
        head.Children.Add(right);
        head.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { title, _state } });

        _lines = new ListBox
        {
            Name = LinesName, Background = Brushes.Transparent, Padding = new Thickness(6, 0),
            ItemTemplate = new FuncDataTemplate<TerminalLine?>((line, _) => Line(line), supportsRecycling: false),
        };
        AutomationProperties.SetName(_lines, t("workbench.terminal.output"));
        _lines.ItemsSource = _shown;
        _lines.Styles.Add(new Style(x => x.OfType<ListBoxItem>())          // output lines sit close, as in a terminal
        {
            Setters = { new Setter(ListBoxItem.PaddingProperty, new Thickness(4, 1)), new Setter(MinHeightProperty, 0.0) },
        });
        _lines.FlowDirection = FlowDirection.LeftToRight;          // commands and paths read left to right in every language

        _box = new TextBox
        {
            Name = BoxName, FontFamily = CodeView.Font, MaxLength = WorkbenchViewModel.MaxTerminalCommand, PlaceholderText = t("workbench.terminal.hint"),
            FlowDirection = FlowDirection.LeftToRight, VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(_box, t("workbench.terminal.hint"));
        _box.AddHandler(KeyDownEvent, OnBoxKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        var input = new DockPanel { Margin = new Thickness(10, 4, 10, 6) };
        DockPanel.SetDock(_run, Dock.Right);
        input.Children.Add(_run);
        _box.Margin = new Thickness(0, 0, 8, 0);
        input.Children.Add(_box);

        var allow = Word(AllowName, "workbench.run.allow", LeafButtonKind.Primary, () => _ = _vm.AskToRun());
        var offText = new TextBlock { Text = t("workbench.run.offline"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        _off = new StackPanel { Name = OffName, Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(10, 4, 10, 6), Children = { offText, allow } };

        var all = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"), Children = { head, _lines, _off, input } };
        Grid.SetRow(_lines, 1);
        Grid.SetRow(_off, 2);
        Grid.SetRow(input, 3);
        Child = all;
        // only while it is shown: a page made again (another language) leaves the old one behind
        AttachedToVisualTree += (_, _) => { _vm.TerminalChanged -= Soon; _vm.TerminalChanged += Soon; Show(); };
        DetachedFromVisualTree += (_, _) => _vm.TerminalChanged -= Soon;
        Show();
    }

    internal TextBox Box => _box;
    internal ListBox Lines => _lines;

    public void FocusBox() => Dispatcher.UIThread.Post(() => _box.Focus(), DispatcherPriority.Input);

    /// <summary>Many lines come at once (they come in batches): the list is drawn again once, when the interface has time.</summary>
    private void Soon()
    {
        if (_queued) return;
        _queued = true;
        Dispatcher.UIThread.Post(() => { _queued = false; Show(); }, DispatcherPriority.Background);
    }

    public void Show()
    {
        bool allowed = _vm.RunAllowed, running = _vm.Running;
        _off.IsVisible = !allowed && !running;
        _sending = running;
        _run.Content = _t(running ? "workbench.terminal.send" : "workbench.terminal.run");
        AutomationProperties.SetName(_run, _t(running ? "workbench.terminal.send" : "workbench.terminal.run"));
        _stop.IsVisible = running;
        _state.Text = State(_vm.RunState);
        bool atEnd = _lines.Scroll is not { } scroll || scroll.Offset.Y + scroll.Viewport.Height >= scroll.Extent.Height - 4;
        Follow();
        if (atEnd && _vm.Terminal.Count > 0) Dispatcher.UIThread.Post(() => _lines.ScrollIntoView(_lines.ItemCount - 1), DispatcherPriority.Background);
    }

    private readonly Avalonia.Collections.AvaloniaList<TerminalLine> _shown = [];
    private long _added;
    private int _cleared;

    /// <summary>The list takes only the new lines (one change for many) and lets the oldest go: it is not made again for each batch.</summary>
    private void Follow()
    {
        var all = _vm.Terminal;
        if (_cleared != _vm.TerminalCleared || _vm.TerminalAdded < _added)
        {
            _shown.Clear();
            (_cleared, _added) = (_vm.TerminalCleared, _vm.TerminalAdded - all.Count);
        }
        int fresh = (int)Math.Min(_vm.TerminalAdded - _added, all.Count);
        _added = _vm.TerminalAdded;
        if (fresh >= Shown) _shown.Clear();
        int take = Math.Min(fresh, Shown);
        if (take > 0) _shown.AddRange(all.Skip(all.Count - take));
        if (_shown.Count > Shown) _shown.RemoveRange(0, _shown.Count - Shown);
    }

    private string State(string key)
    {
        if (key.Length == 0) return "";
        int bar = key.IndexOf('|');
        return bar < 0 ? _t(key) : string.Format(CultureInfo.InvariantCulture, _t(key[..bar]), key[(bar + 1)..]);
    }

    private Control Line(TerminalLine? line)
    {
        if (line is null) return new TextBlock();          // the list asks once with nothing
        var text = new SelectableTextBlock
        {
            Text = line.Text, FontFamily = CodeView.Font, TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small),
            FontWeight = line.Mine ? FontWeight.SemiBold : FontWeight.Normal,
        };
        if (line.IsError) text[!TextBlock.ForegroundProperty] = Leaf.Res("Danger");
        if (line.Links.Count == 0) return text;
        var row = new WrapPanel { ItemSpacing = 8, Children = { text } };
        foreach (var link in line.Links.Take(3))
        {
            string where = Path.GetFileName(link.ResolvedPath) + ":" + link.LineNumber.ToString(CultureInfo.InvariantCulture);
            var go = new Button { Name = LinkName, Content = "→ " + where, Padding = new Thickness(6, 0), MinHeight = 0, FontSize = 12, Background = Brushes.Transparent };
            go[!Button.ForegroundProperty] = Leaf.Res("Accent");
            AutomationProperties.SetName(go, string.Format(CultureInfo.InvariantCulture, _t("workbench.terminal.link"), where));
            ToolTip.SetTip(go, link.ResolvedPath);
            go.Click += (_, _) => Chosen?.Invoke(link);
            row.Children.Add(go);
        }
        return row;
    }

    /// <summary>Enter: the command runs, or the line goes to the program that runs.</summary>
    private async Task Enter()
    {
        string text = _box.Text ?? "";
        if (_vm.Running)
        {
            if (await _vm.SendLine(text)) _box.Text = "";
            else _vm.Say(_t("workbench.terminal.notready"));          // the line stays in the box
            return;
        }
        if (_sending)          // the button said 送出這一行, but the program has just ended: the line is not run as a command
        {
            Show();
            _vm.Say(_t("workbench.terminal.ended"));
            return;
        }
        if (text.Trim().Length == 0) return;
        _box.Text = "";
        if (await _vm.RunCommand(text) is { } why && why != "workbench.run.off")
            _vm.Say(_t(why));
        else if (!_vm.RunAllowed) _box.Text = text;          // not allowed: the command stays for later
    }

    private void OnBoxKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && !Composing())
        {
            e.Handled = true;
            _ = Enter();
        }
    }

    /// <summary>A word being put together with an input method is not a command yet.</summary>
    private bool Composing() =>
        _box.GetVisualDescendantsOf<Avalonia.Controls.Presenters.TextPresenter>().Any(p => !string.IsNullOrEmpty(p.PreeditText));
}

internal static class TerminalVisuals
{
    public static IEnumerable<T> GetVisualDescendantsOf<T>(this Visual v) where T : Visual =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(v).OfType<T>();
}
