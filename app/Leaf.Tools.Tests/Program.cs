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
using Leaf.Tools.Ocr;

namespace Leaf.Tools.Tests;

/// <summary>S6.7 TL1-TL14 (spec 4.3). Usage: Leaf.Tools.Tests [--repo &lt;root&gt;] [--evidence &lt;folder&gt;]
/// [--only &lt;prefix&gt;]. Prints "TOOLS TESTS: n passed, m failed, t total"; exit 0 only when nothing failed.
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
    private static readonly JsonObject Measures = [];
    private static string _repo = "", _temp = "";
    private static int _n;

    private static readonly ActorContext Alice = ActorContext.Create("alice", ActorType.User).Value;
    private static readonly ActorContext Bob = ActorContext.Create("bob", ActorType.User).Value;
    private static readonly ActorContext Agent = ActorContext.Create("agent-a", ActorType.Agent).Value;
    private static readonly ActorContext Reader = ActorContext.Create("agent-r", ActorType.Agent).Value;
    private static readonly ActorContext Stranger = ActorContext.Create("agent-x", ActorType.Agent).Value;
    private static readonly ActorContext Guest = ActorContext.Create("guest-1", ActorType.Guest).Value;
    private static readonly ActorContext Worker = ActorContext.Create("worker-1", ActorType.ServiceWorker).Value;
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj << >> endobj\ntrailer << >>\n%%EOF\n");

    private static int Main(string[] args)
    {
        _repo = Arg(args, "--repo") ?? FindRepo();
        string? evidence = Arg(args, "--evidence"), only = Arg(args, "--only");
        _temp = Path.Combine(Path.GetTempPath(), "LeafStudio-test-ai-tools-" + Guid.NewGuid().ToString("N")[..10]);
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
            Run("TL1-schema-upgrade", TL1Upgrade);
            Run("TL2-manifest", TL2Manifest);
            Run("TL3-unauthorised-denied", TL3Denied);
            Run("TL4-shell-send-never", TL4Never);
            Run("TL5-approval", TL5Approval);
            Run("TL6-injected-instructions", TL6Injected);
            Run("TL7-revoke-stops", TL7Revoke);
            Run("TL8-inputs-checked", TL8Inputs);
            Run("TL9-outputs-checked", TL9Outputs);
            Run("TL10-export-adapters", TL10Export);
            Run("TL11-ocr-adapter", TL11Ocr);
            Run("TL12-cache", TL12Cache);
            Run("TL13-timeout-cancel-fail", TL13Failures);
            Run("TL14-source-scan", TL14Source);
            Run("TL15-note-export-word", TL15NoteExportWord);
            Run("TL16-note-export-inputs", TL16NoteExportInputs);
            Run("TL17-note-export-excel", TL17NoteExportExcel);
            Run("TL18-note-export-source", TL18NoteExportSource);
            Run("TL19-markdown-blocks", TL19MarkdownBlocks);
            Run("TL20-office-from-answer", TL20OfficeFromAnswer);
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
                ["schema"] = "leaf.tools-tests/1",
                ["results"] = new JsonArray([.. Results.Select(r => (JsonNode)new JsonObject
                    { ["name"] = r.Name, ["pass"] = r.Pass, ["detail"] = r.Detail, ["seconds"] = Math.Round(r.Seconds, 3) })]),
                ["baseline"] = Measures.DeepClone(),
            };
            File.WriteAllText(Path.Combine(evidence, "tools_tests.json"), json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        if (Measures.Count > 0) Console.WriteLine("  baseline: " + Measures.ToJsonString());
        Console.WriteLine($"TOOLS TESTS: {pass} passed, {fail} failed, {Results.Count} total");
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

    /// <summary>A decision that was a refusal with this error (and detail).</summary>
    private static ToolDecision Denied(Result<ToolDecision> r, LeafError expected, string? detail, string what)
    {
        var d = Ok(r, what);
        True(!d.Allowed && d.Denied is not null, what + ": expected a refusal, got allowed");
        if (!ReferenceEquals(d.Denied!.Error, expected)) throw new Failed($"{what}: expected {expected.Code}, got {d.Denied}");
        if (detail is not null && d.Denied.Detail != detail) throw new Failed($"{what}: expected detail {detail}, got {d.Denied.Detail}");
        return d;
    }

    private static ToolDecision Allowed(Result<ToolDecision> r, string what)
    {
        var d = Ok(r, what);
        if (!d.Allowed) throw new Failed($"{what}: expected allowed, got {d.Denied}");
        return d;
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

    private static JsonObject J(string json) => (JsonObject)JsonNode.Parse(json)!;

    private static NoteBlock Para(string text) => NoteBlock.Of("paragraph", new JsonObject { ["text"] = text });

    private static NoteBlock B(string kind, string data) => NoteBlock.Of(kind, J(data));

    private static BlockDocument Doc(params NoteBlock[] blocks) => new(blocks);

    private static string G<T>(T id) where T : struct, ILeafId<T> => LeafIds.Format(id);

    private static string Ref(ArtifactInfo a) => "artifact:" + G(a.Id);

    private static string Sha(byte[] b) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(b));

    private static string Text(ArtifactStore art, ArtifactId id)
    {
        using var s = Ok(art.OpenRead(Alice, id), "open " + id);
        using var r = new StreamReader(s, Encoding.UTF8);
        return r.ReadToEnd();
    }

    private static string NoteParams(NoteInfo n, string format) => new JsonObject { ["note"] = G(n.Id), ["format"] = format }.ToJsonString();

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
        int timeout = 60, int maxOutputs = 1, string[]? outputTypes = null, long maxBytes = 1 << 20, bool review = false, bool keepsLog = true,
        bool cacheable = false, int minIn = 0, int maxIn = 1, string[]? inputTypes = null, ParamField[]? parameters = null, string resource = "cpu")
    {
        var d = ToolDescriptor.Create(id, "1.0.0", risk, permissions, resource, idem, timeout);
        if (!d.Ok) throw new Failed("fake tool " + id + ": " + d.Failure);
        return new ToolManifest(d.Value, new InputSchema(minIn, maxIn, inputTypes, parameters ?? []),
            new OutputSchema(maxOutputs, maxOutputs == 0 ? [] : outputTypes ?? ["text/plain"], maxBytes, review),
            new DataHandling(KeepsLog: keepsLog, Cacheable: cacheable), "test tool " + id);
    }

    private static ToolOutcome OneText(string text, string name = "out.txt") => ToolOutcome.Done(new ToolOutput(name, "text/plain", Encoding.UTF8.GetBytes(text)));

    private static readonly ToolPermission[] ReadCreate = [ToolPermission.Read, ToolPermission.Create];

    /// <summary>A world in its own folder: alice's workspace with projects P and Q; agent-a and worker-1 have Edit on P,
    /// agent-r and guest-1 Read; bob and agent-x nothing. The stores, the search index and a bus with the standard tools,
    /// OCR, and the fake tools given.</summary>
    private sealed class World : IDisposable
    {
        public readonly string Dir, DbFile, Data, Work, Export;
        public readonly Clock Clock = new(new DateTimeOffset(2026, 11, 30, 3, 0, 0, TimeSpan.Zero));
        public ProjectRegistry Reg = null!;
        public ArtifactStore Art = null!;
        public TaskStore Tasks = null!;
        public NoteStore Notes = null!;
        public SearchIndex Search = null!;
        public ToolBus Bus = null!;
        public ProjectInfo P = null!, Q = null!;
        public GrantInfo AgentGrant = null!, WorkerGrant = null!, ReaderGrant = null!;
        public RootInfo ExportRoot = null!;

        public World(string? tesseract = null, params (ToolManifest Manifest, IToolAdapter Adapter)[] fakes)
        {
            Dir = NewDir("world");
            DbFile = Path.Combine(Dir, "catalog", "leaf.sqlite");
            Data = Path.Combine(Dir, "data");
            Work = Path.Combine(Dir, "work");
            Export = Path.Combine(Dir, "export");
            Directory.CreateDirectory(Export);
            Reg = Ok(ProjectRegistry.Open(DbFile, Clock), "open registry");
            Art = Ok(ArtifactStore.Create(Reg, Data), "artifact store");
            Tasks = Ok(TaskStore.Create(Reg, Art), "task store");
            Notes = Ok(NoteStore.Create(Reg, Art, Tasks), "note store");
            Search = Ok(SearchIndex.Create(Reg), "search index");
            var ws = Ok(Reg.CreateWorkspace(Alice, "w"), "workspace");
            P = Ok(Reg.CreateProject(Alice, ws.Id, null, "P"), "P");
            Q = Ok(Reg.CreateProject(Alice, ws.Id, null, "Q"), "Q");
            var until = Clock.Now.AddYears(5);
            AgentGrant = Ok(Reg.Grant(Alice, P.Id, Agent, GrantAccess.Edit, until), "grant agent");
            WorkerGrant = Ok(Reg.Grant(Alice, P.Id, Worker, GrantAccess.Edit, until), "grant worker");
            ReaderGrant = Ok(Reg.Grant(Alice, P.Id, Reader, GrantAccess.Read, until), "grant reader");
            Ok(Reg.Grant(Alice, P.Id, Guest, GrantAccess.Read, until), "grant guest");
            ExportRoot = Ok(Reg.RegisterRoot(Alice, P.Id, Export, RootAccess.ReadWrite), "export root");
            var catalog = StandardTools.Catalog();
            Ok(OcrTool.Register(catalog, tesseract ?? TesseractExe()), "ocr tool");
            foreach (var (m, a) in fakes) Ok(catalog.Register(m, a), "fake " + m.ToolId);
            Bus = Ok(ToolBus.Create(Reg, Art, Tasks, Notes, Search, catalog, Work), "bus");
        }

        public ArtifactInfo Make(ProjectId project, string name, string media, byte[] content, bool review = false, params ProvenanceLink[] links)
        {
            var staged = Ok(Art.Stage(Alice, project, new StageRequest(name, media, new MemoryStream(content), Provenance: links)), "stage " + name);
            return Ok(Art.Finalize(Alice, staged.Id, review), "finalize " + name);
        }

        public ArtifactInfo MakePdf(string name, ProjectId? project = null) =>
            Make(project ?? P.Id, name, "application/pdf", [.. Pdf, .. Encoding.UTF8.GetBytes(name)]);

        public ArtifactInfo MakeText(string name, string text, ProjectId? project = null) =>
            Make(project ?? P.Id, name, "text/plain", Encoding.UTF8.GetBytes(text));

        public NoteInfo Note(string title, params NoteBlock[] blocks) =>
            Ok(Notes.CreateNote(Alice, P.Id, title, Lifecycle.Evidence, Doc(blocks)), "note " + title);

        public int ArtifactCount() => int.Parse(Reg.Connection.Scalar("SELECT count(*) FROM artifacts")!, System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>Submits, makes ready and lets worker-1 claim the task.</summary>
        public (TaskInfo Task, Lease Lease) Start(ActorContext creator, string resource, params ToolStep[] steps)
        {
            var t = Ok(Bus.Submit(creator, P.Id, new ToolTaskRequest("tool-test", steps, resource)), "submit");
            return (t, Claim(t.Id));
        }

        public Lease Claim(TaskId id)
        {
            var t = Ok(Tasks.GetTask(Alice, id), "task");
            if (t.State != TaskState.Ready) t = Ok(Tasks.MakeReady(Alice, id, t.Revision), "ready");
            return Ok(Tasks.Claim(Worker, id, t.Revision), "claim");
        }

        /// <summary>One step task: submit, claim, run step 0.</summary>
        public StepRun RunOne(ActorContext creator, ToolStep step, string resource = "cpu", CancellationToken cancel = default)
        {
            var (_, lease) = Start(creator, resource, step);
            var run = Ok(Bus.RunStep(Worker, lease, 0, cancel), "run " + step.ToolId);
            Release(run, lease);
            return run;
        }

        /// <summary>A task whose steps are all done is handed to a person (VERIFYING, then NEEDS_REVIEW), so that it
        /// stops holding one of the project's running slots.</summary>
        public void Release(StepRun run, Lease lease)
        {
            if (run.Task is not { State: TaskState.Running } t || t.ProgressDone != t.ProgressTotal) return;
            Ok(Tasks.Move(Worker, lease, TaskState.Verifying), "verifying");
            Ok(Tasks.Move(Worker, lease, TaskState.NeedsReview), "needs review");
        }

        public ToolCallRecord Call(Guid id) => Ok(Bus.GetCall(Alice, id), "record");

        /// <summary>A second connection to the same database (for changes made while a tool runs).</summary>
        public ProjectRegistry Second() => Ok(ProjectRegistry.Open(DbFile, Clock), "second connection");

        public void Dispose() => Reg.Dispose();
    }

    private static string? TesseractExe()
    {
        string exe = Environment.GetEnvironmentVariable("TESSERACT_CMD") ?? @"C:\Program Files\Tesseract-OCR\tesseract.exe";
        return File.Exists(exe) ? exe : null;
    }
}
