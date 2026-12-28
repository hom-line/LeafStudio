using System.Collections.Concurrent;
using System.Text;
using Avalonia.Threading;
using LeafStem.Core.Models;
using LeafStem.Engine.Processes;
using LeafStem.Engine.Python;
using LeafStem.Engine.Terminal;

namespace LeafStem.UI.Workbench;

/// <summary>S6.76: a line of what a run said, with the places in it that are files of the folder.</summary>
public sealed record PythonLine(string Text, bool IsError, IReadOnlyList<TerminalFileLink> Links);

/// <summary>S6.76: one run in the Python session: [n], its first lines, what it said, its value, its pictures.</summary>
public sealed class PythonCell(int number, string title)
{
    public int Number { get; } = number;
    public string Title { get; } = title;
    public List<PythonLine> Lines { get; } = [];
    public string? Result { get; internal set; }
    public List<byte[]> Plots { get; } = [];
    public bool Running { get; internal set; } = true;
    public bool Failed { get; internal set; }
    /// <summary>A text key: why it ended other than by itself (stopped, cut short), or "".</summary>
    public string Note { get; internal set; } = "";
    internal int Size;          // characters kept, at most MaxPythonOutput
    internal bool Cut;
    internal bool Open;          // the last line goes on with the next text of the same stream
    internal bool OpenError;
}

/// <summary>S6.76 (spec _handoff/S6_76_PYTHON_SPEC_zh_TW.md, P1-P7 A): one Python per folder that keeps its variables, run only by the
/// person (Shift+Enter, Ctrl+Shift+Enter), only while 允許執行程式 is on and after a card the first time for a folder. python -I with the
/// folder on sys.path. Ends with the folder, the switch and the window; 中斷 ends it and starts it again (the variables go). Nothing of it
/// reaches Leaf Chat.</summary>
public sealed partial class WorkbenchViewModel
{
    /// <summary>What one run may say (P6 A); more is left out.</summary>
    public const int MaxPythonOutput = 1 << 20;
    /// <summary>Runs kept in the panel.</summary>
    public const int MaxPythonCells = 200;
    /// <summary>Variables listed (P3 A); the worker sends at most as many.</summary>
    public const int MaxPythonVariables = 500;
    /// <summary>Pictures of one run shown (P6 A).</summary>
    public const int MaxPythonPlots = 20;

    private PersistentPythonKernelService? _kernel;
    private string? _kernelRoot;
    private PythonCell? _pyCell;
    private int _pyEra, _pyNumber;
    private bool _pyStarting;
    private readonly HashSet<string> _pyTrusted = new(StringComparer.Ordinal);
    private readonly List<PythonCell> _pyCells = [];
    private readonly ConcurrentQueue<(PythonCell Cell, string Text, bool IsError)> _pyIncoming = new();
    private int _pyPosted;

    public IReadOnlyList<PythonCell> PythonCells => _pyCells;
    public IReadOnlyList<PythonVariableEntry> PythonVariables { get; private set; } = [];
    public bool PythonBusy { get; private set; }
    /// <summary>When the run began (for 執行中 and the time), or null.</summary>
    public DateTimeOffset? PythonSince { get; private set; }
    /// <summary>The bottom panel shows 「Python」 (else 終端機).</summary>
    public bool PythonShown { get; private set; }
    /// <summary>A newer number: the cells were cleared.</summary>
    public int PythonCleared { get; private set; }
    public event Action? PythonChanged;
    /// <summary>A newer number: another python was chosen.</summary>
    public int PythonChoice { get; private set; }

    /// <summary>Where the choices of a Python are kept; null: no data folder, so no Python session.</summary>
    public string? PythonChoices => _services.DataFolder is { } data ? Path.Combine(data, "python-choices.json") : null;

    /// <summary>For the tests: the process of the session, or null.</summary>
    internal int? PythonProcess => _kernel?.ActiveProcessId;

    /// <summary>For the tests: what the run waits for (else the session's own).</summary>
    internal bool PythonSettled => _pyIncoming.IsEmpty && Volatile.Read(ref _pyPosted) == 0;

    private void PythonRaise() => PythonChanged?.Invoke();

    public void ShowPython(bool python)
    {
        if (PythonShown == python) return;
        PythonShown = python;
        PythonRaise();
    }

    public void ClearPython()
    {
        _pyCells.RemoveAll(c => !c.Running);
        PythonCleared++;
        PythonRaise();
    }

    /// <summary>The python for the folder: the one chosen for it (if it is still there), else the PATH's (none in the folder). Beside the window.</summary>
    internal string? PythonFor(string root)
    {
        if (TrustKey(root) is { } key && ReadChoices().TryGetValue(key, out string? chosen) && File.Exists(chosen)) return chosen;
        return LocalProcessRunnerService.FindProgram("python", root, discover: false);
    }

    /// <summary>S6.79: the python the person chose for the folder (its full path), or null (the PATH's).</summary>
    internal string? PythonChosen(string root) => TrustKey(root) is { } key && ReadChoices().TryGetValue(key, out string? chosen) ? Path.GetFullPath(chosen) : null;

    /// <summary>The python chosen for each folder (by its real path); only for that folder, never for the others.</summary>
    private Dictionary<string, string> ReadChoices()
    {
        var none = new Dictionary<string, string>(StringComparer.Ordinal);
        if (PythonChoices is not { } store || !File.Exists(store)) return none;
        try
        {
            if (new FileInfo(store).Length > 1 << 20) return none;
            var read = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(store));
            return read is null ? none : new Dictionary<string, string>(read, StringComparer.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return none; }
    }

    /// <summary>The python of a virtual environment in the folder (.venv, venv), offered but never used unless chosen (P4 A).</summary>
    public static IReadOnlyList<string> PythonsInFolder(string root) =>
        new[] { ".venv", "venv" }.Select(d => Path.Combine(root, d, "Scripts", "python.exe")).Where(File.Exists).ToList();

    /// <summary>The person chose a python for the folder (null: the PATH's again). The session ends: the next run uses it.</summary>
    public async Task ChoosePython(string? exe)
    {
        if (Root is not { } root || PythonChoices is not { } store) return;
        bool saved = await Task.Run(() =>
        {
            if (TrustKey(root) is not { } key) return false;
            var choices = ReadChoices();
            if (exe is null) choices.Remove(key);
            else choices[key] = Path.GetFullPath(exe);
            try
            {
                LeafStem.Core.Security.StemFiles.Write(Path.GetDirectoryName(store)!, store, System.Text.Json.JsonSerializer.Serialize(choices));
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        });
        if (!saved)
        {
            Say(T("workbench.python.notsaved"));
            return;
        }
        PythonChoice++;
        PythonEnd();
        PythonRaise();
        if (TrustKey(root) is { } key) _pyTrusted.Remove(key);          // the card names the python: asked again
        Say(exe is null ? T("workbench.python.path") : Say("workbench.python.chosen", exe));
    }

    // ------------------------------------------------------------------ S6.79: the Pythons of this computer
    /// <summary>For the tests: where the search looks (a made-up user folder), instead of the person's own.</summary>
    internal static PythonDiscoveryScanOptions? PythonScanForTests { get; set; }

    /// <summary>The Pythons found: conda's base and its environments, the registered ones, the folder's virtual environments. Found by
    /// looking at files and the registry only: no Python or conda is run for it.</summary>
    public IReadOnlyList<PythonEnvironmentInfo> PythonEnvironments => string.Equals(_pyFoundIn, Root, StringComparison.OrdinalIgnoreCase) ? _pyFound : [];
    private IReadOnlyList<PythonEnvironmentInfo> _pyFound = [];
    private string? _pyFoundIn;          // codex679 #19: the list of another folder is not offered here
    private int _pyFinding;

    public async Task FindPythons()
    {
        if (Root is not { } root)
        {
            (_pyFound, _pyFoundIn) = ([], null);
            return;
        }
        int mine = ++_pyFinding;
        var options = (PythonScanForTests ?? new PythonDiscoveryScanOptions()) with { WorkspaceRoot = root, AllowProcessVersionProbe = false, DeepRefreshWithCondaJson = false, CustomInterpreterPaths = null };
        IReadOnlyList<PythonEnvironmentInfo> found;
        try
        {
            found = await Task.Run(async () => (await new PythonEnvironmentDiscoveryService().DiscoverAsync(options, _ending.Token).ConfigureAwait(false)).Environments
                .Where(e => e.IsValid && File.Exists(e.PythonExecutablePath)).ToList());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException or System.Security.SecurityException) { return; }
        if (mine != _pyFinding || !string.Equals(Root, root, StringComparison.OrdinalIgnoreCase)) return;
        (_pyFound, _pyFoundIn) = (found, root);
        PythonRaise();
    }

    /// <summary>How a Python is named in the menu: Anaconda base（3.14）, Anaconda：teset（3.14）, 虛擬環境：.venv（3.12）, Python 3.12.</summary>
    public string PythonLabel(PythonEnvironmentInfo env)
    {
        string version = env.ShortVersion is { Length: > 0 } v ? v : "?";
        string brand = Brand(env.CondaExecutablePath ?? env.RootDirectory);
        return env.Kind switch
        {
            PythonEnvKind.CondaBase => string.Format(System.Globalization.CultureInfo.InvariantCulture, T("workbench.python.env.base"), brand, version),
            PythonEnvKind.CondaEnv => string.Format(System.Globalization.CultureInfo.InvariantCulture, T("workbench.python.env.conda"), brand, env.EnvName, version),
            PythonEnvKind.ProjectVenv or PythonEnvKind.PoetryVenv => string.Format(System.Globalization.CultureInfo.InvariantCulture, T("workbench.python.env.venv"),
                Root is { } root && WorkbenchFile.In(env.RootDirectory, root) ? Path.GetRelativePath(root, env.RootDirectory) : env.EnvName, version),
            _ => string.Format(System.Globalization.CultureInfo.InvariantCulture, T("workbench.python.env.system"), version),
        };
    }

    private static string Brand(string path) =>
        path.Contains("miniforge", StringComparison.OrdinalIgnoreCase) ? "Miniforge" : path.Contains("mamba", StringComparison.OrdinalIgnoreCase) ? "Mambaforge"
        : path.Contains("miniconda", StringComparison.OrdinalIgnoreCase) ? "Miniconda" : path.Contains("anaconda", StringComparison.OrdinalIgnoreCase) ? "Anaconda" : "conda";

    /// <summary>The name shown for the folder's python ("" none found).</summary>
    public async Task<string> PythonName() => Root is { } root ? await Task.Run(() => PythonFor(root) ?? "") : "";

    /// <summary>Shift+Enter, Ctrl+Shift+Enter: runs the code in the folder's Python session. A text key when it did not run.</summary>
    public async Task<string?> RunPython(string code, string? file = null, int firstLine = 1)
    {
        if (code.Trim().Length == 0) return "workbench.python.empty";
        if (PythonBusy || _pyStarting) return "workbench.python.busy";
        if (Root is not { } root) return "workbench.run.nofolder";
        if (_services.DataFolder is not { } data) return "workbench.python.nodata";
        _pyStarting = true;          // until it runs or does not, nothing else starts
        int era = _pyEra;
        string? exe;
        try
        {
            string? problem;
            (exe, problem) = await PythonReady(root, era);
            if (problem is not null) return problem;
        }
        finally { _pyStarting = false; }

        if (_kernel is null || !string.Equals(_kernelRoot, root, StringComparison.OrdinalIgnoreCase))
        {
            PythonEnd(notebooks: false);          // codex679 #8: the notebooks' Pythons are their own
            era = _pyEra;
            string home = Path.Combine(data, "python");
            _kernel = new PersistentPythonKernelService(Path.Combine(home, "plots"), home);
            _kernelRoot = root;
            _kernel.StreamOutputReceived += (_, said) => PythonSaid(said);
        }
        var kernel = _kernel;
        var cell = new PythonCell(++_pyNumber, Title(code));
        _pyCells.Add(cell);
        if (_pyCells.Count > MaxPythonCells) _pyCells.RemoveRange(0, _pyCells.Count - MaxPythonCells);
        _pyCell = cell;
        PythonBusy = true;
        PythonSince = DateTimeOffset.Now;
        ShowTerminal(true);
        ShowPython(true);
        PythonRaise();
        var env = PythonEnvironmentDiscoveryService.BuildEnvironmentFromExecutable(exe!, PythonEnvKind.SystemPython, null, "Leaf");
        try
        {
            var result = await Task.Run(() => kernel.ExecuteCodeAsync(code, "cell" + cell.Number, env, root, true, _ending.Token, file, firstLine));
            await PythonDrained(cell);
            if (era != _pyEra) return null;
            cell.Failed = !result.Succeeded;
            if (result.ExecuteResultText is { Length: > 0 } value) cell.Result = value;
            foreach (var plot in result.Plots.Take(MaxPythonPlots))
            {
                try { if (plot.PngBase64.Length > 0) cell.Plots.Add(Convert.FromBase64String(plot.PngBase64)); }
                catch (FormatException) { }
            }
            if (result.Plots.Count > MaxPythonPlots || kernel.PlotsLeftOut > 0) AddNote(cell, "workbench.python.plots.cut");
            kernel.ForgetPlotFiles();
            if (result.VariableSnapshot is { } snapshot) PythonVariables = snapshot.Variables.Take(MaxPythonVariables).ToList();
            if (result.ErrorName == "KernelStartError") cell.Note = "workbench.python.cannot";
            else if (result.ErrorName == "ModuleNotFoundError" && (result.ErrorValue ?? "").Contains("'matplotlib", StringComparison.Ordinal))
                cell.Note = "workbench.python.nomatplotlib";          // Leaf installs nothing
            Links(cell, root);
        }
        catch (StemProcessException e)
        {
            cell.Failed = true;
            cell.Note = e.Code == "off" ? "workbench.run.off" : "workbench.python.cannot";
        }
        catch (OperationCanceledException)
        {
            cell.Note = "workbench.python.stopped";
        }
        catch (Exception)          // ended under it (disposed, its pipe closed) or could not start: said, never thrown into the window
        {
            cell.Failed = true;
            cell.Note = era == _pyEra ? "workbench.python.ended" : "workbench.python.stopped";
        }
        finally
        {
            cell.Running = false;
            if (ReferenceEquals(_pyCell, cell)) _pyCell = null;
            if (era == _pyEra)
            {
                PythonBusy = false;
                PythonSince = null;
            }
            PythonRaise();
        }
        return null;
    }

    /// <summary>S6.79: what a run in the folder's Python needs, for the panel and the notebooks: the switch, a python, the card the first time
    /// for the folder. The python, or the key of why it does not run.</summary>
    private async Task<(string? Exe, string? Problem)> PythonReady(string root, int era)
    {
        if (!RunAllowed && !await AskToRun()) return (null, "workbench.run.off");
        var (exe, key) = await Task.Run(() => (PythonFor(root), TrustKey(root)));
        if (exe is null) return (null, "workbench.python.none");
        if (key is null) return (null, "workbench.python.cannot");
        if (!_pyTrusted.Contains(key))
        {
            var (choice, _) = await Ask(() => Say("workbench.python.first", exe), ["workbench.python.run", "workbench.ask.cancel"]);
            if (choice != 0) return (null, "workbench.python.cancelled");
            _pyTrusted.Add(key);
        }
        // while it asked: another folder, the switch turned off, the 工作台 closed
        if (era != _pyEra || !string.Equals(Root, root, StringComparison.OrdinalIgnoreCase) || _ending.IsCancellationRequested) return (null, "workbench.run.changed");
        if (!RunAllowed) return (null, "workbench.run.off");
        return (exe, null);
    }

    /// <summary>The first line of the code, for [n] (what was run is in the file).</summary>
    private static string Title(string code)
    {
        string first = code.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        return first.Length > 120 ? first[..120] + " …" : first;
    }

    /// <summary>On the session's thread: what the run says, to be shown in batches.</summary>
    private void PythonSaid(KernelStreamEvent said)
    {
        if (_pyCell is not { } cell || said.CellId != "cell" + cell.Number) return;          // an older run
        _pyIncoming.Enqueue((cell, said.Text, said.IsError));
        if (Interlocked.Exchange(ref _pyPosted, 1) == 0)
            _ = Task.Delay(DrainPause).ContinueWith(_ => Dispatcher.UIThread.Post(PythonDrain, DispatcherPriority.Background), TaskScheduler.Default);
    }

    private void PythonDrain()
    {
        Volatile.Write(ref _pyPosted, 0);
        bool any = false;
        for (int taken = 0; taken < LinesPerTurn && _pyIncoming.TryDequeue(out var item); taken++)
        {
            Append(item.Cell, item.Text, item.IsError);
            any = true;
        }
        if (!_pyIncoming.IsEmpty && Interlocked.Exchange(ref _pyPosted, 1) == 0)
            _ = Task.Delay(DrainPause).ContinueWith(_ => Dispatcher.UIThread.Post(PythonDrain, DispatcherPriority.Background), TaskScheduler.Default);
        if (any) PythonRaise();
    }

    /// <summary>Waits until what the run said is in its cell (the answer can come before the last of it is shown).</summary>
    private async Task PythonDrained(PythonCell cell)
    {
        for (int i = 0; i < 100 && !PythonSettled; i++) await Task.Delay(10);
        while (_pyIncoming.TryDequeue(out var item)) Append(item.Cell, item.Text, item.IsError);
    }

    private static void Append(PythonCell cell, string text, bool isError)
    {
        if (cell.Cut) return;
        if (cell.Size + text.Length > MaxPythonOutput)
        {
            text = text[..Math.Max(0, MaxPythonOutput - cell.Size)];
            cell.Cut = true;
        }
        cell.Size += text.Length;
        var parts = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i].Length > MaxShownLine ? parts[i][..MaxShownLine] + " …" : parts[i];
            bool last = i == parts.Length - 1;
            if (i == 0 && cell.Open && cell.OpenError == isError && cell.Lines.Count > 0)
            {
                var was = cell.Lines[^1];
                string joined = was.Text + part;
                cell.Lines[^1] = was with { Text = joined.Length > MaxShownLine ? joined[..MaxShownLine] + " …" : joined };
            }
            else if (!(last && part.Length == 0)) cell.Lines.Add(new PythonLine(part, isError, []));
            if (last) (cell.Open, cell.OpenError) = (part.Length > 0, isError);
        }
        if (cell.Cut) AddNote(cell, "workbench.python.cut");
    }

    /// <summary>S6.77 (Q3 A #8): the output and the charts may both be cut: each note is kept (keys separated by a space).</summary>
    internal static void AddNote(PythonCell cell, string key)
    {
        if (cell.Note.Length == 0) cell.Note = key;
        else if (!cell.Note.Split(' ').Contains(key)) cell.Note += " " + key;
    }

    /// <summary>The places in the errors that are files of the folder (so a click opens it at the line).</summary>
    private static void Links(PythonCell cell, string root)
    {
        for (int i = 0; i < cell.Lines.Count; i++)
        {
            var line = cell.Lines[i];
            if (!line.IsError || !line.Text.Contains("File \"", StringComparison.Ordinal)) continue;
            var links = TerminalLinkParser.ParseLinks(line.Text, root)
                .Where(l => l.LineNumber > 0 && Local(l.ResolvedPath) && File.Exists(l.ResolvedPath) && Really(l.ResolvedPath, root)).Take(3).ToList();
            if (links.Count > 0) cell.Lines[i] = line with { Links = links };
        }
    }

    /// <summary>中斷 and 重新開始: the session ends (the variables go), after a card that says so. The next run starts a new one.</summary>
    public async Task<bool> RestartPython()
    {
        if (_kernel is null) return false;
        var (choice, _) = await Ask(() => T(PythonBusy ? "workbench.python.interrupt.ask" : "workbench.python.restart.ask"),
            [PythonBusy ? "workbench.python.interrupt" : "workbench.python.restart", "workbench.ask.cancel"]);
        if (choice != 0) return false;
        PythonEnd(notebooks: false);
        Say(T("workbench.python.restarted"));
        return true;
    }

    /// <summary>Another folder, the switch off, the window closed, another python: the session ends (its process too).</summary>
    private void PythonEnd(bool notebooks = true)
    {
        _pyEra++;
        var kernel = _kernel;
        _kernel = null;
        _kernelRoot = null;
        if (_pyCell is { } cell)
        {
            cell.Note = "workbench.python.stopped";
            cell.Running = false;
        }
        _pyCell = null;
        bool was = PythonBusy || PythonVariables.Count > 0;
        PythonBusy = false;
        PythonSince = null;
        PythonVariables = [];
        if (kernel is not null) _ = Task.Run(kernel.Dispose);          // waiting for it to end can take a second
        if (notebooks) NotebooksEnd();          // S6.79: and the notebooks' (another folder, the switch, another python, the window)
        if (was || kernel is not null) PythonRaise();
    }

    // ------------------------------------------------------------------ what Shift+Enter takes

    /// <summary>The code Shift+Enter runs (P1 A): the selection; else the # %% cell of the caret; else its line. The first line (1-based) of it
    /// and the line to go to after it.</summary>
    public static (string Code, int FirstLine, int NextLine) PythonPart(string text, int caretLine, string selected, int selectedLine)
    {
        if (selected.Trim().Length > 0) return (Dedent(selected), selectedLine, caretLine);
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        caretLine = Math.Clamp(caretLine, 1, lines.Length);
        static bool Mark(string l) => System.Text.RegularExpressions.Regex.IsMatch(l, @"^\s*#\s*%%");
        if (lines.Any(Mark))
        {
            int start = caretLine;
            while (start > 1 && !Mark(lines[start - 1])) start--;
            int end = caretLine;
            while (end < lines.Length && !Mark(lines[end])) end++;          // lines[end] is the line after `end` (1-based)
            if (Mark(lines[start - 1])) start++;          // the mark itself is not run
            if (start > end) return ("", caretLine, Math.Min(lines.Length, caretLine + 1));
            return (string.Join("\n", lines[(start - 1)..end]), start, Math.Min(lines.Length, end + 1));
        }
        return (Dedent(lines[caretLine - 1]), caretLine, Math.Min(lines.Length, caretLine + 1));
    }

    /// <summary>A part chosen inside a block: its common indentation goes.</summary>
    private static string Dedent(string code)
    {
        var lines = code.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        int common = lines.Where(l => l.Trim().Length > 0).Select(l => l.Length - l.TrimStart(' ', '\t').Length).DefaultIfEmpty(0).Min();
        if (common == 0) return string.Join("\n", lines);
        var made = new StringBuilder();
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0) made.Append('\n');
            made.Append(lines[i].Length >= common ? lines[i][common..] : lines[i].TrimStart(' ', '\t'));
        }
        return made.ToString();
    }
}
