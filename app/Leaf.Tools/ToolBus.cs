using System.Diagnostics;
using System.Text.Json.Nodes;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Search;
using Leaf.Tasks;

namespace Leaf.Tools;

/// <summary>S6.7 (V5.5 section 8, F7): the safety boundary between a task and the tools that do its steps. Every call
/// is decided by the five steps (<see cref="Decide"/>), recorded whether it was allowed or not, and run only under the
/// task's lease, with the tool's time limit, checked inputs and checked outputs. One instance uses the registry's
/// connection: not for use from two threads at once (the adapter runs on its own thread and touches no database).</summary>
public sealed partial class ToolBus
{
    public static readonly TimeSpan ApprovalLife = TimeSpan.FromMinutes(10);
    public const long MaxInputBytes = 256L << 20;
    public const int MaxNote = 2000;
    private static readonly TimeSpan Beat = TimeSpan.FromSeconds(1);

    private readonly ProjectRegistry _reg;
    private readonly ArtifactStore _art;
    private readonly TaskStore _tasks;
    private readonly NoteStore _notes;
    private readonly SearchIndex _search;
    private readonly ToolCatalog _catalog;
    private readonly string _work;

    private ToolBus(ProjectRegistry reg, ArtifactStore art, TaskStore tasks, NoteStore notes, SearchIndex search, ToolCatalog catalog, string work)
    {
        _reg = reg;
        _art = art;
        _tasks = tasks;
        _notes = notes;
        _search = search;
        _catalog = catalog;
        _work = work;
    }

    /// <summary>Freezes <paramref name="catalog"/> (P2 A). <paramref name="workRoot"/> is a full local path where each
    /// run gets a folder of its own, removed afterwards; it is created if missing.</summary>
    public static Result<ToolBus> Create(ProjectRegistry registry, ArtifactStore artifacts, TaskStore tasks, NoteStore notes,
        SearchIndex search, ToolCatalog catalog, string workRoot)
    {
        if (registry is null || artifacts is null || tasks is null || notes is null || search is null || catalog is null)
            return Result<ToolBus>.Fail(LeafErrors.ToolInvalid, "stores");
        if (string.IsNullOrWhiteSpace(workRoot) || !Path.IsPathFullyQualified(workRoot) || workRoot.StartsWith(@"\\", StringComparison.Ordinal))
            return Result<ToolBus>.Fail(LeafErrors.ToolInvalid, "work_root");
        try { Directory.CreateDirectory(workRoot); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result<ToolBus>.Fail(LeafErrors.ToolInvalid, "work_root"); }
        catalog.Freeze();
        return Result<ToolBus>.Success(new ToolBus(registry, artifacts, tasks, notes, search, catalog, workRoot));
    }

    public IReadOnlyList<ToolManifest> Tools => _catalog.Manifests;

    // ------------------------------------------------------------------ checking and approving (P3, P4 A)

    /// <summary>Only decides, never runs; the decision is recorded (outcome checked or denied). A call that needs an
    /// approval is allowed only while an unused one exists (it is not used up by checking).</summary>
    public Result<ToolDecision> Check(ActorContext actor, ToolCall call)
    {
        if (call is null) return Result<ToolDecision>.Fail(LeafErrors.ToolInputInvalid, "call");
        var m = _catalog.Find(call.ToolId)?.Manifest;
        var v = Decide(actor, m, call, needApproval: true);
        var id = Guid.CreateVersion7();
        var rec = _reg.Writing(() =>
        {
            Insert(id, call, m, actor, null, null, null, v, v.Denied is null ? "checked" : "denied");
            return Result<bool>.Success(true);
        });
        if (!rec.Ok) return Result<ToolDecision>.Fail(rec.Failure!);
        return Result<ToolDecision>.Success(new ToolDecision(id, v.Denied is null, v.Denied, v.Grants, v.Approval));
    }

    /// <summary>A person (actor type user) with Edit says yes to one call of a tool that changes or deletes things.
    /// The approval is bound to the call's hash, used by one run, and expires after <see cref="ApprovalLife"/>. A
    /// shell or sending tool can never be approved; an agent's or worker's yes does not exist.</summary>
    public Result<ApprovalInfo> Approve(ActorContext user, ToolCall call)
    {
        if (call is null) return Result<ApprovalInfo>.Fail(LeafErrors.ToolInputInvalid, "call");
        if (user is null || user.Type != ActorType.User) return Result<ApprovalInfo>.Fail(LeafErrors.ToolPermissionDenied, "only_users");
        var m = _catalog.Find(call.ToolId)?.Manifest;
        var v = Decide(user, m, call, needApproval: false);
        if (v.Denied is not null) return Result<ApprovalInfo>.Fail(v.Denied);
        if (!m!.Descriptor.Permissions.Any(p => p is ToolPermission.Modify or ToolPermission.Delete))
            return Result<ApprovalInfo>.Fail(LeafErrors.ToolInvalid, "no_approval_needed");
        var id = Guid.CreateVersion7();
        var now = _reg.Clock.GetUtcNow();
        var until = now + ApprovalLife;
        return _reg.Writing(() =>
        {
            Db.Execute("INSERT INTO tool_approvals (id, project_id, tool_id, tool_version, call_sha, approved_by, created_at, expires_at) VALUES (?, ?, ?, ?, ?, ?, ?, ?)",
                id.ToString("D"), LeafIds.Format(call.Project), m.ToolId, m.Version, v.CallSha, user.ActorId,
                ProjectRegistry.StampOf(now), ProjectRegistry.StampOf(until));
            return Result<ApprovalInfo>.Success(new ApprovalInfo(id, call.Project, m.ToolId, m.Version, v.CallSha, user.ActorId, until, null));
        });
    }

    // ------------------------------------------------------------------ submitting (D2)

    /// <summary>Checks every step with the submitter's permissions (approvals are looked for when the step runs),
    /// creates the S6.4 task (its idempotency is the strictest of its tools'; every tool must use the task's resource
    /// class) and records who submitted it and each step's parameters. A denied step is recorded and nothing is made.</summary>
    public Result<TaskInfo> Submit(ActorContext actor, ProjectId project, ToolTaskRequest request)
    {
        if (request is null || request.Steps is null || request.Steps.Count == 0 || request.Steps.Any(s => s is null))
            return Result<TaskInfo>.Fail(LeafErrors.TaskInvalid, "steps");
        var manifests = new List<ToolManifest>();
        var steps = new JsonArray();
        foreach (var s in request.Steps)
        {
            var call = new ToolCall(project, s.ToolId, s.ToolVersion, s.Inputs, s.ParametersJson);
            var m = _catalog.Find(s.ToolId)?.Manifest;
            var v = Decide(actor, m, call, needApproval: false);
            if (v.Denied is not null)
            {
                _reg.Writing(() => { Insert(Guid.CreateVersion7(), call, m, actor, null, null, null, v, "denied"); return Result<bool>.Success(true); });
                return Result<TaskInfo>.Fail(v.Denied);
            }
            if (m!.Descriptor.ResourceClass != request.ResourceClass) return Result<TaskInfo>.Fail(LeafErrors.TaskInvalid, "resource_class");
            manifests.Add(m);
            steps.Add(new JsonObject { ["tool_id"] = m.ToolId, ["tool_version"] = m.Version, ["parameters"] = v.Parameters.DeepClone() });
        }
        var idem = manifests.Max(m => m.Descriptor.Idempotency);
        var task = _tasks.CreateTask(actor, project, new TaskRequest(request.TaskType,
            [.. request.Steps.Select(s => new StepRequest(s.ToolId, s.Inputs))], idem, request.ResourceClass, request.Priority,
            request.ExclusivityKey, request.IdempotencyKey, request.MaxAttempts));
        if (!task.Ok) return task;
        var owned = _reg.Writing(() =>
        {
            string t = LeafIds.Format(task.Value.Id);
            var row = Db.Query("SELECT actor_id, actor_type FROM tool_task_owners WHERE task_id = ?", t);
            if (row.Count > 0)
                return row[0][0] == actor.ActorId && row[0][1] == TypeText(actor.Type)
                    ? Result<bool>.Success(true) : Result<bool>.Fail(LeafErrors.IdempotencyConflict, "task");
            if (task.Value.RequestedBy != actor.ActorId || task.Value.Revision != 0) return Result<bool>.Fail(LeafErrors.IdempotencyConflict, "task");
            Db.Execute("INSERT INTO tool_task_owners (task_id, actor_id, actor_type, steps_json, created_at) VALUES (?, ?, ?, ?, ?)",
                t, actor.ActorId, TypeText(actor.Type), steps.ToJsonString(), _reg.NowStamp());
            return Result<bool>.Success(true);
        });
        return owned.Ok ? task : Result<TaskInfo>.Fail(owned.Failure!);
    }

    // ------------------------------------------------------------------ running (P6, P7 A)

    /// <summary>The worker holding <paramref name="lease"/> runs step <paramref name="sequence"/> of a task submitted
    /// through the bus. The five steps are worked out for the submitter and for the worker, before the run and again
    /// after it; a refusal fails the task (D1) and nothing the tool made is kept. A cancel asked for while it runs, the
    /// tool's time limit and <paramref name="cancel"/> stop it. Outputs are checked against the tool's output schema,
    /// stored as artifacts derived from the inputs and given to the step; a Safe, cacheable tool reuses a valid cached
    /// result instead of running.</summary>
    public Result<StepRun> RunStep(ActorContext worker, Lease lease, int sequence, CancellationToken cancel = default)
    {
        if (worker is null || worker.Type != ActorType.ServiceWorker) return Result<StepRun>.Fail(LeafErrors.ToolPermissionDenied, "only_workers");
        if (lease is null) return Result<StepRun>.Fail(LeafErrors.TaskLeaseLost, "lease");
        var task = _tasks.GetTask(worker, lease.Task);
        if (!task.Ok) return Result<StepRun>.Fail(task.Failure!);
        var stepList = _tasks.GetSteps(worker, lease.Task);
        if (!stepList.Ok) return Result<StepRun>.Fail(stepList.Failure!);
        var step = stepList.Value.FirstOrDefault(s => s.Sequence == sequence);
        if (step is null || step.Done || stepList.Value.Any(s => s.Sequence < sequence && !s.Done))
            return Result<StepRun>.Fail(LeafErrors.TaskStepInvalid, "sequence");
        var beat = _tasks.Heartbeat(worker, lease);
        if (!beat.Ok) return Result<StepRun>.Fail(beat.Failure!);

        var owner = Owner(lease.Task, sequence);
        var call = new ToolCall(task.Value.ProjectId, step.ToolId, owner?.Version ?? "0", step.InputRefs, owner?.ParametersJson);
        var entry = _catalog.Find(step.ToolId);
        var m = entry?.Manifest;
        if (owner is null || owner.ToolId != step.ToolId)
        {
            var v0 = new Verdict(new Failure(LeafErrors.ToolPermissionDenied, "not_submitted"), [], null, [], new Dictionary<string, NoteInfo>(), new JsonObject(), "", new Dictionary<Guid, string>(), new Dictionary<Guid, string>());
            return Refused(worker, lease, call, m, worker, task.Value, sequence, v0);
        }
        var creator = new ActorContext(owner.ActorId, owner.ActorType);
        if (beat.Value.CancelRequested) return Cancelled(worker, lease, call, m, creator, sequence, null);

        var v = Decide(creator, m, call, needApproval: true, running: true);
        if (v.Denied is null)
        {
            var w = Decide(worker, m, call, needApproval: false, running: true);
            if (w.Denied is not null) v = w with { Grants = [.. v.Grants, .. w.Grants] };
            else v = v with { Grants = [.. v.Grants, .. w.Grants] };
        }
        if (v.Denied is not null) return Refused(worker, lease, call, m, creator, task.Value, sequence, v);

        var id = Guid.CreateVersion7();
        var started = _reg.Writing(() =>
        {
            if (v.Approval is { } a && Db.Execute("UPDATE tool_approvals SET used_at = ?, used_by_call = ? WHERE id = ? AND used_at IS NULL",
                    _reg.NowStamp(), id.ToString("D"), a.ToString("D")) != 1)
                return Result<bool>.Fail(LeafErrors.ToolApprovalRequired, "approval_used");
            Insert(id, call, m, creator, worker, lease.Task, sequence, v, null);
            return Result<bool>.Success(true);
        });
        if (!started.Ok) return Refused(worker, lease, call, m, creator, task.Value, sequence, v with { Denied = started.Failure });

        // The inputs, read through the store and hashed again (P7 A).
        var inputs = new List<ToolInputArtifact>();
        long total = 0;
        foreach (var a in v.Inputs)
        {
            var verified = _art.VerifyArtifactHash(worker, a.Id);
            if (!verified.Ok) return Failed(worker, lease, id, verified.Failure!, null, null, null);
            if (verified.Value.Sha256 != a.Sha256) return Failed(worker, lease, id, new Failure(LeafErrors.HashMismatch, "input"), null, null, null);
            total += a.Length;
            if (total > MaxInputBytes) return Failed(worker, lease, id, new Failure(LeafErrors.ToolInputInvalid, "inputs_too_large"), null, null, null);
            var open = _art.OpenRead(worker, a.Id);
            if (!open.Ok) return Failed(worker, lease, id, open.Failure!, null, null, null);
            using var s = open.Value;
            using var mem = new MemoryStream();
            s.CopyTo(mem);
            var bytes = mem.ToArray();
            if (Policy256(bytes) != a.Sha256) return Failed(worker, lease, id, new Failure(LeafErrors.HashMismatch, "input"), null, null, null);
            inputs.Add(new ToolInputArtifact(a, bytes));
        }

        // The cache (S6.6): the same inputs, tool version, parameters and scope give the result made before.
        CacheKeyParts? parts = null;
        string? key = null;
        if (m!.Data.Cacheable)
        {
            parts = CacheParts(m, v, task.Value.ProjectId);
            var k = CacheKey.Compute(parts);
            if (k.Ok)
            {
                key = k.Value;
                var hit = _search.GetCache(worker, key);
                if (hit.Ok && hit.Value.TargetKind == SearchKind.Artifact)
                {
                    var target = ArtifactId.FromGuid(hit.Value.TargetId);
                    var done = _tasks.CompleteStep(worker, lease, sequence, [target]);
                    if (done.Ok)
                    {
                        Finish(id, "cached", key, Outputs([target], []), null, null, null, null);
                        return Result<StepRun>.Success(new StepRun(id, "cached", [target], done.Value, null));
                    }
                }
            }
        }

        string folder = Path.Combine(_work, id.ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            var timeout = TimeSpan.FromSeconds(m.Descriptor.TimeoutSeconds);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            var run = new ToolRun(inputs, v.Notes, (JsonObject)v.Parameters.DeepClone(), folder, stop.Token, timeout, v.LinkTitles, v.AudioLabels);
            var adapter = entry!.Value.Adapter;
            var work = Task.Run(() => adapter.Run(run));
            var clock = Stopwatch.StartNew();
            var lastBeat = Stopwatch.StartNew();
            string? stopped = null;
            while (!work.IsCompleted)
            {
                try { work.Wait(TimeSpan.FromMilliseconds(100)); } catch (AggregateException) { }
                if (work.IsCompleted) break;
                if (cancel.IsCancellationRequested) { stopped = "cancelled"; break; }
                if (clock.Elapsed >= timeout) { stopped = "timed_out"; break; }
                if (lastBeat.Elapsed >= Beat)
                {
                    lastBeat.Restart();
                    var hb = _tasks.Heartbeat(worker, lease);
                    if (!hb.Ok) { stopped = "lease_lost"; break; }
                    if (hb.Value.CancelRequested) { stopped = "cancel_requested"; break; }
                }
            }
            // The caller's token wins even when the tool, seeing it, returned at once: nothing it made is kept.
            if (stopped is null && cancel.IsCancellationRequested) stopped = "cancelled";
            if (stopped is not null)
            {
                stop.Cancel();
                string? logRef1 = KeepLog(worker, task.Value.ProjectId, id, m, run.LogText);
                return stopped switch
                {
                    "timed_out" => Failed(worker, lease, id, new Failure(LeafErrors.ToolTimeout, Int(m.Descriptor.TimeoutSeconds) + "s"), null, null, logRef1, "timed_out"),
                    "cancel_requested" => Cancelled(worker, lease, call, m, creator, sequence, id, logRef1),
                    "lease_lost" => Failed(worker, lease, id, new Failure(LeafErrors.TaskLeaseLost, "lease"), null, null, logRef1, "failed", moveTask: false),
                    _ => Failed(worker, lease, id, new Failure(LeafErrors.ToolFailed, "cancelled"), null, null, logRef1, "cancelled"),
                };
            }
            ToolOutcome outcome;
            if (work.IsFaulted || work.Result is null)
            {
                string kind = work.Exception?.InnerException?.GetType().Name ?? "no_outcome";
                string? logRef2 = KeepLog(worker, task.Value.ProjectId, id, m, run.LogText + "exception: " + kind + "\n");
                return Failed(worker, lease, id, new Failure(LeafErrors.ToolFailed, "exception:" + kind), null, null, logRef2);
            }
            outcome = work.Result;
            string? logRef = KeepLog(worker, task.Value.ProjectId, id, m, run.LogText);
            if (outcome.Failure is { } f) return Failed(worker, lease, id, f, outcome.ExitCode, outcome.ReproSteps, logRef);

            // Step 5 again: a grant revoked while the tool ran stops it here; nothing it made is kept.
            var again = Decide(creator, m, call, needApproval: false, running: true);
            if (again.Denied is null) again = Decide(worker, m, call, needApproval: false, running: true);
            if (again.Denied is not null) return Failed(worker, lease, id, again.Denied, null, null, logRef);

            var outs = outcome.Outputs ?? [];
            if (OutputProblem(m, outs) is { } bad) return Failed(worker, lease, id, new Failure(LeafErrors.ToolOutputInvalid, bad), null, null, logRef);
            var exports = run.Exports.ToList();
            foreach (var e in exports)
                if (Db1("SELECT count(*) FROM project_roots WHERE id = ? AND project_id = ? AND linked = 1", LeafIds.Format(e.Root), LeafIds.Format(task.Value.ProjectId)) != "1")
                    return Failed(worker, lease, id, new Failure(LeafErrors.ToolPermissionDenied, "export_root"), null, null, logRef);

            var made = new List<ArtifactId>();
            var links = v.Inputs.Select(a => new ProvenanceLink(Relation.DerivedFrom, null, a.Id)).ToList();
            foreach (var o in outs)
            {
                var staged = _art.Stage(worker, task.Value.ProjectId, new StageRequest(o.FileName, o.MediaType, new MemoryStream(o.Content, false),
                    IdempotencyKey: "tool:" + id.ToString("N") + ":" + Int(made.Count), Provenance: links));
                if (!staged.Ok) return Failed(worker, lease, id, new Failure(LeafErrors.ToolOutputInvalid, staged.Failure!.Code.ToLowerInvariant()), null, null, logRef);
                var final = _art.Finalize(worker, staged.Value.Id, m.Output.ReviewRequired);
                if (!final.Ok) return Failed(worker, lease, id, final.Failure!, null, null, logRef);
                made.Add(final.Value.Id);
            }
            var exported = new List<ExportInfo>();
            foreach (var e in exports)
            {
                var x = _art.ExportCopy(worker, e.Artifact, e.Root, e.Subfolder, e.FileName);
                if (!x.Ok) return Failed(worker, lease, id, x.Failure!, null, null, logRef, outputs: Outputs(made, exported));
                exported.Add(x.Value);
            }
            var completed = _tasks.CompleteStep(worker, lease, sequence, made);
            if (!completed.Ok) return Failed(worker, lease, id, completed.Failure!, null, null, logRef, outputs: Outputs(made, exported), moveTask: false);
            if (parts is not null && key is not null && made.Count == 1)
            {
                var deps = new CacheDependencies(LineageSources(worker, v.Inputs), [.. v.Notes.Values.Select(n => (n.Id, n.Revision))],
                    [.. v.Grants.Select(g => GrantId.FromGuid(Guid.Parse(g)))]);
                if (!_search.RegisterCache(worker, task.Value.ProjectId, parts, SearchKind.Artifact, made[0].Value, deps).Ok) key = null;
            }
            else key = null;
            Finish(id, "succeeded", key, Outputs(made, exported), null, null, null, logRef);
            return Result<StepRun>.Success(new StepRun(id, "succeeded", made, completed.Value, null));
        }
        finally
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static string Policy256(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));

    private static string? OutputProblem(ToolManifest m, IReadOnlyList<ToolOutput> outs)
    {
        if (outs.Count > m.Output.MaxOutputs) return "count";
        foreach (var o in outs)
        {
            if (o is null || o.Content is null) return "missing";
            if (!m.Output.MediaTypes.Contains(o.MediaType)) return "media_type";
            if (o.Content.LongLength > m.Output.MaxBytes) return "too_large";
            if (!Names.IsFileName(o.FileName)) return "file_name";
        }
        return null;
    }

    private CacheKeyParts CacheParts(ToolManifest m, Verdict v, ProjectId project)
    {
        var items = v.Inputs.Select(a => "artifact:" + LeafIds.Format(a.Id) + "@" + Int(a.Version) + ":" + a.Sha256)
            .Concat(v.Notes.OrderBy(n => n.Key, StringComparer.Ordinal).Select(n => "note:" + n.Key + ":" + LeafIds.Format(n.Value.Id) + "@" + Int(n.Value.Revision)))
            // S6.15 (K7 A): an export shows the titles of the notes it links to, so a renamed one is another key
            .Concat(v.LinkTitles.OrderBy(l => l.Key).Select(l => "link:" + l.Key.ToString("D") + ":" + Sha(l.Value)[..16]))
            // S6.19 (A8 A): an export names the audio files too, so another name or length is another key
            .Concat(v.AudioLabels.OrderBy(l => l.Key).Select(l => "audio:" + l.Key.ToString("D") + ":" + Sha(l.Value)[..16]))
            .ToList();
        string revision = Sha(string.Join("\n", items))[..32];
        return new CacheKeyParts(Sha("inputs\n" + string.Join("\n", items)), revision, m.ToolId, m.Version,
            "project:" + LeafIds.Format(project) + ";grants:" + string.Join(",", v.Grants.Order(StringComparer.Ordinal)),
            ParametersJson: v.Parameters.ToJsonString());
    }

    private IReadOnlyList<SourceId> LineageSources(ActorContext worker, IReadOnlyList<ArtifactInfo> inputs)
    {
        var found = new List<SourceId>();
        foreach (var a in inputs)
        {
            var lineage = _art.GetArtifactLineage(worker, a.Id);
            if (!lineage.Ok) continue;
            foreach (var e in lineage.Value)
                if (e.Source is { } s && e.Source.ProjectId == a.ProjectId && !found.Contains(s.Id)) found.Add(s.Id);
        }
        return found;
    }

    // ------------------------------------------------------------------ the record (P8 A)

    private sealed record OwnerStep(string ActorId, ActorType ActorType, string ToolId, string Version, string ParametersJson);

    private OwnerStep? Owner(TaskId task, int sequence)
    {
        var rows = _reg.Reading(() => Result<List<string?[]>>.Success(Db.Query(
            "SELECT actor_id, actor_type, steps_json FROM tool_task_owners WHERE task_id = ?", LeafIds.Format(task))));
        if (!rows.Ok || rows.Value.Count == 0) return null;
        var r = rows.Value[0];
        if (JsonNode.Parse(r[2]!) is not JsonArray steps || sequence < 0 || sequence >= steps.Count || steps[sequence] is not JsonObject s) return null;
        return new OwnerStep(r[0]!, ParseType(r[1]), (string)s["tool_id"]!, (string)s["tool_version"]!, s["parameters"]!.ToJsonString());
    }

    private void Insert(Guid id, ToolCall call, ToolManifest? m, ActorContext actor, ActorContext? worker, TaskId? task, int? step,
        Verdict v, string? outcome)
    {
        string now = _reg.NowStamp();
        var inputs = new JsonArray([.. (call.Inputs ?? []).Take(100).Select(r =>
        {
            var a = v.Inputs.FirstOrDefault(x => "artifact:" + LeafIds.Format(x.Id) == r);
            return (JsonNode)new JsonObject { ["ref"] = Clip(r, 80), ["version"] = a?.Version, ["sha256"] = a?.Sha256 };
        })]);
        foreach (var (name, note) in v.Notes)
            inputs.Add(new JsonObject { ["ref"] = "note:" + LeafIds.Format(note.Id), ["parameter"] = name, ["revision"] = note.Revision });
        string? paramsSha = call.ParametersJson is null ? null : Sha(call.ParametersJson);
        Db.Execute("INSERT INTO tool_calls (id, project_id, task_id, step_seq, tool_id, tool_version, actor_id, actor_type, worker_id, operations, decision, " +
                   "deny_code, deny_detail, grants_json, approval_id, inputs_json, params_sha, started_at, finished_at, outcome) " +
                   "VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
            id.ToString("D"), LeafIds.Format(call.Project), task is { } t ? LeafIds.Format(t) : null, step,
            Clip(call.ToolId ?? "", 64), Clip(call.ToolVersion ?? "", 32), Clip(actor?.ActorId ?? "", 64), TypeText(actor?.Type ?? ActorType.Guest),
            worker?.ActorId, string.Join(",", (m?.Descriptor.Permissions ?? []).Select(OpText)),
            v.Denied is null ? "allowed" : "denied", v.Denied?.Code, v.Denied is null ? null : Clip(v.Denied.Detail, 200),
            new JsonArray([.. v.Grants.Select(g => (JsonNode?)JsonValue.Create(g))]).ToJsonString(), v.Approval?.ToString("D"),
            inputs.ToJsonString(), paramsSha, now, outcome is null ? null : now, outcome);
    }

    private void Finish(Guid id, string outcome, string? cacheKey, string? outputs, Failure? failure, int? exitCode, string? repro, string? logRef,
        Idempotency idem = Idempotency.Safe)
    {
        _reg.Writing(() =>
        {
            Db.Execute("UPDATE tool_calls SET finished_at = ?, outcome = ?, cache_key = ?, outputs_json = ?, error_code = ?, error_category = ?, " +
                       "exit_code = ?, log_ref = ?, repro_steps = ?, retryability = ? WHERE id = ? AND finished_at IS NULL",
                _reg.NowStamp(), outcome, cacheKey, outputs, failure?.Code, failure is null ? null : CategoryText(failure.Error.Category),
                exitCode, logRef, repro is null ? null : Clip(Scrub.Text(repro), MaxNote),
                failure is null ? null : idem == Idempotency.NeverRetry ? "person_decides" : failure.Error.Retryable ? "retryable" : "not_retryable",
                id.ToString("D"));
            return Result<bool>.Success(true);
        });
    }

    private Result<StepRun> Failed(ActorContext worker, Lease lease, Guid id, Failure failure, int? exitCode, string? repro, string? logRef,
        string outcome = "failed", string? outputs = null, bool moveTask = true)
    {
        var idem = Idempotency.Safe;
        var t = _tasks.GetTask(worker, lease.Task);
        if (t.Ok) idem = t.Value.Idempotency;
        Finish(id, outcome, null, outputs, failure, exitCode, repro, logRef, idem);
        TaskInfo? after = t.Ok ? t.Value : null;
        if (moveTask)
        {
            var moved = _tasks.Move(worker, lease, TaskState.Failed, error: failure.Error);
            if (moved.Ok) after = moved.Value;
        }
        return Result<StepRun>.Success(new StepRun(id, outcome, [], after, failure));
    }

    private Result<StepRun> Refused(ActorContext worker, Lease lease, ToolCall call, ToolManifest? m, ActorContext creator, TaskInfo task, int sequence, Verdict v)
    {
        var id = Guid.CreateVersion7();
        _reg.Writing(() => { Insert(id, call, m, creator, worker, lease.Task, sequence, v, "denied"); return Result<bool>.Success(true); });
        var moved = _tasks.Move(worker, lease, TaskState.Failed, error: v.Denied!.Error);
        return Result<StepRun>.Success(new StepRun(id, "denied", [], moved.Ok ? moved.Value : task, v.Denied));
    }

    private Result<StepRun> Cancelled(ActorContext worker, Lease lease, ToolCall call, ToolManifest? m, ActorContext creator, int sequence, Guid? running,
        string? logRef = null)
    {
        var id = running ?? Guid.CreateVersion7();
        if (running is null)
        {
            var v = new Verdict(null, [], null, [], new Dictionary<string, NoteInfo>(), new JsonObject(), "", new Dictionary<Guid, string>(), new Dictionary<Guid, string>());
            _reg.Writing(() => { Insert(id, call, m, creator, worker, lease.Task, sequence, v, "cancelled"); return Result<bool>.Success(true); });
        }
        else Finish(id, "cancelled", null, null, null, null, null, logRef);
        var moved = _tasks.Move(worker, lease, TaskState.Cancelled);
        return Result<StepRun>.Success(new StepRun(id, "cancelled", [], moved.Ok ? moved.Value : null, null));
    }

    /// <summary>The tool's log, scrubbed (SEC-04), as a text artifact of the project: its ID is the record's log_ref.</summary>
    private string? KeepLog(ActorContext worker, ProjectId project, Guid id, ToolManifest m, string log)
    {
        if (!m.Data.KeepsLog || log.Length == 0) return null;
        var bytes = System.Text.Encoding.UTF8.GetBytes(Scrub.Text(log));
        var staged = _art.Stage(worker, project, new StageRequest("tool-log-" + id.ToString("N") + ".txt", "text/plain", new MemoryStream(bytes, false),
            IdempotencyKey: "tool-log:" + id.ToString("N")));
        if (!staged.Ok) return null;
        var final = _art.Finalize(worker, staged.Value.Id, false);
        return final.Ok ? LeafIds.Format(final.Value.Id) : null;
    }

    private static string Outputs(IReadOnlyList<ArtifactId> made, IReadOnlyList<ExportInfo> exported) => new JsonObject
    {
        ["artifacts"] = new JsonArray([.. made.Select(a => (JsonNode?)JsonValue.Create(LeafIds.Format(a)))]),
        ["exports"] = new JsonArray([.. exported.Select(e => (JsonNode)new JsonObject
        {
            ["artifact"] = LeafIds.Format(e.Artifact), ["root"] = LeafIds.Format(e.Root), ["relative_path"] = e.RelativePath, ["sha256"] = e.Sha256,
        })]),
    }.ToJsonString();

    // ------------------------------------------------------------------ reading the record

    private const string CallCols = "id, project_id, task_id, step_seq, tool_id, tool_version, actor_id, actor_type, worker_id, operations, decision, " +
        "deny_code, deny_detail, grants_json, approval_id, inputs_json, params_sha, cache_key, started_at, finished_at, outcome, outputs_json, " +
        "error_code, error_category, exit_code, log_ref, repro_steps, retryability, hypothesis, verified_root_cause";

    /// <summary>Read on the call's project; anything else is REGISTRY_NOT_FOUND.</summary>
    public Result<ToolCallRecord> GetCall(ActorContext actor, Guid id) => _reg.Reading(() =>
    {
        var rows = Db.Query("SELECT " + CallCols + " FROM tool_calls WHERE id = ?", id.ToString("D"));
        if (rows.Count == 0 || !LeafIds.TryParse<ProjectId>(rows[0][1], out var p) || !_reg.Require(actor, p, Permission.Read).Ok)
            return Result<ToolCallRecord>.Fail(LeafErrors.RegistryNotFound, "call");
        return Result<ToolCallRecord>.Success(ToRecord(rows[0]));
    });

    /// <summary>Read on the project: its calls, newest first, at most <paramref name="max"/> (1 to 500).</summary>
    public Result<IReadOnlyList<ToolCallRecord>> ListCalls(ActorContext actor, ProjectId project, int max = 100) => _reg.Reading(() =>
    {
        var r = _reg.Require(actor, project, Permission.Read);
        if (!r.Ok) return Result<IReadOnlyList<ToolCallRecord>>.Fail(r.Failure!);
        var rows = Db.Query("SELECT " + CallCols + " FROM tool_calls WHERE project_id = ? ORDER BY started_at DESC, id DESC LIMIT ?",
            LeafIds.Format(project), Math.Clamp(max, 1, 500));
        return Result<IReadOnlyList<ToolCallRecord>>.Success([.. rows.Select(ToRecord)]);
    });

    /// <summary>V5.5 section 8.4: a root cause is a person's to write, never a tool's or an agent's. Only a person
    /// with Edit, on a failed or timed-out call; each field once, at most <see cref="MaxNote"/> characters, scrubbed.</summary>
    public Result<ToolCallRecord> AnnotateFailure(ActorContext user, Guid id, string? hypothesis, string? verifiedRootCause)
    {
        if (user is null || user.Type != ActorType.User) return Result<ToolCallRecord>.Fail(LeafErrors.ToolPermissionDenied, "only_users");
        var call = GetCall(user, id);
        if (!call.Ok) return call;
        var edit = _reg.Require(user, call.Value.Project, Permission.Edit);
        if (!edit.Ok)
            return edit.Failure!.Error == LeafErrors.ProjectArchived ? Result<ToolCallRecord>.Fail(edit.Failure)
                : Result<ToolCallRecord>.Fail(LeafErrors.ToolPermissionDenied, "project_edit");
        if (call.Value.Outcome is not ("failed" or "timed_out")) return Result<ToolCallRecord>.Fail(LeafErrors.ToolInputInvalid, "not_failed");
        if ((hypothesis is not null && call.Value.Hypothesis is not null) || (verifiedRootCause is not null && call.Value.VerifiedRootCause is not null))
            return Result<ToolCallRecord>.Fail(LeafErrors.ToolInputInvalid, "already_written");
        if (hypothesis is { Length: 0 or > MaxNote } || verifiedRootCause is { Length: 0 or > MaxNote })
            return Result<ToolCallRecord>.Fail(LeafErrors.ToolInputInvalid, "length");
        var w = _reg.Writing(() =>
        {
            Db.Execute("UPDATE tool_calls SET hypothesis = coalesce(hypothesis, ?), verified_root_cause = coalesce(verified_root_cause, ?) WHERE id = ?",
                hypothesis is null ? null : Scrub.Text(hypothesis), verifiedRootCause is null ? null : Scrub.Text(verifiedRootCause), id.ToString("D"));
            return Result<bool>.Success(true);
        });
        return w.Ok ? GetCall(user, id) : Result<ToolCallRecord>.Fail(w.Failure!);
    }

    private static ToolCallRecord ToRecord(string?[] r)
    {
        static int? N(string? s) => s is null ? null : int.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
        LeafIds.TryParse<ProjectId>(r[1], out var project);
        TaskId? task = LeafIds.TryParse<TaskId>(r[2], out var t) ? t : null;
        ArtifactId? log = LeafIds.TryParse<ArtifactId>(r[25], out var l) ? l : null;
        var ops = (r[9] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(o => Enum.GetValues<ToolPermission>().First(p => OpText(p) == o)).ToList();
        var grants = (JsonNode.Parse(r[13]!) as JsonArray ?? []).Select(g => (string)g!).ToList();
        return new ToolCallRecord(Guid.Parse(r[0]!), project, task, N(r[3]), r[4]!, r[5]!, r[6]!, ParseType(r[7]), r[8], ops, r[10] == "allowed",
            r[11], r[12], grants, r[14] is null ? null : Guid.Parse(r[14]!), r[15]!, r[16], r[17],
            ProjectRegistry.ParseStampOf(r[18]!), r[19] is null ? null : ProjectRegistry.ParseStampOf(r[19]!), r[20], r[21], r[22], r[23],
            N(r[24]), log, r[26], r[27], r[28], r[29]);
    }

    private static string CategoryText(ErrorCategory c) => c.ToString().ToLowerInvariant();

    private static string Clip(string s, int n) => s.Length <= n ? s : s[..n];

    private Sqlite Db => _reg.Connection;

    private string? Db1(string sql, params object?[] args) => _reg.Reading(() => Result<string?>.Success(Db.Scalar(sql, args))).Value;
}
