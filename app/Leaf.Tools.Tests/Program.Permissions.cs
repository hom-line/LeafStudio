using System.Text;
using System.Text.Json.Nodes;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Search;
using Leaf.Tasks;

namespace Leaf.Tools.Tests;

internal static partial class Program
{
    // ------------------------------------------------------------------ TL1

    private static void TL1Upgrade()
    {
        string dir = NewDir("upgrade"), file = Path.Combine(dir, "leaf.sqlite");
        ProjectId p;
        ArtifactId a;
        TaskId t;
        NoteId n;
        string key;
        using (var v5 = Ok(ProjectRegistry.Open(file, TimeProvider.System, [Schema.V1, Schema.V2, Schema.V3, Schema.V4, Schema.V5]), "a version 5 database"))
        {
            Eq(5, v5.SchemaVersion, "version 5");
            var w = Ok(v5.CreateWorkspace(Alice, "w"), "workspace");
            p = Ok(v5.CreateProject(Alice, w.Id, null, "kept"), "project").Id;
            var art = Ok(ArtifactStore.Create(v5, Path.Combine(dir, "data")), "store");
            var staged = Ok(art.Stage(Alice, p, new StageRequest("kept.pdf", "application/pdf", new MemoryStream(Pdf))), "stage");
            a = Ok(art.Finalize(Alice, staged.Id, false), "finalize").Id;
            var tasks = Ok(TaskStore.Create(v5, art), "tasks");
            t = Ok(tasks.CreateTask(Alice, p, new TaskRequest("kept", [new StepRequest("tool-0")], Idempotency.Safe)), "task").Id;
            n = Ok(Ok(NoteStore.Create(v5, art, tasks), "notes").CreateNote(Alice, p, "kept note", Lifecycle.Pinned, Doc(Para("升級之前"))), "note").Id;
            var search = Ok(SearchIndex.Create(v5), "search");
            var entry = Ok(search.RegisterCache(Alice, p, new CacheKeyParts(new string('a', 64), "r1", "tool-0", "1.0.0", "project"), SearchKind.Artifact, a.Value), "cache");
            key = entry.Key;
            Eq("0", v5.Connection.Scalar("SELECT count(*) FROM sqlite_master WHERE name = 'tool_calls'"), "no tool tables before the upgrade");
        }
        Eq(6, Schema.All[5].Version, "S6.7 added schema version 6");
        using var v6 = Ok(ProjectRegistry.Open(file, TimeProvider.System, [Schema.V1, Schema.V2, Schema.V3, Schema.V4, Schema.V5, Schema.V6]), "opened with the S6.7 migrations");
        Eq(6, v6.SchemaVersion, "upgraded to version 6");
        Eq("kept", Ok(v6.GetProject(Alice, p), "project").Name, "projects are kept");
        var store = Ok(ArtifactStore.Create(v6, Path.Combine(dir, "data")), "artifact store");
        Ok(store.VerifyArtifactHash(Alice, a), "artifacts are kept");
        var ts = Ok(TaskStore.Create(v6, store), "task store");
        Eq("kept", Ok(ts.GetTask(Alice, t), "task").TaskType, "tasks are kept");
        var notes = Ok(NoteStore.Create(v6, store, ts), "note store");
        Eq("kept note", Ok(notes.GetNote(Alice, n), "note").Title, "notes are kept");
        var search6 = Ok(SearchIndex.Create(v6), "search");
        Ok(search6.GetCache(Alice, key), "cache entries are kept");
        Eq(1, Ok(search6.Search(Alice, "升級之前"), "search").Total, "the search index still works");
        foreach (string table in new[] { "tool_calls", "tool_approvals", "tool_task_owners" })
            Eq("1", v6.Connection.Scalar("SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = ?", table), table + " exists");

        // The triggers: append only, the end once, an approval used once, an owner never changed.
        var db = v6.Connection;
        string now = ProjectRegistry.StampOf(DateTimeOffset.UtcNow);
        db.Execute("INSERT INTO tool_calls (id, project_id, tool_id, tool_version, actor_id, actor_type, operations, decision, grants_json, inputs_json, started_at) " +
                   "VALUES ('c1', ?, 'leaf.x', '1.0.0', 'alice', 'user', 'read', 'allowed', '[]', '[]', ?)", G(p), now);
        Throws(() => db.Execute("UPDATE tool_calls SET tool_id = 'leaf.y' WHERE id = 'c1'"), "a start field changed");
        Throws(() => db.Execute("UPDATE tool_calls SET decision = 'denied', deny_code = 'x' WHERE id = 'c1'"), "the decision changed");
        db.Execute("UPDATE tool_calls SET finished_at = ?, outcome = 'failed', error_code = 'e' WHERE id = 'c1'", now);
        Throws(() => db.Execute("UPDATE tool_calls SET outcome = 'succeeded' WHERE id = 'c1'"), "the outcome written twice");
        Throws(() => db.Execute("UPDATE tool_calls SET error_code = NULL WHERE id = 'c1'"), "the error cleared");
        db.Execute("UPDATE tool_calls SET hypothesis = 'h' WHERE id = 'c1'");
        Throws(() => db.Execute("UPDATE tool_calls SET hypothesis = 'h2' WHERE id = 'c1'"), "the hypothesis written twice");
        db.Execute("UPDATE tool_calls SET verified_root_cause = 'v' WHERE id = 'c1'");
        Throws(() => db.Execute("UPDATE tool_calls SET verified_root_cause = NULL WHERE id = 'c1'"), "the root cause cleared");
        Throws(() => db.Execute("DELETE FROM tool_calls WHERE id = 'c1'"), "a call record deleted");
        Throws(() => db.Execute("INSERT INTO tool_calls (id, project_id, tool_id, tool_version, actor_id, actor_type, operations, decision, grants_json, inputs_json, started_at) " +
                                "VALUES ('c2', ?, 'leaf.x', '1.0.0', 'alice', 'user', 'read', 'denied', '[]', '[]', ?)", G(p), now), "a refusal without its code");

        db.Execute("INSERT INTO tool_approvals (id, project_id, tool_id, tool_version, call_sha, approved_by, created_at, expires_at) VALUES ('a1', ?, 'leaf.x', '1.0.0', ?, 'alice', ?, ?)",
            G(p), new string('b', 64), now, now);
        Throws(() => db.Execute("UPDATE tool_approvals SET used_at = ? WHERE id = 'a1'", now), "used_at without the call");
        db.Execute("UPDATE tool_approvals SET used_at = ?, used_by_call = 'c1' WHERE id = 'a1'", now);
        Throws(() => db.Execute("UPDATE tool_approvals SET used_at = ?, used_by_call = 'c9' WHERE id = 'a1'", now), "an approval used twice");
        Throws(() => db.Execute("DELETE FROM tool_approvals WHERE id = 'a1'"), "an approval deleted");

        db.Execute("INSERT INTO tool_task_owners (task_id, actor_id, actor_type, steps_json, created_at) VALUES (?, 'alice', 'user', '[]', ?)", G(t), now);
        Throws(() => db.Execute("UPDATE tool_task_owners SET actor_id = 'bob' WHERE task_id = ?", G(t)), "a task owner changed");
        Throws(() => db.Execute("DELETE FROM tool_task_owners WHERE task_id = ?", G(t)), "a task owner deleted");
    }

    // ------------------------------------------------------------------ TL2

    private static void TL2Manifest()
    {
        var c = new ToolCatalog();
        var good = M("test.good", ReadCreate, parameters: [new ParamField("mode", ParamType.Enum, Values: ["a", "b"])]);
        var fake = new Fake(_ => OneText("x"));
        Ok(c.Register(good, fake), "a good manifest");
        Code(LeafErrors.ToolInvalid, c.Register(good, fake), "the same id twice", "duplicate");
        Code(LeafErrors.ToolInvalid, c.Register(null, fake), "no manifest", "manifest");
        Code(LeafErrors.ToolInvalid, c.Register(M("test.noadapter", ReadCreate), null), "no adapter", "manifest");
        var bad = new (string Why, ToolManifest Manifest, string Detail)[]
        {
            ("max below min", M("test.b1", ReadCreate, minIn: 2, maxIn: 1), "input"),
            ("an empty media type list", M("test.b2", ReadCreate, inputTypes: []), "input"),
            ("a bad media type", M("test.b3", ReadCreate, inputTypes: ["PDF"]), "input"),
            ("an enum without values", M("test.b4", ReadCreate, parameters: [new ParamField("mode", ParamType.Enum)]), "parameters"),
            ("values on a string", M("test.b5", ReadCreate, parameters: [new ParamField("mode", ParamType.String, Values: ["a"])]), "parameters"),
            ("a password parameter", M("test.b6", ReadCreate, parameters: [new ParamField("password", ParamType.String)]), "parameters"),
            ("an upper-case parameter", M("test.b7", ReadCreate, parameters: [new ParamField("Mode", ParamType.String)]), "parameters"),
            ("two parameters with one name", M("test.b8", ReadCreate, parameters: [new ParamField("a", ParamType.String), new ParamField("a", ParamType.Int)]), "parameters"),
            ("min above max", M("test.b9", ReadCreate, parameters: [new ParamField("n", ParamType.Int, Min: 5, Max: 1)]), "parameters"),
            ("outputs from a read-only tool", M("test.b10", [ToolPermission.Read]), "output"),
            ("too large an output", M("test.b11", ReadCreate, maxBytes: OutputSchema.Limit + 1), "output"),
            ("output types without outputs", M("test.b12", ReadCreate) with { Output = new OutputSchema(0, ["text/plain"], 1, false) }, "output"),
            ("cacheable but not safe", M("test.b13", ReadCreate, idem: Idempotency.CheckFirst, cacheable: true), "data_handling"),
            ("cacheable with two outputs", M("test.b14", ReadCreate, maxOutputs: 2, cacheable: true), "data_handling"),
            ("not local only", M("test.b15", ReadCreate) with { Data = new DataHandling(LocalOnly: false) }, "data_handling"),
            ("no summary", M("test.b16", ReadCreate) with { Summary = " " }, "summary"),
        };
        foreach (var (why, m, detail) in bad) Code(LeafErrors.ToolInvalid, c.Register(m, fake), why, detail);
        // A descriptor made by hand, around S6.1's checks: registering checks it again.
        var sneaky = good with { Descriptor = good.Descriptor with { ToolId = "test.sneaky", Permissions = [ToolPermission.Delete], Risk = RiskTier.Low } };
        Code(LeafErrors.ToolInvalid, c.Register(sneaky, fake), "a low-risk delete tool", "risk_tier");
        var shellSafe = good with { Descriptor = good.Descriptor with { ToolId = "test.shellsafe", Permissions = [ToolPermission.Shell], Risk = RiskTier.High } };
        Code(LeafErrors.ToolInvalid, c.Register(shellSafe, fake), "a shell tool retried blindly", "idempotency");
        // What was registered is a copy: changing the list given does not change it.
        var values = new List<string> { "x", "y" };
        var types = new List<string> { "text/plain" };
        var mutable = new ToolManifest(good.Descriptor with { ToolId = "test.copy" },
            new InputSchema(0, 1, null, [new ParamField("mode", ParamType.Enum, Values: values)]), new OutputSchema(1, types, 10, false), new DataHandling(), "copy");
        Ok(c.Register(mutable, fake), "register the copy");
        values.Add("z");
        types.Add("text/html");
        var kept = c.Manifests.Single(m => m.ToolId == "test.copy");
        Eq(2, kept.Input.Parameters[0].Values!.Count, "the values list is copied");
        Eq(1, kept.Output.MediaTypes.Count, "the media types are copied");

        using var w = new World();
        var std = StandardTools.Catalog();
        Ok(ToolBus.Create(w.Reg, w.Art, w.Tasks, w.Notes, w.Search, std, w.Work), "a second bus");
        True(std.Frozen, "making a bus freezes its catalog");
        Code(LeafErrors.ToolInvalid, std.Register(M("test.late", ReadCreate), fake), "registering after the bus is made", "frozen");
        Eq(4, w.Bus.Tools.Count, "the bus has the standard tools and OCR");
        True(w.Bus.Tools.Select(m => m.ToolId).SequenceEqual(new[] { StandardTools.ArtifactExport, StandardTools.DspEngine, StandardTools.NoteExport, "leaf.ocr" }),
            "the standard tool ids");
        Code(LeafErrors.ToolInvalid, ToolBus.Create(w.Reg, w.Art, w.Tasks, w.Notes, w.Search, new ToolCatalog(), "relative\\work"), "a relative work folder", "work_root");
    }

    // ------------------------------------------------------------------ TL3

    private static void TL3Denied()
    {
        using var w = new World();
        var note = w.Note("n", Para("hello"));
        var exportCall = new ToolCall(w.P.Id, StandardTools.NoteExport, NoteExportTool.Version, null, NoteParams(note, "markdown"));
        Allowed(w.Bus.Check(Alice, exportCall), "alice may export");
        Allowed(w.Bus.Check(Agent, exportCall), "agent-a (Edit) may export");
        Denied(w.Bus.Check(Stranger, exportCall), LeafErrors.RegistryNotFound, "project", "an agent without a grant does not even see the project");
        Denied(w.Bus.Check(Bob, exportCall), LeafErrors.RegistryNotFound, "project", "bob does not see the project");
        Denied(w.Bus.Check(Reader, exportCall), LeafErrors.ToolPermissionDenied, "project_edit", "a reader cannot use a tool that creates");
        Denied(w.Bus.Check(Guest, exportCall), LeafErrors.ToolPermissionDenied, "guest_read_only", "a guest cannot use a tool that writes");
        Denied(w.Bus.Check(Alice, exportCall with { ToolId = "leaf.nothing" }), LeafErrors.ToolNotRegistered, "tool", "a tool that is not registered");
        Denied(w.Bus.Check(Alice, exportCall with { ToolVersion = "1.0.1" }), LeafErrors.ToolNotRegistered, "version", "another version");
        Code(LeafErrors.RegistryNotFound, w.Bus.Submit(Stranger, w.P.Id, new ToolTaskRequest("t", [new ToolStep(StandardTools.NoteExport, NoteExportTool.Version, null, NoteParams(note, "plain"))])),
            "submitting without a grant");

        // Inputs of another project: only with a reference grant.
        var other = w.MakePdf("other.pdf", w.Q.Id);
        var cross = new ToolCall(w.P.Id, StandardTools.ArtifactExport, "1.0.0", [Ref(other)], new JsonObject { ["root"] = G(w.ExportRoot.Id) }.ToJsonString());
        Denied(w.Bus.Check(Alice, cross), LeafErrors.ToolPermissionDenied, "input_other_project", "an input of project Q");
        var reference = Ok(w.Reg.GrantReference(Alice, w.P.Id, w.Q.Id, w.Clock.Now.AddDays(1)), "reference grant");
        Allowed(w.Bus.Check(Alice, cross), "with a reference grant");
        Ok(w.Reg.RevokeReference(Alice, reference.Id), "revoke the reference");
        Denied(w.Bus.Check(Alice, cross), LeafErrors.ToolPermissionDenied, "input_other_project", "after the reference is revoked");
        Denied(w.Bus.Check(Agent, cross), LeafErrors.ToolPermissionDenied, "input_not_visible", "agent-a cannot see Q's artifact");
        var otherNote = Ok(w.Notes.CreateNote(Alice, w.Q.Id, "q", Lifecycle.Evidence, Doc(Para("q"))), "note in Q");
        Denied(w.Bus.Check(Alice, exportCall with { ParametersJson = NoteParams(otherNote, "plain") }), LeafErrors.ToolPermissionDenied, "note_other_project", "a note of Q");

        // Every refusal is a record alice can read; bob cannot read any of them.
        var calls = Ok(w.Bus.ListCalls(Alice, w.P.Id, 500), "list calls");
        var denied = calls.Where(c => !c.Allowed).ToList();
        True(denied.Count >= 9, "the refusals are recorded: " + denied.Count);
        True(denied.All(c => c.DenyCode is not null && c.Outcome == "denied" && c.FinishedAt is not null), "each refusal has its code and outcome");
        True(denied.Any(c => c.ActorId == Stranger.ActorId && c.DenyCode == LeafErrors.RegistryNotFound.Code), "agent-x's refusal is recorded");
        True(denied.Any(c => c.ActorId == Guest.ActorId && c.DenyDetail == "guest_read_only"), "the guest's refusal is recorded");
        True(calls.Where(c => c.Allowed).All(c => c.Outcome == "checked"), "checks that were allowed are recorded as checked");
        var agentCall = calls.First(c => c.ActorId == Agent.ActorId && c.Allowed);
        True(agentCall.Grants.Contains(G(w.AgentGrant.Id)), "the grant used is recorded");
        True(agentCall.Operations.SequenceEqual(ReadCreate), "the operations are the manifest's");
        True(agentCall.ParamsSha256 is { Length: 64 } && !agentCall.InputsJson.Contains("markdown", StringComparison.Ordinal), "parameters only as a hash");
        Code(LeafErrors.RegistryNotFound, w.Bus.ListCalls(Bob, w.P.Id), "bob cannot list the calls");
        Code(LeafErrors.RegistryNotFound, w.Bus.GetCall(Bob, agentCall.Id), "bob cannot read a call");
        Code(LeafErrors.RegistryNotFound, w.Bus.GetCall(Alice, Guid.NewGuid()), "no such call");
        Eq(agentCall.Id, Ok(w.Bus.GetCall(Reader, agentCall.Id), "a reader can read the record").Id, "GetCall");

        // Baseline only: how long one check takes.
        var times = new List<double>();
        for (int i = 0; i < 100; i++)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            w.Bus.Check(Agent, exportCall);
            times.Add(sw.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        Measures["check_median_ms"] = Math.Round(times[50], 3);
        Measures["check_p95_ms"] = Math.Round(times[95], 3);
    }

    // ------------------------------------------------------------------ TL4

    private static void TL4Never()
    {
        using var w = new World(null,
            (M("test.shell", [ToolPermission.Shell], RiskTier.High, Idempotency.NeverRetry, maxOutputs: 0), new Fake(_ => ToolOutcome.Done())),
            (M("test.send", [ToolPermission.Read, ToolPermission.ExternalSend], RiskTier.High, Idempotency.NeverRetry, maxOutputs: 0), new Fake(_ => ToolOutcome.Done())),
            (M("test.shellmodify", [ToolPermission.Modify, ToolPermission.Shell], RiskTier.High, Idempotency.NeverRetry), new Fake(_ => OneText("x"))));
        foreach (var (tool, detail) in new[] { ("test.shell", "shell"), ("test.send", "external_send"), ("test.shellmodify", "shell") })
        {
            var call = new ToolCall(w.P.Id, tool, "1.0.0");
            Denied(w.Bus.Check(Alice, call), LeafErrors.ToolPermissionDenied, detail, tool + ": even the owner");
            Code(LeafErrors.ToolPermissionDenied, w.Bus.Submit(Alice, w.P.Id, new ToolTaskRequest("t", [new ToolStep(tool, "1.0.0")])), tool + ": submit", detail);
            Code(LeafErrors.ToolPermissionDenied, w.Bus.Approve(Alice, call), tool + ": cannot be approved", detail);
        }
        Eq("0", w.Reg.Connection.Scalar("SELECT count(*) FROM tool_approvals"), "no approval was made");
        Eq("0", w.Reg.Connection.Scalar("SELECT count(*) FROM tool_task_owners"), "no task was submitted");
        Eq("0", w.Reg.Connection.Scalar("SELECT count(*) FROM tasks"), "no task was made");
        var calls = Ok(w.Bus.ListCalls(Alice, w.P.Id), "calls");
        Eq(6, calls.Count, "each check and each submit is recorded");
        True(calls.All(c => !c.Allowed), "all refused");
    }

    // ------------------------------------------------------------------ TL5

    private static void TL5Approval()
    {
        var modify = new Fake(_ => OneText("changed"));
        using var w = new World(null,
            (M("test.modify", [ToolPermission.Read, ToolPermission.Modify], RiskTier.High, Idempotency.CheckFirst,
                parameters: [new ParamField("x", ParamType.String)]), modify));
        var call = new ToolCall(w.P.Id, "test.modify", "1.0.0", null, """{"x":"a"}""");
        var step = new ToolStep("test.modify", "1.0.0", null, """{"x":"a"}""");
        Denied(w.Bus.Check(Alice, call), LeafErrors.ToolApprovalRequired, "approval", "no approval yet");

        // Submitted without an approval: the run asks for it and the task fails (D1).
        var (task, lease) = w.Start(Alice, "cpu", step);
        var first = Ok(w.Bus.RunStep(Worker, lease, 0), "run without approval");
        Eq("denied", first.Outcome, "refused");
        Eq(TaskState.Failed, first.Task!.State, "the task failed");
        Eq(LeafErrors.ToolApprovalRequired.Code, first.Task.ErrorCode, "with the approval error");
        Eq(0, modify.Runs, "the tool did not run");

        Code(LeafErrors.ToolPermissionDenied, w.Bus.Approve(Agent, call), "an agent cannot approve", "only_users");
        Code(LeafErrors.ToolPermissionDenied, w.Bus.Approve(Worker, call), "a worker cannot approve", "only_users");
        Code(LeafErrors.RegistryNotFound, w.Bus.Approve(Bob, call), "bob cannot approve");
        var other = Ok(w.Bus.Approve(Alice, call with { ParametersJson = """{"x":"b"}""" }), "an approval of another call");
        Denied(w.Bus.Check(Alice, call), LeafErrors.ToolApprovalRequired, "approval", "an approval of other parameters does not count");
        var approval = Ok(w.Bus.Approve(Alice, call), "alice approves");
        Eq(Alice.ActorId, approval.ApprovedBy, "approved by alice");
        Eq(w.Clock.Now + ToolBus.ApprovalLife, approval.ExpiresAt, "expires in 10 minutes");
        Eq(approval.Id, Allowed(w.Bus.Check(Alice, call), "allowed now").Approval, "the check names the approval");
        True(other.CallSha256 != approval.CallSha256, "the two approvals are bound to different calls");

        Ok(w.Tasks.Retry(Alice, task.Id), "retry");
        var run = Ok(w.Bus.RunStep(Worker, w.Claim(task.Id), 0), "run with approval");
        Eq("succeeded", run.Outcome, "it ran");
        Eq(1, modify.Runs, "once");
        Eq(approval.Id, w.Call(run.CallId).Approval, "the record names the approval");
        True(w.Reg.Connection.Scalar("SELECT used_at FROM tool_approvals WHERE id = ?", approval.Id.ToString("D")) is not null, "the approval is used");
        Eq(run.CallId.ToString("D"), w.Reg.Connection.Scalar("SELECT used_by_call FROM tool_approvals WHERE id = ?", approval.Id.ToString("D")), "by that call");
        Denied(w.Bus.Check(Alice, call), LeafErrors.ToolApprovalRequired, "approval", "an approval is used once");
        var again = w.RunOne(Alice, step);
        Eq("denied", again.Outcome, "a second task needs a new approval");

        // Ten minutes later an approval no longer counts.
        Ok(w.Bus.Approve(Alice, call), "a new approval");
        Allowed(w.Bus.Check(Alice, call), "fresh");
        w.Clock.Now += TimeSpan.FromMinutes(11);
        Denied(w.Bus.Check(Alice, call), LeafErrors.ToolApprovalRequired, "approval", "expired");
        // An approver who lost Edit: their approval no longer counts.
        Ok(w.Reg.AddMember(Alice, w.P.Id, "bob", MemberRole.Editor), "bob is an editor");
        Ok(w.Bus.Approve(Bob, call), "bob approves");
        Allowed(w.Bus.Check(Alice, call), "bob's approval counts");
        Ok(w.Reg.RemoveMember(Alice, w.P.Id, "bob"), "bob removed");
        Denied(w.Bus.Check(Alice, call), LeafErrors.ToolApprovalRequired, "approval", "bob can no longer approve");

        var note = w.Note("n", Para("x"));
        Code(LeafErrors.ToolInvalid, w.Bus.Approve(Alice, new ToolCall(w.P.Id, StandardTools.NoteExport, NoteExportTool.Version, null, NoteParams(note, "plain"))),
            "a tool that needs no approval", "no_approval_needed");
    }
}
