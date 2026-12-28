using System.Security.Cryptography;
using System.Text;
using Leaf.Artifacts;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Tools;

namespace Leaf.Agents;

/// <summary>H5, H7 A: handoffs of a run (V5.5 section 8.3). The packet is S6.1's <c>leaf.handoff/1</c>: references and
/// hashes only, never a parameter, a file's content, a password or a token, and it grants nothing. Whoever takes it
/// over is checked again: the address, their grants and role, every hash and version in it, the leases and the
/// checkpoint. A failed check either refuses for now (not addressed, a lease still held: the handoff stays open) or
/// blocks the handoff with its reason (waiting_permission or stale): only a person can then fix things and make a new
/// one. A packet or a model never unblocks anything.</summary>
public sealed partial class Orchestrator
{
    /// <summary>The run's owner, or a person with Edit, hands the run over, to <paramref name="toActor"/> or to anyone
    /// who may take it. An open handoff of the same run before it is superseded.</summary>
    public Result<HandoffInfo> CreateHandoff(ActorContext actor, RunId run, string? toActor = null)
    {
        var built = BuildPacket(actor, run, toActor);
        if (!built.Ok) return Result<HandoffInfo>.Fail(built.Failure!);
        var packet = built.Value;
        var id = packet.HandoffId;
        var json = LeafJson.WriteHandoff(packet);
        if (!json.Ok) return Result<HandoffInfo>.Fail(json.Failure!);
        if (Encoding.UTF8.GetByteCount(json.Value) > MaxPacketBytes) return Result<HandoffInfo>.Fail(LeafErrors.HandoffInvalid, "size");
        string sha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json.Value)));
        var made = _reg.Writing(() =>
        {
            string now = _reg.NowStamp();
            Db.Execute("UPDATE handoffs SET state = 'superseded', reason = 'new_handoff', ended_at = ?, ended_by = ?, ended_type = ? WHERE run_id = ? AND state = 'open'",
                now, actor.ActorId, ToolBus.TypeText(actor.Type), P(run));
            Db.Execute("INSERT INTO handoffs (id, project_id, run_id, source_task_id, from_actor, from_type, to_actor, snapshot_json, snapshot_sha, state, created_at) " +
                       "VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, 'open', ?)",
                P(id), P(packet.ProjectId), P(run), P(packet.SourceTaskId), actor.ActorId, ToolBus.TypeText(actor.Type), toActor, json.Value, sha, now);
            return Result<bool>.Success(true);
        });
        return made.Ok ? GetHandoff(actor, id) : Result<HandoffInfo>.Fail(made.Failure!);
    }

    /// <summary>S6.12 (G4 A): the packet <see cref="CreateHandoff"/> would make now, with the same checks, written
    /// nowhere (the page shows it before 交出). Its handoff ID is not used.</summary>
    public Result<HandoffPacket> PreviewHandoff(ActorContext actor, RunId run, string? toActor = null) => BuildPacket(actor, run, toActor);

    private Result<HandoffPacket> BuildPacket(ActorContext actor, RunId run, string? toActor)
    {
        var info = GetRun(actor, run);
        if (!info.Ok) return Result<HandoffPacket>.Fail(info.Failure!);
        var r = info.Value;
        if (Archived(r.Project) is { } archived) return Result<HandoffPacket>.Fail(archived);
        bool owner = actor.ActorId == r.Owner && actor.Type == r.OwnerType;
        bool person = actor.Type == ActorType.User && _reg.Reading(() => _reg.Require(actor, r.Project, Permission.Edit)).Ok;
        if (!owner && !person) return Result<HandoffPacket>.Fail(LeafErrors.WorkflowState, "not_owner");
        if (r.State is "cancelled" or "completed") return Result<HandoffPacket>.Fail(LeafErrors.WorkflowState, r.State);
        if (toActor is not null && !ActorContext.IsActorId(toActor)) return Result<HandoffPacket>.Fail(LeafErrors.HandoffInvalid, "to_actor");
        // The task the packet starts from: the run's newest (a replaced one too: after a restart nothing may be current).
        var all = _reg.Reading(() => Result<List<NodeRow>>.Success(NodeRows(run))).Value;
        if (all.Count == 0) return Result<HandoffPacket>.Fail(LeafErrors.HandoffInvalid, "no_task");
        var source = (all.LastOrDefault(n => !n.Replaced) ?? all[^1]).Task;
        var project = _reg.Reading(() => _reg.Require(actor, r.Project, Permission.Read));
        if (!project.Ok) return Result<HandoffPacket>.Fail(project.Failure!);
        var plan = LoadPlan(run)!;

        // What was worked on, by exact bytes: the plan's own inputs, then each done node's outputs and QA report.
        var versions = new List<SourceVersion>();
        void Add(ArtifactId id)
        {
            var a = _art.GetArtifact(actor, id);
            if (a.Ok && versions.All(v => v.Ref != VersionRef(a.Value))) versions.Add(new SourceVersion(VersionRef(a.Value), a.Value.Sha256));
        }
        foreach (var n in plan.Nodes)
            foreach (var input in n.Inputs.Where(i => i.StartsWith("artifact:", StringComparison.Ordinal)))
                if (LeafIds.TryParse<ArtifactId>(input["artifact:".Length..], out var inputId)) Add(inputId);
        var done = r.Nodes.Where(n => n.Status == "done" || n.Status == "stale").ToList();
        foreach (var n in done)
        {
            foreach (var o in n.Outputs) Add(o);
            if (n.Qa is { } qa) Add(qa);
        }
        var errors = new List<KnownError>();
        foreach (var n in r.Nodes.Where(n => n.Task is not null && n.Status is "failed" or "review"))
        {
            var t = _tasks.GetTask(actor, n.Task!.Value);
            if (!t.Ok || t.Value.ErrorCode is not { } code || !LeafErrors.IsCode(code)) continue;
            var cause = Db1("SELECT verified_root_cause FROM tool_calls WHERE task_id = ? AND verified_root_cause IS NOT NULL ORDER BY started_at DESC LIMIT 1", P(n.Task.Value));
            errors.Add(new KnownError(code, cause is null ? null : Scrub.Text(cause)));
        }
        var checkpoint = Db1("SELECT c.artifact_id FROM task_checkpoints c JOIN workflow_node_tasks w ON w.task_id = c.task_id " +
                             "WHERE w.run_id = ? AND w.replaced_at IS NULL ORDER BY c.at DESC, c.id DESC LIMIT 1", P(run));
        var review = r.Nodes.Any(n => n.Status == "review") ? TaskState.NeedsReview : r.Nodes.Any(n => n.Status == "failed") ? TaskState.Failed : TaskState.Running;
        var id = LeafIds.New<HandoffId>();
        var packet = new HandoffPacket(id, project.Value.WorkspaceId, r.Project, source, run, actor.ActorId, toActor, versions,
            [.. done.Select(n => n.NodeId)], [.. r.Nodes.Where(n => n.Status is not ("done" or "stale")).Select(n => n.NodeId)],
            [.. done.SelectMany(n => n.Outputs).Select(o => "artifact:" + P(o))], checkpoint is null ? null : "artifact:" + checkpoint,
            errors, review);
        return Result<HandoffPacket>.Success(packet);
    }

    /// <summary>Takes the handoff over under <paramref name="profile"/>: everything is checked again (H7 A). When all
    /// holds, the handoff is accepted, the unfinished nodes' tasks are cancelled and replaced, and the new owner
    /// submits them under its own grants and role; done nodes are kept as they are (AGENT-04).</summary>
    public Result<HandoffInfo> AcceptHandoff(ActorContext actor, HandoffId handoff, Guid? profile)
    {
        var h = GetHandoff(actor, handoff);
        if (!h.Ok) return h;
        var row = h.Value;
        if (row.State != "open") return Result<HandoffInfo>.Fail(LeafErrors.HandoffInvalid, "not_open");
        if (Archived(row.Project) is { } archived) return Result<HandoffInfo>.Fail(archived);   // it stays open for later
        var packet = LeafJson.ReadHandoff(row.PacketJson);
        if (!packet.Ok) return Result<HandoffInfo>.Fail(packet.Failure!);
        var p = packet.Value;
        if (Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(row.PacketJson))) != row.PacketSha256
            || p.HandoffId != handoff || p.ProjectId != row.Project || p.SourceRunId != row.Run || p.SourceTaskId != row.SourceTask)
            return Result<HandoffInfo>.Fail(LeafErrors.HandoffInvalid, "snapshot");
        var run = GetRun(actor, row.Run);
        if (!run.Ok) return Result<HandoffInfo>.Fail(run.Failure!);
        if (run.Value.State is "cancelled" or "completed") return Result<HandoffInfo>.Fail(LeafErrors.HandoffInvalid, run.Value.State);

        // ① who takes it over: refused for now when not addressed (the handoff stays open for its addressee).
        if (p.ToActorId is { } to && to != actor.ActorId) return Result<HandoffInfo>.Fail(LeafErrors.HandoffBlocked, "not_addressed");
        var plan = LoadPlan(row.Run)!;
        var remaining = plan.Nodes.Where(n => p.RemainingSteps.Contains(n.Id)).ToList();
        if (actor.Type == ActorType.Guest) return Result<HandoffInfo>.Fail(LeafErrors.HandoffBlocked, "waiting_permission:guest");
        var edit = _reg.Reading(() => _reg.Require(actor, row.Project, Permission.Edit));
        if (!edit.Ok) return Block(actor, row, "waiting_permission:project");
        if (RoleProblem(actor, row.Project, profile, remaining.Select(n => n.ToolId)) is { } role) return Block(actor, row, "waiting_permission:" + role.Detail);

        // ② every hash and version is still what the packet says, and nothing done went stale.
        foreach (var v in p.SourceVersions)
        {
            if (!TryVersionRef(v.Ref, out var id, out int version)) return Result<HandoffInfo>.Fail(LeafErrors.HandoffInvalid, "source_versions");
            var a = _art.GetArtifact(actor, id);
            if (!a.Ok) return Block(actor, row, "waiting_permission:artifact");
            if (a.Value.Version != version || a.Value.Sha256 != v.Sha256 || a.Value.Stale || a.Value.State == ArtifactState.Failed)
                return Block(actor, row, "stale:artifact:" + P(id));
        }
        foreach (var done in p.CompletedSteps)
            if (run.Value.Nodes.FirstOrDefault(n => n.NodeId == done) is not { Status: "done" }) return Block(actor, row, "stale:node:" + done);

        // ③ nobody still holds a lease on the run (a lost worker is first dealt with by the task store's Sweep).
        if (run.Value.Nodes.Any(n => n.TaskState is TaskState.Running or TaskState.Paused or TaskState.CancelRequested or TaskState.Verifying))
            return Result<HandoffInfo>.Fail(LeafErrors.HandoffBlocked, "lease_held");

        // ④ the checkpoint is still there.
        if (p.CheckpointRef is { } cp)
        {
            if (!cp.StartsWith("artifact:", StringComparison.Ordinal) || !LeafIds.TryParse<ArtifactId>(cp["artifact:".Length..], out var cid))
                return Result<HandoffInfo>.Fail(LeafErrors.HandoffInvalid, "checkpoint_ref");
            var c = _art.GetArtifact(actor, cid);
            if (!c.Ok || c.Value.Stale || c.Value.State is ArtifactState.Failed or ArtifactState.Staged) return Block(actor, row, "stale:checkpoint");
        }

        // Taken over: unfinished tasks are cancelled and replaced, then the new owner submits what can run.
        var redo = run.Value.Nodes.Where(n => n.Task is not null && n.Status != "done").Select(n => n.NodeId).ToHashSet(StringComparer.Ordinal);
        foreach (var n in run.Value.Nodes.Where(n => redo.Contains(n.NodeId)))
            if (n.TaskState is not (TaskState.Completed or TaskState.Cancelled or TaskState.Superseded or TaskState.Failed))
            {
                var c = _tasks.RequestCancel(actor, n.Task!.Value);
                if (!c.Ok) return Result<HandoffInfo>.Fail(c.Failure!);
            }
        var accepted = _reg.Writing(() =>
        {
            string now = _reg.NowStamp();
            if (Db.Execute("UPDATE handoffs SET state = 'accepted', ended_at = ?, ended_by = ?, ended_type = ?, ended_profile = ? WHERE id = ? AND state = 'open'",
                    now, actor.ActorId, ToolBus.TypeText(actor.Type), profile?.ToString("D"), P(handoff)) != 1)
                return Result<bool>.Fail(LeafErrors.HandoffInvalid, "not_open");
            foreach (var n in run.Value.Nodes.Where(n => redo.Contains(n.NodeId)))
                Db.Execute("UPDATE workflow_node_tasks SET replaced_at = ? WHERE task_id = ? AND replaced_at IS NULL", now, P(n.Task!.Value));
            return Result<bool>.Success(true);
        });
        if (!accepted.Ok) return Result<HandoffInfo>.Fail(accepted.Failure!);
        var next = Advance(actor, row.Run);
        if (!next.Ok) return Result<HandoffInfo>.Fail(next.Failure!);
        return GetHandoff(actor, handoff);
    }

    private Failure? Archived(ProjectId project) =>
        _reg.Reading(() => _reg.ArchivedFailure(project) is { } f ? Result<bool>.Fail(f) : Result<bool>.Success(true)) is { Ok: false } r ? r.Failure : null;

    private Result<HandoffInfo> Block(ActorContext actor, HandoffInfo row, string reason)
    {
        _reg.Writing(() =>
        {
            Db.Execute("UPDATE handoffs SET state = 'blocked', reason = ?, ended_at = ?, ended_by = ?, ended_type = ? WHERE id = ? AND state = 'open'",
                reason, _reg.NowStamp(), actor.ActorId, ToolBus.TypeText(actor.Type), P(row.Id));
            return Result<bool>.Success(true);
        });
        return Result<HandoffInfo>.Fail(LeafErrors.HandoffBlocked, reason);
    }

    /// <summary>Who made it, or a person with Edit, cancels an open handoff.</summary>
    public Result<HandoffInfo> CancelHandoff(ActorContext actor, HandoffId handoff)
    {
        var h = GetHandoff(actor, handoff);
        if (!h.Ok) return h;
        bool maker = actor.ActorId == h.Value.From && actor.Type == h.Value.FromType;
        bool person = actor.Type == ActorType.User && _reg.Reading(() => _reg.Require(actor, h.Value.Project, Permission.Edit, WhenArchived.Allow)).Ok;
        if (!maker && !person) return Result<HandoffInfo>.Fail(LeafErrors.WorkflowState, "not_owner");
        var done = _reg.Writing(() =>
        {
            int n = Db.Execute("UPDATE handoffs SET state = 'cancelled', reason = 'cancelled', ended_at = ?, ended_by = ?, ended_type = ? WHERE id = ? AND state = 'open'",
                _reg.NowStamp(), actor.ActorId, ToolBus.TypeText(actor.Type), P(handoff));
            return n == 1 ? Result<bool>.Success(true) : Result<bool>.Fail(LeafErrors.HandoffInvalid, "not_open");
        });
        return done.Ok ? GetHandoff(actor, handoff) : Result<HandoffInfo>.Fail(done.Failure!);
    }

    /// <summary>Read on the handoff's project; anything else is REGISTRY_NOT_FOUND.</summary>
    public Result<HandoffInfo> GetHandoff(ActorContext actor, HandoffId handoff) => _reg.Reading(() =>
    {
        var rows = Db.Query("SELECT id, project_id, run_id, source_task_id, from_actor, from_type, to_actor, state, reason, snapshot_json, snapshot_sha, created_at, ended_by " +
                            "FROM handoffs WHERE id = ?", P(handoff));
        if (rows.Count == 0 || !LeafIds.TryParse<ProjectId>(rows[0][1], out var project) || !_reg.Require(actor, project, Permission.Read).Ok)
            return Result<HandoffInfo>.Fail(LeafErrors.RegistryNotFound, "handoff");
        return ToHandoff(rows[0]);
    });

    /// <summary>Read: the run's handoffs, oldest first.</summary>
    public Result<IReadOnlyList<HandoffInfo>> ListHandoffs(ActorContext actor, RunId run)
    {
        var info = GetRun(actor, run);
        if (!info.Ok) return Result<IReadOnlyList<HandoffInfo>>.Fail(info.Failure!);
        var ids = _reg.Reading(() => Result<List<string?[]>>.Success(Db.Query("SELECT id FROM handoffs WHERE run_id = ? ORDER BY created_at, id", P(run)))).Value;
        var list = new List<HandoffInfo>();
        foreach (var r in ids)
            if (LeafIds.TryParse<HandoffId>(r[0], out var id) && GetHandoff(actor, id) is { Ok: true } h) list.Add(h.Value);
        return Result<IReadOnlyList<HandoffInfo>>.Success(list);
    }

    private static Result<HandoffInfo> ToHandoff(string?[] r)
    {
        var packet = LeafJson.ReadHandoff(r[9]);
        if (!packet.Ok) return Result<HandoffInfo>.Fail(LeafErrors.HandoffInvalid, packet.Failure!.Code.ToLowerInvariant());
        LeafIds.TryParse<HandoffId>(r[0], out var id);
        LeafIds.TryParse<ProjectId>(r[1], out var project);
        LeafIds.TryParse<RunId>(r[2], out var run);
        LeafIds.TryParse<TaskId>(r[3], out var task);
        return Result<HandoffInfo>.Success(new HandoffInfo(id, project, run, task, r[4]!, ToolBus.ParseType(r[5]), r[6], r[7]!, r[8], packet.Value, r[9]!, r[10]!,
            ProjectRegistry.ParseStampOf(r[11]!), r[12]));
    }

    private static string VersionRef(ArtifactInfo a) => "artifact:" + P(a.Id) + "@" + a.Version.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static bool TryVersionRef(string text, out ArtifactId id, out int version)
    {
        id = default;
        version = 0;
        if (!text.StartsWith("artifact:", StringComparison.Ordinal)) return false;
        int at = text.LastIndexOf('@');
        return at > 9 && LeafIds.TryParse(text[9..at], out id)
            && int.TryParse(text[(at + 1)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out version) && version >= 1;
    }
}
