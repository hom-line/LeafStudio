using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Leaf.Agents;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Search;
using Leaf.Tasks;
using Leaf.Tools;

namespace Leaf.Worker.Tests;

/// <summary>S6.13 LW1-LW12 (spec 4.4). Usage: Leaf.Worker.Tests [--repo &lt;root&gt;] [--evidence &lt;folder&gt;]
/// [--only &lt;prefix&gt;]. Prints "WORKER TESTS: n passed, m failed, t total"; exit 0 only when nothing failed.
/// Everything is in one new temporary folder, removed at the end. Error codes are compared as
/// <see cref="LeafErrors"/> objects, never as text.</summary>
internal static class Program
{
    private sealed class Failed(string why) : Exception(why);

    private sealed class Clock(DateTimeOffset start) : TimeProvider
    {
        private readonly object _gate = new();
        private DateTimeOffset _now = start;
        public DateTimeOffset Now { get { lock (_gate) return _now; } set { lock (_gate) _now = value; } }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static readonly List<(string Name, bool Pass, string Detail, double Seconds)> Results = [];
    private static string _repo = "", _temp = "";
    private static int _n;

    private static readonly ActorContext Alice = ActorContext.Create("alice", ActorType.User).Value;
    private static readonly ActorContext Other = ActorContext.Create("worker-9", ActorType.ServiceWorker).Value;
    private static ActorContext Me => LocalWorker.Identity;

    private static int Main(string[] args)
    {
        _repo = Arg(args, "--repo") ?? FindRepo();
        string? evidence = Arg(args, "--evidence"), only = Arg(args, "--only");
        _temp = Path.Combine(Path.GetTempPath(), "LeafStudio-test-projects-worker-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(_temp);

        void Run(string name, Action test)
        {
            if (only is not null && !name.StartsWith(only, StringComparison.Ordinal)) return;
            var sw = Stopwatch.StartNew();
            try { test(); Results.Add((name, true, "", sw.Elapsed.TotalSeconds)); }
            catch (Exception e) { Results.Add((name, false, e.GetType().Name + ": " + e.Message, sw.Elapsed.TotalSeconds)); }
            var r = Results[^1];
            Console.WriteLine($"  {(r.Pass ? "PASS" : "FAIL")}  {name}{(r.Pass ? "" : "  " + r.Detail)}");
        }

        try
        {
            Run("LW1-claim-and-complete", LW1Complete);
            Run("LW2-review-never-completes", LW2Review);
            Run("LW3-only-switched-on", LW3Only);
            Run("LW4-workflow-node", LW4Node);
            Run("LW5-heartbeat", LW5Heartbeat);
            Run("LW6-cancel-between-steps", LW6Cancel);
            Run("LW7-sweep", LW7Sweep);
            Run("LW8-task-03-same-result", LW8Again);
            Run("LW9-task-02-two-workers", LW9Race);
            Run("LW10-one-at-a-time", LW10One);
            Run("LW11-stop-on-close", LW11Stop);
            Run("LW12-exceptions-and-source", LW12Exceptions);
        }
        finally
        {
            for (int i = 0; i < 10 && Directory.Exists(_temp); i++)
            {
                try
                {
                    foreach (string f in Directory.EnumerateFiles(_temp, "*", SearchOption.AllDirectories))
                        File.SetAttributes(f, FileAttributes.Normal);           // blobs are read-only files
                    Directory.Delete(_temp, recursive: true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(200); }
            }
            if (Directory.Exists(_temp)) Console.WriteLine("  note: temporary folder not removed: " + _temp);
        }

        int pass = Results.Count(r => r.Pass), fail = Results.Count - pass;
        if (evidence is not null)
        {
            Directory.CreateDirectory(evidence);
            var json = new JsonObject
            {
                ["schema"] = "leaf.worker-tests/1",
                ["results"] = new JsonArray([.. Results.Select(r => (JsonNode)new JsonObject
                    { ["name"] = r.Name, ["pass"] = r.Pass, ["detail"] = r.Detail, ["seconds"] = Math.Round(r.Seconds, 3) })]),
            };
            File.WriteAllText(Path.Combine(evidence, "worker_tests.json"), json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        Console.WriteLine($"WORKER TESTS: {pass} passed, {fail} failed, {Results.Count} total");
        return fail == 0 && Results.Count > 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ helpers

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static string FindRepo()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "suite_components.json"))) return d.FullName;
        return "";
    }

    private static void True(bool ok, string what)
    {
        if (!ok) throw new Failed(what);
    }

    private static void Eq<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Failed($"{what}: expected {expected}, got {actual}");
    }

    private static T Ok<T>(Result<T> r, string what)
    {
        if (!r.Ok) throw new Failed($"{what}: expected OK, got {r.Failure}");
        return r.Value;
    }

    private static void Same(LeafError expected, string? code, string what)
    {
        if (code != expected.Code) throw new Failed($"{what}: expected {expected.Code}, got {code ?? "nothing"}");
    }

    private static string NewDir(string name)
    {
        string dir = Path.Combine(_temp, name + "-" + ++_n);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Wait(Func<bool> done, string what, double seconds = 20)
    {
        var sw = Stopwatch.StartNew();
        while (!done())
        {
            if (sw.Elapsed.TotalSeconds > seconds) throw new Failed(what + ": not within " + seconds + " s");
            Thread.Sleep(25);
        }
    }

    private static string Ref(ArtifactInfo a) => "artifact:" + LeafIds.Format(a.Id);

    // ------------------------------------------------------------------ fake tools

    private sealed class Fake(Func<ToolRun, ToolOutcome> run) : IToolAdapter
    {
        public int Runs;
        public ToolOutcome Run(ToolRun r)
        {
            Interlocked.Increment(ref Runs);
            return run(r);
        }
    }

    private static readonly ToolPermission[] ReadCreate = [ToolPermission.Read, ToolPermission.Create];

    private static ToolManifest M(string id, bool review = false, int maxOutputs = 1, int minIn = 1)
    {
        var d = ToolDescriptor.Create(id, "1.0.0", RiskTier.Low, ReadCreate, "cpu", Idempotency.Safe, 60);
        if (!d.Ok) throw new Failed("fake tool " + id + ": " + d.Failure);
        return new ToolManifest(d.Value, new InputSchema(minIn, 1, null, []),
            new OutputSchema(maxOutputs, maxOutputs == 0 ? [] : ["text/plain"], 1 << 20, review), new DataHandling(), "test tool " + id);
    }

    private static string In(ToolRun r) => Encoding.UTF8.GetString(r.Artifacts[0].Content);

    private static ToolOutcome Out(string text) => ToolOutcome.Done(new ToolOutput("out.txt", "text/plain", Encoding.UTF8.GetBytes(text)));

    /// <summary>A world: alice's workspace with projects P (the worker is turned on: an Edit grant and the role
    /// local-worker) and Q (not turned on). The stores share the fake clock; the folder is laid out as the 專案 page's
    /// (catalog\leaf.sqlite, the blobs and work under the same base folder), so a <see cref="LocalWorker"/> opens it.</summary>
    private sealed class World : IDisposable
    {
        public readonly string Dir;
        public readonly Clock Clock = new(new DateTimeOffset(2026, 12, 1, 3, 0, 0, TimeSpan.Zero));
        public readonly ProjectRegistry Reg;
        public readonly ArtifactStore Art;
        public readonly TaskStore Tasks;
        public readonly ToolBus Bus;
        public readonly Orchestrator Orch;
        public readonly ProjectInfo P, Q;
        public readonly Dictionary<string, Fake> Fakes = [];
        public readonly List<LocalWorker> Workers = [];
        public Guid Role;
        public GrantInfo Grant;

        public World(Dictionary<string, Func<ToolRun, ToolOutcome>>? extra = null)
        {
            Dir = NewDir("world");
            Fakes["test.echo"] = new Fake(r => Out("echo(" + In(r) + ")"));
            Fakes["test.upper"] = new Fake(r => Out(In(r).ToUpperInvariant()));
            Fakes["test.review"] = new Fake(r => Out("review(" + In(r) + ")"));
            Fakes["test.none"] = new Fake(_ => ToolOutcome.Done());
            Fakes["test.throw"] = new Fake(_ => throw new InvalidOperationException("boom"));
            foreach (var (id, run) in extra ?? []) Fakes[id] = new Fake(run);
            Reg = Ok(ProjectRegistry.Open(Path.Combine(Dir, "catalog", "leaf.sqlite"), Clock), "open registry");
            Art = Ok(ArtifactStore.Create(Reg, Dir), "artifact store");
            Tasks = Ok(TaskStore.Create(Reg, Art), "task store");
            var notes = Ok(NoteStore.Create(Reg, Art, Tasks), "note store");
            var search = Ok(SearchIndex.Create(Reg), "search index");
            Bus = Ok(ToolBus.Create(Reg, Art, Tasks, notes, search, Catalog(), Path.Combine(Dir, "work-test")), "bus");
            Orch = Ok(Orchestrator.Create(Reg, Art, Tasks, Bus), "orchestrator");
            var ws = Ok(Reg.CreateWorkspace(Alice, "w"), "workspace");
            P = Ok(Reg.CreateProject(Alice, ws.Id, null, "P"), "P");
            Q = Ok(Reg.CreateProject(Alice, ws.Id, null, "Q"), "Q");
            Grant = Ok(Reg.Grant(Alice, P.Id, Me, GrantAccess.Edit, Clock.Now.AddYears(1)), "grant local-worker");
            Ok(Reg.Grant(Alice, Q.Id, Other, GrantAccess.Edit, Clock.Now.AddYears(1)), "grant worker-9 on Q");
            Role = Ok(Orch.CreateProfile(Alice, P.Id, LocalWorker.RoleName, "the local worker", [.. Fakes.Keys.Order(StringComparer.Ordinal)]), "role").Id;
        }

        /// <summary>The standard tools and the fakes. Each bus gets its own catalog; the fakes are shared.</summary>
        public ToolCatalog Catalog()
        {
            var c = StandardTools.Catalog();
            foreach (var (id, fake) in Fakes)
                Ok(c.Register(M(id, review: id == "test.review", maxOutputs: id == "test.none" ? 0 : 1), fake), "fake " + id);
            return c;
        }

        public LocalWorker Worker(Func<string?>? engine = null)
        {
            var w = Ok(LocalWorker.Create(Dir, Catalog(), new WorkerOptions { Clock = Clock, Poll = TimeSpan.FromMilliseconds(50), EngineCheck = engine }), "worker");
            Workers.Add(w);
            return w;
        }

        /// <summary>A worker whose stores are open on this thread, driven by <see cref="LocalWorker.Tick"/>.</summary>
        public LocalWorker Opened(Func<string?>? engine = null)
        {
            var w = Worker(engine);
            Ok(w.Open(), "open worker");
            return w;
        }

        public ArtifactInfo Text(ProjectId project, string name, string text)
        {
            var staged = Ok(Art.Stage(Alice, project, new StageRequest(name, "text/plain", new MemoryStream(Encoding.UTF8.GetBytes(text)))), "stage " + name);
            return Ok(Art.Finalize(Alice, staged.Id, false), "finalize " + name);
        }

        /// <summary>A READY tool task by alice: one step per tool, each on the same input.</summary>
        public TaskInfo Submit(ProjectId project, ArtifactInfo input, params string[] tools)
        {
            var t = Ok(Bus.Submit(Alice, project, new ToolTaskRequest("tool-test", [.. tools.Select(id => new ToolStep(id, "1.0.0", [Ref(input)]))])), "submit");
            if (t.State != TaskState.Ready) t = Ok(Tasks.MakeReady(Alice, t.Id, t.Revision), "ready");
            return t;
        }

        public TaskInfo Task(TaskId id) => Ok(Tasks.GetTask(Alice, id), "task");

        public string Read(ArtifactId id)
        {
            using var s = Ok(Art.OpenRead(Alice, id), "open " + id);
            using var r = new StreamReader(s, Encoding.UTF8);
            return r.ReadToEnd();
        }

        public void Dispose()
        {
            foreach (var w in Workers) w.Stop(TimeSpan.FromSeconds(10));
            Reg.Dispose();
        }
    }

    private static string PlanJson(string tool, string input, bool review = false) => new JsonObject
    {
        ["schema"] = "leaf.plan/1",
        ["nodes"] = new JsonArray(new JsonObject
        {
            ["id"] = "n1", ["tool"] = tool, ["version"] = "1.0.0", ["inputs"] = new JsonArray(input),
            ["expect"] = review ? new JsonObject { ["outputs"] = 1, ["review"] = true } : new JsonObject { ["outputs"] = 1 },
        }),
    }.ToJsonString();

    // ------------------------------------------------------------------ LW1-LW12

    /// <summary>A plain tool task in a switched-on project is claimed, run and COMPLETED with its output as evidence.</summary>
    private static void LW1Complete()
    {
        using var w = new World();
        var input = w.Text(w.P.Id, "a.txt", "hello");
        var t = w.Submit(w.P.Id, input, "test.echo", "test.upper");
        var worker = w.Opened();
        True(worker.Tick(), "a task was taken");
        var after = w.Task(t.Id);
        Eq(TaskState.Completed, after.State, "state");
        Eq(2, after.Evidence.Count, "evidence: the outputs of both steps");
        var steps = Ok(w.Tasks.GetSteps(Alice, t.Id), "steps");
        Eq("echo(hello)", w.Read(steps[0].Outputs[0]), "step 1 output");
        Eq("HELLO", w.Read(steps[1].Outputs[0]), "step 2 output (from the same input)");
        True(after.Evidence.Contains(steps[0].Outputs[0]) && after.Evidence.Contains(steps[1].Outputs[0]), "evidence is the outputs");
        var calls = Ok(w.Bus.ListCalls(Alice, w.P.Id), "calls");
        True(calls.Count == 2 && calls.All(c => c.WorkerId == Me.ActorId && c.Outcome == "succeeded"), "both calls by local-worker, succeeded");
        var s = worker.Status;
        Eq(WorkerState.Idle, s.State, "idle after");
        Eq(1, s.Completed, "completed count");
        Eq<string?>(null, s.LastError, "no error");
        False(worker.Tick(), "nothing more");
    }

    private static void False(bool v, string what) => True(!v, what);

    /// <summary>B4, B7 A, AGENT-03: an output that must be reviewed, or no output at all, leaves the task in
    /// NEEDS_REVIEW; the worker never approves it.</summary>
    private static void LW2Review()
    {
        using var w = new World();
        var input = w.Text(w.P.Id, "a.txt", "x");
        var review = w.Submit(w.P.Id, input, "test.review");
        var none = w.Submit(w.P.Id, input, "test.none");
        var worker = w.Opened();
        True(worker.Tick() && worker.Tick(), "two tasks taken");
        Eq(TaskState.NeedsReview, w.Task(review.Id).State, "review output waits for a person");
        Eq(TaskState.NeedsReview, w.Task(none.Id).State, "no output is not completed");
        Eq(0, worker.Status.Completed, "nothing counted completed");
        var ev = Ok(w.Tasks.GetTaskEvents(Alice, review.Id), "events");
        False(ev.Any(e => e.ActorId == Me.ActorId && e.NewState == TaskState.Completed), "the worker never moved it to COMPLETED");
    }

    /// <summary>B3 A: only projects where it was turned on. A task in Q (no grant) is never touched; after the
    /// grant on P is revoked (the switch turned off) P's tasks are not taken either.</summary>
    private static void LW3Only()
    {
        using var w = new World();
        var q = w.Submit(w.Q.Id, w.Text(w.Q.Id, "q.txt", "q"), "test.echo");
        var worker = w.Opened();
        False(worker.Tick(), "nothing taken in Q");
        var qt = w.Task(q.Id);
        Eq(TaskState.Ready, qt.State, "Q task still READY");
        Eq<string?>(null, qt.LeaseOwner, "no lease on Q's task");
        Eq(0, w.Fakes["test.echo"].Runs, "tool never ran");
        Ok(w.Reg.Revoke(Alice, w.Grant.Id), "turn off: revoke");
        var p = w.Submit(w.P.Id, w.Text(w.P.Id, "p.txt", "p"), "test.echo");
        False(worker.Tick(), "nothing taken in P once revoked");
        Eq(TaskState.Ready, w.Task(p.Id).State, "P task still READY");
        Eq(WorkerState.Idle, worker.Status.State, "idle");
    }

    /// <summary>B4 A: a workflow node runs through the orchestrator under the role local-worker: QA, evidence, then
    /// COMPLETED, or NEEDS_REVIEW when the node asks for a review. With the role disabled the node fails
    /// (AGENT_PROFILE_DENIED) and the worker goes on.</summary>
    private static void LW4Node()
    {
        using var w = new World();
        var input = w.Text(w.P.Id, "a.txt", "node");
        var run = Ok(w.Orch.Start(Alice, w.P.Id, Ok(Plan.Parse(PlanJson("test.echo", Ref(input))), "plan")), "start");
        var reviewed = Ok(w.Orch.Start(Alice, w.P.Id, Ok(Plan.Parse(PlanJson("test.upper", Ref(input), review: true)), "plan 2")), "start 2");
        var worker = w.Opened();
        True(worker.Tick() && worker.Tick(), "two nodes taken");
        var r1 = Ok(w.Orch.GetRun(Alice, run.Id), "run");
        var r2 = Ok(w.Orch.GetRun(Alice, reviewed.Id), "run 2");
        var n1 = r1.Nodes.Single();
        Eq(true, n1.QaPassed, "QA passed");
        Eq(TaskState.Completed, w.Task(n1.Task!.Value).State, "node completed");
        Eq(TaskState.NeedsReview, w.Task(r2.Nodes.Single().Task!.Value).State, "review node waits");
        var call = Ok(w.Bus.ListCalls(Alice, w.P.Id), "calls").First(c => c.Task == n1.Task);
        Eq(Me.ActorId, call.WorkerId, "run by local-worker");

        Ok(w.Orch.DisableProfile(Alice, w.Role), "disable the role");
        var third = Ok(w.Orch.Start(Alice, w.P.Id, Ok(Plan.Parse(PlanJson("test.echo", Ref(input))), "plan 3")), "start 3");
        True(worker.Tick(), "third node taken");
        var t3 = w.Task(Ok(w.Orch.GetRun(Alice, third.Id), "run 3").Nodes.Single().Task!.Value);
        Eq(TaskState.Failed, t3.State, "refused without the role");
        Same(LeafErrors.AgentProfileDenied, t3.ErrorCode, "error code");
        Same(LeafErrors.AgentProfileDenied, worker.Status.LastError, "status shows it");
    }

    /// <summary>B5 A: while a step runs, the lease is extended (the bus beats every second; the lease would
    /// otherwise end 30 s after the claim).</summary>
    private static void LW5Heartbeat()
    {
        World? world = null;
        DateTimeOffset seen = default, after = default;
        DateTimeOffset? lease = null;
        TaskId? id = null;
        using var w = world = new World(new()
        {
            ["test.slow"] = r =>
            {
                seen = world!.Clock.Now;
                world.Clock.Now = seen.AddSeconds(20);
                Thread.Sleep(1600);
                after = world.Clock.Now;
                lease = world.Task(id!.Value).LeaseUntil;
                return Out("slow(" + In(r) + ")");
            },
        });
        var t = w.Submit(w.P.Id, w.Text(w.P.Id, "a.txt", "s"), "test.slow");
        id = t.Id;
        var worker = w.Opened();
        True(worker.Tick(), "taken");
        Eq(TaskState.Completed, w.Task(t.Id).State, "completed");
        True(lease is { } l && l >= seen.AddSeconds(50), "lease extended while the step ran: " + lease);
        True(after >= seen.AddSeconds(20), "clock moved");
    }

    /// <summary>B5 A: a cancel stops the task before the next step: CANCELLED, the second tool never runs. Asked while
    /// a step runs, the bus keeps nothing of that step (S6.7); asked between steps, the done step is kept.</summary>
    private static void LW6Cancel()
    {
        World? world = null;
        TaskId? id = null;
        using var w = world = new World(new()
        {
            ["test.ask-cancel"] = r =>
            {
                using var second = Ok(ProjectRegistry.Open(Path.Combine(world!.Dir, "catalog", "leaf.sqlite"), world.Clock), "second connection");
                var art = Ok(ArtifactStore.Create(second, world.Dir), "art");
                var tasks = Ok(TaskStore.Create(second, art), "tasks");
                Ok(tasks.RequestCancel(Alice, id!.Value), "request cancel");
                return Out("asked(" + In(r) + ")");
            },
        });
        var t = w.Submit(w.P.Id, w.Text(w.P.Id, "a.txt", "c"), "test.ask-cancel", "test.echo");
        id = t.Id;
        var worker = w.Opened();
        True(worker.Tick(), "taken");
        var after = w.Task(t.Id);
        Eq(TaskState.Cancelled, after.State, "cancelled (" + worker.Status.LastError + " " + worker.Status.LastErrorDetail + ")");
        Eq(0, w.Fakes["test.echo"].Runs, "second step never ran");
        var steps = Ok(w.Tasks.GetSteps(Alice, t.Id), "steps");
        True(!steps[0].Done && !steps[1].Done, "asked during the step: the bus keeps nothing of it");
        Eq(0, worker.Status.Completed, "not completed");

        // Asked between steps: the first step is kept, the second never starts.
        var t2 = w.Submit(w.P.Id, w.Text(w.P.Id, "b.txt", "d"), "test.upper", "test.echo");
        var lease = Ok(w.Tasks.Claim(Me, t2.Id, t2.Revision), "claim");
        Eq("succeeded", Ok(w.Bus.RunStep(Me, lease, 0), "first step").Outcome, "first step ran");
        Ok(w.Tasks.RequestCancel(Alice, t2.Id), "request cancel");
        worker.Process(lease);
        Eq(TaskState.Cancelled, w.Task(t2.Id).State, "cancelled between steps");
        var steps2 = Ok(w.Tasks.GetSteps(Alice, t2.Id), "steps 2");
        True(steps2[0].Done && !steps2[1].Done, "first step kept, second not run");
        Eq(0, w.Fakes["test.echo"].Runs, "second tool never ran");
        False(Ok(w.Bus.ListCalls(Alice, w.P.Id), "calls").Any(c => c.Task == t2.Id && c.Step == 1), "the worker stopped before asking the bus");
    }

    /// <summary>B5 A: a lease that ran out (a worker that went away) is found by the sweep: the Safe task is READY
    /// again and the worker then runs it to the end.</summary>
    private static void LW7Sweep()
    {
        using var w = new World();
        var t = w.Submit(w.P.Id, w.Text(w.P.Id, "a.txt", "lost"), "test.echo");
        var lost = Ok(w.Tasks.Claim(Me, t.Id, t.Revision), "claimed by a worker that then went away");
        Eq(TaskState.Running, w.Task(t.Id).State, "running");
        w.Clock.Now = w.Clock.Now.AddSeconds(31);
        var worker = w.Opened();
        True(worker.Tick(), "swept, then taken");
        var after = w.Task(t.Id);
        Eq(TaskState.Completed, after.State, "completed");
        Eq(2, after.AttemptNumber, "second attempt");
        var attempts = Ok(w.Tasks.GetAttempts(Alice, t.Id), "attempts");
        Eq("worker_lost", attempts.First(a => a.Number == 1).Outcome, "first attempt lost");
        True(worker.Status.LastSweep is not null, "sweep time shown");
        True(lost.Token != Guid.Empty, "lease");
    }

    /// <summary>TASK-03: a task stopped half way (first step done, then the worker went away) and run again after the
    /// sweep gives the same result as a run that was never stopped.</summary>
    private static void LW8Again()
    {
        using var w = new World();
        var input = w.Text(w.P.Id, "a.txt", "same");
        var clean = w.Submit(w.P.Id, input, "test.echo", "test.upper");
        var broken = w.Submit(w.P.Id, input, "test.echo", "test.upper");
        var worker = w.Opened();
        // The broken one: claimed, first step run, then nothing (the worker went away).
        var b = w.Task(broken.Id);
        var lease = Ok(w.Tasks.Claim(Me, b.Id, b.Revision), "claim broken");
        var first = Ok(w.Bus.RunStep(Me, lease, 0), "first step");
        Eq("succeeded", first.Outcome, "first step ran");
        True(worker.Tick(), "clean one taken");
        w.Clock.Now = w.Clock.Now.AddSeconds(31);
        worker.SweepNow();
        True(worker.Tick(), "broken one taken again");
        var c = w.Task(clean.Id);
        var a = w.Task(broken.Id);
        Eq(TaskState.Completed, c.State, "clean completed");
        Eq(TaskState.Completed, a.State, "again completed");
        string Last(TaskId id) => w.Read(Ok(w.Tasks.GetSteps(Alice, id), "steps")[^1].Outputs[0]);
        Eq(Last(clean.Id), Last(broken.Id), "same result");
        Eq("SAME", Last(broken.Id), "result");
    }

    /// <summary>TASK-02: two workers asking at once: the task is done once.</summary>
    private static void LW9Race()
    {
        using var w = new World();
        var t = w.Submit(w.P.Id, w.Text(w.P.Id, "a.txt", "race"), "test.echo");
        var a = w.Opened();
        var b = w.Opened();
        using var go = new ManualResetEventSlim(false);
        bool ta = false, tb = false;
        var x = new Thread(() => { go.Wait(); ta = a.Tick(); });
        var y = new Thread(() => { go.Wait(); tb = b.Tick(); });
        x.Start();
        y.Start();
        go.Set();
        True(x.Join(20000) && y.Join(20000), "both finished");
        Eq(1, (ta ? 1 : 0) + (tb ? 1 : 0), "exactly one took it");
        Eq(1, w.Fakes["test.echo"].Runs, "tool ran once");
        Eq(TaskState.Completed, w.Task(t.Id).State, "completed");
        Eq(1, Ok(w.Bus.ListCalls(Alice, w.P.Id), "calls").Count, "one call");
    }

    /// <summary>B4 A: the running worker (its own thread and connection) does one task at a time and all of them.</summary>
    private static void LW10One()
    {
        int now = 0, max = 0;
        using var w = new World(new()
        {
            ["test.count"] = r =>
            {
                int n = Interlocked.Increment(ref now);
                lock (Results) max = Math.Max(max, n);
                Thread.Sleep(120);
                Interlocked.Decrement(ref now);
                return Out("count(" + In(r) + ")");
            },
        });
        var ids = Enumerable.Range(0, 4).Select(i => w.Submit(w.P.Id, w.Text(w.P.Id, "a" + i + ".txt", "t" + i), "test.count").Id).ToList();
        var worker = w.Worker();
        worker.Start();
        Wait(() => ids.All(id => w.Task(id).State == TaskState.Completed), "all four completed");
        Eq(1, max, "never two at once");
        Wait(() => worker.Status.State == WorkerState.Idle, "idle again");
        Eq(4, worker.Status.Completed, "completed count");
        True(worker.Stop(TimeSpan.FromSeconds(5)), "stopped");
        Eq(WorkerState.Stopped, worker.Status.State, "stopped state");
        False(worker.Running, "thread ended");
    }

    /// <summary>B5 A: closing the program asks the worker to stop; it finishes the step it is on, does not start the
    /// next one, and is gone within 5 s. The task keeps its lease; once it ran out, a new worker's sweep finds it and
    /// finishes it. An idle worker stops at once.</summary>
    private static void LW11Stop()
    {
        using var started = new ManualResetEventSlim(false);
        using var w = new World(new()
        {
            ["test.slow"] = r =>
            {
                started.Set();
                Thread.Sleep(1500);
                return Out("slow(" + In(r) + ")");
            },
        });
        var idle = w.Worker();
        idle.Start();
        Wait(() => idle.Status.State == WorkerState.Idle, "idle worker opened");
        var sw = Stopwatch.StartNew();
        True(idle.Stop(TimeSpan.FromSeconds(5)), "idle stop");
        True(sw.Elapsed.TotalSeconds < 1, "idle worker stops at once: " + sw.Elapsed.TotalSeconds);

        var t = w.Submit(w.P.Id, w.Text(w.P.Id, "a.txt", "stop"), "test.slow", "test.echo");
        var worker = w.Worker();
        worker.Start();
        True(started.Wait(20000), "first step started");
        Eq(WorkerState.Working, worker.Status.State, "working");
        Eq<TaskId?>(t.Id, worker.Status.Task, "on the task");
        sw.Restart();
        True(worker.Stop(TimeSpan.FromSeconds(5)), "stopped within 5 s");
        True(sw.Elapsed.TotalSeconds < 5, "within 5 s");
        False(worker.Running, "thread ended");
        Eq(0, w.Fakes["test.echo"].Runs, "next step not started");
        var mid = w.Task(t.Id);
        Eq(TaskState.Running, mid.State, "still running (leased)");
        Eq(1, mid.ProgressDone, "first step done");

        w.Clock.Now = w.Clock.Now.AddSeconds(31);
        var next = w.Worker();
        next.Start();
        Wait(() => w.Task(t.Id).State == TaskState.Completed, "finished by the next worker");
        Eq(2, w.Task(t.Id).AttemptNumber, "after the sweep");
    }

    /// <summary>B7 A: a tool that throws fails its task (TOOL_FAILED) and the worker goes on with the next one; an
    /// engine check that throws or reports a problem shows in the status. The source scan: no network, shell or
    /// process words, no error-code strings, threads only in LocalWorker.cs.</summary>
    private static void LW12Exceptions()
    {
        int checks = 0;
        using var w = new World();
        var input = w.Text(w.P.Id, "a.txt", "e");
        var bad = w.Submit(w.P.Id, input, "test.throw");
        var good = w.Submit(w.P.Id, input, "test.echo");
        var worker = w.Worker(() => Interlocked.Increment(ref checks) == 1 ? throw new IOException("x") : "engine_not_found");
        worker.Start();
        Wait(() => w.Task(good.Id).State == TaskState.Completed, "next task done");
        var b = w.Task(bad.Id);
        Eq(TaskState.Failed, b.State, "thrown: failed");
        Same(LeafErrors.ToolFailed, b.ErrorCode, "a throwing tool fails its task");
        var s = worker.Status;
        Same(LeafErrors.ToolFailed, s.LastError, "last error shown");
        True(s.LastErrorDetail?.StartsWith("exception:", StringComparison.Ordinal) == true, "detail: " + s.LastErrorDetail);
        Eq(1, s.Failed, "failed count");
        Eq("exception:ioexception", s.Engine, "engine check that threw");
        worker.Stop(TimeSpan.FromSeconds(5));
        var second = w.Opened(() => "engine_not_found");
        second.SweepNow();
        Eq("engine_not_found", second.Status.Engine, "engine problem shown");

        // The worker itself throws on one task: that task fails (TOOL_FAILED), the next one is done.
        var boom = w.Submit(w.P.Id, input, "test.echo");
        var after = w.Submit(w.P.Id, input, "test.upper");
        second.Probe = t => { if (t.Id == boom.Id) throw new InvalidOperationException("worker bug"); };
        True(second.Tick() && second.Tick(), "both taken");
        var bt = w.Task(boom.Id);
        Eq(TaskState.Failed, bt.State, "worker exception: failed");
        Same(LeafErrors.ToolFailed, bt.ErrorCode, "worker exception fails its task");
        Eq("exception:InvalidOperationException", second.Status.LastErrorDetail, "recorded");
        Eq(TaskState.Completed, w.Task(after.Id).State, "the next task done");
        second.Probe = null;

        // A lease the store no longer knows (another token): recorded, nothing else changes, the worker goes on.
        var t = w.Submit(w.P.Id, input, "test.echo");
        var held = Ok(w.Tasks.Claim(Me, t.Id, t.Revision), "claim");
        second.Process(held with { Token = Guid.NewGuid() });
        True(second.Status.LastError is not null, "recorded");
        second.Process(held);
        Eq(TaskState.Completed, w.Task(t.Id).State, "the real lease still works");

        // Source scan.
        if (_repo.Length == 0) throw new Failed("repo not found");
        string dir = Path.Combine(_repo, "app", "Leaf.Worker");
        var files = Directory.GetFiles(dir, "*.cs", SearchOption.TopDirectoryOnly);
        True(files.Length > 0, "sources");
        string[] banned =
        [
            "Http" + "Client", "Web" + "Client", "Web" + "Request", "Sock" + "et", "Tcp" + "Client", "Dns.", "System.Net",
            "Process" + ".Start", "ProcessStart" + "Info", "cmd" + ".exe", "power" + "shell", "File.Delete", "Directory.Delete",
            "Dispatcher", "Avalonia", "System.Timers", "Task.Run",
        ];
        foreach (var f in files)
        {
            string text = File.ReadAllText(f);
            foreach (var word in banned) False(text.Contains(word, StringComparison.Ordinal), Path.GetFileName(f) + " has " + word);
            True(Regex.Matches(text, "\"[A-Z][A-Z0-9]*(_[A-Z0-9]+)+\"").Count == 0, Path.GetFileName(f) + ": an error-code string");
            if (Path.GetFileName(f) != "LocalWorker.cs") False(text.Contains("new Thread(", StringComparison.Ordinal), "threads only in LocalWorker.cs");
        }
        string csproj = File.ReadAllText(Path.Combine(dir, "Leaf.Worker.csproj"));
        False(csproj.Contains("PackageReference", StringComparison.Ordinal), "no packages");
        False(csproj.Contains("Avalonia", StringComparison.Ordinal) || csproj.Contains("Dsp.UI", StringComparison.Ordinal), "no user interface");
    }
}
