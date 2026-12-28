using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using LeafStem.Core.Models;
using LeafStem.Engine.Processes;
using LeafStem.Engine.Terminal;
using LeafStem.UI.Workbench;
using ShellViewModel = DuplexScanPDF.Shell.UI.ShellViewModel;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.74 T685-T691 (spec _handoff/S6_74_TEST_EXPLORER_SPEC_zh_TW.md, T1-T7 A): 測試 in the 工作台.</summary>
internal static partial class Program
{
    /// <summary>A folder name with what PowerShell would run ($(...), a backtick), a space and Chinese (spec 3).</summary>
    private const string S674Odd = "s674 x$(ni ran)`a 葉";

    /// <summary>S674 fake dotnet: Shell.Tests started as "dotnet test ...": prints the file S674_FAKE_DOTNET names, writes its arguments to
    /// S674_FAKE_ARGS (one a line), starts a child of its own when S674_FAKE_CHILD names a file (its id goes there), waits S674_FAKE_SLEEP
    /// seconds, exits with S674_FAKE_EXIT (1).</summary>
    private static int S674FakeDotnet(string[] args)
    {
        if (Environment.GetEnvironmentVariable("S674_FAKE_ARGS") is { Length: > 0 } argsFile) File.WriteAllLines(argsFile, args, new UTF8Encoding(false));
        if (Environment.GetEnvironmentVariable("S674_FAKE_CHILD") is { Length: > 0 } childFile)
        {
            var start = new ProcessStartInfo(S674Exe) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("--s674-sleep");
            start.ArgumentList.Add("120");
            using var child = Process.Start(start)!;
            File.WriteAllText(childFile, child.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        Console.Out.Write(File.ReadAllText(Environment.GetEnvironmentVariable("S674_FAKE_DOTNET")!, Encoding.UTF8));
        Console.Out.Flush();
        if (int.TryParse(Environment.GetEnvironmentVariable("S674_FAKE_SLEEP"), out int sleep)) Thread.Sleep(sleep * 1000);
        return int.TryParse(Environment.GetEnvironmentVariable("S674_FAKE_EXIT"), out int code) ? code : 1;
    }

    private static string S674Exe => Path.ChangeExtension(typeof(Program).Assembly.Location, ".exe");

    private sealed class S674Fake : IDisposable
    {
        private static readonly string[] Names = ["S674_FAKE_DOTNET", "S674_FAKE_ARGS", "S674_FAKE_SLEEP", "S674_FAKE_EXIT", "S674_FAKE_CHILD"];
        public string Child => Path.Combine(Path.GetDirectoryName(Output)!, "child.txt");
        public string Output { get; }
        public string Args { get; }
        private readonly Dictionary<string, string?> _kept = Names.ToDictionary(n => n, Environment.GetEnvironmentVariable);          // copilot674b #9

        public S674Fake(string output, int sleep = 0, int exit = 1)
        {
            string dir = NewDir("s674-fake");
            (Output, Args) = (Path.Combine(dir, "out.txt"), Path.Combine(dir, "args.txt"));
            File.WriteAllText(Output, output, new UTF8Encoding(false));
            Environment.SetEnvironmentVariable("S674_FAKE_DOTNET", Output);
            Environment.SetEnvironmentVariable("S674_FAKE_ARGS", Args);
            Environment.SetEnvironmentVariable("S674_FAKE_SLEEP", sleep.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Environment.SetEnvironmentVariable("S674_FAKE_EXIT", exit.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Environment.SetEnvironmentVariable("S674_FAKE_CHILD", sleep > 0 ? Child : null);
        }

        public void Dispose()
        {
            foreach (var (name, value) in _kept) Environment.SetEnvironmentVariable(name, value);
        }
    }

    /// <summary>A C# project with three tests (xUnit attributes; nothing of xUnit is needed to find them).</summary>
    private static string S674CSharp(string root)
    {
        S621Write(Path.Combine(root, "Calc.Tests", "Calc.Tests.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>\n");
        string file = Path.Combine(root, "Calc.Tests", "加法Tests.cs");
        S621Write(file, "using Xunit;\n\nnamespace Calc.Tests;\n\npublic class AddTests\n{\n    [Fact]\n    public void Adds() => Assert.Equal(2, 1 + 1);\n\n"
            + "    [Fact]\n    public void Fails()\n    {\n        Assert.Equal(3, 1 + 1);\n    }\n\n    [Fact(Skip = \"later\")]\n    public void Later() { }\n}\n");
        return file;
    }

    /// <summary>A unittest file: one passes, one fails, one has an error, one is skipped; and a top-level test_ function (needs pytest).</summary>
    private static string S674Python(string root, string name = "test_葉子.py")
    {
        string file = Path.Combine(root, name);
        S621Write(file, "import unittest\n\n\nclass 葉Tests(unittest.TestCase):\n    def test_pass(self):\n        self.assertEqual(2, 1 + 1)\n\n"
            + "    def test_fail(self):\n        self.assertEqual(3, 1 + 1, \"一加一不是三\")\n\n    def test_error(self):\n        raise ValueError(\"壞掉了\")\n\n"
            + "    @unittest.skip(\"之後\")\n    def test_skip(self):\n        pass\n\n\ndef test_top():\n    assert True\n");
        return file;
    }

    private static void S674Settle(S662Bench b)
    {
        Pump(() => true);
        True(S672Until(() => b.W.TestsWorking == 0 && !b.W.TestsRunning && b.W.Working == 0, 60), "the tests are done: " + b.W.TestsState);
        Pump(() => true);
    }

    private static DiscoveredTestCase S674Test(S662Bench b, string method) => b.W.Tests.Single(t => t.MethodName == method);

    private static string? S674Python() => LocalProcessRunnerService.FindProgram("python");

    /// <summary>Runs and answers the first card (建置並執行) when it comes.</summary>
    private static string? S674Run(S662Bench b, Task<string?> run, bool first)
    {
        if (first)
        {
            Pump(() => b.W.Asking is not null || run.IsCompleted, 20);
            Eq(b.W.T("workbench.tests.first"), S662Answer(b, 0), "the first run says what it does");
        }
        string? why = S672Wait(run);
        S674Settle(b);
        return why;
    }

    /// <summary>T685 (T1, T2 A): finding reads files only, with the switch off too: C# (a .csproj), Python with Chinese names; the tree by project,
    /// file and class; folding; 5,000 listed at most; a saved file is read again.</summary>
    private static void T685Find()
    {
        string root = NewDir("s674-find");
        S674CSharp(root);
        string py = S674Python(root);
        var b = S672Open(root, allowed: false);
        try
        {
            S674Settle(b);
            Eq(8, b.W.Tests.Count, "three C# and five Python tests: " + string.Join(", ", b.W.Tests.Select(t => t.MethodName)));
            Eq("", b.W.TestsState, "listed");
            True(b.W.Tests.All(t => t.Status == TestRunStatus.NotRun), "none has run");
            True(StemProcess.Running.Count == 0, "finding started nothing");
            var page = S673Page(b);
            page.ShowPane(WorkbenchPane.Tests);
            S674Settle(b);          // opening 測試 finds them again (T2 A)
            page.TestsOf.Show();
            var pane = page.TestsOf;
            Eq(b.W.T("workbench.tests.off"), Named<TextBlock>(page, TestPane.StateName).Text, "off: the list is there, running is explained");
            True(Named<Control>(page, TestPane.AllowName).IsVisible, "off: the pane offers to turn it on");
            var rows = pane.Rows;
            Eq(0, rows[0].Depth, "a project first");
            True(rows.Any(r => r.Depth == 2 && r.Text == "葉Tests") && rows.Any(r => r.Depth == 3 && r.Text == "test_fail"), "a class with Chinese name, and its tests");
            True(rows.Any(r => r.Text == "test_top" && r.Depth == 2), "a top-level function is under its file");
            True(rows.Any(r => r.Text.StartsWith("Calc.Tests", StringComparison.Ordinal) && r.Depth == 0), "the .csproj is a project");
            Eq(rows.Count, pane.List.ItemCount, "every row is in the list");
            var file = rows.First(r => r.Depth == 1 && r.Text == "test_葉子.py");
            Control Laid(TestRow row)
            {
                pane.List.ScrollIntoView(row);
                b.Window.UpdateLayout();          // the headless window lays the new rows out only when asked
                True(S672Until(() => pane.List.ContainerFromItem(row) is { Bounds.Height: > 0 }, 5), "the row is laid out");
                return pane.List.ContainerFromItem(row)!;
            }
            S664Click(b.Window, Laid(file), new Point(4, 4));
            True(!pane.Rows.Any(r => r.Text == "test_fail"), "folded: its tests are hidden");
            True(pane.Rows.Any(r => r.Text == "Fails"), "only that file");
            S664Click(b.Window, Laid(pane.Rows.First(r => r.Key == file.Key)), new Point(4, 4));
            True(pane.Rows.Any(r => r.Text == "test_fail"), "unfolded again");
            True(Named<TextBlock>(page, TestPane.CountName).Text!.Contains('8'), "the count");

            // a saved file: only its tests again (a new one; a gone one)
            S661Do(b.W, b.W.OpenFile(py));
            S661Do(b.W, b.W.SetEditing(b.W.Active!, true));
            b.Editor.Document.Text = b.Editor.Document.Text.Replace("def test_pass", "def test_new");
            S661Do(b.W, b.W.Save(b.W.Active!));
            True(S672Until(() => b.W.Tests.Any(t => t.MethodName == "test_new"), 10), "saved: found again");
            True(!b.W.Tests.Any(t => t.MethodName == "test_pass"), "the old name is gone");
            Eq(8, b.W.Tests.Count, "still eight");

            // a big folder: 5,000 listed, the rest counted
            string big = NewDir("s674-big");
            var text = new StringBuilder("import unittest\n\nclass Big(unittest.TestCase):\n");
            for (int i = 0; i < 5100; i++) text.Append("    def test_").Append(i).Append("(self):\n        pass\n");
            S621Write(Path.Combine(big, "test_big.py"), text.ToString());
            var clock = Stopwatch.StartNew();
            S661Do(b.W, b.W.OpenFolder(big));
            S674Settle(b);
            Eq(5100, b.W.Tests.Count, "all are found");
            // codex674 #1: a folder in a project whose .csproj is above it: that project is not built from here
            string outer = NewDir("s674-outer");
            S621Write(Path.Combine(outer, "Outer.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
            S621Write(Path.Combine(outer, "inner", "InnerTests.cs"), "using Xunit;\nnamespace N;\npublic class InnerTests\n{\n    [Fact]\n    public void One() { }\n}\n");
            S661Do(b.W, b.W.OpenFolder(Path.Combine(outer, "inner")));
            S674Settle(b);
            Eq("One", b.W.Tests.Single().MethodName, "the test is listed");
            Eq("", b.W.Tests.Single().ProjectOrRootPath, "its .csproj is outside the open folder: none");
            S661Do(b.W, b.W.OpenFolder(big));
            S674Settle(b);
            page.TestsOf.Show();
            True(pane.Rows.Count(r => r.Test is not null) == WorkbenchViewModel.TestsShown, "5,000 listed: " + pane.Rows.Count);
            True(Named<TextBlock>(page, TestPane.CountName).Text!.Contains("5100", StringComparison.Ordinal), "the count says all");
            Console.WriteLine($"  note: T685 5,100 tests found and listed in {clock.Elapsed.TotalSeconds:0.00}s");
        }
        finally { S672Close(b); }
    }

    /// <summary>T686 (T3, T4 A): real unittest in a folder named with $(...) and a backtick: passed, failed, error, skipped; pytest's own function
    /// skipped and said; one test; only the failed ones; the stack's place opens the file at the line.</summary>
    private static void T686Unittest()
    {
        // the suite runs with Python: a missing python.exe is a failure here, not a test passed (codex674b #18)
        var python = S674Python() ?? throw new InvalidOperationException("T686 needs python.exe on the PATH");
        string root = Path.Combine(NewDir("s674-run"), S674Odd);
        Directory.CreateDirectory(root);
        string py = S674Python(root);
        var b = S672Open(root, allowed: true);
        try
        {
            b.W.TestsPython = python;
            S674Settle(b);
            Eq(5, b.W.Tests.Count, "five");
            Eq(null, S674Run(b, b.W.RunAllTests(), first: true), "ran");
            var all = b.W.Tests.ToDictionary(t => t.MethodName, t => t.Status);
            Eq(TestRunStatus.Passed, all["test_pass"], "passed");
            Eq(TestRunStatus.Failed, all["test_fail"], "failed");
            Eq(TestRunStatus.Failed, all["test_error"], "an error is a failure");
            Eq(TestRunStatus.Skipped, all["test_skip"], "skipped");
            bool pytest = S674Test(b, "test_top").Status == TestRunStatus.Passed;
            if (!pytest)
            {
                Eq(TestRunStatus.Skipped, all["test_top"], "no pytest: the top-level function is skipped");
                Eq(b.W.T("workbench.tests.needpytest"), b.W.TestText(S674Test(b, "test_top").ErrorMessage), "and said why");
            }
            True(S674Test(b, "test_fail").ErrorMessage.Contains("一加一不是三", StringComparison.Ordinal) || S674Test(b, "test_fail").StackTrace.Contains("一加一不是三", StringComparison.Ordinal), "the message, Chinese");
            True(!Directory.EnumerateFiles(Path.GetDirectoryName(root)!, "ran", SearchOption.AllDirectories).Any() && !File.Exists(Path.Combine(root, "ran")), "the folder's name ran nothing");
            // the run's end is told before its process has quite gone: wait for it, as the other tests do (user 2026-12-22: 「改成等一下再檢查」)
            True(S672Until(() => StemProcess.Running.Count == 0, 15), "nothing left running");

            // one test: only it runs (the second run asks nothing)
            var before = S674Test(b, "test_pass");
            Eq(null, S674Run(b, b.W.RunTests([S674Test(b, "test_fail")]), first: false), "one ran");
            Eq(TestRunStatus.Failed, S674Test(b, "test_fail").Status, "it failed again");
            Eq(before, S674Test(b, "test_pass"), "the others kept what they had");

            // only the failed ones
            Eq(null, S674Run(b, b.W.RunFailedTests(), first: false), "the failed ran");
            Eq(TestRunStatus.Passed, S674Test(b, "test_pass").Status, "passed stays");
            var page = S673Page(b);
            page.ShowPane(WorkbenchPane.Tests);
            b.W.ShowFailedOnly(true);
            Pump(() => true);
            page.TestsOf.Show();
            Eq("test_error test_fail", string.Join(" ", page.TestsOf.Rows.Where(r => r.Test is not null).Select(r => r.Text).Order(StringComparer.Ordinal)), "只看失敗");
            b.W.ShowFailedOnly(false);

            // the chosen failure: its message, and the stack's place goes to the line
            b.W.ChooseTest(S674Test(b, "test_fail").Id);
            Pump(() => true);
            page.TestsOf.Show();
            True(Named<SelectableTextBlock>(page, TestPane.MessageName).Text!.Contains("一加一不是三", StringComparison.Ordinal), "the message is shown");
            True(S672Until(() => Named<StackPanel>(page, TestPane.LinksName).Children.Count > 0, 10), "the places are found (beside the interface)");          // codex674c #19
            var links = Named<StackPanel>(page, TestPane.LinksName).Children.OfType<Button>().ToList();
            True(links.Count > 0, "a place in the stack");
            links[0].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            True(S672Until(() => b.W.Active?.FullPath.Equals(py, StringComparison.OrdinalIgnoreCase) == true, 10), "the file opened");
            int Line() => b.Editor.Document.GetLineByOffset(b.Editor.CaretOffset).LineNumber;
            S672Until(() => Line() == 9, 10);
            Eq(9, Line(), "at the line of the failure: " + string.Join(" | ", LeafStem.Engine.Testing.LocalTestRunnerService.ExtractStackLinks(S674Test(b, "test_fail").StackTrace, root).Select(l => l.ResolvedPath + ":" + l.LineNumber)));
        }
        finally { S672Close(b); }
    }

    /// <summary>T687 (T3 A, spec 3): dotnet started by its full path with each argument apart (no PowerShell), --no-restore, the filter; what it
    /// prints becomes passed, failed (message, stack) and skipped; the messages of the runner in English.</summary>
    private static void T687Dotnet()
    {
        string root = Path.Combine(NewDir("s674-dotnet"), S674Odd);
        Directory.CreateDirectory(root);
        string file = S674CSharp(root);
        string output = "Build started...\n  Passed Calc.Tests.AddTests.Adds [12 ms]\n  Failed Calc.Tests.AddTests.Fails [3 ms]\n  Error Message:\n   Assert.Equal() Failure: 預期 3\n"
            + "  Stack Trace:\n     at Calc.Tests.AddTests.Fails() in " + file + ":line 13\n  Skipped Calc.Tests.AddTests.Later [1 ms]\n\nFailed!  - Failed: 1, Passed: 1, Skipped: 1\n";
        using var fake = new S674Fake(output);
        var b = S672Open(root, allowed: true);
        try
        {
            b.W.TestsDotnet = S674Exe;
            S674Settle(b);
            Eq(3, b.W.Tests.Count, "three");
            Eq(null, S674Run(b, b.W.RunAllTests(), first: true), "ran");
            Eq(TestRunStatus.Passed, S674Test(b, "Adds").Status, "passed");
            Eq(TestRunStatus.Skipped, S674Test(b, "Later").Status, "skipped");
            var failed = S674Test(b, "Fails");
            Eq(TestRunStatus.Failed, failed.Status, "failed");
            True(failed.ErrorMessage.Contains("預期 3", StringComparison.Ordinal), "its message: " + failed.ErrorMessage);
            True(failed.StackTrace.Contains(":line 13", StringComparison.Ordinal), "its stack");
            var link = LeafStem.Engine.Testing.LocalTestRunnerService.ExtractStackLinks(failed.StackTrace, root).Single();
            Eq((file, 13), (link.ResolvedPath, link.LineNumber), "the stack's place, in the folder with $(...)");
            var args = File.ReadAllLines(fake.Args);
            Eq("test", args[0], "dotnet test");
            True(args[1].EndsWith("Calc.Tests.csproj", StringComparison.Ordinal) && args[1].Contains(S674Odd, StringComparison.Ordinal), "the project, as one argument: " + args[1]);
            True(args.Contains("--no-restore"), "nothing is downloaded");
            True(!args.Contains("--filter"), "all: no filter");
            True(!Directory.EnumerateFiles(Path.GetDirectoryName(root)!, "ran", SearchOption.AllDirectories).Any(), "the folder's name ran nothing");

            Eq(null, S674Run(b, b.W.RunTests([S674Test(b, "Fails")]), first: false), "one ran");
            args = File.ReadAllLines(fake.Args);
            int at = Array.IndexOf(args, "--filter");
            True(at > 0 && args[at + 1] == "FullyQualifiedName=Calc.Tests.AddTests.Fails|FullyQualifiedName~Calc.Tests.AddTests.Fails\\(", "one: that test only, and its cases: " + string.Join(" | ", args));
        }
        finally { S672Close(b); }

        // the runner's messages, in English too
        var en = new WorkbenchViewModel(k => DuplexScanPDF.Dsp.ShellText.English.TryGetValue(k, out var v) ? v : k, new WorkbenchServices { OpenInSystem = _ => { } });
        Eq("dotnet was not found: there is no dotnet.exe on the PATH.", en.TestText(LeafStem.Engine.Testing.LocalTestRunnerService.NoDotnet), "no dotnet");
        Eq("Too much output; stopped.", en.TestText("輸出太多，已停止測試。"), "too much");
        Eq("No result was reported for this test (exit code -1).", en.TestText("未取得此測試的執行結果（ExitCode -1）。"), "no result");
        Eq("framework's own words", en.TestText("framework's own words"), "a framework's message stays");

        // codex674 #4: a result goes to the test of its whole name, not to another of the same short name
        DiscoveredTestCase Case(string ns) => new() { Id = ns, Framework = TestFrameworkKind.DotNetXUnit, ClassName = "C", MethodName = "Check", FullyQualifiedName = ns + ".C.Check" };
        var plan = new LeafStem.Engine.Testing.TestRunPlan("dotnet", "", "", [Case("A"), Case("B")]);
        var applied = LeafStem.Engine.Testing.LocalTestRunnerService.ApplyOutput(plan, ["  Passed A.C.Check [1 ms]", "  Failed B.C.Check [1 ms]", "  Error Message:", "   no"], 1, TimeSpan.Zero);
        Eq("Passed Failed", string.Join(" ", applied.Select(t => t.Status)), "each its own result");
        var shortName = LeafStem.Engine.Testing.LocalTestRunnerService.ApplyOutput(plan, ["  Failed Check [1 ms]"], 1, TimeSpan.Zero);
        True(shortName.All(t => t.ErrorMessage.StartsWith("未取得此測試的執行結果", StringComparison.Ordinal)), "a short name of two tests goes to neither");
        en.Dispose();
    }

    /// <summary>T688 (T3 A, spec 3): 停止, the switch off, another folder and closing the window each end a running test with all it started.</summary>
    private static void T688Ends()
    {
        string root = NewDir("s674-ends");
        S674CSharp(root);
        string other = NewDir("s674-other");
        using var fake = new S674Fake("  Passed Calc.Tests.AddTests.Adds [1 ms]\n", sleep: 60);
        foreach (string how in new[] { "stop", "off", "folder", "window" })
        {
            var b = S672Open(root, allowed: true);
            try
            {
                b.W.TestsDotnet = S674Exe;
                S674Settle(b);
                var run = b.W.RunAllTests();
                Pump(() => b.W.Asking is not null, 20);
                S662Answer(b, 0);
                True(S672Until(() => StemProcess.Running.Count > 0 && b.W.TestsRunning, 20), how + ": running");
                // codex674b #19: the fake dotnet has a child of its own; it ends too
                True(S672Until(() => File.Exists(fake.Child) && new FileInfo(fake.Child).Length > 0, 20), how + ": the child started");
                using var child = Process.GetProcessById(int.Parse(File.ReadAllText(fake.Child), System.Globalization.CultureInfo.InvariantCulture));
                True(b.W.Tests.All(t => t.Status == TestRunStatus.Running), how + ": each says 跑中");
                var clock = Stopwatch.StartNew();
                switch (how)
                {
                    case "stop":
                        S673Page(b).ShowPane(WorkbenchPane.Tests);
                        Pump(() => true);
                        S673Page(b).TestsOf.Show();
                        S621Click(S673Page(b), TestPane.StopName);
                        break;
                    case "off": S672Wait(b.Vm.HomeChat.AllowCommands(false)); break;
                    case "folder": S661Do(b.W, b.W.OpenFolder(other)); break;
                    default:
                        b.Window.Close();
                        b.Vm.Dispose();          // as Shell.Desktop does when its window has closed
                        break;
                }
                Pump(() => true);
                True(S672Until(() => StemProcess.Running.Count == 0, 15), how + ": nothing left running");
                True(clock.Elapsed.TotalSeconds < 15, how + ": ended, not waited for: " + clock.Elapsed.TotalSeconds);
                True(child.WaitForExit(15_000), how + ": the child ended too");
                File.Delete(fake.Child);
                Pump(() => run.IsCompleted, 15);
                if (how is "stop" or "off")
                {
                    True(!b.W.TestsRunning, how + ": not running");
                    True(b.W.Tests.All(t => t.Status == TestRunStatus.NotRun), how + ": 還沒跑 again: " + string.Join(",", b.W.Tests.Select(t => t.Status)));
                }
                if (how == "folder") True(b.W.Tests.Count == 0 && !b.W.TestsRunning, "another folder: nothing of the old one");
            }
            finally { S672Close(b); }
        }
    }

    /// <summary>T689 (T5 A): a mark at each test before the line numbers, beside Git's without overlapping; a click runs that test (off: it asks);
    /// the marks follow what is typed.</summary>
    private static void T689Marks()
    {
        string root = NewDir("s674-marks");
        string file = S674CSharp(root);
        using var fake = new S674Fake("  Failed Calc.Tests.AddTests.Fails [3 ms]\n  Error Message:\n   no\n");
        var b = S672Open(root, allowed: false);
        try
        {
            b.W.TestsDotnet = S674Exe;
            S674Settle(b);
            S661Do(b.W, b.W.OpenFile(file));
            Pump(() => true);
            var page = S673Page(b);
            var marks = page.Code.TestMarks;
            Pump(() => marks.Places().Count() == 3);
            Eq("8 11 17", string.Join(" ", marks.Places().Select(p => b.Editor.Document.GetLineByNumber(S674LineAt(b, p.Place)).LineNumber)), "at the lines of the tests");
            True(marks.Bounds.Width >= TestMargin.Wide && marks.Bounds.Right <= page.Code.GitMarks.Bounds.Left + 0.5 || marks.Bounds.Left >= page.Code.GitMarks.Bounds.Right - 0.5,
                "beside Git's marks, not over them: " + marks.Bounds + " " + page.Code.GitMarks.Bounds);
            var fails = marks.Places().Single(p => p.Test.MethodName == "Fails");

            // off: the click asks to turn the switch on; cancelled, nothing runs
            S664Click(b.Window, marks, fails.Place.Center);
            Pump(() => b.W.Asking is not null, 10);
            S662Answer(b, 1);
            S674Settle(b);
            True(!File.Exists(fake.Args), "off: nothing ran");

            True(S672Wait(b.Vm.RunSwitch.Set(true)), "on");
            Pump(() => StemProcess.Allowed, 10);
            S664Click(b.Window, marks, marks.Places().Single(p => p.Test.MethodName == "Fails").Place.Center);
            Pump(() => b.W.Asking is not null, 10);
            S662Answer(b, 0);
            S674Settle(b);
            var args = File.ReadAllLines(fake.Args);
            True(args[Array.IndexOf(args, "--filter") + 1].StartsWith("FullyQualifiedName=Calc.Tests.AddTests.Fails|", StringComparison.Ordinal), "the click ran that test");
            Eq(TestRunStatus.Failed, S674Test(b, "Fails").Status, "failed");
            Eq(b.W.TestChosen, S674Test(b, "Fails").Id, "and it is the one shown in 測試");
            Pump(() => true);
            Eq(TestRunStatus.Failed, marks.Places().Single(p => p.Test.MethodName == "Fails").Test.Status, "the mark says ✗");

            // typed: two lines at the top, the marks follow
            S661Do(b.W, b.W.SetEditing(b.W.Active!, true));
            b.Editor.Document.Insert(0, "// one\n// two\n");
            True(S672Until(() => marks.Places().Select(p => p.Test.Line).Order().SequenceEqual([10, 13, 19]), 5), "moved while typing: " + string.Join(",", marks.Places().Select(p => p.Test.Line)));
            Pump(() => true);
            Eq(TestRunStatus.Failed, marks.Places().Single(p => p.Test.MethodName == "Fails").Test.Status, "and still says what is known");
            Eq("10 13 19", string.Join(" ", marks.Places().Select(p => S674LineAt(b, p.Place))), "drawn at the new lines");
            // copilot674 #3: not saved: a click does not run the old text
            var ran = File.GetLastWriteTimeUtc(fake.Args);
            S664Click(b.Window, marks, marks.Places().Single(p => p.Test.MethodName == "Fails").Place.Center);
            S674Settle(b);
            Eq(ran, File.GetLastWriteTimeUtc(fake.Args), "not saved: nothing ran");
            Eq(b.W.T("workbench.tests.save.first"), b.W.Message, "and it says to save first");
            S661Do(b.W, b.W.Save(b.W.Active!));
            True(S672Until(() => S674Test(b, "Adds").Line == 10, 10), "saved: found at the new lines");
        }
        finally { S672Close(b); }
    }

    private static int S674LineAt(S662Bench b, Rect place)
    {
        var view = b.Editor.TextArea.TextView;
        var line = view.GetVisualLineFromVisualTop(place.Center.Y + view.VerticalOffset);
        return line?.FirstDocumentLine.LineNumber ?? -1;
    }

    /// <summary>T690 (T6 A): 問 Leaf Chat puts the test, its message and stack (4,000 at most) and its code (40 lines around) in Leaf Chat's box;
    /// nothing is sent; what was already written stays.</summary>
    private static void T690Chat()
    {
        string root = NewDir("s674-chat");
        string file = S674CSharp(root);
        string longMessage = new('長', 9000);
        using var fake = new S674Fake("  Failed Calc.Tests.AddTests.Fails [3 ms]\n  Error Message:\n   " + longMessage + "\n  Stack Trace:\n     at Calc.Tests.AddTests.Fails() in " + file + ":line 13\n");
        var b = S672Open(root, allowed: true);
        try
        {
            b.W.TestsDotnet = S674Exe;
            S674Settle(b);
            S674Run(b, b.W.RunTests([S674Test(b, "Fails")]), first: true);
            var failed = S674Test(b, "Fails");
            Eq(TestRunStatus.Failed, failed.Status, "failed");
            string text = S672Wait(b.W.ChatTextOf(failed))!;
            True(text.Contains("Calc.Tests.AddTests.Fails", StringComparison.Ordinal), "the test's name");
            True(text.Contains("加法Tests.cs", StringComparison.Ordinal) && text.Contains("11", StringComparison.Ordinal), "its file and line");
            True(text.Contains("13:         Assert.Equal(3, 1 + 1);", StringComparison.Ordinal), "its code, numbered");
            int longest = text.Split('\n').Where(l => l.Contains('長')).Sum(l => l.Count(c => c == '長'));
            int from = text.IndexOf("```\n", StringComparison.Ordinal) + 4, to = from >= 4 ? text.IndexOf("\n```", from, StringComparison.Ordinal) : -1;
            True(from >= 4 && to > from, "the error part is there");
            Eq(WorkbenchViewModel.ChatError, to - from, "the error part is cut at 4,000, its mark included");
            True(longest > 3900, "and is the message: " + longest);
            True(longest <= WorkbenchViewModel.ChatError, "the message is cut: " + longest);
            True(text.Length < WorkbenchViewModel.ChatError + WorkbenchViewModel.ChatCode + 1000, "all of it is short enough: " + text.Length);

            // the button: Leaf Chat's box, not sent
            var chat = b.Vm.HomeChat;
            int turns = chat.TurnsNow.Count;
            var page = S673Page(b);
            page.ShowPane(WorkbenchPane.Tests);
            b.W.ChooseTest(failed.Id);
            Pump(() => true);
            page.TestsOf.Show();
            True(Named<Control>(page, TestPane.ChatName).IsVisible, "a failure offers 問 Leaf Chat");
            S621Click(page, TestPane.ChatName);
            Pump(() => b.Vm.CurrentKey == ShellViewModel.Home, 10);
            Eq(ShellViewModel.Home, b.Vm.CurrentKey, "Leaf Chat is shown");
            var box = Named<TextBox>(b.View, DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names.Input);
            Pump(() => box.Text?.Length > 0, 10);
            Eq(text, box.Text, "the text is in the box");
            Pump(() => true);
            Thread.Sleep(300);
            Pump(() => true);
            Eq(turns, chat.TurnsNow.Count, "nothing was sent");
            True(chat.ReadOnlyNext, "when it is sent, it goes with no tools (T6 A: the AI only reads)");
            // what the person had written stays; the new text comes after it
            box.Text = "我先寫的";
            b.Vm.Navigate(ShellViewModel.WorkbenchKey);
            Pump(() => b.View.CurrentPage is WorkbenchPage);
            S621Click(S673Page(b), TestPane.ChatName);
            Pump(() => b.Vm.CurrentKey == ShellViewModel.Home, 10);
            box = Named<TextBox>(b.View, DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names.Input);
            Pump(() => box.Text?.Length > 10, 10);
            True(box.Text!.StartsWith("我先寫的\n\n", StringComparison.Ordinal) && box.Text.EndsWith(text.TrimEnd()[^20..], StringComparison.Ordinal), "after what was there: " + box.Text[..30]);
            Eq(turns, chat.TurnsNow.Count, "still nothing sent");
        }
        finally { S672Close(b); }

        // no Leaf Chat (a 工作台 without the shell): it says so
        var alone = new WorkbenchViewModel(s => s, new WorkbenchServices { OpenInSystem = _ => { } });
        True(!S672Wait(alone.AskChat(new DiscoveredTestCase { FilePath = file, Line = 1 })), "no Leaf Chat: false");
        alone.Dispose();
    }

    /// <summary>T691 (spec 3, T1 A, T7 A): no PowerShell and no process of its own in the test code of the 工作台; Alt+8; nothing runs by itself.</summary>
    private static void T691Rules()
    {
        string dir = Path.Combine(_repo, "app", "LeafStem.UI", "Workbench");
        foreach (string name in new[] { "TestPane.cs", "TestMargin.cs", "WorkbenchPage.Tests.cs", "WorkbenchViewModel.Tests.cs" })
        {
            string text = File.ReadAllText(Path.Combine(dir, name));
            foreach (string word in new[] { "powershell", "pwsh", "Process.Start", "ProcessStartInfo", "cmd.exe", "Http" + "Client" })
                True(!text.Contains(word, StringComparison.OrdinalIgnoreCase), name + " has no " + word);
        }
        string direct = File.ReadAllText(Path.Combine(_repo, "app", "LeafStem.Engine", "Testing", "LocalTestRunnerService.Direct.cs"));
        True(direct.Contains("--no-restore", StringComparison.Ordinal), "--no-restore");

        // codex674 #2: a dotnet.exe in a folder of the PATH inside the open folder is not the one used
        string planted = NewDir("s674-planted");
        S621Write(Path.Combine(planted, "tools", "dotnet.exe"), "not a program");
        string? path = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Environment.SetEnvironmentVariable("PATH", Path.Combine(planted, "tools") + Path.PathSeparator + path);
            Eq(Path.Combine(planted, "tools", "dotnet.exe"), LocalProcessRunnerService.FindProgram("dotnet"), "found on the PATH");
            True(LocalProcessRunnerService.FindProgram("dotnet", planted) is not { } other || !other.StartsWith(planted, StringComparison.OrdinalIgnoreCase), "not the open folder's own");
        }
        finally { Environment.SetEnvironmentVariable("PATH", path); }

        // T7 A: a folder is opened and files are saved: nothing runs
        string root = NewDir("s674-quiet");
        string file = S674CSharp(root);
        using var fake = new S674Fake("  Passed Calc.Tests.AddTests.Adds [1 ms]\n");
        var b = S672Open(root, allowed: true);
        try
        {
            b.W.TestsDotnet = S674Exe;
            S674Settle(b);
            S661Do(b.W, b.W.OpenFile(file));
            S661Do(b.W, b.W.SetEditing(b.W.Active!, true));
            b.Editor.Document.Insert(0, "// x\n");
            S661Do(b.W, b.W.Save(b.W.Active!));
            S674Settle(b);
            Thread.Sleep(500);
            S674Settle(b);
            True(!File.Exists(fake.Args), "no test ran by itself");
            True(S672Until(() => StemProcess.Running.Count == 0, 10), "nothing running: " + StemProcess.Running.Count);
            var page = S673Page(b);
            page.Code.FocusText();
            Press(b.Window, Avalonia.Input.Key.D8, PhysicalKey.Digit8, RawInputModifiers.Alt);
            Eq(WorkbenchPane.Tests, b.W.Pane, "Alt+8 shows 測試");
            True(page.TestsOf.IsEffectivelyVisible, "the pane is shown");
        }
        finally { S672Close(b); }
    }

    /// <summary>--test-shots: 測試 with results, a failure shown, the marks; light and dark, 中文, English and right to left; and switched off.</summary>
    private static void S674Shots(string dir)
    {
        string root = NewDir("s674-shots");
        string file = S674CSharp(root);
        S674Python(root);
        string output = "  Passed Calc.Tests.AddTests.Adds [12 ms]\n  Failed Calc.Tests.AddTests.Fails [3 ms]\n  Error Message:\n   Assert.Equal() Failure\n   Expected: 3\n   Actual:   2\n"
            + "  Stack Trace:\n     at Calc.Tests.AddTests.Fails() in " + file + ":line 13\n  Skipped Calc.Tests.AddTests.Later [1 ms]\n";
        using var fake = new S674Fake(output);
        var b = S672Open(root, allowed: true);
        try
        {
            void Shot(string name)
            {
                for (int i = 0; i < 6; i++)
                {
                    Pump(() => true);
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                }
                using var frame = b.Window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
                frame.Save(Path.Combine(dir, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            (b.Window.Width, b.Window.Height) = (1280, 800);
            b.W.TestsDotnet = S674Exe;
            S674Settle(b);
            S674Run(b, b.W.RunTests([.. b.W.Tests.Where(t => t.IsDotNet)]), first: true);
            S661Do(b.W, b.W.OpenFile(file));
            b.W.ChooseTest(S674Test(b, "Fails").Id);
            foreach (var (theme, variant) in new[] { ("light", Avalonia.Styling.ThemeVariant.Light), ("dark", Avalonia.Styling.ThemeVariant.Dark) })
            {
                b.Window.RequestedThemeVariant = variant;
                foreach (string language in new[] { DuplexScanPDF.Dsp.ShellText.Zh, "en", "ar" })
                {
                    b.Vm.SetLanguage(language);
                    Pump(() => b.View.CurrentPage is WorkbenchPage { IsArrangeValid: true });
                    var page = S673Page(b);
                    page.ShowPane(WorkbenchPane.Tests);
                    Pump(() => true);
                    page.TestsOf.Show();
                    Shot($"{theme}-{(language == DuplexScanPDF.Dsp.ShellText.Zh ? "zh" : language)}");
                }
            }
            b.Vm.SetLanguage(DuplexScanPDF.Dsp.ShellText.Zh);
            b.Window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
            S672Wait(b.Vm.HomeChat.AllowCommands(false));
            Pump(() => !StemProcess.Allowed, 10);
            Pump(() => b.View.CurrentPage is WorkbenchPage { IsArrangeValid: true });
            S673Page(b).TestsOf.Show();
            Shot("light-zh-off");
        }
        finally { S672Close(b); }
    }
}
