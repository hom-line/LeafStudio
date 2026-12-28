using System.Text.RegularExpressions;

namespace Leaf.Contracts;

/// <summary>Who acts (V5.5 section 3.1 step 6, 8.2): a person at the computer, an agent profile, a service worker, or a
/// guest (no account; never any model).</summary>
public enum ActorType { User, Agent, ServiceWorker, Guest }

/// <summary>V5.5 section 12: who asks. <see cref="ActorId"/> is a short lower-case name such as "user-local" or
/// "worker-translate"; <see cref="MemberId"/> is only for a signed-in member (none exist yet: CLAUDE.md rule 1.5).</summary>
public sealed partial record ActorContext(string ActorId, ActorType Type, string? MemberId = null)
{
    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,63}$")]
    private static partial Regex IdPattern();

    public static bool IsActorId(string? id) => id is not null && IdPattern().IsMatch(id);

    /// <summary>The actor, or ACTOR_INVALID: a bad ID, an unknown type, or a guest with a member ID.</summary>
    public static Result<ActorContext> Create(string? actorId, ActorType type, string? memberId = null)
    {
        if (!IsActorId(actorId)) return Result<ActorContext>.Fail(LeafErrors.ActorInvalid, "actor_id");
        if (!Enum.IsDefined(type)) return Result<ActorContext>.Fail(LeafErrors.ActorInvalid, "actor_type");
        if (memberId is not null && (type == ActorType.Guest || !IsActorId(memberId)))
            return Result<ActorContext>.Fail(LeafErrors.ActorInvalid, "member_id");
        return Result<ActorContext>.Success(new ActorContext(actorId!, type, memberId));
    }
}

/// <summary>V5.5 section 12: where it happens. Every note, source, artifact and task belongs to one workspace and one
/// project (V5.4 section 5); <see cref="SubprojectId"/> is a child project, never the project itself.</summary>
public sealed record ProjectContext(WorkspaceId WorkspaceId, ProjectId ProjectId, ProjectId? SubprojectId = null)
{
    /// <summary>The context, or CONTEXT_INVALID: an empty ID, or a subproject equal to its project.</summary>
    public static Result<ProjectContext> Create(WorkspaceId workspace, ProjectId project, ProjectId? subproject = null)
    {
        if (!LeafIds.IsValid(workspace)) return Result<ProjectContext>.Fail(LeafErrors.ContextInvalid, "workspace_id");
        if (!LeafIds.IsValid(project)) return Result<ProjectContext>.Fail(LeafErrors.ContextInvalid, "project_id");
        if (subproject is { } sub && (!LeafIds.IsValid(sub) || sub == project))
            return Result<ProjectContext>.Fail(LeafErrors.ContextInvalid, "subproject_id");
        return Result<ProjectContext>.Success(new ProjectContext(workspace, project, subproject));
    }
}
