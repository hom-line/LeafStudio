using Avalonia.Threading;
using LeafStem.Engine.Processes;
using LeafStem.Engine.Terminal;

namespace LeafStem.UI.Workbench;

/// <summary>S6.72: a line of the 終端機, with the places in it that open a file at a line.</summary>
public sealed record TerminalLine(string Text, bool IsError, IReadOnlyList<TerminalFileLink> Links, bool Mine = false);

/// <summary>S6.72 (spec _handoff/S6_72_PHASE3_DEVTOOLS_SPEC_zh_TW.md, K1-K3, K9 A): the 終端機 under the files: one command at a time, its
/// output as it comes, 停止, a line sent to a program that reads, and the file places in the output. Only the person runs a command here
/// (the model never reaches it); nothing runs while 允許執行程式 is off.</summary>
public sealed partial class WorkbenchViewModel
{
    /// <summary>Lines kept in the panel; older ones go.</summary>
    public const int MaxTerminalLines = 5000;
    public const int MaxTerminalCommand = 4000;

    /// <summary>One command: its own runner and its own way to stop, so that a late 停止 can reach no other command.</summary>
    private sealed record OneRun(int Number, LocalProcessRunnerService Runner, CancellationTokenSource Cancel);

    private OneRun? _current;
    private readonly List<TerminalLine> _terminal = [];
    private int _run;          // a newer command: what the older one still says is not shown
    private int _era;          // 停止, another folder, the switch off: a command still waiting for an answer does not start
    private bool _starting;

    public IReadOnlyList<TerminalLine> Terminal => _terminal;

    /// <summary>Lines added since the start (more than are kept); the panel adds only what is new.</summary>
    public long TerminalAdded { get; private set; }

    /// <summary>A newer number: the lines were cleared.</summary>
    public int TerminalCleared { get; private set; }

    /// <summary>The panel is open (Ctrl+J).</summary>
    public bool TerminalOpen { get; private set; }

    public bool Running => _current is not null;

    /// <summary>"" while nothing ran; else the text of how the last one ended.</summary>
    public string RunState { get; private set; } = "";

    /// <summary>Whether programs may run (the shared switch; no switch: never).</summary>
    public bool RunAllowed => _services.Run?.Allowed == true;

    /// <summary>The terminal's lines or state changed.</summary>
    public event Action? TerminalChanged;

    /// <summary>For the tests: the time a command may run (else the runner's own).</summary>
    internal TimeSpan? RunLimit { get; set; }

    /// <summary>For the tests: no output is waiting to be shown.</summary>
    internal bool TerminalSettled => _incoming.IsEmpty && Volatile.Read(ref _posted) == 0;

    private void TerminalRaise() => TerminalChanged?.Invoke();

    /// <summary>The switch was turned on or off (here, in Leaf Chat or 設定). Off: at once, what runs and what is still starting ends
    /// (StemProcess ends the program too); later news of it being on again cannot undo that.</summary>
    private void OnRunChanged(bool on)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnRunChanged(on));
            return;
        }
        if (_ending.IsCancellationRequested) return;
        if (!on) EndRuns();
        TerminalRaise();
        if (!on) GitForget("workbench.git.off");          // S6.73: at once, before anything still asked comes back
        if (!on) StopTests();          // S6.74
        Raise(WorkbenchChange.Tests);          // codex674 #15: 測試 says it and shows its buttons
        LspForget();          // S6.75: off: the servers end at once; both: the built-in analysis again (Python's syntax only while on)
        if (on) LspSoon();
        GitSoon();          // S6.73: off: the Git pane says so; on: it is read
    }

    public void ShowTerminal(bool open)
    {
        if (TerminalOpen == open) return;
        TerminalOpen = open;
        Raise(WorkbenchChange.Terminal);
    }

    /// <summary>清除: also what was said before and is still waiting to be shown goes.</summary>
    public void ClearTerminal()
    {
        _terminal.Clear();
        TerminalCleared++;
        Volatile.Write(ref _clearedAt, Interlocked.Read(ref _said));
        Interlocked.Exchange(ref _dropped, 0);
        if (!Running) RunState = "";
        TerminalRaise();
    }

    private void Add(TerminalLine line)
    {
        _terminal.Add(line);
        TerminalAdded++;
        Trim();
    }

    private void Trim()
    {
        if (_terminal.Count > MaxTerminalLines) _terminal.RemoveRange(0, _terminal.Count - MaxTerminalLines);
    }

    /// <summary>Asks to turn 允許執行程式 on (the question explains it). True when it is on and was saved.</summary>
    public async Task<bool> AskToRun()
    {
        if (RunAllowed) return true;
        if (_services.Run is not { } run) return false;
        var (choice, _) = await Ask(() => T("workbench.run.ask"), ["workbench.run.allow", "workbench.ask.cancel"]);
        if (choice != 0 || _ending.IsCancellationRequested) return false;
        if (!await run.Set(true))
        {
            if (run.Allowed) await run.Set(false);          // not saved: it is not left on for a while
            Say(T("workbench.run.notsaved"));
            return false;
        }
        return run.Allowed;
    }

    /// <summary>Runs <paramref name="command"/> in the open folder (or the file's folder). A text key when it did not start.</summary>
    public async Task<string?> RunCommand(string command, string? folder = null)
    {
        command = command.Trim();
        if (command.Length == 0) return null;
        if (command.Length > MaxTerminalCommand) return "workbench.run.long";
        if (Running || _starting) return "workbench.run.busy";
        bool ofRoot = folder is null;
        folder ??= Root;
        if (folder is null) return "workbench.run.nofolder";
        _starting = true;          // until it runs or does not, nothing else starts
        int era = _era;
        try
        {
            string where = folder;
            if (!await Task.Run(() => Directory.Exists(where))) return "workbench.run.nofolder";          // a network folder can take long to answer
            if (!RunAllowed && !await AskToRun()) return "workbench.run.off";
            // while it asked: another folder, 停止, the switch turned off, the 工作台 closed
            if (era != _era || ofRoot && !string.Equals(Root, folder, StringComparison.OrdinalIgnoreCase) || _ending.IsCancellationRequested) return "workbench.run.changed";
            if (!RunAllowed) return "workbench.run.off";
        }
        finally { _starting = false; }

        ShowTerminal(true);
        int mine = ++_run;
        var one = _current = new OneRun(mine, NewRunner(mine, folder), new CancellationTokenSource());
        Add(new TerminalLine("> " + command, false, [], Mine: true));
        RunState = "workbench.run.running";
        TerminalRaise();
        string? said = null;
        try
        {
            var result = await Task.Run(() => one.Runner.RunCommandAsync(folder, command, one.Cancel.Token, null, RunLimit));
            if (mine == _run)
                RunState = result.TimedOut ? "workbench.run.timeout" : result.WasCancelled ? "workbench.run.stopped"
                    : result.ExitCode == 0 ? "workbench.run.done" : "workbench.run.failed|" + result.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (StemProcessException e)
        {
            said = e.Code == "off" ? "workbench.run.off" : "workbench.run.cannot";
            if (mine == _run)
            {
                Add(new TerminalLine(e.Message, true, []));
                RunState = said;
            }
        }
        catch (OperationCanceledException)
        {
            if (mine == _run) RunState = "workbench.run.stopped";
        }
        finally
        {
            if (ReferenceEquals(_current, one)) _current = null;
            Stop(one, dispose: true);          // its runner is not used again
            TerminalRaise();
            if (!_ending.IsCancellationRequested) GitSoon();          // S6.73: what was run may have been git
        }
        return said;
    }

    /// <summary>The command F5 runs for a file, or null: no way of running it that needs nothing from the network. The path is a literal
    /// for PowerShell ('...', with its quotes doubled), so nothing in a file's name is run.</summary>
    public static string? RunLine(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".py" or ".pyw" => "python " + Literal(path),
        // in the same PowerShell: powershell -File refuses some names Windows allows; the policy is for this one PowerShell only
        ".ps1" => "Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass -Force; & " + Literal(path),
        ".js" or ".mjs" or ".cjs" => "node " + Literal(path),
        _ => null,
    };

    /// <summary>A text PowerShell reads as itself: in '...' only the single quotes (and the curly ones PowerShell takes for them) mean something.</summary>
    public static string Literal(string text) =>
        "'" + System.Text.RegularExpressions.Regex.Replace(text, "['\u2018\u2019\u201A\u201B]", m => m.Value + m.Value) + "'";

    /// <summary>F5: runs the file shown (python, PowerShell, node). A text key when it did not start.</summary>
    public async Task<string?> RunActive()
    {
        if (Running || _starting) return "workbench.run.busy";
        if (Active is not { } tab) return "workbench.run.nofile";
        string path = tab.FullPath;
        if (RunLine(path) is not { } command) return "workbench.run.kind";
        _starting = true;
        int era = _era;
        bool there;
        try { there = await Task.Run(() => File.Exists(path)); }
        finally { _starting = false; }
        if (era != _era || _ending.IsCancellationRequested || !ReferenceEquals(Active, tab)) return "workbench.run.changed";          // another folder or file meanwhile
        if (!there) return "workbench.run.nofile";
        string folder = Root is { } root && WorkbenchFile.In(path, root) ? root : Path.GetDirectoryName(path)!;
        if (tab.Dirty)
        {
            ShowTerminal(true);
            Add(new TerminalLine(T("workbench.run.unsaved"), true, []));
            TerminalRaise();
        }
        return await RunCommand(command, folder);
    }

    /// <summary>A line for the program that is running (for one that reads, such as input()). False when nothing reads (yet).</summary>
    public async Task<bool> SendLine(string line)
    {
        if (_current is not { } one) return false;
        return await one.Runner.SendInputLineAsync(line);
    }

    public void StopRun()
    {
        _era++;
        if (_current is not { } one) return;
        _run++;
        _current = null;
        RunState = "workbench.run.stopped";
        Stop(one, dispose: false);
        TerminalRaise();
    }

    /// <summary>Waiting for a program to end can take seconds: it is done beside the interface, and only for this command.</summary>
    private static void Stop(OneRun one, bool dispose) => _ = Task.Run(() =>
    {
        try { one.Cancel.Cancel(); }
        catch (ObjectDisposedException) { }
        one.Runner.StopCurrentProcess();
        if (dispose)
        {
            one.Runner.Dispose();
            one.Cancel.Dispose();
        }
    });

    // ------------------------------------------------------------------ output: read beside the window, shown in batches

    /// <summary>Lines waiting for the interface; more are counted and left out, so that a program that writes fast cannot fill the memory.</summary>
    public const int MaxWaitingLines = 2000;
    /// <summary>A longer line is cut when shown.</summary>
    public const int MaxShownLine = 2000;
    /// <summary>Lines taken in one turn of the interface; the rest wait for the next turn.</summary>
    private const int LinesPerTurn = 500;
    private static readonly TimeSpan DrainPause = TimeSpan.FromMilliseconds(20);
    private readonly System.Collections.Concurrent.ConcurrentQueue<(int Run, long Said, TerminalLine Line)> _incoming = new();
    private int _waiting, _dropped, _posted;
    private long _said, _clearedAt;

    private LocalProcessRunnerService NewRunner(int run, string root)
    {
        var runner = new LocalProcessRunnerService();
        runner.OutputLineReceived += (_, line) => Arrived(run, root, line.Text, line.IsError);
        return runner;
    }

    /// <summary>On the runner's thread: the line, cut, with the places in it that are files on this computer (never a network place: looking
    /// at one would go on the network).</summary>
    private void Arrived(int run, string root, string text, bool isError)
    {
        long said = Interlocked.Increment(ref _said);
        if (Interlocked.Increment(ref _waiting) > MaxWaitingLines)
        {
            Interlocked.Decrement(ref _waiting);
            Interlocked.Increment(ref _dropped);
        }
        else
        {
            if (text.Length > MaxShownLine) text = text[..MaxShownLine] + " …";
            var links = TerminalLinkParser.ParseLinks(text, root).Where(l => l.LineNumber > 0 && Local(l.ResolvedPath) && File.Exists(l.ResolvedPath)).Take(3).ToList();
            _incoming.Enqueue((run, said, new TerminalLine(text, isError, links)));
        }
        if (Interlocked.Exchange(ref _posted, 1) == 0) DrainSoon();
    }

    /// <summary>A short pause before each batch: while a program writes fast, the interface is free in between.</summary>
    private void DrainSoon() =>
        _ = Task.Delay(DrainPause).ContinueWith(_ => Dispatcher.UIThread.Post(Drain, DispatcherPriority.Background), TaskScheduler.Default);

    internal static bool Local(string path)
    {
        if (path.Length < 3 || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)) return false;
        try { return new DriveInfo(path[..1]).DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Ram; }
        catch (ArgumentException) { return false; }
    }

    private void Drain()
    {
        Volatile.Write(ref _posted, 0);
        bool any = false;
        long cleared = Volatile.Read(ref _clearedAt);
        for (int taken = 0; taken < LinesPerTurn && _incoming.TryDequeue(out var item); taken++)
        {
            Interlocked.Decrement(ref _waiting);
            if (item.Run != _run || item.Said <= cleared || _ending.IsCancellationRequested) continue;          // an older command, or before 清除
            _terminal.Add(item.Line);
            TerminalAdded++;
            any = true;
        }
        Trim();
        if (!_incoming.IsEmpty && Interlocked.Exchange(ref _posted, 1) == 0) DrainSoon();
        if (Interlocked.Exchange(ref _dropped, 0) is > 0 and var dropped && !_ending.IsCancellationRequested)
        {
            Add(new TerminalLine(string.Format(System.Globalization.CultureInfo.InvariantCulture, T("workbench.run.dropped"), dropped), true, []));
            any = true;
        }
        if (any) TerminalRaise();
    }

    /// <summary>The folder changed or the 工作台 closes: what runs for it ends; a command waiting for an answer does not start.</summary>
    private void EndRuns()
    {
        StopRun();
        PythonEnd();          // S6.76: and the Python session
    }

    private void DisposeRunner()
    {
        _era++;
        _run++;
        if (_current is { } one) Stop(one, dispose: false);
        _current = null;
        PythonEnd();          // S6.76
    }
}
