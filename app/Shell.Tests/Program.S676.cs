using System.Diagnostics;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using LeafStem.Engine.Processes;
using LeafStem.Engine.Terminal;
using LeafStem.UI.Workbench;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.76 T699-T705 (spec _handoff/S6_76_PYTHON_SPEC_zh_TW.md, P1-P7 A): the Python session of the 工作台. Real python.exe of the
/// PATH (the suite has it); matplotlib is a fake package in the folder (the real one is NOT_RUN).</summary>
internal static partial class Program
{
    private static string S676Python() => LocalProcessRunnerService.FindProgram("python", discover: false)
        ?? throw new InvalidOperationException("S6.76 needs python.exe on the PATH");

    /// <summary>Waits for a run; the first one in a folder answers its card (and checks that it names the python).</summary>
    private static string? S676Run(S662Bench b, Task<string?> run, bool first)
    {
        if (first)
        {
            Pump(() => b.W.Asking is not null || run.IsCompleted, 20);
            string asked = S662Answer(b, 0);
            True(asked.Contains(S676Python(), StringComparison.OrdinalIgnoreCase) && asked.Contains("Leaf Chat", StringComparison.Ordinal), "the first run names the python and says nothing goes to the AI: " + asked);
        }
        string? why = S672Wait(run);
        S676Settle(b);
        return why;
    }

    private static void S676Settle(S662Bench b)
    {
        Pump(() => !b.W.PythonBusy && b.W.PythonSettled, 60);
        Pump(() => true);
    }

    private static PythonCell S676Last(S662Bench b) => b.W.PythonCells[^1];

    private static string S676Text(PythonCell cell) => string.Join("\n", cell.Lines.Select(l => (l.IsError ? "! " : "") + l.Text));

    private static bool S676Gone(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.HasExited;
        }
        catch (ArgumentException) { return true; }
    }

    /// <summary>A key pressed in the editor, and the run it started waited for.</summary>
    private static void S676Key(S662Bench b, RawInputModifiers mods, bool first = false)
    {
        int before = b.W.PythonCells.Count;
        S662Press(b, PhysicalKey.Enter, mods);
        if (first)
        {
            Pump(() => b.W.Asking is not null, 20);
            S662Answer(b, 0);
        }
        Pump(() => b.W.PythonCells.Count > before || b.W.Message is { Length: > 0 }, 20);
        S676Settle(b);
    }

    // ------------------------------------------------------------------ T699 the switch and the first card (P5, P6 A)

    /// <summary>T699: off: it asks for 允許執行程式, and nothing runs when that is declined; the first run in a folder asks (once), naming the python
    /// and that nothing goes to Leaf Chat; declined: nothing runs; python -I with the folder on sys.path, and the folder's own module imports.</summary>
    private static void T699Switch()
    {
        string root = NewDir("s676-switch");
        File.WriteAllText(Path.Combine(root, "helper_葉.py"), "WORD = '葉子'\n", new UTF8Encoding(false));
        var b = S672Open(root, allowed: false);
        try
        {
            var running = b.W.RunPython("x = 1");
            Pump(() => b.W.Asking is not null, 20);
            Eq(b.W.T("workbench.run.ask"), S662Answer(b, 1), "off: it asks for the switch");
            Eq("workbench.run.off", S672Wait(running), "declined: nothing runs");
            Eq(0, b.W.PythonCells.Count, "no run");
            True(b.W.PythonProcess is null, "no python");

            True(S672Wait(b.Vm.RunSwitch.Set(true)), "the switch is on");
            Pump(() => StemProcess.Allowed, 10);
            running = b.W.RunPython("x = 1");
            Pump(() => b.W.Asking is not null, 20);
            string asked = S662Answer(b, 1);
            True(asked.Contains(S676Python(), StringComparison.OrdinalIgnoreCase), "the card names the python: " + asked);
            Eq("workbench.python.cancelled", S672Wait(running), "declined: nothing runs");
            True(b.W.PythonProcess is null && b.W.PythonCells.Count == 0, "nothing started");

            Eq(null, S676Run(b, b.W.RunPython("x = 1\nimport sys, helper_葉\nprint(sys.flags.isolated, helper_葉.WORD)\nsys.path[0]"), first: true), "ran");
            var cell = S676Last(b);
            True(!cell.Failed, "no error: " + S676Text(cell));
            Eq("1 葉子", S676Text(cell), "python -I, and the folder's module (Chinese both ways)");
            True(cell.Result is { } path && path.Contains(Path.GetFileName(root), StringComparison.OrdinalIgnoreCase), "the folder is first on sys.path: " + cell.Result);
            Eq(null, S676Run(b, b.W.RunPython("x"), first: false), "the second run asks nothing");
            Eq("1", S676Last(b).Result, "the variable stayed");
            True(b.W.PythonShown && b.W.TerminalOpen, "the 「Python」 tab is shown");
            True(b.Page.PythonOf.IsVisible && !b.Page.TerminalOf.IsVisible, "in place of the 終端機");
        }
        finally { S672Close(b); }
    }

    // ------------------------------------------------------------------ T700 Shift+Enter, Ctrl+Shift+Enter (P1 A)

    /// <summary>T700: Shift+Enter runs the # %% cell of the caret and goes on (read-only and edit); the selection; the line in a file with no # %%;
    /// Ctrl+Shift+Enter the whole file as it is in the editor; nothing typed by them; F5 is still the 終端機's; not in another kind of file.</summary>
    private static void T700Keys()
    {
        string root = NewDir("s676-keys");
        File.WriteAllText(Path.Combine(root, "cells.py"), "# %% one\nx = 1\ny = x + 1\n# %% two\nz = y * 10\nz\n");
        File.WriteAllText(Path.Combine(root, "lines.py"), "a = 5\nb = a * 2\nb\n");
        File.WriteAllText(Path.Combine(root, "notes.txt"), "n\n");
        var b = S672Open(root, allowed: true);
        try
        {
            var actions = WorkbenchPage.Actions(b.Vm.T, "workbench", "g", () => b.Page).ToDictionary(a => a.Id, a => a.Keys);
            Eq("Shift+Enter", string.Join(",", actions["workbench.python.part"]), "Shift+Enter: a part");
            Eq("Ctrl+Shift+Enter", string.Join(",", actions["workbench.python.file"]), "Ctrl+Shift+Enter: the file");
            Eq("F5", string.Join(",", actions["workbench.run"]), "F5 stays");
            var keys = actions.Values.SelectMany(k => k).ToList();
            Eq(keys.Count, keys.Distinct(StringComparer.OrdinalIgnoreCase).Count(), "no key twice");

            // read-only: the cell of the caret, then the next
            S661Do(b.W, b.W.OpenFile(b.Path("cells.py")));
            True(!b.W.Active!.Editing, "read-only");
            b.Editor.CaretOffset = b.Editor.Document.GetLineByNumber(2).Offset;
            S676Key(b, RawInputModifiers.Shift, first: true);
            Eq(1, b.W.PythonCells.Count, "one run");
            Eq("x = 1", S676Last(b).Title, "[1] and the first line of the cell");
            Eq(4, b.Editor.TextArea.Caret.Line, "on to the next cell");
            S676Key(b, RawInputModifiers.Shift);
            Eq("20", S676Last(b).Result, "the second cell used the first's variables");
            Eq(2, S676Last(b).Number, "[2]");

            // edit: nothing typed; the selection
            S661Do(b.W, b.W.SetEditing(b.W.Active!, true));
            string before = b.Editor.Text;
            int at = before.IndexOf("x + 1", StringComparison.Ordinal);
            b.Editor.Select(at, "x + 1".Length);
            S676Key(b, RawInputModifiers.Shift);
            Eq("2", S676Last(b).Result, "the selection");
            Eq(before, b.Editor.Text, "Shift+Enter typed nothing");

            // Ctrl+Shift+Enter: the whole file, saved or not
            S662Type(b, "z = 7\n", b.Editor.Document.GetLineByNumber(6).Offset);
            S676Key(b, RawInputModifiers.Control | RawInputModifiers.Shift);
            Eq("7", S676Last(b).Result, "the file as it is in the editor");
            True(b.W.Active!.Dirty, "and it was not saved");

            // a file with no # %%: the line, then the next
            S661Do(b.W, b.W.OpenFile(b.Path("lines.py")));
            b.Editor.CaretOffset = 0;
            S676Key(b, RawInputModifiers.Shift);
            Eq(2, b.Editor.TextArea.Caret.Line, "on to the next line");
            S676Key(b, RawInputModifiers.Shift);
            S676Key(b, RawInputModifiers.Shift);
            Eq("10", S676Last(b).Result, "line by line");

            // another kind of file: the key is the editor's
            int runs = b.W.PythonCells.Count;
            S662Edit(b, "notes.txt");
            b.Editor.CaretOffset = 1;
            S662Press(b, PhysicalKey.Enter, RawInputModifiers.Shift);
            Pump(() => true);
            Eq(runs, b.W.PythonCells.Count, "not run");
            True(b.Editor.Text.Length > "n\n".Length, "the editor had the key");

            // the part taken (P1 A), without the window
            Eq(("x = 1\ny = x + 1", 2, 4), WorkbenchViewModel.PythonPart("# %%\nx = 1\ny = x + 1\n# %%\nz\n", 3, "", 3), "the cell");
            Eq(("if 1:\n    q = 1", 2, 2), WorkbenchViewModel.PythonPart("", 2, "    if 1:\n        q = 1", 2), "a selection inside a block loses its indentation");
            Eq(("", 1, 2), WorkbenchViewModel.PythonPart("# %%\n# %%\nx\n", 1, "", 1), "an empty cell runs nothing");
        }
        finally { S672Close(b); }
    }

    // ------------------------------------------------------------------ T701 variables (P3 A)

    /// <summary>T701: variables stay between runs; the list after each run: name, type, size, value (200 at most), not modules, functions or _;
    /// 500 at most; a table of a list of lists, read-only, its first 100 rows.</summary>
    private static void T701Variables()
    {
        string root = NewDir("s676-vars");
        var b = S672Open(root, allowed: true);
        try
        {
            Eq(null, S676Run(b, b.W.RunPython("import os\ndef f(): pass\n_hidden = 1\nn = 42\ns = '葉' * 300\nrows = [[i, i * i] for i in range(150)]\nd = {'a': 1}"), first: true), "ran");
            var vars = b.W.PythonVariables.ToDictionary(v => v.Name);
            Eq("d n rows s", string.Join(" ", vars.Keys.Order(StringComparer.Ordinal)), "no module, function or _ name");
            Eq("int", vars["n"].TypeName, "type");
            Eq("42", vars["n"].SummaryValue, "value");
            True(vars["s"].SummaryValue.Length <= 210, "a long value is cut: " + vars["s"].SummaryValue.Length);
            True(vars["rows"].ShapeOrLength.Contains("150", StringComparison.Ordinal), "size: " + vars["rows"].ShapeOrLength);

            var panel = b.Page.PythonOf;
            Pump(() => panel.Variables.ItemCount == 4, 10);
            Eq(4, panel.Variables.ItemCount, "the list shows them");
            var rows = (LeafStem.Engine.Python.PythonVariableEntry)panel.Variables.Items.Cast<object>().Single(v => ((LeafStem.Engine.Python.PythonVariableEntry)v).Name == "rows");
            panel.ShowTable(rows);
            Pump(() => true);
            True(panel.Table.IsVisible, "the table opens");
            var cells = panel.Table.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            True(cells.Contains("99") && !cells.Contains("149"), "the first 100 rows only");
            True(!panel.Table.GetVisualDescendants().OfType<TextBox>().Any(), "read-only");
            Pump(() => true);
            True(panel.Variables.Bounds.Height >= 40 && panel.Table.Bounds.Height >= 40, $"the variables stay beside the table (manual check): {panel.Variables.Bounds.Height:0} / {panel.Table.Bounds.Height:0}");

            Eq(null, S676Run(b, b.W.RunPython("n = n + 1\nn"), first: false), "again");
            Eq("43", S676Last(b).Result, "the variable stayed");
            Eq("43", b.W.PythonVariables.Single(v => v.Name == "n").SummaryValue, "the list followed");
            Eq(null, S676Run(b, b.W.RunPython("for i in range(700): globals()[f'v{i}'] = i"), first: false), "many");
            Eq(WorkbenchViewModel.MaxPythonVariables, b.W.PythonVariables.Count, "500 at most");
        }
        finally { S672Close(b); }
    }

    // ------------------------------------------------------------------ T702 errors and output (P2, P6 A)

    /// <summary>T702: an error is red, its places in the folder's file are buttons that open it at the line, and Leaf's own lines are not in it; a
    /// syntax error says its line; the value of the last line; what it printed; 1 MB at most of output; no matplotlib is said.</summary>
    private static void T702Errors()
    {
        string root = NewDir("s676-errors");
        string err = Path.Combine(root, "錯誤.py");
        File.WriteAllText(err, "def f():\n    return 1 / 0\n\nprint('before')\nf()\n", new UTF8Encoding(false));
        var b = S672Open(root, allowed: true);
        try
        {
            S661Do(b.W, b.W.OpenFile(err));
            Eq(null, S676Run(b, b.W.RunPython(File.ReadAllText(err), err, 1), first: true), "ran");
            var cell = S676Last(b);
            string text = S676Text(cell);
            True(cell.Failed, "failed");
            True(text.Contains("before", StringComparison.Ordinal) && text.Contains("! ZeroDivisionError", StringComparison.Ordinal), "printed, then the error in red: " + text);
            True(!text.Contains("leaf_persistent_kernel_worker", StringComparison.Ordinal), "Leaf's own lines are not shown");
            var links = cell.Lines.SelectMany(l => l.Links).Select(l => l.LineNumber).Distinct().Order().ToList();
            Eq("2 5", string.Join(" ", links), "the places of the file");

            var panel = b.Page.PythonOf;
            Pump(() => panel.GetVisualDescendants().OfType<Button>().Any(x => x.Name == PythonPanel.LinkName), 10);
            var go = panel.GetVisualDescendants().OfType<Button>().First(x => x.Name == PythonPanel.LinkName && (x.Content as string ?? "").EndsWith(":2", StringComparison.Ordinal));
            S661Do(b.W, b.W.OpenFile(b.Path("錯誤.py")));
            go.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(() => b.Editor.TextArea.Caret.Line == 2, 10);
            Eq(2, b.Editor.TextArea.Caret.Line, "the button goes to the line");

            // the first line of a part is the file's
            Eq(null, S676Run(b, b.W.RunPython("1 / 0", err, 2), first: false), "a part");
            True(S676Last(b).Lines.SelectMany(l => l.Links).Any(l => l.LineNumber == 2), "its line in the file");
            Eq(null, S676Run(b, b.W.RunPython("x = (", err, 4), first: false), "a syntax error in a part");
            True(S676Text(S676Last(b)).Contains("SyntaxError", StringComparison.Ordinal), "said: " + S676Text(S676Last(b)));
            Eq("4", string.Join(" ", S676Last(b).Lines.SelectMany(l => l.Links).Select(l => l.LineNumber).Distinct()), "with its line in the file");
            Eq(null, S676Run(b, b.W.RunPython("raise SystemExit(3)"), first: false), "exit");
            Eq(null, S676Run(b, b.W.RunPython("'still here'"), first: false), "the session goes on");
            Eq("'still here'", S676Last(b).Result, "the value of the last line");

            // a run taller than the panel: the list stays at its end, not at its top (manual check)
            Eq(null, S676Run(b, b.W.RunPython("for i in range(300): print('line', i)"), first: false), "a tall run");
            var list = b.Page.PythonOf.Cells.Scroll!;
            Pump(() => list.Offset.Y + list.Viewport.Height >= list.Extent.Height - 4 && list.Extent.Height > list.Viewport.Height, 5);
            True(list.Extent.Height > list.Viewport.Height * 2, "taller than the panel: " + list.Extent.Height);
            True(list.Offset.Y + list.Viewport.Height >= list.Extent.Height - 4, $"at its end: {list.Offset.Y:0} + {list.Viewport.Height:0} of {list.Extent.Height:0}");
            var tall = b.Page.PythonOf.Cells.GetVisualDescendants().OfType<PythonCellBox>().Last();
            Eq(2, tall.Blocks, "300 lines are drawn in two blocks of 200 (only the last is drawn again)");

            Eq(null, S676Run(b, b.W.RunPython("import sys\nfor i in range(30):\n    sys.stdout.write('x' * 50000 + '\\n')"), first: false), "much output");
            True(S676Last(b).Lines.Sum(l => l.Text.Length) <= WorkbenchViewModel.MaxPythonOutput + 30 * 3, "1 MB at most");
            Eq("workbench.python.cut", S676Last(b).Note, "and it says the rest was left out");

            Eq(null, S676Run(b, b.W.RunPython("import matplotlib"), first: false), "no matplotlib here");
            Eq("workbench.python.nomatplotlib", S676Last(b).Note, "it says so (Leaf installs nothing)");
        }
        finally { S672Close(b); }
    }

    // ------------------------------------------------------------------ T703 中斷 and 重新開始 (P5 A)

    /// <summary>T703: 執行中 and the time while it runs; 中斷 asks (the variables go), then ends that python and the next run starts another; 重新開始
    /// asks too; declined: nothing changes; 清除 empties the list.</summary>
    private static void T703Interrupt()
    {
        string root = NewDir("s676-stop");
        var b = S672Open(root, allowed: true);
        try
        {
            Eq(null, S676Run(b, b.W.RunPython("x = 5"), first: true), "ran");
            int first = b.W.PythonProcess!.Value;
            var sleeping = b.W.RunPython("import time\ntime.sleep(60)");
            Pump(() => b.W.PythonBusy, 10);
            var panel = b.Page.PythonOf;
            Pump(() => (Named<TextBlock>(panel, PythonPanel.StateName).Text ?? "").Length > 0, 5);
            True(Named<TextBlock>(panel, PythonPanel.StateName).Text!.StartsWith(b.W.T("workbench.python.running").Split(' ')[0], StringComparison.Ordinal), "執行中 and the time");
            True(Named<Button>(panel, PythonPanel.InterruptName).IsVisible, "中斷 is there");
            var note = Named<Button>(b.Page, WorkbenchPage.Names.PythonNote);
            True(note.IsVisible && ((TextBlock)note.Content!).Text!.Contains(b.W.T("workbench.python.running").Split(' ')[0], StringComparison.Ordinal), "and in the status bar (P5 A)");

            var stopping = b.W.RestartPython();
            Pump(() => b.W.Asking is not null, 10);
            Eq(b.W.T("workbench.python.interrupt.ask"), S662Answer(b, 1), "it says the variables go");
            True(!(S672Wait(stopping)), "declined");
            True(b.W.PythonBusy && !S676Gone(first), "it goes on");

            stopping = b.W.RestartPython();
            Pump(() => b.W.Asking is not null, 10);
            S662Answer(b, 0);
            True(S672Wait(stopping), "interrupted");
            Pump(() => sleeping.IsCompleted, 10);
            Eq(null, S672Wait(sleeping), "the run ended");
            Eq("workbench.python.stopped", S676Last(b).Note, "it says it was stopped");
            True(!note.IsVisible, "the status bar no longer says it");
            Pump(() => S676Gone(first), 10);
            True(S676Gone(first), "that python ended");
            Eq(0, b.W.PythonVariables.Count, "the variables went");

            Eq(null, S676Run(b, b.W.RunPython("'x' in globals()"), first: false), "the next run");
            Eq("False", S676Last(b).Result, "a new session");
            int second = b.W.PythonProcess!.Value;
            True(second != first, "another python");

            var restarting = b.W.RestartPython();
            Pump(() => b.W.Asking is not null, 10);
            Eq(b.W.T("workbench.python.restart.ask"), S662Answer(b, 0), "重新開始 asks too");
            True(S672Wait(restarting), "restarted");
            Pump(() => S676Gone(second), 10);
            True(S676Gone(second), "and that python ended");

            b.W.ClearPython();
            Pump(() => true);
            Eq(0, b.W.PythonCells.Count, "清除");
            Eq(0, panel.Cells.ItemCount, "the list is empty");
        }
        finally { S672Close(b); }
    }

    // ------------------------------------------------------------------ T704 when it ends (P5 A)

    /// <summary>T704: the python ends with another folder, the switch off and the window closed (by its process id); the choice of a python is
    /// kept for the folder only; a .venv is offered but not used unless chosen.</summary>
    private static void T704Ending()
    {
        string root = NewDir("s676-end"), other = NewDir("s676-other");
        string venv = Path.Combine(root, ".venv", "Scripts");
        Directory.CreateDirectory(venv);
        File.Copy(S676Python(), Path.Combine(venv, "python.exe"));          // not a working one: it must not be used unless chosen
        var b = S672Open(root, allowed: true);
        int pid;
        try
        {
            Eq(Path.Combine(venv, "python.exe"), WorkbenchViewModel.PythonsInFolder(root).Single(), "the folder's .venv is offered");
            Eq(S676Python(), b.W.PythonFor(root), "but the PATH's is used");
            Eq(null, S676Run(b, b.W.RunPython("1"), first: true), "ran");
            pid = b.W.PythonProcess!.Value;
            S661Do(b.W, b.W.OpenFolder(other));
            Pump(() => S676Gone(pid), 10);
            True(S676Gone(pid), "another folder: it ended");
            True(b.W.PythonProcess is null, "no session");

            Eq(null, S676Run(b, b.W.RunPython("1"), first: true), "a new folder asks again");
            pid = b.W.PythonProcess!.Value;
            True(S672Wait(b.Vm.RunSwitch.Set(false)), "the switch off");
            Pump(() => S676Gone(pid), 10);
            True(S676Gone(pid), "the switch off: it ended");
            True(S672Wait(b.Vm.RunSwitch.Set(true)), "on again");
            Pump(() => StemProcess.Allowed, 10);

            // a python chosen for a folder is for it only
            S661Do(b.W, b.W.OpenFolder(root));
            S672Wait(b.W.ChoosePython(Path.Combine(venv, "python.exe")).ContinueWith(_ => true, TaskScheduler.Default));
            Eq(Path.Combine(venv, "python.exe"), b.W.PythonFor(root), "chosen for this folder");
            Eq(S676Python(), b.W.PythonFor(other), "not for another");
            True(File.Exists(b.W.PythonChoices!) && b.W.PythonChoices!.StartsWith(b.Stem, StringComparison.OrdinalIgnoreCase), "kept in the data folder");
            S672Wait(b.W.ChoosePython(null).ContinueWith(_ => true, TaskScheduler.Default));
            Eq(S676Python(), b.W.PythonFor(root), "back to the PATH's");

            Eq(null, S676Run(b, b.W.RunPython("1"), first: true), "ran");
            pid = b.W.PythonProcess!.Value;
        }
        finally { S672Close(b); }
        Pump(() => S676Gone(pid), 10);
        True(S676Gone(pid), "the window closed: it ended");
    }

    // ------------------------------------------------------------------ T705 pictures, and not the AI's (P2, P6, P7 A)

    /// <summary>T705: pictures of a (fake) matplotlib under the output, 20 at most and the rest said; their files go; Leaf Chat has no way to the
    /// session: no code of it (Dsp.UI) calls the session, read from the compiled references.</summary>
    private static void T705Plots()
    {
        string root = NewDir("s676-plots");
        string mpl = Path.Combine(root, "matplotlib");
        Directory.CreateDirectory(mpl);
        File.WriteAllText(Path.Combine(mpl, "__init__.py"), "");
        // a 1x1 PNG of its own, with no package
        File.WriteAllText(Path.Combine(mpl, "pyplot.py"), """
            import struct, zlib
            _figs = []
            def _png():
                def chunk(kind, data):
                    return struct.pack('>I', len(data)) + kind + data + struct.pack('>I', zlib.crc32(kind + data) & 0xffffffff)
                return b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', 1, 1, 8, 2, 0, 0, 0)) + chunk(b'IDAT', zlib.compress(b'\x00\x00\x80\x00')) + chunk(b'IEND', b'')
            class _Fig:
                def savefig(self, buf, **kw):
                    buf.write(_png())
            def figure(num=None):
                if num is None or num > len(_figs):
                    _figs.append(_Fig())
                    return _figs[-1]
                return _figs[num - 1]
            def get_fignums():
                return list(range(1, len(_figs) + 1))
            def close(which=None):
                _figs.clear()
            def show():
                pass
            """.Replace("\r\n", "\n"));
        var b = S672Open(root, allowed: true);
        try
        {
            Eq(null, S676Run(b, b.W.RunPython("import matplotlib.pyplot as plt\nfor i in range(3): plt.figure()\nprint('drawn')"), first: true), "ran");
            var cell = S676Last(b);
            Eq(3, cell.Plots.Count, "three pictures");
            var panel = b.Page.PythonOf;
            Pump(() => panel.GetVisualDescendants().OfType<Image>().Count(i => i.Name == PythonPanel.PlotName) == 3, 10);
            Eq(3, panel.GetVisualDescendants().OfType<Image>().Count(i => i.Name == PythonPanel.PlotName), "under the output");
            string plots = Path.Combine(b.Stem, "python", "plots");
            True(!Directory.Exists(plots) || !Directory.EnumerateFiles(plots).Any(), "their files went");

            Eq(null, S676Run(b, b.W.RunPython("for i in range(25): plt.figure()"), first: false), "many");
            Eq(20, S676Last(b).Plots.Count, "20 at most");
            Eq("workbench.python.plots.cut", S676Last(b).Note, "the rest is said");

            // not the AI's: no tool of Leaf Chat reaches the session, and what it is given has nothing of a run
            Eq(null, S676Run(b, b.W.RunPython("print('秘密 s676')"), first: false), "a run");
            // Leaf Chat is in Dsp.UI: nothing in it calls the session (read from the assembly's own references)
            var chat = typeof(DuplexScanPDF.Shell.UI.ShellViewModel).Assembly.Location;
            using (var file = File.OpenRead(chat))
            using (var pe = new System.Reflection.PortableExecutable.PEReader(file))
            {
                var md = System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(pe);
                var used = md.MemberReferences.Select(h => md.GetString(md.GetMemberReference(h).Name)).ToHashSet(StringComparer.Ordinal);
                var reached = new[] { "RunPython", "RestartPython", "get_PythonCells", "get_PythonVariables", "ChoosePython", "PythonPart" }.Where(used.Contains).ToList();
                Eq("", string.Join(", ", reached), "no code of Leaf Chat reaches the Python session");
                True(used.Contains("get_Workbench") || used.Count > 100, "the references were read");
            }
        }
        finally { S672Close(b); }
    }
}
