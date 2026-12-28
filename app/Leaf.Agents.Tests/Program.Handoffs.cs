using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Leaf.Artifacts;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Tasks;
using Leaf.Tools;

namespace Leaf.Agents.Tests;

internal static partial class Program
{
    private static readonly ActorContext AgentE = ActorContext.Create("agent-e", ActorType.Agent).Value;
    private static readonly ActorContext AgentF = ActorContext.Create("agent-f", ActorType.Agent).Value;

    /// <summary>n1 (translate the input) then n2 (translate n1's output); n1 run by worker-1.</summary>
    private static RunInfo HalfDone(World w, ArtifactInfo input, Guid role, Guid workerRole)
    {
        var run = Ok(w.Orch.Start(Agent, w.P.Id, Flow(N("n1", "test.translate", [Ref(input)]), N("n2", "test.translate", ["node:n1:0"], ["n1"])), role), "start");
        w.Drive(Worker, workerRole);
        run = w.Run(run.Id);
        Eq("done", Node(run, "n1").Status, "n1 is done");
        return run;
    }

    // ------------------------------------------------------------------ AG7: what a packet holds

    private static void AG7Packet()
    {
        using var w = new World();
        var any = w.Profile("any", World.AllTools);
        var wp = w.Profile("worker", World.AllTools);
        var src = w.MakeText("src.txt", "hello");
        const string Value = "sk-ABCDEFGHIJKLMNOPQRSTUV0123";
        var run = Ok(w.Orch.Start(Agent, w.P.Id, Flow(N("n1", "test.translate", [Ref(src)], parameters: new JsonObject { ["note"] = Value }),
            N("n2", "test.fail", ["node:n1:0"], ["n1"])), any), "start");
        w.Drive(Worker, wp);
        Ok(w.Orch.Advance(Agent, run.Id), "advance");
        w.Drive(Worker, wp);
        run = w.Run(run.Id);
        Eq("failed", Node(run, "n2").Status, "n2 failed");
        var failedCall = Ok(w.Orch.Trace(Alice, run.Id), "trace").Single(e => e.NodeId == "n2").Calls.Single(c => c.Outcome == "failed");
        Ok(w.Bus.AnnotateFailure(Alice, failedCall.Id, null, "the token=abcd1234secretvalue was wrong"), "a person writes the root cause");

        var h = Ok(w.Orch.CreateHandoff(Agent, run.Id, "agent-b"), "hand over");
        Eq("open", h.State, "open");
        var json = (JsonObject)JsonNode.Parse(h.PacketJson)!;
        string[] keys = ["schema", "handoff_id", "workspace_id", "project_id", "source_task_id", "source_run_id", "from_actor_id", "to_actor_id", "source_versions",
            "completed_steps", "remaining_steps", "artifact_refs", "checkpoint_ref", "known_errors", "review_status", "requires_new_authorization"];
        Eq(string.Join(",", keys.Order()), string.Join(",", json.Select(p => p.Key).Order()), "only the leaf.handoff/1 fields");
        Eq(HandoffPacket.Schema, (string?)json["schema"], "leaf.handoff/1");
        Eq(true, json["requires_new_authorization"]!.GetValue<bool>(), "it always needs new authorization");
        True(!h.PacketJson.Contains(Value, StringComparison.Ordinal), "no parameter value is in it");
        True(!h.PacketJson.Contains("note", StringComparison.Ordinal), "nor a parameter name");
        True(!h.PacketJson.Contains("abcd1234secretvalue", StringComparison.Ordinal), "the token in the root cause is not in it");
        Eq(LeafErrors.ToolFailed.Code, h.Packet.KnownErrors.Single().Code, "the known error");
        True(h.Packet.KnownErrors.Single().VerifiedRootCause!.Contains(Scrub.Mask, StringComparison.Ordinal), "the root cause is scrubbed");
        Eq("n1", string.Join(",", h.Packet.CompletedSteps), "done");
        Eq("n2", string.Join(",", h.Packet.RemainingSteps), "left");
        Eq(TaskState.Failed, h.Packet.ReviewStatus, "review status");
        True(h.Packet.SourceVersions.Count >= 3, "the input, n1's output and n1's QA report");
        foreach (var v in h.Packet.SourceVersions)
        {
            True(Regex.IsMatch(v.Ref, "^artifact:[0-9a-f-]{36}@[0-9]+$"), "a version reference: " + v.Ref);
            True(Regex.IsMatch(v.Sha256, "^[0-9a-f]{64}$"), "a SHA-256");
        }
        True(h.Packet.SourceVersions.Any(v => v.Ref == Ref(src) + "@1" && v.Sha256 == src.Sha256), "the input by its exact bytes");
        Eq(Ref(Node(run, "n1").Outputs[0]), h.Packet.ArtifactRefs.Single(), "n1's output by reference only");

        // It grants nothing.
        int tasks = w.TaskCount();
        var toStranger = Ok(w.Orch.CreateHandoff(Agent, run.Id, "agent-x"), "addressed to an agent with no grant");
        Eq("superseded", Ok(w.Orch.GetHandoff(Alice, h.Id), "the first").State, "the first one is superseded");
        Code(LeafErrors.RegistryNotFound, w.Orch.AcceptHandoff(Stranger, toStranger.Id, any), "it still cannot see the project");
        Eq("open", Ok(w.Orch.GetHandoff(Alice, toStranger.Id), "still").State, "and nothing changed");
        var toReader = Ok(w.Orch.CreateHandoff(Agent, run.Id, "agent-r"), "addressed to a reader");
        Code(LeafErrors.HandoffBlocked, w.Orch.AcceptHandoff(Reader, toReader.Id, any), "Read is not enough", "waiting_permission:project");
        Eq("blocked", Ok(w.Orch.GetHandoff(Alice, toReader.Id), "blocked").State, "blocked");
        Eq(tasks, w.TaskCount(), "no task was made");

        // The packet never changes, and a packet with a secret field is never read.
        Throws(() => w.Reg.Connection.Execute("UPDATE handoffs SET snapshot_json = ? WHERE id = ?", h.PacketJson.Replace("agent-b", "agent-x", StringComparison.Ordinal), G(h.Id)),
            "a packet is never rewritten");
        var withSecret = (JsonObject)JsonNode.Parse(h.PacketJson)!;
        withSecret["api_token"] = "x";
        Code(LeafErrors.HandoffSecretField, LeafJson.ReadHandoff(withSecret.ToJsonString()), "a secret field", "api_token");
        withSecret.Remove("api_token");
        withSecret["requires_new_authorization"] = false;
        Code(LeafErrors.HandoffAuthRequired, LeafJson.ReadHandoff(withSecret.ToJsonString()), "a packet that says it grants");
    }

    // ------------------------------------------------------------------ AG8: taking over needs permission

    private static void AG8Permissions()
    {
        using var w = new World();
        var any = w.Profile("any", World.AllTools);
        var extractOnly = w.Profile("extract-only", "test.extract");
        var wp = w.Profile("worker", World.AllTools);
        var until = w.Clock.Now.AddHours(1);
        Ok(w.Reg.Grant(Alice, w.P.Id, AgentE, GrantAccess.Read, w.Clock.Now.AddYears(5)), "agent-e reads");
        Ok(w.Reg.Grant(Alice, w.P.Id, AgentE, GrantAccess.Edit, until), "agent-e edits for an hour");
        Ok(w.Reg.Grant(Alice, w.P.Id, AgentF, GrantAccess.Edit, until), "agent-f edits for an hour");
        var run = HalfDone(w, w.MakeText("src.txt", "hello"), any, wp);

        var h = Ok(w.Orch.CreateHandoff(Agent, run.Id, "agent-b"), "hand over to agent-b");
        Code(LeafErrors.HandoffBlocked, w.Orch.AcceptHandoff(Agent, h.Id, any), "not addressed to agent-a", "not_addressed");
        Eq("open", Ok(w.Orch.GetHandoff(Alice, h.Id), "h").State, "someone else trying does not block it");
        Code(LeafErrors.WorkflowState, w.Orch.Advance(Agent, run.Id), "the owner waits while a handoff is open", "handoff_open");
        int tasks = w.TaskCount();
        Code(LeafErrors.HandoffBlocked, w.Orch.AcceptHandoff(AgentB, h.Id, extractOnly), "a role without the tool", "waiting_permission:tool:test.translate");
        var blocked = Ok(w.Orch.GetHandoff(Alice, h.Id), "h");
        Eq("blocked", blocked.State, "blocked");
        Eq("waiting_permission:tool:test.translate", blocked.Reason, "with its reason");
        Eq("blocked", w.Run(run.Id).State, "the run is blocked");
        Eq("blocked", Ok(w.Orch.Advance(Agent, run.Id), "advance").State, "nothing goes on");
        Eq(tasks, w.TaskCount(), "no task was made");

        w.Clock.Now = w.Clock.Now.AddHours(2);                    // the Edit grants of agent-e and agent-f expired
        var toE = Ok(w.Orch.CreateHandoff(Agent, run.Id, "agent-e"), "hand over to agent-e");
        Code(LeafErrors.HandoffBlocked, w.Orch.AcceptHandoff(AgentE, toE.Id, any), "its Edit grant expired", "waiting_permission:project");
        var toF = Ok(w.Orch.CreateHandoff(Agent, run.Id, "agent-f"), "hand over to agent-f");
        Code(LeafErrors.RegistryNotFound, w.Orch.AcceptHandoff(AgentF, toF.Id, any), "its only grant expired: it sees nothing");
        Eq("open", Ok(w.Orch.GetHandoff(Alice, toF.Id), "toF").State, "and it changed nothing");
        Eq(tasks, w.TaskCount(), "still no task");

        var toB = Ok(w.Orch.CreateHandoff(Agent, run.Id, "agent-b"), "hand over to agent-b again");
        var accepted = Ok(w.Orch.AcceptHandoff(AgentB, toB.Id, any), "agent-b takes it over");
        Eq("accepted", accepted.State, "accepted");
        Eq("agent-b", accepted.EndedBy, "by agent-b");
        run = w.Run(run.Id);
        Eq("agent-b", run.Owner, "agent-b owns the run now");
        Eq("agent-b", Node(run, "n2").SubmittedBy, "and submitted n2");
        Eq(toB.Id, Node(run, "n2").Handoff, "under that handoff");
        Code(LeafErrors.WorkflowState, w.Orch.Advance(Agent, run.Id), "agent-a no longer advances it", "not_owner");
        var states = Ok(w.Orch.ListHandoffs(Reader, run.Id), "list").Select(x => x.State).ToList();
        Eq("blocked,blocked,superseded,accepted", string.Join(",", states), "every handoff is kept with its end");
    }

    // ------------------------------------------------------------------ AG9: taking over after the data changed

    private static void AG9Changed()
    {
        using var w = new World();
        var any = w.Profile("any", World.AllTools);
        var wp = w.Profile("worker", World.AllTools);

        // A new version of the source file.
        string file = Path.Combine(w.Sources, "a.txt");
        File.WriteAllText(file, "version 1");
        var s1 = Ok(w.Art.RegisterSource(Alice, w.P.Id, w.SourceRoot.Id, "a.txt", "text/plain"), "source v1");
        var paper = w.Make(w.P.Id, "paper.txt", "text/plain", Encoding.UTF8.GetBytes("paper v1"), new ProvenanceLink(Relation.ExtractedFrom, s1.Id, null));
        var a = HalfDone(w, paper, any, wp);
        var ha = Ok(w.Orch.CreateHandoff(Agent, a.Id, "agent-b"), "hand over");
        File.WriteAllText(file, "version 2, changed");
        Eq(2, Ok(w.Art.RegisterSource(Alice, w.P.Id, w.SourceRoot.Id, "a.txt", "text/plain"), "source v2").Version, "a new version");
        a = w.Run(a.Id);
        Eq("stale", Node(a, "n1").Status, "n1 read an out-of-date input");
        Eq("blocked", a.State, "the run is blocked");
        Code(LeafErrors.HandoffBlocked, w.Orch.AcceptHandoff(AgentB, ha.Id, any), "the input changed", "stale:artifact:" + G(paper.Id));

        // An output marked out of date; a person starts the node again; a new handoff can be taken over.
        var src = w.MakeText("src.txt", "hello");
        var b = HalfDone(w, src, any, wp);
        var hb = Ok(w.Orch.CreateHandoff(Agent, b.Id, "agent-b"), "hand over");
        var out1 = Node(b, "n1").Outputs[0];
        Ok(w.Art.MarkStale(Alice, out1), "n1's output is out of date");
        Code(LeafErrors.HandoffBlocked, w.Orch.AcceptHandoff(AgentB, hb.Id, any), "an output changed", "stale:artifact:" + G(out1));
        Code(LeafErrors.WorkflowState, w.Orch.Restart(Agent, b.Id, "n1"), "an agent does not restart nodes", "only_users");
        b = Ok(w.Orch.Restart(Alice, b.Id, "n1"), "alice starts n1 again");
        Eq("ready", Node(b, "n1").Status, "n1 can go again");
        Eq("pending", Node(b, "n2").Status, "n2 waits for it");
        var hb2 = Ok(w.Orch.CreateHandoff(Agent, b.Id, "agent-b"), "a new handoff");
        Eq("n1,n2", string.Join(",", hb2.Packet.RemainingSteps), "both are left");
        Ok(w.Orch.AcceptHandoff(AgentB, hb2.Id, any), "agent-b takes it over");
        w.Drive(Worker2, wp);
        Ok(w.Orch.Advance(AgentB, b.Id), "advance");
        w.Drive(Worker2, wp);
        b = w.Run(b.Id);
        Eq("completed", b.State, "completed after the restart");
        True(Node(b, "n1").Outputs[0] != out1, "with a new output for n1");
        Eq(3, Ok(w.Orch.Trace(Alice, b.Id), "trace").Count, "the replaced task is kept in the trace");

        // A checkpoint out of date.
        var c = Ok(w.Orch.Start(Agent, w.P.Id, Flow(N("n1", "test.translate", [Ref(src)]), N("n2", "test.translate", ["node:n1:0"], ["n1"])), any), "start");
        var lease = w.Claim(Worker, Node(c, "n1").Task!.Value);
        var cp = w.MakeText("checkpoint.txt", "state after page 3");
        Ok(w.Tasks.SaveCheckpoint(Worker, lease, cp.Id), "a checkpoint");
        Ok(w.Orch.RunNode(Worker, lease, wp), "run n1");
        var hc = Ok(w.Orch.CreateHandoff(Agent, c.Id, "agent-b"), "hand over");
        Eq(Ref(cp), hc.Packet.CheckpointRef, "the packet names the checkpoint");
        Ok(w.Art.MarkStale(Alice, cp.Id), "the checkpoint is out of date");
        Code(LeafErrors.HandoffBlocked, w.Orch.AcceptHandoff(AgentB, hc.Id, any), "the checkpoint changed", "stale:checkpoint");
    }

    // ------------------------------------------------------------------ AG10: only what is left (AGENT-04)

    private static void AG10Unfinished()
    {
        using var w = new World();
        var any = w.Profile("any", World.AllTools);
        var wp = w.Profile("worker", World.AllTools);
        var src = w.MakeText("src.txt", "hello");
        var nodes = new List<JsonObject>();
        for (int i = 1; i <= 3; i++) nodes.Add(N("p" + i, "test.translate", [Ref(src)], parameters: new JsonObject { ["part"] = i }));
        for (int i = 4; i <= 6; i++) nodes.Add(N("p" + i, "test.translate", ["node:p" + (i - 3) + ":0"], ["p" + (i - 3)]));
        var run = Ok(w.Orch.Start(Agent, w.P.Id, Flow([.. nodes]), any), "six nodes");
        Eq(3, w.Drive(Worker, wp).Count, "agent-a's worker does the first three");
        run = w.Run(run.Id);
        var calls = run.Nodes.Take(3).ToDictionary(n => n.NodeId, n => w.CallsOf(n.Task!.Value));
        var outs = run.Nodes.Take(3).ToDictionary(n => n.NodeId, n => n.Outputs[0]);

        var h = Ok(w.Orch.CreateHandoff(Agent, run.Id, "agent-b"), "hand over");
        Eq("p1,p2,p3", string.Join(",", h.Packet.CompletedSteps), "three done");
        Eq("p4,p5,p6", string.Join(",", h.Packet.RemainingSteps), "three left");
        int tasks = w.TaskCount();
        Ok(w.Orch.AcceptHandoff(AgentB, h.Id, any), "agent-b takes it over");
        Eq(tasks + 3, w.TaskCount(), "agent-b submitted three tasks, no more");
        run = w.Run(run.Id);
        for (int i = 4; i <= 6; i++)
        {
            var n = Node(run, "p" + i);
            Eq("agent-b", n.SubmittedBy, n.NodeId + " by agent-b");
            Eq(h.Id, n.Handoff, n.NodeId + " under the handoff");
            Eq(Ref(outs["p" + (i - 3)]), Ok(w.Tasks.GetSteps(Alice, n.Task!.Value), "steps")[0].InputRefs[0], n.NodeId + " reads the output made before");
        }
        Eq(3, w.Drive(Worker2, wp).Count, "agent-b's worker does the last three");
        run = w.Run(run.Id);
        Eq("completed", run.State, "completed");
        foreach (var n in run.Nodes.Take(3))
        {
            Eq(calls[n.NodeId], w.CallsOf(n.Task!.Value), n.NodeId + " was not run again");
            Eq(outs[n.NodeId], n.Outputs[0], n.NodeId + " kept its output");
            Eq("agent-a", n.SubmittedBy, n.NodeId + " stays agent-a's");
        }
        Eq(6, Ok(w.Orch.Trace(Alice, run.Id), "trace").Count, "six tasks in all");
    }

    // ------------------------------------------------------------------ AG11: a lease still held

    private static void AG11Lease()
    {
        using var w = new World();
        var any = w.Profile("any", World.AllTools);
        var wp = w.Profile("worker", World.AllTools);
        var src = w.MakeText("src.txt", "hello");
        var run = Ok(w.Orch.Start(Agent, w.P.Id, Flow(N("n1", "test.translate", [Ref(src)])), any), "start");
        var old = Node(run, "n1").Task!.Value;
        var lease = w.Claim(Worker, old);                          // worker-1 takes it, then is lost
        var h = Ok(w.Orch.CreateHandoff(Agent, run.Id, "agent-b"), "hand over");
        Code(LeafErrors.HandoffBlocked, w.Orch.AcceptHandoff(AgentB, h.Id, any), "worker-1 holds the lease", "lease_held");
        Eq("open", Ok(w.Orch.GetHandoff(Alice, h.Id), "h").State, "it stays open");
        w.Clock.Now = w.Clock.Now.Add(TaskStore.DefaultLease).AddSeconds(1);
        Code(LeafErrors.HandoffBlocked, w.Orch.AcceptHandoff(AgentB, h.Id, any), "expired, but nobody swept yet", "lease_held");
        var swept = Ok(w.Tasks.Sweep(Alice), "sweep");
        True(swept.Retried.Contains(old), "the lost task is made ready again");
        Ok(w.Orch.AcceptHandoff(AgentB, h.Id, any), "now agent-b takes it over");
        Eq(TaskState.Cancelled, Ok(w.Tasks.GetTask(Alice, old), "old").State, "the old task is cancelled");
        run = w.Run(run.Id);
        True(Node(run, "n1").Task != old, "a new task");
        Eq("agent-b", Node(run, "n1").SubmittedBy, "submitted by agent-b");
        Code(LeafErrors.WorkflowState, w.Orch.RunNode(Worker, lease, wp), "the lost worker comes back", "not_a_node");
        w.Drive(Worker2, wp);
        Eq("completed", w.Run(run.Id).State, "completed by agent-b's worker");
    }

    // ------------------------------------------------------------------ AG12: failures and retries

    private static void AG12Retry()
    {
        using var w = new World();
        var any = w.Profile("any", World.AllTools);
        var wp = w.Profile("worker", World.AllTools);
        var src = w.MakeText("src.txt", "hello");
        var run = Ok(w.Orch.Start(Agent, w.P.Id, Flow(N("n0", "test.translate", [Ref(src)]), N("n1", "test.flaky", ["node:n0:0"], ["n0"]),
            N("n2", "test.translate", ["node:n1:0"], ["n1"])), any), "start");
        w.Drive(Worker, wp);
        Ok(w.Orch.Advance(Agent, run.Id), "advance");
        var failed = w.Drive(Worker, wp).Single();
        True(failed.Failure is not null && ReferenceEquals(failed.Failure.Error, LeafErrors.ToolFailed), "n1 failed: " + failed.Failure);
        run = w.Run(run.Id);
        Eq("failed", run.State, "the run failed");
        int tasks = w.TaskCount();
        Eq("failed", Ok(w.Orch.Advance(Agent, run.Id), "advance").State, "it does not go on by itself");
        Eq(tasks, w.TaskCount(), "nothing was submitted");
        Eq(1, w.Flaky.Runs, "and nothing was retried by itself");
        var call = Ok(w.Orch.Trace(Alice, run.Id), "trace").Single(e => e.NodeId == "n1").Calls.Single();
        Eq(LeafErrors.ToolFailed.Code, call.ErrorCode, "the error code");
        Eq("retryable", call.Retryability, "retryable");
        Eq(3, call.ExitCode, "the exit code");
        int n0Calls = w.CallsOf(Node(run, "n0").Task!.Value);

        var n1 = Node(run, "n1").Task!.Value;
        Ok(w.Tasks.Retry(Agent, n1), "agent-a retries n1");
        Eq(1, w.Drive(Worker, wp).Count, "n1 runs again");
        Ok(w.Orch.Advance(Agent, run.Id), "advance");
        w.Drive(Worker, wp);
        run = w.Run(run.Id);
        Eq("completed", run.State, "completed after the retry");
        Eq(n0Calls, w.CallsOf(Node(run, "n0").Task!.Value), "n0 was not run again");
        Eq(2, Ok(w.Tasks.GetAttempts(Alice, n1), "attempts").Count, "n1 had two attempts");
        Eq(n1, Node(run, "n1").Task, "on the same task");

        // A tool that must never be retried by itself: only a person retries it.
        var never = Ok(w.Orch.Start(Agent, w.P.Id, Flow(N("m", "test.never", [Ref(src)])), any), "a never-retry node");
        w.Drive(Worker, wp);
        var m = Node(w.Run(never.Id), "m").Task!.Value;
        Code(LeafErrors.TaskRetryNotAllowed, w.Tasks.Retry(Agent, m), "an agent may not retry it", "never_retry");
        Ok(w.Tasks.Retry(Alice, m), "alice may");
        w.Drive(Worker, wp);
        Eq("completed", w.Run(never.Id).State, "completed after alice's retry");
    }

    // ------------------------------------------------------------------ AG13: MVP-C from start to end

    private static void AG13MvpC()
    {
        using var w = new World();
        var translator = Ok(w.Orch.CreateProfile(Alice, w.P.Id, "translator", "翻譯者：擷取和翻譯", ["test.extract", "test.translate"]), "translator").Id;
        var proofreader = Ok(w.Orch.CreateProfile(Alice, w.P.Id, "proofreader", "校對者：翻譯、校對、匯出", ["test.translate", "test.proof", "leaf.artifact-export"]), "proofreader").Id;
        var workerA = w.Profile("worker-translate", "test.extract", "test.translate");
        var workerB = w.Profile("worker-proof", "test.translate", "test.proof", "leaf.artifact-export");
        var paper = w.Make(w.P.Id, "paper.pdf", "application/pdf", Encoding.ASCII.GetBytes("%PDF-1.7 paper"));
        var plan = Flow(
            N("extract", "test.extract", [Ref(paper)]),
            N("t1", "test.translate", ["node:extract:0"], ["extract"], new JsonObject { ["part"] = 1 }),
            N("t2", "test.translate", ["node:extract:0"], ["extract"], new JsonObject { ["part"] = 2 }),
            N("proof", "test.proof", ["node:t1:0", "node:t2:0"], ["t1", "t2"], expect: E(review: true)),
            N("export", "leaf.artifact-export", ["node:proof:0"], ["proof"], new JsonObject { ["root"] = G(w.ExportRoot.Id), ["file_name"] = "paper-zh.txt" }, E(outputs: 0)));

        // Agent A (translator) and worker-1: the extraction and the first half.
        var run = Ok(w.Orch.Start(Agent, w.P.Id, plan, translator), "agent-a starts");
        w.Drive(Worker, workerA);
        run = Ok(w.Orch.Advance(Agent, run.Id), "t1 and t2 submitted");
        Ok(w.Orch.RunNode(Worker, w.Claim(Worker, Node(run, "t1").Task!.Value), workerA), "worker-1 does t1 only");
        Code(LeafErrors.AgentProfileDenied, w.Orch.Start(Agent, w.P.Id, Flow(N("x", "test.proof", [Ref(paper)])), translator), "a translator cannot proofread",
            "tool:test.proof");
        var h = Ok(w.Orch.CreateHandoff(Agent, run.Id, "agent-b"), "agent-a hands over");

        // Agent B (proofreader) and worker-2: checked again, then only what is left.
        var accepted = Ok(w.Orch.AcceptHandoff(AgentB, h.Id, proofreader), "agent-b takes it over");
        Eq("accepted", accepted.State, "accepted");
        w.Drive(Worker2, workerB);
        run = Ok(w.Orch.Advance(AgentB, run.Id), "proof submitted");
        var proof = w.Drive(Worker2, workerB).Single();
        Eq(TaskState.NeedsReview, proof.Task!.State, "the proofread text waits for a person");
        Ok(w.Tasks.Review(Alice, proof.Task.Id, ReviewDecision.Approve, [proof.Qa!.Value]), "alice approves it with the QA report");
        Ok(w.Orch.Advance(AgentB, run.Id), "export submitted");
        w.Drive(Worker2, workerB);
        run = w.Run(run.Id);
        Eq("completed", run.State, "the run is completed");
        string expected = "proofed(translated#1(extract(%PDF-1.7 paper))|translated#2(extract(%PDF-1.7 paper)))";
        Eq(expected, w.Text(Node(run, "proof").Outputs[0]), "the proofread text");
        Eq(expected, File.ReadAllText(Path.Combine(w.Export, "paper-zh.txt")), "exported to the project's folder");

        // Who did what.
        var trace = Ok(w.Orch.Trace(Reader, run.Id), "a reader traces the run");
        string Who(TraceEntry e) => e.NodeId + ":" + e.SubmittedBy + ":" + (e.Replaced ? "replaced" : e.Calls.SingleOrDefault(c => c.Outcome is "succeeded" or "cached")?.WorkerId ?? "-");
        Eq("extract:agent-a:worker-1,t1:agent-a:worker-1,t2:agent-a:replaced,t2:agent-b:worker-2,proof:agent-b:worker-2,export:agent-b:worker-2",
            string.Join(",", trace.Select(Who)), "every node, who submitted it and which worker ran it");
        foreach (var e in trace.Where(e => !e.Replaced))
        {
            True(e.Qa is not null, e.NodeId + " has a QA report");
            True(e.Calls.Single(c => c.Outcome is "succeeded" or "cached").Grants.Count >= 2, e.NodeId + ": the grants used are recorded");
            Eq(e.SubmittedBy == "agent-b" ? h.Id : (HandoffId?)null, e.Handoff, e.NodeId + ": the handoff it was submitted under");
            Eq(e.SubmittedBy == "agent-b" ? proofreader : translator, e.Profile, e.NodeId + ": the role it was submitted under");
        }
        Evidence["run"] = G(run.Id);
        Evidence["state"] = run.State;
        Evidence["handoff"] = G(h.Id);
        Evidence["packet_sha256"] = h.PacketSha256;
        Evidence["trace"] = new JsonArray([.. trace.Select(e => (JsonNode)new JsonObject
        {
            ["node"] = e.NodeId, ["task"] = G(e.Task), ["submitted_by"] = e.SubmittedBy, ["replaced"] = e.Replaced,
            ["role"] = e.Profile == translator ? "translator" : e.Profile == proofreader ? "proofreader" : null,
            ["handoff"] = e.Handoff is { } x ? G(x) : null,
            ["worker"] = e.Calls.SingleOrDefault(c => c.Outcome is "succeeded" or "cached")?.WorkerId,
            ["qa_passed"] = e.QaPassed,
        })]);
    }

    // ------------------------------------------------------------------ AG14: the source

    private static void AG14Source()
    {
        string app = Path.Combine(_repo, "app");
        string dir = Path.Combine(app, "Leaf.Agents");
        True(Directory.Exists(dir), "the repo is found: " + _repo);
        var files = Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                     && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal)).ToList();
        True(files.Count >= 4, "Leaf.Agents has its sources");
        string all = string.Join("\n", files.Select(File.ReadAllText));
        string[] network = ["Http" + "Client", "Web" + "Client", "Web" + "Request", "Tcp" + "Client", "Sock" + "et", "System" + ".Net", "Dns" + ".", "Uri" + "Builder",
            "ht" + "tp:", "ht" + "tps:"];
        foreach (string word in network) True(!all.Contains(word, StringComparison.Ordinal), "no network (" + word + ")");
        foreach (string word in new[] { "Process" + ".Start", "Process" + "StartInfo", "System.Diagnostics." + "Process", "cmd" + ".exe", "power" + "shell" })
            True(!all.Contains(word, StringComparison.OrdinalIgnoreCase), "runs no program (" + word + ")");
        foreach (string word in new[] { "File" + ".", "Directory" + ".", "FileStream", "StreamReader(" })
            True(!all.Contains(word, StringComparison.Ordinal), "reads and writes no file of its own, plans and roles included (" + word + ")");
        foreach (string word in new[] { "APP" + "DATA", "Special" + "Folder", "test" + "_notes", "Notes" + ".Core", "engine" + "\\\\bin", "engine" + "/bin", "Dsp" + "Engine.exe", "DuplexScan" + "PDF" })
            True(!all.Contains(word, StringComparison.OrdinalIgnoreCase), "no user data, notes centre, engine or older code (" + word + ")");
        True(!all.Contains("GetEnvironment" + "Variable", StringComparison.Ordinal), "no settings from the environment");
        True(!all.Contains("Thread" + "(", StringComparison.Ordinal) && !all.Contains("Task" + ".Run", StringComparison.Ordinal) && !all.Contains("Timer", StringComparison.Ordinal),
            "no thread or timer of its own");
        string csproj = File.ReadAllText(Path.Combine(dir, "Leaf.Agents.csproj"));
        True(!csproj.Contains("PackageReference", StringComparison.Ordinal), "no packages");
        True(!csproj.Contains("Dsp.", StringComparison.Ordinal), "no older project referenced");
    }
}
