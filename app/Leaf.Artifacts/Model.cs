using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Artifacts;

/// <summary>"The same artifact" across its versions (V5.5 section 4.1 logical_artifact_id). Each version has its own
/// <see cref="ArtifactId"/>.</summary>
public readonly record struct LogicalArtifactId(Guid Value) : ILeafId<LogicalArtifactId>
{
    public static string Kind => "logical_artifact";
    public static LogicalArtifactId FromGuid(Guid value) => new(value);
    public override string ToString() => Value.ToString("D");
}

/// <summary>S6.3 Z5 A: an artifact version's state. Staged: written to staging, not yet published. Ready / review
/// required: published, the content is in the blob store. Approved: a person reviewed it. Failed: it can never be
/// finished (its error code says why). Stale is a separate mark (a newer source version exists).</summary>
public enum ArtifactState { Staged, Ready, ReviewRequired, Approved, Failed }

/// <summary>V5.5 section 4.1: how an artifact relates to what it was made from.</summary>
public enum Relation { DerivedFrom, ExtractedFrom, TranslatedFrom, TestedBy, CitedBy }

/// <summary>One version of a source file: where it is (a registered project folder and a path inside it), its SHA-256,
/// size and last write time when it was read. The file itself is never copied or changed (Z4 A).
/// <see cref="Cancelled"/>: the registration was cancelled (S6.24); the row stays for what was made from it.</summary>
public sealed record SourceInfo(SourceId Id, ProjectId ProjectId, RootId RootId, string RelativePath, int Version,
    string Sha256, long Length, DateTimeOffset ModifiedAt, string MediaType, bool Cancelled = false);

/// <summary>S6.24 (N4 A): how many artifacts (each counted once, whatever its versions) and notes use some sources,
/// also through other artifacts.</summary>
public sealed record SourceUse(int Artifacts, int Notes);

public sealed record ArtifactInfo(ArtifactId Id, LogicalArtifactId LogicalId, int Version, ProjectId ProjectId,
    ArtifactState State, bool Stale, string MediaType, string FileName, string Sha256, long Length, string? ErrorCode, string CreatedBy = "");

/// <summary>One provenance link: exactly one of <see cref="Source"/> or <see cref="Input"/>, and an optional locator
/// (page, bounding box, time code...) as JSON of at most 4 KiB with no password-like field names (Z8 A).</summary>
public sealed record ProvenanceLink(Relation Relation, SourceId? Source, ArtifactId? Input, string? LocatorJson = null);

/// <summary>What <see cref="ArtifactStore.Stage"/> writes. <see cref="LogicalId"/> null: a new artifact (version 1);
/// otherwise the next version of that one. The same <see cref="IdempotencyKey"/> in the same project gives the first
/// artifact back instead of a second one.</summary>
public sealed record StageRequest(string FileName, string MediaType, Stream Content, LogicalArtifactId? LogicalId = null,
    string? IdempotencyKey = null, IReadOnlyList<ProvenanceLink>? Provenance = null, ArtifactId? NewId = null);

/// <summary>One step up an artifact's lineage. Only what the actor can see is listed.</summary>
public sealed record LineageEntry(int Depth, ArtifactId Of, ProvenanceLink Link, SourceInfo? Source, ArtifactInfo? Input);

public sealed record ExportInfo(ArtifactId Artifact, RootId Root, string RelativePath, string FullPath, string Sha256);

/// <summary>What <see cref="ArtifactStore.Reconcile"/> found and did (Z7 A). Only IDs, hashes and Leaf's own file
/// names: no project names, no user paths.</summary>
public sealed record ReconcileReport(
    IReadOnlyList<ArtifactId> Completed,
    IReadOnlyList<ArtifactId> Failed,
    IReadOnlyList<ArtifactId> StillStaged,
    IReadOnlyList<string> StagingDeleted,
    IReadOnlyList<string> OrphanBlobs,
    IReadOnlyList<ArtifactId> MissingBlobs,
    IReadOnlyList<ArtifactId> CorruptBlobs,
    IReadOnlyList<string> UnknownFiles)
{
    /// <summary>True when this run changed something (a second run right after should change nothing).</summary>
    public bool Changed => Completed.Count + Failed.Count + StagingDeleted.Count > 0;
}
