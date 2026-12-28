using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Leaf.Artifacts;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Tasks;
using Leaf.Tools;

namespace Leaf.Agents;

/// <summary>S6.8 (V5.5 section 8, F8): runs a checked plan as S6.7 tool tasks, one per node, in the order its
/// dependencies allow (H3 A); keeps who works on it, under which role (H4 A); checks each node's outputs and keeps the
/// QA report as the task's evidence (H6 A); and hands a run over to another actor through a packet that grants nothing
/// and is checked again when taken over (H5, H7 A). It never retries by itself (H8 A) and has no thread of its own: a
/// caller (a test, later a worker loop) calls <see cref="Advance"/> and <see cref="RunNode"/>. Not for use from two
/// threads at once (it shares the registry's connection).</summary>
public sealed partial class Orchestrator
{
    public const int MaxSummary = 200;
    public const int MaxProfileTools = 32;
    public const int MaxPacketBytes = 64 * 1024;

    private readonly ProjectRegistry _reg;
    private readonly ArtifactStore _art;
    private readonly TaskStore _tasks;
    private readonly ToolBus _bus;

    private Orchestrator(ProjectRegistry reg, ArtifactStore art, TaskStore tasks, ToolBus bus)
    {
        _reg = reg;
        _art = art;
        _tasks = tasks;
        _bus = bus;
    }

    /// <summary>The orchestrator over stores on the same registry, and a bus made from them.</summary>
    public static Result<Orchestrator> Create(ProjectRegistry registry, ArtifactStore artifacts, TaskStore tasks, ToolBus bus) =>
        registry is null || artifacts is null || tasks is null || bus is null
            ? Result<Orchestrator>.Fail(LeafErrors.WorkflowState, "stores")
            : Result<Orchestrator>.Success(new Orchestrator(registry, artifacts, tasks, bus));

    // ------------------------------------------------------------------ roles (H4 A)

    /// <summary>A person (actor type user) who manages the project makes a role: a name like a node ID, a summary of at
    /// most <see cref="MaxSummary"/> characters, and 1 to <see cref="MaxProfileTools"/> registered tool IDs.</summary>
    public Result<ProfileInfo> CreateProfile(ActorContext user, ProjectId project, string name, string summary, IReadOnlyList<string> tools)
    {
        if (user is null || user.Type != ActorType.User) return Result<ProfileInfo>.Fail(LeafErrors.AgentProfileDenied, "only_users");
        if (name is null || !Plan.NodeName().IsMatch(name)) return Result<ProfileInfo>.Fail(LeafErrors.NameInvalid, "name");
        if (string.IsNullOrWhiteSpace(summary) || summary.Length > MaxSummary || summary.Any(char.IsControl))
            return Result<ProfileInfo>.Fail(LeafErrors.NameInvalid, "summary");
        if (tools is null || tools.Count is 0 or > MaxProfileTools || tools.Distinct(StringComparer.Ordinal).Count() != tools.Count)
            return Result<ProfileInfo>.Fail(LeafErrors.AgentProfileDenied, "tools");
        var known = _bus.Tools.Select(m => m.ToolId).ToHashSet(StringComparer.Ordinal);
        if (tools.Any(t => t is null || !known.Contains(t)))
            return Result<ProfileInfo>.Fail(LeafErrors.ToolNotRegistered, "tool");
        var id = Guid.CreateVersion7();
        return _reg.Writing(() =>
        {
            var need = _reg.Require(user, project, Permission.Manage);
            if (!need.Ok) return Result<ProfileInfo>.Fail(need.Failure!);
            if (Db.Scalar("SELECT count(*) FROM agent_profiles WHERE project_id = ? AND name = ?", P(project), name) != "0")
                return Result<ProfileInfo>.Fail(LeafErrors.NameInvalid, "duplicate");
            Db.Execute("INSERT INTO agent_profiles (id, project_id, name, summary, tools_json, created_by, created_at) VALUES (?, ?, ?, ?, ?, ?, ?)",
                id.ToString("D"), P(project), name, summary, Strings(tools).ToJsonString(), user.ActorId, _reg.NowStamp());
            return Result<ProfileInfo>.Success(LoadProfile(id)!);
        });
    }

    /// <summary>A person who manages the role's project disables it, once; it is kept and can no longer be used.</summary>
    public Result<ProfileInfo> DisableProfile(ActorContext user, Guid profile)
    {
        if (user is null || user.Type != ActorType.User) return Result<ProfileInfo>.Fail(LeafErrors.AgentProfileDenied, "only_users");
        return _reg.Writing(() =>
        {
            var p = LoadProfile(profile);
            if (p is null || !_reg.Require(user, p.Project, Permission.Read).Ok) return Result<ProfileInfo>.Fail(LeafErrors.RegistryNotFound, "profile");
            var need = _reg.Require(user, p.Project, Permission.Manage);
            if (!need.Ok) return Result<ProfileInfo>.Fail(need.Failure!);
            if (p.Disabled) return Result<ProfileInfo>.Fail(LeafErrors.AgentProfileDenied, "profile_disabled");
            Db.Execute("UPDATE agent_profiles SET disabled_at = ?, disabled_by = ? WHERE id = ?", _reg.NowStamp(), user.ActorId, profile.ToString("D"));
            return Result<ProfileInfo>.Success(LoadProfile(profile)!);
        });
    }

    /// <summary>Read on the project: its roles by name.</summary>
    public Result<IReadOnlyList<ProfileInfo>> ListProfiles(ActorContext actor, ProjectId project) => _reg.Reading(() =>
    {
        var need = _reg.Require(actor, project, Permission.Read);
        if (!need.Ok) return Result<IReadOnlyList<ProfileInfo>>.Fail(need.Failure!);
        var ids = Db.Query("SELECT id FROM agent_profiles WHERE project_id = ? ORDER BY name", P(project));
        return Result<IReadOnlyList<ProfileInfo>>.Success([.. ids.Select(r => LoadProfile(Guid.Parse(r[0]!))!)]);
    });

    private ProfileInfo? LoadProfile(Guid id)
    {
        var rows = Db.Query("SELECT id, project_id, name, summary, tools_json, created_by, created_at, disabled_at FROM agent_profiles WHERE id = ?", id.ToString("D"));
        if (rows.Count == 0) return null;
        var r = rows[0];
        LeafIds.TryParse<ProjectId>(r[1], out var project);
        return new ProfileInfo(id, project, r[2]!, r[3]!, ReadStrings(r[4]), r[5]!, ProjectRegistry.ParseStampOf(r[6]!), r[7] is not null);
    }

    /// <summary>What a role allows: a person may work without one; an agent or a worker always works under an enabled
    /// role of the same project that lists every tool asked for. The role only narrows: the grants still decide.</summary>
    private Failure? RoleProblem(ActorContext actor, ProjectId project, Guid? profile, IEnumerable<string> tools)
    {
        if (actor is null || actor.Type == ActorType.Guest) return new Failure(LeafErrors.AgentProfileDenied, "guest");
        if (profile is null) return actor.Type == ActorType.User ? null : new Failure(LeafErrors.AgentProfileDenied, "profile_required");
        var p = _reg.Reading(() => Result<ProfileInfo?>.Success(LoadProfile(profile.Value))).Value;
        if (p is null || p.Project != project) return new Failure(LeafErrors.AgentProfileDenied, "profile");
        if (p.Disabled) return new Failure(LeafErrors.AgentProfileDenied, "profile_disabled");
        foreach (var t in tools)
            if (!p.Tools.Contains(t)) return new Failure(LeafErrors.AgentProfileDenied, "tool:" + t);
        return null;
    }

    // ------------------------------------------------------------------ runs (H2, H3 A)

    /// <summary>Starts a run of <paramref name="plan"/> (checked again from its JSON) on the project, by
    /// <paramref name="actor"/> under <paramref name="profile"/>, and submits the nodes that wait for nothing. A tool
    /// that is not registered, or shell or sending anywhere in the plan, or a role that does not allow the first nodes,
    /// refuses the whole plan before anything is recorded; when the first nodes cannot be submitted the run is recorded
    /// as cancelled.</summary>
    public Result<RunInfo> Start(ActorContext actor, ProjectId project, WorkflowPlan plan, Guid? profile = null, RunId? newId = null)
    {
        if (plan is null) return Result<RunInfo>.Fail(LeafErrors.PlanInvalid, "plan");
        var again = Plan.Parse(plan.Json);
        if (!again.Ok) return Result<RunInfo>.Fail(again.Failure!);
        if (again.Value.Sha256 != plan.Sha256) return Result<RunInfo>.Fail(LeafErrors.PlanInvalid, "plan");
        var nodes = again.Value.Nodes;
        var seen = _reg.Reading(() => _reg.Require(actor, project, Permission.Read));
        if (!seen.Ok) return Result<RunInfo>.Fail(seen.Failure!);
        foreach (var n in nodes)
        {
            var m = _bus.Tools.FirstOrDefault(t => t.ToolId == n.ToolId);
            if (m is null || m.Version != n.ToolVersion) return Result<RunInfo>.Fail(LeafErrors.ToolNotRegistered, "node:" + n.Id);
            if (m.Descriptor.Permissions.Any(p => p is ToolPermission.Shell or ToolPermission.ExternalSend))
                return Result<RunInfo>.Fail(LeafErrors.ToolPermissionDenied, "node:" + n.Id);
        }
        // The role is checked for the nodes this actor submits now; later nodes when they are submitted (a run can
        // be handed over to another role before them).
        if (RoleProblem(actor, project, profile, nodes.Where(n => n.DependsOn.Count == 0).Select(n => n.ToolId)) is { } role)
            return Result<RunInfo>.Fail(role);
        var id = newId ?? LeafIds.New<RunId>();
        var made = _reg.Writing(() =>
        {
            var need = _reg.Require(actor, project, Permission.Edit);
            if (!need.Ok) return Result<bool>.Fail(need.Failure!);
            Db.Execute("INSERT INTO workflow_runs (id, project_id, plan_sha, plan_json, started_by, started_by_type, profile_id, created_at) VALUES (?, ?, ?, ?, ?, ?, ?, ?)",
                P(id), P(project), again.Value.Sha256, again.Value.Json, actor.ActorId, ToolBus.TypeText(actor.Type), profile?.ToString("D"), _reg.NowStamp());
            return Result<bool>.Success(true);
        });
        if (!made.Ok) return Result<RunInfo>.Fail(made.Failure!);
        var first = Advance(actor, id);
        if (first.Ok) return first;
        _reg.Writing(() =>
        {
            Db.Execute("UPDATE workflow_runs SET cancelled_at = ?, cancelled_by = ? WHERE id = ? AND cancelled_at IS NULL", _reg.NowStamp(), actor.ActorId, P(id));
            return Result<bool>.Success(true);
        });
        return first;
    }

    /// <summary>The run's owner submits every node whose dependencies are done (completed with their QA report),
    /// with <c>node:</c> inputs replaced by the artifacts those nodes made, and makes each task ready. Nothing is
    /// submitted while the run is not running or waiting for a review, or while a handoff of it is open.</summary>
    public Result<RunInfo> Advance(ActorContext actor, RunId run)
    {
        var info = GetRun(actor, run);
        if (!info.Ok) return info;
        var r = info.Value;
        if (actor.ActorId != r.Owner || actor.Type != r.OwnerType) return Result<RunInfo>.Fail(LeafErrors.WorkflowState, "not_owner");
        if (r.State is not ("running" or "waiting_review")) return info;
        if (OpenHandoff(run) is not null) return Result<RunInfo>.Fail(LeafErrors.WorkflowState, "handoff_open");
        var plan = LoadPlan(run)!;
        var ready = r.Nodes.Where(n => n.Status == "ready").Select(n => plan.Nodes.First(p => p.Id == n.NodeId)).ToList();
        if (ready.Count == 0) return info;
        if (Archived(r.Project) is { } archived) return Result<RunInfo>.Fail(archived);
        if (RoleProblem(actor, r.Project, r.OwnerProfile, ready.Select(n => n.ToolId)) is { } role) return Result<RunInfo>.Fail(role);
        var handoff = OwnerHandoff(run);
        foreach (var node in ready)
        {
            var inputs = new List<string>();
            foreach (var input in node.Inputs)
            {
                if (input.StartsWith("artifact:", StringComparison.Ordinal)) { inputs.Add(input); continue; }
                var parts = input.Split(':');
                var from = r.Nodes.First(n => n.NodeId == parts[1]);
                int k = int.Parse(parts[2], CultureInfo.InvariantCulture);
                if (k >= from.Outputs.Count) return Result<RunInfo>.Fail(LeafErrors.WorkflowState, "missing_output:" + parts[1]);
                inputs.Add("artifact:" + LeafIds.Format(from.Outputs[k]));
            }
            var m = _bus.Tools.First(t => t.ToolId == node.ToolId);
            int tries = int.Parse(Db1("SELECT count(*) FROM workflow_node_tasks WHERE run_id = ? AND node_id = ?", P(run), node.Id)!, CultureInfo.InvariantCulture);
            var task = _bus.Submit(actor, r.Project, new ToolTaskRequest("workflow", [new ToolStep(node.ToolId, node.ToolVersion, inputs, node.Parameters.ToJsonString())],
                m.Descriptor.ResourceClass, IdempotencyKey: "workflow:" + run.Value.ToString("N") + ":" + node.Id + ":" + tries.ToString(CultureInfo.InvariantCulture)));
            if (!task.Ok) return Result<RunInfo>.Fail(task.Failure!);
            var row = _reg.Writing(() =>
            {
                if (Db.Scalar("SELECT count(*) FROM workflow_node_tasks WHERE task_id = ?", P(task.Value.Id)) != "0") return Result<bool>.Success(true);
                if (Db.Scalar("SELECT count(*) FROM workflow_node_tasks WHERE run_id = ? AND node_id = ? AND replaced_at IS NULL", P(run), node.Id) != "0")
                    return Result<bool>.Fail(LeafErrors.WorkflowState, "node_taken");
                Db.Execute("INSERT INTO workflow_node_tasks (task_id, run_id, node_id, submitted_by, submitted_type, profile_id, handoff_id, inputs_json, created_at) " +
                           "VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)",
                    P(task.Value.Id), P(run), node.Id, actor.ActorId, ToolBus.TypeText(actor.Type), r.OwnerProfile?.ToString("D"),
                    handoff is { } h ? P(h) : null, Strings(inputs).ToJsonString(), _reg.NowStamp());
                return Result<bool>.Success(true);
            });
            if (!row.Ok) return Result<RunInfo>.Fail(row.Failure!);
            if (task.Value.State == TaskState.Created)
            {
                var readyTask = _tasks.MakeReady(actor, task.Value.Id, task.Value.Revision);
                if (!readyTask.Ok) return Result<RunInfo>.Fail(readyTask.Failure!);
            }
        }
        return GetRun(actor, run);
    }

    /// <summary>The worker holding the lease of a node's task runs it under <paramref name="profile"/>: both the
    /// submitter's role and the worker's are checked again (a role disabled meanwhile stops it: the task fails with
    /// AGENT_PROFILE_DENIED), the bus runs the step (its own five checks), then the outputs are checked against the
    /// node's expectation (H6 A). The QA report is kept as a JSON artifact and recorded on the node; the task then goes
    /// through VERIFYING to COMPLETED with the report as its evidence, or to NEEDS_REVIEW when a check failed, the node
    /// asks for a review, or an output must be reviewed.</summary>
    public Result<NodeRun> RunNode(ActorContext worker, Lease lease, Guid? profile, CancellationToken cancel = default)
    {
        if (worker is null || worker.Type != ActorType.ServiceWorker) return Result<NodeRun>.Fail(LeafErrors.ToolPermissionDenied, "only_workers");
        if (lease is null) return Result<NodeRun>.Fail(LeafErrors.TaskLeaseLost, "lease");
        var node = _reg.Reading(() => Result<NodeRow?>.Success(NodeOf(lease.Task))).Value;
        if (node is null || node.Replaced) return Result<NodeRun>.Fail(LeafErrors.WorkflowState, "not_a_node");
        var task = _tasks.GetTask(worker, lease.Task);
        if (!task.Ok) return Result<NodeRun>.Fail(task.Failure!);
        var plan = LoadPlan(node.Run)!;
        var p = plan.Nodes.First(n => n.Id == node.NodeId);
        if (node.Qa is not null) return Result<NodeRun>.Fail(LeafErrors.WorkflowState, "qa_done");
        var submitter = new ActorContext(node.SubmittedBy, node.SubmittedType);
        var role = RoleProblem(submitter, task.Value.ProjectId, node.Profile, [p.ToolId]) ?? RoleProblem(worker, task.Value.ProjectId, profile, [p.ToolId]);
        if (role is not null)
        {
            var moved = _tasks.Move(worker, lease, TaskState.Failed, error: role.Error);
            return Result<NodeRun>.Success(new NodeRun(p.Id, null, null, null, moved.Ok ? moved.Value : task.Value, role));
        }
        var step = _bus.RunStep(worker, lease, 0, cancel);
        if (!step.Ok) return Result<NodeRun>.Fail(step.Failure!);
        if (step.Value.Outcome is not ("succeeded" or "cached"))
            return Result<NodeRun>.Success(new NodeRun(p.Id, step.Value, null, null, step.Value.Task, step.Value.Failure));

        var (report, passed, review) = Qa(worker, node, p, task.Value, step.Value);
        var staged = _art.Stage(worker, task.Value.ProjectId, new StageRequest("qa-" + p.Id + ".json", "application/json",
            new MemoryStream(Encoding.UTF8.GetBytes(report), false), IdempotencyKey: "qa:" + LeafIds.Format(lease.Task) + ":" + LeafIds.Format(lease.Attempt),
            Provenance: [.. step.Value.Outputs.Select(o => new ProvenanceLink(Relation.TestedBy, null, o))]));
        if (!staged.Ok) return Fail(worker, lease, p.Id, step.Value, staged.Failure!);
        var qa = _art.Finalize(worker, staged.Value.Id, false);
        if (!qa.Ok) return Fail(worker, lease, p.Id, step.Value, qa.Failure!);
        var recorded = _reg.Writing(() =>
        {
            int n = Db.Execute("UPDATE workflow_node_tasks SET qa_artifact = ?, qa_passed = ? WHERE task_id = ? AND qa_artifact IS NULL AND replaced_at IS NULL",
                P(qa.Value.Id), passed ? 1 : 0, P(lease.Task));
            return n == 1 ? Result<bool>.Success(true) : Result<bool>.Fail(LeafErrors.WorkflowState, "qa_done");
        });
        if (!recorded.Ok) return Fail(worker, lease, p.Id, step.Value, recorded.Failure!);
        var verifying = _tasks.Move(worker, lease, TaskState.Verifying);
        if (!verifying.Ok) return Result<NodeRun>.Fail(verifying.Failure!);
        var end = passed && !review
            ? _tasks.Move(worker, lease, TaskState.Completed, [qa.Value.Id])
            : _tasks.Move(worker, lease, TaskState.NeedsReview);
        if (!end.Ok) return Result<NodeRun>.Fail(end.Failure!);
        return Result<NodeRun>.Success(new NodeRun(p.Id, step.Value, qa.Value.Id, passed, end.Value, null));
    }

    private Result<NodeRun> Fail(ActorContext worker, Lease lease, string node, StepRun step, Failure failure)
    {
        var moved = _tasks.Move(worker, lease, TaskState.Failed, error: failure.Error);
        return Result<NodeRun>.Success(new NodeRun(node, step, null, null, moved.Ok ? moved.Value : step.Task, failure));
    }

    /// <summary>The deterministic checks (H6 A) and the report: what was checked, each result, and the hashes of the
    /// inputs and outputs. Only sizes, types, counts and whether text decodes are looked at; what the text says never
    /// changes a result.</summary>
    private (string Report, bool Passed, bool Review) Qa(ActorContext worker, NodeRow node, PlanNode p, TaskInfo task, StepRun step)
    {
        var checks = new JsonArray();
        bool all = true;
        void Check(string name, bool ok, string detail)
        {
            all &= ok;
            checks.Add(new JsonObject { ["name"] = name, ["pass"] = ok, ["detail"] = detail });
        }
        var outs = new List<ArtifactInfo>();
        foreach (var o in step.Outputs)
        {
            var a = _art.GetArtifact(worker, o);
            if (a.Ok) outs.Add(a.Value);
        }
        Check("outputs_readable", outs.Count == step.Outputs.Count, I(outs.Count) + "/" + I(step.Outputs.Count));
        if (p.Expect.Outputs is { } count) Check("output_count", outs.Count == count, I(outs.Count) + "=" + I(count));
        bool needsReview = p.Expect.Review;
        for (int i = 0; i < outs.Count; i++)
        {
            var a = outs[i];
            string at = "output[" + I(i) + "]";
            if (p.Expect.MediaTypes is { } types) Check(at + ".media_type", types.Contains(a.MediaType), a.MediaType);
            Check(at + ".size", a.Length >= p.Expect.MinBytes && a.Length <= p.Expect.MaxBytes, I(a.Length));
            if (a.MediaType.StartsWith("text/", StringComparison.Ordinal)) Check(at + ".utf8", Utf8(worker, a.Id), "");
            if (a.State == ArtifactState.ReviewRequired) needsReview = true;
        }
        var inputs = new JsonArray([.. ReadStrings(node.InputsJson).Select(r =>
        {
            var ok = LeafIds.TryParse<ArtifactId>(r["artifact:".Length..], out var id) ? _art.GetArtifact(worker, id) : default;
            return (JsonNode)new JsonObject { ["ref"] = r, ["sha256"] = ok is { Ok: true } ? ok.Value.Sha256 : null };
        })]);
        var report = new JsonObject
        {
            ["schema"] = "leaf.qa/1",
            ["run"] = P(node.Run),
            ["node"] = p.Id,
            ["task"] = P(task.Id),
            ["attempt"] = task.AttemptNumber,
            ["tool"] = p.ToolId,
            ["version"] = p.ToolVersion,
            ["inputs"] = inputs,
            ["outputs"] = new JsonArray([.. outs.Select(a => (JsonNode)new JsonObject
            {
                ["artifact"] = P(a.Id), ["media_type"] = a.MediaType, ["bytes"] = a.Length, ["sha256"] = a.Sha256, ["state"] = a.State.ToString().ToLowerInvariant(),
            })]),
            ["checks"] = checks,
            ["passed"] = all,
            ["review_required"] = needsReview,
        };
        return (report.ToJsonString(), all, needsReview);
    }

    private bool Utf8(ActorContext worker, ArtifactId id)
    {
        var open = _art.OpenRead(worker, id);
        if (!open.Ok) return false;
        using var s = open.Value;
        using var mem = new MemoryStream();
        s.CopyTo(mem);
        try { _ = new UTF8Encoding(false, true).GetString(mem.ToArray()); return true; }
        catch (DecoderFallbackException) { return false; }
    }

    /// <summary>A person with Edit starts a node again, and every node that depends on it (H7 A: for example after an
    /// input changed). Their current tasks are cancelled when they have not ended, and replaced: the run's owner then
    /// submits them anew with <see cref="Advance"/>. Old tasks and their records stay.</summary>
    public Result<RunInfo> Restart(ActorContext user, RunId run, string nodeId)
    {
        if (user is null || user.Type != ActorType.User) return Result<RunInfo>.Fail(LeafErrors.WorkflowState, "only_users");
        var info = GetRun(user, run);
        if (!info.Ok) return info;
        var need = _reg.Reading(() => _reg.Require(user, info.Value.Project, Permission.Edit));
        if (!need.Ok) return Result<RunInfo>.Fail(need.Failure!);
        if (info.Value.State == "cancelled") return Result<RunInfo>.Fail(LeafErrors.WorkflowState, "cancelled");
        var plan = LoadPlan(run)!;
        if (plan.Nodes.All(n => n.Id != nodeId)) return Result<RunInfo>.Fail(LeafErrors.WorkflowState, "node");
        var again = new HashSet<string>(StringComparer.Ordinal) { nodeId };
        for (bool grew = true; grew;)
        {
            grew = false;
            foreach (var n in plan.Nodes)
                if (!again.Contains(n.Id) && n.DependsOn.Any(again.Contains)) grew = again.Add(n.Id) || grew;
        }
        return Replace(user, run, info.Value, again);
    }

    private Result<RunInfo> Replace(ActorContext actor, RunId run, RunInfo info, IReadOnlySet<string> nodes)
    {
        foreach (var n in info.Nodes.Where(n => nodes.Contains(n.NodeId) && n.Task is not null))
            if (n.TaskState is not (TaskState.Completed or TaskState.Cancelled or TaskState.Superseded or TaskState.Failed or TaskState.CancelRequested))
            {
                var c = _tasks.RequestCancel(actor, n.Task!.Value);
                if (!c.Ok) return Result<RunInfo>.Fail(c.Failure!);
            }
        var done = _reg.Writing(() =>
        {
            foreach (var n in info.Nodes.Where(n => nodes.Contains(n.NodeId) && n.Task is not null))
                Db.Execute("UPDATE workflow_node_tasks SET replaced_at = ? WHERE task_id = ? AND replaced_at IS NULL", _reg.NowStamp(), P(n.Task!.Value));
            return Result<bool>.Success(true);
        });
        return done.Ok ? GetRun(actor, run) : Result<RunInfo>.Fail(done.Failure!);
    }

    /// <summary>The owner, or a person with Edit, cancels the run, once: tasks that have not ended are asked to cancel.</summary>
    public Result<RunInfo> Cancel(ActorContext actor, RunId run)
    {
        var info = GetRun(actor, run);
        if (!info.Ok) return info;
        bool owner = actor.ActorId == info.Value.Owner && actor.Type == info.Value.OwnerType;
        bool person = actor.Type == ActorType.User && _reg.Reading(() => _reg.Require(actor, info.Value.Project, Permission.Edit, WhenArchived.Allow)).Ok;
        if (!owner && !person) return Result<RunInfo>.Fail(LeafErrors.WorkflowState, "not_owner");
        if (info.Value.State is "cancelled" or "completed") return Result<RunInfo>.Fail(LeafErrors.WorkflowState, info.Value.State);
        foreach (var n in info.Value.Nodes.Where(n => n.Task is not null))
            if (n.TaskState is not (TaskState.Completed or TaskState.Cancelled or TaskState.Superseded or TaskState.Failed or TaskState.CancelRequested))
                _tasks.RequestCancel(actor, n.Task!.Value);
        _reg.Writing(() =>
        {
            Db.Execute("UPDATE workflow_runs SET cancelled_at = ?, cancelled_by = ? WHERE id = ? AND cancelled_at IS NULL", _reg.NowStamp(), actor.ActorId, P(run));
            Db.Execute("UPDATE handoffs SET state = 'cancelled', reason = 'run_cancelled', ended_at = ?, ended_by = ?, ended_type = ? WHERE run_id = ? AND state = 'open'",
                _reg.NowStamp(), actor.ActorId, ToolBus.TypeText(actor.Type), P(run));
            return Result<bool>.Success(true);
        });
        return GetRun(actor, run);
    }

    // ------------------------------------------------------------------ reading

    /// <summary>Read on the run's project; anything else is REGISTRY_NOT_FOUND. The state is worked out now.</summary>
    public Result<RunInfo> GetRun(ActorContext actor, RunId run)
    {
        var row = _reg.Reading(() =>
        {
            var rows = Db.Query("SELECT project_id, plan_sha, started_by, started_by_type, profile_id, created_at, cancelled_at FROM workflow_runs WHERE id = ?", P(run));
            if (rows.Count == 0 || !LeafIds.TryParse<ProjectId>(rows[0][0], out var project) || !_reg.Require(actor, project, Permission.Read).Ok)
                return Result<string?[]>.Fail(LeafErrors.RegistryNotFound, "run");
            return Result<string?[]>.Success(rows[0]);
        });
        if (!row.Ok) return Result<RunInfo>.Fail(row.Failure!);
        var r = row.Value;
        LeafIds.TryParse<ProjectId>(r[0], out var p);
        var plan = LoadPlan(run)!;
        var current = _reg.Reading(() => Result<List<NodeRow>>.Success(NodeRows(run).Where(n => !n.Replaced).ToList())).Value;
        var statuses = new Dictionary<string, NodeStatus>(StringComparer.Ordinal);
        foreach (var n in plan.Nodes)
        {
            var row1 = current.FirstOrDefault(c => c.NodeId == n.Id);
            statuses[n.Id] = row1 is null ? new NodeStatus(n.Id, "pending", null, null, null, null, null, [], null, null) : Status(actor, row1);
        }
        var nodes = new List<NodeStatus>();
        foreach (var n in plan.Nodes)
        {
            var s = statuses[n.Id];
            if (s.Status == "pending" && n.DependsOn.All(d => statuses[d].Status == "done")) s = s with { Status = "ready" };
            nodes.Add(s);
        }
        var (owner, ownerType, ownerProfile) = Owner(run, r);
        var last = _reg.Reading(() => Result<string?>.Success(Db.Scalar("SELECT state FROM handoffs WHERE run_id = ? ORDER BY created_at DESC, id DESC LIMIT 1", P(run)))).Value;
        string state =
            r[6] is not null ? "cancelled" :
            nodes.All(n => n.Status == "done") ? "completed" :
            nodes.Any(n => n.Status == "failed") ? "failed" :
            nodes.Any(n => n.Status is "stale" or "qa_missing" or "cancelled") || last == "blocked" ? "blocked" :
            nodes.Any(n => n.Status == "review") ? "waiting_review" : "running";
        return Result<RunInfo>.Success(new RunInfo(run, p, r[1]!, r[2]!, state, owner, ownerType, ownerProfile, nodes, ProjectRegistry.ParseStampOf(r[5]!)));
    }

    /// <summary>Read on the project: its runs, oldest first.</summary>
    public Result<IReadOnlyList<RunInfo>> ListRuns(ActorContext actor, ProjectId project)
    {
        var ids = _reg.Reading(() =>
        {
            var need = _reg.Require(actor, project, Permission.Read);
            if (!need.Ok) return Result<List<string?[]>>.Fail(need.Failure!);
            return Result<List<string?[]>>.Success(Db.Query("SELECT id FROM workflow_runs WHERE project_id = ? ORDER BY created_at, id", P(project)));
        });
        if (!ids.Ok) return Result<IReadOnlyList<RunInfo>>.Fail(ids.Failure!);
        var list = new List<RunInfo>();
        foreach (var r in ids.Value)
        {
            LeafIds.TryParse<RunId>(r[0], out var run);
            var info = GetRun(actor, run);
            if (info.Ok) list.Add(info.Value);
        }
        return Result<IReadOnlyList<RunInfo>>.Success(list);
    }

    /// <summary>Read: every task the run's nodes had (replaced ones too), oldest first, with who submitted it, the
    /// role and handoff it was submitted under, its QA report and the bus's records of its calls.</summary>
    public Result<IReadOnlyList<TraceEntry>> Trace(ActorContext actor, RunId run)
    {
        var info = GetRun(actor, run);
        if (!info.Ok) return Result<IReadOnlyList<TraceEntry>>.Fail(info.Failure!);
        var rows = _reg.Reading(() => Result<List<NodeRow>>.Success(NodeRows(run))).Value;
        var list = new List<TraceEntry>();
        foreach (var n in rows)
        {
            var callIds = _reg.Reading(() => Result<List<string?[]>>.Success(Db.Query(
                "SELECT id FROM tool_calls WHERE task_id = ? ORDER BY started_at, id", P(n.Task)))).Value;
            var calls = callIds.Select(c => _bus.GetCall(actor, Guid.Parse(c[0]!))).Where(c => c.Ok).Select(c => c.Value).ToList();
            list.Add(new TraceEntry(n.NodeId, n.Task, n.SubmittedBy, n.SubmittedType, n.Profile, n.Handoff, n.Replaced, n.Qa, n.QaPassed, calls));
        }
        return Result<IReadOnlyList<TraceEntry>>.Success(list);
    }

    private NodeStatus Status(ActorContext actor, NodeRow row)
    {
        var t = _tasks.GetTask(actor, row.Task);
        var steps = _tasks.GetSteps(actor, row.Task);
        IReadOnlyList<ArtifactId> outs = steps.Ok && steps.Value.Count > 0 ? steps.Value[0].Outputs : [];
        string status;
        if (!t.Ok) status = "running";
        else
        {
            status = t.Value.State switch
            {
                TaskState.Completed => row.Qa is { } qa && t.Value.Evidence.Contains(qa) ? "done" : "qa_missing",
                TaskState.NeedsReview => "review",
                TaskState.Failed => "failed",
                TaskState.Cancelled or TaskState.Superseded => "cancelled",
                _ => "running",
            };
            if (status == "done" && Changed(actor, ReadStrings(row.InputsJson), outs)) status = "stale";
        }
        return new NodeStatus(row.NodeId, status, row.Task, t.Ok ? t.Value.State : null, row.SubmittedBy, row.Profile, row.Handoff, outs, row.Qa, row.QaPassed);
    }

    /// <summary>True when an input or output of a done node is no longer there, failed, or stale (a newer source).</summary>
    private bool Changed(ActorContext actor, IReadOnlyList<string> inputs, IReadOnlyList<ArtifactId> outputs)
    {
        foreach (var r in inputs)
            if (!LeafIds.TryParse<ArtifactId>(r["artifact:".Length..], out var id) || Gone(actor, id)) return true;
        return outputs.Any(o => Gone(actor, o));
    }

    private bool Gone(ActorContext actor, ArtifactId id)
    {
        var a = _art.GetArtifact(actor, id);
        return !a.Ok || a.Value.Stale || a.Value.State == ArtifactState.Failed;
    }

    // ------------------------------------------------------------------ rows

    private sealed record NodeRow(TaskId Task, RunId Run, string NodeId, string SubmittedBy, ActorType SubmittedType, Guid? Profile, HandoffId? Handoff,
        string InputsJson, ArtifactId? Qa, bool? QaPassed, bool Replaced);

    private const string NodeCols = "task_id, run_id, node_id, submitted_by, submitted_type, profile_id, handoff_id, inputs_json, qa_artifact, qa_passed, replaced_at";

    private List<NodeRow> NodeRows(RunId run) =>
        [.. Db.Query("SELECT " + NodeCols + " FROM workflow_node_tasks WHERE run_id = ? ORDER BY created_at, task_id", P(run)).Select(ToNode)];

    private NodeRow? NodeOf(TaskId task)
    {
        var rows = Db.Query("SELECT " + NodeCols + " FROM workflow_node_tasks WHERE task_id = ?", P(task));
        return rows.Count == 0 ? null : ToNode(rows[0]);
    }

    private static NodeRow ToNode(string?[] r)
    {
        LeafIds.TryParse<TaskId>(r[0], out var task);
        LeafIds.TryParse<RunId>(r[1], out var run);
        HandoffId? h = LeafIds.TryParse<HandoffId>(r[6], out var hid) ? hid : null;
        ArtifactId? qa = LeafIds.TryParse<ArtifactId>(r[8], out var q) ? q : null;
        return new NodeRow(task, run, r[2]!, r[3]!, ToolBus.ParseType(r[4]), r[5] is null ? null : Guid.Parse(r[5]!), h, r[7]!, qa,
            r[9] is null ? null : r[9] == "1", r[10] is not null);
    }

    /// <summary>S6.12 (G3 A): the run's plan, for whoever can read the run (the page shows its nodes and order).</summary>
    public Result<WorkflowPlan> GetPlan(ActorContext actor, RunId run)
    {
        var info = GetRun(actor, run);
        if (!info.Ok) return Result<WorkflowPlan>.Fail(info.Failure!);
        return _reg.Reading(() => LoadPlan(run) is { } plan ? Result<WorkflowPlan>.Success(plan) : Result<WorkflowPlan>.Fail(LeafErrors.PlanInvalid, "plan"));
    }

    private WorkflowPlan? LoadPlan(RunId run)
    {
        var json = Db1("SELECT plan_json FROM workflow_runs WHERE id = ?", P(run));
        var plan = Plan.Parse(json);
        return plan.Ok ? plan.Value : null;
    }

    /// <summary>Who submits the run's nodes now: who took over its last accepted handoff, or who started it.</summary>
    private (string Actor, ActorType Type, Guid? Profile) Owner(RunId run, string?[] runRow)
    {
        var rows = _reg.Reading(() => Result<List<string?[]>>.Success(Db.Query(
            "SELECT ended_by, ended_type, ended_profile FROM handoffs WHERE run_id = ? AND state = 'accepted' ORDER BY ended_at DESC, id DESC LIMIT 1", P(run)))).Value;
        if (rows.Count > 0) return (rows[0][0]!, ToolBus.ParseType(rows[0][1]), rows[0][2] is null ? null : Guid.Parse(rows[0][2]!));
        return (runRow[2]!, ToolBus.ParseType(runRow[3]), runRow[4] is null ? null : Guid.Parse(runRow[4]!));
    }

    private HandoffId? OwnerHandoff(RunId run)
    {
        var id = Db1("SELECT id FROM handoffs WHERE run_id = ? AND state = 'accepted' ORDER BY ended_at DESC, id DESC LIMIT 1", P(run));
        return LeafIds.TryParse<HandoffId>(id, out var h) ? h : null;
    }

    private HandoffId? OpenHandoff(RunId run)
    {
        var id = Db1("SELECT id FROM handoffs WHERE run_id = ? AND state = 'open' LIMIT 1", P(run));
        return LeafIds.TryParse<HandoffId>(id, out var h) ? h : null;
    }

    internal static JsonArray Strings(IEnumerable<string> items) => new([.. items.Select(s => (JsonNode?)JsonValue.Create(s))]);

    internal static List<string> ReadStrings(string? json) =>
        json is not null && JsonNode.Parse(json) is JsonArray a ? [.. a.Select(x => (string)x!)] : [];

    private static string P<T>(T id) where T : struct, ILeafId<T> => LeafIds.Format(id);

    private static string I(long n) => n.ToString(CultureInfo.InvariantCulture);

    private Sqlite Db => _reg.Connection;

    private string? Db1(string sql, params object?[] args) => _reg.Reading(() => Result<string?>.Success(Db.Scalar(sql, args))).Value;
}
