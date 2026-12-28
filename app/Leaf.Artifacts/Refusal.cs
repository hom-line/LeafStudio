using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Artifacts;

/// <summary>S6.36 (spec _handoff/S6_36_CHAT_ARTIFACTS_SPEC_zh_TW.md, K4 A): an artifact that waits for a review and is not wanted.</summary>
public sealed partial class ArtifactStore
{
    /// <summary>Edit. 不採用: out of every list; its content stays. Only while it waits for a review. An agent: only what it made itself,
    /// and only while no person has decided anything about it.</summary>
    public Result<ArtifactInfo> RefuseArtifact(ActorContext actor, ArtifactId id) => _reg.Writing(() =>
    {
        var a = Visible(actor, id, Permission.Edit);
        if (!a.Ok) return a;
        if (a.Value.State != ArtifactState.ReviewRequired) return Result<ArtifactInfo>.Fail(LeafErrors.ArtifactState, StateText(a.Value.State));
        if (actor.Type != ActorType.User)
        {
            if (a.Value.CreatedBy != actor.ActorId) return Result<ArtifactInfo>.Fail(LeafErrors.RegistryAccessDenied, "not_its_own");
            if (Events(id).Any(e => e.Detail is "refused" or "restored")) return Result<ArtifactInfo>.Fail(LeafErrors.ArtifactState, "decided");
        }
        if (!IsRefused(id)) Event(LeafIds.Format(id), actor.ActorId, "stale", "refused");
        return a;
    });

    /// <summary>Edit, people only. 取回: it waits for a review again.</summary>
    public Result<ArtifactInfo> RestoreArtifact(ActorContext actor, ArtifactId id) => _reg.Writing(() =>
    {
        var a = Visible(actor, id, Permission.Edit);
        if (!a.Ok) return a;
        if (actor.Type != ActorType.User) return Result<ArtifactInfo>.Fail(LeafErrors.RegistryAccessDenied, "only_users");
        if (IsRefused(id)) Event(LeafIds.Format(id), actor.ActorId, "stale", "restored");
        return a;
    });

    private bool IsRefused(ArtifactId id) => Db.Scalar("SELECT 1 WHERE ? IN " + Schema.Refused, LeafIds.Format(id)) is not null;
}
