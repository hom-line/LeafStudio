using System.Text.Json;
using Leaf.Agents;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Tools;

namespace Leaf.Workspace;

/// <summary>One node of a run as the 工作流程 tab shows it (G3 A): the plan's tool, inputs (references only, never the
/// parameters) and dependencies, how deep it sits under them, and its status now.</summary>
public sealed record WorkflowNode(string Id, string ToolId, string ToolVersion, IReadOnlyList<string> Inputs, IReadOnlyList<string> DependsOn,
    int Depth, NodeStatus Status);

/// <summary>A run with its nodes in the plan's order and its handoffs, oldest first.</summary>
public sealed record RunDetail(RunInfo Run, IReadOnlyList<WorkflowNode> Nodes, IReadOnlyList<HandoffInfo> Handoffs);

/// <summary>One tool call of a node's task (G3 A): who, which worker, allowed or why not, when, what came out and the
/// error. The call's inputs and parameters are not carried (the packet never holds them either).</summary>
public sealed record TraceCall(string ToolId, string ActorId, ActorType ActorType, string? WorkerId, bool Allowed, string? DenyCode, string? DenyDetail,
    DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string? Outcome, IReadOnlyList<ArtifactId> Outputs, string? ErrorCode, string? VerifiedRootCause);

/// <summary>One task a node had (a replaced one too): who submitted it, under which role and handoff, its QA and its calls.</summary>
public sealed record TraceStep(string NodeId, TaskId Task, string SubmittedBy, ActorType SubmittedType, Guid? Profile, HandoffId? Handoff, bool Replaced,
    ArtifactId? Qa, bool? QaPassed, IReadOnlyList<TraceCall> Calls);

/// <summary>What 交出 would make now (G4 A): the packet, and whether an open handoff of the run would be replaced.</summary>
public sealed record HandoffPreview(HandoffPacket Packet, bool ReplacesOpen);

/// <summary>S6.12 (G1-G7 A, ADR-0031): the 工作流程 tab's calls. Every decision is the orchestrator's (S6.8): who may
/// hand over, take over, cancel, restart or advance, and what is checked again on taking over. This only reads for the
/// page, keeps the parameters out of what it shows, and works out which nodes a restart takes along. The local person
/// (<see cref="WorkspaceService.LocalUser"/>) is the actor.</summary>
public sealed class Workflows
{
    private readonly WorkspaceService _s;

    internal Workflows(WorkspaceService service) => _s = service;

    private static ActorContext Me => WorkspaceService.LocalUser;

    private Orchestrator Orch => _s.Orch;

    // ------------------------------------------------------------------ reading (G3 A)

    public Result<IReadOnlyList<RunInfo>> Runs(ProjectId project) => _s.Locked(() => Orch.ListRuns(Me, project));

    /// <summary>The run, its nodes in the plan's order with their depth (0 = depends on nothing; else one more than the
    /// deepest node it depends on) and its handoffs.</summary>
    public Result<RunDetail> Detail(RunId run) => _s.Locked(() =>
    {
        var info = Orch.GetRun(Me, run);
        if (!info.Ok) return Result<RunDetail>.Fail(info.Failure!);
        var plan = Orch.GetPlan(Me, run);
        if (!plan.Ok) return Result<RunDetail>.Fail(plan.Failure!);
        var handoffs = Orch.ListHandoffs(Me, run);
        if (!handoffs.Ok) return Result<RunDetail>.Fail(handoffs.Failure!);
        var depth = new Dictionary<string, int>(StringComparer.Ordinal);
        var nodes = new List<WorkflowNode>();
        foreach (var n in plan.Value.Nodes)
        {
            int d = n.DependsOn.Count == 0 ? 0 : n.DependsOn.Max(x => depth.TryGetValue(x, out var v) ? v : 0) + 1;
            depth[n.Id] = d;
            var status = info.Value.Nodes.First(s => s.NodeId == n.Id);
            nodes.Add(new WorkflowNode(n.Id, n.ToolId, n.ToolVersion, [.. n.Inputs], [.. n.DependsOn], d, status));
        }
        return Result<RunDetail>.Success(new RunDetail(info.Value, nodes, handoffs.Value));
    });

    /// <summary>誰做了什麼: every task of the run's nodes and its tool calls, oldest first.</summary>
    public Result<IReadOnlyList<TraceStep>> Trace(RunId run) => _s.Locked(() =>
    {
        var trace = Orch.Trace(Me, run);
        if (!trace.Ok) return Result<IReadOnlyList<TraceStep>>.Fail(trace.Failure!);
        return Result<IReadOnlyList<TraceStep>>.Success(trace.Value.Select(t => new TraceStep(t.NodeId, t.Task, t.SubmittedBy, t.SubmittedType, t.Profile,
            t.Handoff, t.Replaced, t.Qa, t.QaPassed, t.Calls.Select(Call).ToList())).ToList());
    });

    private static TraceCall Call(ToolCallRecord c) =>
        new(c.ToolId, c.ActorId, c.ActorType, c.WorkerId, c.Allowed, c.DenyCode, c.DenyDetail, c.StartedAt, c.FinishedAt, c.Outcome,
            Outputs(c.OutputsJson), c.ErrorCode, c.VerifiedRootCause);

    /// <summary>The artifacts a call made, from its record (<c>{"artifacts":[id, ...], "exports":[...]}</c>; anything
    /// else is left out).</summary>
    internal static IReadOnlyList<ArtifactId> Outputs(string? json)
    {
        if (string.IsNullOrEmpty(json)) return [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("artifacts", out var made)
                || made.ValueKind != JsonValueKind.Array) return [];
            var list = new List<ArtifactId>();
            foreach (var e in made.EnumerateArray())
            {
                string? text = e.ValueKind == JsonValueKind.String ? e.GetString() : null;
                if (text is not null && LeafIds.TryParse<ArtifactId>(text, out var id)) list.Add(id);
            }
            return list;
        }
        catch (JsonException) { return []; }
    }

    // ------------------------------------------------------------------ handing over and taking over (G4, G5 A)

    /// <summary>The packet 交出 would make, written nowhere; <c>ReplacesOpen</c> when the run has an open handoff.</summary>
    public Result<HandoffPreview> PreviewHandoff(RunId run, string? to = null) => _s.Locked(() =>
    {
        var packet = Orch.PreviewHandoff(Me, run, to);
        if (!packet.Ok) return Result<HandoffPreview>.Fail(packet.Failure!);
        var handoffs = Orch.ListHandoffs(Me, run);
        if (!handoffs.Ok) return Result<HandoffPreview>.Fail(handoffs.Failure!);
        return Result<HandoffPreview>.Success(new HandoffPreview(packet.Value, handoffs.Value.Any(h => h.State == "open")));
    });

    /// <summary>交出: to <paramref name="to"/>, or to anyone who may take it (null).</summary>
    public Result<HandoffInfo> Handoff(RunId run, string? to = null) => _s.Locked(() => Orch.CreateHandoff(Me, run, to));

    /// <summary>接手, under <paramref name="profile"/> or none: the orchestrator checks everything again.</summary>
    public Result<HandoffInfo> Accept(HandoffId handoff, Guid? profile = null) => _s.Locked(() => Orch.AcceptHandoff(Me, handoff, profile));

    public Result<HandoffInfo> CancelHandoff(HandoffId handoff) => _s.Locked(() => Orch.CancelHandoff(Me, handoff));

    // ------------------------------------------------------------------ the run's commands (G6 A)

    public Result<RunInfo> CancelRun(RunId run) => _s.Locked(() => Orch.Cancel(Me, run));

    /// <summary>The nodes 從這個節點重新開始 takes along: <paramref name="node"/> and every node that depends on it, in
    /// the plan's order (the page lists them before asking).</summary>
    public Result<IReadOnlyList<string>> RestartSet(RunId run, string node) => _s.Locked(() =>
    {
        var plan = Orch.GetPlan(Me, run);
        if (!plan.Ok) return Result<IReadOnlyList<string>>.Fail(plan.Failure!);
        if (plan.Value.Nodes.All(n => n.Id != node)) return Result<IReadOnlyList<string>>.Fail(LeafErrors.WorkflowState, "node");
        var again = new HashSet<string>(StringComparer.Ordinal) { node };
        for (bool grew = true; grew;)
        {
            grew = false;
            foreach (var n in plan.Value.Nodes)
                if (!again.Contains(n.Id) && n.DependsOn.Any(again.Contains)) grew |= again.Add(n.Id);
        }
        return Result<IReadOnlyList<string>>.Success(plan.Value.Nodes.Where(n => again.Contains(n.Id)).Select(n => n.Id).ToList());
    });

    /// <summary>S6.25 (C4 A): the tasks of the project and the projects below it that have not ended (asked before 封存).</summary>
    public Result<int> OpenTasks(ProjectId project) => _s.Locked(() => _s.Tasks.CountOpen(Me, project));

    public Result<RunInfo> Restart(RunId run, string node) => _s.Locked(() => Orch.Restart(Me, run, node));

    /// <summary>繼續: the run's owner submits what can run now.</summary>
    public Result<RunInfo> Advance(RunId run) => _s.Locked(() => Orch.Advance(Me, run));

    // ------------------------------------------------------------------ roles (G7 A)

    public Result<IReadOnlyList<ProfileInfo>> Profiles(ProjectId project) => _s.Locked(() => Orch.ListProfiles(Me, project));

    public Result<ProfileInfo> CreateProfile(ProjectId project, string name, string summary, IReadOnlyList<string> tools) =>
        _s.Locked(() => Orch.CreateProfile(Me, project, name, summary, tools));

    public Result<ProfileInfo> DisableProfile(Guid profile) => _s.Locked(() => Orch.DisableProfile(Me, profile));

    /// <summary>The tools a role can list: the tool catalog, by ID.</summary>
    public IReadOnlyList<ToolManifest> Tools() => _s.Locked(() => Result<IReadOnlyList<ToolManifest>>.Success(_s.Bus.Tools)).Value;
}
