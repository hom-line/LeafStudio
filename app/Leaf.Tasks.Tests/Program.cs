using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Leaf.Artifacts;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Tasks.Tests;

/// <summary>S6.4 J1-J12 (spec 4.3). Usage: Leaf.Tasks.Tests [--repo &lt;root&gt;] [--evidence &lt;folder&gt;]
/// [--only &lt;prefix&gt;]. Prints "TASK TESTS: n passed, m failed, t total"; exit 0 only when nothing failed.
/// Two child modes: <c>--claim &lt;db&gt; &lt;data&gt; &lt;task&gt; &lt;revision&gt; &lt;worker&gt; &lt;go-file&gt;</c> (J4: waits for the
/// go file, claims, prints WON or LOST and the code) and <c>--hold &lt;db&gt; &lt;data&gt; &lt;task&gt;...</c> (J6: claims each
/// task, prints "AT claimed" and waits to be killed). Everything is in one new temporary folder, removed at the end.
/// Error codes are compared as <see cref="LeafErrors"/> objects, never as text.</summary>
internal static class Program
{
    private sealed class Failed(string why) : Exception(why);

    private sealed class Clock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static readonly List<(string Name, bool Pass, string Detail, double Seconds)> Results = [];
    private static string _repo = "", _temp = "";
    private static int _n;

    private static readonly ActorContext Alice = User("alice"), Bob = User("bob");
    private static readonly ActorContext Agent = ActorContext.Create("agent-a", ActorType.Agent).Value;
    private static readonly ActorContext W1 = Worker("worker-1"), W2 = Worker("worker-2");

    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj << >> endobj\ntrailer << >>\n%%EOF\n");

    private static int Main(string[] args)
    {
        if (args.Length >= 7 && args[0] == "--claim") return ClaimChild(args[1], args[2], args[3], long.Parse(args[4]), args[5], args[6]);
        if (args.Length >= 4 && args[0] == "--hold") return HoldChild(args[1], args[2], args[3..]);
        _repo = Arg(args, "--repo") ?? FindRepo();
        string? evidence = Arg(args, "--evidence"), only = Arg(args, "--only");
        _temp = Path.Combine(Path.GetTempPath(), "LeafStudio-test-projects-tasks-" + Guid.NewGuid().ToString("N")[..10]);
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
            Run("J1-schema-upgrade", J1Upgrade);
            Run("J2-state-machine", J2States);
            Run("J3-completed-needs-evidence", J3Evidence);
            Run("J4-claim-race", J4Race);
            Run("J5-lease", J5Lease);
            Run("J6-killed-worker", J6Kill);
            Run("J7-cancel", J7Cancel);
            Run("J8-retry", J8Retry);
            Run("J9-scheduling", J9Schedule);
            Run("J10-idempotency", J10Idempotency);
            Run("J11-access-events-outbox", J11Journal);
            Run("J12-source-scan", J12Source);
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
                ["schema"] = "leaf.tasks-tests/1",
                ["results"] = new JsonArray([.. Results.Select(r => (JsonNode)new JsonObject
                    { ["name"] = r.Name, ["pass"] = r.Pass, ["detail"] = r.Detail, ["seconds"] = Math.Round(r.Seconds, 3) })]),
            };
            File.WriteAllText(Path.Combine(evidence, "tasks_tests.json"), json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        Console.WriteLine($"TASK TESTS: {pass} passed, {fail} failed, {Results.Count} total");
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

    private static ActorContext User(string id) => ActorContext.Create(id, ActorType.User).Value;

    private static ActorContext Worker(string id) => ActorContext.Create(id, ActorType.ServiceWorker).Value;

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

    private static void Code<T>(LeafError expected, Result<T> r, string what)
    {
        if (r.Ok) throw new Failed($"{what}: expected {expected.Code}, got OK");
        if (!ReferenceEquals(r.Failure!.Error, expected)) throw new Failed($"{what}: expected {expected.Code}, got {r.Failure}");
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

    private static TaskRequest Req(int steps = 1, Idempotency idem = Idempotency.Safe, string resource = "cpu", int priority = 0,
        string? exclusive = null, string? key = null, int maxAttempts = 3, string? parameters = null, string type = "ocr-pages") =>
        new(type, [.. Enumerable.Range(0, steps).Select(i => new StepRequest("tool-" + i))], idem, resource, priority, exclusive, key, maxAttempts, parameters);

    private static long Scalar(World w, string sql, params object?[] args) => long.Parse(w.Reg.Connection.Scalar(sql, args) ?? "0");

    /// <summary>A world in its own folder: a registry with alice's workspace and projects P, Q and R, an artifact
    /// store, a task store, and worker-1 and worker-2 with Edit grants on P and Q (not R).</summary>
    private sealed class World : IDisposable
    {
        public readonly string Dir, DbFile, Data;
        public readonly Clock Clock = new(new DateTimeOffset(2026, 11, 30, 3, 0, 0, TimeSpan.Zero));
        public ProjectRegistry Reg = null!;
        public ArtifactStore Art = null!;
        public TaskStore Tasks = null!;
        public WorkspaceInfo W = null!;
        public ProjectInfo P = null!, Q = null!, R = null!;

        public World(bool grants = true)
        {
            Dir = NewDir("world");
            DbFile = Path.Combine(Dir, "catalog", "leaf.sqlite");
            Data = Path.Combine(Dir, "data");
            Open();
            W = Ok(Reg.CreateWorkspace(Alice, "w"), "workspace");
            P = Ok(Reg.CreateProject(Alice, W.Id, null, "P"), "P");
            Q = Ok(Reg.CreateProject(Alice, W.Id, null, "Q"), "Q");
            R = Ok(Reg.CreateProject(Alice, W.Id, null, "R"), "R");
            if (!grants) return;
            foreach (var worker in new[] { W1, W2 }.Concat(Enumerable.Range(0, 8).Select(i => Worker("racer-" + i))))
                foreach (var p in new[] { P, Q })
                    Ok(Reg.Grant(Alice, p.Id, worker, GrantAccess.Edit, Clock.Now.AddYears(5)), "grant " + worker.ActorId);
        }

        public void Open()
        {
            Reg = Ok(ProjectRegistry.Open(DbFile, Clock), "open registry");
            Art = Ok(ArtifactStore.Create(Reg, Data), "artifact store");
            Tasks = Ok(TaskStore.Create(Reg, Art), "task store");
        }

        public void Reopen()
        {
            Reg.Dispose();
            Open();
        }

        public TaskInfo Ready(ProjectId project, TaskRequest request)
        {
            var t = Ok(Tasks.CreateTask(Alice, project, request), "create");
            return Ok(Tasks.MakeReady(Alice, t.Id, t.Revision), "ready");
        }

        public ArtifactInfo Make(ProjectId project, string text, bool review = false)
        {
            var staged = Ok(Art.Stage(Alice, project, new StageRequest("out.pdf", "application/pdf", new MemoryStream([.. Pdf, .. Encoding.UTF8.GetBytes(text)]))), "stage");
            return Ok(Art.Finalize(Alice, staged.Id, review), "finalize");
        }

        /// <summary>Claims, finishes every step and moves to VERIFYING.</summary>
        public Lease RunToVerifying(ActorContext worker, TaskInfo t)
        {
            var lease = Ok(Tasks.Claim(worker, t.Id, t.Revision), "claim");
            for (int i = 0; i < Ok(Tasks.GetTask(Alice, t.Id), "get").ProgressTotal; i++) Ok(Tasks.CompleteStep(worker, lease, i), "step " + i);
            Ok(Tasks.Move(worker, lease, TaskState.Verifying), "verifying");
            return lease;
        }

        public void Dispose() => Reg.Dispose();
    }

    private static ProcessStartInfo Self(params string[] args)
    {
        string host = Environment.ProcessPath!;
        var start = new ProcessStartInfo(host) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        foreach (string a in args) start.ArgumentList.Add(a);
        return start;
    }

    private static TaskStore ChildStore(string db, string data)
    {
        var reg = ProjectRegistry.Open(db).Value;
        return TaskStore.Create(reg, ArtifactStore.Create(reg, data).Value).Value;
    }

    // ------------------------------------------------------------------ children

    private static int ClaimChild(string db, string data, string task, long revision, string worker, string go)
    {
        var store = ChildStore(db, data);
        LeafIds.TryParse<TaskId>(task, out var id);
        Console.WriteLine("READY");
        Console.Out.Flush();
        var wait = Stopwatch.StartNew();
        while (!File.Exists(go) && wait.Elapsed < TimeSpan.FromSeconds(60)) Thread.Sleep(1);
        var r = store.Claim(Worker(worker), id, revision);
        Console.WriteLine(r.Ok ? "WON" : "LOST " + r.Failure!.Code);
        return 0;
    }

    private static int HoldChild(string db, string data, string[] tasks)
    {
        var store = ChildStore(db, data);
        foreach (string task in tasks)
        {
            LeafIds.TryParse<TaskId>(task, out var id);
            var t = store.GetTask(W1, id);
            if (!t.Ok || !store.Claim(W1, id, t.Value.Revision).Ok)
            {
                Console.WriteLine("CLAIM FAILED");
                return 3;
            }
        }
        Console.WriteLine("AT claimed");
        Console.Out.Flush();
        Thread.Sleep(Timeout.Infinite);
        return 4;
    }

    // ------------------------------------------------------------------ J1

    private static void J1Upgrade()
    {
        string dir = NewDir("upgrade"), file = Path.Combine(dir, "leaf.sqlite");
        ProjectId p;
        ArtifactId a;
        using (var v2 = Ok(ProjectRegistry.Open(file, TimeProvider.System, [Schema.V1, Schema.V2]), "a version 2 database"))
        {
            Eq(2, v2.SchemaVersion, "version 2");
            var w = Ok(v2.CreateWorkspace(Alice, "w"), "workspace");
            p = Ok(v2.CreateProject(Alice, w.Id, null, "kept"), "project").Id;
            var art = Ok(ArtifactStore.Create(v2, Path.Combine(dir, "data")), "store");
            var staged = Ok(art.Stage(Alice, p, new StageRequest("a.pdf", "application/pdf", new MemoryStream(Pdf))), "stage");
            a = Ok(art.Finalize(Alice, staged.Id, false), "finalize").Id;
            Eq("0", v2.Connection.Scalar("SELECT count(*) FROM sqlite_master WHERE name = 'tasks'"), "no task table before the upgrade");
        }
        // S6.5: the newest version is 4 now; this test still upgrades to version 3 with S6.4's migrations (BC1 tests 4).
        Eq(3, Schema.All[2].Version, "S6.4's schema version 3");
        using var v3 = Ok(ProjectRegistry.Open(file, TimeProvider.System, [Schema.V1, Schema.V2, Schema.V3]), "opened with S6.4's migrations");
        Eq(3, v3.SchemaVersion, "upgraded to version 3");
        Eq("kept", Ok(v3.GetProject(Alice, p), "project after the upgrade").Name, "projects are kept");
        var store = Ok(ArtifactStore.Create(v3, Path.Combine(dir, "data")), "artifact store");
        Eq(ArtifactState.Ready, Ok(store.GetArtifact(Alice, a), "artifact after the upgrade").State, "artifacts are kept");
        Ok(store.VerifyArtifactHash(Alice, a), "its blob is untouched");
        var tasks = Ok(TaskStore.Create(v3, store), "task store");
        Eq(TaskState.Created, Ok(tasks.CreateTask(Alice, p, Req()), "a task on the upgraded database").State, "tasks work");
        Eq("3", v3.Connection.Scalar("SELECT count(*) FROM schema_migrations"), "each version applied once");
    }

    // ------------------------------------------------------------------ J2

    private static void J2States()
    {
        using var w = new World();
        var t = Ok(w.Tasks.CreateTask(Alice, w.P.Id, Req(steps: 2)), "create");
        Eq(TaskState.Created, t.State, "a new task is CREATED");
        Eq((0, 2), (t.ProgressDone, t.ProgressTotal), "progress comes from the steps");
        Code(LeafErrors.RevisionConflict, w.Tasks.MakeReady(Alice, t.Id, t.Revision + 1), "a stale revision");
        Code(LeafErrors.TransitionNotAllowed, w.Tasks.Claim(W1, t.Id, t.Revision), "CREATED cannot be claimed");
        t = Ok(w.Tasks.MakeReady(Alice, t.Id, t.Revision), "ready");
        Code(LeafErrors.TransitionNotAllowed, w.Tasks.MakeReady(Alice, t.Id, t.Revision), "READY to READY");
        var lease = Ok(w.Tasks.Claim(W1, t.Id, t.Revision), "claim");
        // Every move the S6.1 table does not allow from RUNNING is refused here too, and changes nothing.
        long before = Ok(w.Tasks.GetTask(Alice, t.Id), "get").Revision;
        foreach (var to in Enum.GetValues<TaskState>().Where(s => !TaskStates.CanMove(TaskState.Running, s)))
        {
            var r = w.Tasks.Move(W1, lease, to, null, LeafErrors.DbError);
            True(!r.Ok && (ReferenceEquals(r.Failure!.Error, LeafErrors.TransitionNotAllowed)), "RUNNING -> " + to + " refused: " + r);
        }
        Eq(before, Ok(w.Tasks.GetTask(Alice, t.Id), "get").Revision, "nothing changed");
        Code(LeafErrors.TaskStepInvalid, w.Tasks.Move(W1, lease, TaskState.Verifying), "VERIFYING with steps left");
        Code(LeafErrors.TaskStepInvalid, w.Tasks.CompleteStep(W1, lease, 1), "steps in order");
        Ok(w.Tasks.CompleteStep(W1, lease, 0), "step 0");
        Code(LeafErrors.TaskStepInvalid, w.Tasks.CompleteStep(W1, lease, 0), "step 0 twice");
        Eq(2, Ok(w.Tasks.CompleteStep(W1, lease, 1), "step 1").ProgressDone, "progress 2 of 2");
        Ok(w.Tasks.Move(W1, lease, TaskState.Paused), "pause");
        Code(LeafErrors.TaskStepInvalid, w.Tasks.CompleteStep(W1, lease, 2), "no step while paused");
        Ok(w.Tasks.Move(W1, lease, TaskState.Running), "resume");
        Ok(w.Tasks.Move(W1, lease, TaskState.Verifying), "verifying");
        Code(LeafErrors.TransitionNotAllowed, w.Tasks.RequestCancel(Alice, t.Id), "VERIFYING cannot be cancelled");
        var output = w.Make(w.P.Id, "j2");
        var done = Ok(w.Tasks.Move(W1, lease, TaskState.Completed, [output.Id]), "completed");
        Eq(TaskState.Completed, done.State, "COMPLETED");
        Eq(output.Id, done.Evidence.Single(), "the evidence is kept");
        Eq(null, done.LeaseOwner, "the lease is gone");
        Code(LeafErrors.StateTerminal, w.Tasks.MakeReady(Alice, t.Id, done.Revision), "nothing after COMPLETED");
        Code(LeafErrors.TaskLeaseLost, w.Tasks.Heartbeat(W1, lease), "the old lease is over");
        // TASK-01: the database row, GetTask and the journal agree.
        Eq("completed", w.Reg.Connection.Scalar("SELECT state FROM tasks WHERE id = ?", LeafIds.Format(t.Id)), "the row");
        var events = Ok(w.Tasks.GetTaskEvents(Alice, t.Id), "events");
        Eq(TaskState.Completed, events[^1].NewState, "the last event is the state");
        for (int i = 1; i < events.Count; i++) Eq(events[i - 1].NewState, events[i].OldState, "event " + i + " follows the one before");
        Eq(done.Revision, (long)events.Count - 1, "one event for each change after creation");
        var attempt = Ok(w.Tasks.GetAttempts(Alice, t.Id), "attempts").Single();
        Eq(("completed", "worker-1"), (attempt.Outcome, attempt.WorkerId), "the attempt ended");
    }

    // ------------------------------------------------------------------ J3

    private static void J3Evidence()
    {
        using var w = new World();
        var t = w.Ready(w.P.Id, Req());
        var lease = w.RunToVerifying(W1, t);
        Code(LeafErrors.EvidenceRequired, w.Tasks.Move(W1, lease, TaskState.Completed), "no evidence");
        Code(LeafErrors.EvidenceRequired, w.Tasks.Move(W1, lease, TaskState.Completed, []), "empty evidence");
        Code(LeafErrors.TaskEvidenceInvalid, w.Tasks.Move(W1, lease, TaskState.Completed, [LeafIds.New<ArtifactId>()]), "an artifact that does not exist");
        Code(LeafErrors.TaskEvidenceInvalid, w.Tasks.Move(W1, lease, TaskState.Completed, [w.Make(w.R.Id, "r").Id]), "another project's artifact (not visible)");
        Code(LeafErrors.TaskEvidenceInvalid, w.Tasks.Move(W1, lease, TaskState.Completed, [w.Make(w.Q.Id, "q").Id]), "another project's artifact (visible)");
        var staged = Ok(w.Art.Stage(Alice, w.P.Id, new StageRequest("s.pdf", "application/pdf", new MemoryStream(Pdf))), "staged");
        Code(LeafErrors.TaskEvidenceInvalid, w.Tasks.Move(W1, lease, TaskState.Completed, [staged.Id]), "a staged artifact");
        Code(LeafErrors.TaskEvidenceInvalid, w.Tasks.Move(W1, lease, TaskState.Completed, [w.Make(w.P.Id, "review", review: true).Id]), "review required");
        var bad = w.Make(w.P.Id, "will be broken");
        string blob = Path.Combine(w.Data, "blobs", "sha256", bad.Sha256[..2], bad.Sha256);
        File.SetAttributes(blob, FileAttributes.Normal);
        File.WriteAllBytes(blob, [.. Pdf, .. "changed"u8.ToArray()]);
        var broken = w.Tasks.Move(W1, lease, TaskState.Completed, [bad.Id]);
        Code(LeafErrors.TaskEvidenceInvalid, broken, "a blob whose hash is wrong");
        True(broken.Failure!.Detail == LeafErrors.HashMismatch.Code, "the detail says why: " + broken.Failure);
        Eq(TaskState.Verifying, Ok(w.Tasks.GetTask(Alice, t.Id), "get").State, "still VERIFYING after every refusal");
        var good = w.Make(w.P.Id, "good");
        Eq(TaskState.Completed, Ok(w.Tasks.Move(W1, lease, TaskState.Completed, [good.Id]), "good evidence").State, "COMPLETED with good evidence");
        // Only a service worker holds a lease (AGENT-03): an agent with an edit grant, or a person, cannot.
        Ok(w.Reg.Grant(Alice, w.P.Id, Agent, GrantAccess.Edit, w.Clock.Now.AddYears(1)), "agent grant");
        var other = w.Ready(w.P.Id, Req());
        Code(LeafErrors.RegistryAccessDenied, w.Tasks.Claim(Agent, other.Id, other.Revision), "an agent cannot claim");
        Code(LeafErrors.RegistryAccessDenied, w.Tasks.ClaimNext(Agent, ["cpu"]), "nor take the next one");
        Code(LeafErrors.RegistryAccessDenied, w.Tasks.Claim(Alice, other.Id, other.Revision), "a person does not claim either");
        Code(LeafErrors.TaskLeaseLost, w.Tasks.Move(Worker("worker-2"), lease with { WorkerId = "worker-2" }, TaskState.Completed, [good.Id]), "another worker with the same token");
    }

    // ------------------------------------------------------------------ J4

    private static void J4Race()
    {
        using var w = new World();
        for (int round = 0; round < 3; round++)
        {
            var t = w.Ready(w.P.Id, Req());
            string go = Path.Combine(w.Dir, "go-" + round);
            var children = Enumerable.Range(0, 2).Select(i => Process.Start(Self("--claim", w.DbFile, w.Data, LeafIds.Format(t.Id),
                t.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture), "racer-" + i, go))!).ToList();
            try
            {
                foreach (var c in children)
                {
                    var line = c.StandardOutput.ReadLineAsync();
                    True(line.Wait(TimeSpan.FromSeconds(60)) && line.Result == "READY", "child ready");
                }
                var start = new ManualResetEventSlim();
                var outcomes = new string[6];
                var threads = Enumerable.Range(0, 6).Select(i => new Thread(() =>
                {
                    try
                    {
                        using var reg = ProjectRegistry.Open(w.DbFile, w.Clock).Value;
                        var store = TaskStore.Create(reg, ArtifactStore.Create(reg, w.Data).Value).Value;
                        start.Wait();
                        var r = store.Claim(Worker("racer-" + (i + 2)), t.Id, t.Revision);
                        outcomes[i] = r.Ok ? "WON" : "LOST " + r.Failure!.Code;
                    }
                    catch (Exception e) { outcomes[i] = "THREW " + e.GetType().Name; }   // never crash the runner
                })).ToList();
                threads.ForEach(th => th.Start());
                Thread.Sleep(200);
                File.WriteAllText(go, "go");
                start.Set();
                threads.ForEach(th => th.Join(TimeSpan.FromSeconds(60)));
                var all = outcomes.ToList();
                foreach (var c in children)
                {
                    var line = c.StandardOutput.ReadLineAsync();
                    True(line.Wait(TimeSpan.FromSeconds(60)), "child answered");
                    all.Add(line.Result!);
                    True(c.WaitForExit(30_000), "child ended");
                }
                Eq(1, all.Count(o => o == "WON"), "round " + round + ": exactly one of 8 claims wins (" + string.Join(", ", all) + ")");
                True(all.Where(o => o != "WON").All(o => o == "LOST " + LeafErrors.RevisionConflict.Code), "the others lose with a revision conflict");
                Eq(1L, Scalar(w, "SELECT count(*) FROM task_attempts WHERE task_id = ?", LeafIds.Format(t.Id)), "one attempt");
                Eq(1L, Scalar(w, "SELECT count(*) FROM task_events WHERE task_id = ? AND kind = 'claimed'", LeafIds.Format(t.Id)), "one claim event");
                Eq(TaskState.Running, Ok(w.Tasks.GetTask(Alice, t.Id), "get").State, "running");
                // Release it for the next round's project limit.
                Ok(w.Tasks.RequestCancel(Alice, t.Id), "cancel request");
            }
            finally
            {
                foreach (var c in children)
                {
                    if (!c.HasExited) c.Kill(entireProcessTree: true);
                    c.Dispose();
                }
            }
            // A child's lease is on the real clock: move past it so the sweep releases this round's task.
            w.Clock.Now = DateTimeOffset.UtcNow.AddHours(1 + round);
            Ok(w.Tasks.Sweep(Alice), "sweep the round");
        }
    }

    // ------------------------------------------------------------------ J5

    private static void J5Lease()
    {
        using var w = new World();
        var t = w.Ready(w.P.Id, Req(steps: 2));
        var lease = Ok(w.Tasks.Claim(W1, t.Id, t.Revision), "claim");
        Eq(w.Clock.Now + TaskStore.DefaultLease, lease.Until, "30 seconds");
        w.Clock.Now = w.Clock.Now.AddSeconds(20);
        var beat = Ok(w.Tasks.Heartbeat(W1, lease), "heartbeat");
        True(!beat.CancelRequested && beat.Until == w.Clock.Now + TaskStore.DefaultLease, "the heartbeat extends the lease");
        Code(LeafErrors.TaskLeaseLost, w.Tasks.Heartbeat(W1, lease with { Token = Guid.NewGuid() }), "a wrong token");
        Code(LeafErrors.TaskLeaseLost, w.Tasks.Heartbeat(W2, lease), "another worker");
        Ok(w.Tasks.CompleteStep(W1, lease, 0), "step 0");
        w.Clock.Now = w.Clock.Now.AddSeconds(31);
        Code(LeafErrors.TaskLeaseLost, w.Tasks.Heartbeat(W1, lease), "expired: heartbeat");
        Code(LeafErrors.TaskLeaseLost, w.Tasks.CompleteStep(W1, lease, 1), "expired: step");
        Code(LeafErrors.TaskLeaseLost, w.Tasks.SaveCheckpoint(W1, lease, w.Make(w.P.Id, "cp").Id), "expired: checkpoint");
        Code(LeafErrors.TaskLeaseLost, w.Tasks.Move(W1, lease, TaskState.Failed, null, LeafErrors.DbError), "expired: move");
        var report = Ok(w.Tasks.Sweep(Alice), "sweep");
        Eq(t.Id, report.Retried.Single(), "a safe task is tried again");
        var again = Ok(w.Tasks.GetTask(Alice, t.Id), "get");
        Eq((TaskState.Ready, 2), (again.State, again.AttemptNumber), "READY, attempt 2");
        var second = Ok(w.Tasks.Claim(W2, t.Id, again.Revision), "worker-2 claims");
        True(second.Attempt != lease.Attempt && second.Token != lease.Token, "a new attempt and token");
        Code(LeafErrors.TaskLeaseLost, w.Tasks.Heartbeat(W1, lease), "the old lease stays lost");
        Ok(w.Tasks.CompleteStep(W2, second, 1), "only the step left");
        Ok(w.Tasks.SaveCheckpoint(W2, second, w.Make(w.P.Id, "checkpoint").Id), "a checkpoint");
        Eq(1L, Scalar(w, "SELECT count(*) FROM task_checkpoints WHERE attempt_id = ?", LeafIds.Format(second.Attempt)), "recorded on attempt 2");
        var attempts = Ok(w.Tasks.GetAttempts(Alice, t.Id), "attempts");
        Eq(("worker_lost", LeafErrors.WorkerLost.Code), (attempts[0].Outcome, attempts[0].ErrorCode), "attempt 1 kept with its error");
        // A grant revoked while running stops the worker at once.
        var grant = Ok(w.Reg.ListGrants(Alice, w.P.Id), "grants").First(g => g.ActorId == "worker-2");
        Ok(w.Reg.Revoke(Alice, grant.Id), "revoke");
        True(!w.Tasks.Heartbeat(W2, second).Ok, "no heartbeat after the grant is revoked");
    }

    // ------------------------------------------------------------------ J6

    private static void J6Kill()
    {
        using var w = new World();
        var safe = w.Ready(w.P.Id, Req(steps: 2, type: "render-safe"));
        var never = w.Ready(w.P.Id, Req(idem: Idempotency.NeverRetry, type: "export-once"));
        w.Reg.Dispose();
        using (var child = Process.Start(Self("--hold", w.DbFile, w.Data, LeafIds.Format(safe.Id), LeafIds.Format(never.Id)))!)
        {
            var line = child.StandardOutput.ReadLineAsync();
            True(line.Wait(TimeSpan.FromSeconds(60)), "the child claimed in time");
            Eq("AT claimed", line.Result, "the child holds both tasks");
            child.Kill(entireProcessTree: true);
            True(child.WaitForExit(30_000), "the child is gone");
            True(child.ExitCode != 0, "killed, not finished");
        }
        w.Open();
        Eq("ok", w.Reg.Connection.Scalar("PRAGMA integrity_check"), "the database is not damaged");
        Eq(TaskState.Running, Ok(w.Tasks.GetTask(Alice, safe.Id), "safe").State, "running when killed");
        // The child's lease is on the real clock (30 seconds from its claim, a moment ago).
        w.Clock.Now = DateTimeOffset.UtcNow;
        True(!Ok(w.Tasks.Sweep(Alice), "sweep before the lease ends").Changed, "nothing while the lease still holds");
        w.Clock.Now = DateTimeOffset.UtcNow.AddMinutes(10);
        var report = Ok(w.Tasks.Sweep(Alice), "sweep");
        Eq(safe.Id, report.Retried.Single(), "the safe task is tried again");
        Eq(never.Id, report.NeedsInspection.Single(), "the never-retry task is only marked");
        var n = Ok(w.Tasks.GetTask(Alice, never.Id), "never");
        True(n.State == TaskState.Running && n.NeedsInspection, "never-retry: still RUNNING, needs inspection, not run again");
        True(!Ok(w.Tasks.Sweep(Alice), "sweep again").Changed, "a second sweep changes nothing");
        var lease = Ok(w.Tasks.ClaimNext(W2, ["cpu"]), "next");
        True(lease is not null && lease.Task == safe.Id, "the safe task can be taken again");
        Eq(null, Ok(w.Tasks.ClaimNext(W2, ["cpu"]), "next again"), "the never-retry task is never offered");
        Ok(w.Tasks.CompleteStep(W2, lease!, 0), "the new attempt works");
        Code(LeafErrors.RegistryAccessDenied, w.Tasks.ResolveInspection(Agent, never.Id, InspectionDecision.Failed), "only a person resolves");
        var failed = Ok(w.Tasks.ResolveInspection(Alice, never.Id, InspectionDecision.Failed), "alice: it failed");
        True(failed.State == TaskState.Failed && !failed.NeedsInspection && failed.LeaseOwner is null, "FAILED, mark and lease cleared");
        Eq(LeafErrors.WorkerLost.Code, failed.ErrorCode, "the error says the worker was lost");
        Code(LeafErrors.TaskRetryNotAllowed, w.Tasks.Retry(W2, never.Id), "a worker cannot retry a never-retry task");
        Eq(TaskState.Ready, Ok(w.Tasks.Retry(Alice, never.Id), "alice retries").State, "a person can");
    }

    // ------------------------------------------------------------------ J7

    private static void J7Cancel()
    {
        using var w = new World();
        var ready = w.Ready(w.P.Id, Req());
        Eq(TaskState.Cancelled, Ok(w.Tasks.RequestCancel(Alice, ready.Id), "cancel ready").State, "READY: cancelled at once");
        var t = w.Ready(w.P.Id, Req());
        var lease = Ok(w.Tasks.Claim(W1, t.Id, t.Revision), "claim");
        Code(LeafErrors.TransitionNotAllowed, w.Tasks.Move(W1, lease, TaskState.Cancelled), "no cancel nobody asked for");
        Eq(TaskState.CancelRequested, Ok(w.Tasks.RequestCancel(Alice, t.Id), "cancel running").State, "RUNNING: cancel requested");
        True(Ok(w.Tasks.Heartbeat(W1, lease), "heartbeat").CancelRequested, "the worker hears it");
        var done = Ok(w.Tasks.Move(W1, lease, TaskState.Cancelled), "the worker stops");
        True(done.State == TaskState.Cancelled && done.LeaseOwner is null, "CANCELLED, lease gone");
        Eq("cancelled", Ok(w.Tasks.GetAttempts(Alice, t.Id), "attempts").Single().Outcome, "the attempt says so");
        // The worker is lost after the request.
        var safe = w.Ready(w.P.Id, Req());
        var never = w.Ready(w.P.Id, Req(idem: Idempotency.NeverRetry));
        Ok(w.Tasks.Claim(W1, safe.Id, safe.Revision), "claim safe");
        Ok(w.Tasks.Claim(W1, never.Id, never.Revision), "claim never");
        Ok(w.Tasks.RequestCancel(Alice, safe.Id), "cancel safe");
        Ok(w.Tasks.RequestCancel(Alice, never.Id), "cancel never");
        w.Clock.Now = w.Clock.Now.AddMinutes(5);
        var report = Ok(w.Tasks.Sweep(W2), "a worker sweeps its projects");
        Eq(safe.Id, report.Cancelled.Single(), "safe: CANCELLED");
        Eq(never.Id, report.NeedsInspection.Single(), "never-retry: waits for a person");
        Eq(TaskState.CancelRequested, Ok(w.Tasks.GetTask(Alice, never.Id), "never").State, "still CANCEL_REQUESTED");
        Eq(TaskState.Cancelled, Ok(w.Tasks.ResolveInspection(Alice, never.Id, InspectionDecision.Cancelled), "alice checked it stopped").State, "CANCELLED");
        Code(LeafErrors.TransitionNotAllowed, w.Tasks.ResolveInspection(Alice, never.Id, InspectionDecision.Cancelled), "only once");
    }

    // ------------------------------------------------------------------ J8

    private static void J8Retry()
    {
        using var w = new World();
        var t = w.Ready(w.P.Id, Req(steps: 2, maxAttempts: 2));
        var lease = Ok(w.Tasks.Claim(W1, t.Id, t.Revision), "claim");
        Ok(w.Tasks.CompleteStep(W1, lease, 0), "step 0");
        Code(LeafErrors.TaskInvalid, w.Tasks.Move(W1, lease, TaskState.Failed), "FAILED needs an error code");
        var failed = Ok(w.Tasks.Move(W1, lease, TaskState.Failed, null, LeafErrors.DbError), "failed");
        Eq(LeafErrors.DbError.Code, failed.ErrorCode, "the error is kept");
        var again = Ok(w.Tasks.Retry(W1, t.Id), "a worker retries a safe task");
        True(again.State == TaskState.Ready && again.AttemptNumber == 2 && again.Attempt != failed.Attempt && again.ErrorCode is null, "READY, attempt 2");
        var second = Ok(w.Tasks.Claim(W1, t.Id, again.Revision), "claim again");
        Code(LeafErrors.TaskStepInvalid, w.Tasks.CompleteStep(W1, second, 0), "step 0 is already done");
        Eq(2, Ok(w.Tasks.CompleteStep(W1, second, 1), "only step 1 is left").ProgressDone, "progress 2 of 2");
        Ok(w.Tasks.Move(W1, second, TaskState.Failed, null, LeafErrors.HashMismatch), "failed again");
        Code(LeafErrors.TaskRetryNotAllowed, w.Tasks.Retry(Alice, t.Id), "no attempts left");
        var attempts = Ok(w.Tasks.GetAttempts(Alice, t.Id), "attempts");
        Eq(2, attempts.Count, "two attempts");
        Eq((LeafErrors.DbError.Code, LeafErrors.HashMismatch.Code), (attempts[0].ErrorCode, attempts[1].ErrorCode), "each failure is kept");
        Code(LeafErrors.TransitionNotAllowed, w.Tasks.Retry(Alice, w.Ready(w.P.Id, Req()).Id), "only FAILED is retried");
        var once = w.Ready(w.Q.Id, Req(idem: Idempotency.NeverRetry));
        var l = Ok(w.Tasks.Claim(W1, once.Id, once.Revision), "claim never-retry");
        Ok(w.Tasks.Move(W1, l, TaskState.Failed, null, LeafErrors.DbError), "it failed");
        Code(LeafErrors.TaskRetryNotAllowed, w.Tasks.Retry(W1, once.Id), "a worker cannot retry never-retry");
        Ok(w.Reg.Grant(Alice, w.Q.Id, Agent, GrantAccess.Edit, w.Clock.Now.AddYears(1)), "agent grant");
        Code(LeafErrors.TaskRetryNotAllowed, w.Tasks.Retry(Agent, once.Id), "nor an agent");
        Eq(TaskState.Ready, Ok(w.Tasks.Retry(Alice, once.Id), "a person can").State, "READY");
    }

    // ------------------------------------------------------------------ J9

    private static void J9Schedule()
    {
        using (var w = new World())
        {
            var low = w.Ready(w.P.Id, Req(priority: 0, type: "low"));
            w.Clock.Now = w.Clock.Now.AddSeconds(1);
            var high = w.Ready(w.P.Id, Req(priority: 5, type: "high"));
            w.Clock.Now = w.Clock.Now.AddSeconds(1);
            var later = w.Ready(w.P.Id, Req(priority: 0, type: "later"));
            var inQ = w.Ready(w.Q.Id, Req(type: "in-q"));
            var inR = w.Ready(w.R.Id, Req(type: "in-r"));
            var io = w.Ready(w.P.Id, Req(resource: "io", type: "io-only"));
            Eq(high.Id, Ok(w.Tasks.ClaimNext(W1, ["cpu"]), "1")!.Task, "highest priority first");
            Eq(low.Id, Ok(w.Tasks.ClaimNext(W1, ["cpu"]), "2")!.Task, "then the oldest");
            Code(LeafErrors.TaskResourceBusy, w.Tasks.Claim(W2, later.Id, later.Revision), "P already runs 2 tasks");
            Eq(inQ.Id, Ok(w.Tasks.ClaimNext(W1, ["cpu"]), "3")!.Task, "P is full: Q's task (R's worker has no grant)");
            Eq(null, Ok(w.Tasks.ClaimNext(W1, ["cpu"]), "4"), "nothing else: P full, R not allowed, io not asked for");
            Eq(TaskState.Ready, Ok(w.Tasks.GetTask(Alice, inR.Id), "r").State, "R's task untouched");
            Eq(TaskState.Ready, Ok(w.Tasks.GetTask(Alice, io.Id), "io").State, "the io task untouched");
            w.Tasks.ProjectConcurrency = 3;
            Eq(io.Id, Ok(w.Tasks.ClaimNext(W1, ["io", "network"]), "5")!.Task, "io asked for (network is ignored)");
        }
        using (var w = new World())
        {
            var g1 = w.Ready(w.P.Id, Req(resource: "gpu"));
            var g2 = w.Ready(w.Q.Id, Req(resource: "gpu"));
            Ok(w.Tasks.ClaimNext(W1, ["gpu"]), "gpu 1");
            Eq(null, Ok(w.Tasks.ClaimNext(W2, ["gpu"]), "gpu 2"), "one gpu task at a time");
            Code(LeafErrors.TaskResourceBusy, w.Tasks.Claim(W2, g2.Id, g2.Revision), "even by its ID");
            Ok(w.Tasks.RequestCancel(Alice, g1.Id), "cancel the first");
            var key = "source:" + Guid.NewGuid().ToString("D") + ":v1";
            var e1 = w.Ready(w.P.Id, Req(exclusive: key));
            var e2 = w.Ready(w.Q.Id, Req(exclusive: key));
            Ok(w.Tasks.Claim(W1, e1.Id, e1.Revision), "first with the key");
            Code(LeafErrors.TaskResourceBusy, w.Tasks.Claim(W2, e2.Id, e2.Revision), "the same exclusivity key waits");
            Eq(null, Ok(w.Tasks.ClaimNext(W2, ["cpu"]), "next"), "and is not offered");
            Code(LeafErrors.TaskResourceUnsupported, w.Tasks.CreateTask(Alice, w.P.Id, Req(resource: "network")), "no network tasks");
            Code(LeafErrors.TaskInvalid, w.Tasks.CreateTask(Alice, w.P.Id, Req(resource: "quantum")), "unknown resource class");
            Eq(null, Ok(w.Tasks.ClaimNext(W2, ["network"]), "network"), "network asks get nothing");
        }
    }

    // ------------------------------------------------------------------ J10

    private static void J10Idempotency()
    {
        using var w = new World();
        var first = Ok(w.Tasks.CreateTask(Alice, w.P.Id, Req(key: "import-1")), "first");
        var again = Ok(w.Tasks.CreateTask(Alice, w.P.Id, Req(key: "import-1")), "again");
        Eq(first.Id, again.Id, "the same task back");
        Eq(1L, Scalar(w, "SELECT count(*) FROM tasks"), "one row");
        Eq(1L, Scalar(w, "SELECT count(*) FROM task_steps"), "one set of steps");
        Code(LeafErrors.IdempotencyConflict, w.Tasks.CreateTask(Alice, w.P.Id, Req(steps: 2, key: "import-1")), "the same key for another request");
        Code(LeafErrors.IdempotencyConflict, w.Tasks.CreateTask(Alice, w.P.Id, Req(priority: 3, key: "import-1")), "another priority");
        True(Ok(w.Tasks.CreateTask(Alice, w.Q.Id, Req(key: "import-1")), "other project").Id != first.Id, "keys are per project");
        Code(LeafErrors.TaskInvalid, w.Tasks.CreateTask(Alice, w.P.Id, Req(key: " padded ")), "a key with spaces at the ends");
        Eq(2L, Scalar(w, "SELECT count(*) FROM tasks"), "two rows");
    }

    // ------------------------------------------------------------------ J11

    private static void J11Journal()
    {
        using var w = new World();
        var t = w.Ready(w.P.Id, Req());
        Code(LeafErrors.RegistryNotFound, w.Tasks.GetTask(Bob, t.Id), "bob cannot see P's task");
        Code(LeafErrors.RegistryNotFound, w.Tasks.GetTaskEvents(Bob, t.Id), "nor its events");
        Code(LeafErrors.RegistryNotFound, w.Tasks.GetTask(Alice, LeafIds.New<TaskId>()), "a task that does not exist looks the same");
        Ok(w.Reg.AddMember(Alice, w.P.Id, "bob", MemberRole.Viewer), "bob views P");
        Ok(w.Tasks.GetTask(Bob, t.Id), "a viewer reads");
        Code(LeafErrors.RegistryAccessDenied, w.Tasks.CreateTask(Bob, w.P.Id, Req()), "but does not create");
        Code(LeafErrors.RegistryAccessDenied, w.Tasks.RequestCancel(Bob, t.Id), "nor cancel");
        Code(LeafErrors.RegistryNotFound, w.Tasks.Claim(W1, w.Ready(w.R.Id, Req()).Id, 1), "a worker without a grant does not see R");
        // Parameters: small, an object, no password-like fields (SEC-04).
        Ok(w.Tasks.CreateTask(Alice, w.P.Id, Req(parameters: "{\"pages\":[1,2],\"language\":\"zh-TW\"}")), "plain parameters");
        Code(LeafErrors.TaskInvalid, w.Tasks.CreateTask(Alice, w.P.Id, Req(parameters: "{\"api_token\":\"x\"}")), "a token field");
        Code(LeafErrors.TaskInvalid, w.Tasks.CreateTask(Alice, w.P.Id, Req(parameters: "{\"a\":{\"Password\":1}}")), "a password field inside");
        Code(LeafErrors.TaskInvalid, w.Tasks.CreateTask(Alice, w.P.Id, Req(parameters: "{\"x\":\"" + new string('a', 5000) + "\"}")), "over 4 KiB");
        Code(LeafErrors.TaskInvalid, w.Tasks.CreateTask(Alice, w.P.Id, Req(parameters: "[1]")), "not an object");
        // NEEDS_REVIEW: only a person decides.
        var lease = Ok(w.Tasks.Claim(W1, t.Id, t.Revision), "claim");
        Ok(w.Tasks.CompleteStep(W1, lease, 0), "step");
        Ok(w.Tasks.Move(W1, lease, TaskState.NeedsReview), "needs review");
        var output = w.Make(w.P.Id, "reviewed");
        Ok(w.Reg.Grant(Alice, w.P.Id, Agent, GrantAccess.Edit, w.Clock.Now.AddYears(1)), "agent grant");
        Code(LeafErrors.RegistryAccessDenied, w.Tasks.Review(Agent, t.Id, ReviewDecision.Approve, [output.Id]), "an agent cannot approve");
        Code(LeafErrors.RegistryAccessDenied, w.Tasks.Review(W1, t.Id, ReviewDecision.Approve, [output.Id]), "nor a worker");
        Code(LeafErrors.EvidenceRequired, w.Tasks.Review(Alice, t.Id, ReviewDecision.Approve), "approval needs evidence");
        var done = Ok(w.Tasks.Review(Alice, t.Id, ReviewDecision.Approve, [output.Id]), "alice approves");
        Eq(TaskState.Completed, done.State, "COMPLETED through VERIFYING");
        var rejected = w.Ready(w.P.Id, Req());
        var l2 = Ok(w.Tasks.Claim(W1, rejected.Id, rejected.Revision), "claim 2");
        Ok(w.Tasks.Move(W1, l2, TaskState.NeedsReview), "needs review 2");
        Eq(TaskState.Failed, Ok(w.Tasks.Review(Alice, rejected.Id, ReviewDecision.Reject), "reject").State, "rejected: FAILED");
        Eq(2L, Scalar(w, "SELECT count(*) FROM approvals"), "two decisions recorded");
        // The journal and approvals cannot be changed; the outbox only gets delivered_at, once.
        var db = w.Reg.Connection;
        Throws(() => db.Execute("UPDATE task_events SET kind = 'moved'"), "change an event");
        Throws(() => db.Execute("DELETE FROM task_events"), "delete events");
        Throws(() => db.Execute("UPDATE approvals SET decision = 'reject'"), "change an approval");
        Throws(() => db.Execute("DELETE FROM approvals"), "delete approvals");
        Eq(Scalar(w, "SELECT count(*) FROM task_events"), Scalar(w, "SELECT count(*) FROM outbox"), "one outbox row per event");
        Eq(0L, Scalar(w, "SELECT count(*) FROM task_events e LEFT JOIN outbox o ON o.event_seq = e.seq WHERE o.id IS NULL"), "every event has its row");
        string token = lease.Token.ToString("D"), token2 = l2.Token.ToString("D");
        foreach (var row in db.Query("SELECT payload FROM outbox UNION ALL SELECT detail FROM task_events"))
        {
            True(!row[0]!.Contains(token, StringComparison.Ordinal) && !row[0]!.Contains(token2, StringComparison.Ordinal), "no lease token in the journal");
            if (row[0]!.StartsWith('{')) Eq(null, LeafJson.SecretField(JsonNode.Parse(row[0]!), ""), "no password-like field");
        }
        Code(LeafErrors.RegistryAccessDenied, w.Tasks.ReadOutbox(Bob), "only the owner reads the outbox");
        Code(LeafErrors.RegistryAccessDenied, w.Tasks.ReadOutbox(W1), "not a worker either");
        var waiting = Ok(w.Tasks.ReadOutbox(Alice, 1000), "outbox");
        Eq(Scalar(w, "SELECT count(*) FROM outbox"), (long)waiting.Count, "all waiting");
        Ok(w.Tasks.MarkDelivered(Alice, waiting[0].Id), "delivered");
        Code(LeafErrors.RegistryNotFound, w.Tasks.MarkDelivered(Alice, waiting[0].Id), "only once");
        Eq(waiting.Count - 1, Ok(w.Tasks.ReadOutbox(Alice, 1000), "outbox again").Count, "one fewer waiting");
        Throws(() => db.Execute("UPDATE outbox SET payload = '{}' WHERE id = ?", waiting[1].Id), "change a payload");
        Throws(() => db.Execute("UPDATE outbox SET delivered_at = NULL WHERE id = ?", waiting[0].Id), "undo a delivery");
        Throws(() => db.Execute("DELETE FROM outbox"), "delete the outbox");
    }

    // ------------------------------------------------------------------ J12

    private static void J12Source()
    {
        string dir = Path.Combine(_repo, "app", "Leaf.Tasks");
        var files = Directory.EnumerateFiles(dir, "*.cs", SearchOption.TopDirectoryOnly).ToList();
        True(files.Count >= 3, "source files found: " + files.Count);
        string all = string.Concat(files.Select(File.ReadAllText));
        // The network words are joined at run time (Shell.Tests' shell-no-telemetry looks for them as text).
        string[] forbidden = ["Http" + "Client", "Web" + "Request", "Socket", "Tcp" + "Client", "HttpListener", "Process", "File", "Directory",
            "FileStream", "StreamWriter", "FileInfo", "DllImport", "LibraryImport", "Microsoft.Win32", "DuplexScanPDF", "GetFolderPath",
            "BackgroundService", "Channel", "Thread", "Timer"];
        var hits = forbidden.Where(word => Regex.IsMatch(all, @"\b" + Regex.Escape(word) + @"\b")).ToList();
        Eq("", string.Join(", ", hits), "network, processes, files, timers or user data in Leaf.Tasks");
        string csproj = File.ReadAllText(Path.Combine(dir, "Leaf.Tasks.csproj"));
        True(!csproj.Contains("<PackageReference", StringComparison.Ordinal), "no package");
        Eq(3, Regex.Matches(csproj, "<ProjectReference").Count, "three project references (Artifacts, Registry, Contracts)");
        var refs = typeof(TaskStore).Assembly.GetReferencedAssemblies().Select(n => n.Name!).ToList();
        True(refs.All(n => n.StartsWith("System", StringComparison.Ordinal) || n is "Leaf.Contracts" or "Leaf.Registry" or "Leaf.Artifacts"),
            "only framework assemblies and Leaf: " + string.Join(",", refs));
        True(!refs.Any(n => n.StartsWith("System.Net", StringComparison.Ordinal)), "no System.Net assembly");
    }
}
