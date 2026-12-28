using System.Globalization;
using System.Text;
using Avalonia.Threading;
using LeafStem.Core.Models;
using LeafStem.Engine.Testing;

namespace LeafStem.UI.Workbench;

/// <summary>S6.74 (spec _handoff/S6_74_TEST_EXPLORER_SPEC_zh_TW.md, T1-T7 A): 測試 of the open folder. Finding them only reads files, so it is
/// done with the switch off too (T2 A); running them builds and runs the project's own code, so only while 允許執行程式 is on, after a card
/// the first time (T3 A), and only when asked (T7 A). dotnet and python are started directly, by their full paths (LocalTestRunnerService.Direct).</summary>
public sealed partial class WorkbenchViewModel
{
    /// <summary>At most this many are listed; the rest are counted (T2 A).</summary>
    public const int TestsShown = 5000;
    /// <summary>What 問 Leaf Chat takes (T6 A): the message and stack, and the lines around the test.</summary>
    public const int ChatError = 4000, ChatAround = 40, ChatCode = 3000;

    private readonly LocalTestDiscoveryService _testFinder = new();
    private List<DiscoveredTestCase> _tests = [];
    private Dictionary<string, int> _testAt = new(StringComparer.Ordinal);
    private CancellationTokenSource _testsScope = new();          // this folder: another folder cancels it
    private CancellationTokenSource? _testsFinding, _testsRun;
    private LocalTestRunnerService? _testRunner;
    private int _testsFound, _testsEra, _testRunNumber;
    private string? _testsRoot;
    private bool _testsStarting, _testsSoon, _testsRescanning;
    private readonly HashSet<string> _testsAgain = new(StringComparer.OrdinalIgnoreCase), _testsLate = new(StringComparer.OrdinalIgnoreCase);
    private bool _testsFindingNow;
    private readonly HashSet<string> _testsWarned = new(StringComparer.OrdinalIgnoreCase);          // folders whose first run was explained

    /// <summary>All found, in file and line order.</summary>
    public IReadOnlyList<DiscoveredTestCase> Tests => _tests;
    /// <summary>A text key of the list's state: "" when there are tests.</summary>
    public string TestsState { get; private set; } = "workbench.tests.nofolder";

    /// <summary>S6.77 (Q3 A #5): the last run ended with this exit code (not 0) although none of its tests failed; null otherwise.</summary>
    public int? TestsExit { get; private set; }
    public bool TestsRunning { get; private set; }
    /// <summary>The test whose result is shown under the list (its Id).</summary>
    public string? TestChosen { get; private set; }
    /// <summary>Only the failed ones are listed.</summary>
    public bool TestsFailedOnly { get; private set; }

    /// <summary>For the tests: finding or running.</summary>
    internal int TestsWorking { get; private set; }
    /// <summary>For the tests: the programs to start instead of the ones on the PATH.</summary>
    internal string? TestsDotnet { get; set; }
    internal string? TestsPython { get; set; }

    private async Task<T> TestsWork<T>(Func<Task<T>> what)
    {
        TestsWorking++;
        try { return await what(); }
        finally { TestsWorking--; }
    }

    public DiscoveredTestCase? TestOf(string? id) => id is not null && _testAt.TryGetValue(id, out int at) ? _tests[at] : null;

    public void ChooseTest(string? id)
    {
        if (TestChosen == id) return;
        TestChosen = id;
        Raise(WorkbenchChange.Tests);
    }

    public void ShowFailedOnly(bool only)
    {
        if (TestsFailedOnly == only) return;
        TestsFailedOnly = only;
        Raise(WorkbenchChange.Tests);
    }

    private void TestsNotice(WorkbenchChange what)
    {
        if (what == WorkbenchChange.Folder && !string.Equals(Root, _testsRoot, StringComparison.OrdinalIgnoreCase))
        {
            _testsRoot = Root;
            TestsForget();
            _ = FindTests();          // T2 A: when a folder is opened
        }
        else if (what == WorkbenchChange.Dirty && Active is { Dirty: false } tab) TestsSaved([tab.FullPath]);          // T2 A: only that file again
    }

    /// <summary>Another folder, or the window ends: what runs ends, nothing of the old folder stays.</summary>
    private void TestsForget()
    {
        _testsEra++;
        _testsFound++;
        _testsFinding?.Cancel();
        _testsAgain.Clear();
        _testsLate.Clear();
        _testsFindingNow = false;
        TestsExit = null;          // codex677 #16: of the folder before
        StopTests();
        _testsScope.Cancel();
        _testsScope.Dispose();
        _testsScope = new CancellationTokenSource();
        SetTests([], Root is null ? "workbench.tests.nofolder" : "workbench.tests.finding");
        TestChosen = null;
    }

    private void SetTests(List<DiscoveredTestCase> tests, string state)
    {
        _tests = tests;
        _testAt = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < tests.Count; i++) _testAt.TryAdd(tests[i].Id, i);
        TestsState = state;
        if (TestChosen is not null && !_testAt.ContainsKey(TestChosen)) TestChosen = null;
        Raise(WorkbenchChange.Tests);
    }

    /// <summary>The results already known stay with a test that is found again. codex674 #1: a .csproj outside the open folder is not one
    /// of its projects (it would be built): such a test has none, and is said to have none. codex674 #14: one test of each id.</summary>
    private List<DiscoveredTestCase> KeepResults(IEnumerable<DiscoveredTestCase> found)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return [.. found.Where(t => seen.Add(t.Id)).Select(t =>
            TestOf(t.Id) is { } old ? t with { Status = old.Status, DurationMs = old.DurationMs, ErrorMessage = old.ErrorMessage, StackTrace = old.StackTrace } : t)];
    }

    /// <summary>codex674 #1, codex674b #4-#5 (beside the interface): a .csproj or a Python root that is not really in the open folder (outside it,
    /// or a link that leads out) is none: it would be built or run from there.</summary>
    private static IReadOnlyList<DiscoveredTestCase> OwnProjects(IReadOnlyList<DiscoveredTestCase> found, string root)
    {
        var inside = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        bool In(string project)
        {
            if (inside.TryGetValue(project, out bool known)) return known;
            try { known = WorkbenchFile.In(project, root) && LeafStem.Core.Security.StemFiles.ReallyInside(project, root); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception) { known = false; }
            return inside[project] = known;
        }
        return [.. found.Select(t => t.ProjectOrRootPath.Length == 0 || In(t.ProjectOrRootPath) ? t : t with { ProjectOrRootPath = "" })];
    }

    /// <summary>重新找測試, and when a folder is opened: reads the .cs and .py files of the folder (beside the interface).</summary>
    public Task FindTests()
    {
        string? root = Root;
        int mine = ++_testsFound;
        _testsFinding?.Cancel();
        if (root is null)
        {
            SetTests([], "workbench.tests.nofolder");
            return Task.CompletedTask;
        }
        var finding = _testsFinding = CancellationTokenSource.CreateLinkedTokenSource(_ending.Token, _testsScope.Token);
        if (_tests.Count == 0 && TestsState != "workbench.tests.finding")
        {
            TestsState = "workbench.tests.finding";
            Raise(WorkbenchChange.Tests);
        }
        return TestsWork(async () =>
        {
            IReadOnlyList<DiscoveredTestCase> found;
            _testsFindingNow = true;
            try { found = await Task.Run(() => OwnProjects(_testFinder.DiscoverWorkspace(root, finding.Token), root), finding.Token); }
            catch (OperationCanceledException) { return 0; }
            finally { if (mine == _testsFound) _testsFindingNow = false; }
            if (mine != _testsFound || !string.Equals(Root, root, StringComparison.OrdinalIgnoreCase) || _ending.IsCancellationRequested) return 0;
            SetTests(KeepResults(found), found.Count == 0 ? "workbench.tests.none" : "");
            // codex674 #13: files saved while all were read are read again after it
            var late = _testsLate.ToList();
            _testsLate.Clear();
            if (late.Count > 0) TestsSaved(late);
            return 0;
        });
    }

    /// <summary>Files were saved, made or taken away: only their tests are found again, one reading after the other.</summary>
    internal void TestsSaved(IEnumerable<string> paths)
    {
        if (Root is not { } root || _ending.IsCancellationRequested) return;          // S6.76: closing: nothing is read again
        foreach (string path in paths)
            if (WorkbenchFile.In(path, root) && LocalTestDiscoveryService.IsCandidateExtension(path)) _testsAgain.Add(path);
        if (_testsAgain.Count == 0 || _testsRescanning) return;
        if (_testsAgain.Count > 200)          // many at once (a branch changed): all again
        {
            _testsAgain.Clear();
            _ = FindTests();
            return;
        }
        if (_testsFindingNow)
        {
            foreach (string path in _testsAgain) _testsLate.Add(path);          // after the whole reading
            _testsAgain.Clear();
            return;
        }
        _testsRescanning = true;
        int era = _testsEra;
        _ = TestsWork(async () =>
        {
            try
            {
                while (_testsAgain.Count > 0 && era == _testsEra && !_ending.IsCancellationRequested)
                {
                    var files = _testsAgain.ToList();
                    _testsAgain.Clear();
                    var before = _tests.ToList();          // codex674b #12: a copy: the list changes here while it is read there
                    int found = _testsFound;
                    var again = await Task.Run(() =>
                    {
                        IReadOnlyList<DiscoveredTestCase> list = before;
                        foreach (string file in files) list = _testFinder.RescanFile(list, file, root);
                        return OwnProjects(list, root);
                    });
                    if (era != _testsEra || _ending.IsCancellationRequested) break;          // another folder
                    if (found != _testsFound)          // all were found again meanwhile: these once more, after
                    {
                        foreach (string file in files) _testsLate.Add(file);
                        break;
                    }
                    SetTests(KeepResults(again), again.Count == 0 ? "workbench.tests.none" : "");
                }
            }
            finally { _testsRescanning = false; }
            // codex674b #13: what was left for after a whole reading that has ended meanwhile
            // S6.76: not while closing: the loop above did nothing then, and this started it again at once (a stack overflow in the suite)
            if (era == _testsEra && !_testsFindingNow && !_ending.IsCancellationRequested && (_testsLate.Count > 0 || _testsAgain.Count > 0))
            {
                var left = _testsLate.Concat(_testsAgain).ToList();
                _testsLate.Clear();
                _testsAgain.Clear();
                TestsSaved(left);
            }
            return 0;
        });
    }

    /// <summary>Runs <paramref name="which"/> (all: <paramref name="whole"/>). A text key when it did not run.</summary>
    public async Task<string?> RunTests(IReadOnlyList<DiscoveredTestCase> which, bool whole = false)
    {
        if (which.Count == 0) return "workbench.tests.nothing";
        if (TestsRunning || _testsStarting) return "workbench.tests.busy";
        if (Root is not { } root) return "workbench.run.nofolder";
        _testsStarting = true;          // until it runs or does not, nothing else starts
        int era = _testsEra;
        try
        {
            if (!RunAllowed && !await AskToRun()) return "workbench.run.off";
            if (!_testsWarned.Contains(root))
            {
                var (choice, _) = await Ask(() => T("workbench.tests.first"), ["workbench.tests.run", "workbench.ask.cancel"]);
                if (choice != 0) return "workbench.tests.cancelled";
                _testsWarned.Add(root);
            }
            // while it asked: another folder, the switch turned off, the 工作台 closed
            if (era != _testsEra || !string.Equals(Root, root, StringComparison.OrdinalIgnoreCase) || _ending.IsCancellationRequested) return "workbench.run.changed";
            if (!RunAllowed) return "workbench.run.off";
        }
        finally { _testsStarting = false; }

        if (Tabs.Any(t => t.Dirty && WorkbenchFile.In(t.FullPath, root))) Say(T("workbench.tests.unsaved"));          // the tests run what is on the disk
        var asked = which.Select(t => TestOf(t.Id) ?? t).ToList();
        var runner = _testRunner = new LocalTestRunnerService { DotnetProgram = TestsDotnet, PythonProgram = TestsPython, RefuseUnder = root };
        TestsExit = null;
        var run = _testsRun = CancellationTokenSource.CreateLinkedTokenSource(_ending.Token, _testsScope.Token);
        int number = ++_testRunNumber;
        TestsRunning = true;
        Raise(WorkbenchChange.Tests);
        IReadOnlyList<DiscoveredTestCase>? results = null;
        try
        {
            await TestsWork(async () =>
            {
                results = await Task.Run(() => runner.RunAsync(asked, whole, t => Dispatcher.UIThread.Post(() => { if (era == _testsEra) TestChanged(t, number); }), run.Token));
                return 0;
            });
        }
        catch (OperationCanceledException) { }
        finally
        {
            _testRunNumber++;          // what is still on its way is not used: the results below are the last word
            runner.Dispose();
            if (ReferenceEquals(_testRunner, runner)) _testRunner = null;
            if (ReferenceEquals(_testsRun, run)) _testsRun = null;
            run.Dispose();
            TestsRunning = false;
            if (era == _testsEra)
            {
                foreach (var t in results ?? []) Put(t);
                // codex677 #16: only when no test of the whole run failed (one batch quiet, another with failures: the failures say it)
                TestsExit = results is null || run.IsCancellationRequested || results.Any(t => t.Status == TestRunStatus.Failed) ? null : runner.QuietExit;
                foreach (var t in asked) if (TestOf(t.Id) is { Status: TestRunStatus.Running } left) Put(left with { Status = TestRunStatus.NotRun });
            }
            Raise(WorkbenchChange.Tests);
        }
        return null;
    }

    /// <summary>All of them, or only those that failed.</summary>
    public Task<string?> RunAllTests() => RunTests(_tests, whole: true);
    public Task<string?> RunFailedTests() => RunTests([.. _tests.Where(t => t.Status == TestRunStatus.Failed)]);

    private void TestChanged(DiscoveredTestCase test, int number)
    {
        if (number != _testRunNumber) return;
        Put(test);
        if (_testsSoon) return;
        _testsSoon = true;          // many at once: the list is shown again once
        Dispatcher.UIThread.Post(() => { _testsSoon = false; Raise(WorkbenchChange.Tests); }, DispatcherPriority.Background);
    }

    /// <summary>codex674 #12: only the result: where the test is now (found again meanwhile) stays.</summary>
    private void Put(DiscoveredTestCase test)
    {
        if (_testAt.TryGetValue(test.Id, out int at))
            _tests[at] = _tests[at] with { Status = test.Status, DurationMs = test.DurationMs, ErrorMessage = test.ErrorMessage, StackTrace = test.StackTrace };
    }

    /// <summary>停止, the switch turned off, another folder: the tests end with all they started.</summary>
    public void StopTests()
    {
        try { _testsRun?.Cancel(); } catch (ObjectDisposedException) { }
        if (_testRunner is { } runner) _ = Task.Run(runner.Stop);          // codex674 #10: ending the programs may take a moment: not on this thread
    }

    /// <summary>The tests in <paramref name="tab"/>'s file, as it is on the disk: for the marks beside the lines.</summary>
    public IReadOnlyList<DiscoveredTestCase> TestsIn(string path) =>
        [.. _tests.Where(t => string.Equals(t.FilePath, path, StringComparison.OrdinalIgnoreCase))];

    /// <summary>The tests in a text that is being written, where they are now (T5 A); beside the interface.</summary>
    public IReadOnlyList<DiscoveredTestCase> FindInText(string path, string text, string? root) => _testFinder.DiscoverFromContent(path, text, root);

    /// <summary>With what is known of them (on the interface thread).</summary>
    public IReadOnlyList<DiscoveredTestCase> WithResults(IEnumerable<DiscoveredTestCase> found) =>
        [.. found.Select(t => TestOf(t.Id) is { } known ? known with { Line = t.Line } : t)];

    /// <summary>A message of the test runner, in the words of the interface; a framework's own message is kept as it is.</summary>
    public string TestText(string message)
    {
        if (message.Length == 0) return message;
        string? key = message switch
        {
            LocalTestRunnerService.NoDotnet => "workbench.tests.nodotnet",
            LocalTestRunnerService.NoPython => "workbench.tests.nopython",
            LocalTestRunnerService.NoRoot => "workbench.tests.noroot",
            "找不到所屬 .csproj，無法執行。" => "workbench.tests.noproject",
            "輸出太多，已停止測試。" => "workbench.tests.toomuch",
            _ when message.StartsWith("頂層函式測試需要 pytest", StringComparison.Ordinal) => "workbench.tests.needpytest",
            _ when message.StartsWith("超過時間上限", StringComparison.Ordinal) => "workbench.tests.toolong",
            _ when message.StartsWith("未取得此測試的執行結果", StringComparison.Ordinal) => "workbench.tests.noresult",
            _ => null,
        };
        if (key is null) return message;
        string code = key == "workbench.tests.noresult" ? new string([.. message.Where(c => c is '-' || char.IsAsciiDigit(c))]) : "";
        return string.Format(CultureInfo.InvariantCulture, T(key), code);
    }

    /// <summary>問 Leaf Chat (T6 A): what goes into Leaf Chat's box, not sent: the test, its message and stack, the lines around it.</summary>
    public async Task<string?> ChatTextOf(DiscoveredTestCase test)
    {
        string where = Root is { } root ? Path.GetRelativePath(root, test.FilePath) : test.FilePath;
        // codex674 #8: when there was no result, the stack is only the end of what the batch printed: not sent along
        bool noResult = test.ErrorMessage.StartsWith("未取得此測試的執行結果", StringComparison.Ordinal);
        string error = Cut((TestText(test.ErrorMessage) + (noResult ? "" : "\n" + test.StackTrace)).Trim(), ChatError);
        string code = "";
        try
        {
            // copilot674 #4: the file as it is on the disk, as it was tested (the line of the test is of that text)
            string[] lines = await Task.Run(() => File.ReadAllLines(test.FilePath));
            int first = Math.Max(0, test.Line - 1 - ChatAround), last = Math.Min(lines.Length, test.Line + ChatAround);
            var text = new StringBuilder();
            for (int i = first; i < last; i++) text.Append(i + 1).Append(": ").Append(lines[i].TrimEnd('\r')).Append('\n');
            code = Cut(text.ToString(), ChatCode);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        string language = test.IsDotNet ? "csharp" : "python";
        return string.Format(CultureInfo.InvariantCulture, T("workbench.tests.chat"), test.FullyQualifiedName, where, test.Line, error, language, code);
    }

    /// <summary>At most <paramref name="most"/> letters, the mark of the cut included (codex674 #20).</summary>
    private static string Cut(string text, int most) => text.Length <= most ? text : text[..(most - 2)] + "\n…";

    /// <summary>Puts the text in Leaf Chat's box (it is not sent). False: there is no Leaf Chat here.</summary>
    public async Task<bool> AskChat(DiscoveredTestCase test)
    {
        if (_services.AskChat is not { } ask) return false;
        ask(await ChatTextOf(test) ?? "");
        return true;
    }
}
