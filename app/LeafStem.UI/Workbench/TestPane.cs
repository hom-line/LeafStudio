using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI.Design;
using LeafStem.Core.Models;
using LeafStem.Engine.Terminal;
using LeafStem.Engine.Testing;

namespace LeafStem.UI.Workbench;

/// <summary>A row of the 測試 list: a project, a file, a class or a test.</summary>
public sealed record TestRow(int Depth, string Key, string Text, TestRunStatus Status, DiscoveredTestCase? Test, int Count, bool Open);

/// <summary>S6.74 (T1 A): 測試 on the left (Alt+8): the tests by project, file and class, each with its state; 全部執行, 只跑失敗的, 停止,
/// 重新找測試 and 只看失敗; under the list, what the chosen test said, its stack with places to go to, and 問 Leaf Chat.</summary>
internal sealed class TestPane : DockPanel
{
    public const string StateName = "WorkbenchTestsState", AllowName = "WorkbenchTestsAllow", AllName = "WorkbenchTestsAll", FailedName = "WorkbenchTestsFailed",
        StopName = "WorkbenchTestsStop", FindName = "WorkbenchTestsFind", OnlyName = "WorkbenchTestsOnly", ListName = "WorkbenchTestsList", CountName = "WorkbenchTestsCount",
        RunName = "WorkbenchTestsRun", ResultName = "WorkbenchTestsResult", MessageName = "WorkbenchTestsMessage", LinksName = "WorkbenchTestsLinks",
        GoName = "WorkbenchTestsGo", ChatName = "WorkbenchTestsChat";
    private readonly WorkbenchViewModel _vm;
    private readonly Func<string, string> _t;
    private readonly TextBlock _state, _count, _resultHead;
    private readonly SelectableTextBlock _message;
    private readonly LeafButton _allow, _all, _failed, _stop, _find, _run, _go, _chat;
    private readonly CheckBox _only;
    private readonly ListBox _list;
    private readonly StackPanel _links, _result;
    private readonly HashSet<string> _closed = new(StringComparer.OrdinalIgnoreCase);
    private bool _soon, _syncing;
    private string? _shown;
    private int _placeAgain;

    public event Action<DiscoveredTestCase>? Chosen;
    public event Action<TerminalFileLink>? Place;

    public TestPane(WorkbenchViewModel vm, UiPrefs? prefs, bool english)
    {
        (_vm, _t) = (vm, vm.T);
        TextBlock Small(string name) => new() { Name = name, TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small), [!TextBlock.ForegroundProperty] = Leaf.Res("Muted") };
        LeafButton Button(string name, string key, LeafButtonKind kind = LeafButtonKind.Secondary)
        {
            var button = new LeafButton(kind, _t(key), null, prefs, english) { Name = name, HorizontalAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetName(button, _t(key));
            return button;
        }
        _state = Small(StateName);
        AutomationProperties.SetLiveSetting(_state, AutomationLiveSetting.Polite);
        _allow = Button(AllowName, "workbench.run.allow", LeafButtonKind.Primary);
        _allow.Click += (_, _) => _ = _vm.AskToRun();
        _all = Button(AllName, "workbench.tests.all", LeafButtonKind.Primary);
        _all.Click += (_, _) => _ = Say(_vm.RunAllTests());
        _failed = Button(FailedName, "workbench.tests.failed");
        _failed.Click += (_, _) => _ = Say(_vm.RunFailedTests());
        _stop = Button(StopName, "workbench.tests.stop");
        _stop.Click += (_, _) => _vm.StopTests();
        _find = Button(FindName, "workbench.tests.find");
        _find.Click += (_, _) => _ = _vm.FindTests();
        _only = new CheckBox { Name = OnlyName, Content = _t("workbench.tests.only") };
        _only.IsCheckedChanged += (_, _) => { if (!_syncing) _vm.ShowFailedOnly(_only.IsChecked == true); };
        _count = Small(CountName);
        var buttons = new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Children = { _all, _failed, _stop, _find } };
        var head = new StackPanel { Spacing = 6, Margin = new Thickness(8, 6), Children = { _state, _allow, buttons, _only, _count } };
        SetDock(head, Dock.Top);
        Children.Add(head);

        _resultHead = new TextBlock { Name = ResultName, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, FlowDirection = FlowDirection.LeftToRight };
        _message = new SelectableTextBlock { Name = MessageName, TextWrapping = TextWrapping.Wrap, FontFamily = CodeView.Font, FlowDirection = FlowDirection.LeftToRight };
        _links = new StackPanel { Name = LinksName, Spacing = 2 };
        _run = Button(RunName, "workbench.tests.run.one");
        _run.Click += (_, _) => { if (_vm.TestOf(_vm.TestChosen) is { } test) _ = Say(_vm.RunTests([test])); };
        _go = Button(GoName, "workbench.tests.go");
        _go.Click += (_, _) => { if (_vm.TestOf(_vm.TestChosen) is { } test) Chosen?.Invoke(test); };
        _chat = Button(ChatName, "workbench.tests.ask");
        ToolTip.SetTip(_chat, _t("workbench.tests.ask.tip"));
        _chat.Click += async (_, _) =>
        {
            if (_vm.TestOf(_vm.TestChosen) is not { } test) return;
            if (!await _vm.AskChat(test)) _vm.Say(_t("workbench.tests.nochat"));
        };
        _result = new StackPanel { Spacing = 6, Margin = new Thickness(8), Children = { _resultHead, new WrapPanel { ItemSpacing = 6, LineSpacing = 6, Children = { _run, _go, _chat } }, _message, _links } };
        var result = new ScrollViewer { Content = _result, MaxHeight = 240, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        result[!BackgroundProperty] = Leaf.Res("Bar");
        SetDock(result, Dock.Bottom);
        Children.Add(result);

        _list = new ListBox { Name = ListName, Background = Brushes.Transparent, ItemTemplate = new FuncDataTemplate<TestRow>((row, _) => row is null ? null : Cell(row), false) };
        _list.Styles.Add(new Style(x => x.OfType<ListBoxItem>()) { Setters = { new Setter(TemplatedControl.PaddingProperty, new Thickness(4, 2)), new Setter(MinHeightProperty, 26.0) } });
        AutomationProperties.SetName(_list, _t("workbench.pane.tests"));
        _list.SelectionChanged += (_, _) => { if (!_syncing && _list.SelectedItem is TestRow { Test: { } test }) _vm.ChooseTest(test.Id); };
        // a project, file or class folds and unfolds at each press (a quick second press too)
        _list.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(_list).Properties.IsLeftButtonPressed && (e.Source as Control)?.DataContext is TestRow { Test: null } row) Switch(row);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        _list.DoubleTapped += (_, e) => { if ((e.Source as Control)?.DataContext is TestRow { Test: { } test }) Chosen?.Invoke(test); };
        _list.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || _list.SelectedItem is not TestRow row) return;
            if (e.Key == Key.Enter) { e.Handled = true; if (row.Test is { } test) Chosen?.Invoke(test); else Switch(row); }
            else if (row.Test is null && (e.Key == Key.Left && row.Open || e.Key == Key.Right && !row.Open)) { e.Handled = true; Switch(row); }
        }, RoutingStrategies.Tunnel);
        Children.Add(_list);
        _list.LayoutUpdated += (_, _) => PlaceAgain();
        AttachedToVisualTree += (_, _) => { _vm.Changed += OnChanged; Show(); };
        DetachedFromVisualTree += (_, _) => _vm.Changed -= OnChanged;
    }

    /// <summary>
    /// Manual acceptance 2026-12-22: given rows before it knew its size, the list's panel made one row, then the rest once it knew it,
    /// but left those unplaced (a size, no place) until something laid the window out again: only the first row showed.
    /// After the layout, rows with a size and no place are placed (a few times at most).
    /// </summary>
    private void PlaceAgain()
    {
        if (_placeAgain <= 0 || _list.ItemsPanelRoot is not { } panel) return;
        if (!_list.GetRealizedContainers().Any(c => c.IsVisible && c.Bounds.Height <= 0 && c.DesiredSize.Height > 0)) { _placeAgain = 0; return; }
        _placeAgain--;
        panel.InvalidateMeasure();
        panel.InvalidateArrange();
    }

    internal ListBox List => _list;
    internal IReadOnlyList<TestRow> Rows => _list.ItemsSource as IReadOnlyList<TestRow> ?? [];

    public void FocusList()
    {
        if (_list.SelectedIndex >= 0 && _list.ContainerFromIndex(_list.SelectedIndex) is { } item) item.Focus();
        else _list.Focus();
    }

    private async Task Say(Task<string?> running)
    {
        if (await running is { } why && why is not ("workbench.run.off" or "workbench.tests.cancelled")) _vm.Say(_t(why));
    }

    private void Switch(TestRow row)
    {
        if (!_closed.Remove(row.Key)) _closed.Add(row.Key);
        _shown = null;
        Show();
    }

    private void OnChanged(WorkbenchChange what)
    {
        if (what is not (WorkbenchChange.Tests or WorkbenchChange.Folder or WorkbenchChange.Terminal) || _soon || !IsVisible) return;          // hidden: made when it is shown
        _soon = true;
        Dispatcher.UIThread.Post(() => { _soon = false; Show(); }, DispatcherPriority.Background);
    }

    /// <summary>For the tests and the page.</summary>
    internal void Show()
    {
        bool off = !_vm.RunAllowed, folder = _vm.Root is not null, running = _vm.TestsRunning;
        var tests = _vm.Tests;
        _state.Text = _vm.TestsState is { Length: > 0 } state ? _t(state) : off ? _t("workbench.tests.off") : running ? _t("workbench.tests.running")
            // S6.77 (Q3 A #5): every test seen passed, but the run itself did not end well
            : _vm.TestsExit is int code ? string.Format(System.Globalization.CultureInfo.CurrentCulture, _t("workbench.tests.exitcode"), code) : "";
        _state.IsVisible = _state.Text.Length > 0;
        _allow.IsVisible = off && folder;
        bool any = tests.Count > 0;
        _all.IsEnabled = any && !running;
        _all.IsVisible = _failed.IsVisible = !off;          // off: 允許執行程式 first
        _failed.IsEnabled = !running && tests.Any(t => t.Status == TestRunStatus.Failed);
        _stop.IsVisible = running;
        _find.IsEnabled = folder;
        _syncing = true;
        _only.IsChecked = _vm.TestsFailedOnly;
        _syncing = false;
        _only.IsVisible = any;
        ShowList(tests);
        ShowResult();
    }

    private void ShowList(IReadOnlyList<DiscoveredTestCase> tests)
    {
        var shown = (_vm.TestsFailedOnly ? tests.Where(t => t.Status == TestRunStatus.Failed) : tests).Take(WorkbenchViewModel.TestsShown).ToList();
        int passed = tests.Count(t => t.Status == TestRunStatus.Passed), failed = tests.Count(t => t.Status == TestRunStatus.Failed);
        _count.Text = tests.Count == 0 ? "" : string.Format(CultureInfo.InvariantCulture, _t("workbench.tests.count"), tests.Count, passed, failed)
            + (tests.Count > WorkbenchViewModel.TestsShown && !_vm.TestsFailedOnly ? " " + string.Format(CultureInfo.InvariantCulture, _t("workbench.git.first.only"), WorkbenchViewModel.TestsShown) : "");
        _count.IsVisible = _count.Text.Length > 0;
        string key = string.Join("\n", shown.Select(t => t.Id + "|" + (int)t.Status + "|" + t.Line)) + "\n" + string.Join("|", _closed) + "\n" + _vm.TestChosen + _t("workbench.tests");
        if (key == _shown) return;
        _shown = key;
        var rows = MakeRows(shown);
        _syncing = true;
        _list.ItemsSource = rows;
        _placeAgain = 3;
        _list.SelectedItem = _vm.TestChosen is { } chosen ? rows.FirstOrDefault(r => r.Test?.Id == chosen) : null;
        _syncing = false;
    }

    /// <summary>The tree: a project (its .csproj or the Python folder), its files, their classes, the tests; a closed one hides what is in it.</summary>
    private List<TestRow> MakeRows(List<DiscoveredTestCase> tests)
    {
        var rows = new List<TestRow>();
        string root = _vm.Root ?? "";
        string Name(string path) => path.Length == 0 ? _t("workbench.tests.noproject.name") : root.Length > 0 && WorkbenchFile.In(path, root) ? Path.GetRelativePath(root, path) : path;
        foreach (var project in tests.GroupBy(t => t.ProjectOrRootPath, StringComparer.OrdinalIgnoreCase))
        {
            string projectKey = "p|" + project.Key;
            bool projectOpen = !_closed.Contains(projectKey);
            rows.Add(new TestRow(0, projectKey, Name(project.Key), Of(project), null, project.Count(), projectOpen));
            if (!projectOpen) continue;
            foreach (var file in project.GroupBy(t => t.FilePath, StringComparer.OrdinalIgnoreCase))
            {
                string fileKey = "f|" + file.Key;
                bool fileOpen = !_closed.Contains(fileKey);
                rows.Add(new TestRow(1, fileKey, Path.GetFileName(file.Key), Of(file), null, file.Count(), fileOpen));
                if (!fileOpen) continue;
                foreach (var kind in file.GroupBy(t => t.ClassName, StringComparer.Ordinal))
                {
                    int depth = 2;
                    if (kind.Key.Length > 0)
                    {
                        string classKey = "c|" + file.Key + "|" + kind.Key;
                        bool classOpen = !_closed.Contains(classKey);
                        rows.Add(new TestRow(2, classKey, kind.Key, Of(kind), null, kind.Count(), classOpen));
                        if (!classOpen) continue;
                        depth = 3;
                    }
                    foreach (var test in kind) rows.Add(new TestRow(depth, "t|" + test.Id, test.MethodName, test.Status, test, 1, true));
                }
            }
        }
        return rows;
    }

    /// <summary>A group's state: running or failed when one is; passed when all are; else not run.</summary>
    private static TestRunStatus Of(IEnumerable<DiscoveredTestCase> tests)
    {
        var all = tests.Select(t => t.Status).ToList();
        return all.Contains(TestRunStatus.Running) ? TestRunStatus.Running : all.Contains(TestRunStatus.Failed) ? TestRunStatus.Failed
            : all.All(s => s == TestRunStatus.Passed) ? TestRunStatus.Passed : all.All(s => s is TestRunStatus.Skipped or TestRunStatus.Passed) && all.Contains(TestRunStatus.Passed) ? TestRunStatus.Passed
            : all.All(s => s == TestRunStatus.Skipped) ? TestRunStatus.Skipped : TestRunStatus.NotRun;
    }

    internal static string Glyph(TestRunStatus status) => status switch
    {
        TestRunStatus.Passed => "✓", TestRunStatus.Failed => "✗", TestRunStatus.Running => "◌", TestRunStatus.Skipped => "⊘", _ => "○",
    };

    internal static string Colour(TestRunStatus status) => status switch
    {
        TestRunStatus.Passed => "Success", TestRunStatus.Failed => "Danger", TestRunStatus.Running => "Info", _ => "Muted",
    };

    internal string StateText(TestRunStatus status) => _t(status switch
    {
        TestRunStatus.Passed => "workbench.tests.passed", TestRunStatus.Failed => "workbench.tests.failedone", TestRunStatus.Running => "workbench.tests.runningone",
        TestRunStatus.Skipped => "workbench.tests.skipped", _ => "workbench.tests.notrun",
    });

    private Control Cell(TestRow row)
    {
        var glyph = new TextBlock { Text = Glyph(row.Status), Width = 18, VerticalAlignment = VerticalAlignment.Center, [!TextBlock.ForegroundProperty] = Leaf.Res(Colour(row.Status)) };
        var arrow = new TextBlock { Text = row.Test is null ? row.Open ? "▾" : "▸" : "", Width = 14, VerticalAlignment = VerticalAlignment.Center, [!TextBlock.ForegroundProperty] = Leaf.Res("Muted") };
        var text = new TextBlock { Text = row.Text + (row.Test is null ? "  (" + row.Count.ToString(CultureInfo.InvariantCulture) + ")" : ""), TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight, FontWeight = row.Depth == 0 ? FontWeight.SemiBold : FontWeight.Normal };
        if (row.Test is not null) text.FontFamily = CodeView.Font;
        var cell = new DockPanel { Margin = new Thickness(row.Depth * 12, 0, 0, 0), Children = { arrow, glyph, text } };
        DockPanel.SetDock(arrow, Dock.Left);
        DockPanel.SetDock(glyph, Dock.Left);
        AutomationProperties.SetName(cell, row.Text + "，" + StateText(row.Status) + (row.Test is null ? "，" + _t(row.Open ? "workbench.tests.open" : "workbench.tests.closed") : ""));
        if (row.Test is { } test) ToolTip.SetTip(cell, test.FullyQualifiedName + "\n" + _t("workbench.tests.row.hint"));
        return cell;
    }

    private void ShowResult()
    {
        var test = _vm.TestOf(_vm.TestChosen);
        _result.IsVisible = test is not null;
        if (test is null) return;
        _resultHead.Text = Glyph(test.Status) + " " + test.FullyQualifiedName + "  " + StateText(test.Status)
            + (test.DurationMs > 0 && test.Status is TestRunStatus.Passed or TestRunStatus.Failed ? string.Format(CultureInfo.InvariantCulture, "  {0:0.#} ms", test.DurationMs) : "");
        _resultHead[!TextBlock.ForegroundProperty] = Leaf.Res(test.Status == TestRunStatus.Failed ? "Danger" : "Text");
        string message = (_vm.TestText(test.ErrorMessage) + (test.StackTrace.Length > 0 ? "\n\n" + test.StackTrace : "")).Trim();
        _message.Text = message;
        _message.IsVisible = message.Length > 0;
        _run.IsEnabled = !_vm.TestsRunning;
        _chat.IsVisible = test.Status == TestRunStatus.Failed;
        _ = ShowLinks(test);
    }

    private int _linking;
    private static readonly System.Text.RegularExpressions.Regex Absolute = new(@"[A-Za-z]:[\\/]|\\\\|//|\.\.[\\/]", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>codex674 #11: the places of the stack are looked for beside the interface (a file is asked for each), and only places in the
    /// open folder are offered.</summary>
    private async Task ShowLinks(DiscoveredTestCase test)
    {
        int mine = ++_linking;
        string? root = _vm.Root;
        string stack = test.StackTrace.Length > 8000 ? test.StackTrace[..8000] : test.StackTrace;
        if (stack.Length == 0 || root is null)
        {
            _links.Children.Clear();
            return;
        }
        // codex674b #15: a line that names a place outside the open folder is not looked at (no file of it is asked for)
        var found = await Task.Run(() => LocalTestRunnerService.ExtractStackLinks(string.Join('\n', stack.Split('\n').Where(l => l.Contains(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !Absolute.IsMatch(l))), root)
            .Where(l => WorkbenchFile.In(l.ResolvedPath, root)).Take(20).ToList());
        if (mine != _linking) return;
        _links.Children.Clear();
        foreach (var link in found)
        {
            string where = Path.GetRelativePath(root, link.ResolvedPath)
                + ":" + link.LineNumber.ToString(CultureInfo.InvariantCulture);
            var go = new Button { Content = new TextBlock { Text = where, TextTrimming = TextTrimming.CharacterEllipsis, FlowDirection = FlowDirection.LeftToRight }, Background = Brushes.Transparent,
                BorderThickness = new Thickness(0), Padding = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Left, [!TemplatedControl.ForegroundProperty] = Leaf.Res("Accent") };
            AutomationProperties.SetName(go, string.Format(CultureInfo.InvariantCulture, _t("workbench.tests.place"), where));
            go.Click += (_, _) => Place?.Invoke(link);
            _links.Children.Add(go);
        }
    }
}
