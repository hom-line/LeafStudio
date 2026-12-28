using Leaf.Contracts;

namespace Leaf.Tasks;

/// <summary>One step of a task: the tool that does it and what it reads (artifact or source IDs). Progress is the
/// number of steps done out of all steps (V5.5 section 5.1: no made-up percentages).</summary>
public sealed record StepRequest(string ToolId, IReadOnlyList<string>? InputRefs = null);

/// <summary>What <see cref="TaskStore.CreateTask"/> records.
/// <list type="bullet">
/// <item><see cref="Idempotency"/> is the tool's (S6.1 <see cref="Contracts.Idempotency"/>): it decides what happens
/// when the worker is lost (Q6 A).</item>
/// <item><see cref="ResourceClass"/> is cpu, gpu or io; network is refused (no network feature, CLAUDE.md 1.5).</item>
/// <item><see cref="ExclusivityKey"/>: tasks with the same key never run at the same time (for example
/// <c>source:&lt;id&gt;:v2</c>).</item>
/// <item>The same <see cref="IdempotencyKey"/> in the same project gives the first task back.</item>
/// <item><see cref="ParametersJson"/>: a JSON object of at most 4 KiB, 16 levels, no password-like field names.</item>
/// </list></summary>
public sealed record TaskRequest(string TaskType, IReadOnlyList<StepRequest> Steps, Idempotency Idempotency,
    string ResourceClass = "cpu", int Priority = 0, string? ExclusivityKey = null, string? IdempotencyKey = null,
    int MaxAttempts = 3, string? ParametersJson = null);

public sealed record TaskInfo(TaskId Id, ProjectId ProjectId, TaskState State, long Revision, string TaskType,
    Idempotency Idempotency, string ResourceClass, int Priority, string? ExclusivityKey, AttemptId Attempt, int AttemptNumber,
    int MaxAttempts, string? LeaseOwner, DateTimeOffset? LeaseUntil, bool NeedsInspection, int ProgressDone, int ProgressTotal,
    IReadOnlyList<ArtifactId> Evidence, string? ErrorCode, string RequestedBy);

public sealed record StepInfo(StepId Id, int Sequence, string ToolId, bool Done, IReadOnlyList<string> InputRefs,
    IReadOnlyList<ArtifactId> Outputs);

/// <summary>One try of a task. <see cref="Outcome"/> is null while it runs, then completed, failed, cancelled,
/// needs_review, worker_lost or inspected.</summary>
public sealed record AttemptInfo(AttemptId Id, int Number, string WorkerId, DateTimeOffset StartedAt, DateTimeOffset? EndedAt,
    string? Outcome, string? ErrorCode);

public sealed record TaskEvent(long Seq, string ActorId, TaskState? OldState, TaskState? NewState, string Kind, string Detail,
    DateTimeOffset At);

/// <summary>What a worker holds while it runs a task (Q4 A). Only the current <see cref="Token"/> may heartbeat, move
/// the task, finish a step or save a checkpoint. The token is never written to an event or the outbox.</summary>
public sealed record Lease(TaskId Task, AttemptId Attempt, Guid Token, string WorkerId, DateTimeOffset Until);

/// <summary>What a heartbeat answers: the new end of the lease, and whether someone asked to cancel.</summary>
public sealed record HeartbeatInfo(DateTimeOffset Until, bool CancelRequested);

public enum ReviewDecision { Approve, Reject }

/// <summary>What a person decides about a task whose worker was lost (Q6 A): it failed (it can then be retried), it
/// is cancelled (the person checked it stopped), or it completed (the person checked the result: evidence needed).</summary>
public enum InspectionDecision { Failed, Cancelled, Completed }

/// <summary>What <see cref="TaskStore.Sweep"/> found and did. IDs only.</summary>
public sealed record SweepReport(
    IReadOnlyList<TaskId> Retried,
    IReadOnlyList<TaskId> Failed,
    IReadOnlyList<TaskId> Cancelled,
    IReadOnlyList<TaskId> NeedsInspection)
{
    /// <summary>True when this run changed something (a second run right after should change nothing).</summary>
    public bool Changed => Retried.Count + Failed.Count + Cancelled.Count + NeedsInspection.Count > 0;
}

public sealed record OutboxEntry(long Id, long EventSeq, string Topic, string Payload, DateTimeOffset CreatedAt);
