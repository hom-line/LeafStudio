using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Artifacts;

/// <summary>S6.24 (spec _handoff/S6_24_SOURCE_CANCEL_SPEC_zh_TW.md, ADR-0041): cancelling a source registration.</summary>
public sealed partial class ArtifactStore
{
    /// <summary>Edit, people only (N3 A). Cancels the registration of the file <paramref name="id"/> is a version of, for
    /// every version. The file is not touched or even looked at; artifacts, notes and their provenance stay as they are.
    /// PROJECT_ARCHIVED in an archived project (or one below it); SOURCE_BUSY while a task that has not ended names the
    /// source (the detail says which). Cancelled already: nothing changes.</summary>
    public Result<SourceInfo> CancelSource(ActorContext actor, SourceId id) => _reg.Writing(() =>
    {
        var one = GetSource(actor, id);
        if (!one.Ok) return one;
        var s = one.Value;
        var need = _reg.Require(actor, s.ProjectId, Permission.Edit);
        if (!need.Ok) return Result<SourceInfo>.Fail(need.Failure!);
        if (actor.Type != ActorType.User) return Result<SourceInfo>.Fail(LeafErrors.RegistryAccessDenied, "only_users");
        if (s.Cancelled) return one;
        // a step names its inputs as a JSON list of "source:<id>"
        var busy = Db.Query("SELECT t.task_type, t.id FROM tasks t JOIN task_steps k ON k.task_id = t.id JOIN sources s ON instr(k.input_refs, 'source:' || s.id) > 0 " +
                            "WHERE s.root_id = ? AND s.relative_path = ? AND t.state NOT IN ('completed', 'failed', 'cancelled', 'superseded') ORDER BY t.created_at, t.id LIMIT 1",
            LeafIds.Format(s.RootId), s.RelativePath);
        if (busy.Count > 0) return Result<SourceInfo>.Fail(LeafErrors.SourceBusy, busy[0][0] + " " + busy[0][1]![..8]);
        Db.Execute("INSERT INTO source_cancellations (id, project_id, root_id, relative_path, cancelled_by, cancelled_at) VALUES (?, ?, ?, ?, ?, ?)",
            Guid.CreateVersion7().ToString("D"), LeafIds.Format(s.ProjectId), LeafIds.Format(s.RootId), s.RelativePath, actor.ActorId, _reg.NowStamp());
        return Result<SourceInfo>.Success(s with { Cancelled = true });
    });

    /// <summary>Read. What uses any version of these files now: for the question before cancelling.</summary>
    public Result<SourceUse> UseOf(ActorContext actor, IReadOnlyList<SourceId> ids) => _reg.Reading(() =>
    {
        var artifacts = new HashSet<string>();
        var notes = new HashSet<string>();
        foreach (var id in ids)
        {
            var one = GetSource(actor, id);
            if (!one.Ok) return Result<SourceUse>.Fail(one.Failure!);
            const string made = "WITH RECURSIVE own(id) AS (SELECT id FROM sources WHERE root_id = ? AND relative_path = ?), " +
                "made(id) AS (SELECT artifact_id FROM provenance WHERE source_id IN (SELECT id FROM own) " +
                "UNION SELECT p.artifact_id FROM provenance p JOIN made ON p.input_artifact_id = made.id) ";
            string root = LeafIds.Format(one.Value.RootId), path = one.Value.RelativePath;
            artifacts.UnionWith(Db.Query(made + "SELECT DISTINCT logical_id FROM artifacts WHERE id IN (SELECT id FROM made)", root, path).Select(r => r[0]!));
            notes.UnionWith(Db.Query(made + "SELECT DISTINCT n.id FROM notes n JOIN note_refs r ON r.note_id = n.id AND r.revision_number = n.revision " +
                "WHERE (r.kind = 'source' AND r.ref_id IN (SELECT id FROM own)) OR (r.kind = 'artifact' AND r.ref_id IN (SELECT id FROM made))", root, path).Select(r => r[0]!));
        }
        return Result<SourceUse>.Success(new SourceUse(artifacts.Count, notes.Count));
    });
}
