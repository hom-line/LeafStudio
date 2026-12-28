using System.Text;
using Avalonia.Threading;
using LeafStem.Core.Models;
using LeafStem.Engine.Processes;
using LeafStem.Engine.Python;

namespace LeafStem.UI.Workbench;

/// <summary>S6.79: running a notebook's cells in its own Python, and 匯出成 .py.</summary>
public sealed partial class WorkbenchViewModel
{
    // ------------------------------------------------------------------ running
    /// <summary>A line that begins with % or ! is Jupyter's own (N4 A): such a cell is not run.</summary>
    public static bool HasMagic(string code) => code.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Any(l => l.TrimStart() is { Length: > 0 } t && (t[0] == '%' || t[0] == '!'));

    /// <summary>執行 (Shift+Enter, Ctrl+Enter): one cell in this notebook's own Python. The key of why it did not run, or null.</summary>
    public async Task<string?> RunCell(DocumentTab tab, NotebookCell cell)
    {
        if (Reading(tab) || Notebook(tab) is not { Model: { } model } state || !model.Cells.Contains(cell)) return null;
        if (cell.CellKind != NotebookCellKind.Code) return null;
        if (state.Busy) return "workbench.python.busy";
        return await RunOne(tab, state, cell);
    }

    private async Task<string?> RunOne(DocumentTab tab, NotebookState state, NotebookCell cell)
    {
        if (cell.Source.Trim().Length == 0) return null;
        if (Root is not { } root) return Told("workbench.run.nofolder");
        if (_services.DataFolder is not { } data) return Told("workbench.python.nodata");
        if (HasMagic(cell.Source))
        {
            state.Notes[cell] = "workbench.nb.magic";
            NotebookRaise(tab, cell);
            return "workbench.nb.magic";
        }
        int serial = state.Serial, era = _pyEra;
        var model = state.Model;
        state.Running = cell;          // nothing else of it starts while it asks
        NotebookRaise(tab, cell);
        string? exe;
        try
        {
            string? problem;
            (exe, problem) = await PythonReady(root, era);
            if (problem is not null || serial != state.Serial || !_nb.ContainsValue(state)
                || !ReferenceEquals(state.Model, model) || model?.Cells.Contains(cell) != true || cell.CellKind != NotebookCellKind.Code)          // codex679 #6, #14
            {
                if (ReferenceEquals(state.Running, cell) && serial == state.Serial) state.Running = null;
                NotebookRaise(tab, cell);
                return Told(problem ?? "workbench.run.changed");
            }
        }
        catch
        {
            if (ReferenceEquals(state.Running, cell) && serial == state.Serial) state.Running = null;
            throw;
        }

        string home = Path.Combine(data, "python");
        var kernel = state.Kernel ??= NewKernel(state, home);
        cell.Outputs.Clear();
        cell.ExecutionCount = null;
        state.Notes.Remove(cell);
        state.Sizes.Remove(cell);
        state.Incoming.Clear();
        Volatile.Write(ref state.Queued, 0);
        Volatile.Write(ref state.Overflow, 0);
        NotebookRaise(tab, cell);
        string id = "nb" + state.Serial + "-" + (state.Number + 1);
        state.CellId = id;
        state.Tab = tab;
        var env = PythonEnvironmentDiscoveryService.BuildEnvironmentFromExecutable(exe!, PythonEnvKind.SystemPython, null, "Leaf");
        try
        {
            var result = await Task.Run(() => kernel.ExecuteCodeAsync(cell.Source, id, env, root, false, _ending.Token));
            await NotebookDrained(state);
            if (serial != state.Serial || !ReferenceEquals(state.Running, cell)) return null;
            cell.ExecutionCount = ++state.Number;
            if (Volatile.Read(ref state.Overflow) != 0) AddNote(state, cell, "workbench.python.cut");
            if (!result.Succeeded && result.TracebackLines.Count > 0) TakeTraceback(state, cell, result);
            if (result.ExecuteResultText is { Length: > 0 } value)
                cell.Outputs.Add(new NotebookCellOutput { Kind = NotebookOutputKind.ExecuteResult, Text = Capped(state, cell, value), ExecutionCount = cell.ExecutionCount });
            foreach (var plot in result.Plots.Take(MaxNotebookPlots))
                if (plot.PngBase64.Length > 0) cell.Outputs.Add(new NotebookCellOutput { Kind = NotebookOutputKind.DisplayData, ImagePngBase64 = plot.PngBase64, Text = "<Figure>" });
            if (result.Plots.Count > MaxNotebookPlots || kernel.PlotsLeftOut > 0) AddNote(state, cell, "workbench.python.plots.cut");
            kernel.ForgetPlotFiles();
            if (result.ErrorName == "KernelStartError") AddNote(state, cell, "workbench.python.cannot");
            else if (result.ErrorName == "ModuleNotFoundError" && (result.ErrorValue ?? "").Contains("'matplotlib", StringComparison.Ordinal)) AddNote(state, cell, "workbench.python.nomatplotlib");
            return result.Succeeded ? null : "workbench.nb.failed";
        }
        catch (StemProcessException e)
        {
            AddNote(state, cell, e.Code == "off" ? "workbench.run.off" : "workbench.python.cannot");
            return "workbench.nb.failed";
        }
        catch (OperationCanceledException)
        {
            AddNote(state, cell, "workbench.python.stopped");
            return "workbench.nb.failed";
        }
        catch (Exception)          // ended under it or could not start: said, never thrown into the window
        {
            AddNote(state, cell, serial == state.Serial ? "workbench.python.ended" : "workbench.python.stopped");
            return "workbench.nb.failed";
        }
        finally
        {
            if (ReferenceEquals(state.Running, cell) && serial == state.Serial) state.Running = null;          // codex679 #15: not the next run's
            if (_nb.ContainsValue(state) && serial == state.Serial)
            {
                NotebookRaise(tab, cell);
                NotebookEdited(tab, soon: false);
            }
        }
    }

    private string Told(string key)
    {
        Say(T(key));
        return key;
    }

    private PersistentPythonKernelService NewKernel(NotebookState state, string home)
    {
        var kernel = new PersistentPythonKernelService(Path.Combine(home, "plots", "nb" + state.Serial.ToString(System.Globalization.CultureInfo.InvariantCulture)), home);
        kernel.StreamOutputReceived += (_, said) => NotebookSaid(state, said);
        return kernel;
    }

    /// <summary>The error's lines were said as stderr; in the file they are the cell's error (as Jupyter keeps it), shown once.</summary>
    /// <summary>codex679 #13: an error or a result is at most <see cref="MaxPythonOutput"/> characters too.</summary>
    private static string Capped(NotebookState state, NotebookCell cell, string text)
    {
        if (text.Length <= MaxPythonOutput) return text;
        AddNote(state, cell, "workbench.python.cut");
        return text[..MaxPythonOutput];
    }

    private static void TakeTraceback(NotebookState state, NotebookCell cell, KernelExecutionResult result)
    {
        string said = string.Join("\n", result.TracebackLines) + "\n";
        if (cell.Outputs.LastOrDefault() is { Kind: NotebookOutputKind.Stream, StreamName: "stderr" } last && last.Text.EndsWith(said, StringComparison.Ordinal))
        {
            last.Text = last.Text[..^said.Length];
            if (last.Text.Length == 0) cell.Outputs.Remove(last);
        }
        cell.Outputs.Add(new NotebookCellOutput
        {
            Kind = NotebookOutputKind.Error, ErrorName = Capped(state, cell, result.ErrorName ?? "Error"), ErrorValue = Capped(state, cell, result.ErrorValue ?? ""),
            Traceback = [.. Capped(state, cell, string.Join("\n", result.TracebackLines.Select(l => l.TrimEnd('\n')))).Split('\n')],
        });
    }

    /// <summary>On the Python's thread: what the run says, shown in batches.</summary>
    private void NotebookSaid(NotebookState state, KernelStreamEvent said)
    {
        if (state.Running is not { } cell || said.CellId != state.CellId) return;
        if (Interlocked.Add(ref state.Queued, said.Text.Length) > MaxPythonOutput + said.Text.Length)          // codex679 #12: no more than shown
        {
            Volatile.Write(ref state.Overflow, 1);
            return;
        }
        state.Incoming.Enqueue((cell, said.IsError ? "stderr" : "stdout", said.Text));
        if (Interlocked.Exchange(ref state.Posted, 1) == 0)
            _ = Task.Delay(DrainPause).ContinueWith(_ => Dispatcher.UIThread.Post(() => NotebookDrain(state), DispatcherPriority.Background), TaskScheduler.Default);
    }

    private void NotebookDrain(NotebookState state)
    {
        Volatile.Write(ref state.Posted, 0);
        var changed = NotebookTake(state, LinesPerTurn);
        if (!state.Incoming.IsEmpty && Interlocked.Exchange(ref state.Posted, 1) == 0)
            _ = Task.Delay(DrainPause).ContinueWith(_ => Dispatcher.UIThread.Post(() => NotebookDrain(state), DispatcherPriority.Background), TaskScheduler.Default);
        if (state.Tab is { } tab && _nb.ContainsValue(state))
            foreach (var cell in changed) NotebookRaise(tab, cell);
    }

    private async Task NotebookDrained(NotebookState state)
    {
        for (int i = 0; i < 100 && !(state.Incoming.IsEmpty && Volatile.Read(ref state.Posted) == 0); i++) await Task.Delay(10);
        NotebookTake(state, int.MaxValue);
    }

    /// <summary>codex679 #12: what is waiting, joined for each cell and stream before it is added (not one piece at a time).</summary>
    private static HashSet<NotebookCell> NotebookTake(NotebookState state, int most)
    {
        var changed = new HashSet<NotebookCell>();
        var joined = new StringBuilder();
        NotebookCell? cell = null;
        string stream = "";
        for (int taken = 0; taken < most && state.Incoming.TryDequeue(out var item); taken++)
        {
            Interlocked.Add(ref state.Queued, -item.Text.Length);
            if (cell is not null && (!ReferenceEquals(cell, item.Cell) || stream != item.Stream))
            {
                NotebookAppend(state, cell, stream, joined.ToString());
                joined.Clear();
            }
            (cell, stream) = (item.Cell, item.Stream);
            joined.Append(item.Text);
            changed.Add(item.Cell);
        }
        if (cell is not null) NotebookAppend(state, cell, stream, joined.ToString());
        return changed;
    }

    /// <summary>Text of a stream: added to the cell's last output of that stream; at most <see cref="MaxPythonOutput"/> characters (N3 A).</summary>
    private static void NotebookAppend(NotebookState state, NotebookCell cell, string stream, string text)
    {
        int size = state.Sizes.GetValueOrDefault(cell);
        if (size >= MaxPythonOutput) return;
        if (size + text.Length > MaxPythonOutput)
        {
            text = text[..(MaxPythonOutput - size)];
            AddNote(state, cell, "workbench.python.cut");
        }
        state.Sizes[cell] = size + text.Length;
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (cell.Outputs.LastOrDefault() is { Kind: NotebookOutputKind.Stream } last && last.StreamName == stream) last.Text += text;
        else cell.Outputs.Add(new NotebookCellOutput { Kind = NotebookOutputKind.Stream, StreamName = stream, Text = text });
    }

    /// <summary>全部執行: the code cells from the top, one after the other, until one fails (as Jupyter). Asked once for each open file (N5 A).</summary>
    public async Task<string?> RunAll(DocumentTab tab)
    {
        if (Notebook(tab) is not { Model: { } model } state) return null;
        if (state.Busy) return "workbench.python.busy";
        if (!state.AskedAll)
        {
            var (choice, _) = await Ask(() => Say("workbench.nb.runall.ask", tab.FileName), ["workbench.nb.runall", "workbench.ask.cancel"]);
            if (choice != 0) return "workbench.python.cancelled";
            state.AskedAll = true;
        }
        int serial = state.Serial;
        state.RunningAll = true;
        NotebookRaise(tab, null);
        try
        {
            foreach (var cell in model.Cells.Where(c => c.CellKind == NotebookCellKind.Code).ToList())
            {
                if (serial != state.Serial || !ReferenceEquals(state.Model, model)) return "workbench.run.changed";
                if (!model.Cells.Contains(cell) || cell.CellKind != NotebookCellKind.Code) continue;          // codex679 #14: deleted or made 說明 meanwhile
                if (await RunOne(tab, state, cell) is { } problem && problem != "workbench.nb.magic") return problem;          // a Jupyter-only cell is passed over
            }
            return null;
        }
        finally
        {
            if (serial == state.Serial) state.RunningAll = false;
            NotebookRaise(tab, null);
        }
    }

    /// <summary>中斷 and 重新開始: this notebook's Python ends (its variables go), after a card that says so; [n] begins at 1 again.</summary>
    public async Task<bool> RestartNotebook(DocumentTab tab)
    {
        if (Notebook(tab) is not { } state || state.Kernel is null && !state.Busy) return false;
        bool busy = state.Busy;
        var (choice, _) = await Ask(() => T(busy ? "workbench.python.interrupt.ask" : "workbench.python.restart.ask"),
            [busy ? "workbench.python.interrupt" : "workbench.python.restart", "workbench.ask.cancel"]);
        if (choice != 0) return false;
        EndNotebook(state);
        NotebookRaise(tab, null);
        Say(T("workbench.python.restarted"));
        return true;
    }

    /// <summary>For the tests: the process of a notebook's Python, or null.</summary>
    internal int? NotebookProcess(DocumentTab tab) => _nb.TryGetValue(tab, out var state) ? state.Kernel?.ActiveProcessId : null;

    // ------------------------------------------------------------------ 匯出成 .py
    /// <summary>The cells as one .py: # %% between them (Shift+Enter of S6.76 goes on with them), 說明 as # comments.</summary>
    public static string ToPython(NotebookDocument model)
    {
        var made = new StringBuilder();
        foreach (var cell in model.Cells)
        {
            if (made.Length > 0) made.Append('\n');
            if (cell.CellKind == NotebookCellKind.Code)
            {
                made.Append("# %%\n").Append(cell.Source.TrimEnd('\n')).Append('\n');
            }
            else
            {
                made.Append("# %% [markdown]\n");
                // codex679 #9: a lone \r ends a line for Python too: every line is a comment
                foreach (string line in cell.Source.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').TrimEnd('\n').Split('\n')) made.Append(line.Length == 0 ? "#" : "# " + line).Append('\n');
            }
        }
        return made.ToString();
    }

    /// <summary>A new file beside the notebook, never over one that is there. The key of what went wrong, or null.</summary>
    public async Task<string?> ExportPython(DocumentTab tab)
    {
        if (Notebook(tab)?.Model is not { } model) return null;
        if (Root is not { } root || _person is null) return Told(_person is null ? "workbench.edit.nodata" : "workbench.run.nofolder");
        if (!WorkbenchFile.In(tab.FullPath, root)) return Told("workbench.edit.alone");
        string folder = Path.GetDirectoryName(tab.FullPath)!, text = ToPython(model);
        await _writing.WaitAsync(_ending.Token);
        string made;
        try
        {
            made = await Task.Run(async () =>
            {
                for (int i = 0; ; i++)
                {
                    string name = Path.GetFileNameWithoutExtension(tab.FullPath) + (i == 0 ? "" : " (" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + ")") + ".py";
                    string path = Path.Combine(folder, name);
                    if (Path.Exists(path)) continue;
                    string full = LeafStem.Orchestrator.Workspace.HumanWorkspaceFileService.AssertInsideWorkspaceRoot(root, path);
                    try
                    {
                        await _person.SaveFileAsync(root, full, text, openedStamp: null).ConfigureAwait(false);
                        return full;
                    }
                    catch (LeafStem.Orchestrator.Workspace.FileChangedOutsideException) { }          // made meanwhile: the next name
                }
            });
        }
        catch (Exception e) when (Expected(e))
        {
            Say(Wrong(e));
            return "workbench.save.failed";
        }
        finally { _writing.Release(); }
        _ = RefreshTree();
        Say(Say("workbench.nb.exported", Path.GetFileName(made)));
        return null;
    }
}
