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

public sealed partial class TaskStore
{
    /// <summary>A failure inside a write: thrown so the whole transaction is rolled back (nothing half done), turned
    /// back into a <see cref="Failure"/> by <see cref="Write{T}"/>. It never leaves this class.</summary>
    private sealed class Abort(Failure failure) : Exception(failure.ToString())
    {
        public Failure Failure { get; } = failure;
        public Abort(LeafError error, string detail) : this(new Failure(error, detail)) { }
    }

    private sealed record TaskRow(TaskId Id, ProjectId Project, TaskState State, long Revision, string Type, Idempotency Idempotency,
        int Priority, string Resource, string? Exclusive, AttemptId Attempt, int AttemptNumber, int MaxAttempts, string? LeaseOwner,
        string? LeaseToken, string? LeaseUntil, bool NeedsInspection, string? Evidence, string? Error, string RequestedBy);

    private const string Cols = "id, project_id, state, revision, task_type, idempotency, priority, resource_class, exclusivity_key, " +
        "attempt_id, attempt_number, max_attempts, lease_owner, lease_token, lease_until, needs_inspection, evidence_json, error_code, requested_by";

    /// <summary>What ending a lease sets (the one parameter is the error code, or null).</summary>
    private static readonly IReadOnlyList<string> Released =
        ["lease_owner = NULL", "lease_token = NULL", "lease_until = NULL", "heartbeat_at = NULL", "error_code = ?"];

    [GeneratedRegex("^(artifact|source):[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$")]
    private static partial Regex RefPattern();

    private Sqlite Db => _reg.Connection;

    private Result<T> Write<T>(Func<Result<T>> body)
    {
        try { return _reg.Writing(body); }
        catch (Abort a) { return Result<T>.Fail(a.Failure); }
    }

    private Result<T> Read<T>(Func<Result<T>> body)
    {
        try { return _reg.Reading(body); }
        catch (Abort a) { return Result<T>.Fail(a.Failure); }
    }

    // ------------------------------------------------------------------ who may

    private void Need(ActorContext actor, ProjectId project, Permission need, WhenArchived archived = WhenArchived.Refuse)
    {
        var r = _reg.Require(actor, project, need, archived);
        if (!r.Ok) throw new Abort(r.Failure!);
    }

    /// <summary>The task, if the actor has <paramref name="need"/> on its project; one it cannot see is
    /// REGISTRY_NOT_FOUND, like a task that does not exist.</summary>
    private TaskRow Visible(ActorContext actor, TaskId id, Permission need, WhenArchived archived = WhenArchived.Refuse)
    {
        var row = Load(id) ?? throw new Abort(LeafErrors.RegistryNotFound, "task");
        var r = _reg.Require(actor, row.Project, need, archived);
        if (!r.Ok) throw new Abort(r.Failure!.Error == LeafErrors.RegistryAccessDenied || r.Failure.Error == LeafErrors.ProjectArchived ? r.Failure : new Failure(LeafErrors.RegistryNotFound, "task"));
        return row;
    }

    /// <summary>Q5 A: only a service worker runs tasks; an agent or a person never holds a lease.</summary>
    private static void OnlyWorkers(ActorContext? worker)
    {
        if (worker is null || !ActorContext.IsActorId(worker.ActorId)) throw new Abort(LeafErrors.ActorInvalid, "actor");
        if (worker.Type != ActorType.ServiceWorker) throw new Abort(LeafErrors.RegistryAccessDenied, "only_service_workers");
    }

    /// <summary>The task, if <paramref name="lease"/> is its current, unexpired lease held by this worker (and the
    /// worker may still edit the project); otherwise TASK_LEASE_LOST.</summary>
    private TaskRow Holder(ActorContext worker, Lease lease)
    {
        OnlyWorkers(worker);
        if (lease is null || lease.WorkerId != worker.ActorId) throw new Abort(LeafErrors.TaskLeaseLost, "worker");
        var row = Load(lease.Task) ?? throw new Abort(LeafErrors.TaskLeaseLost, "task");
        Need(worker, row.Project, Permission.Edit, WhenArchived.Allow);   // the lease is checked below
        if (row.LeaseToken != lease.Token.ToString("D") || row.LeaseOwner != worker.ActorId || row.NeedsInspection || row.LeaseUntil is null
            || ProjectRegistry.ParseStampOf(row.LeaseUntil) <= _reg.Clock.GetUtcNow())
            throw new Abort(LeafErrors.TaskLeaseLost, "lease");
        return row;
    }

    // ------------------------------------------------------------------ claiming

    private Lease Take(ActorContext worker, TaskRow row, long expectedRevision)
    {
        var token = Guid.NewGuid();
        var now = _reg.Clock.GetUtcNow();
        var until = now + LeaseLength;
        var after = Apply(row, worker, TaskState.Running, expectedRevision, "claimed", "", null,
            ["lease_owner = ?", "lease_token = ?", "lease_until = ?", "heartbeat_at = ?"],
            [worker.ActorId, token.ToString("D"), ProjectRegistry.StampOf(until), ProjectRegistry.StampOf(now)]);
        Db.Execute("INSERT INTO task_attempts (id, task_id, number, worker_id, started_at) VALUES (?, ?, ?, ?, ?)",
            LeafIds.Format(after.Attempt), Id(row.Id), after.AttemptNumber, worker.ActorId, ProjectRegistry.StampOf(now));
        return new Lease(row.Id, after.Attempt, token, worker.ActorId, until);
    }

    /// <summary>Q7 A: why the task cannot start now, or null. A task holding a lease, even an expired one not swept
    /// yet or one waiting for inspection, still counts: its worker might still be running.</summary>
    private string? Busy(TaskRow row)
    {
        int Count(string where, params object?[] args) =>
            Int(Db.Scalar("SELECT count(*) FROM tasks WHERE lease_token IS NOT NULL AND " + where, args));
        if (Count("project_id = ?", Id(row.Project)) >= ProjectConcurrency) return "project";
        if (row.Resource == "gpu" && Count("resource_class = 'gpu'") >= GpuConcurrency) return "gpu";
        if (row.Exclusive is { } key && Count("exclusivity_key = ?", key) > 0) return "exclusivity_key";
        return null;
    }

    // ------------------------------------------------------------------ changing state

    /// <summary>Moves the task with S6.1's <see cref="TaskStates.Move"/> (revision, terminal state, the transition
    /// table, evidence for COMPLETED), writes it with a compare-and-swap on the revision, and records one event and
    /// one outbox row, all in the caller's transaction. <paramref name="set"/> are more "column = ..." clauses, with
    /// <paramref name="args"/> for their parameters.</summary>
    private TaskRow Apply(TaskRow row, ActorContext actor, TaskState to, long expectedRevision, string kind, string detail,
        IReadOnlyList<ArtifactId>? evidence = null, IReadOnlyList<string>? set = null, IReadOnlyList<object?>? args = null)
    {
        var snapshot = new TaskSnapshot(row.Id, row.State, row.Attempt, row.AttemptNumber, row.Revision);
        var moved = TaskStates.Move(snapshot, to, expectedRevision, evidence?.Select(LeafIds.Format).ToList());
        if (!moved.Ok) throw new Abort(moved.Failure!);
        var next = moved.Value;
        var clauses = new List<string> { "state = ?", "revision = ?", "attempt_id = ?", "attempt_number = ?", "updated_at = ?" };
        var values = new List<object?> { StateText(to), next.Revision, LeafIds.Format(next.Attempt), next.AttemptNumber, _reg.NowStamp() };
        if (evidence is not null)
        {
            clauses.Add("evidence_json = ?");
            values.Add(Refs(evidence.Select(LeafIds.Format).ToList()));
        }
        clauses.AddRange(set ?? []);
        values.AddRange(args ?? []);
        values.Add(Id(row.Id));
        values.Add(row.Revision);
        int changed = Db.Execute($"UPDATE tasks SET {string.Join(", ", clauses)} WHERE id = ? AND revision = ?", [.. values]);
        if (changed == 0) throw new Abort(LeafErrors.RevisionConflict, "changed");
        var after = Load(row.Id)!;
        Event(after, actor, row.State, to, kind, detail);
        return after;
    }

    /// <summary>One event and its outbox row (Q8 A). Only IDs, states and codes: no paths, no text from the user, and
    /// never the lease token.</summary>
    private void Event(TaskRow row, ActorContext actor, TaskState? old, TaskState? now, string kind, string detail)
    {
        string at = _reg.NowStamp();
        string? oldText = old is { } o ? StateText(o) : null, newText = now is { } n ? StateText(n) : null;
        Db.Execute("INSERT INTO task_events (task_id, actor_id, old_state, new_state, kind, detail, at) VALUES (?, ?, ?, ?, ?, ?, ?)",
            Id(row.Id), actor.ActorId, oldText, newText, kind, detail, at);
        long seq = long.Parse(Db.Scalar("SELECT last_insert_rowid()")!, CultureInfo.InvariantCulture);
        var payload = new JsonObject
        {
            ["task_id"] = Id(row.Id),
            ["project_id"] = Id(row.Project),
            ["kind"] = kind,
            ["old_state"] = oldText,
            ["new_state"] = newText,
            ["revision"] = row.Revision,
            ["error_code"] = row.Error,
        };
        if (LeafJson.SecretField(payload, "") is { } secret) throw new Abort(LeafErrors.TaskInvalid, secret);
        Db.Execute("INSERT INTO outbox (event_seq, topic, payload, created_at) VALUES (?, ?, ?, ?)", seq, "task." + kind, payload.ToJsonString(), at);
    }

    private void EndAttempt(AttemptId attempt, string outcome, string? code) =>
        Db.Execute("UPDATE task_attempts SET ended_at = ?, outcome = ?, error_code = ? WHERE id = ? AND ended_at IS NULL",
            _reg.NowStamp(), outcome, code, LeafIds.Format(attempt));

    private static string OutcomeOf(TaskState s) => s switch
    {
        TaskState.Completed => "completed",
        TaskState.Cancelled => "cancelled",
        TaskState.NeedsReview => "needs_review",
        _ => "failed",
    };

    private bool AllStepsDone(TaskId id) =>
        Int(Db.Scalar("SELECT count(*) FROM task_steps WHERE task_id = ? AND state <> 'done'", Id(id))) == 0;

    // ------------------------------------------------------------------ evidence (Q5 A)

    /// <summary>Outside any transaction (it reads the blobs): every artifact is visible to the actor, in the task's
    /// project, READY or APPROVED, and its blob's hash is right.</summary>
    private Result<bool> VerifyEvidence(ActorContext actor, ProjectId project, IReadOnlyList<ArtifactId>? evidence)
    {
        if (evidence is null || evidence.Count == 0) return Result<bool>.Fail(LeafErrors.EvidenceRequired, "evidence_refs");
        if (evidence.Count > MaxEvidence || evidence.Distinct().Count() != evidence.Count) return Result<bool>.Fail(LeafErrors.TaskEvidenceInvalid, "list");
        foreach (var id in evidence)
        {
            var v = _art.VerifyArtifactHash(actor, id);
            if (!v.Ok) return Result<bool>.Fail(LeafErrors.TaskEvidenceInvalid, v.Failure!.Code);
            if (v.Value.ProjectId != project) return Result<bool>.Fail(LeafErrors.TaskEvidenceInvalid, "other_project");
            if (v.Value.State is not (ArtifactState.Ready or ArtifactState.Approved)) return Result<bool>.Fail(LeafErrors.TaskEvidenceInvalid, "state");
        }
        return Result<bool>.Success(true);
    }

    /// <summary>Inside the transaction: the evidence is still READY or APPROVED in the same project.</summary>
    private void EvidenceStillGood(ActorContext actor, ProjectId project, IReadOnlyList<ArtifactId> evidence)
    {
        foreach (var id in evidence)
        {
            var a = _art.GetArtifact(actor, id);
            if (!a.Ok || a.Value.ProjectId != project || a.Value.State is not (ArtifactState.Ready or ArtifactState.Approved))
                throw new Abort(LeafErrors.TaskEvidenceInvalid, "changed");
        }
    }

    private void InputVisible(ActorContext actor, ProjectId project, string reference)
    {
        int colon = reference.IndexOf(':');
        string kind = reference[..colon], id = reference[(colon + 1)..];
        if (kind == "source" && LeafIds.TryParse<SourceId>(id, out var c) && _art.GetSource(actor, c) is { Ok: true, Value: { Cancelled: true } cancelled } && cancelled.ProjectId == project)
            throw new Abort(LeafErrors.SourceCancelled, "input_ref");
        bool ok = kind == "artifact"
            ? LeafIds.TryParse<ArtifactId>(id, out var a) && _art.GetArtifact(actor, a) is { Ok: true } ar && ar.Value.ProjectId == project
            : LeafIds.TryParse<SourceId>(id, out var s) && _art.GetSource(actor, s) is { Ok: true } sr && sr.Value.ProjectId == project;
        if (!ok) throw new Abort(LeafErrors.TaskInvalid, "input_ref");
    }

    // ------------------------------------------------------------------ the request

    private static Failure? Check(TaskRequest? r)
    {
        Failure Bad(string field) => new(LeafErrors.TaskInvalid, field);
        if (r is null) return Bad("request");
        if (!ActorContext.IsActorId(r.TaskType)) return Bad("task_type");
        if (r.Steps is null || r.Steps.Count == 0 || r.Steps.Count > MaxSteps) return Bad("steps");
        foreach (var step in r.Steps)
        {
            if (step is null || !ActorContext.IsActorId(step.ToolId)) return Bad("tool_id");
            var refs = step.InputRefs ?? [];
            if (refs.Count > MaxRefs || refs.Distinct().Count() != refs.Count) return Bad("input_refs");
            if (refs.Any(x => x is null || !RefPattern().IsMatch(x))) return Bad("input_ref");
        }
        if (!Enum.IsDefined(r.Idempotency)) return Bad("idempotency");
        if (r.ResourceClass == "network") return new Failure(LeafErrors.TaskResourceUnsupported, "network");
        if (r.ResourceClass is null || !Classes.Contains(r.ResourceClass)) return Bad("resource_class");
        if (r.Priority is < -100 or > 100) return Bad("priority");
        if (r.ExclusivityKey is not null && !IsKey(r.ExclusivityKey)) return Bad("exclusivity_key");
        if (r.IdempotencyKey is not null && !IsKey(r.IdempotencyKey)) return Bad("idempotency_key");
        if (r.MaxAttempts is < 1 or > MaxAttemptsLimit) return Bad("max_attempts");
        if (r.ParametersJson is { } json)
        {
            if (Encoding.UTF8.GetByteCount(json) > MaxParameterBytes) return Bad("parameters_too_large");
            JsonNode? node;
            try { node = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = 16 }); }
            catch (JsonException) { return Bad("parameters"); }
            if (node is not JsonObject) return Bad("parameters");
            if (LeafJson.SecretField(node, "") is not null) return Bad("parameters_secret_field");
        }
        return null;
    }

    private static bool IsKey(string key) => key.Length is >= 1 and <= MaxKey && key == key.Trim() && !key.Any(char.IsControl);

    /// <summary>The SHA-256 of everything the request asks for: the same idempotency key with another request is a
    /// conflict.</summary>
    private static string Fingerprint(TaskRequest r)
    {
        var o = new JsonObject
        {
            ["task_type"] = r.TaskType,
            ["steps"] = new JsonArray([.. r.Steps.Select(s => (JsonNode)new JsonObject
                { ["tool_id"] = s.ToolId, ["input_refs"] = new JsonArray([.. (s.InputRefs ?? []).Select(x => (JsonNode)JsonValue.Create(x)!)]) })]),
            ["idempotency"] = IdemText(r.Idempotency),
            ["resource_class"] = r.ResourceClass,
            ["priority"] = r.Priority,
            ["exclusivity_key"] = r.ExclusivityKey,
            ["max_attempts"] = r.MaxAttempts,
            ["parameters"] = r.ParametersJson,
        };
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(o.ToJsonString())));
    }

    // ------------------------------------------------------------------ rows

    private TaskRow? Load(TaskId id)
    {
        var rows = Db.Query($"SELECT {Cols} FROM tasks WHERE id = ?", Id(id));
        return rows.Count == 0 ? null : ToRow(rows[0]);
    }

    private static TaskRow ToRow(string?[] r)
    {
        LeafIds.TryParse<ProjectId>(r[1], out var project);
        LeafIds.TryParse<AttemptId>(r[9], out var attempt);
        return new TaskRow(ParseTask(r[0]), project, ParseState(r[2]) ?? TaskState.Created, long.Parse(r[3]!, CultureInfo.InvariantCulture), r[4]!,
            ParseIdem(r[5]!), Int(r[6]), r[7]!, r[8], attempt, Int(r[10]), Int(r[11]), r[12], r[13], r[14], r[15] == "1", r[16], r[17], r[18]!);
    }

    private TaskInfo Info(TaskRow row)
    {
        var counts = Db.Query("SELECT count(*), coalesce(sum(state = 'done'), 0) FROM task_steps WHERE task_id = ?", Id(row.Id))[0];
        var evidence = ReadRefs(row.Evidence).Select(t => LeafIds.TryParse<ArtifactId>(t, out var a) ? a : default).ToList();
        return new TaskInfo(row.Id, row.Project, row.State, row.Revision, row.Type, row.Idempotency, row.Resource, row.Priority, row.Exclusive,
            row.Attempt, row.AttemptNumber, row.MaxAttempts, row.LeaseOwner, row.LeaseUntil is null ? null : ProjectRegistry.ParseStampOf(row.LeaseUntil),
            row.NeedsInspection, Int(counts[1]), Int(counts[0]), evidence, row.Error, row.RequestedBy);
    }

    private static string Refs(IReadOnlyList<string> refs) => new JsonArray([.. refs.Select(x => (JsonNode)JsonValue.Create(x)!)]).ToJsonString();

    private static List<string> ReadRefs(string? json) =>
        json is null ? [] : (JsonNode.Parse(json) as JsonArray ?? []).Select(n => n!.GetValue<string>()).ToList();

    private static string Id<T>(T id) where T : struct, ILeafId<T> => LeafIds.Format(id);

    private static TaskId ParseTask(string? text) => LeafIds.TryParse<TaskId>(text, out var id) ? id : default;

    private static int Int(string? text) => int.Parse(text ?? "0", CultureInfo.InvariantCulture);

    internal static string StateText(TaskState s) => TaskStates.Name(s).ToLowerInvariant();

    private static TaskState? ParseState(string? text) =>
        text is not null && TaskStates.TryParse(text.ToUpperInvariant(), out var s) ? s : null;

    private static string IdemText(Idempotency i) => i switch
    {
        Idempotency.Safe => "safe",
        Idempotency.CheckFirst => "check_first",
        _ => "never_retry",
    };

    private static Idempotency ParseIdem(string text) => text switch
    {
        "safe" => Idempotency.Safe,
        "check_first" => Idempotency.CheckFirst,
        _ => Idempotency.NeverRetry,
    };
}
