using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Search;
using Leaf.Tasks;
using Leaf.Tools;

namespace Leaf.Agents.Tests;

/// <summary>S6.8 AG1-AG14 (spec 4.3). Usage: Leaf.Agents.Tests [--repo &lt;root&gt;] [--evidence &lt;folder&gt;]
/// [--only &lt;prefix&gt;]. Prints "AGENTS TESTS: n passed, m failed, t total"; exit 0 only when nothing failed.
/// Everything is in one new temporary folder, removed at the end. Error codes are compared as
/// <see cref="LeafErrors"/> objects, never as text.</summary>
internal static partial class Program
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
    private static readonly JsonObject Evidence = [];
    private static string _repo = "", _temp = "";
    private static int _n;

    private static readonly ActorContext Alice = ActorContext.Create("alice", ActorType.User).Value;
    private static readonly ActorContext Bob = ActorContext.Create("bob", ActorType.User).Value;
    private static readonly ActorContext Agent = ActorContext.Create("agent-a", ActorType.Agent).Value;
    private static readonly ActorContext AgentB = ActorContext.Create("agent-b", ActorType.Agent).Value;
    private static readonly ActorContext Reader = ActorContext.Create("agent-r", ActorType.Agent).Value;
    private static readonly ActorContext Stranger = ActorContext.Create("agent-x", ActorType.Agent).Value;
    private static readonly ActorContext Guest = ActorContext.Create("guest-1", ActorType.Guest).Value;
    private static readonly ActorContext Worker = ActorContext.Create("worker-1", ActorType.ServiceWorker).Value;
    private static readonly ActorContext Worker2 = ActorContext.Create("worker-2", ActorType.ServiceWorker).Value;

    private static int Main(string[] args)
    {
        _repo = Arg(args, "--repo") ?? FindRepo();
        string? evidence = Arg(args, "--evidence"), only = Arg(args, "--only");
        _temp = Path.Combine(Path.GetTempPath(), "LeafStudio-test-ai-agents-" + Guid.NewGuid().ToString("N")[..10]);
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
            Run("AG1-schema-upgrade", AG1Upgrade);
            Run("AG2-plan-format", AG2Plan);
            Run("AG3-dependency-order", AG3Order);
            Run("AG4-roles-only-narrow", AG4Roles);
            Run("AG5-injected-instructions", AG5Injected);
            Run("AG6-qa-evidence", AG6Qa);
            Run("AG7-packet-contents", AG7Packet);
            Run("AG8-accept-permissions", AG8Permissions);
            Run("AG9-accept-changed-data", AG9Changed);
            Run("AG10-only-unfinished", AG10Unfinished);
            Run("AG11-lease-held", AG11Lease);
            Run("AG12-failure-retry", AG12Retry);
            Run("AG13-mvp-c", AG13MvpC);
            Run("AG14-source-scan", AG14Source);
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
                ["schema"] = "leaf.agents-tests/1",
                ["results"] = new JsonArray([.. Results.Select(r => (JsonNode)new JsonObject
                    { ["name"] = r.Name, ["pass"] = r.Pass, ["detail"] = r.Detail, ["seconds"] = Math.Round(r.Seconds, 3) })]),
                ["mvp_c"] = Evidence.DeepClone(),
            };
            File.WriteAllText(Path.Combine(evidence, "agents_tests.json"), json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        Console.WriteLine($"AGENTS TESTS: {pass} passed, {fail} failed, {Results.Count} total");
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

    private static void Code<T>(LeafError expected, Result<T> r, string what, string? detail = null)
    {
        if (r.Ok) throw new Failed($"{what}: expected {expected.Code}, got OK");
        if (!ReferenceEquals(r.Failure!.Error, expected)) throw new Failed($"{what}: expected {expected.Code}, got {r.Failure}");
        if (detail is not null && r.Failure.Detail != detail) throw new Failed($"{what}: expected detail {detail}, got {r.Failure.Detail}");
    }

    private static void Throws(Action a, string what)
    {
        try { a(); }
        catch (Exception) { return; }
        throw new Failed(what + ": expected the database to refuse it");
    }

    private static string NewDir(string name)
    {
        string dir = Path.Combine(_temp, name + "-" + ++_n);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string G<T>(T id) where T : struct, ILeafId<T> => LeafIds.Format(id);

    private static string Ref(ArtifactInfo a) => "artifact:" + G(a.Id);

    private static string Ref(ArtifactId a) => "artifact:" + G(a);

    // ------------------------------------------------------------------ plans

    private static JsonArray Arr(params string[] items) => new([.. items.Select(s => (JsonNode?)JsonValue.Create(s))]);

    /// <summary>A plan node as JSON: one output by default, checked as text.</summary>
    private static JsonObject N(string id, string tool, string[]? inputs = null, string[]? deps = null, JsonObject? parameters = null,
        JsonObject? expect = null, string version = "1.0.0")
    {
        var o = new JsonObject { ["id"] = id, ["tool"] = tool, ["version"] = version };
        if (inputs is not null) o["inputs"] = Arr(inputs);
        if (parameters is not null) o["parameters"] = parameters;
        if (deps is not null) o["depends_on"] = Arr(deps);
        o["expect"] = expect ?? E();
        return o;
    }

    private static JsonObject E(int? outputs = 1, string[]? types = null, bool review = false, long? min = null)
    {
        var o = new JsonObject();
        if (outputs is not null) o["outputs"] = outputs;
        if (types is not null) o["media_types"] = Arr(types);
        if (min is not null) o["min_bytes"] = min;
        if (review) o["review"] = true;
        return o;
    }

    private static string PlanJson(params JsonObject[] nodes) =>
        new JsonObject { ["schema"] = "leaf.plan/1", ["nodes"] = new JsonArray([.. nodes]) }.ToJsonString();

    private static WorkflowPlan Flow(params JsonObject[] nodes) => Ok(Plan.Parse(PlanJson(nodes)), "plan");

    private static NodeStatus Node(RunInfo run, string id) => run.Nodes.First(n => n.NodeId == id);

    // ------------------------------------------------------------------ fake tools (only in the tests' catalogs)

    private sealed class Fake(Func<ToolRun, ToolOutcome> run) : IToolAdapter
    {
        public int Runs;
        public ToolOutcome Run(ToolRun r)
        {
            Interlocked.Increment(ref Runs);
            return run(r);
        }
    }

    private static ToolManifest M(string id, ToolPermission[] permissions, RiskTier risk = RiskTier.Low, Idempotency idem = Idempotency.Safe,
        int maxOutputs = 1, int minIn = 0, int maxIn = 1, ParamField[]? parameters = null, string resource = "cpu")
    {
        var d = ToolDescriptor.Create(id, "1.0.0", risk, permissions, resource, idem, 60);
        if (!d.Ok) throw new Failed("fake tool " + id + ": " + d.Failure);
        return new ToolManifest(d.Value, new InputSchema(minIn, maxIn, null, parameters ?? []),
            new OutputSchema(maxOutputs, maxOutputs == 0 ? [] : ["text/plain"], 1 << 20, false), new DataHandling(), "test tool " + id);
    }

    private static readonly ToolPermission[] ReadCreate = [ToolPermission.Read, ToolPermission.Create];

    private static string In(ToolRun r, int i) => Encoding.UTF8.GetString(r.Artifacts[i].Content);

    private static ToolOutcome Out(string text) => ToolOutcome.Done(new ToolOutput("out.txt", "text/plain", Encoding.UTF8.GetBytes(text)));

    private static readonly ParamField[] TextParams =
        [new ParamField("part", ParamType.Int, Min: 1, Max: 99), new ParamField("note", ParamType.String, MaxLength: 200)];

    /// <summary>A world in its own folder: alice's workspace with projects P and Q; agent-a, agent-b, worker-1 and
    /// worker-2 have Edit on P, agent-r and guest-1 Read; bob and agent-x nothing. The stores, a bus with the standard
    /// tools and the fake tools, and the orchestrator.</summary>
    private sealed class World : IDisposable
    {
        public readonly string Dir, DbFile, Data, Work, Export, Sources;
        public readonly Clock Clock = new(new DateTimeOffset(2026, 11, 30, 3, 0, 0, TimeSpan.Zero));
        public ProjectRegistry Reg = null!;
        public ArtifactStore Art = null!;
        public TaskStore Tasks = null!;
        public NoteStore Notes = null!;
        public SearchIndex Search = null!;
        public ToolBus Bus = null!;
        public Orchestrator Orch = null!;
        public ProjectInfo P = null!, Q = null!;
        public RootInfo ExportRoot = null!, SourceRoot = null!;
        public Fake Flaky = null!, Never = null!;

        public static readonly string[] AllTools =
            ["test.extract", "test.translate", "test.join", "test.proof", "test.empty", "test.binary", "test.flaky", "test.never", "test.fail", "leaf.artifact-export"];

        public World()
        {
            Dir = NewDir("world");
            DbFile = Path.Combine(Dir, "catalog", "leaf.sqlite");
            Data = Path.Combine(Dir, "data");
            Work = Path.Combine(Dir, "work");
            Export = Path.Combine(Dir, "export");
            Sources = Path.Combine(Dir, "sources");
            Directory.CreateDirectory(Export);
            Directory.CreateDirectory(Sources);
            Reg = Ok(ProjectRegistry.Open(DbFile, Clock), "open registry");
            Art = Ok(ArtifactStore.Create(Reg, Data), "artifact store");
            Tasks = Ok(TaskStore.Create(Reg, Art), "task store");
            Notes = Ok(NoteStore.Create(Reg, Art, Tasks), "note store");
            Search = Ok(SearchIndex.Create(Reg), "search index");
            var ws = Ok(Reg.CreateWorkspace(Alice, "w"), "workspace");
            P = Ok(Reg.CreateProject(Alice, ws.Id, null, "P"), "P");
            Q = Ok(Reg.CreateProject(Alice, ws.Id, null, "Q"), "Q");
            var until = Clock.Now.AddYears(5);
            foreach (var a in new[] { Agent, AgentB, Worker, Worker2 }) Ok(Reg.Grant(Alice, P.Id, a, GrantAccess.Edit, until), "grant " + a.ActorId);
            Ok(Reg.Grant(Alice, P.Id, Reader, GrantAccess.Read, until), "grant reader");
            Ok(Reg.Grant(Alice, P.Id, Guest, GrantAccess.Read, until), "grant guest");
            ExportRoot = Ok(Reg.RegisterRoot(Alice, P.Id, Export, RootAccess.ReadWrite), "export root");
            SourceRoot = Ok(Reg.RegisterRoot(Alice, P.Id, Sources, RootAccess.Read), "source root");
            int flakyRuns = 0, neverRuns = 0;
            Flaky = new Fake(r => Interlocked.Increment(ref flakyRuns) == 1 ? ToolOutcome.Fail(LeafErrors.ToolFailed, "first_try", 3) : Out("flaky(" + In(r, 0) + ")"));
            Never = new Fake(r => Interlocked.Increment(ref neverRuns) == 1 ? ToolOutcome.Fail(LeafErrors.ToolFailed, "first_try") : Out("never(" + In(r, 0) + ")"));
            var catalog = StandardTools.Catalog();
            var fakes = new (ToolManifest, IToolAdapter)[]
            {
                (M("test.extract", ReadCreate, minIn: 1), new Fake(r => Out("extract(" + In(r, 0) + ")"))),
                (M("test.translate", ReadCreate, minIn: 1, parameters: TextParams), new Fake(r =>
                    Out("translated" + (r.Parameters["part"] is { } p ? "#" + p.ToJsonString() : "") + "(" + In(r, 0) + ")"))),
                (M("test.join", ReadCreate, minIn: 1, maxIn: 4), new Fake(r => Out(string.Join("|", r.Artifacts.Select(a => Encoding.UTF8.GetString(a.Content)))))),
                (M("test.proof", ReadCreate, minIn: 1, maxIn: 4), new Fake(r => Out("proofed(" + string.Join("|", r.Artifacts.Select(a => Encoding.UTF8.GetString(a.Content))) + ")"))),
                (M("test.empty", ReadCreate, parameters: TextParams), new Fake(_ => ToolOutcome.Done(new ToolOutput("empty.txt", "text/plain", [])))),
                (M("test.binary", ReadCreate), new Fake(_ => ToolOutcome.Done(new ToolOutput("bad.txt", "text/plain", [0xFF, 0xFE, 0x41])))),
                (M("test.flaky", ReadCreate, minIn: 1), Flaky),
                (M("test.never", ReadCreate, idem: Idempotency.NeverRetry, minIn: 1), Never),
                (M("test.fail", ReadCreate, maxIn: 1), new Fake(_ => ToolOutcome.Fail(LeafErrors.ToolFailed, "always", 2, "run it with token=abcd1234secretvalue"))),
                (M("test.shell", [ToolPermission.Read, ToolPermission.Shell], RiskTier.High, Idempotency.CheckFirst, maxOutputs: 0), new Fake(_ => ToolOutcome.Done())),
            };
            foreach (var (m, a) in fakes) Ok(catalog.Register(m, a), "fake " + m.ToolId);
            Bus = Ok(ToolBus.Create(Reg, Art, Tasks, Notes, Search, catalog, Work), "bus");
            Orch = Ok(Orchestrator.Create(Reg, Art, Tasks, Bus), "orchestrator");
        }

        public ArtifactInfo Make(ProjectId project, string name, string media, byte[] content, params ProvenanceLink[] links)
        {
            var staged = Ok(Art.Stage(Alice, project, new StageRequest(name, media, new MemoryStream(content), Provenance: links)), "stage " + name);
            return Ok(Art.Finalize(Alice, staged.Id, false), "finalize " + name);
        }

        public ArtifactInfo MakeText(string name, string text) => Make(P.Id, name, "text/plain", Encoding.UTF8.GetBytes(text));

        public string Text(ArtifactId id)
        {
            using var s = Ok(Art.OpenRead(Alice, id), "open " + id);
            using var r = new StreamReader(s, Encoding.UTF8);
            return r.ReadToEnd();
        }

        public Guid Profile(string name, params string[] tools) => Ok(Orch.CreateProfile(Alice, P.Id, name, "role " + name, tools), "profile " + name).Id;

        /// <summary>The worker claims and runs nodes until nothing it may take is ready.</summary>
        public List<NodeRun> Drive(ActorContext worker, Guid profile, int max = 20)
        {
            var done = new List<NodeRun>();
            for (int i = 0; i < max; i++)
            {
                var lease = Ok(Tasks.ClaimNext(worker, ["cpu", "io"]), "claim next");
                if (lease is null) break;
                done.Add(Ok(Orch.RunNode(worker, lease, profile), "run node"));
            }
            return done;
        }

        public Lease Claim(ActorContext worker, TaskId task)
        {
            var t = Ok(Tasks.GetTask(Alice, task), "task");
            return Ok(Tasks.Claim(worker, task, t.Revision), "claim");
        }

        public RunInfo Run(RunId run) => Ok(Orch.GetRun(Alice, run), "run");

        public int TaskCount() => int.Parse(Reg.Connection.Scalar("SELECT count(*) FROM tasks")!, System.Globalization.CultureInfo.InvariantCulture);

        public int CallsOf(TaskId task) =>
            int.Parse(Reg.Connection.Scalar("SELECT count(*) FROM tool_calls WHERE task_id = ?", G(task))!, System.Globalization.CultureInfo.InvariantCulture);

        public void Dispose() => Reg.Dispose();
    }
}
