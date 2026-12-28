using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Leaf.Artifacts;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Tasks;

/// <summary>S6.4 (V5.5 section 5, F4): tasks in the project registry's database (schema version 3).
/// <list type="bullet">
/// <item>Every change of state goes through S6.1's <see cref="TaskStates.Move"/> and is written in one transaction with
/// one event and one outbox row (ADR-0011, ADR-0013).</item>
/// <item>A service worker claims a READY task with a compare-and-swap on its revision and gets a lease; only the
/// current lease token may heartbeat, finish a step, save a checkpoint or move the task (ADR-0012).</item>
/// <item>COMPLETED needs evidence: published artifacts of the same project whose hash is checked again (AGENT-03).</item>
/// <item>A lost worker (lease expired) is handled by <see cref="Sweep"/>: pure work is tried again, anything with an
/// outside effect is only marked <c>needs_inspection</c> for a person (Q3, Q6 A).</item>
/// </list>
/// It writes no files. Bad input and database failures come back as a <see cref="Failure"/>. Not for use from two
/// threads at once (one registry connection); two stores on the same file (two processes) are safe.</summary>
public sealed partial class TaskStore
{
    public static readonly TimeSpan DefaultLease = TimeSpan.FromSeconds(30);
    public const int MaxSteps = 64;
    public const int MaxRefs = 32;
    public const int MaxEvidence = 32;
    public const int MaxParameterBytes = 4096;
    public const int MaxAttemptsLimit = 10;
    private const int MaxKey = 128;

    private static readonly string[] Classes = ["cpu", "gpu", "io"];

    private readonly ProjectRegistry _reg;
    private readonly ArtifactStore _art;

    /// <summary>How long a claim or heartbeat holds the task (Q4 A: 30 seconds).</summary>
    public TimeSpan LeaseLength { get; set; } = DefaultLease;

    /// <summary>At most this many tasks of one project hold a lease at once (Q7 A: 2).</summary>
    public int ProjectConcurrency { get; set; } = 2;

    /// <summary>At most this many gpu tasks hold a lease at once (Q7 A: 1).</summary>
    public int GpuConcurrency { get; set; } = 1;

    private TaskStore(ProjectRegistry registry, ArtifactStore artifacts)
    {
        _reg = registry;
        _art = artifacts;
    }

    /// <summary>The task store on <paramref name="registry"/>; <paramref name="artifacts"/> must be the artifact store
    /// on the same registry (outputs, checkpoints and evidence are its artifacts).</summary>
    public static Result<TaskStore> Create(ProjectRegistry registry, ArtifactStore artifacts) =>
        registry is null || artifacts is null
            ? Result<TaskStore>.Fail(LeafErrors.TaskInvalid, "store")
            : Result<TaskStore>.Success(new TaskStore(registry, artifacts));

    // ------------------------------------------------------------------ creating and reading

    /// <summary>Edit. Records a CREATED task with its steps (Q5 A). The same idempotency key in the same project gives
    /// the first task back; the same key for a different request is IDEMPOTENCY_CONFLICT (Q6 A).</summary>
    public Result<TaskInfo> CreateTask(ActorContext actor, ProjectId project, TaskRequest request)
    {
        if (Check(request) is { } bad) return Result<TaskInfo>.Fail(bad);
        string fingerprint = Fingerprint(request);
        return Write(() =>
        {
            Need(actor, project, Permission.Edit);
            if (request.IdempotencyKey is { } key)
            {
                var earlier = Db.Query("SELECT id, request_sha256 FROM tasks WHERE project_id = ? AND idempotency_key = ?", Id(project), key);
                if (earlier.Count > 0)
                {
                    if (earlier[0][1] != fingerprint) throw new Abort(LeafErrors.IdempotencyConflict, "idempotency_key");
                    return Result<TaskInfo>.Success(Info(Load(ParseTask(earlier[0][0]))!));
                }
            }
            foreach (var step in request.Steps)
                foreach (string r in step.InputRefs ?? [])
                    InputVisible(actor, project, r);
            var id = LeafIds.New<TaskId>();
            var snapshot = TaskSnapshot.New(id);
            string now = _reg.NowStamp();
            Db.Execute("INSERT INTO tasks (id, project_id, state, revision, task_type, idempotency, idempotency_key, request_sha256, priority, " +
                       "resource_class, exclusivity_key, parameters_json, requested_by, attempt_id, attempt_number, max_attempts, created_at, updated_at) " +
                       "VALUES (?, ?, ?, 0, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, 1, ?, ?, ?)",
                Id(id), Id(project), StateText(TaskState.Created), request.TaskType, IdemText(request.Idempotency), request.IdempotencyKey,
                fingerprint, request.Priority, request.ResourceClass, request.ExclusivityKey, request.ParametersJson, actor.ActorId,
                LeafIds.Format(snapshot.Attempt), request.MaxAttempts, now, now);
            for (int i = 0; i < request.Steps.Count; i++)
                Db.Execute("INSERT INTO task_steps (id, task_id, sequence, tool_id, state, input_refs) VALUES (?, ?, ?, ?, 'pending', ?)",
                    LeafIds.Format(LeafIds.New<StepId>()), Id(id), i, request.Steps[i].ToolId, Refs(request.Steps[i].InputRefs ?? []));
            var row = Load(id)!;
            Event(row, actor, null, TaskState.Created, "created", "");
            return Result<TaskInfo>.Success(Info(row));
        });
    }

    /// <summary>Edit. CREATED, WAITING_* or BLOCKED to READY: workers may claim it now.</summary>
    public Result<TaskInfo> MakeReady(ActorContext actor, TaskId id, long expectedRevision) => Write(() =>
    {
        var row = Visible(actor, id, Permission.Edit);
        return Result<TaskInfo>.Success(Info(Apply(row, actor, TaskState.Ready, expectedRevision, "moved", "")));
    });

    public Result<TaskInfo> GetTask(ActorContext actor, TaskId id) =>
        Read(() => Result<TaskInfo>.Success(Info(Visible(actor, id, Permission.Read))));

    /// <summary>Read. The project's tasks, oldest first.</summary>
    public Result<IReadOnlyList<TaskInfo>> ListTasks(ActorContext actor, ProjectId project) => Read(() =>
    {
        Need(actor, project, Permission.Read);
        var rows = Db.Query($"SELECT {Cols} FROM tasks WHERE project_id = ? ORDER BY created_at, id", Id(project)).Select(ToRow);
        return Result<IReadOnlyList<TaskInfo>>.Success(rows.Select(Info).ToList());
    });

    public Result<IReadOnlyList<StepInfo>> GetSteps(ActorContext actor, TaskId id) => Read(() =>
    {
        Visible(actor, id, Permission.Read);
        var steps = Db.Query("SELECT id, sequence, tool_id, state, input_refs, output_refs FROM task_steps WHERE task_id = ? ORDER BY sequence", Id(id))
            .Select(r =>
            {
                LeafIds.TryParse<StepId>(r[0], out var step);
                return new StepInfo(step, Int(r[1]), r[2]!, r[3] == "done", ReadRefs(r[4]),
                    ReadRefs(r[5]).Select(t => LeafIds.TryParse<ArtifactId>(t, out var a) ? a : default).ToList());
            }).ToList();
        return Result<IReadOnlyList<StepInfo>>.Success(steps);
    });

    public Result<IReadOnlyList<AttemptInfo>> GetAttempts(ActorContext actor, TaskId id) => Read(() =>
    {
        Visible(actor, id, Permission.Read);
        var attempts = Db.Query("SELECT id, number, worker_id, started_at, ended_at, outcome, error_code FROM task_attempts WHERE task_id = ? ORDER BY number", Id(id))
            .Select(r =>
            {
                LeafIds.TryParse<AttemptId>(r[0], out var a);
                return new AttemptInfo(a, Int(r[1]), r[2]!, ProjectRegistry.ParseStampOf(r[3]!),
                    r[4] is null ? null : ProjectRegistry.ParseStampOf(r[4]!), r[5], r[6]);
            }).ToList();
        return Result<IReadOnlyList<AttemptInfo>>.Success(attempts);
    });

    /// <summary>Read. The task's events, oldest first (TASK-01: the journal and the task always agree).</summary>
    public Result<IReadOnlyList<TaskEvent>> GetTaskEvents(ActorContext actor, TaskId id) => Read(() =>
    {
        Visible(actor, id, Permission.Read);
        var events = Db.Query("SELECT seq, actor_id, old_state, new_state, kind, detail, at FROM task_events WHERE task_id = ? ORDER BY seq", Id(id))
            .Select(r => new TaskEvent(long.Parse(r[0]!, CultureInfo.InvariantCulture), r[1]!, ParseState(r[2]), ParseState(r[3]), r[4]!, r[5]!,
                ProjectRegistry.ParseStampOf(r[6]!))).ToList();
        return Result<IReadOnlyList<TaskEvent>>.Success(events);
    });

    /// <summary>Edit. CREATED, READY, WAITING_*, BLOCKED or NEEDS_REVIEW: CANCELLED at once (no worker holds it).
    /// RUNNING or PAUSED: CANCEL_REQUESTED; the worker hears it on its next heartbeat and stops at a safe point
    /// (V5.5 section 5.1: CANCELLED only once the work has really stopped).</summary>
    public Result<TaskInfo> RequestCancel(ActorContext actor, TaskId id) => Write(() =>
    {
        var row = Visible(actor, id, Permission.Edit, WhenArchived.Allow);
        var to = row.State is TaskState.Running or TaskState.Paused ? TaskState.CancelRequested : TaskState.Cancelled;
        return Result<TaskInfo>.Success(Info(Apply(row, actor, to, row.Revision, "moved", "cancel")));
    });

    /// <summary>Read. S6.25 (C4 A): how many tasks of the project and the projects below it have not ended.</summary>
    public Result<int> CountOpen(ActorContext actor, ProjectId project) => Read(() =>
    {
        Need(actor, project, Permission.Read);
        return Result<int>.Success(Int(Db.Scalar(
            "WITH RECURSIVE down(id) AS (SELECT ? UNION SELECT p.id FROM projects p JOIN down ON p.parent_project_id = down.id) " +
            "SELECT count(*) FROM tasks WHERE project_id IN (SELECT id FROM down) AND state NOT IN ('completed', 'failed', 'cancelled', 'superseded')", Id(project))));
    });

    // ------------------------------------------------------------------ workers (Q4, Q5, Q7 A)

    /// <summary>A service worker with Edit on the task's project takes a READY task: one transaction, compare-and-swap
    /// on <paramref name="expectedRevision"/>. Of two workers asking at once, one gets the lease and the other
    /// REVISION_CONFLICT (TASK-02). The project, gpu and exclusivity limits apply (TASK_RESOURCE_BUSY).</summary>
    public Result<Lease> Claim(ActorContext worker, TaskId id, long expectedRevision) => Write(() =>
    {
        OnlyWorkers(worker);
        var row = Visible(worker, id, Permission.Edit);
        if (row.State == TaskState.Ready && row.Revision == expectedRevision && Busy(row) is { } busy)
            throw new Abort(LeafErrors.TaskResourceBusy, busy);
        return Result<Lease>.Success(Take(worker, row, expectedRevision));
    });

    /// <summary>The next READY task this service worker may take, among <paramref name="resourceClasses"/> (network is
    /// never given): highest priority first, then oldest; projects the worker cannot edit and tasks over a limit are
    /// passed over. None: a success with null.</summary>
    public Result<Lease?> ClaimNext(ActorContext worker, IReadOnlyList<string> resourceClasses) => Write(() =>
    {
        OnlyWorkers(worker);
        var classes = (resourceClasses ?? []).Where(Classes.Contains).Distinct().ToList();
        if (classes.Count == 0) return Result<Lease?>.Success(null);
        string marks = string.Join(", ", classes.Select(_ => "?"));
        var ready = Db.Query($"SELECT {Cols} FROM tasks WHERE state = ? AND needs_inspection = 0 AND resource_class IN ({marks}) " +
                             "ORDER BY priority DESC, created_at, id", [StateText(TaskState.Ready), .. classes]).Select(ToRow).ToList();
        foreach (var row in ready)
        {
            if (!_reg.Require(worker, row.Project, Permission.Edit).Ok || Busy(row) is not null) continue;
            return Result<Lease?>.Success(Take(worker, row, row.Revision));
        }
        return Result<Lease?>.Success(null);
    });

    /// <summary>The lease holder extends its lease and hears whether a cancel was asked for.</summary>
    public Result<HeartbeatInfo> Heartbeat(ActorContext worker, Lease lease) => Write(() =>
    {
        var row = Holder(worker, lease);
        var now = _reg.Clock.GetUtcNow();
        var until = now + LeaseLength;
        Db.Execute("UPDATE tasks SET lease_until = ?, heartbeat_at = ? WHERE id = ?", ProjectRegistry.StampOf(until), ProjectRegistry.StampOf(now), Id(row.Id));
        return Result<HeartbeatInfo>.Success(new HeartbeatInfo(until, row.State == TaskState.CancelRequested));
    });

    /// <summary>The lease holder finishes the next step (steps are done in order). Outputs are artifacts of the same
    /// project (any state but failed).</summary>
    public Result<TaskInfo> CompleteStep(ActorContext worker, Lease lease, int sequence, IReadOnlyList<ArtifactId>? outputs = null) => Write(() =>
    {
        var row = Holder(worker, lease);
        if (row.State != TaskState.Running) throw new Abort(LeafErrors.TaskStepInvalid, "not_running");
        var outs = outputs ?? [];
        if (outs.Count > MaxRefs || outs.Distinct().Count() != outs.Count) throw new Abort(LeafErrors.TaskInvalid, "outputs");
        foreach (var o in outs)
        {
            var a = _art.GetArtifact(worker, o);
            if (!a.Ok || a.Value.ProjectId != row.Project || a.Value.State == ArtifactState.Failed) throw new Abort(LeafErrors.TaskInvalid, "output");
        }
        int changed = Db.Execute("UPDATE task_steps SET state = 'done', output_refs = ? WHERE task_id = ? AND sequence = ? AND state = 'pending' " +
                                 "AND sequence = (SELECT current_step FROM tasks WHERE id = ?)",
            Refs(outs.Select(LeafIds.Format).ToList()), Id(row.Id), sequence, Id(row.Id));
        if (changed == 0) throw new Abort(LeafErrors.TaskStepInvalid, "sequence");
        Db.Execute("UPDATE tasks SET current_step = current_step + 1, revision = revision + 1, updated_at = ? WHERE id = ?", _reg.NowStamp(), Id(row.Id));
        var after = Load(row.Id)!;
        Event(after, worker, row.State, row.State, "step_done", sequence.ToString(CultureInfo.InvariantCulture));
        return Result<TaskInfo>.Success(Info(after));
    });

    /// <summary>The lease holder records a checkpoint: a published artifact of the same project, so cleaning staging
    /// never removes it (V5.5 section 5.5).</summary>
    public Result<TaskInfo> SaveCheckpoint(ActorContext worker, Lease lease, ArtifactId checkpoint) => Write(() =>
    {
        var row = Holder(worker, lease);
        var a = _art.GetArtifact(worker, checkpoint);
        if (!a.Ok || a.Value.ProjectId != row.Project || a.Value.State is ArtifactState.Staged or ArtifactState.Failed)
            throw new Abort(LeafErrors.TaskInvalid, "checkpoint");
        Db.Execute("INSERT INTO task_checkpoints (id, task_id, attempt_id, artifact_id, at) VALUES (?, ?, ?, ?, ?)",
            Guid.CreateVersion7().ToString("D"), Id(row.Id), LeafIds.Format(row.Attempt), LeafIds.Format(checkpoint), _reg.NowStamp());
        Event(row, worker, row.State, row.State, "checkpoint", LeafIds.Format(checkpoint));
        return Result<TaskInfo>.Success(Info(row));
    });

    /// <summary>The lease holder moves its task: RUNNING to VERIFYING (every step done), PAUSED, FAILED (with
    /// <paramref name="error"/>) or NEEDS_REVIEW; PAUSED back to RUNNING; VERIFYING to COMPLETED (with
    /// <paramref name="evidence"/>, checked again: Q5 A), NEEDS_REVIEW or FAILED; CANCEL_REQUESTED to CANCELLED or
    /// FAILED. Leaving RUNNING for FAILED, NEEDS_REVIEW or an end state ends the attempt and the lease.</summary>
    public Result<TaskInfo> Move(ActorContext worker, Lease lease, TaskState to, IReadOnlyList<ArtifactId>? evidence = null, LeafError? error = null)
    {
        if (to is not (TaskState.Verifying or TaskState.Paused or TaskState.Running or TaskState.Failed or TaskState.NeedsReview
            or TaskState.Completed or TaskState.Cancelled))
            return Result<TaskInfo>.Fail(LeafErrors.TransitionNotAllowed, StateText(to));
        // The transition table first: a move it does not allow is refused before the evidence or the steps are looked at.
        var held = Read(() => Result<TaskInfo>.Success(Info(Holder(worker, lease))));
        if (!held.Ok) return held;
        if (!TaskStates.CanMove(held.Value.State, to)) return Result<TaskInfo>.Fail(LeafErrors.TransitionNotAllowed, StateText(held.Value.State) + "->" + StateText(to));
        if (to == TaskState.Failed && error is null) return Result<TaskInfo>.Fail(LeafErrors.TaskInvalid, "error_code");
        if (to == TaskState.Completed)
        {
            var checkedOk = VerifyEvidence(worker, held.Value.ProjectId, evidence);
            if (!checkedOk.Ok) return Result<TaskInfo>.Fail(checkedOk.Failure!);
        }
        return Write(() =>
        {
            var row = Holder(worker, lease);
            if (!TaskStates.CanMove(row.State, to)) throw new Abort(LeafErrors.TransitionNotAllowed, StateText(row.State) + "->" + StateText(to));
            if (to is TaskState.Verifying or TaskState.Completed && !AllStepsDone(row.Id)) throw new Abort(LeafErrors.TaskStepInvalid, "steps_left");
            if (to == TaskState.Completed) EvidenceStillGood(worker, row.Project, evidence!);
            bool ends = to is TaskState.Failed or TaskState.NeedsReview or TaskState.Completed or TaskState.Cancelled;
            var after = Apply(row, worker, to, row.Revision, "moved", error?.Code ?? "", to == TaskState.Completed ? evidence : null,
                ends ? Released : [], ends ? [error?.Code] : []);
            if (ends) EndAttempt(row.Attempt, OutcomeOf(to), error?.Code);
            return Result<TaskInfo>.Success(Info(after));
        });
    }

    // ------------------------------------------------------------------ people (Q5, Q6 A)

    /// <summary>Only a person (actor type user) with Edit. NEEDS_REVIEW: approve with evidence (checked like COMPLETED)
    /// goes through VERIFYING to COMPLETED; reject goes to FAILED. Each decision is an approvals row.</summary>
    public Result<TaskInfo> Review(ActorContext user, TaskId id, ReviewDecision decision, IReadOnlyList<ArtifactId>? evidence = null)
    {
        if (user is null || user.Type != ActorType.User) return Result<TaskInfo>.Fail(LeafErrors.RegistryAccessDenied, "only_users");
        if (!Enum.IsDefined(decision)) return Result<TaskInfo>.Fail(LeafErrors.TaskInvalid, "decision");
        if (decision == ReviewDecision.Approve)
        {
            var seen = GetTask(user, id);
            if (!seen.Ok) return seen;
            var ok = VerifyEvidence(user, seen.Value.ProjectId, evidence);
            if (!ok.Ok) return Result<TaskInfo>.Fail(ok.Failure!);
        }
        return Write(() =>
        {
            var row = Visible(user, id, Permission.Edit);
            if (row.State != TaskState.NeedsReview) throw new Abort(LeafErrors.TransitionNotAllowed, StateText(row.State));
            string now = _reg.NowStamp();
            TaskRow after;
            if (decision == ReviewDecision.Approve)
            {
                EvidenceStillGood(user, row.Project, evidence!);
                foreach (var a in evidence!)
                    Db.Execute("INSERT INTO approvals (id, task_id, artifact_id, reviewer, decision, at) VALUES (?, ?, ?, ?, 'approve', ?)",
                        Guid.CreateVersion7().ToString("D"), Id(id), LeafIds.Format(a), user.ActorId, now);
                var verifying = Apply(row, user, TaskState.Verifying, row.Revision, "reviewed", "approve");
                after = Apply(verifying, user, TaskState.Completed, verifying.Revision, "reviewed", "approve", evidence);
            }
            else
            {
                Db.Execute("INSERT INTO approvals (id, task_id, artifact_id, reviewer, decision, at) VALUES (?, ?, NULL, ?, 'reject', ?)",
                    Guid.CreateVersion7().ToString("D"), Id(id), user.ActorId, now);
                after = Apply(row, user, TaskState.Failed, row.Revision, "reviewed", "reject");
            }
            return Result<TaskInfo>.Success(Info(after));
        });
    }

    /// <summary>Edit. FAILED to READY with a new attempt; the old attempt and its error code stay (V5.5 section 5.1).
    /// A never-retry task only by a person; never past its maximum attempts (TASK_RETRY_NOT_ALLOWED). Steps already
    /// done stay done: the next attempt does only what is left.</summary>
    public Result<TaskInfo> Retry(ActorContext actor, TaskId id) => Write(() =>
    {
        var row = Visible(actor, id, Permission.Edit);
        if (row.State != TaskState.Failed) throw new Abort(LeafErrors.TransitionNotAllowed, StateText(row.State));
        if (row.Idempotency == Idempotency.NeverRetry && actor.Type != ActorType.User) throw new Abort(LeafErrors.TaskRetryNotAllowed, "never_retry");
        if (row.AttemptNumber >= row.MaxAttempts) throw new Abort(LeafErrors.TaskRetryNotAllowed, "attempts_used");
        return Result<TaskInfo>.Success(Info(Apply(row, actor, TaskState.Ready, row.Revision, "moved", "retry", null, ["error_code = NULL"], [])));
    });

    /// <summary>Only a person with Edit, for a task marked needs_inspection (Q6 A): failed (then it can be retried),
    /// cancelled (they checked it stopped), or completed (they checked the result: evidence as for COMPLETED). Ends the
    /// attempt and the lease and clears the mark.</summary>
    public Result<TaskInfo> ResolveInspection(ActorContext user, TaskId id, InspectionDecision decision, IReadOnlyList<ArtifactId>? evidence = null)
    {
        if (user is null || user.Type != ActorType.User) return Result<TaskInfo>.Fail(LeafErrors.RegistryAccessDenied, "only_users");
        if (!Enum.IsDefined(decision)) return Result<TaskInfo>.Fail(LeafErrors.TaskInvalid, "decision");
        if (decision == InspectionDecision.Completed)
        {
            var seen = GetTask(user, id);
            if (!seen.Ok) return seen;
            var ok = VerifyEvidence(user, seen.Value.ProjectId, evidence);
            if (!ok.Ok) return Result<TaskInfo>.Fail(ok.Failure!);
        }
        return Write(() =>
        {
            var row = Visible(user, id, Permission.Edit, decision == InspectionDecision.Cancelled ? WhenArchived.Allow : WhenArchived.Refuse);
            if (!row.NeedsInspection) throw new Abort(LeafErrors.TransitionNotAllowed, "needs_inspection");
            TaskState[] path = (decision, row.State) switch
            {
                (InspectionDecision.Failed, TaskState.Running or TaskState.Verifying or TaskState.CancelRequested) => [TaskState.Failed],
                (InspectionDecision.Failed, TaskState.Paused) => [TaskState.CancelRequested, TaskState.Failed],
                (InspectionDecision.Cancelled, TaskState.CancelRequested) => [TaskState.Cancelled],
                (InspectionDecision.Cancelled, TaskState.Running or TaskState.Paused) => [TaskState.CancelRequested, TaskState.Cancelled],
                (InspectionDecision.Completed, TaskState.Running) => [TaskState.Verifying, TaskState.Completed],
                (InspectionDecision.Completed, TaskState.Verifying) => [TaskState.Completed],
                _ => throw new Abort(LeafErrors.TransitionNotAllowed, StateText(row.State)),
            };
            if (decision == InspectionDecision.Completed) EvidenceStillGood(user, row.Project, evidence!);
            string? code = decision == InspectionDecision.Failed ? LeafErrors.WorkerLost.Code : null;
            var now = row;
            for (int i = 0; i < path.Length; i++)
            {
                bool last = i == path.Length - 1;
                now = Apply(now, user, path[i], now.Revision, "inspected", decision.ToString().ToLowerInvariant(),
                    path[i] == TaskState.Completed ? evidence : null,
                    last ? [.. Released, "needs_inspection = 0"] : [], last ? [code] : []);
            }
            EndAttempt(row.Attempt, "inspected", code);
            return Result<TaskInfo>.Success(Info(now));
        });
    }

    // ------------------------------------------------------------------ lost workers (Q3, Q6 A)

    /// <summary>Finds every task whose lease ran out. Pure work (safe): RUNNING or VERIFYING to FAILED
    /// (WORKER_LOST) and, with attempts left, READY again with a new attempt; CANCEL_REQUESTED to CANCELLED.
    /// Anything else (check-first, never-retry, or paused): only marked needs_inspection, never run again by itself.
    /// The owner of every workspace sweeps everything; a service worker only the projects it may edit. A second run
    /// right after changes nothing.</summary>
    public Result<SweepReport> Sweep(ActorContext actor) => Write(() =>
    {
        bool all = _reg.OwnsEveryWorkspace(actor);
        if (!all && actor?.Type != ActorType.ServiceWorker) throw new Abort(LeafErrors.RegistryAccessDenied, "sweep");
        List<TaskId> retried = [], failed = [], cancelled = [], inspect = [];
        var expired = Db.Query($"SELECT {Cols} FROM tasks WHERE lease_token IS NOT NULL AND needs_inspection = 0 AND lease_until < ? ORDER BY created_at, id",
            _reg.NowStamp()).Select(ToRow).ToList();
        foreach (var row in expired)
        {
            if (!all && !_reg.Require(actor!, row.Project, Permission.Edit, WhenArchived.Allow).Ok) continue;
            if (row.Idempotency == Idempotency.Safe && row.State is TaskState.Running or TaskState.Verifying)
            {
                var lost = Apply(row, actor!, TaskState.Failed, row.Revision, "worker_lost", "", null, Released, [LeafErrors.WorkerLost.Code]);
                EndAttempt(row.Attempt, "worker_lost", LeafErrors.WorkerLost.Code);
                if (lost.AttemptNumber < lost.MaxAttempts)
                {
                    Apply(lost, actor!, TaskState.Ready, lost.Revision, "moved", "retry", null, ["error_code = NULL"], []);
                    retried.Add(row.Id);
                }
                else failed.Add(row.Id);
            }
            else if (row.Idempotency == Idempotency.Safe && row.State == TaskState.CancelRequested)
            {
                Apply(row, actor!, TaskState.Cancelled, row.Revision, "worker_lost", "", null, Released, [null]);
                EndAttempt(row.Attempt, "worker_lost", LeafErrors.WorkerLost.Code);
                cancelled.Add(row.Id);
            }
            else
            {
                Db.Execute("UPDATE tasks SET needs_inspection = 1, revision = revision + 1, updated_at = ? WHERE id = ?", _reg.NowStamp(), Id(row.Id));
                var marked = Load(row.Id)!;
                Event(marked, actor!, row.State, row.State, "needs_inspection", LeafErrors.WorkerLost.Code);
                inspect.Add(row.Id);
            }
        }
        return Result<SweepReport>.Success(new SweepReport(retried, failed, cancelled, inspect));
    });

    // ------------------------------------------------------------------ outbox (Q8 A)

    /// <summary>The owner of every workspace: outbox rows not yet delivered, oldest first.</summary>
    public Result<IReadOnlyList<OutboxEntry>> ReadOutbox(ActorContext actor, int max = 100) => Read(() =>
    {
        if (!_reg.OwnsEveryWorkspace(actor)) throw new Abort(LeafErrors.RegistryAccessDenied, "outbox");
        var rows = Db.Query("SELECT id, event_seq, topic, payload, created_at FROM outbox WHERE delivered_at IS NULL ORDER BY id LIMIT ?",
                Math.Clamp(max, 1, 1000))
            .Select(r => new OutboxEntry(long.Parse(r[0]!, CultureInfo.InvariantCulture), long.Parse(r[1]!, CultureInfo.InvariantCulture), r[2]!, r[3]!,
                ProjectRegistry.ParseStampOf(r[4]!))).ToList();
        return Result<IReadOnlyList<OutboxEntry>>.Success(rows);
    });

    /// <summary>The owner of every workspace marks one row delivered (once; only delivered_at ever changes).</summary>
    public Result<bool> MarkDelivered(ActorContext actor, long outboxId) => Write(() =>
    {
        if (!_reg.OwnsEveryWorkspace(actor)) throw new Abort(LeafErrors.RegistryAccessDenied, "outbox");
        int changed = Db.Execute("UPDATE outbox SET delivered_at = ? WHERE id = ? AND delivered_at IS NULL", _reg.NowStamp(), outboxId);
        if (changed == 0) throw new Abort(LeafErrors.RegistryNotFound, "outbox");
        return Result<bool>.Success(true);
    });
}
