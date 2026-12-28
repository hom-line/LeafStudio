using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Leaf.Agents;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Search;
using Leaf.Tasks;
using Leaf.Tools;
using Leaf.Workspace;

namespace Leaf.Bridge;

/// <summary>One project on the settings page. <see cref="Until"/>: Leaf Chat may read it until then by its own grant;
/// <see cref="Inherited"/>: a project above it allows it. <see cref="Write"/>: it may add drafts and proposals by its own
/// grant; <see cref="WriteInherited"/>: a project above it allows that.</summary>
public sealed record BridgeProject(ProjectId Id, string Name, string Workspace, int Depth, DateTimeOffset? Until, bool Inherited, bool Cloud, bool Write, bool WriteInherited)
{
    public bool Readable => Until is not null || Inherited;
}

/// <summary>S6.35 (Q4 A): a draft or (<see cref="Proposal"/>) a proposal of Leaf Chat that the person has not decided.
/// <see cref="Outdated"/>: the note changed after the proposal, so it can only be rejected. <see cref="Archived"/>: a draft the
/// person did not want, or Leaf Chat took back. S6.36 (K4, K5 A): or an <see cref="Artifact"/>, or an extraction (<see cref="Run"/>)
/// with results to review; then there is no note.</summary>
public sealed record BridgeWaiting(Guid? Proposal, NoteId Note, ProjectId Project, string ProjectName, string Title, DateTimeOffset At, bool Outdated, bool Archived,
    Guid? Artifact = null, Guid? Run = null);

/// <summary>One row of what Leaf Chat did.</summary>
public sealed record BridgeLogRow(DateTimeOffset At, string Action, string? Project, string Targets, string Model, bool Cloud, string Status, string? Error);

/// <summary>S6.34 (H3, H4, H6 A): the bridge's own connection to the Leaf database. Everything Leaf Chat reads is asked as
/// <see cref="Identity"/> (an agent, with the person's grants); what the settings page changes is asked as the local
/// person. Calls are one at a time.</summary>
public sealed class BridgeStore : IDisposable
{
    /// <summary>Leaf Chat. S6.83 (H1 A): <see cref="As"/> gives the same store for another agent, an AI program (<see cref="Extraction.Program"/>).</summary>
    public static readonly ActorContext Identity = Extraction.LeafChat;
    public static readonly TimeSpan GrantLife = TimeSpan.FromDays(30), LogLife = TimeSpan.FromDays(90), DraftLife = TimeSpan.FromDays(30);
    /// <summary>The drafts, proposals and artifacts of one project that may wait for the person.</summary>
    public const int MaxWaiting = 20;
    private static ActorContext Me => WorkspaceService.LocalUser;

    private readonly object _gate;
    private readonly bool _owns;
    private readonly ProjectRegistry _reg;
    private readonly ArtifactStore _art;
    private readonly TaskStore _tasks;
    private readonly Orchestrator _orch;
    private readonly NoteStore _notes;
    private readonly SearchIndex _index;
    private readonly TimeProvider _clock;
    private bool _indexed;

    private BridgeStore(ProjectRegistry reg, ArtifactStore art, TaskStore tasks, NoteStore notes, SearchIndex index, Orchestrator orch, TimeProvider clock,
        ActorContext? who = null, object? gate = null)
    {
        (_reg, _art, _tasks, _notes, _index, _orch, _clock) = (reg, art, tasks, notes, index, orch, clock);
        (Who, _gate, _owns) = (who ?? Identity, gate ?? new object(), gate is null);
    }

    /// <summary>Whose grants, record and drafts these are.</summary>
    public ActorContext Who { get; }

    /// <summary>S6.83 (H1 A): the same database, one call at a time with this one, asked as <paramref name="who"/>. Disposing it closes nothing.</summary>
    public BridgeStore As(ActorContext who) => new(_reg, _art, _tasks, _notes, _index, _orch, _clock, who, _gate) { DayBytes = DayBytes, DayRuns = DayRuns };

    private Sqlite Db => _reg.Connection;

    /// <summary>Opens the database under <paramref name="leafBase"/> (the one the 專案 page opens).
    /// <paramref name="moreTools"/>: as for the page (leaf.ocr, so that an OCR plan is accepted). No tool runs here.</summary>
    public static Result<BridgeStore> Open(string leafBase, TimeProvider? clock = null, Action<ToolCatalog>? moreTools = null)
    {
        var reg = ProjectRegistry.Open(Path.Combine(leafBase, "catalog", "leaf.sqlite"), clock);
        if (!reg.Ok) return Result<BridgeStore>.Fail(reg.Failure!);
        var art = ArtifactStore.Create(reg.Value, leafBase);
        var tasks = art.Ok ? TaskStore.Create(reg.Value, art.Value) : Result<TaskStore>.Fail(art.Failure!);
        var notes = tasks.Ok ? NoteStore.Create(reg.Value, art.Value, tasks.Value) : Result<NoteStore>.Fail(tasks.Failure!);
        var index = notes.Ok ? SearchIndex.Create(reg.Value) : Result<SearchIndex>.Fail(notes.Failure!);
        var catalog = StandardTools.Catalog();
        moreTools?.Invoke(catalog);
        var bus = index.Ok ? ToolBus.Create(reg.Value, art.Value, tasks.Value, notes.Value, index.Value, catalog, Path.Combine(leafBase, "work")) : Result<ToolBus>.Fail(index.Failure!);
        var orch = bus.Ok ? Orchestrator.Create(reg.Value, art.Value, tasks.Value, bus.Value) : Result<Orchestrator>.Fail(bus.Failure!);
        if (orch.Ok) return Result<BridgeStore>.Success(new BridgeStore(reg.Value, art.Value, tasks.Value, notes.Value, index.Value, orch.Value, clock ?? TimeProvider.System));
        reg.Value.Dispose();
        return Result<BridgeStore>.Fail(orch.Failure!);
    }

    public void Dispose()
    {
        if (_owns) lock (_gate) _reg.Dispose();
    }

    private Result<T> Read<T>(Func<Result<T>> body)
    {
        lock (_gate) return _reg.Reading(body);
    }

    private Result<T> Write<T>(Func<Result<T>> body)
    {
        lock (_gate) return _reg.Writing(body);
    }

    // ------------------------------------------------------------------ the person's side (H3 A)

    private Result<IReadOnlyList<(WorkspaceId Id, string Name)>> Workspaces() => _reg.Reading(() =>
    {
        var list = new List<(WorkspaceId, string)>();
        foreach (var r in Db.Query("SELECT id, name FROM workspaces ORDER BY created_at, id"))
            if (LeafIds.TryParse<WorkspaceId>(r[0], out var id)) list.Add((id, r[1]!));
        return Result<IReadOnlyList<(WorkspaceId, string)>>.Success(list);
    });

    /// <summary>Every project that is not archived.</summary>
    public Result<IReadOnlyList<BridgeProject>> Projects() => Read(() =>
    {
        var spaces = Workspaces();
        if (!spaces.Ok) return Result<IReadOnlyList<BridgeProject>>.Fail(spaces.Failure!);
        var now = _clock.GetUtcNow();
        var until = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        var grants = Grants().Where(g => g.Until > now).ToList();
        foreach (var r in grants)
            if (!until.TryGetValue(r.Project, out var t) || t < r.Until) until[r.Project] = r.Until;
        var write = grants.Where(g => g.Write).Select(g => g.Project).ToHashSet(StringComparer.Ordinal);
        var cloud = Cloud();
        var list = new List<BridgeProject>();
        foreach (var (space, name) in spaces.Value)
        {
            var tree = _reg.ListProjectTree(Me, space);
            if (!tree.Ok) continue;         // not this person's workspace
            var made = new Dictionary<ProjectId, BridgeProject>();
            foreach (var p in tree.Value)
            {
                var above = p.ParentId is { } parent ? made.GetValueOrDefault(parent) : null;
                string id = LeafIds.Format(p.Id);
                list.Add(made[p.Id] = new BridgeProject(p.Id, p.Name, name, above is null ? 0 : above.Depth + 1,
                    until.TryGetValue(id, out var t) ? t : null, above?.Readable == true, cloud.Contains(id),
                    write.Contains(id), above is { Write: true } or { WriteInherited: true }));
            }
        }
        return Result<IReadOnlyList<BridgeProject>>.Success(list);
    });

    private List<(string Project, DateTimeOffset Until, bool Write)> Grants() =>
        [.. Db.Query("SELECT project_id, expires_at, actions FROM project_grants WHERE actor_type = 'agent' AND actor_id = ? AND revoked_at IS NULL", Who.ActorId)
            .Select(r => (r[0]!, ProjectRegistry.ParseStampOf(r[1]!), r[2] == "edit"))];

    private HashSet<string> Cloud() =>
        [.. Db.Query("SELECT project_id FROM agent_projects WHERE actor_id = ? AND cloud_allowed = 1", Who.ActorId).Select(r => r[0]!)];

    /// <summary>可以讀取: a grant for 30 days on the project and those below it (again: 30 days from now, and 可以寫草稿和提案 stays as it
    /// is). Off: revoked, with everything else, for the projects below it too (S6.35: one of those may have a grant of its own, from
    /// its own 可以寫草稿和提案); that works in an archived project too.</summary>
    public Result<bool> SetRead(ProjectId project, bool on) => SetGrant(project, on, write: false);

    /// <summary>S6.35 (Q2 A) 可以寫草稿和提案: 30 days from now, on the project and those below it; only where Leaf Chat may already read.
    /// Off: it can still read, until the same day.</summary>
    public Result<bool> SetWrite(ProjectId project, bool on)
    {
        if (on) return Project(project, false).Project is null ? Result<bool>.Fail(LeafErrors.RegistryAccessDenied, "read") : SetGrant(project, true, write: true);
        return Write(() =>
        {
            var need = _reg.Require(Me, project, Permission.Manage, WhenArchived.Allow);
            if (!need.Ok) return Result<bool>.Fail(need.Failure!);
            Db.Execute("UPDATE project_grants SET actions = 'read' WHERE project_id = ? AND actor_type = 'agent' AND actor_id = ? AND revoked_at IS NULL",
                LeafIds.Format(project), Who.ActorId);
            return Result<bool>.Success(true);
        });
    }

    private Result<bool> SetGrant(ProjectId project, bool on, bool write)
    {
        lock (_gate)
        {
            string keep = "";
            if (on)
            {
                var had = _reg.Reading(() => Result<bool>.Success(Grants().Any(g => g.Write && g.Until > _clock.GetUtcNow() && g.Project == LeafIds.Format(project))));
                if (!had.Ok) return had;
                var made = _reg.Grant(Me, project, Who, write || had.Value ? GrantAccess.Edit : GrantAccess.Read, _clock.GetUtcNow() + GrantLife);
                if (!made.Ok) return Result<bool>.Fail(made.Failure!);
                keep = LeafIds.Format(made.Value.Id);
            }
            return _reg.Writing(() =>
            {
                var need = _reg.Require(Me, project, Permission.Manage, WhenArchived.Allow);
                if (!need.Ok) return Result<bool>.Fail(need.Failure!);
                string now = _reg.NowStamp(), id = LeafIds.Format(project);
                Db.Execute("UPDATE project_grants SET revoked_at = ? WHERE project_id = ? AND actor_type = 'agent' AND actor_id = ? AND revoked_at IS NULL AND id <> ?",
                    now, id, Who.ActorId, keep);
                if (!on)
                {
                    const string below = "WITH RECURSIVE b(id) AS (SELECT ? UNION SELECT p.id FROM projects p JOIN b ON p.parent_project_id = b.id) ";
                    Db.Execute(below + "UPDATE project_grants SET revoked_at = ? WHERE project_id IN (SELECT id FROM b) AND actor_type = 'agent' AND actor_id = ? AND revoked_at IS NULL",
                        id, now, Who.ActorId);
                    Db.Execute(below + "UPDATE agent_projects SET cloud_allowed = 0, updated_at = ? WHERE project_id IN (SELECT id FROM b) AND actor_id = ?", id, now, Who.ActorId);
                }
                return Result<bool>.Success(true);
            });
        }
    }

    /// <summary>允許雲端模型: this project only, never the ones below it.</summary>
    public Result<bool> SetCloud(ProjectId project, bool on) => Write(() =>
    {
        // turning it off always works, in an archived project too
        var need = _reg.Require(Me, project, Permission.Manage, on ? WhenArchived.Refuse : WhenArchived.Allow);
        if (!need.Ok) return Result<bool>.Fail(need.Failure!);
        Db.Execute("INSERT OR REPLACE INTO agent_projects (project_id, actor_id, cloud_allowed, updated_at) VALUES (?, ?, ?, ?)",
            LeafIds.Format(project), Who.ActorId, on ? 1 : 0, _reg.NowStamp());
        return Result<bool>.Success(true);
    });

    /// <summary>全部撤銷: every grant and every cloud permission ends now.</summary>
    public Result<bool> RevokeAll() => Write(() =>
    {
        string now = _reg.NowStamp();
        Db.Execute("UPDATE project_grants SET revoked_at = ? WHERE actor_type = 'agent' AND actor_id = ? AND revoked_at IS NULL", now, Who.ActorId);
        Db.Execute("UPDATE agent_projects SET cloud_allowed = 0, updated_at = ? WHERE actor_id = ?", now, Who.ActorId);
        return Result<bool>.Success(true);
    });

    // ------------------------------------------------------------------ the record (H6 A)

    /// <summary><see cref="Outside"/>: S6.83, an AI program outside Leaf Studio: its model may be anywhere (written as cloud), and what the person
    /// gave it holds for it whatever its model is.</summary>
    internal sealed record ActionStart(Guid Invocation, Guid Pairing, string? Project, string Action, string InputHmac, string Targets, string Model, bool Cloud, bool ByUser,
        bool Outside = false);

    /// <summary>Written before the action; <paramref name="denied"/>: it ends here.</summary>
    internal Result<Guid> Begin(ActionStart a, string? denied = null) => Write(() =>
    {
        var id = Guid.CreateVersion7();
        string now = _reg.NowStamp();
        Db.Execute("INSERT INTO agent_actions (id, invocation_id, created_at, actor_id, pairing_id, project_id, action_id, risk, input_hmac, targets, model_id, " +
                   "model_location, user_initiated, status, error_code, finished_at) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
            id.ToString("D"), a.Invocation.ToString("D"), now, Who.ActorId, a.Pairing.ToString("D"), a.Project, a.Action, BridgeContract.Risk(a.Action),
            a.InputHmac, a.Targets, a.Model, a.Cloud ? "cloud" : "local", a.ByUser ? 1 : 0, denied is null ? "started" : "denied", denied, denied is null ? null : now);
        return Result<Guid>.Success(id);
    });

    internal Result<bool> End(Guid id, string status, string? error) => Write(() =>
    {
        Db.Execute("UPDATE agent_actions SET status = ?, error_code = ?, finished_at = ? WHERE id = ? AND status = 'started'", status, error, _reg.NowStamp(), id.ToString("D"));
        return Result<bool>.Success(true);
    });

    /// <summary>S6.35: what this pairing already made with this invocation ID, or null.</summary>
    internal (string Hmac, string Project, string Targets, string Model)? Done(Guid pairing, Guid invocation)
    {
        var found = Read(() => Result<IReadOnlyList<string?[]>>.Success(Db.Query("SELECT input_hmac, project_id, targets, model_id FROM agent_actions " +
            "WHERE invocation_id = ? AND pairing_id = ? AND status = 'succeeded' AND action_id IN ('note.create_draft', 'note.propose', 'artifact.save', 'extract.start', 'image.remove_background', 'pdf.merge') " +
            "AND (targets LIKE '%draft:%' OR targets LIKE '%proposal:%' OR targets LIKE '%artifact:%' OR targets LIKE '%run:%')", invocation.ToString("D"), pairing.ToString("D"))));        // not a dry run
        if (!found.Ok) throw new BridgeActions.Stop(BridgeFault.Of(found.Failure!));
        return found.Value.Count == 0 ? null : (found.Value[0][0]!, found.Value[0][1]!, found.Value[0][2]!, found.Value[0][3]!);
    }

    /// <summary>S6.35: one transaction for what Leaf Chat adds and the end of its row: both or nothing. Here, where nothing can come
    /// between, it is checked once more that the pairing and the permission are still there, and (<paramref name="adds"/>) that
    /// the same call was not finished meanwhile and not too much waits already.</summary>
    internal void Commit(Guid row, ActionStart a, ProjectId project, bool adds, Func<bool> current, Action body)
    {
        lock (_gate)
        {
            var done = _reg.Together(() =>
            {
                if (!current()) throw new BridgeActions.Stop(new BridgeFault(BridgeFault.Revoked));
                if (Project(project, a.Cloud && !a.Outside).Fault is { } closed) throw new BridgeActions.Stop(closed);
                if (!Editable(project)) throw new BridgeActions.Stop(NoWrite);
                if (adds && Done(a.Pairing, a.Invocation) is not null) throw new BridgeActions.Stop(new BridgeFault(BridgeFault.RateLimit, "at_once", true));
                if (adds && WaitingIn(project) >= MaxWaiting) throw new BridgeActions.Stop(new BridgeFault(BridgeFault.Full, "project"));
                body();
                if (Db.Execute("UPDATE agent_actions SET status = 'succeeded', finished_at = ? WHERE id = ? AND status = 'started'", _reg.NowStamp(), row.ToString("D")) != 1)
                    throw new BridgeActions.Stop(new BridgeFault(BridgeFault.Audit));
                return Result<bool>.Success(true);
            });
            if (!done.Ok) throw new BridgeActions.Stop(BridgeFault.Of(done.Failure!));
        }
    }

    /// <summary>S6.37: how the request with this invocation ID ended, when the person was asked; "started": it did not come to an end.</summary>
    internal (string Hmac, string Status, string? Error)? Asked(Guid pairing, Guid invocation)
    {
        var found = Read(() => Result<IReadOnlyList<string?[]>>.Success(Db.Query("SELECT input_hmac, status, error_code FROM agent_actions WHERE invocation_id = ? AND pairing_id = ? AND risk = 'R3' " +
            "AND (targets LIKE '%\"files:%' OR targets LIKE '%\"export:%') ORDER BY created_at DESC LIMIT 1", invocation.ToString("D"), pairing.ToString("D"))));
        if (!found.Ok) throw new BridgeActions.Stop(BridgeFault.Of(found.Failure!));
        return found.Value.Count == 0 ? null : (found.Value[0][0]!, found.Value[0][1]!, found.Value[0][2]);
    }

    /// <summary>S6.37 (Y6 A): what Leaf Chat may put on the disk in one project within 24 hours; what was taken back counts too. Tests make them smaller.</summary>
    internal long DayBytes { get; set; } = 100L << 20;
    internal int DayRuns { get; set; } = 50;

    private string DayAgo => ProjectRegistry.StampOf(_clock.GetUtcNow() - TimeSpan.FromDays(1));

    private long SavedToday(ProjectId project) => long.Parse(Db.Scalar("SELECT coalesce(sum(byte_length), 0) FROM artifacts WHERE created_by = ? AND project_id = ? AND created_at > ?",
        Who.ActorId, LeafIds.Format(project), DayAgo)!, CultureInfo.InvariantCulture);

    private bool RunsFull(ProjectId project) => int.Parse(Db.Scalar("SELECT count(*) FROM workflow_runs WHERE started_by = ? AND started_by_type = 'agent' AND project_id = ? AND created_at > ?",
        Who.ActorId, LeafIds.Format(project), DayAgo)!, CultureInfo.InvariantCulture) >= DayRuns;

    private static readonly BridgeFault Today = new(BridgeFault.RateLimit, "day");

    internal static readonly BridgeFault NoWrite = BridgeFault.Of(new Failure(LeafErrors.RegistryAccessDenied, "edit"));

    /// <summary>可以寫草稿和提案, here or above. The caller has asked <see cref="Project"/>.</summary>
    internal bool Editable(ProjectId project) => Read(() => _reg.PermissionOn(Who, project)) is { Ok: true, Value: >= Permission.Edit };

    /// <summary>A new AI draft, with an ID the record already has. Only inside <see cref="Commit"/>.</summary>
    internal Result<NoteInfo> AddDraft(ProjectId project, NoteId id, string title, BlockDocument document) =>
        _notes.CreateNote(Who, project, title, Lifecycle.GeneratedDraft, document, generatedBy: Who.ActorId, newId: id);

    /// <summary>A proposal for the person; the note stays as it is. Only inside <see cref="Commit"/>.</summary>
    internal Result<ProposalInfo> AddProposal(NoteId note, int revision, BlockDocument document, Guid id) => _notes.Propose(Who, note, revision, document, id);

    /// <summary>S6.36 (K3 A): a new artifact that waits for the person, never a new version of another one. Only inside
    /// <see cref="Commit"/>: when that fails, at most a file without a record is left, which the store's repair knows.</summary>
    internal Failure? AddArtifact(ProjectId project, ArtifactId id, string name, string mediaType, string text, IReadOnlyList<ProvenanceLink> from)
    {
        using var content = new MemoryStream(Encoding.UTF8.GetBytes(text));
        return AddArtifact(project, id, name, mediaType, content, from);
    }

    /// <summary>S6.38: a picture or a PDF that came in pieces; the same rules and the same daily limit (U5 A).</summary>
    internal Failure? AddArtifact(ProjectId project, ArtifactId id, string name, string mediaType, Stream content, IReadOnlyList<ProvenanceLink> from)
    {
        if (SavedToday(project) + content.Length > DayBytes) throw new BridgeActions.Stop(Today);
        var staged = _art.Stage(Who, project, new StageRequest(name, mediaType, content, Provenance: from, NewId: id));
        return staged.Ok ? _art.Finalize(Who, id, reviewRequired: true).Failure : staged.Failure;
    }

    // ------------------------------------------------------------------ extractions (S6.36, K5 A)

    /// <summary>The name of Leaf Chat's role in a project (the person may make another one, leaf-chat-…).</summary>
    public const string RoleName = "leaf-chat";

    /// <summary>A run of Leaf Chat, one at a time in a project. Its role allows only the two tools of an extraction; it is made the first time
    /// (the person allowed the writing), and never again once the person disabled it. Only inside <see cref="Commit"/>.</summary>
    internal Failure? AddRun(ProjectId project, RunId id, string planJson)
    {
        if (RunsFull(project)) throw new BridgeActions.Stop(Today);
        var ready = Ready(project);
        if (!ready.Ok) return ready.Failure;
        var role = ready.Value.Role;
        if (role is null)
        {
            var made = _orch.CreateProfile(Me, project, RoleName, "Leaf Chat", Extraction.Tools);
            if (!made.Ok) return made.Failure;
            role = made.Value;
        }
        var plan = Plan.Parse(planJson);
        return plan.Ok ? _orch.Start(Who, project, plan.Value, role.Id, id).Failure : plan.Failure;
    }

    /// <summary>Whether a run would be accepted now: asked before the PDF is copied, and again inside the transaction.</summary>
    internal BridgeFault? CannotRun(ProjectId project)
    {
        bool full = false, today = false;
        var ready = Read(() =>
        {
            full = WaitingIn(project) >= MaxWaiting;
            today = RunsFull(project);
            return Ready(project);
        });
        return full ? new BridgeFault(BridgeFault.Full, "project") : today ? Today : ready.Ok ? null : BridgeFault.Of(ready.Failure!);
    }

    /// <summary>The role to use, if there is one already.</summary>
    private Result<(ProfileInfo? Role, int Roles)> Ready(ProjectId project)
    {
        foreach (var r in Db.Query("SELECT id FROM workflow_runs WHERE project_id = ? AND started_by = ? AND started_by_type = 'agent' AND cancelled_at IS NULL ORDER BY created_at DESC, id DESC LIMIT 100",
                     LeafIds.Format(project), Who.ActorId))
            if (_orch.GetRun(Who, RunId.FromGuid(Guid.Parse(r[0]!))) is { Ok: true, Value.State: "running" or "waiting_review" })
                return Result<(ProfileInfo?, int)>.Fail(LeafErrors.TaskResourceBusy, "one_extraction");
        var all = _orch.ListProfiles(Me, project);
        if (!all.Ok) return Result<(ProfileInfo?, int)>.Fail(all.Failure!);
        var roles = all.Value.Where(p => p.Name == RoleName || p.Name.StartsWith(RoleName + "-", StringComparison.Ordinal)).ToList();
        var role = roles.FirstOrDefault(p => !p.Disabled && Extraction.Tools.All(p.Tools.Contains));
        return role is null && roles.Count > 0 ? Result<(ProfileInfo?, int)>.Fail(LeafErrors.AgentProfileDenied, "profile_disabled") : Result<(ProfileInfo?, int)>.Success((role, roles.Count));
    }

    internal Result<RunInfo> Run(ProjectId project, RunId id)
    {
        var run = Read(() => _orch.GetRun(Who, id));
        return run.Ok && run.Value.Project != project ? Result<RunInfo>.Fail(LeafErrors.RegistryNotFound, "run") : run;
    }

    internal Result<(TaskInfo Task, IReadOnlyList<StepInfo> Steps)> Task(ProjectId project, TaskId id) => Read(() =>
    {
        var task = _tasks.GetTask(Who, id);
        if (!task.Ok || task.Value.ProjectId != project) return Result<(TaskInfo, IReadOnlyList<StepInfo>)>.Fail(task.Failure ?? new Failure(LeafErrors.RegistryNotFound, "task"));
        var steps = _tasks.GetSteps(Who, id);
        return steps.Ok ? Result<(TaskInfo, IReadOnlyList<StepInfo>)>.Success((task.Value, steps.Value)) : Result<(TaskInfo, IReadOnlyList<StepInfo>)>.Fail(steps.Failure!);
    });

    /// <summary>This pairing started the run.</summary>
    internal bool Started(Guid pairing, RunId run) => Read(() => Result<bool>.Success(Db.Scalar(
        "SELECT 1 FROM agent_actions WHERE pairing_id = ? AND action_id = 'extract.start' AND status = 'succeeded' AND instr(targets, ?) > 0 LIMIT 1",
        pairing.ToString("D"), "run:" + LeafIds.Format(run)) is not null)) is { Ok: true, Value: true };

    /// <summary>Only inside <see cref="Commit"/>.</summary>
    internal Failure? CancelRun(RunId run) => _orch.Cancel(Who, run).Failure;

    /// <summary>Which results of Leaf Chat's extractions wait for the person (the tasks' IDs): they come while the worker works, without a
    /// call. Not only how many: two pages can be approved and the next two be done between two looks.</summary>
    public Result<string> Reviews() => Read(() => Result<string>.Success(string.Join(",", Db.Query("SELECT t.id" + Runs + " ORDER BY t.id", Who.ActorId).Select(r => r[0]))));

    /// <summary>Takes back what nobody has decided or changed. Only inside <see cref="Commit"/>.</summary>
    internal Failure? TakeBack(string kind, Guid id) => kind switch
    {
        "draft" => _notes.ArchiveDraft(Who, NoteId.FromGuid(id)).Failure,
        "proposal" => _notes.WithdrawProposal(Who, id).Failure,
        "artifact" => _art.RefuseArtifact(Who, ArtifactId.FromGuid(id)).Failure,
        _ => CancelRun(RunId.FromGuid(id)),
    };

    internal bool TakenBack(Guid pairing, string targets) => Read(() => Result<bool>.Success(Db.Scalar(
        "SELECT 1 FROM agent_actions WHERE pairing_id = ? AND action_id = ? AND targets = ? AND status = 'succeeded' LIMIT 1",
        pairing.ToString("D"), BridgeContract.Undo, targets) is not null)) is { Ok: true, Value: true };

    // ------------------------------------------------------------------ what waits for the person (S6.35 Q3, Q4 A)

    private const string Drafts = " FROM notes n WHERE n.lifecycle = 'generated_draft' AND n.created_by = ?",
        Proposals = " FROM note_proposals q JOIN notes n ON n.id = q.note_id WHERE q.state = 'open' AND n.archived_at IS NULL AND q.proposed_by = ? AND q.proposed_by_type = 'agent'",
        Saved = " FROM artifacts a WHERE a.state = 'review_required' AND a.created_by = ?",
        Runs = " FROM workflow_runs r JOIN workflow_node_tasks k ON k.run_id = r.id AND k.replaced_at IS NULL JOIN tasks t ON t.id = k.task_id AND t.state = 'needs_review' " +
               "WHERE r.started_by = ? AND r.started_by_type = 'agent' AND r.cancelled_at IS NULL";

    private int WaitingIn(ProjectId project)
    {
        string id = LeafIds.Format(project);
        return int.Parse(Db.Scalar("SELECT (SELECT count(*)" + Drafts + " AND n.archived_at IS NULL AND n.project_id = ?) + (SELECT count(*)" + Proposals + " AND n.project_id = ?) + " +
            "(SELECT count(*)" + Saved + " AND a.project_id = ? AND a.id NOT IN " + Schema.Refused + ")", Who.ActorId, id, Who.ActorId, id, Who.ActorId, id)!, CultureInfo.InvariantCulture);
    }

    /// <summary>What Leaf Chat made and the person has not decided, and the drafts and artifacts refused in the last 30 days; the newest first. Not those of archived projects.</summary>
    public Result<IReadOnlyList<BridgeWaiting>> Waiting() => Read(() =>
    {
        var projects = Projects();
        if (!projects.Ok) return Result<IReadOnlyList<BridgeWaiting>>.Fail(projects.Failure!);
        var names = projects.Value.ToDictionary(p => LeafIds.Format(p.Id), StringComparer.Ordinal);
        var list = new List<BridgeWaiting>();
        foreach (var r in Db.Query("SELECT n.id, n.project_id, n.title, coalesce(n.archived_at, n.created_at), n.archived_at" + Drafts + " AND (n.archived_at IS NULL OR n.archived_at >= ?)",
                     Who.ActorId, ProjectRegistry.StampOf(_clock.GetUtcNow() - DraftLife)))
            if (names.TryGetValue(r[1]!, out var p))
                list.Add(new BridgeWaiting(null, NoteId.FromGuid(Guid.Parse(r[0]!)), p.Id, p.Name, r[2]!, ProjectRegistry.ParseStampOf(r[3]!), false, r[4] is not null));
        foreach (var r in Db.Query("SELECT n.id, n.project_id, n.title, q.created_at, q.id, q.base_number <> n.revision" + Proposals, Who.ActorId))
            if (names.TryGetValue(r[1]!, out var p))
                list.Add(new BridgeWaiting(Guid.Parse(r[4]!), NoteId.FromGuid(Guid.Parse(r[0]!)), p.Id, p.Name, r[2]!, ProjectRegistry.ParseStampOf(r[3]!), r[5] == "1", false));
        foreach (var r in Db.Query("SELECT a.id, a.project_id, a.file_name, a.created_at, (SELECT max(e.at) FROM artifact_events e WHERE e.artifact_id = a.id AND e.detail = 'refused' AND a.id IN " +
                                   Schema.Refused + ")" + Saved, Who.ActorId))
            if (names.TryGetValue(r[1]!, out var p) && (r[4] is null || ProjectRegistry.ParseStampOf(r[4]!) >= _clock.GetUtcNow() - DraftLife))
                list.Add(new BridgeWaiting(null, default, p.Id, p.Name, r[2]!, ProjectRegistry.ParseStampOf(r[4] ?? r[3]!), false, r[4] is not null, Artifact: Guid.Parse(r[0]!)));
        foreach (var r in Db.Query("SELECT DISTINCT r.id, r.project_id, r.created_at, r.plan_json" + Runs, Who.ActorId))
            if (names.TryGetValue(r[1]!, out var p))
                list.Add(new BridgeWaiting(null, default, p.Id, p.Name, SourceOf(r[3]!), ProjectRegistry.ParseStampOf(r[2]!), false, false, Run: Guid.Parse(r[0]!)));
        return Result<IReadOnlyList<BridgeWaiting>>.Success([.. list.OrderByDescending(w => w.At).ThenByDescending(w => w.Proposal ?? w.Artifact ?? w.Run ?? w.Note.Value)]);
    });

    /// <summary>The file an extraction reads.</summary>
    private string SourceOf(string plan)
    {
        string snapshot = ((string?)JsonNode.Parse(plan)?["nodes"]?[0]?["inputs"]?[0] ?? "").Replace("artifact:", "", StringComparison.Ordinal);
        return Db.Scalar("SELECT s.relative_path FROM provenance p JOIN sources s ON s.id = p.source_id WHERE p.artifact_id = ? LIMIT 1", snapshot) ?? "PDF";
    }

    /// <summary>不採用: the person does not want the draft; it can be brought back for 30 days.</summary>
    public Result<bool> Refuse(NoteId draft) => Person(() => _notes.ArchiveDraft(Me, draft));

    /// <summary>取回.</summary>
    public Result<bool> Restore(NoteId draft) => Person(() => _notes.RestoreDraft(Me, draft));

    /// <summary>取回 an artifact.</summary>
    public Result<bool> Restore(ArtifactId artifact) => Person(() => _art.RestoreArtifact(Me, artifact));

    private Result<bool> Person<T>(Func<Result<T>> call)
    {
        lock (_gate) return call() is { Ok: false } r ? Result<bool>.Fail(r.Failure!) : Result<bool>.Success(true);
    }

    /// <summary>Removes what is older than 90 days.</summary>
    public Result<int> Tidy() => Write(() =>
        Result<int>.Success(Db.Execute("DELETE FROM agent_actions WHERE created_at < ?", ProjectRegistry.StampOf(_clock.GetUtcNow() - LogLife))));

    /// <summary>The newest first; only this store's agent (S6.83: Leaf Chat's record does not show what the AI programs did).</summary>
    public Result<IReadOnlyList<BridgeLogRow>> Log(int max = 200) => Read(() => Result<IReadOnlyList<BridgeLogRow>>.Success(
        [.. Db.Query("SELECT a.created_at, a.action_id, p.name, a.targets, a.model_id, a.model_location, a.status, a.error_code FROM agent_actions a " +
                     "LEFT JOIN projects p ON p.id = a.project_id WHERE a.actor_id = ? AND a.created_at >= ? ORDER BY a.created_at DESC, a.rowid DESC LIMIT ?",
                Who.ActorId, ProjectRegistry.StampOf(_clock.GetUtcNow() - LogLife), max)
            .Select(r => new BridgeLogRow(ProjectRegistry.ParseStampOf(r[0]!), r[1]!, r[2], r[3]!, r[4]!, r[5] == "cloud", r[6]!, r[7]))]));

    // ------------------------------------------------------------------ Leaf Chat's side (H4 A)

    /// <summary>The projects Leaf Chat may read now: granted, not expired, not archived (nor one above), and for a cloud model
    /// allowed for that too. Everything below asks this first.</summary>
    internal Result<IReadOnlyDictionary<ProjectId, ProjectInfo>> Allowed(bool cloud) => Read(() =>
    {
        var spaces = Workspaces();
        if (!spaces.Ok) return Result<IReadOnlyDictionary<ProjectId, ProjectInfo>>.Fail(spaces.Failure!);
        var ok = cloud ? Cloud() : null;
        var all = new Dictionary<ProjectId, ProjectInfo>();
        foreach (var (space, _) in spaces.Value)
            if (_reg.ListProjectTree(Who, space) is { Ok: true } tree)
                foreach (var p in tree.Value.Where(p => ok is null || ok.Contains(LeafIds.Format(p.Id)))) all[p.Id] = p;
        return Result<IReadOnlyDictionary<ProjectId, ProjectInfo>>.Success(all);
    });

    /// <summary>S6.54 (agy #4): the projects project_list gives a local model now, by id and name; none when the store cannot be read.</summary>
    public IReadOnlyList<(Guid Id, string Name)> ChatProjects() =>
        Allowed(false) is { Ok: true } all ? [.. all.Value.Values.Select(p => (p.Id.Value, p.Name))] : [];

    /// <summary>The project, REGISTRY_NOT_FOUND, or (readable, but not by a cloud model) BRIDGE_CLOUD_DENIED.</summary>
    internal (ProjectInfo? Project, BridgeFault? Fault) Project(ProjectId id, bool cloud)
    {
        var now = Allowed(cloud);
        if (!now.Ok) return (null, BridgeFault.Of(now.Failure!));
        if (now.Value.TryGetValue(id, out var p)) return (p, null);
        return (null, cloud && Allowed(false) is { Ok: true } local && local.Value.ContainsKey(id)
            ? new BridgeFault(BridgeFault.CloudDenied, "project") : BridgeFault.Of(new Failure(LeafErrors.RegistryNotFound, "project")));
    }

    internal WorkspaceId? WorkspaceOf(ProjectInfo p, out string name)
    {
        var ws = Read(() => _reg.GetWorkspace(Who, p.WorkspaceId));
        name = ws.Ok ? ws.Value.Name : "";
        return ws.Ok ? p.WorkspaceId : null;
    }

    internal Result<IReadOnlyList<RootInfo>> Roots(ProjectId project) => Read(() => _reg.ListRoots(Who, project));

    /// <summary>S6.39 (S5 A): the Skills Leaf Chat sees in a project it may read, for the settings page. The folders are read outside the
    /// database's lock.</summary>
    public Result<ChatSkillList> Skills(ProjectId project)
    {
        var roots = CheckedRoots(project);
        return roots.Ok ? Result<ChatSkillList>.Success(ChatSkills.List(roots.Value)) : Result<ChatSkillList>.Fail(roots.Failure!);
    }

    /// <summary>S6.39, after agy's review (S6.40 uses it too): a project's folders as the registry checks them before they are read (a local drive, the same path, no
    /// link on the way, which a folder may have become since it was registered); one that is not is left out.</summary>
    internal Result<IReadOnlyList<RootInfo>> CheckedRoots(ProjectId project) => Read(() =>
    {
        var all = _reg.ListRoots(Who, project);
        if (!all.Ok) return all;
        return Result<IReadOnlyList<RootInfo>>.Success([.. all.Value.Select(r => _reg.ResolveRoot(Who, r.Id)).Where(r => r.Ok).Select(r => r.Value)]);
    });

    internal Result<IReadOnlyList<(string Id, string Type, string State)>> Running(ProjectId project) => Read(() =>
    {
        var need = _reg.Require(Who, project, Permission.Read);
        return !need.Ok ? Result<IReadOnlyList<(string, string, string)>>.Fail(need.Failure!)
            : Result<IReadOnlyList<(string, string, string)>>.Success([.. Db.Query("SELECT id, task_type, state FROM tasks WHERE project_id = ? " +
                "AND state NOT IN ('completed', 'failed', 'cancelled', 'superseded') ORDER BY id DESC LIMIT 20", LeafIds.Format(project)).Select(r => (r[0]!, r[1]!, r[2]!))]);
    });

    /// <summary>The note, when it is in <paramref name="project"/> and not archived.</summary>
    internal Result<NoteInfo> Note(ProjectId project, NoteId id)
    {
        var note = Read(() => _notes.GetNote(Who, id));
        return note.Ok && (note.Value.ProjectId != project || note.Value.Archived) ? Result<NoteInfo>.Fail(LeafErrors.RegistryNotFound, "note") : note;
    }

    internal Result<BlockDocument> Revision(NoteId id, int number) => Read(() => _notes.GetRevision(Who, id, number));

    internal Result<IReadOnlyList<NoteInfo>> Notes(ProjectId project) => Read(() => _notes.ListNotes(Who, project));

    /// <summary>A project's published artifacts and the newest version of its registered sources.</summary>
    internal Result<IReadOnlyList<ContentItem>> Content(ProjectId project) => Read(() =>
    {
        var need = _reg.Require(Who, project, Permission.Read);
        if (!need.Ok) return Result<IReadOnlyList<ContentItem>>.Fail(need.Failure!);
        var list = new List<ContentItem>();
        void Add(SearchKind kind, string sql)
        {
            foreach (var r in Db.Query(sql, LeafIds.Format(project)))
                list.Add(new ContentItem(kind, Guid.Parse(r[0]!), project, need.Value.Name, r[1]!, r[2]!, r[3]!.ToLowerInvariant(),
                    long.Parse(r[4]!, CultureInfo.InvariantCulture), r[5] == "approved", r[6]!, r[7] == "1"));
        }
        Add(SearchKind.Source, "SELECT s.id, s.relative_path, s.media_type, s.sha256, s.byte_length, '', s.observed_at, '0' FROM sources s WHERE s.project_id = ? AND " +
            "s.version = (SELECT max(version) FROM sources t WHERE t.root_id = s.root_id AND t.relative_path = s.relative_path) AND NOT " + Schema.Cancelled("s") +
            " ORDER BY s.relative_path, s.id");
        Add(SearchKind.Artifact, "SELECT id, file_name, media_type, sha256, byte_length, state, coalesce(finalized_at, created_at), " +
            "CASE WHEN created_by = '" + Who.ActorId + "' THEN '1' ELSE '0' END FROM artifacts WHERE project_id = ? " +
            "AND state IN ('ready', 'review_required', 'approved') AND id NOT IN " + Schema.Refused + " ORDER BY file_name, id");
        return Result<IReadOnlyList<ContentItem>>.Success(list);
    });

    /// <summary>S6.46 (K3 A): the passages of the knowledge base; the index is built first when it is empty, as for <see cref="Search"/>.</summary>
    internal Result<KnowledgePage> Retrieve(ProjectId project, string query, KnowledgeOptions options, TextCache? texts)
    {
        lock (_gate)
        {
            Indexed();
            return _index.Retrieve(Who, project, query, options, texts);
        }
    }

    /// <summary>S6.46 (K7 A, agy #7): what counts in the knowledge base of a project open to Leaf Chat now (granted, not expired, not archived);
    /// REGISTRY_NOT_FOUND otherwise.</summary>
    public Result<KnowledgeCount> CountKnowledge(ProjectId project)
    {
        if (!MayRead(project)) return Result<KnowledgeCount>.Fail(LeafErrors.RegistryNotFound, "project");
        lock (_gate) return _index.CountKnowledge(Who, project);
    }

    /// <summary>agy S6.46 #7: the project is open to Leaf Chat on this computer now (granted, not expired, not archived).</summary>
    public bool MayRead(ProjectId project) => Project(project, false).Fault is null;

    private void Indexed()
    {
        if (_indexed) return;
        _indexed = true;
        // as the 專案 page does: an empty index is built (it is only a cache)
        var empty = _reg.Reading(() => Result<bool>.Success(Db.Scalar("SELECT count(*) FROM search_docs") == "0"));
        if (empty is { Ok: true, Value: true }) _ = _index.Rebuild(Me);
    }

    internal Result<SearchPage> Search(ProjectId project, string query, int offset, int limit)
    {
        lock (_gate)
        {
            Indexed();
            return _index.Search(Who, query, new SearchOptions(project, null, false, offset, limit));
        }
    }

    /// <summary>The note as Markdown. A link to another note is its text only.</summary>
    public static string Markdown(BlockDocument document)
    {
        var text = new StringBuilder();
        foreach (var b in document.Blocks)
        {
            string one = b.IsUnknown ? "" : b.Kind switch
            {
                "code" => BlockCopy.CopyAs(b, CopyFormat.FencedMarkdown) is { Ok: true } c ? c.Value : "",
                "formula" => BlockCopy.CopyAs(b, CopyFormat.Latex) is { Ok: true } f ? "$$" + f.Value + "$$" : "",
                "graph" => BlockCopy.CopyAs(b, CopyFormat.Mermaid) is { Ok: true } g ? "```mermaid\n" + g.Value.TrimEnd() + "\n```" : "",
                _ => BlockCopy.CopyAs(b, CopyFormat.Markdown) is { Ok: true } m ? m.Value : SearchText.BlockText(b),
            };
            if (one.Trim().Length == 0) continue;
            if (text.Length > 0) text.Append("\n\n");
            text.Append(one.TrimEnd());
        }
        return text.ToString();
    }

    /// <summary>The stored blocks (leaf.note/1), as many whole ones as fit.</summary>
    internal static (string Json, bool Whole) Blocks(BlockDocument document, int max)
    {
        string all = DocumentJson.Write(document);
        if (all.Length <= max) return (all, true);
        var blocks = ((JsonArray)JsonNode.Parse(all)!["blocks"]!).Select(b => BridgeContract.Text(b!)).ToList();
        var some = new StringBuilder("{\"schema\":\"" + DocumentJson.Schema + "\",\"blocks\":[");
        for (int i = 0; i < blocks.Count && some.Length + blocks[i].Length + 3 <= max; i++) some.Append(i == 0 ? "" : ",").Append(blocks[i]);
        return (some.Append("]}").ToString(), false);
    }
}
