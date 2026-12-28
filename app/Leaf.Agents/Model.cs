using System.Text.Json.Nodes;
using Leaf.Contracts;
using Leaf.Tasks;
using Leaf.Tools;

namespace Leaf.Agents;

/// <summary>What a node's QA checks (H6 A): how many outputs (null: any), which media types (null: any), the size of
/// each, that text is valid UTF-8 (always for text/*), and whether a person must review it even when it passes.</summary>
public sealed record Expectation(int? Outputs = null, IReadOnlyList<string>? MediaTypes = null, long MinBytes = 1,
    long MaxBytes = Expectation.Limit, bool Review = false)
{
    public const long Limit = 64L << 20;
}

/// <summary>One node of a plan (H2 A): a tool and version, its inputs (an existing <c>artifact:&lt;id&gt;</c> or
/// <c>node:&lt;id&gt;:&lt;n&gt;</c>, output n of a node it depends on), its parameters, what it waits for and what its
/// QA checks. A node is data only: nothing in it is ever run as a command or read as a permission.</summary>
public sealed record PlanNode(string Id, string ToolId, string ToolVersion, IReadOnlyList<string> Inputs, JsonObject Parameters,
    IReadOnlyList<string> DependsOn, Expectation Expect);

/// <summary>A checked <c>leaf.plan/1</c> plan: its nodes in the order given, its canonical JSON and that JSON's hash.</summary>
public sealed record WorkflowPlan(IReadOnlyList<PlanNode> Nodes, string Json, string Sha256)
{
    public const string Schema = "leaf.plan/1";
}

/// <summary>A role (H4 A): a name, a summary and the tools it may use. It only narrows what its user's grants allow;
/// what the name or summary says never counts.</summary>
public sealed record ProfileInfo(Guid Id, ProjectId Project, string Name, string Summary, IReadOnlyList<string> Tools, string CreatedBy,
    DateTimeOffset CreatedAt, bool Disabled);

/// <summary>Where a node is: pending (waits for others), ready (can be submitted), running, review (NEEDS_REVIEW),
/// failed, cancelled, done (completed with its QA report as evidence), qa_missing (completed without one) or stale
/// (done, but an input or output changed since).</summary>
public sealed record NodeStatus(string NodeId, string Status, TaskId? Task, TaskState? TaskState, string? SubmittedBy, Guid? Profile,
    HandoffId? Handoff, IReadOnlyList<ArtifactId> Outputs, ArtifactId? Qa, bool? QaPassed);

/// <summary>A run (H3 A). Its state is worked out from its nodes' tasks every time, never stored as someone's word:
/// cancelled, completed, failed, blocked, waiting_review or running. The owner is who submits its nodes now: who started
/// it, or who took over its last accepted handoff.</summary>
public sealed record RunInfo(RunId Id, ProjectId Project, string PlanSha256, string StartedBy, string State, string Owner,
    ActorType OwnerType, Guid? OwnerProfile, IReadOnlyList<NodeStatus> Nodes, DateTimeOffset CreatedAt);

/// <summary>What <see cref="Orchestrator.RunNode"/> did: the bus's step, the QA report and whether it passed, and the
/// task after it.</summary>
public sealed record NodeRun(string NodeId, StepRun? Step, ArtifactId? Qa, bool? QaPassed, TaskInfo? Task, Failure? Failure);

/// <summary>A handoff (H5 A): its packet (S6.1 <c>leaf.handoff/1</c>), its state (open, accepted, blocked, cancelled,
/// superseded) and, once it left open, why and who ended it.</summary>
public sealed record HandoffInfo(HandoffId Id, ProjectId Project, RunId Run, TaskId SourceTask, string From, ActorType FromType, string? To,
    string State, string? Reason, HandoffPacket Packet, string PacketJson, string PacketSha256, DateTimeOffset CreatedAt, string? EndedBy);

/// <summary>Who did what in a run (MVP-C): for each task a node had, who submitted it under which role and handoff,
/// its QA report, and the bus's records of its calls (worker, grants, inputs, outputs).</summary>
public sealed record TraceEntry(string NodeId, TaskId Task, string SubmittedBy, ActorType SubmittedType, Guid? Profile, HandoffId? Handoff,
    bool Replaced, ArtifactId? Qa, bool? QaPassed, IReadOnlyList<ToolCallRecord> Calls);
