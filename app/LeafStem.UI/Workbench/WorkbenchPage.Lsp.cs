using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using DuplexScanPDF.Shell.UI.Design;
using LeafStem.UI.Controls;

namespace LeafStem.UI.Workbench;

/// <summary>S6.75 (spec _handoff/S6_75_LSP_SPEC_zh_TW.md, L4-L7 A): the language part on the page: the problems and the server in the status
/// bar, F12, Alt+F7, F8, Ctrl+I, and Ctrl+- back to where F12 or Alt+F7 was pressed.</summary>
public sealed partial class WorkbenchPage
{
    /// <summary>Places that Ctrl+- goes back to.</summary>
    public const int MostBack = 50;

    private Button _problemCount = null!, _lspNote = null!;
    private TextBlock _problemHere = null!;
    private readonly List<(string Path, int Offset)> _back = [];

    private void MakeLsp()
    {
        Button Link(string name)
        {
            var text = new TextBlock { [!TextBlock.ForegroundProperty] = Leaf.Res("Muted") };
            var button = new Button { Name = name, Content = text, Padding = new Thickness(0), MinHeight = 0, Background = Brushes.Transparent, BorderThickness = new Thickness(0), IsVisible = false, Focusable = true };
            return button;
        }
        _problemCount = Link(Names.Problems);
        _problemCount.Click += (_, _) => StepProblem(1, first: true);
        _lspNote = Link(Names.LspNote);
        _lspNote.Flyout = LspMenu();
        _problemHere = new TextBlock { Name = Names.ProblemHere, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 520, IsVisible = false };
        AutomationProperties.SetLiveSetting(_problemHere, AutomationLiveSetting.Polite);
        foreach (var view in new[] { _code, _peer })
        {
            view.ProblemsFor = tab => _vm.ProblemsOf(tab);
            view.HoverFor = (tab, line, column) => _vm.HoverAt(tab, line, column);
            view.CompletionFor = (tab, line, column) => _vm.CompleteAt(tab, line, column);
        }
    }

    private static string Format(string text, params object[] with) => string.Format(CultureInfo.CurrentCulture, text, with);

    private void ShowProblems()
    {
        var tab = _vm.Active;
        var all = _vm.ProblemsOf(tab);
        int errors = all.Count(p => p.Severity == 1), warnings = all.Count(p => p.Severity == 2);
        ((TextBlock)_problemCount.Content!).Text = Format(_vm.T("workbench.problems.count"), errors, warnings);
        ((TextBlock)_problemCount.Content!)[!TextBlock.ForegroundProperty] = Leaf.Res(errors > 0 ? "Danger" : warnings > 0 ? "Warn" : "Muted");
        _problemCount.IsVisible = all.Count > 0;
        AutomationProperties.SetName(_problemCount, ((TextBlock)_problemCount.Content!).Text);
        var (key, server) = _vm.LspStatus(tab);
        ((TextBlock)_lspNote.Content!).Text = key.Length == 0 ? "" : server is null ? _vm.T(key) : Format(_vm.T(key), server);
        _lspNote.IsVisible = key.Length > 0;
        AutomationProperties.SetName(_lspNote, ((TextBlock)_lspNote.Content!).Text);
        ToolTip.SetTip(_lspNote, _vm.T("workbench.lsp.menu.tip"));
        _code.RedrawProblems();
        _peer.RedrawProblems();
        ShowProblemHere();
    }

    /// <summary>The problem at the cursor, in words, in the status bar (also for a screen reader).</summary>
    private void ShowProblemHere()
    {
        var problem = _code.IsVisible ? _code.ProblemAt(_code.Editor.CaretOffset) : null;
        _problemHere.IsVisible = problem is not null;
        if (problem is null) return;
        _problemHere.Text = _vm.T(problem.Severity == 1 ? "workbench.problems.error" : problem.Severity == 2 ? "workbench.problems.warning" : "workbench.problems.note") + problem.Message.ReplaceLineEndings(" ");
        _problemHere[!TextBlock.ForegroundProperty] = Leaf.Res(problem.Severity == 1 ? "Danger" : problem.Severity == 2 ? "Warn" : "Muted");
        ToolTip.SetTip(_problemHere, problem.Message);
    }

    /// <summary>F8, Shift+F8: the next problem after the cursor, or the one before it; round at the end.</summary>
    internal void StepProblem(int way, bool first = false)
    {
        if (_vm.Active is not { Document: { } document } tab) return;
        var spans = _vm.ProblemsOf(tab).Select(p => CodeView.Span(document, p)).ToList();
        if (spans.Count == 0) return;
        int caret = _code.Editor.CaretOffset;
        var next = first ? spans[0] : way > 0 ? spans.FirstOrDefault(s => s.Start > caret, spans[0]) : spans.LastOrDefault(s => s.Start < caret, spans[^1]);
        if (tab.Preview) _vm.SetPreview(tab, false);
        _code.GoTo(next.Start, Math.Max(0, next.End - next.Start));
        _code.FocusText();
        ShowProblemHere();
    }

    /// <summary>F12 (<paramref name="uses"/> false) and Alt+F7 (L5 A): one place is gone to; more are listed in 搜尋.</summary>
    internal async Task GoToPlaces(bool uses)
    {
        if (_vm.Active is not { Document: not null } tab) return;
        int mine = ++_going, caret = _code.Editor.CaretOffset;
        string? root = _vm.Root;
        var places = await _vm.PlacesAt(tab, caret, uses);
        if (mine != _going || _window is null || !string.Equals(root, _vm.Root, StringComparison.OrdinalIgnoreCase) || !_vm.Tabs.Contains(tab)) return;          // codex675 #13
        if (places.Hits.Count == 0)
        {
            _vm.Say(places.Name.Length == 0 ? _vm.T("workbench.lsp.noname") : Format(_vm.T("workbench.lsp.nothing"), places.Name));
            return;
        }
        if (_back.Count == MostBack) _back.RemoveAt(0);
        _back.Add((tab.FullPath, caret));
        string guess = places.BuiltIn ? "  " + _vm.T("workbench.lsp.guess") : "";
        if (places.Hits.Count == 1 && !uses || _vm.Root is null)
        {
            await GoTo(places.Hits[0]);          // opening a file clears the message: said after it
            if (mine != _going - 1 && mine != _going) return;
            if (places.Hits.Count > 1) _vm.Say(Format(_vm.T("workbench.lsp.first.of"), places.Hits.Count) + guess);
            else if (places.BuiltIn) _vm.Say(_vm.T("workbench.lsp.guess"));
            return;
        }
        _vm.Search.ShowPlaces(Format(_vm.T(uses ? "workbench.lsp.uses.of" : "workbench.lsp.definitions.of"), places.Name, places.Hits.Count) + guess, places.Hits, root);
        ShowPane(WorkbenchPane.Search);
        _search.List.SelectedIndex = 1;          // the first place, under its file
        _search.List.Focus();
    }

    /// <summary>Ctrl+-: back to where F12 or Alt+F7 was pressed.</summary>
    internal async Task GoBack()
    {
        if (_back.Count == 0) return;
        var (path, offset) = _back[^1];
        _back.RemoveAt(_back.Count - 1);
        await GoTo(new FolderHit(path, offset, 1, "", "", "", ""));
    }

    internal bool CanGoBack => _back.Count > 0;

    private LeafMenuFlyout LspMenu()
    {
        // in the status bar, always at the bottom: it opens upwards from the button (the window's own placement went to the top of the screen)
        var menu = new LeafMenuFlyout { Placement = PlacementMode.TopEdgeAlignedLeft, CustomPopupPlacementCallback = null };
        string? group = null;
        MenuItem Item(string key, Action click)
        {
            var item = new MenuItem { Header = _vm.T(key) };
            item.Click += (_, _) => click();
            menu.Items.Add(item);
            return item;
        }
        var choose = Item("workbench.lsp.choose", () => _ = ChooseServer());
        var auto = Item("workbench.lsp.auto", () => { if (group is not null) _vm.ChooseServer(group, null); });
        var again = Item("workbench.lsp.again", _vm.LspAgain);
        menu.Opening += (_, _) =>
        {
            group = WorkbenchViewModel.LspGroup(_vm.Active);
            choose.IsEnabled = auto.IsEnabled = group is not null && _vm.LspChoices is not null;
            again.IsEnabled = group is not null && _vm.RunAllowed;
        };
        return menu;
    }

    /// <summary>K5 A: the person chooses the program of the server for this kind of file.</summary>
    internal async Task ChooseServer()
    {
        if (WorkbenchViewModel.LspGroup(_vm.Active) is not { } group) return;
        string? file = _vm.Services.PickFile is { } pick ? await pick() : TopLevel.GetTopLevel(this)?.StorageProvider is { CanOpen: true } system
            ? (await system.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = _vm.T("workbench.lsp.choose"),
                FileTypeFilter = [new FilePickerFileType(_vm.T("workbench.lsp.programs")) { Patterns = ["*.exe", "*.cmd", "*.bat"] }],
            })).FirstOrDefault()?.TryGetLocalPath() : null;
        if (file is null) return;
        if (Path.GetExtension(file).ToLowerInvariant() is not (".exe" or ".cmd" or ".bat"))
        {
            _vm.Say(_vm.T("workbench.lsp.notprogram"));
            return;
        }
        _vm.ChooseServer(group, file);
    }
}
