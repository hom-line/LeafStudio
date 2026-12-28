// S6.74 (T3 A, T4 A): the tests run without PowerShell. dotnet and python are started by their full path, and each argument
// goes apart, so that no name of a folder, file or test is read as a command (Stem put them in a PowerShell line).
using System.Text;
using LeafStem.Core.Models;
using LeafStem.Engine.Terminal;

namespace LeafStem.Engine.Testing;

public sealed partial class LocalTestRunnerService
{
    /// <summary>The dotnet to use (a full path); null: the one on the PATH.</summary>
    public string? DotnetProgram { get; init; }
    /// <summary>The python to use (a full path); null: the active environment's, or the one on the PATH (as F5 runs a .py).</summary>
    public string? PythonProgram { get; init; }
    /// <summary>The open folder: a dotnet or python found on the PATH in it is not used (codex674 #2).</summary>
    public string? RefuseUnder { get; init; }
    /// <summary>For the test of whether python has pytest.</summary>
    internal TimeSpan AskLimit { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>Why a test was not run because its program was not found (the text is shown as it is).</summary>
    public const string NoDotnet = "找不到 dotnet：PATH 上沒有 dotnet.exe。", NoPython = "找不到 python：PATH 上沒有 python.exe。",
        NoRoot = "找不到這個 Python 測試的根資料夾，無法執行。";

    /// <summary>dotnet test of one project, maybe only some tests: the arguments after the program.</summary>
    public static IReadOnlyList<string> DotnetArguments(string csprojPath, IReadOnlyList<string>? filterTargets = null) =>
    [
        "test", csprojPath, "--no-restore",
        .. filterTargets is { Count: > 0 } ? (string[])["--filter", string.Join("|", filterTargets.Select(FilterOf))] : [],
        "--logger", "console;verbosity=normal"
    ];

    /// <summary>codex674 #3: that test only (not one whose name only begins the same), and its cases with arguments (NUnit names them so).</summary>
    public static string FilterOf(string fullyQualifiedName) =>
        "FullyQualifiedName=" + FilterValue(fullyQualifiedName) + "|FullyQualifiedName~" + FilterValue(fullyQualifiedName + "(");

    /// <summary>A value in a dotnet test filter: its own signs are written with \ before them.</summary>
    public static string FilterValue(string value)
    {
        var text = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (c is '\\' or '(' or ')' or '&' or '|' or '=' or '!' or '~') text.Append('\\');
            text.Append(c);
        }
        return text.ToString();
    }

    public static IReadOnlyList<string> PytestArguments(IEnumerable<string> nodeIdsOrPaths) =>
        ["-m", "pytest", .. nodeIdsOrPaths.Select(NotOption), "-v", "--tb=short"];

    public static IReadOnlyList<string> UnittestArguments(IEnumerable<string> dottedTargets) =>
        ["-m", "unittest", .. dottedTargets.Select(NotOption), "-v"];

    /// <summary>A name that begins with - is not taken as an option.</summary>
    private static string NotOption(string name) => name.StartsWith('-') ? "./" + name : name;

    /// <summary>The line that would do the same in PowerShell, to copy: every part in single quotes, so that nothing in it runs.</summary>
    public static string DisplayCommand(IReadOnlyList<string> program) =>
        "& " + string.Join(" ", program.Select(p => "'" + p.Replace("'", "''", StringComparison.Ordinal) + "'"));

    /// <summary>The batches to run, with their programs; tests that cannot run get the reason.</summary>
    internal async Task<(List<TestRunPlan> Plans, Dictionary<string, string> Reasons)> DirectPlansAsync(
        IReadOnlyList<DiscoveredTestCase> tests, bool wholeScope, CancellationToken cancellationToken)
    {
        var plans = new List<TestRunPlan>();
        var reasons = new Dictionary<string, string>(StringComparer.Ordinal);

        var dotnetTests = tests.Where(t => t.IsDotNet).ToList();
        string? dotnet = dotnetTests.Count == 0 ? null : DotnetProgram ?? LocalProcessRunnerService.FindProgram("dotnet", RefuseUnder);
        foreach (var group in dotnetTests.GroupBy(t => t.ProjectOrRootPath, StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(group.Key)) continue;          // no .csproj: the reason Stem gives
            var list = group.ToList();
            if (dotnet is null)
            {
                foreach (var t in list) reasons[t.Id] = NoDotnet;
                continue;
            }
            var targets = list.Select(t => t.FullyQualifiedName).Distinct(StringComparer.Ordinal).ToList();
            bool useFilter = !wholeScope && targets.Count <= 40;
            IReadOnlyList<string> program = [dotnet, .. DotnetArguments(group.Key, useFilter ? targets : null)];
            plans.Add(new TestRunPlan("dotnet", DisplayCommand(program), Path.GetDirectoryName(group.Key) ?? string.Empty, list, DotnetEnv, program));
        }

        var pythonTests = tests.Where(t => !t.IsDotNet).ToList();
        if (pythonTests.Count == 0) return (plans, reasons);
        var env = ActivePythonEnvironment;
        string? python = env is { IsValid: true } && File.Exists(env.PythonExecutablePath) ? env.PythonExecutablePath
            : PythonProgram ?? LocalProcessRunnerService.FindProgram("python", RefuseUnder);
        if (python is null)
        {
            foreach (var t in pythonTests) reasons[t.Id] = NoPython;
            return (plans, reasons);
        }
        foreach (var group in pythonTests.GroupBy(t => t.ProjectOrRootPath, StringComparer.OrdinalIgnoreCase))
        {
            var list = group.ToList();
            if (string.IsNullOrWhiteSpace(group.Key))          // codex674b #5: its root is not in the open folder
            {
                foreach (var t in list) reasons[t.Id] = NoRoot;
                continue;
            }
            bool pytest = IsPytestInstalled(env) || await HasPytestAsync(python, group.Key, cancellationToken).ConfigureAwait(false);
            // codex674 #19: a command line of Windows has room for about 32,000 letters: more names go in more batches
            if (pytest)
            {
                Func<DiscoveredTestCase, string> target = wholeScope ? t => SafeRelative(group.Key, t.FilePath).Replace('\\', '/') : BuildPytestNodeId;
                foreach (var part in Batches(list, target))
                {
                    IReadOnlyList<string> program = [python, .. PytestArguments(part.Select(target).Distinct(StringComparer.Ordinal))];          // codex674b #9: test_A is not test_a
                    plans.Add(new TestRunPlan("pytest", DisplayCommand(program), group.Key, part, PythonEnv, program));
                }
            }
            else
            {
                var runnable = list.Where(t => t.ClassName.Length > 0).ToList();
                if (runnable.Count == 0) continue;
                Func<DiscoveredTestCase, string> target = wholeScope ? ModuleOf : t => t.FullyQualifiedName;
                var parts = Batches(runnable, target);
                for (int i = 0; i < parts.Count; i++)
                {
                    IReadOnlyList<string> program = [python, .. UnittestArguments(parts[i].Select(target).Distinct(StringComparer.Ordinal))];
                    // the top-level functions go with the first batch (they are said to need pytest)
                    plans.Add(new TestRunPlan("unittest", DisplayCommand(program), group.Key, i == 0 ? [.. parts[i], .. list.Where(t => t.ClassName.Length == 0)] : parts[i], PythonEnv, program));
                }
            }
        }
        return (plans, reasons);
    }

    /// <summary>The tests in batches whose names together stay well under what a command line holds. codex674b #8: all the tests of one
    /// name (a module, a file) go in the same batch, so that it runs once.</summary>
    internal static List<List<DiscoveredTestCase>> Batches(IReadOnlyList<DiscoveredTestCase> tests, Func<DiscoveredTestCase, string> target, int most = 24_000)
    {
        var all = new List<List<DiscoveredTestCase>> { new() };
        int length = 0;
        foreach (var same in tests.GroupBy(target, StringComparer.Ordinal))
        {
            int one = same.Key.Length + 3;
            if (all[^1].Count > 0 && length + one > most) (all, length) = ([.. all, new()], 0);
            all[^1].AddRange(same);
            length += one;
        }
        return all;
    }

    /// <summary>Whether this python has pytest: asked of python itself. codex674 #17: not -I (it would not see pytest in the person's own
    /// site-packages); the folder it starts in is taken out of sys.path before anything is imported, so nothing of the project is loaded.</summary>
    private async Task<bool> HasPytestAsync(string python, string folder, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> program = [python, "-c", "import sys; sys.path[:] = [p for p in sys.path if p not in ('', '.')]; import importlib.util; sys.exit(0 if importlib.util.find_spec('pytest') else 3)"];
        var run = await _runner.RunCommandAsync(folder, DisplayCommand(program), cancellationToken, PythonEnv, AskLimit, program).ConfigureAwait(false);
        return run is { ExitCode: 0, WasCancelled: false, TimedOut: false };
    }

    /// <summary>
    /// Runs the tests and gives them back with their results (state, time, message, stack).
    /// <paramref name="onUpdate"/> is told of every change (first Running, then the result).
    /// </summary>
    /// <summary>S6.77 (Q3 A #5): the exit code of the last batch that ended with one other than 0 while none of its tests failed (the runner
    /// itself said something was wrong); null when there was none.</summary>
    public int? QuietExit { get; private set; }

    public async Task<IReadOnlyList<DiscoveredTestCase>> RunAsync(
        IReadOnlyList<DiscoveredTestCase> tests,
        bool wholeScope = false,
        Action<DiscoveredTestCase>? onUpdate = null,
        CancellationToken cancellationToken = default)
    {
        QuietExit = null;
        var current = new Dictionary<string, DiscoveredTestCase>(StringComparer.Ordinal);
        foreach (var t in tests) current[t.Id] = t;
        if (current.Count == 0) return Array.Empty<DiscoveredTestCase>();

        void Publish(DiscoveredTestCase updated)
        {
            current[updated.Id] = updated;
            onUpdate?.Invoke(updated);
        }

        _runCts?.Cancel();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _runCts = cts;
        try
        {
            foreach (var t in current.Values.ToList()) Publish(t with { Status = TestRunStatus.Running, ErrorMessage = string.Empty, StackTrace = string.Empty });

            var (plans, reasons) = await DirectPlansAsync(current.Values.ToList(), wholeScope, cts.Token).ConfigureAwait(false);
            var planned = new HashSet<string>(plans.SelectMany(p => p.Tests).Select(t => t.Id), StringComparer.Ordinal);
            foreach (var t in current.Values.Where(t => !planned.Contains(t.Id)).ToList())
            {
                Publish(t with
                {
                    Status = TestRunStatus.Skipped,
                    ErrorMessage = reasons.TryGetValue(t.Id, out string? why) ? why
                        : t.IsDotNet ? "找不到所屬 .csproj，無法執行。" : "頂層函式測試需要 pytest；目前環境未安裝，已降級為 unittest 而略過。"
                });
            }

            // codex674b #11: the batches of one project share its 30 minutes and its output; once it is over, its other batches do not start
            var deadline = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            var stopped = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var printed = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);          // codex674c #9: the output of the project so far
            foreach (var plan in plans)
            {
                if (cts.IsCancellationRequested) break;
                string project = plan.Tool == "dotnet" ? plan.Tests[0].ProjectOrRootPath : plan.WorkingDirectory;
                if (stopped.TryGetValue(project, out string? already))
                {
                    foreach (var t in plan.Tests) Publish(current[t.Id] with { Status = TestRunStatus.Failed, ErrorMessage = already });
                    continue;
                }
                var until = deadline.TryGetValue(project, out var end) ? end : deadline[project] = DateTime.UtcNow + TimeLimit;
                var left = until - DateTime.UtcNow;
                if (left <= TimeSpan.Zero)
                {
                    stopped[project] = $"超過時間上限（{TimeLimit:g}），已停止測試。";
                    foreach (var t in plan.Tests) Publish(current[t.Id] with { Status = TestRunStatus.Failed, ErrorMessage = stopped[project] });
                    continue;
                }

                var lines = new List<string>();
                long kept = printed.GetValueOrDefault(project);
                void OnLine(object? _, TerminalOutputLine line)
                {
                    lock (lines)
                    {
                        if (kept > MaxOutput) return;
                        lines.Add(line.Text);
                        if ((kept += line.Text.Length + 16) > MaxOutput) _runner.StopCurrentProcess();
                    }
                }

                _runner.OutputLineReceived += OnLine;
                TerminalRunResult run;
                try
                {
                    // codex674c #2: its folder is gone: not run (the runner would start in another folder)
                    if (!Directory.Exists(plan.WorkingDirectory))
                    {
                        foreach (var t in plan.Tests) Publish(current[t.Id] with { Status = TestRunStatus.Failed, ErrorMessage = NoRoot });
                        continue;
                    }
                    run = await _runner.RunCommandAsync(plan.WorkingDirectory, plan.Command, cts.Token, plan.Environment, left, plan.Program).ConfigureAwait(false);
                }
                finally
                {
                    _runner.OutputLineReceived -= OnLine;
                }

                string[] snapshot;
                lock (lines) snapshot = lines.ToArray();
                printed[project] = kept;
                string? cutOff = kept > MaxOutput ? "輸出太多，已停止測試。" : run.TimedOut ? $"超過時間上限（{TimeLimit:g}），已停止測試。" : null;
                if (cutOff is not null)          // what ran before that does not count either
                {
                    stopped[project] = cutOff;
                    foreach (var t in plan.Tests) Publish(current[t.Id] with { Status = TestRunStatus.Failed, ErrorMessage = cutOff });
                    continue;
                }
                if (run.WasCancelled || cts.IsCancellationRequested)
                {
                    foreach (var t in plan.Tests) Publish(current[t.Id] with { Status = TestRunStatus.NotRun });
                    break;
                }

                var applied = ApplyOutput(plan, snapshot, run.ExitCode, run.Elapsed);
                foreach (var updated in applied) Publish(updated);
                if (run.ExitCode != 0 && !applied.Any(t => t.Status == TestRunStatus.Failed)) QuietExit = run.ExitCode;
            }

            if (cts.IsCancellationRequested)
            {
                foreach (var t in current.Values.Where(t => t.Status == TestRunStatus.Running).ToList()) Publish(t with { Status = TestRunStatus.NotRun });
            }

            return tests.Select(t => current[t.Id]).ToList();
        }
        finally
        {
            if (ReferenceEquals(_runCts, cts)) _runCts = null;
            cts.Dispose();
        }
    }
}
