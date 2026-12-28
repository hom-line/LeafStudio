using System.Globalization;
using System.Security.Cryptography;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Artifacts;

/// <summary>S6.83w: a source record as the project sync sends it: its SHA-256 and name, never the file (P1 A).</summary>
internal sealed record SyncSourceRow(SourceId Id, ProjectId ProjectId, RootId RootId, string RelativePath, int Version, string Sha256, long Length,
    string ModifiedAt, string MediaType, string ObservedAt, string RegisteredBy);

/// <summary>S6.83w: one provenance link of an artifact.</summary>
internal sealed record SyncProvenanceRow(string Id, string Relation, string? SourceId, string? InputArtifactId, string? LocatorJson, string CreatedAt);

/// <summary>S6.83w: a finished or approved artifact as the project sync sends it (its content goes as a file of its own, by SHA-256).</summary>
internal sealed record SyncArtifactRow(ArtifactId Id, string LogicalId, int Version, ProjectId ProjectId, string State, bool Stale, string MediaType,
    string FileName, string Sha256, long Length, string CreatedBy, string CreatedAt, string? FinalizedAt, IReadOnlyList<SyncProvenanceRow> Provenance);

public sealed partial class ArtifactStore
{
    private static bool SyncActor(ActorContext actor) => actor is not null && ActorContext.IsActorId(actor.ActorId) && actor.Type == ActorType.User;

    private Result<T> SyncRead<T>(ActorContext actor, ProjectId project, Func<Result<T>> body) => _reg.Reading(() =>
    {
        if (!SyncActor(actor)) return Result<T>.Fail(LeafErrors.RegistryAccessDenied, "only_users");
        var need = _reg.Require(actor, project, Permission.Read, WhenArchived.Allow);
        return need.Ok ? body() : Result<T>.Fail(need.Failure!);
    });

    /// <summary>Every source record of the project.</summary>
    internal Result<IReadOnlyList<SyncSourceRow>> SyncSources(ActorContext actor, ProjectId project) => SyncRead(actor, project, () =>
        Result<IReadOnlyList<SyncSourceRow>>.Success(Db.Query(
                "SELECT id, project_id, root_id, relative_path, version, sha256, byte_length, modified_at, media_type, observed_at, registered_by FROM sources " +
                "WHERE project_id = ? ORDER BY observed_at, id", LeafIds.Format(project))
            .Select(r =>
            {
                LeafIds.TryParse<SourceId>(r[0], out var id);
                LeafIds.TryParse<ProjectId>(r[1], out var p);
                LeafIds.TryParse<RootId>(r[2], out var root);
                return new SyncSourceRow(id, p, root, r[3]!, Int(r[4]), r[5]!, Long(r[6]), r[7]!, r[8]!, r[9]!, r[10]!);
            }).ToList()));

    /// <summary>The project's finished (完成) and approved (已核准) artifacts that were not refused, oldest first, with their links
    /// to sources and to other artifacts that travel too. Waiting for review, failed and half-made ones stay here.</summary>
    internal Result<IReadOnlyList<SyncArtifactRow>> SyncArtifacts(ActorContext actor, ProjectId project) => SyncRead(actor, project, () =>
    {
        var rows = Db.Query(
            "SELECT id, logical_id, version, project_id, state, stale, media_type, file_name, sha256, byte_length, created_by, created_at, finalized_at FROM artifacts " +
            "WHERE project_id = ? AND state IN ('ready', 'approved') AND id NOT IN " + Schema.Refused + " ORDER BY created_at, id", LeafIds.Format(project));
        var ids = rows.Select(r => r[0]!).ToHashSet(StringComparer.Ordinal);
        var list = new List<SyncArtifactRow>();
        foreach (var r in rows)
        {
            var links = Db.Query("SELECT id, relation, source_id, input_artifact_id, locator_json, created_at FROM provenance WHERE artifact_id = ? ORDER BY created_at, id", r[0])
                .Where(l => l[3] is null || ids.Contains(l[3]!))
                .Select(l => new SyncProvenanceRow(l[0]!, l[1]!, l[2], l[3], l[4], l[5]!)).ToList();
            LeafIds.TryParse<ArtifactId>(r[0], out var id);
            LeafIds.TryParse<ProjectId>(r[3], out var p);
            list.Add(new SyncArtifactRow(id, r[1]!, Int(r[2]), p, r[4]!, r[5] == "1", r[6]!, r[7]!, r[8]!, Long(r[9]), r[10]!, r[11]!, r[12], links));
        }
        return Result<IReadOnlyList<SyncArtifactRow>>.Success(list);
    });

    /// <summary>The blob with this SHA-256, if this computer has it.</summary>
    internal string? SyncBlob(string sha256) => Names.IsSha(sha256) && File.Exists(BlobPath(sha256)) ? BlobPath(sha256) : null;

    /// <summary>Puts content from another computer in the blob folder (it must have this SHA-256 and length). True when it was
    /// written; false when it was here already.</summary>
    internal Result<bool> ImportBlob(string sha256, long length, byte[] content)
    {
        if (!Names.IsSha(sha256) || content is null || content.LongLength != length || length > MaxBytes
            || Convert.ToHexStringLower(SHA256.HashData(content)) != sha256)
            return Result<bool>.Fail(LeafErrors.HashMismatch, "blob");
        string blob = BlobPath(sha256);
        try
        {
            if (File.Exists(blob)) return Result<bool>.Success(false);
            string part = Path.Combine(_staging, Guid.CreateVersion7().ToString("N") + ".part");
            using (var input = new MemoryStream(content, writable: false))
            {
                var (sha, written) = WriteStaging(part, input);
                if (sha != sha256 || written != length) { RemoveOwn(part); return Result<bool>.Fail(LeafErrors.HashMismatch, "blob"); }
            }
            return PublishFile(part, blob, sha256) ? Result<bool>.Success(true) : Result<bool>.Fail(LeafErrors.HashMismatch, "existing_blob");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Result<bool>.Fail(LeafErrors.ArtifactInterrupted, "blob");
        }
    }

    /// <summary>A source record from another computer, under its folder (here or not linked yet). Another record with the same
    /// file and version (both computers saw it) gets the next version. True when it was written.</summary>
    internal Result<bool> ImportSource(ActorContext actor, SyncSourceRow row) => _reg.Writing(() =>
    {
        if (!SyncActor(actor)) return Result<bool>.Fail(LeafErrors.RegistryAccessDenied, "only_users");
        var need = _reg.Require(actor, row.ProjectId, Permission.Edit, WhenArchived.Allow);
        if (!need.Ok) return Result<bool>.Fail(need.Failure!);
        string id = LeafIds.Format(row.Id), root = LeafIds.Format(row.RootId);
        if (Db.Scalar("SELECT count(*) FROM sources WHERE id = ?", id) != "0") return Result<bool>.Success(false);
        if (Db.Scalar("SELECT project_id FROM project_roots WHERE id = ?", root) != LeafIds.Format(row.ProjectId))
            return Result<bool>.Fail(LeafErrors.RegistryNotFound, "root");
        if (!Names.IsSha(row.Sha256) || row.Version < 1 || row.Length < 0 || !Names.Relative(row.RelativePath).Ok || !Names.IsMediaType(row.MediaType))
            return Result<bool>.Fail(LeafErrors.SourceOutsideRoot, "source");
        int version = row.Version;
        if (Db.Scalar("SELECT count(*) FROM sources WHERE root_id = ? AND relative_path = ? AND version = ?", root, row.RelativePath, version) != "0")
            version = Int(Db.Scalar("SELECT max(version) FROM sources WHERE root_id = ? AND relative_path = ?", root, row.RelativePath)) + 1;
        Db.Execute("INSERT INTO sources (id, project_id, root_id, relative_path, version, sha256, byte_length, modified_at, media_type, observed_at, registered_by) " +
                   "VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
            id, LeafIds.Format(row.ProjectId), root, row.RelativePath, version, row.Sha256, row.Length, row.ModifiedAt, row.MediaType, row.ObservedAt,
            ActorContext.IsActorId(row.RegisteredBy) ? row.RegisteredBy : actor.ActorId);
        return Result<bool>.Success(true);
    });

    /// <summary>An artifact from another computer (P4 A). Its content must be in the blob folder already. One that is here gets
    /// the later state (approved after finished) and stays stale once stale. When both computers made the same version of
    /// one artifact, the one made later becomes the next version on both computers (by its time, then its ID), so both are
    /// kept and both computers number them the same. Its links to what is here are written too. True when something changed.</summary>
    internal Result<bool> ImportArtifact(ActorContext actor, SyncArtifactRow row) => _reg.Writing(() =>
    {
        if (!SyncActor(actor)) return Result<bool>.Fail(LeafErrors.RegistryAccessDenied, "only_users");
        var need = _reg.Require(actor, row.ProjectId, Permission.Edit, WhenArchived.Allow);
        if (!need.Ok) return Result<bool>.Fail(need.Failure!);
        if (row.State is not ("ready" or "approved") || !Names.IsSha(row.Sha256) || row.Version < 1 || !Names.IsFileName(row.FileName) || !Names.IsMediaType(row.MediaType) || row.Length < 0)
            return Result<bool>.Fail(LeafErrors.ArtifactState, "artifact");
        if (SyncBlob(row.Sha256) is null) return Result<bool>.Fail(LeafErrors.ArtifactInterrupted, "blob_missing");
        string id = LeafIds.Format(row.Id);
        var here = Db.Query("SELECT state, stale, project_id FROM artifacts WHERE id = ?", id);
        bool changed = false;
        if (here.Count > 0)
        {
            if (here[0][2] != LeafIds.Format(row.ProjectId)) return Result<bool>.Fail(LeafErrors.WorkspaceMismatch, "artifact");
            if (row.State == "approved" && here[0][0] == "ready")
            {
                Db.Execute("UPDATE artifacts SET state = 'approved' WHERE id = ?", id);
                Event(id, actor.ActorId, "approved", "sync");
                changed = true;
            }
            if (row.Stale && here[0][1] == "0")
            {
                Db.Execute("UPDATE artifacts SET stale = 1 WHERE id = ?", id);
                Event(id, actor.ActorId, "stale", "sync");
                changed = true;
            }
        }
        else
        {
            int version = row.Version;
            var other = Db.Query("SELECT id, created_at FROM artifacts WHERE logical_id = ? AND version = ?", row.LogicalId, version);
            if (other.Count > 0)
            {
                int next = Int(Db.Scalar("SELECT max(version) FROM artifacts WHERE logical_id = ?", row.LogicalId)) + 1;
                bool theirsLater = string.CompareOrdinal(row.CreatedAt, other[0][1]) > 0
                                   || row.CreatedAt == other[0][1] && string.CompareOrdinal(id, other[0][0]) > 0;
                if (theirsLater) version = next;
                else Db.Execute("UPDATE artifacts SET version = ? WHERE id = ?", next, other[0][0]);
            }
            Db.Execute("INSERT INTO artifacts (id, logical_id, version, project_id, state, finalize_to, stale, media_type, file_name, sha256, byte_length, " +
                       "idempotency_key, staging_name, created_by, created_at, finalized_at, error_code) VALUES (?, ?, ?, ?, ?, NULL, ?, ?, ?, ?, ?, NULL, NULL, ?, ?, ?, NULL)",
                id, row.LogicalId, version, LeafIds.Format(row.ProjectId), row.State, row.Stale ? 1 : 0, row.MediaType, row.FileName, row.Sha256, row.Length,
                ActorContext.IsActorId(row.CreatedBy) ? row.CreatedBy : actor.ActorId, row.CreatedAt, row.FinalizedAt);
            Db.Execute("INSERT OR IGNORE INTO blobs (sha256, byte_length, created_at) VALUES (?, ?, ?)", row.Sha256, row.Length, _reg.NowStamp());
            Event(id, actor.ActorId, "reconciled", "sync");
            changed = true;
        }
        foreach (var link in row.Provenance)
        {
            if (Db.Scalar("SELECT count(*) FROM provenance WHERE id = ?", link.Id) != "0") continue;
            bool there = link.SourceId is { } s ? Db.Scalar("SELECT count(*) FROM sources WHERE id = ? AND project_id = ?", s, LeafIds.Format(row.ProjectId)) != "0"
                : link.InputArtifactId is { } a && a != id && Db.Scalar("SELECT count(*) FROM artifacts WHERE id = ?", a) != "0";
            if (!there || (link.SourceId is null) == (link.InputArtifactId is null)) continue;
            if (link.Relation is not ("derived_from" or "extracted_from" or "translated_from" or "tested_by" or "cited_by")) continue;
            if (link.LocatorJson is { Length: > MaxLocatorBytes }) continue;
            Db.Execute("INSERT INTO provenance (id, artifact_id, relation, source_id, input_artifact_id, locator_json, created_at) VALUES (?, ?, ?, ?, ?, ?, ?)",
                link.Id, id, link.Relation, link.SourceId, link.InputArtifactId, link.LocatorJson, link.CreatedAt);
            changed = true;
        }
        return Result<bool>.Success(changed);
    });

    private static int Int(string? text) => int.Parse(text ?? "0", CultureInfo.InvariantCulture);

    private static long Long(string? text) => long.Parse(text ?? "0", CultureInfo.InvariantCulture);
}
