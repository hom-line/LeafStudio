using System.Text;
using System.Text.Json.Nodes;
using Leaf.Agents;
using Leaf.Artifacts;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Tasks;
using Leaf.Tools;

namespace Leaf.Workspace.Tests;

/// <summary>S6.12 WS35-WS44 (spec _handoff/S6_12_WORKFLOW_HANDOFF_UI_SPEC_zh_TW.md 4.3): the 工作流程 tab's service.</summary>
internal static partial class Program
{
    private static readonly ActorContext AgentA = ActorContext.Create("agent-a", ActorType.Agent).Value;

    private sealed record FlowWorld(WorkspaceService S, Seed Seed, ProjectInfo P, RunInfo Run, Guid AgentRole, Guid WorkerRole, ArtifactInfo Pdf) : IDisposable
    {
        public void Dispose()
        {
            Seed.Dispose();
            S.Dispose();
        }

        public RunInfo Now() => Ok(S.Workflows.Detail(Run.Id), "detail").Run;

        /// <summary>The worker claims and runs what it may, under its role.</summary>
        public void Drive()
        {
            for (int i = 0; i < 10; i++)
            {
                var lease = Ok(Seed.Tasks.ClaimNext(Worker, ["cpu", "io"]), "claim next");
                if (lease is null) break;
                Ok(Seed.Orch.RunNode(Worker, lease, WorkerRole), "run node");
            }
        }
    }

    /// <summary>Project P, agent-a and worker-1 granted, roles for both. The run (started by agent-a): n1 extracts a text
    /// (test tool, run by worker-1, done); n2 and n3 are the engine's (standard tool, so the service's own bus knows them
    /// too): n2 depends on n1 and was submitted, n3 depends on n2.</summary>
    private static FlowWorld Flow()
    {
        var (s, _, _) = Open();
        var w = Ok(s.CreateWorkspace("W"), "workspace");
        var p = Ok(s.CreateProject(w.Id, null, "P"), "P");
        var seed = new Seed(s);
        seed.GrantWorker(p.Id);
        Ok(seed.Reg.Grant(Me, p.Id, AgentA, GrantAccess.Edit, TheClock.GetUtcNow().AddYears(1)), "grant agent-a");
        string[] tools = ["test.extract", StandardTools.DspEngine];
        var agentRole = Ok(seed.Orch.CreateProfile(Me, p.Id, "translator", "譯者", tools), "agent role").Id;
        var workerRole = Ok(seed.Orch.CreateProfile(Me, p.Id, "worker", "工作程式", tools), "worker role").Id;
        var text = seed.Text(p.Id, "in.txt", "hello");
        var staged = Ok(seed.Art.Stage(Me, p.Id, new StageRequest("a.pdf", "application/pdf", new MemoryStream(Encoding.ASCII.GetBytes("%PDF-1.4 a")))), "stage pdf");
        var pdf = Ok(seed.Art.Finalize(Me, staged.Id, false), "pdf");
        static JsonObject Node(string id, string tool, string version, string[] inputs, string[] deps, JsonObject? parameters = null)
        {
            var o = new JsonObject
            {
                ["id"] = id, ["tool"] = tool, ["version"] = version,
                ["inputs"] = new JsonArray([.. inputs.Select(i => (JsonNode)JsonValue.Create(i)!)]),
                ["depends_on"] = new JsonArray([.. deps.Select(i => (JsonNode)JsonValue.Create(i)!)]),
                ["expect"] = new JsonObject { ["outputs"] = 1 },
            };
            if (parameters is not null) o["parameters"] = parameters;
            return o;
        }
        string engine = DspEngineTool.Manifest.Version;
        var plan = new JsonObject
        {
            ["schema"] = "leaf.plan/1",
            ["nodes"] = new JsonArray(
                Node("n1", "test.extract", "1.0.0", ["artifact:" + LeafIds.Format(text.Id)], []),
                Node("n2", StandardTools.DspEngine, engine, ["artifact:" + LeafIds.Format(pdf.Id)], ["n1"], new JsonObject { ["operation"] = "render", ["page"] = 1, ["width"] = 600 }),
                Node("n3", StandardTools.DspEngine, engine, ["artifact:" + LeafIds.Format(pdf.Id)], ["n2"], new JsonObject { ["operation"] = "text" })),
        };
        var run = Ok(seed.Orch.Start(AgentA, p.Id, Ok(Plan.Parse(plan.ToJsonString()), "plan"), agentRole), "start");
        var world = new FlowWorld(s, seed, p, run, agentRole, workerRole, pdf);
        world.Drive();
        Ok(seed.Orch.Advance(AgentA, run.Id), "agent-a submits n2");
        return world;
    }

    private static NodeStatus FlowNode(RunInfo run, string id) => run.Nodes.First(n => n.NodeId == id);

    // ------------------------------------------------------------------ WS35 a run's nodes in order (G3 A)

    private static void WS35Detail()
    {
        using var f = Flow();
        var runs = Ok(f.S.Workflows.Runs(f.P.Id), "runs");
        Eq(f.Run.Id, runs.Single().Id, "the run is listed");
        var d = Ok(f.S.Workflows.Detail(f.Run.Id), "detail");
        Eq("n1,n2,n3", string.Join(",", d.Nodes.Select(n => n.Id)), "in the plan's order");
        Eq("0,1,2", string.Join(",", d.Nodes.Select(n => n.Depth)), "each under what it depends on");
        Eq("done", d.Nodes[0].Status.Status, "n1 done");
        Eq("running", d.Nodes[1].Status.Status, "n2 submitted");
        Eq("pending", d.Nodes[2].Status.Status, "n3 waits for n2");
        Eq("test.extract", d.Nodes[0].ToolId, "its tool");
        Eq("artifact:" + LeafIds.Format(f.Pdf.Id), d.Nodes[1].Inputs.Single(), "inputs are references");
        Eq("n2", d.Nodes[2].DependsOn.Single(), "what it depends on");
        True(typeof(WorkflowNode).GetProperty("Parameters") is null, "no parameters are carried to the page");
        Eq("agent-a", d.Run.Owner, "the owner");
        Eq(0, d.Handoffs.Count, "no handoff yet");
        Code(LeafErrors.RegistryNotFound, f.S.Workflows.Detail(LeafIds.New<RunId>()), "an unknown run");
    }

    // ------------------------------------------------------------------ WS36 誰做了什麼 (G3 A)

    private static void WS36Trace()
    {
        using var f = Flow();
        var trace = Ok(f.S.Workflows.Trace(f.Run.Id), "trace");
        var n1 = trace.Single(t => t.NodeId == "n1");
        Eq("agent-a", n1.SubmittedBy, "who submitted n1");
        Eq(f.AgentRole, n1.Profile, "under which role");
        True(n1.QaPassed == true && n1.Qa is not null, "its QA passed");
        var call = n1.Calls.Single();
        Eq("worker-1", call.WorkerId, "which worker ran it");
        True(call.Allowed && call.DenyCode is null, "allowed");
        Eq(FlowNode(f.Now(), "n1").Outputs.Single(), call.Outputs.Single(), "what it made");
        True(call.FinishedAt is not null, "finished");
        True(typeof(TraceCall).GetProperty("InputsJson") is null && typeof(TraceCall).GetProperty("ParamsSha256") is null, "no inputs or parameters");
        Eq(0, Workflows.Outputs("{ not json").Count, "a broken record shows nothing");
        Eq(0, Workflows.Outputs("[\"x\", 3]").Count, "not the record's shape");
        Eq(0, Workflows.Outputs("{\"artifacts\":[\"x\", 3]}").Count, "anything that is not an artifact is left out");
        Eq(1, trace.Count(t => t.NodeId == "n2"), "n2's task is listed too");
    }

    // ------------------------------------------------------------------ WS37 交出: the preview writes nothing (G4 A)

    private static void WS37Preview()
    {
        using var f = Flow();
        var preview = Ok(f.S.Workflows.PreviewHandoff(f.Run.Id), "preview");
        Eq("n1", string.Join(",", preview.Packet.CompletedSteps), "done");
        Eq("n2,n3", string.Join(",", preview.Packet.RemainingSteps), "not done");
        True(preview.Packet.SourceVersions.Count >= 2, "the inputs and n1's output, by hash");
        Eq(false, preview.ReplacesOpen, "nothing to replace");
        Eq(0, Ok(f.S.Workflows.Detail(f.Run.Id), "detail").Handoffs.Count, "the preview wrote nothing");
        var first = Ok(f.S.Workflows.Handoff(f.Run.Id), "交出");
        Eq("open", first.State, "open");
        Eq(null, first.To, "to anyone who may take it");
        Eq("local-user", first.From, "from the local person");
        Eq(first.Packet.RemainingSteps.Count, preview.Packet.RemainingSteps.Count, "as previewed");
        True(Ok(f.S.Workflows.PreviewHandoff(f.Run.Id, "agent-b"), "preview again").ReplacesOpen, "now one would be replaced");
        var second = Ok(f.S.Workflows.Handoff(f.Run.Id, "agent-b"), "to agent-b");
        Eq("agent-b", second.To, "addressed");
        var all = Ok(f.S.Workflows.Detail(f.Run.Id), "detail").Handoffs;
        Eq("superseded,open", string.Join(",", all.Select(h => h.State)), "the first was replaced");
        Code(LeafErrors.HandoffInvalid, f.S.Workflows.Handoff(f.Run.Id, "not an id!"), "a bad address");
        Ok(f.S.Workflows.CancelHandoff(second.Id), "取消交接");
        Eq("cancelled", Ok(f.S.Workflows.Detail(f.Run.Id), "detail").Handoffs[^1].State, "cancelled");
    }

    // ------------------------------------------------------------------ WS38 接手: done nodes are kept (G5 A, AGENT-04)

    private static void WS38Accept()
    {
        using var f = Flow();
        var n1Task = FlowNode(f.Now(), "n1").Task;
        Ok(f.Seed.Tasks.RequestCancel(AgentA, FlowNode(f.Now(), "n2").Task!.Value), "agent-a stops n2 before handing over");
        var h = Ok(f.Seed.Orch.CreateHandoff(AgentA, f.Run.Id), "agent-a hands over");
        var accepted = Ok(f.S.Workflows.Accept(h.Id), "接手");
        Eq("accepted", accepted.State, "accepted");
        Eq("local-user", accepted.EndedBy, "by the local person");
        var run = f.Now();
        Eq("local-user", run.Owner, "the local person owns the run now");
        Eq(n1Task, FlowNode(run, "n1").Task, "n1 kept its task (not redone)");
        Eq("done", FlowNode(run, "n1").Status, "and is still done");
        var trace = Ok(f.S.Workflows.Trace(f.Run.Id), "trace");
        True(trace.Any(t => t.NodeId == "n2" && t.Replaced), "n2's old task is kept, replaced");
        var n2 = trace.Single(t => t.NodeId == "n2" && !t.Replaced);
        Eq("local-user", n2.SubmittedBy, "submitted again by the new owner");
        Eq(h.Id, n2.Handoff, "under the handoff");
        Code(LeafErrors.HandoffInvalid, f.S.Workflows.Accept(h.Id), "taken over once");
    }

    // ------------------------------------------------------------------ WS39 接手 refused: why (G5 A, AGENT-02)

    private static void WS39Refused()
    {
        using var f = Flow();
        var toB = Ok(f.Seed.Orch.CreateHandoff(AgentA, f.Run.Id, "agent-b"), "to agent-b");
        Code(LeafErrors.HandoffBlocked, f.S.Workflows.Accept(toB.Id), "not addressed to the local person", "not_addressed");
        Eq("open", Ok(f.S.Workflows.Detail(f.Run.Id), "detail").Handoffs[^1].State, "it stays open for agent-b");
        var n2 = FlowNode(f.Now(), "n2").Task!.Value;
        f.Seed.Tasks.Claim(Worker, n2, Ok(f.Seed.Tasks.GetTask(Me, n2), "n2").Revision);
        var any = Ok(f.Seed.Orch.CreateHandoff(AgentA, f.Run.Id), "to anyone");
        Code(LeafErrors.HandoffBlocked, f.S.Workflows.Accept(any.Id), "the worker still holds n2", "lease_held");
        Eq("open", Ok(f.S.Workflows.Detail(f.Run.Id), "detail").Handoffs[^1].State, "open: try again later");
        using var g = Flow();
        Ok(g.Seed.Tasks.RequestCancel(AgentA, FlowNode(g.Now(), "n2").Task!.Value), "n2 stopped");
        var h = Ok(g.Seed.Orch.CreateHandoff(AgentA, g.Run.Id), "handed over");
        Ok(g.Seed.Art.MarkStale(Me, FlowNode(g.Now(), "n1").Outputs.Single()), "n1's output changed since");
        Code(LeafErrors.HandoffBlocked, g.S.Workflows.Accept(h.Id), "a changed artifact blocks it");
        var blocked = Ok(g.S.Workflows.Detail(g.Run.Id), "detail").Handoffs[^1];
        Eq("blocked", blocked.State, "blocked, with its reason");
        True(blocked.Reason!.StartsWith("stale:", StringComparison.Ordinal), "the reason: " + blocked.Reason);
    }

    // ------------------------------------------------------------------ WS40 取消 run (G6 A)

    private static void WS40CancelRun()
    {
        using var f = Flow();
        var run = Ok(f.S.Workflows.CancelRun(f.Run.Id), "取消 run");
        Eq("cancelled", run.State, "cancelled");
        Eq(TaskState.CancelRequested, FlowNode(run, "n2").TaskState is TaskState.CancelRequested or TaskState.Cancelled ? TaskState.CancelRequested : FlowNode(run, "n2").TaskState,
            "n2 asked to stop");
        Code(LeafErrors.WorkflowState, f.S.Workflows.CancelRun(f.Run.Id), "once", "cancelled");
        Code(LeafErrors.WorkflowState, f.S.Workflows.Handoff(f.Run.Id), "a cancelled run is not handed over", "cancelled");
        Code(LeafErrors.WorkflowState, f.S.Workflows.Restart(f.Run.Id, "n1"), "nor restarted", "cancelled");
    }

    // ------------------------------------------------------------------ WS41 從這個節點重新開始 (G6 A)

    private static void WS41Restart()
    {
        using var f = Flow();
        Eq("n1,n2,n3", string.Join(",", Ok(f.S.Workflows.RestartSet(f.Run.Id, "n1"), "from n1")), "n1 takes everything after it");
        Eq("n2,n3", string.Join(",", Ok(f.S.Workflows.RestartSet(f.Run.Id, "n2"), "from n2")), "n2 takes n3");
        Eq("n3", string.Join(",", Ok(f.S.Workflows.RestartSet(f.Run.Id, "n3"), "from n3")), "n3 alone");
        Code(LeafErrors.WorkflowState, f.S.Workflows.RestartSet(f.Run.Id, "zz"), "an unknown node", "node");
        var old = FlowNode(f.Now(), "n1").Task;
        var run = Ok(f.S.Workflows.Restart(f.Run.Id, "n1"), "restart n1");
        Eq(null, FlowNode(run, "n1").Task, "n1's task was replaced: nothing current");
        True(Ok(f.S.Workflows.Trace(f.Run.Id), "trace").Any(t => t.Task == old && t.Replaced), "the old task and its record stay");
    }

    // ------------------------------------------------------------------ WS42 繼續: only the owner (G6 A)

    private static void WS42Advance()
    {
        using var f = Flow();
        Code(LeafErrors.WorkflowState, f.S.Workflows.Advance(f.Run.Id), "agent-a owns the run", "not_owner");
        Ok(f.Seed.Tasks.RequestCancel(AgentA, FlowNode(f.Now(), "n2").Task!.Value), "n2 stopped");
        var h = Ok(f.Seed.Orch.CreateHandoff(AgentA, f.Run.Id), "handed over");
        Ok(f.S.Workflows.Accept(h.Id), "接手");
        var before = FlowNode(f.Now(), "n2").Task;
        var run = Ok(f.S.Workflows.Advance(f.Run.Id), "繼續");
        Eq(before, FlowNode(run, "n2").Task, "nothing new to submit: n2 is already submitted");
        Eq("pending", FlowNode(run, "n3").Status, "n3 still waits for n2");
    }

    // ------------------------------------------------------------------ WS43 roles (G7 A)

    private static void WS43Roles()
    {
        using var f = Flow();
        var tools = f.S.Workflows.Tools().Select(t => t.ToolId).ToList();
        True(tools.Contains(StandardTools.NoteExport) && tools.Contains(StandardTools.DspEngine), "the tool catalog: " + string.Join(",", tools));
        var made = Ok(f.S.Workflows.CreateProfile(f.P.Id, "proofreader", "校對", [StandardTools.NoteExport]), "新增角色");
        Eq("local-user", made.CreatedBy, "made by the local person");
        Eq(StandardTools.NoteExport, made.Tools.Single(), "its tool");
        Code(LeafErrors.NameInvalid, f.S.Workflows.CreateProfile(f.P.Id, "校對 1", "x", [StandardTools.NoteExport]), "a name like a node ID", "name");
        Code(LeafErrors.NameInvalid, f.S.Workflows.CreateProfile(f.P.Id, "proofreader", "x", [StandardTools.NoteExport]), "the same name", "duplicate");
        Code(LeafErrors.ToolNotRegistered, f.S.Workflows.CreateProfile(f.P.Id, "ghost", "x", ["no.such-tool"]), "a tool not in the catalog");
        Code(LeafErrors.AgentProfileDenied, f.S.Workflows.CreateProfile(f.P.Id, "empty", "x", []), "at least one tool", "tools");
        var off = Ok(f.S.Workflows.DisableProfile(made.Id), "停用");
        True(off.Disabled, "disabled");
        Code(LeafErrors.AgentProfileDenied, f.S.Workflows.DisableProfile(made.Id), "once", "profile_disabled");
        var list = Ok(f.S.Workflows.Profiles(f.P.Id), "roles");
        Eq(3, list.Count, "a disabled role is still listed");
        True(list.Single(p => p.Name == "proofreader").Disabled, "as disabled");
        // 接手 under a role that lacks the engine: blocked, with the tool named
        Ok(f.Seed.Tasks.RequestCancel(AgentA, FlowNode(f.Now(), "n2").Task!.Value), "n2 stopped");
        var narrow = Ok(f.S.Workflows.CreateProfile(f.P.Id, "exporter", "x", [StandardTools.NoteExport]), "a narrow role");
        var h = Ok(f.Seed.Orch.CreateHandoff(AgentA, f.Run.Id), "handed over");
        Code(LeafErrors.HandoffBlocked, f.S.Workflows.Accept(h.Id, narrow.Id), "the role does not allow the engine", "waiting_permission:tool:" + StandardTools.DspEngine);
    }

    // ------------------------------------------------------------------ WS44 the service only asks the orchestrator

    private static void WS44Source()
    {
        string text = File.ReadAllText(Path.Combine(_repo, "app", "Leaf.Workspace", "Workflows.cs"));
        foreach (var bad in new[] { "SELECT", "UPDATE ", "INSERT", "Db.", ".Reg.", "Connection" })
            True(!text.Contains(bad, StringComparison.Ordinal), "Workflows.cs decides nothing itself: no " + bad);
        var lines = text.Split('\n');
        int publics = 0, locked = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            if (!lines[i].TrimStart().StartsWith("public Result<", StringComparison.Ordinal)) continue;
            publics++;
            if ((lines[i] + (i + 1 < lines.Length ? lines[i + 1] : "")).Contains("_s.Locked(", StringComparison.Ordinal)) locked++;
        }
        Eq(publics, locked, "every call goes through the service's lock");
        True(publics >= 13, "the calls are there: " + publics);
    }
}
