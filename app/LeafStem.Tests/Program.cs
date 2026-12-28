using System.Diagnostics;
using System.Reflection;
using System.Text;
using LeafStem.Engine.Processes;
using LeafStem.Engine.Terminal;

namespace LeafStem.Tests;

/// <summary>Runs the tests from Leaf Stem (Imported\) and ST1-ST15, one after another. Arguments: parts of names, for some only.</summary>
internal static class Program
{
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(3);

    private static readonly string[] NeedPython =
    [
        "PythonVariableInspectorService_RealPythonExecution", "PersistentPythonKernel_", "ShadowPatchSandbox_ValidAndBrokenPatches",
        "LocalLspClientManager_RunsLocalStdioServer", "LocalLspClientManager_CancelsStartingServer", "Runner_RunsRealPythonUnittest", "RealMachinePython312",
    ];

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (args is ["--helper", ..]) return await ProcessTests.Helper(args[1..]);
        int failed = 0, passed = 0, notRun = 0;
        string? python = LocalProcessRunnerService.AutoDiscoverPythonDirectories().FirstOrDefault();
        bool matplotlib = python is not null && Directory.Exists(Path.Combine(python, "Lib", "site-packages", "matplotlib"));
        foreach (var (name, run) in Imported().Concat(Own()))
        {
            if (args.Length > 0 && !args.Any(a => name.Contains(a, StringComparison.OrdinalIgnoreCase))) continue;
            if (python is null && NeedPython.Any(name.Contains) || !matplotlib && name.Contains("MatplotlibInlinePlotHook"))
            {
                notRun++;          // from Leaf Stem these return at once and would count as passed
                Console.WriteLine($"NOT_RUN {name}: this computer has no {(python is null ? "Python" : "matplotlib")}");
                continue;
            }
            var watch = Stopwatch.StartNew();
            StemProcess.Allowed = true;          // as if the person had turned it on; ST3 checks that it starts off
            string? error = null, missing = null;
            try { await Task.Run(run).WaitAsync(Limit); }
            catch (Exception e)
            {
                while (e is TargetInvocationException && e.InnerException is { } inner) e = inner;
                if (e is Xunit.NotRunException) missing = e.Message;
                else error = e.GetType().Name + ": " + e.Message.ReplaceLineEndings(" ") + e.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains(".Tests.") && !l.Contains("Assert."));
            }
            StemProcess.StopAll();
            if (missing is not null)
            {
                notRun++;
                Console.WriteLine($"NOT_RUN {name}: {missing}");
                continue;
            }
            if (error is null) passed++;
            else failed++;
            Console.WriteLine($"{(error is null ? "PASS" : "FAIL")} {name} ({watch.ElapsedMilliseconds} ms){(error is null ? "" : "  " + error)}");
        }
        Console.WriteLine($"STEM TESTS: {passed} passed, {failed} failed, {notRun} not run, {passed + failed + notRun} total");
        return failed == 0 && passed > 0 ? 0 : 1;
    }

    internal static IEnumerable<(MethodInfo Method, object?[] Data)> ImportedCases() =>
        from type in typeof(Program).Assembly.GetTypes()
        orderby type.Name
        from method in type.GetMethods()
        where method.GetCustomAttribute<Xunit.FactAttribute>() is not null
        from data in method.GetCustomAttributes<Xunit.InlineDataAttribute>().Select(d => d.Data).DefaultIfEmpty([])
        select (method, data);

    private static IEnumerable<(string, Func<Task>)> Imported() => ImportedCases().Select(c =>
    {
        string name = c.Method.DeclaringType!.Name + "." + c.Method.Name + (c.Data.Length == 0 ? "" : "(" + string.Join(", ", c.Data) + ")");
        return (name, (Func<Task>)(async () =>
        {
            var type = c.Method.DeclaringType;
            object test = type.GetConstructor([typeof(Xunit.Abstractions.ITestOutputHelper)]) is { } withOutput
                ? withOutput.Invoke([new Xunit.Abstractions.ConsoleOutput()])
                : Activator.CreateInstance(type)!;
            try
            {
                if (c.Method.Invoke(test, c.Data) is Task task) await task;
            }
            finally { (test as IDisposable)?.Dispose(); }
        }));
    });

    private static IEnumerable<(string, Func<Task>)> Own() =>
    [
        ("ST1 the map of Leaf Stem's 227 tests", Run(RuleTests.Map)),
        ("ST2 a killed parent leaves no child", ProcessTests.KilledParent),
        ("ST3 off by default, off starts nothing, no job no program", ProcessTests.Switch),
        ("ST4 stopping one workspace", ProcessTests.StopOne),
        ("ST5 no program from the workspace", ProcessTests.FullPath),
        ("ST6 who may write", Run(RuleTests.Writers)),
        ("ST7 saving keeps the old content first", FileTests.Saving),
        ("ST8 links, encodings, changed files", FileTests.Limits),
        ("ST9 no default folder, no network", Run(RuleTests.FoldersAndNetwork)),
        ("ST10 file sizes", Run(RuleTests.Sizes)),
        ("ST11 damaged history, links while waiting, case, workspaces", ReviewTests.Files),
        ("ST12 stopping while starting, time and output limits", ReviewTests.Programs),
        ("ST13 formatter, Conda, sandbox, GGUF", ReviewTests.Services),
        ("ST14 what the compiled code calls", Run(CallTests.Check)),
        ("ST15 held still until it is in its job", ProcessTests.HeldStill),
    ];

    private static Func<Task> Run(Action test) => () =>
    {
        test();
        return Task.CompletedTask;
    };
}
