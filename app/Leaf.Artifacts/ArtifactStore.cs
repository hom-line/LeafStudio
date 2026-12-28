using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Artifacts;

/// <summary>S6.3 (V5.5 section 4, F3): sources, artifacts, blobs, provenance and exports, in the project registry's
/// database and two folders of Leaf's own: <c>blobs\sha256\ab\&lt;hash&gt;</c> (content addressed, read-only files) and
/// <c>staging\&lt;guid&gt;.part</c>. Every call takes the <see cref="ActorContext"/> that asks and checks the project
/// first, through the registry (ADR-0006): content is only ever read through an artifact the actor can see, never by
/// its hash. Writing an artifact is V5.5's four steps (ADR-0008); the file steps and the database are not one
/// transaction, so <see cref="Reconcile"/> repairs what a crash leaves (ADR-0009). Bad input, file and database
/// failures come back as a <see cref="Failure"/>. Not for use from two threads at once (one registry connection).</summary>
public sealed partial class ArtifactStore
{
    public const long MaxBytes = 4L << 30;
    public const int MaxLocatorBytes = 4096;
    public const int MaxLinks = 100;
    private const int MaxLineageDepth = 32;
    private const int MaxExportNumber = 999;

    private readonly ProjectRegistry _reg;
    private readonly string _blobs, _staging;

    /// <summary>Z7 A: called at the four fault points ("staged_file", "staged_record", "blob_published",
    /// "before_ready"). Only the tests set it, to stop the process at that point.</summary>
    internal Action<string>? Fault { get; set; }

    /// <summary>The size limit Stage applies: <see cref="MaxBytes"/>; the tests lower it to check the refusal.</summary>
    internal long Limit { get; set; } = MaxBytes;

    /// <summary>The folder holding <c>blobs</c> and <c>staging</c> (same volume, so publishing is a rename).</summary>
    public string DataRoot { get; }

    private ArtifactStore(ProjectRegistry registry, string dataRoot)
    {
        _reg = registry;
        DataRoot = dataRoot;
        _blobs = Path.Combine(dataRoot, "blobs");
        _staging = Path.Combine(dataRoot, "staging");
    }

    /// <summary>Z3 A: where Leaf keeps blobs and staging, %LOCALAPPDATA%\Leaf Studio\projects (S6.20 R5 A; was
    /// %LOCALAPPDATA%\Leaf). Only the path; the tests always use a temporary folder.</summary>
    public static string DefaultDataRoot() =>
        Path.Combine(Leaf.Registry.ProjectRegistry.LocalAppData(), "Leaf Studio", "projects");   // S6.71 (I3 A)

    /// <summary>The store on <paramref name="registry"/>, with its blob and staging folders under
    /// <paramref name="dataRoot"/> (made if missing; nothing else is made).</summary>
    public static Result<ArtifactStore> Create(ProjectRegistry registry, string dataRoot)
    {
        if (registry is null || string.IsNullOrWhiteSpace(dataRoot) || !Path.IsPathFullyQualified(dataRoot)
            || dataRoot.StartsWith(@"\\", StringComparison.Ordinal))
            return Result<ArtifactStore>.Fail(LeafErrors.RootInvalid, "data_root");
        var store = new ArtifactStore(registry, Path.GetFullPath(dataRoot).TrimEnd('\\'));
        try
        {
            Directory.CreateDirectory(Path.Combine(store._blobs, "sha256"));
            Directory.CreateDirectory(store._staging);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Result<ArtifactStore>.Fail(LeafErrors.RootInvalid, "data_root");
        }
        return Result<ArtifactStore>.Success(store);
    }

    // ------------------------------------------------------------------ sources (Z4 A)

    /// <summary>Edit. Records one version of a file in a registered folder of the project: the folder is checked again
    /// (<see cref="ProjectRegistry.ResolveRoot"/>), the path must stay inside it with no junction on the way, and the
    /// file is opened for reading only to take its SHA-256. It is never copied or changed. The same content again gives
    /// the existing version; new content is the next version, and every artifact made from an older version of this
    /// file is marked stale. A cancelled registration is taken up again where it was (S6.24, N5 A).</summary>
    public Result<SourceInfo> RegisterSource(ActorContext actor, ProjectId project, RootId root, string relativePath, string mediaType)
    {
        if (!Names.IsMediaType(mediaType)) return Result<SourceInfo>.Fail(LeafErrors.ArtifactFormat, "media_type");
        var rel = Names.Relative(relativePath);
        if (!rel.Ok) return Result<SourceInfo>.Fail(rel.Failure!);
        var allowed = _reg.Reading(() => _reg.Require(actor, project, Permission.Edit));
        if (!allowed.Ok) return Result<SourceInfo>.Fail(allowed.Failure!);
        var folder = _reg.ResolveRoot(actor, root);
        if (!folder.Ok) return Result<SourceInfo>.Fail(folder.Failure!);
        if (folder.Value.ProjectId != project) return Result<SourceInfo>.Fail(LeafErrors.RegistryNotFound, "root");
        string sha, full;
        long length;
        DateTime modified;
        try
        {
            var inside = Names.Inside(folder.Value.Path, rel.Value);
            if (!inside.Ok) return Result<SourceInfo>.Fail(inside.Failure!);
            full = inside.Value;
            if (!File.Exists(full)) return Result<SourceInfo>.Fail(LeafErrors.SourceOutsideRoot, "not_a_file");
            var before = new FileInfo(full);
            (sha, length) = Names.HashFile(full);
            var after = new FileInfo(full);
            if (before.Length != after.Length || before.LastWriteTimeUtc != after.LastWriteTimeUtc || length != after.Length)
                return Result<SourceInfo>.Fail(LeafErrors.SourceUnstable, "changed_while_reading");
            modified = after.LastWriteTimeUtc;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Result<SourceInfo>.Fail(LeafErrors.SourceUnstable, "cannot_read");
        }
        return _reg.Writing(() =>
        {
            var again = _reg.Require(actor, project, Permission.Edit);
            if (!again.Ok) return Result<SourceInfo>.Fail(again.Failure!);
            var latest = LoadSources("root_id = ? AND relative_path = ? ORDER BY version DESC LIMIT 1", LeafIds.Format(root), rel.Value);
            if (latest.Count > 0 && latest[0].Cancelled)
                Db.Execute("UPDATE source_cancellations SET restored_by = ?, restored_at = ? WHERE root_id = ? AND relative_path = ? AND restored_at IS NULL",
                    actor.ActorId, _reg.NowStamp(), LeafIds.Format(root), rel.Value);
            if (latest.Count > 0 && latest[0].Sha256 == sha) return Result<SourceInfo>.Success(latest[0] with { Cancelled = false });
            var id = LeafIds.New<SourceId>();
            int version = latest.Count == 0 ? 1 : latest[0].Version + 1;
            var info = new SourceInfo(id, project, root, rel.Value, version, sha, length, new DateTimeOffset(modified, TimeSpan.Zero), mediaType);
            Db.Execute("INSERT INTO sources (id, project_id, root_id, relative_path, version, sha256, byte_length, modified_at, media_type, observed_at, registered_by) " +
                       "VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
                LeafIds.Format(id), LeafIds.Format(project), LeafIds.Format(root), rel.Value, version, sha, length,
                ProjectRegistry.StampOf(info.ModifiedAt), mediaType, _reg.NowStamp(), actor.ActorId);
            // Everything made from an older version of this file is out of date now.
            var stale = Db.Query("SELECT DISTINCT a.id FROM artifacts a JOIN provenance p ON p.artifact_id = a.id JOIN sources s ON s.id = p.source_id " +
                                 "WHERE s.root_id = ? AND s.relative_path = ? AND s.version < ? AND a.stale = 0",
                LeafIds.Format(root), rel.Value, version);
            foreach (var row in stale)
            {
                Db.Execute("UPDATE artifacts SET stale = 1 WHERE id = ?", row[0]);
                Event(row[0]!, actor.ActorId, "stale", "source " + LeafIds.Format(id));
            }
            return Result<SourceInfo>.Success(info);
        });
    }

    public Result<SourceInfo> GetSource(ActorContext actor, SourceId id) => _reg.Reading(() =>
    {
        var found = LoadSources("id = ?", LeafIds.Format(id));
        if (found.Count == 0) return Result<SourceInfo>.Fail(LeafErrors.RegistryNotFound, "source");
        var need = _reg.Require(actor, found[0].ProjectId, Permission.Read);
        return need.Ok ? Result<SourceInfo>.Success(found[0]) : Result<SourceInfo>.Fail(LeafErrors.RegistryNotFound, "source");
    });

    /// <summary>Read. Every version of the same file, oldest first.</summary>
    public Result<IReadOnlyList<SourceInfo>> ListSourceVersions(ActorContext actor, SourceId id) => _reg.Reading(() =>
    {
        var one = GetSource(actor, id);
        if (!one.Ok) return Result<IReadOnlyList<SourceInfo>>.Fail(one.Failure!);
        return Result<IReadOnlyList<SourceInfo>>.Success(LoadSources("root_id = ? AND relative_path = ? ORDER BY version",
            LeafIds.Format(one.Value.RootId), one.Value.RelativePath));
    });

    // ------------------------------------------------------------------ artifacts (Z5 A, ADR-0008)

    /// <summary>Edit. Steps 1 and 2 of V5.5 4.2: writes the content to a new staging file (hashing it on the way, at most
    /// <see cref="MaxBytes"/>), checks its first bytes against the media type (Z6 A), then records the artifact as
    /// STAGED with its provenance, in one transaction. On any failure the staging file is removed and nothing is
    /// recorded. The same idempotency key again gives the first artifact back without reading the content.</summary>
    public Result<ArtifactInfo> Stage(ActorContext actor, ProjectId project, StageRequest request)
    {
        if (request is null || request.Content is null || !request.Content.CanRead) return Result<ArtifactInfo>.Fail(LeafErrors.FieldMissing, "content");
        if (!Names.IsFileName(request.FileName)) return Result<ArtifactInfo>.Fail(LeafErrors.FileNameInvalid, "file_name");
        if (!Names.IsMediaType(request.MediaType)) return Result<ArtifactInfo>.Fail(LeafErrors.ArtifactFormat, "media_type");
        if (request.IdempotencyKey is not null && !Names.IsKey(request.IdempotencyKey)) return Result<ArtifactInfo>.Fail(LeafErrors.FieldType, "idempotency_key");
        var links = request.Provenance ?? [];
        if (CheckLinks(links) is { } badLinks) return Result<ArtifactInfo>.Fail(badLinks);

        var before = _reg.Reading(() => Prepare(actor, project, request, links));
        if (!before.Ok) return Result<ArtifactInfo>.Fail(before.Failure!);
        if (before.Value is { } existing) return Result<ArtifactInfo>.Success(existing);

        string name = Guid.CreateVersion7().ToString("N") + ".part";
        string path = Path.Combine(_staging, name);
        string sha;
        long length;
        try
        {
            (sha, length) = WriteStaging(path, request.Content);
            if (length > Limit)
            {
                RemoveOwn(path);
                return Result<ArtifactInfo>.Fail(LeafErrors.ArtifactTooLarge, "max " + Limit);
            }
            Fault?.Invoke("staged_file");
            if (Names.Sniff(request.MediaType, request.FileName, path) is { } wrong)
            {
                RemoveOwn(path);
                return Result<ArtifactInfo>.Fail(wrong);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            RemoveOwn(path);
            return Result<ArtifactInfo>.Fail(LeafErrors.ArtifactInterrupted, "staging");
        }

        var recorded = _reg.Writing(() =>
        {
            var again = Prepare(actor, project, request, links);
            if (!again.Ok) return Result<(ArtifactInfo, bool)>.Fail(again.Failure!);
            if (again.Value is { } raced) return Result<(ArtifactInfo, bool)>.Success((raced, false));
            int version = 1;
            var logical = LeafIds.New<LogicalArtifactId>();
            if (request.LogicalId is { } given)
            {
                logical = given;
                version = int.Parse(Db.Scalar("SELECT max(version) FROM artifacts WHERE logical_id = ?", LeafIds.Format(given))!, CultureInfo.InvariantCulture) + 1;
            }
            var id = request.NewId ?? LeafIds.New<ArtifactId>();
            Db.Execute("INSERT INTO artifacts (id, logical_id, version, project_id, state, finalize_to, stale, media_type, file_name, sha256, byte_length, " +
                       "idempotency_key, staging_name, created_by, created_at, finalized_at, error_code) VALUES (?, ?, ?, ?, 'staged', NULL, 0, ?, ?, ?, ?, ?, ?, ?, ?, NULL, NULL)",
                LeafIds.Format(id), LeafIds.Format(logical), version, LeafIds.Format(project), request.MediaType, request.FileName, sha, length,
                request.IdempotencyKey, name, actor.ActorId, _reg.NowStamp());
            foreach (var link in links)
                Db.Execute("INSERT INTO provenance (id, artifact_id, relation, source_id, input_artifact_id, locator_json, created_at) VALUES (?, ?, ?, ?, ?, ?, ?)",
                    Guid.CreateVersion7().ToString("D"), LeafIds.Format(id), RelationText(link.Relation),
                    link.Source is { } s ? LeafIds.Format(s) : null, link.Input is { } i ? LeafIds.Format(i) : null, link.LocatorJson, _reg.NowStamp());
            Event(LeafIds.Format(id), actor.ActorId, "staged", "");
            return Result<(ArtifactInfo, bool)>.Success((LoadArtifact(id)!, true));
        });
        if (!recorded.Ok || !recorded.Value.Item2) RemoveOwn(path);
        if (!recorded.Ok) return Result<ArtifactInfo>.Fail(recorded.Failure!);
        if (recorded.Value.Item2) Fault?.Invoke("staged_record");
        return Result<ArtifactInfo>.Success(recorded.Value.Item1);
    }

    /// <summary>The checks Stage makes both before writing and again in its transaction: Edit on the project, the
    /// idempotency key (an existing artifact with the same key, the same file name, media type and logical ID is the
    /// answer: non-null value), the logical ID's project, and that every provenance link is something the actor can read
    /// from this project.</summary>
    private Result<ArtifactInfo?> Prepare(ActorContext actor, ProjectId project, StageRequest request, IReadOnlyList<ProvenanceLink> links)
    {
        var need = _reg.Require(actor, project, Permission.Edit, WhenArchived.AllowLeaseHolder);
        if (!need.Ok) return Result<ArtifactInfo?>.Fail(need.Failure!);
        if (request.IdempotencyKey is { } key)
        {
            var same = LoadArtifacts("project_id = ? AND idempotency_key = ?", LeafIds.Format(project), key);
            if (same.Count > 0)
            {
                var a = same[0];
                bool match = a.FileName == request.FileName && a.MediaType == request.MediaType && (request.LogicalId is null || request.LogicalId == a.LogicalId);
                return match ? Result<ArtifactInfo?>.Success(a) : Result<ArtifactInfo?>.Fail(LeafErrors.IdempotencyConflict, "idempotency_key");
            }
        }
        if (request.LogicalId is { } logical)
        {
            var versions = LoadArtifacts("logical_id = ?", LeafIds.Format(logical));
            if (versions.Count == 0 || versions[0].ProjectId != project) return Result<ArtifactInfo?>.Fail(LeafErrors.RegistryNotFound, "logical_id");
        }
        foreach (var link in links)
        {
            ProjectId? from = null;
            if (link.Source is { } s) from = LoadSources("id = ?", LeafIds.Format(s)).FirstOrDefault()?.ProjectId;
            if (link.Input is { } i) from = LoadArtifact(i)?.ProjectId;
            if (from is not { } other || !_reg.Require(actor, other, Permission.Read).Ok)
                return Result<ArtifactInfo?>.Fail(LeafErrors.RegistryNotFound, "provenance");
            if (other != project)
            {
                var across = _reg.CanReadAcross(actor, project, other);
                if (!across.Ok || !across.Value) return Result<ArtifactInfo?>.Fail(LeafErrors.RegistryNotFound, "provenance");
            }
        }
        return Result<ArtifactInfo?>.Success(null);
    }

    private static Failure? CheckLinks(IReadOnlyList<ProvenanceLink> links)
    {
        if (links.Count > MaxLinks) return new Failure(LeafErrors.ListTooLong, "provenance");
        foreach (var link in links)
        {
            if (link is null || !Enum.IsDefined(link.Relation) || (link.Source is null) == (link.Input is null))
                return new Failure(LeafErrors.ProvenanceInvalid, "link");
            if (link.LocatorJson is null) continue;
            if (Encoding.UTF8.GetByteCount(link.LocatorJson) > MaxLocatorBytes) return new Failure(LeafErrors.ProvenanceInvalid, "locator_too_large");
            JsonNode? node;
            try { node = JsonNode.Parse(link.LocatorJson, documentOptions: new JsonDocumentOptions { MaxDepth = 16 }); }
            catch (JsonException) { return new Failure(LeafErrors.ProvenanceInvalid, "locator_json"); }
            if (node is not JsonObject) return new Failure(LeafErrors.ProvenanceInvalid, "locator_json");
            if (LeafJson.SecretField(node, "locator.") is { } secret) return new Failure(LeafErrors.ProvenanceInvalid, "secret_field " + secret);
        }
        return null;
    }

    /// <summary>Edit. Steps 3 and 4 of V5.5 4.2: records the state asked for, publishes the staging file into the blob
    /// store without overwriting (a blob with the same hash is checked and reused), then marks the artifact READY or
    /// REVIEW_REQUIRED. Only a STAGED artifact can be finalized.</summary>
    public Result<ArtifactInfo> Finalize(ActorContext actor, ArtifactId id, bool reviewRequired)
    {
        var claimed = _reg.Writing(() =>
        {
            var a = Visible(actor, id, Permission.Edit, WhenArchived.AllowLeaseHolder);
            if (!a.Ok) return a;
            if (a.Value.State != ArtifactState.Staged) return Result<ArtifactInfo>.Fail(LeafErrors.ArtifactState, StateText(a.Value.State));
            Db.Execute("UPDATE artifacts SET finalize_to = ? WHERE id = ? AND state = 'staged'", reviewRequired ? "review_required" : "ready", LeafIds.Format(id));
            return a;
        });
        if (!claimed.Ok) return claimed;
        var published = Publish(claimed.Value, actor.ActorId);
        if (!published.Ok) return Result<ArtifactInfo>.Fail(published.Failure!);
        Fault?.Invoke("blob_published");
        return Complete(id, actor.ActorId, "finalized", "");
    }

    /// <summary>Step 3. Afterwards the blob is there with the right hash, and the staging file is gone. A staging file
    /// whose content changed, or a missing one with no blob, makes the artifact FAILED.</summary>
    private Result<bool> Publish(ArtifactInfo a, string actorId)
    {
        string blob = BlobPath(a.Sha256);
        string? stagingName = Db.Scalar("SELECT staging_name FROM artifacts WHERE id = ?", LeafIds.Format(a.Id));
        string? staging = stagingName is not null && Names.IsStagingName(stagingName) ? Path.Combine(_staging, stagingName) : null;
        try
        {
            if (File.Exists(blob))
            {
                if (Names.HashFile(blob).Sha != a.Sha256) return Result<bool>.Fail(LeafErrors.HashMismatch, "existing_blob");
                if (staging is not null) RemoveOwn(staging);
                return Result<bool>.Success(true);
            }
            if (staging is null || !File.Exists(staging))
            {
                MarkFailed(a.Id, actorId, LeafErrors.ArtifactInterrupted);
                return Result<bool>.Fail(LeafErrors.ArtifactInterrupted, "staging_missing");
            }
            var (sha, length) = Names.HashFile(staging);
            if (sha != a.Sha256 || length != a.Length)
            {
                RemoveOwn(staging);
                MarkFailed(a.Id, actorId, LeafErrors.HashMismatch);
                return Result<bool>.Fail(LeafErrors.HashMismatch, "staging");
            }
            return PublishFile(staging, blob, a.Sha256) ? Result<bool>.Success(true) : Result<bool>.Fail(LeafErrors.HashMismatch, "existing_blob");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Result<bool>.Fail(LeafErrors.ArtifactInterrupted, "publish");
        }
    }

    /// <summary>Step 4: the blob row and the asked-for state, in one transaction.</summary>
    private Result<ArtifactInfo> Complete(ArtifactId id, string actorId, string eventKind, string detail) => _reg.Writing(() =>
    {
        var a = LoadArtifact(id);
        if (a is null) return Result<ArtifactInfo>.Fail(LeafErrors.RegistryNotFound, "artifact");
        string? to = Db.Scalar("SELECT finalize_to FROM artifacts WHERE id = ?", LeafIds.Format(id));
        if (a.State != ArtifactState.Staged || to is null) return Result<ArtifactInfo>.Fail(LeafErrors.ArtifactState, StateText(a.State));
        Db.Execute("INSERT OR IGNORE INTO blobs (sha256, byte_length, created_at) VALUES (?, ?, ?)", a.Sha256, a.Length, _reg.NowStamp());
        Db.Execute("UPDATE artifacts SET state = finalize_to, staging_name = NULL, finalized_at = ? WHERE id = ? AND state = 'staged'",
            _reg.NowStamp(), LeafIds.Format(id));
        Event(LeafIds.Format(id), actorId, eventKind, detail);
        Fault?.Invoke("before_ready");
        return Result<ArtifactInfo>.Success(LoadArtifact(id)!);
    });

    private void MarkFailed(ArtifactId id, string actorId, LeafError why) => _reg.Writing(() =>
    {
        if (Db.Execute("UPDATE artifacts SET state = 'failed', error_code = ?, staging_name = NULL WHERE id = ? AND state = 'staged'",
                why.Code, LeafIds.Format(id)) > 0)
            Event(LeafIds.Format(id), actorId, "failed", why.Code);
        return Result<bool>.Success(true);
    });

    public Result<ArtifactInfo> GetArtifact(ActorContext actor, ArtifactId id) => _reg.Reading(() => Visible(actor, id, Permission.Read));

    /// <summary>Read. Every version of the artifact, oldest first.</summary>
    public Result<IReadOnlyList<ArtifactInfo>> ListVersions(ActorContext actor, LogicalArtifactId logical) => _reg.Reading(() =>
    {
        var all = LoadArtifacts("logical_id = ? ORDER BY version", LeafIds.Format(logical));
        if (all.Count == 0 || !_reg.Require(actor, all[0].ProjectId, Permission.Read).Ok)
            return Result<IReadOnlyList<ArtifactInfo>>.Fail(LeafErrors.RegistryNotFound, "artifact");
        return Result<IReadOnlyList<ArtifactInfo>>.Success(all);
    });

    /// <summary>Read. The only way to the content: a read-only stream of a published artifact's blob. Knowing a hash
    /// gives nothing (PRJ-03, ART-01).</summary>
    public Result<Stream> OpenRead(ActorContext actor, ArtifactId id)
    {
        var a = GetArtifact(actor, id);
        if (!a.Ok) return Result<Stream>.Fail(a.Failure!);
        if (!Published(a.Value.State)) return Result<Stream>.Fail(LeafErrors.ArtifactState, StateText(a.Value.State));
        try { return Result<Stream>.Success(new FileStream(BlobPath(a.Value.Sha256), FileMode.Open, FileAccess.Read, FileShare.Read)); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return Result<Stream>.Fail(LeafErrors.BlobMissing, "blob"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result<Stream>.Fail(LeafErrors.BlobMissing, "cannot_open"); }
    }

    /// <summary>Read. Hashes the blob again: HASH_MISMATCH when it changed, BLOB_MISSING when it is gone.</summary>
    public Result<ArtifactInfo> VerifyArtifactHash(ActorContext actor, ArtifactId id)
    {
        var a = GetArtifact(actor, id);
        if (!a.Ok) return a;
        if (!Published(a.Value.State)) return Result<ArtifactInfo>.Fail(LeafErrors.ArtifactState, StateText(a.Value.State));
        return CheckBlob(a.Value) ?? a;
    }

    private Result<ArtifactInfo>? CheckBlob(ArtifactInfo a)
    {
        string blob = BlobPath(a.Sha256);
        try
        {
            if (!File.Exists(blob)) return Result<ArtifactInfo>.Fail(LeafErrors.BlobMissing, "blob");
            var (sha, length) = Names.HashFile(blob);
            return sha == a.Sha256 && length == a.Length ? null : Result<ArtifactInfo>.Fail(LeafErrors.HashMismatch, "blob");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result<ArtifactInfo>.Fail(LeafErrors.BlobMissing, "cannot_open"); }
    }

    /// <summary>Edit, and only a person (actor type user): an agent never approves (V5.5 AGENT rules). REVIEW_REQUIRED
    /// to APPROVED.</summary>
    public Result<ArtifactInfo> ApproveArtifact(ActorContext actor, ArtifactId id) => _reg.Writing(() =>
    {
        var seen = Visible(actor, id, Permission.Read);
        if (!seen.Ok) return seen;
        if (actor.Type != ActorType.User) return Result<ArtifactInfo>.Fail(LeafErrors.RegistryAccessDenied, "only_users_approve");
        var a = Visible(actor, id, Permission.Edit);
        if (!a.Ok) return a;
        if (a.Value.State != ArtifactState.ReviewRequired) return Result<ArtifactInfo>.Fail(LeafErrors.ArtifactState, StateText(a.Value.State));
        if (IsRefused(id)) return Result<ArtifactInfo>.Fail(LeafErrors.ArtifactState, "refused");
        Db.Execute("UPDATE artifacts SET state = 'approved' WHERE id = ? AND state = 'review_required'", LeafIds.Format(id));
        Event(LeafIds.Format(id), actor.ActorId, "approved", "");
        return Result<ArtifactInfo>.Success(LoadArtifact(id)!);
    });

    /// <summary>Edit. Marks the artifact out of date (a newer source version marks it on its own).</summary>
    public Result<ArtifactInfo> MarkStale(ActorContext actor, ArtifactId id) => _reg.Writing(() =>
    {
        var a = Visible(actor, id, Permission.Edit);
        if (!a.Ok) return a;
        if (Db.Execute("UPDATE artifacts SET stale = 1 WHERE id = ? AND stale = 0", LeafIds.Format(id)) > 0)
            Event(LeafIds.Format(id), actor.ActorId, "stale", "manual");
        return Result<ArtifactInfo>.Success(LoadArtifact(id)!);
    });

    /// <summary>Read. Where the artifact came from, step by step up (nearest first, at most 32 steps). Links to anything
    /// the actor cannot see are left out.</summary>
    public Result<IReadOnlyList<LineageEntry>> GetArtifactLineage(ActorContext actor, ArtifactId id) => _reg.Reading(() =>
    {
        var start = Visible(actor, id, Permission.Read);
        if (!start.Ok) return Result<IReadOnlyList<LineageEntry>>.Fail(start.Failure!);
        var result = new List<LineageEntry>();
        var seen = new HashSet<ArtifactId> { id };
        var level = new List<ArtifactId> { id };
        for (int depth = 1; depth <= MaxLineageDepth && level.Count > 0; depth++)
        {
            var next = new List<ArtifactId>();
            foreach (var of in level)
                foreach (var link in LoadLinks(of))
                {
                    if (link.Source is { } s)
                    {
                        var src = LoadSources("id = ?", LeafIds.Format(s)).FirstOrDefault();
                        if (src is not null && _reg.Require(actor, src.ProjectId, Permission.Read).Ok) result.Add(new LineageEntry(depth, of, link, src, null));
                    }
                    else if (link.Input is { } i)
                    {
                        var input = LoadArtifact(i);
                        if (input is null || !_reg.Require(actor, input.ProjectId, Permission.Read).Ok) continue;
                        result.Add(new LineageEntry(depth, of, link, null, input));
                        if (seen.Add(i)) next.Add(i);
                    }
                }
            level = next;
        }
        return Result<IReadOnlyList<LineageEntry>>.Success(result);
    });

    // ------------------------------------------------------------------ export (Z8 A)

    /// <summary>Read on the artifact, Edit on the target folder's project, and the folder registered as read_write.
    /// Copies the published content to a NEW file in that folder (or a folder inside it): never over an existing file;
    /// the same name gets " (2)", " (3)"... It is written to a temporary name first, its hash checked, and only then
    /// given its name. The export is recorded on the artifact. The blob and the source files are not changed.</summary>
    public Result<ExportInfo> ExportCopy(ActorContext actor, ArtifactId id, RootId targetRoot, string? subfolder = null, string? fileName = null)
    {
        var a = GetArtifact(actor, id);
        if (!a.Ok) return Result<ExportInfo>.Fail(a.Failure!);
        if (!Published(a.Value.State)) return Result<ExportInfo>.Fail(LeafErrors.ArtifactState, StateText(a.Value.State));
        string name = fileName ?? a.Value.FileName;
        if (!Names.IsFileName(name)) return Result<ExportInfo>.Fail(LeafErrors.FileNameInvalid, "file_name");
        var folder = _reg.ResolveRoot(actor, targetRoot);
        if (!folder.Ok) return Result<ExportInfo>.Fail(folder.Failure!);
        var edit = _reg.Reading(() => _reg.Require(actor, folder.Value.ProjectId, Permission.Edit, WhenArchived.AllowLeaseHolder));
        if (!edit.Ok) return Result<ExportInfo>.Fail(edit.Failure!);
        if (folder.Value.Access != RootAccess.ReadWrite) return Result<ExportInfo>.Fail(LeafErrors.RegistryAccessDenied, "root_read_only");
        string dir = folder.Value.Path, relDir = "";
        if (subfolder is not null)
        {
            var rel = Names.Relative(subfolder);
            if (!rel.Ok) return Result<ExportInfo>.Fail(rel.Failure!);
            var inside = Names.Inside(folder.Value.Path, rel.Value);
            if (!inside.Ok) return Result<ExportInfo>.Fail(inside.Failure!);
            if (!Directory.Exists(inside.Value)) return Result<ExportInfo>.Fail(LeafErrors.SourceOutsideRoot, "no_such_folder");
            (dir, relDir) = (inside.Value, rel.Value);
        }
        if (CheckBlob(a.Value) is { } broken) return Result<ExportInfo>.Fail(broken.Failure!);
        string part = Path.Combine(dir, ".leaf-" + Guid.CreateVersion7().ToString("N") + ".part");
        try
        {
            using (var input = new FileStream(BlobPath(a.Value.Sha256), FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            {
                input.CopyTo(output, 1 << 16);
                output.Flush(flushToDisk: true);
            }
            if (Names.HashFile(part).Sha != a.Value.Sha256)
            {
                RemoveOwn(part);
                return Result<ExportInfo>.Fail(LeafErrors.HashMismatch, "export");
            }
            string stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name);
            for (int n = 1; n <= MaxExportNumber; n++)
            {
                string candidate = n == 1 ? name : $"{stem} ({n}){ext}";
                string target = Path.Combine(dir, candidate);
                if (File.Exists(target) || Directory.Exists(target)) continue;
                try { File.Move(part, target, overwrite: false); }
                catch (IOException) when (File.Exists(target) || Directory.Exists(target)) { continue; }
                string relative = relDir.Length == 0 ? candidate : relDir + "\\" + candidate;
                _reg.Writing(() =>
                {
                    Event(LeafIds.Format(id), actor.ActorId, "exported", LeafIds.Format(targetRoot) + "|" + relative);
                    return Result<bool>.Success(true);
                });
                return Result<ExportInfo>.Success(new ExportInfo(id, targetRoot, relative, target, a.Value.Sha256));
            }
            RemoveOwn(part);
            return Result<ExportInfo>.Fail(LeafErrors.ExportFailed, "no_free_name");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            RemoveOwn(part);
            return Result<ExportInfo>.Fail(LeafErrors.ExportFailed, "io");
        }
    }

    // ------------------------------------------------------------------ rows and helpers

    private Sqlite Db => _reg.Connection;

    /// <summary>Writes <paramref name="content"/> to a new staging file and takes its SHA-256 (it stops past <see cref="Limit"/>: the
    /// length then says so). S6.83w: also for content from another computer, so that there is still one way a file is made here.</summary>
    private (string Sha, long Length) WriteStaging(string path, Stream content)
    {
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 16];
        long length = 0;
        int n;
        while ((n = content.Read(buffer, 0, buffer.Length)) > 0)
        {
            length += n;
            if (length > Limit) break;
            hash.AppendData(buffer, 0, n);
            output.Write(buffer, 0, n);
        }
        output.Flush(flushToDisk: true);
        return (Convert.ToHexStringLower(hash.GetHashAndReset()), length);
    }

    /// <summary>Moves a checked staging file into the blob folder (never over a file). Someone published the same content first: it
    /// is checked and reused (false: it is not that content). S6.83w: also for content from another computer.</summary>
    private bool PublishFile(string staging, string blob, string sha)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(blob)!);
        try { File.Move(staging, blob, overwrite: false); }
        catch (IOException) when (File.Exists(blob))
        {
            if (Names.HashFile(blob).Sha != sha) return false;
            RemoveOwn(staging);
        }
        File.SetAttributes(blob, File.GetAttributes(blob) | FileAttributes.ReadOnly);
        return true;
    }

    private string BlobPath(string sha) => Path.Combine(_blobs, "sha256", sha[..2], sha);

    private static bool Published(ArtifactState s) => s is ArtifactState.Ready or ArtifactState.ReviewRequired or ArtifactState.Approved;

    /// <summary>The artifact when it exists and the actor has <paramref name="need"/> on its project; otherwise the
    /// same REGISTRY_NOT_FOUND as for an artifact that does not exist (or ACCESS_DENIED when it can see but not do).</summary>
    private Result<ArtifactInfo> Visible(ActorContext actor, ArtifactId id, Permission need, WhenArchived archived = WhenArchived.Refuse)
    {
        var a = LoadArtifact(id);
        if (a is null) return Result<ArtifactInfo>.Fail(LeafErrors.RegistryNotFound, "artifact");
        var p = _reg.Require(actor, a.ProjectId, need, archived);
        if (!p.Ok) return Result<ArtifactInfo>.Fail(p.Failure!.Error == LeafErrors.RegistryNotFound ? new Failure(LeafErrors.RegistryNotFound, "artifact") : p.Failure!);
        return Result<ArtifactInfo>.Success(a);
    }

    /// <summary>Removes a file this store made itself (a staging file or an export's temporary file); never anything
    /// else. A failure to remove is left for <see cref="Reconcile"/>.</summary>
    private void RemoveOwn(string path)
    {
        string name = Path.GetFileName(path);
        bool own = (Names.IsStagingName(name) && string.Equals(Path.GetDirectoryName(path), _staging, StringComparison.OrdinalIgnoreCase))
                   || (name.StartsWith(".leaf-", StringComparison.Ordinal) && name.EndsWith(".part", StringComparison.Ordinal));
        if (!own) return;
        try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void Event(string artifactId, string actorId, string kind, string detail) =>
        Db.Execute("INSERT INTO artifact_events (artifact_id, actor_id, kind, at, detail) VALUES (?, ?, ?, ?, ?)",
            artifactId, actorId, kind, _reg.NowStamp(), detail);

    internal IReadOnlyList<(string Kind, string Actor, string Detail)> Events(ArtifactId id) =>
        Db.Query("SELECT kind, actor_id, detail FROM artifact_events WHERE artifact_id = ? ORDER BY seq", LeafIds.Format(id))
            .Select(r => (r[0]!, r[1]!, r[2]!)).ToList();

    private ArtifactInfo? LoadArtifact(ArtifactId id) => LoadArtifacts("id = ?", LeafIds.Format(id)).FirstOrDefault();

    private List<ArtifactInfo> LoadArtifacts(string where, params object?[] args) =>
        Db.Query("SELECT id, logical_id, version, project_id, state, stale, media_type, file_name, sha256, byte_length, error_code, created_by FROM artifacts WHERE " + where, args)
            .Select(r =>
            {
                LeafIds.TryParse<ArtifactId>(r[0], out var id);
                LeafIds.TryParse<LogicalArtifactId>(r[1], out var logical);
                LeafIds.TryParse<ProjectId>(r[3], out var project);
                return new ArtifactInfo(id, logical, int.Parse(r[2]!, CultureInfo.InvariantCulture), project, ParseState(r[4]!), r[5] == "1",
                    r[6]!, r[7]!, r[8]!, long.Parse(r[9]!, CultureInfo.InvariantCulture), r[10], r[11]!);
            }).ToList();

    private List<SourceInfo> LoadSources(string where, params object?[] args) =>
        Db.Query("SELECT id, project_id, root_id, relative_path, version, sha256, byte_length, modified_at, media_type, " + Schema.Cancelled("sources") + " FROM sources WHERE " + where, args)
            .Select(r =>
            {
                LeafIds.TryParse<SourceId>(r[0], out var id);
                LeafIds.TryParse<ProjectId>(r[1], out var project);
                LeafIds.TryParse<RootId>(r[2], out var root);
                return new SourceInfo(id, project, root, r[3]!, int.Parse(r[4]!, CultureInfo.InvariantCulture), r[5]!,
                    long.Parse(r[6]!, CultureInfo.InvariantCulture), ProjectRegistry.ParseStampOf(r[7]!), r[8]!, r[9] == "1");
            }).ToList();

    private List<ProvenanceLink> LoadLinks(ArtifactId id) =>
        Db.Query("SELECT relation, source_id, input_artifact_id, locator_json FROM provenance WHERE artifact_id = ? ORDER BY created_at, id", LeafIds.Format(id))
            .Select(r => new ProvenanceLink(ParseRelation(r[0]!),
                LeafIds.TryParse<SourceId>(r[1], out var s) ? s : null,
                LeafIds.TryParse<ArtifactId>(r[2], out var i) ? i : null, r[3])).ToList();

    internal static string StateText(ArtifactState s) => s switch
    {
        ArtifactState.Staged => "staged", ArtifactState.Ready => "ready", ArtifactState.ReviewRequired => "review_required",
        ArtifactState.Approved => "approved", _ => "failed",
    };

    private static ArtifactState ParseState(string text) => text switch
    {
        "staged" => ArtifactState.Staged, "ready" => ArtifactState.Ready, "review_required" => ArtifactState.ReviewRequired,
        "approved" => ArtifactState.Approved, _ => ArtifactState.Failed,
    };

    private static string RelationText(Relation r) => r switch
    {
        Relation.DerivedFrom => "derived_from", Relation.ExtractedFrom => "extracted_from", Relation.TranslatedFrom => "translated_from",
        Relation.TestedBy => "tested_by", _ => "cited_by",
    };

    private static Relation ParseRelation(string text) => text switch
    {
        "derived_from" => Relation.DerivedFrom, "extracted_from" => Relation.ExtractedFrom, "translated_from" => Relation.TranslatedFrom,
        "tested_by" => Relation.TestedBy, _ => Relation.CitedBy,
    };
}
