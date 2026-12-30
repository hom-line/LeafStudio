extern alias leafcore;

using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using leafcore::Leaf.Bridge;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.LH6 (spec _handoff/S6_LH6_CHAT_EVAL_SPEC_zh_TW.md, E1-E14 all A): 評測. The cases run one after another, each in a folder
/// of its own under <see cref="EvalTemp"/>, by a Leaf Chat of its own (its own conversation, memory and 工作台) that uses the model and
/// the settings of this one. Only when the person presses 開始評測; a cloud model only after they agreed (E5 A).</summary>
public sealed partial class HomeChatViewModel
{
    /// <summary>Set on an evaluation's own Leaf Chat (never on the person's).</summary>
    internal ChatEvalHooks? Eval { get; private set; }

    /// <summary>An evaluation runs: Leaf Chat sends nothing (E13 A).</summary>
    public bool EvalRunning { get; private set; }

    /// <summary>What it does now ("L03 · 3/11"); "" when none runs.</summary>
    public string EvalNow { get; private set; } = "";

    private CancellationTokenSource? _evalStop;

    /// <summary>Where the cases' folders are (tests give their own); the newest <see cref="EvalKept"/> runs are kept (E3 A).</summary>
    public static string EvalTemp { get; set; } = Path.Combine(Path.GetTempPath(), "Leaf Studio eval");

    public const int EvalKept = 3;

    /// <summary>E8 A: at most this long for one case.</summary>
    public static TimeSpan EvalCaseTime { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>E5 A: what a cloud model would be sent: its host and about how many requests (null: a local model).</summary>
    public (string Host, int Requests)? EvalCloud(IReadOnlyList<ChatEvalCase> cases, int times)
    {
        if (CloudNow is not { } c) return null;
        string host = Uri.TryCreate(c.Url, UriKind.Absolute, out var u) ? u.Host : c.Name;
        int requests = cases.Where(x => !x.NotForCloud).Sum(x => x.Zh.Length * (x.Files || x.Todo ? 4 : 1) + (x.Context is null ? 0 : 1)) * Math.Max(1, times);
        return (host, requests);
    }

    public void StopEval() => _evalStop?.Cancel();

    private string EvalSettings(CloudModel? cloud) => string.Join(" · ",
        cloud is not null ? "☁ " + cloud.Name : Path.GetFileName(Prefs.Model),
        "temperature " + Prefs.TemperatureNow.ToString("0.##", CultureInfo.InvariantCulture),
        "context " + (cloud?.Context ?? Prefs.Context).ToString(CultureInfo.InvariantCulture),
        "max " + Prefs.MaxTokens.ToString(CultureInfo.InvariantCulture),
        "thinking " + Thinking.ToString().ToLowerInvariant());

    /// <summary>Runs the cases (E2, E7 A) and keeps the result in evals\ (E10 A). Null and why when it could not start; the report (and
    /// where it was written, null: not written) when it ran, also when 停止 was pressed (the cases done are kept).</summary>
    public async Task<(ChatEvalReport? Report, string? Path, string? Problem)> RunEval(IReadOnlyList<ChatEvalCase> cases, int times, bool zh, bool cloudAgreed)
    {
        if (_disposed || Answering || EvalRunning || Compacting) return (null, null, "chat.eval.busy");
        if (cases.Count == 0) return (null, null, "chat.eval.none");
        var cloud = CloudNow;
        if (Prefs.Model.StartsWith(ChatNetwork.CloudPrefix, StringComparison.Ordinal) && (cloud is null || !Network.Allowed)) return (null, null, "chat.cloud.notready");
        if (cloud is not null && !cloudAgreed) return (null, null, "chat.eval.cloud.ask");
        IChatRuntime? local = cloud is null ? _runtime ??= _makeRuntime() : null;
        if (cloud is null && local is null) return (null, null, "chat.eval.nomodel");
        times = Math.Clamp(times, 1, 3);
        var stop = _evalStop = new CancellationTokenSource();
        EvalRunning = true;
        StopTalk();
        Raise(false);
        var at = DateTimeOffset.Now;
        string run = Path.Combine(EvalTemp, at.ToLocalTime().ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture));
        for (int n = 2; Directory.Exists(run); n++) run = Path.Combine(EvalTemp, at.ToLocalTime().ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + "_" + n);
        var results = new List<ChatEvalResult>();
        try
        {
            for (int i = 0; i < cases.Count && !stop.IsCancellationRequested && !_disposed; i++)
            {
                var c = cases[i];
                var runs = new List<(ChatEvalVerdict? Verdict, string State, ChatEvalTrace Trace, double Seconds)>();
                for (int k = 0; k < times && !stop.IsCancellationRequested && !_disposed; k++)
                {
                    EvalNow = c.Id + " · " + (i + 1).ToString(CultureInfo.InvariantCulture) + "/" + cases.Count.ToString(CultureInfo.InvariantCulture)
                        + (times > 1 ? " · " + (k + 1).ToString(CultureInfo.InvariantCulture) + "/" + times.ToString(CultureInfo.InvariantCulture) : "");
                    Raise(false);
                    string folder = Path.Combine(run, times > 1 ? c.Id + "-" + (k + 1).ToString(CultureInfo.InvariantCulture) : c.Id);
                    runs.Add(await EvalOnce(c, folder, cloud, local, zh, stop.Token));
                    if (runs[^1].State == "na") break;
                }
                if (runs.Count > 0) results.Add(EvalResult(c, runs));
            }
        }
        finally
        {
            EvalRunning = false;
            EvalNow = "";
            if (ReferenceEquals(_evalStop, stop)) _evalStop = null;
            stop.Dispose();
            KeepEvalRuns();
            if (!_disposed) Raise(false);
        }
        var report = new ChatEvalReport(at, cloud is not null ? cloud.Name : Path.GetFileName(Prefs.Model), cloud is not null, EvalSettings(cloud), results);
        string? path = _chat is { } chat ? await Task.Run(() => report.Save(chat, Words)) : null;
        return (report, path, null);
    }

    private ChatEvalResult EvalResult(ChatEvalCase c, List<(ChatEvalVerdict? Verdict, string State, ChatEvalTrace Trace, double Seconds)> runs)
    {
        string Why((ChatEvalVerdict? Verdict, string State, ChatEvalTrace Trace, double Seconds) r) => r.Verdict is { } v
            ? string.Format(CultureInfo.CurrentCulture, Words(v.Why), v.Args) : Words("chat.eval.why." + r.State);
        int passed = runs.Count(r => r.Verdict is { Passed: true });
        string state = runs.All(r => r.State is "na" or "nocmd") ? "na"
            : runs.Any(r => r.State == "stopped") && passed == 0 ? "stopped"
            : runs.All(r => r.State == "timeout") ? "timeout"
            : passed == runs.Count ? "pass" : "fail";
        var shown = runs.FirstOrDefault(r => r.Verdict is not { Passed: true }) is { Trace: not null } bad && state != "pass" ? bad : runs[^1];
        int Avg(Func<ChatEvalTrace, int> f) => (int)Math.Round(runs.Average(r => f(r.Trace)), MidpointRounding.AwayFromZero);
        return new ChatEvalResult(c.Id, state, passed, runs.Count, Why(shown), runs.Average(r => r.Seconds), Avg(t => t.Rounds), Avg(t => t.Tools.Count),
            Avg(t => t.Errors), Avg(t => t.Healed), Avg(t => t.Prompt), Avg(t => t.Generated), runs.Max(r => r.Trace.Speed), Avg(t => t.Compactions),
            [.. runs.SelectMany(r => r.Trace.Pressed).Distinct(StringComparer.Ordinal)]);
    }

    /// <summary>One run of a case: its folder made, its Leaf Chat asked, its cards pressed (E4 A), judged.</summary>
    private async Task<(ChatEvalVerdict? Verdict, string State, ChatEvalTrace Trace, double Seconds)> EvalOnce(ChatEvalCase c, string folder, CloudModel? cloud,
        IChatRuntime? local, bool zh, CancellationToken stop)
    {
        string ws = Path.Combine(folder, "workspace");
        var trace = new ChatEvalTrace { Root = ws };
        if (cloud is not null && c.NotForCloud) return (null, "na", trace, 0);
        // S6.LH7 (X15 A): a case with commands only while the person allows them
        bool commands = c.Commands && await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => Commands.Allowed);
        if (c.Commands && !commands) return (null, "nocmd", trace, 0);
        var watch = Stopwatch.StartNew();
        try
        {
            Directory.CreateDirectory(ws);
            c.Setup(ws);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (null, "setup", trace, 0); }
        var caseCloud = cloud is not null && c.Context is { } small ? cloud with { Context = small } : cloud;
        using var cloudRuntime = caseCloud is not null ? new CloudRuntime(this, caseCloud) : null;
        var bench = c.Files ? new ChatEvalBench(ws, new AiFileProposalStore(Path.Combine(folder, "proposals"))) : null;
        void Heard(ChatEvalEvent e)
        {
            trace.Add(e);
            // E4 A: 同意 pressed for the person at once, so that what follows reads the file as written
            if (e is ChatEvalEvent.Tool { Name: ChatWorkbenchTools.ProposeName } && bench is not null)
                foreach (var p in bench.Store!.Waiting(ws))
                    if (bench.AcceptNow(p.Id) is null)
                        lock (trace) trace.Pressed.Add(Words("chat.eval.pressed.accept") + " " + Path.GetRelativePath(ws, p.Path).Replace('\\', '/'));
        }
        var hooks = new ChatEvalHooks(cloudRuntime ?? local!, caseCloud, Heard) { Todo = c.Todo, Memory = c.Memory, Files = c.Files };
        var vm = new HomeChatViewModel(() => null, new ChatHistory(Path.Combine(folder, "chat")), null) { Eval = hooks, Words = Words, MakeWeb = MakeWeb };
        vm.Prefs.CopyFrom(Prefs);
        (vm.Prefs.Tools, vm.Prefs.Knowledge, vm.Prefs.Ghost, vm.Prefs.AutoCompact, vm.Prefs.WorkbenchFiles) = (false, false, false, true, c.Files);
        if (c.Context is { } context) vm.Prefs.Context = context;
        vm.Thinking = Thinking;
        vm.Workbench = bench;
        if (commands)
        {
            vm.Commands.Allowed = true;          // in this case's own conversation only, never saved
            vm.Runner = Runner;
        }
        void Press(bool _)
        {
            foreach (var l in vm.Lines.ToList())
            {
                if (l.ToolState != "asking" || l.Decision is not { Task.IsCompleted: false } d) continue;
                // S6.LH7 (X15 A): a command only when it reads or tests inside the case's folder; any other is refused for the person
                if (l.Tool == "cli.run" && !(l.CliCommand is { } command && ChatShellPolicy.EvalSafe(command, l.CliShell ?? "powershell")))
                {
                    if (d.TrySetResult(false)) lock (trace) trace.Pressed.Add(Words("chat.eval.pressed.refused"));
                    continue;
                }
                if (d.TrySetResult(true))
                    lock (trace) trace.Pressed.Add(Words("chat.eval.pressed." + (l.Tool == ChatMemoryTool.Action ? "memory" : l.Tool == "cli.run" ? "command" : "card")));
            }
        }
        vm.Changed += Press;
        string state = "done";
        using var late = CancellationTokenSource.CreateLinkedTokenSource(stop);
        late.CancelAfter(EvalCaseTime);
        try
        {
            var questions = c.Questions(zh);
            for (int q = 0; q < questions.Count && state == "done"; q++)
            {
                // E5 A: a cloud model's long conversation is written short when asked: the evaluation asks (寫短)
                if (caseCloud is not null && c.Context is not null && q == questions.Count - 1) await vm.Compact();
                if (!vm.Send(questions[q], MaxInput)) { state = "send"; break; }
                while (vm.Answering && !late.IsCancellationRequested) await Task.Delay(40, CancellationToken.None);
                if (late.IsCancellationRequested)
                {
                    state = stop.IsCancellationRequested ? "stopped" : "timeout";
                    vm.Stop();
                    for (int w = 0; vm.Answering && w < 250; w++) await Task.Delay(20, CancellationToken.None);
                }
            }
            Press(false);
            trace.Answers.AddRange(vm.Lines.Where(l => l.Role == "assistant").Select(l => l.Text));
            trace.Todos = vm.Lines.LastOrDefault(l => l.Role == "assistant" && l.Todos is not null)?.Todos ?? [];
            trace.Memory = vm.Memory is { } m ? [.. m.Load(ChatMemory.Me).Items.Select(i => i.Text)] : [];
        }
        finally
        {
            vm.Changed -= Press;
            vm.Dispose();
        }
        watch.Stop();
        if (state != "done") return (null, state, trace, watch.Elapsed.TotalSeconds);
        ChatEvalVerdict verdict;
        try { verdict = c.Judge(ws, trace); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { verdict = ChatEvalVerdict.Fail("chat.eval.why.setup"); }
        return (verdict, verdict.Passed ? "pass" : "fail", trace, watch.Elapsed.TotalSeconds);
    }

    private static readonly Regex RunName = new(@"^\d{8}_\d{6}(_\d+)?$", RegexOptions.CultureInvariant);

    /// <summary>E3 A: the newest <see cref="EvalKept"/> runs are kept; older ones (the evaluation's own folders, nothing of the person's) go.</summary>
    private static void KeepEvalRuns()
    {
        try
        {
            if (!Directory.Exists(EvalTemp)) return;
            foreach (var old in new DirectoryInfo(EvalTemp).EnumerateDirectories().Where(d => RunName.IsMatch(d.Name))
                .OrderByDescending(d => d.Name, StringComparer.Ordinal).Skip(EvalKept))
            {
                try { old.Delete(true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
