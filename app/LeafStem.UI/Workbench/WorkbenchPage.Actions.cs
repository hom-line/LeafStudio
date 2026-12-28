using Avalonia.Controls;
using Avalonia.Input;
using DuplexScanPDF.Shell.UI.Design;

namespace LeafStem.UI.Workbench;

/// <summary>S6.63: what can be done in the 工作台. The keys of the page are looked up in this list; 指令 and 快捷鍵 are made from it.</summary>
public sealed partial class WorkbenchPage
{
    private IReadOnlyList<LeafAction>? _actions;
    private int _going;          // a newer place was chosen: the older one is not gone to

    /// <param name="page">The page while it is shown, else null. The list is there before the page is.</param>
    public static IReadOnlyList<LeafAction> Actions(Func<string, string> t, string place, string group, Func<WorkbenchPage?> page)
    {
        var all = new List<LeafAction>();
        void Add(string id, Action<WorkbenchPage> run, Func<WorkbenchPage, bool>? can = null, string[]? keys = null, Func<WorkbenchPage, bool>? when = null, bool own = false) =>
            all.Add(new LeafAction("workbench." + id, place, group, t("workbench." + id))
            {
                Keys = keys ?? [], Own = own, Run = () => { if (page() is { } p) run(p); },
                Can = () => page() is { } p && p._vm.Asking is null && can?.Invoke(p) != false,          // while a question is open only that counts
                When = when is null ? null : () => page() is { } p && when(p),
            });
        static bool Folder(WorkbenchPage p) => p._vm.Root is not null;
        static bool Makes(WorkbenchPage p) => p._vm is { HasHistory: true, Root: not null };
        static bool Text(WorkbenchPage p) => p._code.IsVisible && p._vm.Comparing is null;          // under the history it cannot be seen
        static bool Writes(WorkbenchPage p) => Text(p) && p._vm.Active is { Editing: true };
        static bool Finds(WorkbenchPage p) => p._vm.Active is { Document: not null } && p._vm.Comparing is null && !p._notebook.IsVisible && !p._viewer.IsVisible;          // S6.79: not in the cells
        static bool Finding(WorkbenchPage p) => p._find.IsVisible;
        // in the box of 尋找, for example, these keys are the box's
        static bool InText(WorkbenchPage p) => p._code.IsKeyboardFocusWithin;
        static bool Python(WorkbenchPage p) => p._vm.Active is { } tab && Path.GetExtension(tab.FullPath).Equals(".py", StringComparison.OrdinalIgnoreCase);

        Add("open.folder", p => _ = p.PickFolder());
        Add("open.file", p => _ = p.PickFile());
        Add("close.folder", p => _ = p._vm.CloseFolder(), Folder);
        Add("new.file", p => _ = p._vm.NewFile(p._tree.Chosen), Makes);
        Add("new.folder", p => _ = p._vm.NewFolder(p._tree.Chosen), Makes);
        Add("rename", p => _ = p._vm.Rename(p._tree.Chosen!), p => Makes(p) && p._tree.Chosen is not null, ["F2"], own: true);
        Add("edit.switch", p => p.ToggleEdit(), p => p._edit.IsVisible, ["Ctrl+E"]);
        Add("save", p => p.SaveActive(), p => p._save is { IsVisible: true, IsEnabled: true }, ["Ctrl+S"]);
        Add("save.all", p => _ = p._vm.SaveAll(), p => p._vm.Tabs.Any(tab => tab.Dirty), ["Ctrl+Shift+S"]);
        Add("history", p => p.OpenHistory(), p => p._historyButton.IsVisible);
        Add("preview", p => p.TogglePreview(p._vm.Active!), p => p._preview.IsVisible);
        Add("close", p => _ = p._vm.Close(p._vm.Active!), p => p._vm.Active is not null, ["Ctrl+W", "Ctrl+F4"]);
        Add("columns", p => p.SwitchColumns(), p => p._vm.CanSplit && p._vm.Comparing is null, ["Ctrl+\\"]);
        Add("column.other", p => p.OtherColumn(null), p => p._vm.Other is not null && p._vm.Comparing is null);
        Add("window", p => p._vm.Services.OpenWindow!(), p => p._vm.Services.OpenWindow is not null, ["Ctrl+Shift+N"]);
        Add("tab.next", p => p.StepTab(1), p => p._vm.Tabs.Count > 1, ["Ctrl+Tab"]);
        Add("tab.previous", p => p.StepTab(-1), p => p._vm.Tabs.Count > 1, ["Ctrl+Shift+Tab"]);
        // S6.72 (K9 A): F5 runs the file shown; the tree is read again with Ctrl+R
        Add("refresh", p =>
        {
            _ = p._vm.RefreshTree();
            _ = p._vm.CheckFiles();
            _ = p._vm.RefreshGit();          // S6.73 (G3 A)
        }, Folder, ["Ctrl+R"]);
        Add("run", p => _ = p.RunActive(), p => p._vm.Active is not null && !p._vm.Running, ["F5"]);
        Add("run.stop", p => p._vm.StopRun(), p => p._vm.Running);
        Add("terminal", p => p.ToggleTerminal(), null, ["Ctrl+J"]);
        // S6.76 (P1 A): in a .py file, Shift+Enter runs a part in the Python session, Ctrl+Shift+Enter the whole file; F5 stays the 終端機's
        Add("python.part", p => _ = p.RunPythonPart(), p => Text(p) && Python(p), ["Shift+Enter"], p => InText(p) && Python(p));
        Add("python.file", p => _ = p.RunPythonFile(), p => p._vm.Active is { Document: not null } && Python(p), ["Ctrl+Shift+Enter"], p => InText(p) && Python(p));
        Add("python.show", p => p.ShowPythonPanel(), Folder);
        Add("python.restart", p => _ = p._vm.RestartPython(), p => p._vm.PythonProcess is not null);

        Add("find", p => p.OpenFind(), Finds, ["Ctrl+F"]);
        Add("replace", p => p.OpenFind(replace: true), Finds, ["Ctrl+H"]);
        Add("found.next", p => p._find.Step(1), p => Finding(p) && p._find.Matches.Count > 0, ["F3"], Finding);
        Add("found.previous", p => p._find.Step(-1), p => Finding(p) && p._find.Matches.Count > 0, ["Shift+F3"], Finding);
        Add("search", p => p.ShowPane(WorkbenchPane.Search, focus: true), Folder, ["Ctrl+Shift+F"]);
        Add("outline", p => p.SwitchOutline(), p => p._vm.Active is not null, ["Alt+7"]);
        // S6.73
        Add("git", p => p.ShowPane(WorkbenchPane.Git, focus: true), Folder, ["Ctrl+Shift+G"]);
        Add("git.compare", p => _ = p.CompareActiveHead(), p => p._vm.Git is not null && p._vm.Active is { Document: not null } tab && p._vm.GitChangeOf(tab) is not null);
        Add("git.hunk.next", p => p.StepHunk(1), p => Text(p) && p.HunksFor(p._vm.Active).Count > 0, ["Alt+F5"]);
        Add("git.hunk.previous", p => p.StepHunk(-1), p => Text(p) && p.HunksFor(p._vm.Active).Count > 0, ["Shift+Alt+F5"]);
        // S6.74
        Add("tests", p => p.ShowPane(WorkbenchPane.Tests, focus: true), Folder, ["Alt+8"]);
        Add("tests.all", p => _ = p.RunTests(p._vm.RunAllTests()), p => p._vm.Tests.Count > 0 && !p._vm.TestsRunning);
        Add("tests.failed", p => _ = p.RunTests(p._vm.RunFailedTests()), p => !p._vm.TestsRunning && p._vm.Tests.Any(t => t.Status == LeafStem.Core.Models.TestRunStatus.Failed));
        Add("tests.stop", p => p._vm.StopTests(), p => p._vm.TestsRunning);
        // S6.75 (K9 A, L4-L6 A)
        Add("lsp.definition", p => _ = p.GoToPlaces(uses: false), p => Text(p) && p._vm.Active is { Document: not null }, ["F12"]);
        Add("lsp.uses", p => _ = p.GoToPlaces(uses: true), p => Text(p) && p._vm.Active is { Document: not null }, ["Alt+F7"]);
        Add("lsp.back", p => _ = p.GoBack(), p => p.CanGoBack, ["Ctrl+-"]);
        Add("problem.next", p => p.StepProblem(1), p => Text(p) && p._vm.ProblemsOf(p._vm.Active).Count > 0, ["F8"]);
        Add("problem.previous", p => p.StepProblem(-1), p => Text(p) && p._vm.ProblemsOf(p._vm.Active).Count > 0, ["Shift+F8"]);
        Add("lsp.complete", p => _ = p._code.Complete(), Writes, ["Ctrl+I"], InText);
        Add("lsp.choose", p => _ = p.ChooseServer(), p => WorkbenchViewModel.LspGroup(p._vm.Active) is not null && p._vm.LspChoices is not null);
        Add("lsp.auto", p => p._vm.ChooseServer(WorkbenchViewModel.LspGroup(p._vm.Active)!, null), p => WorkbenchViewModel.LspGroup(p._vm.Active) is not null && p._vm.LspChoices is not null);
        Add("lsp.again", p => p._vm.LspAgain(), p => p._vm.RunAllowed && WorkbenchViewModel.LspGroup(p._vm.Active) is not null);

        Add("fold", p => p._code.FoldHere(true), p => Text(p) && p._code.CanFoldHere(true), ["Ctrl+Shift+["]);
        Add("unfold", p => p._code.FoldHere(false), p => Text(p) && p._code.CanFoldHere(false), ["Ctrl+Shift+]"]);
        Add("fold.all", p => p._code.FoldAll(true), p => Text(p) && p._code.CanFold(true));
        Add("unfold.all", p => p._code.FoldAll(false), p => Text(p) && p._code.CanFold(false));
        Add("expand", p => p._code.Expand(), p => Text(p) && !p._code.Boxed, ["Alt+↑"], InText);
        Add("shrink", p => p._code.Shrink(), p => Text(p) && p._code.CanShrink, ["Alt+↓"], InText);
        Add("comment", p => p._code.SwitchComment(), p => Writes(p) && p._code.CanComment, ["Ctrl+/"], InText);
        Add("duplicate", p => p._code.Duplicate(), p => Writes(p) && !p._code.Boxed, ["Ctrl+D"], InText);
        Add("indent", p => p._code.IndentAgain(), p => Writes(p) && p._code.CanIndentAgain);

        Add("undo", p => p._code.Editor.Undo(), p => Writes(p) && p._code.Editor.CanUndo, ["Ctrl+Z"], own: true);
        Add("redo", p => p._code.Editor.Redo(), p => Writes(p) && p._code.Editor.CanRedo, ["Ctrl+Y"], own: true);
        Add("cut", p => p._code.Editor.Cut(), Writes, ["Ctrl+X"], own: true);
        Add("copy", p => p._code.Editor.Copy(), Text, ["Ctrl+C"], own: true);
        Add("paste", p => p._code.Editor.Paste(), Writes, ["Ctrl+V"], own: true);
        Add("selectall", p => p._code.Editor.SelectAll(), Text, ["Ctrl+A"], own: true);
        return all;
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _vm.Asking is not null) return;
        if (_quick.IsVisible)
        {
            if (e.Key == Key.Escape)
            {
                _quick.Close();
                e.Handled = true;
                return;
            }
            if (_quick.IsKeyboardFocusWithin) return;
            _quick.Close(back: false);          // the person went on in the text
        }
        // the component would also undo while the file is only read
        bool undo = e is { Key: Key.Z or Key.Y, KeyModifiers: KeyModifiers.Control } or { Key: Key.Z, KeyModifiers: KeyModifiers.Control | KeyModifiers.Shift };
        if (undo && _code.IsKeyboardFocusWithin && _vm.Active is { Editing: false }) e.Handled = true;
        else if (e is { Key: Key.Escape, KeyModifiers: KeyModifiers.None } && _vm.Comparing is not null)
        {
            _vm.Compare(null);
            e.Handled = true;
        }
        else if (LeafActions.Pressed(_actions ??= Actions(_vm.T, "", "", () => this), e) is { } action)
        {
            e.Handled = true;          // also when there is nothing to do: the component does other things with some of these keys
            if (action.IsOffered) action.Run!();
        }
    }

    // ------------------------------------------------------------------ the left side
    internal void ShowPane(WorkbenchPane pane, bool focus = false)
    {
        bool opening = pane == WorkbenchPane.Tests && _vm.Pane != WorkbenchPane.Tests;
        _vm.Pane = pane;
        ShowSide();
        if (opening && _vm.Root is not null && !_vm.TestsRunning) _ = _vm.FindTests();          // S6.74 (T2 A): when 測試 is opened too
        if (!focus) return;
        if (pane == WorkbenchPane.Search) _search.FocusBox(_code.IsVisible ? _code.SelectedText : "");
        else if (pane == WorkbenchPane.Outline) _outline.FocusList();
        else if (pane == WorkbenchPane.Git) _git.FocusMessage();
        else if (pane == WorkbenchPane.Tests) _testsPane.FocusList();
        else _tree.Tree.Focus();
    }

    /// <summary>Alt+7: to the 大綱, and from there back to the text.</summary>
    private void SwitchOutline()
    {
        if (_outline.IsVisible && _outline.IsKeyboardFocusWithin && _code.IsVisible) _code.FocusText();
        else ShowPane(WorkbenchPane.Outline, focus: true);
    }

    private void ShowSide()
    {
        // a file that was opened alone has a 大綱, but there are no files and there is nothing to search in
        if (_vm.Root is null && _vm.Pane != WorkbenchPane.Outline) _vm.Pane = WorkbenchPane.Files;
        bool side = _vm.Root is not null || _vm.Pane == WorkbenchPane.Outline && _vm.Active is not null;
        _side.IsVisible = side;
        (_tree.IsVisible, _outline.IsVisible, _search.IsVisible) = (side && _vm.Pane == WorkbenchPane.Files, side && _vm.Pane == WorkbenchPane.Outline, side && _vm.Pane == WorkbenchPane.Search);
        _git.IsVisible = side && _vm.Pane == WorkbenchPane.Git;
        if (_git.IsVisible) _git.Show();
        _testsPane.IsVisible = side && _vm.Pane == WorkbenchPane.Tests;
        if (_testsPane.IsVisible) _testsPane.Show();
        bool syncing = _syncing;
        _syncing = true;
        foreach (var (pane, tab) in _paneTabs)
        {
            tab.IsChecked = pane == _vm.Pane;
            tab.IsEnabled = _vm.Root is not null || pane == WorkbenchPane.Outline;
        }
        _syncing = syncing;
        var column = _main.ColumnDefinitions[0];
        if (!side) (column.MinWidth, column.Width) = (0, new GridLength(0));
        else if (column.Width.Value == 0) (column.MinWidth, column.Width) = (120, new GridLength(260));
        ShowOutline();
    }

    private void ShowOutline() => _outline.Show(_outline.IsVisible ? _vm.Active : null, _code.Line);

    /// <summary>Opens a file at the place that was found; the file may be another one now.</summary>
    private async Task GoTo(FolderHit hit)
    {
        int mine = ++_going;
        bool Shown() => _vm.Active is { Document: not null } tab && tab.FullPath.Equals(hit.Path, StringComparison.OrdinalIgnoreCase);
        var opening = _vm.OpenFile(hit.Path);
        // as soon as the text is there: the colours come later, and the person may already be writing then
        while (!opening.IsCompleted && !Shown()) await Task.WhenAny(opening, Task.Delay(20));
        if (mine != _going || _window is null) return;
        var first = _vm.Active?.Document;
        Select(hit);
        await opening;
        if (mine == _going && _window is not null && !ReferenceEquals(first, _vm.Active?.Document)) Select(hit);          // the file was another one on the disk
    }

    private void Select(FolderHit hit)
    {
        if (_vm.Active is not { Document: { } document } tab || !tab.FullPath.Equals(hit.Path, StringComparison.OrdinalIgnoreCase)) return;
        if (tab.Preview) _vm.SetPreview(tab, false);
        string text = document.Text;
        if (hit.Nearest(text) is { } at) _code.GoTo(at, hit.LengthAt(text, at));
        else
        {
            _code.GoTo(document.GetLineByNumber(Math.Clamp(hit.Line, 1, document.LineCount)).Offset, 0);
            _vm.Say(_vm.T("workbench.search.moved"));
        }
        _code.FocusText();
    }

    /// <summary>S6.72: Ctrl+J: the 終端機 opens with the cursor in its box, or closes.</summary>
    private void ToggleTerminal()
    {
        if (_vm.TerminalOpen && _bottom.IsKeyboardFocusWithin)          // in it: it closes
        {
            _vm.ShowTerminal(false);
            if (_code.IsEffectivelyVisible) _code.FocusText();
            return;
        }
        _vm.ShowTerminal(true);          // closed, or open but the cursor elsewhere: to its box (S6.76: or to Python's output)
        if (_vm.PythonShown) _python.FocusList();
        else _terminal.FocusBox();
    }

    private async Task RunTests(Task<string?> running)
    {
        if (await running is { } why && why is not ("workbench.run.off" or "workbench.tests.cancelled")) _vm.Say(_vm.T(why));
    }

    private async Task RunActive()
    {
        if (await _vm.RunActive() is { } why && why != "workbench.run.off") _vm.Say(_vm.T(why));
    }

    /// <summary>S6.72: a place in the 終端機's output: the file opens at that line (and column).</summary>
    private async Task GoTo(LeafStem.Engine.Terminal.TerminalFileLink link)
    {
        int mine = ++_going;
        string path = link.ResolvedPath;
        bool Shown() => _vm.Active is { Document: not null } tab && tab.FullPath.Equals(path, StringComparison.OrdinalIgnoreCase);
        var opening = _vm.OpenFile(path);
        while (!opening.IsCompleted && !Shown()) await Task.WhenAny(opening, Task.Delay(20));
        if (mine != _going || _window is null || _vm.Active is not { Document: { } document } tab || !Shown()) return;
        if (tab.Preview) _vm.SetPreview(tab, false);
        void Place(AvaloniaEdit.Document.TextDocument text)
        {
            var line = text.GetLineByNumber(Math.Clamp(link.LineNumber, 1, text.LineCount));
            _code.GoTo(line.Offset + Math.Clamp(link.ColumnNumber - 1, 0, line.Length), 0);
        }
        Place(document);
        _code.FocusText();
        await opening;          // the file was read again meanwhile (changed on disk): the place again, in the new text
        if (mine == _going && _vm.Active is { Document: { } now } again && ReferenceEquals(again, tab) && !ReferenceEquals(now, document)) Place(now);
    }

    private void GoTo(OutlineRow row)
    {
        _going++;
        if (_vm.Active is not { Document: { } document } tab || row.Line > document.LineCount) return;
        if (tab.Preview) _vm.SetPreview(tab, false);
        var line = document.GetLineByNumber(row.Line);
        int name = document.GetText(line.Offset, Math.Min(line.Length, 2000)).IndexOf(row.Name, StringComparison.Ordinal);
        _code.GoTo(line.Offset + Math.Max(0, name), name < 0 ? 0 : row.Name.Length);
        _code.FocusText();
    }
}
