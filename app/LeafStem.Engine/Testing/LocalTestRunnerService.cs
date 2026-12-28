// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LeafStem.Core.Models;
using LeafStem.Engine.Processes;
using LeafStem.Engine.Python;
using LeafStem.Engine.Terminal;

namespace LeafStem.Engine.Testing;

/// <summary>由輸出解析出的單筆測試結果。</summary>
public sealed record ParsedTestResult(string Name, TestRunStatus Status, double DurationMs, string ErrorMessage, string StackTrace);

/// <summary>一個可獨立執行的測試批次（同一 csproj 或同一 Python 根目錄）。</summary>
public sealed record TestRunPlan(
    string Tool,
    string Command,
    string WorkingDirectory,
    IReadOnlyList<DiscoveredTestCase> Tests,
    IReadOnlyDictionary<string, string>? Environment = null, IReadOnlyList<string>? Program = null);

/// <summary>
/// v5.4.0-A 隔離測試執行器：複用 <see cref="LocalProcessRunnerService"/>（完整子程序樹清理、可取消）
/// 與 <see cref="PythonEnvironmentActivator"/>（作用中 Python 環境），並解析 dotnet test / pytest / unittest 結果。
/// 每個實例擁有獨立的 process runner，不與終端機面板互相干擾。
/// </summary>
public sealed partial class LocalTestRunnerService : IDisposable
{
    private readonly LocalProcessRunnerService _runner;
    private readonly bool _ownsRunner;
    private CancellationTokenSource? _runCts;

    public LocalTestRunnerService(LocalProcessRunnerService? runner = null)
    {
        _ownsRunner = runner is null;
        _runner = runner ?? new LocalProcessRunnerService();
    }

    public PythonEnvironmentInfo? ActivePythonEnvironment
    {
        get => _runner.ActivePythonEnvironment;
        set => _runner.ActivePythonEnvironment = value;
    }

    public bool IsRunning => _runCts is not null;

    /// <summary>S6.60 (F2 A): for the tests of one project together.</summary>
    public TimeSpan TimeLimit { get; init; } = TimeSpan.FromMinutes(30);

    // ===================================== Commands ==========================================

    /// <summary>Characters kept of one project's output.</summary>
    internal long MaxOutput { get; init; } = StemProcess.MaxOutput;

    private static readonly Dictionary<string, string> DotnetEnv = new()
    {
        ["DOTNET_CLI_UI_LANGUAGE"] = "en",
        ["VSLANG"] = "1033",
        ["PreferredUILang"] = "en-US",
        ["DOTNET_NOLOGO"] = "1",
        ["DOTNET_CLI_FORCE_UTF8_ENCODING"] = "1"          // S6.74: the output is read as UTF-8
    };

    private static readonly Dictionary<string, string> PythonEnv = new()
    {
        ["PYTHONDONTWRITEBYTECODE"] = "1",
        ["PYTEST_ADDOPTS"] = "-p no:cacheprovider"
    };

    /// <summary>組裝 <c>dotnet test</c> 指令；<paramref name="filterTargets"/> 為空表示整個專案。</summary>
    public static string BuildDotnetTestCommand(string csprojPath, IReadOnlyList<string>? filterTargets = null)
    {
        var sb = new StringBuilder();
        sb.Append("dotnet test \"").Append(csprojPath).Append("\" --no-restore");
        if (filterTargets is { Count: > 0 })
        {
            string filter = string.Join("|", filterTargets.Select(t => "FullyQualifiedName~" + t));
            sb.Append(" --filter \"").Append(filter).Append('"');
        }

        sb.Append(" --logger \"console;verbosity=normal\"");
        return sb.ToString();
    }

    public static string BuildPytestCommand(IEnumerable<string> nodeIdsOrPaths, string pythonInvocation = "python")
        => $"{pythonInvocation} -m pytest {string.Join(" ", nodeIdsOrPaths.Select(n => "\"" + n + "\""))} -v --tb=short";

    public static string BuildUnittestCommand(IEnumerable<string> dottedTargets, string pythonInvocation = "python")
        => $"{pythonInvocation} -m unittest {string.Join(" ", dottedTargets)} -v";

    /// <summary>pytest 節點 ID：相對根目錄的 <c>file.py::Class::func</c>（斜線統一為 /）。</summary>
    public static string BuildPytestNodeId(DiscoveredTestCase t)
    {
        string rel = SafeRelative(t.ProjectOrRootPath, t.FilePath).Replace('\\', '/');
        return t.ClassName.Length > 0 ? $"{rel}::{t.ClassName}::{t.MethodName}" : $"{rel}::{t.MethodName}";
    }

    /// <summary>供「複製 CLI 過濾指令」使用的單一測試完整指令。</summary>
    public static string BuildSingleTestCommand(DiscoveredTestCase t, bool pytestAvailable)
    {
        if (t.IsDotNet)
        {
            return BuildDotnetTestCommand(
                string.IsNullOrWhiteSpace(t.ProjectOrRootPath) ? t.FilePath : t.ProjectOrRootPath,
                new[] { t.FullyQualifiedName });
        }

        return pytestAvailable || t.ClassName.Length == 0
            ? BuildPytestCommand(new[] { BuildPytestNodeId(t) })
            : BuildUnittestCommand(new[] { t.FullyQualifiedName });
    }

    /// <summary>目前作用中 Python 環境是否已安裝 pytest（透過 site-packages 唯讀掃描）。</summary>
    public static bool IsPytestInstalled(PythonEnvironmentInfo? env)
    {
        if (env is null || !env.IsValid) return false;
        try
        {
            return PythonSitePackagesReader.ReadInstalledPackages(env)
                .Any(p => string.Equals(p.Name, "pytest", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    private static string PythonInvocation(PythonEnvironmentInfo? env)
    {
        if (env is not null && env.IsValid && !string.IsNullOrWhiteSpace(env.PythonExecutablePath) && File.Exists(env.PythonExecutablePath))
        {
            return $"& \"{env.PythonExecutablePath}\"";
        }

        return "python";
    }

    /// <summary>把要執行的測試依 csproj／Python 根目錄分批，並組成各批指令。</summary>
    public static IReadOnlyList<TestRunPlan> BuildPlans(
        IReadOnlyList<DiscoveredTestCase> tests,
        bool wholeScope,
        PythonEnvironmentInfo? env)
    {
        var plans = new List<TestRunPlan>();

        foreach (var group in tests.Where(t => t.IsDotNet).GroupBy(t => t.ProjectOrRootPath, StringComparer.OrdinalIgnoreCase))
        {
            string proj = group.Key;
            if (string.IsNullOrWhiteSpace(proj)) continue;
            var list = group.ToList();
            var targets = list.Select(t => t.FullyQualifiedName).Distinct(StringComparer.Ordinal).ToList();
            bool useFilter = !wholeScope && targets.Count <= 40;
            plans.Add(new TestRunPlan(
                "dotnet",
                BuildDotnetTestCommand(proj, useFilter ? targets : null),
                Path.GetDirectoryName(proj) ?? string.Empty,
                list,
                DotnetEnv));
        }

        bool pytest = IsPytestInstalled(env);
        string py = PythonInvocation(env);
        foreach (var group in tests.Where(t => !t.IsDotNet).GroupBy(t => t.ProjectOrRootPath, StringComparer.OrdinalIgnoreCase))
        {
            var list = group.ToList();
            if (pytest)
            {
                var args = wholeScope
                    ? list.Select(t => SafeRelative(group.Key, t.FilePath).Replace('\\', '/')).Distinct(StringComparer.OrdinalIgnoreCase)
                    : list.Select(BuildPytestNodeId).Distinct(StringComparer.Ordinal);
                plans.Add(new TestRunPlan("pytest", BuildPytestCommand(args, py), group.Key, list, PythonEnv));
            }
            else
            {
                var runnable = list.Where(t => t.ClassName.Length > 0).ToList();
                if (runnable.Count == 0) continue;
                var args = wholeScope
                    ? runnable.Select(t => ModuleOf(t)).Distinct(StringComparer.Ordinal)
                    : runnable.Select(t => t.FullyQualifiedName).Distinct(StringComparer.Ordinal);
                plans.Add(new TestRunPlan("unittest", BuildUnittestCommand(args, py), group.Key, list, PythonEnv));
            }
        }

        return plans;
    }

    private static string ModuleOf(DiscoveredTestCase t)
        => LocalTestDiscoveryService.BuildPythonModule(t.FilePath, t.ProjectOrRootPath);

    // ===================================== Execution =========================================

    // S6.74: RunAsync is in LocalTestRunnerService.Direct.cs (the tests run without PowerShell).

    /// <summary>停止目前測試（取消並清理整個子程序樹）。</summary>
    public void Stop()
    {
        try { _runCts?.Cancel(); } catch (ObjectDisposedException) { }
        _runner.StopCurrentProcess();
    }

    /// <summary>把批次輸出套回該批的測試（可獨立單元測試）。</summary>
    public static IReadOnlyList<DiscoveredTestCase> ApplyOutput(TestRunPlan plan, IReadOnlyList<string> lines, int exitCode, TimeSpan elapsed)
    {
        var parsed = plan.Tool switch
        {
            "dotnet" => ParseDotnetConsoleOutput(lines),
            "pytest" => ParsePytestOutput(lines, elapsed),
            _ => ParseUnittestOutput(lines, elapsed)
        };

        // codex674 #4, copilot674 #1-#2: a result goes to the test whose whole name it is; to a test whose name only ends the same, only when
        // there is just that one
        var hitsOf = new List<ParsedTestResult>[plan.Tests.Count];
        for (int i = 0; i < hitsOf.Length; i++) hitsOf[i] = [];
        foreach (var r in parsed)
        {
            var exact = Enumerable.Range(0, plan.Tests.Count).Where(i => Exact(plan.Tool, plan.Tests[i], r.Name)).ToList();
            var loose = exact.Count > 0 ? exact : Enumerable.Range(0, plan.Tests.Count).Where(i => Matches(plan.Tool, plan.Tests[i], r.Name)).ToList();
            if (exact.Count > 0 || loose.Select(i => plan.Tests[i].Id).Distinct(StringComparer.Ordinal).Count() == 1)
                foreach (int i in loose) hitsOf[i].Add(r);
        }
        // codex674 #9: what the output ended with, once for the batch (and not long)
        string? tail = null;
        string Tail()
        {
            if (tail is not null) return tail;
            tail = string.Join(Environment.NewLine, lines.Where(l => !string.IsNullOrWhiteSpace(l)).TakeLast(15).Select(l => l.Length > 400 ? l[..400] + "…" : l));
            return tail;
        }

        var updated = new List<DiscoveredTestCase>();
        for (int index = 0; index < plan.Tests.Count; index++)
        {
            var t = plan.Tests[index];
            if (plan.Tool == "unittest" && t.ClassName.Length == 0)
            {
                updated.Add(t with { Status = TestRunStatus.Skipped, ErrorMessage = "頂層函式測試需要 pytest；目前環境未安裝，已略過。" });
                continue;
            }

            var hits = hitsOf[index];
            if (hits.Count == 0)
            {
                updated.Add(t with
                {
                    Status = TestRunStatus.Failed,
                    ErrorMessage = $"未取得此測試的執行結果（ExitCode {exitCode}）。",
                    StackTrace = Tail()
                });
                continue;
            }

            var status = hits.Any(h => h.Status == TestRunStatus.Failed) ? TestRunStatus.Failed
                : hits.All(h => h.Status == TestRunStatus.Skipped) ? TestRunStatus.Skipped
                : TestRunStatus.Passed;
            var failed = hits.FirstOrDefault(h => h.Status == TestRunStatus.Failed);
            updated.Add(t with
            {
                Status = status,
                DurationMs = hits.Sum(h => h.DurationMs),
                ErrorMessage = failed?.ErrorMessage ?? hits.FirstOrDefault(h => h.Status == TestRunStatus.Skipped)?.ErrorMessage ?? string.Empty,
                StackTrace = failed?.StackTrace ?? string.Empty
            });
        }

        return updated;
    }

    /// <summary>The result names this very test.</summary>
    private static bool Exact(string tool, DiscoveredTestCase t, string name) => tool switch
    {
        "dotnet" => name.Equals(t.FullyQualifiedName, StringComparison.Ordinal) || name.StartsWith(t.FullyQualifiedName + "(", StringComparison.Ordinal),
        "pytest" => PytestBase(name).Equals(BuildPytestNodeId(t), StringComparison.Ordinal),
        _ => name.Equals(t.FullyQualifiedName, StringComparison.Ordinal),
    };

    private static bool Matches(string tool, DiscoveredTestCase t, string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        string baseName = StripParams(name);
        switch (tool)
        {
            case "dotnet":
            {
                if (name.Equals(t.FullyQualifiedName, StringComparison.Ordinal) ||
                    name.StartsWith(t.FullyQualifiedName + "(", StringComparison.Ordinal))
                {
                    return true;
                }

                // codex674b #6: a name with another namespace is another test; only a name without one (Class.Method, Method) is taken
                string classDot = t.ClassName.Replace('+', '.');
                return baseName.Equals(classDot + "." + t.MethodName, StringComparison.Ordinal) ||
                       baseName.Equals(t.ClassName + "." + t.MethodName, StringComparison.Ordinal) ||
                       baseName.Equals(t.MethodName, StringComparison.Ordinal);
            }
            case "pytest":
            {
                string node = PytestBase(name);
                string tail = t.ClassName.Length > 0 ? $"{t.ClassName}::{t.MethodName}" : t.MethodName;
                if (node.Contains("::", StringComparison.Ordinal))
                {
                    string file = Path.GetFileName(t.FilePath);
                    return node.EndsWith("::" + tail, StringComparison.Ordinal) &&
                           node.Split("::")[0].EndsWith(file, StringComparison.OrdinalIgnoreCase);
                }

                // 失敗區塊標題：Class.method 或 func
                return node.Equals(t.ClassName.Length > 0 ? $"{t.ClassName}.{t.MethodName}" : t.MethodName, StringComparison.Ordinal);
            }
            default:          // codex674c #13: unittest names the module: only the whole name
                return name.Equals(t.FullyQualifiedName, StringComparison.Ordinal);
        }
    }

    /// <summary>codex674c #11: a pytest node without its parameters: only those of its last part (a file name may have brackets).</summary>
    private static string PytestBase(string name)
    {
        string node = name.Trim().Replace('\\', '/');
        int last = node.LastIndexOf("::", StringComparison.Ordinal);
        if (last < 0) return StripParams(node);
        string tail = node[(last + 2)..];
        int cut = tail.IndexOf('[');
        return node[..(last + 2)] + (cut > 0 ? tail[..cut] : tail).Trim();
    }

    private static string StripParams(string name)
    {
        int idx = name.IndexOf('(');
        int idx2 = name.IndexOf('[');
        int cut = new[] { idx, idx2 }.Where(i => i >= 0).DefaultIfEmpty(-1).Min();
        return cut > 0 ? name[..cut].Trim() : name.Trim();
    }

    // ===================================== Parsers ===========================================

    private static readonly Regex DotnetHeaderRegex = new(
        @"^\s*(?<res>Passed|Failed|Skipped|已通過|失敗|已跳過)\s+(?<name>\S.*?)(?:\s+\[(?<time>[^\]]*)\])?\s*$",
        RegexOptions.Compiled);
    private static readonly Regex DotnetTimeRegex = new(@"(?<n>[\d.,]+)\s*(?<u>ms|s|m)\b", RegexOptions.Compiled);

    /// <summary>解析 <c>dotnet test --logger "console;verbosity=normal"</c> 輸出。</summary>
    public static IReadOnlyList<ParsedTestResult> ParseDotnetConsoleOutput(IEnumerable<string> lines)
    {
        var results = new List<ParsedTestResult>();
        string? name = null;
        TestRunStatus status = TestRunStatus.NotRun;
        double ms = 0;
        var msg = new StringBuilder();
        var stack = new StringBuilder();
        int mode = 0; // 0 none, 1 message, 2 stack

        void Flush()
        {
            if (name is null) return;
            results.Add(new ParsedTestResult(name, status, ms, msg.ToString().Trim(), stack.ToString().TrimEnd()));
            name = null;
            msg.Clear();
            stack.Clear();
            mode = 0;
        }

        foreach (string raw in lines)
        {
            string line = raw.TrimEnd('\r');
            var hm = DotnetHeaderRegex.Match(line);
            if (hm.Success && !line.TrimStart().StartsWith("at ", StringComparison.Ordinal))
            {
                Flush();
                name = hm.Groups["name"].Value.Trim();
                status = hm.Groups["res"].Value switch
                {
                    "Passed" or "已通過" => TestRunStatus.Passed,
                    "Skipped" or "已跳過" => TestRunStatus.Skipped,
                    _ => TestRunStatus.Failed
                };
                ms = ParseDotnetMs(hm.Groups["time"].Value);
                continue;
            }

            if (name is null) continue;

            string t = line.Trim();
            if (t.StartsWith("Error Message:", StringComparison.Ordinal) || t.StartsWith("錯誤訊息:", StringComparison.Ordinal) || t.StartsWith("錯誤訊息：", StringComparison.Ordinal))
            {
                mode = 1;
                continue;
            }

            if (t.StartsWith("Stack Trace:", StringComparison.Ordinal) || t.StartsWith("堆疊追蹤:", StringComparison.Ordinal) || t.StartsWith("堆疊追蹤：", StringComparison.Ordinal))
            {
                mode = 2;
                continue;
            }

            if (t.StartsWith("Standard Output", StringComparison.Ordinal) || t.StartsWith("Standard Error", StringComparison.Ordinal) ||
                t.StartsWith("Failed!", StringComparison.Ordinal) || t.StartsWith("Passed!", StringComparison.Ordinal) ||
                t.StartsWith("Test Run ", StringComparison.Ordinal) || t.StartsWith("Total tests", StringComparison.Ordinal) ||
                t.StartsWith("Skipped!", StringComparison.Ordinal))
            {
                Flush();
                continue;
            }

            if (mode == 1) msg.AppendLine(t);
            else if (mode == 2 && t.Length > 0) stack.AppendLine(line);
        }

        Flush();
        return results;
    }

    private static double ParseDotnetMs(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        double total = 0;
        foreach (Match m in DotnetTimeRegex.Matches(text))
        {
            if (!double.TryParse(m.Groups["n"].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double n)) continue;
            total += m.Groups["u"].Value switch { "s" => n * 1000.0, "m" => n * 60000.0, _ => n };
        }

        if (total == 0 && text.Contains('<')) total = 1;
        return total;
    }

    private static readonly Regex PytestResultRegex = new(
        @"^(?<node>\S.*?::.+?)\s+(?<res>PASSED|FAILED|SKIPPED|ERROR|XFAIL|XPASS)\b(?<rest>.*)$", RegexOptions.Compiled);
    private static readonly Regex PytestBlockHeaderRegex = new(@"^_{2,}\s+(?<name>.+?)\s+_{2,}\s*$", RegexOptions.Compiled);
    private static readonly Regex PytestTotalRegex = new(@"\bin\s+(?<s>[\d.]+)s\b", RegexOptions.Compiled);

    /// <summary>解析 <c>python -m pytest -v --tb=short</c> 輸出。</summary>
    public static IReadOnlyList<ParsedTestResult> ParsePytestOutput(IEnumerable<string> lines, TimeSpan elapsed)
    {
        var all = lines.Select(l => l.TrimEnd('\r')).ToList();
        var outcomes = new List<(string Node, TestRunStatus Status, string Tail)>();
        var failures = new Dictionary<string, (string Msg, string Stack)>(StringComparer.Ordinal);
        double totalSeconds = elapsed.TotalSeconds;

        string? blockName = null;
        var block = new List<string>();

        void FlushBlock()
        {
            if (blockName is null) return;
            string msg = string.Join(Environment.NewLine, block
                .Where(b => b.StartsWith("E ", StringComparison.Ordinal) || b == "E")
                .Select(b => b.Length > 1 ? b[1..].TrimStart() : string.Empty));
            failures[StripParams(blockName)] = (msg, string.Join(Environment.NewLine, block).TrimEnd());
            blockName = null;
            block.Clear();
        }

        foreach (string line in all)
        {
            var rm = PytestResultRegex.Match(line);
            if (rm.Success && blockName is null)
            {
                var st = rm.Groups["res"].Value switch
                {
                    "PASSED" or "XPASS" => TestRunStatus.Passed,
                    "SKIPPED" or "XFAIL" => TestRunStatus.Skipped,
                    _ => TestRunStatus.Failed
                };
                outcomes.Add((rm.Groups["node"].Value, st, rm.Groups["rest"].Value.Trim()));
                continue;
            }

            var hm = PytestBlockHeaderRegex.Match(line);
            if (hm.Success)
            {
                FlushBlock();
                blockName = hm.Groups["name"].Value;
                continue;
            }

            if (line.StartsWith("====", StringComparison.Ordinal))
            {
                FlushBlock();
                var tm = PytestTotalRegex.Match(line);
                if (tm.Success && double.TryParse(tm.Groups["s"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double secs))
                {
                    totalSeconds = secs;
                }

                continue;
            }

            if (blockName is not null) block.Add(line);
        }

        FlushBlock();

        double each = outcomes.Count > 0 ? Math.Round(totalSeconds * 1000.0 / outcomes.Count, 1) : 0;
        var results = new List<ParsedTestResult>();
        foreach (var (node, status, rest) in outcomes)
        {
            string key = StripParams(node);
            string shortName = ShortPytestName(key);
            string msg = string.Empty;
            string stack = string.Empty;
            if (status == TestRunStatus.Failed)
            {
                if (failures.TryGetValue(shortName, out var f))
                {
                    msg = f.Msg;
                    stack = f.Stack;
                }

                if (string.IsNullOrWhiteSpace(msg)) msg = rest;
            }
            else if (status == TestRunStatus.Skipped)
            {
                msg = rest.Trim('(', ')', ' ');
            }

            results.Add(new ParsedTestResult(node, status, each, msg, stack));
        }

        // 讓失敗區塊標題（Class.method）也能對上
        foreach (var (name, f) in failures)
        {
            if (!outcomes.Any(o => ShortPytestName(StripParams(o.Node)) == name))
            {
                results.Add(new ParsedTestResult(name, TestRunStatus.Failed, 0, f.Msg, f.Stack));
            }
        }

        return results;
    }

    /// <summary><c>dir/test_x.py::Class::func</c> → <c>Class.func</c>（或 <c>func</c>）。</summary>
    private static string ShortPytestName(string node)
    {
        var parts = node.Split("::");
        return parts.Length >= 3 ? $"{parts[^2]}.{parts[^1]}" : parts[^1];
    }

    // S6.77 (Q3 A #6): a module's folder or file may have spaces or "-" in its name (unittest runs it by its path): anything but parentheses
    private static readonly Regex UnittestHeaderRegex = new(@"^(?<m>\w+) \((?<fqn>[^()\s][^()]*?\.\w+)\)(?<tail>.*)$", RegexOptions.Compiled);
    private static readonly Regex UnittestResultRegex = new(@"(?:^|\s)\.\.\.\s*(?<res>ok|FAIL|ERROR|skipped.*|expected failure|unexpected success)\s*$", RegexOptions.Compiled);
    private static readonly Regex UnittestStandaloneRegex = new(@"^(?<res>ok|FAIL|ERROR|skipped.*)$", RegexOptions.Compiled);
    private static readonly Regex UnittestFailHeaderRegex = new(@"^(?<kind>FAIL|ERROR): (?<m>\w+) \((?<fqn>[^()\s][^()]*?\.\w+)\)", RegexOptions.Compiled);
    private static readonly Regex UnittestRanRegex = new(@"^Ran\s+(?<n>\d+)\s+tests?\s+in\s+(?<s>[\d.]+)s", RegexOptions.Compiled);

    /// <summary>解析 <c>python -m unittest -v</c> 輸出（零外部相依）。</summary>
    public static IReadOnlyList<ParsedTestResult> ParseUnittestOutput(IEnumerable<string> lines, TimeSpan elapsed)
    {
        var all = lines.Select(l => l.TrimEnd('\r')).ToList();
        var outcomes = new List<(string Fqn, TestRunStatus Status, string Reason)>();
        var failures = new Dictionary<string, (string Msg, string Stack)>(StringComparer.Ordinal);
        double totalSeconds = elapsed.TotalSeconds;

        string? openFqn = null;
        string? failFqn = null;
        var body = new List<string>();

        TestRunStatus Map(string res, out string reason)
        {
            reason = string.Empty;
            if (res == "ok") return TestRunStatus.Passed;
            if (res.StartsWith("skipped", StringComparison.Ordinal))
            {
                reason = res.Length > 7 ? res[7..].Trim().Trim('\'', '"') : string.Empty;
                return TestRunStatus.Skipped;
            }

            if (res == "expected failure") return TestRunStatus.Passed;
            return TestRunStatus.Failed;
        }

        void FlushFailure()
        {
            if (failFqn is null) return;
            while (body.Count > 0 && (string.IsNullOrWhiteSpace(body[^1]) || body[^1].All(c => c == '-'))) body.RemoveAt(body.Count - 1);
            int start = 0;
            while (start < body.Count && body[start].All(c => c == '-')) start++;
            var content = body.Skip(start).ToList();
            int lastFile = content.FindLastIndex(l => l.TrimStart().StartsWith("File \"", StringComparison.Ordinal));
            int msgStart = lastFile >= 0 ? lastFile + 1 : 0;
            while (lastFile >= 0 && msgStart < content.Count && content[msgStart].Length > 0 && char.IsWhiteSpace(content[msgStart][0])) msgStart++;
            if (lastFile < 0)
            {
                msgStart = content.FindLastIndex(l => l.StartsWith("Traceback", StringComparison.Ordinal)) + 1;
            }

            string msg = msgStart < content.Count ? string.Join(Environment.NewLine, content.Skip(msgStart)) : (content.LastOrDefault() ?? string.Empty);
            failures[failFqn] = (msg.Trim(), string.Join(Environment.NewLine, content).TrimEnd());
            failFqn = null;
            body.Clear();
        }

        foreach (string line in all)
        {
            var ran = UnittestRanRegex.Match(line);
            if (ran.Success)
            {
                FlushFailure();
                if (double.TryParse(ran.Groups["s"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double s)) totalSeconds = s;
                continue;
            }

            if (line.StartsWith("======", StringComparison.Ordinal))
            {
                FlushFailure();
                continue;
            }

            var fh = UnittestFailHeaderRegex.Match(line);
            if (fh.Success)
            {
                FlushFailure();
                failFqn = fh.Groups["fqn"].Value;
                continue;
            }

            if (failFqn is not null)
            {
                body.Add(line);
                continue;
            }

            var hm = UnittestHeaderRegex.Match(line);
            if (hm.Success)
            {
                openFqn = hm.Groups["fqn"].Value;
                var rm = UnittestResultRegex.Match(line);
                if (rm.Success)
                {
                    var st = Map(rm.Groups["res"].Value, out string reason);
                    outcomes.Add((openFqn, st, reason));
                    openFqn = null;
                }

                continue;
            }

            if (openFqn is not null)
            {
                var rm = UnittestResultRegex.Match(line);
                var sm = rm.Success ? rm : UnittestStandaloneRegex.Match(line.Trim());
                if (sm.Success)
                {
                    var st = Map(sm.Groups["res"].Value, out string reason);
                    outcomes.Add((openFqn, st, reason));
                    openFqn = null;
                }
            }
        }

        FlushFailure();

        double each = outcomes.Count > 0 ? Math.Round(totalSeconds * 1000.0 / outcomes.Count, 1) : 0;
        return outcomes.Select(o =>
        {
            failures.TryGetValue(o.Fqn, out var f);
            string msg = o.Status == TestRunStatus.Failed ? f.Msg ?? string.Empty : o.Reason;
            return new ParsedTestResult(o.Fqn, o.Status, each, msg, o.Status == TestRunStatus.Failed ? f.Stack ?? string.Empty : string.Empty);
        }).ToList();
    }

    private static string SafeRelative(string root, string path)
    {
        try
        {
            return string.IsNullOrWhiteSpace(root) ? path : Path.GetRelativePath(root, path);
        }
        catch
        {
            return path;
        }
    }

    public void Dispose()
    {
        Stop();
        if (_ownsRunner) _runner.Dispose();
    }
}
