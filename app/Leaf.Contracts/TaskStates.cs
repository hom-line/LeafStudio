namespace Leaf.Contracts;

/// <summary>S6.1 X7 A (ADR-0004): the 14 task states of V5.4 section 8.1 (QUEUED / READY is one state, READY).
/// Failed, cancelled, completed and needs-review are different states and never stand for each other.</summary>
public enum TaskState
{
    Created, Ready, Running, Verifying, Completed,
    WaitingPermission, WaitingResource, Blocked, Paused, NeedsReview,
    Failed, CancelRequested, Cancelled, Superseded,
}

/// <summary>One task's state as a pure value: the state, the current attempt, and the revision a writer must expect
/// (V5.4 section 8.2: lease / CAS; a stale revision is REVISION_CONFLICT).</summary>
public sealed record TaskSnapshot(TaskId Id, TaskState State, AttemptId Attempt, int AttemptNumber, long Revision)
{
    public static TaskSnapshot New(TaskId id) => new(id, TaskState.Created, LeafIds.New<AttemptId>(), 1, 0);
}

/// <summary>What the state table allows (V5.5 section 5.1, plus the additions ADR-0004 writes down). Pure: it changes
/// nothing anywhere, it only answers. F4 (Task Core) is the first place that will use it.</summary>
public static class TaskStates
{
    private static readonly Dictionary<TaskState, TaskState[]> Allowed = new()
    {
        [TaskState.Created] = [TaskState.Ready, TaskState.WaitingPermission, TaskState.WaitingResource, TaskState.Blocked, TaskState.Cancelled],
        [TaskState.Ready] = [TaskState.Running, TaskState.WaitingPermission, TaskState.WaitingResource, TaskState.Blocked, TaskState.Cancelled],
        [TaskState.WaitingPermission] = [TaskState.Ready, TaskState.Cancelled, TaskState.Superseded],
        [TaskState.WaitingResource] = [TaskState.Ready, TaskState.Cancelled, TaskState.Superseded],
        [TaskState.Blocked] = [TaskState.Ready, TaskState.Cancelled, TaskState.Superseded],
        [TaskState.Running] = [TaskState.Verifying, TaskState.Paused, TaskState.CancelRequested, TaskState.Failed, TaskState.NeedsReview],
        [TaskState.Paused] = [TaskState.Running, TaskState.CancelRequested, TaskState.Superseded],
        [TaskState.Verifying] = [TaskState.NeedsReview, TaskState.Failed, TaskState.Completed],
        [TaskState.NeedsReview] = [TaskState.Verifying, TaskState.Failed, TaskState.Cancelled, TaskState.Superseded],
        [TaskState.CancelRequested] = [TaskState.Cancelled, TaskState.Failed],
        [TaskState.Failed] = [TaskState.Ready, TaskState.Superseded],
        [TaskState.Completed] = [],
        [TaskState.Cancelled] = [],
        [TaskState.Superseded] = [],
    };

    /// <summary>The states nothing leaves: completed, cancelled, superseded. Failed is not one: it can be retried.</summary>
    public static bool IsTerminal(TaskState state) => Allowed.TryGetValue(state, out var next) && next.Length == 0;

    public static bool CanMove(TaskState from, TaskState to) => Allowed.TryGetValue(from, out var next) && next.Contains(to);

    public static IReadOnlyList<TaskState> Next(TaskState from) => Allowed.TryGetValue(from, out var next) ? next : [];

    /// <summary>UPPER_SNAKE name used in JSON and logs, e.g. WAITING_PERMISSION.</summary>
    public static string Name(TaskState state) => string.Concat(state.ToString().Select((c, i) =>
        i > 0 && char.IsUpper(c) ? "_" + c : char.ToUpperInvariant(c).ToString()));

    public static bool TryParse(string? name, out TaskState state)
    {
        foreach (var s in Enum.GetValues<TaskState>())
            if (Name(s) == name) { state = s; return true; }
        state = default;
        return false;
    }

    /// <summary>The snapshot after moving to <paramref name="to"/>, or a failure:
    /// <list type="bullet">
    /// <item>REVISION_CONFLICT when <paramref name="expectedRevision"/> is not the snapshot's revision;</item>
    /// <item>STATE_TERMINAL from a terminal state, TRANSITION_NOT_ALLOWED for any other move not in the table;</item>
    /// <item>EVIDENCE_REQUIRED for COMPLETED without at least one evidence reference (V5.5 AGENT-03: a model saying
    /// "done" is not enough).</item>
    /// </list>
    /// FAILED to READY is a retry: a new attempt ID and attempt number; the old attempt is not changed (it stays in the
    /// caller's history).</summary>
    public static Result<TaskSnapshot> Move(TaskSnapshot task, TaskState to, long expectedRevision,
        IReadOnlyCollection<string>? evidenceRefs = null)
    {
        if (task.Revision != expectedRevision)
            return Result<TaskSnapshot>.Fail(LeafErrors.RevisionConflict, $"expected {expectedRevision}, is {task.Revision}");
        if (IsTerminal(task.State))
            return Result<TaskSnapshot>.Fail(LeafErrors.StateTerminal, Name(task.State));
        if (!CanMove(task.State, to))
            return Result<TaskSnapshot>.Fail(LeafErrors.TransitionNotAllowed, Name(task.State) + "->" + Name(to));
        if (to == TaskState.Completed && (evidenceRefs is null || evidenceRefs.Count == 0 || evidenceRefs.Any(string.IsNullOrWhiteSpace)))
            return Result<TaskSnapshot>.Fail(LeafErrors.EvidenceRequired, "evidence_refs");
        var next = task with { State = to, Revision = task.Revision + 1 };
        if (task.State == TaskState.Failed && to == TaskState.Ready)
            next = next with { Attempt = LeafIds.New<AttemptId>(), AttemptNumber = task.AttemptNumber + 1 };
        return Result<TaskSnapshot>.Success(next);
    }
}
