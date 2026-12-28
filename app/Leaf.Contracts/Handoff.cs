namespace Leaf.Contracts;

/// <summary>A source the work was done on, by its exact bytes (V5.5 section 8.3 source_versions).</summary>
public sealed record SourceVersion(string Ref, string Sha256);

/// <summary>A known error at handoff: the code, and the root cause only when it was verified (null: a guess is not a
/// cause; V5.4 section 8 question 5).</summary>
public sealed record KnownError(string Code, string? VerifiedRootCause);

/// <summary>S6.1 X7 A: the handoff packet of V5.5 section 8.3, format <c>leaf.handoff/1</c>.
/// It carries no password, token or credential (reading refuses any such field: HANDOFF_SECRET_FIELD), and it grants
/// nothing: <see cref="RequiresNewAuthorization"/> is always true (HANDOFF_AUTH_REQUIRED otherwise), so whoever takes
/// it over checks the project's permissions, the lease, the source hashes and the checkpoint again.</summary>
public sealed record HandoffPacket(
    HandoffId HandoffId,
    WorkspaceId WorkspaceId,
    ProjectId ProjectId,
    TaskId SourceTaskId,
    RunId SourceRunId,
    string FromActorId,
    string? ToActorId,
    IReadOnlyList<SourceVersion> SourceVersions,
    IReadOnlyList<string> CompletedSteps,
    IReadOnlyList<string> RemainingSteps,
    IReadOnlyList<string> ArtifactRefs,
    string? CheckpointRef,
    IReadOnlyList<KnownError> KnownErrors,
    TaskState ReviewStatus,
    bool RequiresNewAuthorization = true)
{
    public const string Schema = "leaf.handoff/1";
}
