using System.Security.Cryptography;
using Leaf.Artifacts;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Workspace;

/// <summary>S6.14 J2 A (ADR-0033): copies a registered source version into the artifact store.</summary>
public sealed class SourceSnapshots
{
    /// <summary>The largest source file a snapshot copies.</summary>
    public const long MaxBytes = 512L << 20;

    private static readonly ActorContext Me = WorkspaceService.LocalUser;
    private readonly WorkspaceService _s;

    internal SourceSnapshots(WorkspaceService service) => _s = service;

    /// <summary>The artifact holding <paramref name="source"/>'s content (made once per source version, then reused).</summary>
    public Result<ArtifactInfo> Snapshot(SourceId source, CancellationToken cancel = default)
    {
        // Leaf's own copy in work\snapshots: it is removed by Windows when it is closed (DeleteOnClose), whatever happens.
        FileStream? temp = null;
        try
        {
            var resolved = _s.Locked(() => Resolve(source));
            if (!resolved.Ok) return Result<ArtifactInfo>.Fail(resolved.Failure!);
            var (info, path) = resolved.Value;
            if (Changed(info, path)) return SourceChanged();
            cancel.ThrowIfCancellationRequested();

            var existing = _s.Locked(() => Find(info));
            if (!existing.Ok) return Result<ArtifactInfo>.Fail(existing.Failure!);
            if (existing.Value is { } artifact) return Result<ArtifactInfo>.Success(artifact);
            if (info.Length > MaxBytes) return Result<ArtifactInfo>.Fail(LeafErrors.ArtifactTooLarge, "max " + MaxBytes);

            string folder = Path.Combine(_s.BaseFolder, "work", "snapshots");
            Directory.CreateDirectory(folder);
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                string candidate = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
                temp = new FileStream(candidate, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose);
                var output = temp;
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[1 << 16];
                long length = 0;
                while (true)
                {
                    cancel.ThrowIfCancellationRequested();
                    int count = input.Read(buffer, 0, buffer.Length);
                    if (count == 0) break;
                    length += count;
                    if (length > info.Length) return SourceChanged();
                    hash.AppendData(buffer, 0, count);
                    output.Write(buffer, 0, count);
                }
                if (length != info.Length || Convert.ToHexStringLower(hash.GetHashAndReset()) != info.Sha256)
                    return SourceChanged();
            }

            if (Changed(info, path)) return SourceChanged();
            var copy = temp!;
            return _s.Locked(() =>
            {
                cancel.ThrowIfCancellationRequested();
                var current = Resolve(source);
                if (!current.Ok) return Result<ArtifactInfo>.Fail(current.Failure!);
                copy.Flush();
                copy.Position = 0;
                return Publish(info, copy);
            });
        }
        catch (OperationCanceledException) { return Result<ArtifactInfo>.Fail(LeafErrors.SourceUnstable, "cancelled"); }
        catch (FileNotFoundException) { return SourceChanged(); }
        catch (DirectoryNotFoundException) { return SourceChanged(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Result<ArtifactInfo>.Fail(LeafErrors.SourceUnstable, "cannot_read");
        }
        finally
        {
            temp?.Dispose();
        }
    }

    /// <summary>S6.45 (U6 A): a source of <paramref name="project"/> that may be copied for 去背 and 合併 PDF, checked as <see cref="Snapshot"/>
    /// checks it (registered, not cancelled, in its root, not a link, the registered size and time), not larger than <see cref="MaxBytes"/> and
    /// not only in the cloud. Nothing is written here (WS50): the caller copies it, compares the copy's length and SHA-256 with the answer's,
    /// and asks <see cref="StillSame"/> afterwards.</summary>
    public Result<(SourceInfo Info, string Path)> ForCopy(ProjectId project, SourceId source)
    {
        try
        {
            var resolved = _s.Locked(() => Resolve(source));
            if (!resolved.Ok) return resolved;
            var (info, path) = resolved.Value;
            if (info.ProjectId != project) return Result<(SourceInfo, string)>.Fail(LeafErrors.RegistryNotFound, "source");
            if (info.Length > MaxBytes) return Result<(SourceInfo, string)>.Fail(LeafErrors.ArtifactTooLarge, "max " + MaxBytes);
            if (Changed(info, path)) return Result<(SourceInfo, string)>.Fail(LeafErrors.FileChanged, "source_changed");
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.Offline) || attributes.HasFlag(FileAttributes.ReparsePoint)) return Result<(SourceInfo, string)>.Fail(LeafErrors.SourceUnstable, "cannot_read");
            return resolved;
        }
        catch (FileNotFoundException) { return Result<(SourceInfo, string)>.Fail(LeafErrors.FileChanged, "source_changed"); }
        catch (DirectoryNotFoundException) { return Result<(SourceInfo, string)>.Fail(LeafErrors.FileChanged, "source_changed"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result<(SourceInfo, string)>.Fail(LeafErrors.SourceUnstable, "cannot_read"); }
    }

    /// <summary>After the copy: the source is still the registered one (not changed or swapped meanwhile).</summary>
    public bool StillSame(SourceId source, SourceInfo info, string path)
    {
        try { return !Changed(info, path) && _s.Locked(() => Resolve(source)) is { Ok: true } now && now.Value.Path == path; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private Result<(SourceInfo Info, string Path)> Resolve(SourceId source)
    {
        var info = _s.Artifacts.GetSource(Me, source);
        if (!info.Ok) return Result<(SourceInfo, string)>.Fail(info.Failure!);
        if (info.Value.Cancelled) return Result<(SourceInfo, string)>.Fail(LeafErrors.SourceCancelled, "source");
        var root = _s.Reg.ResolveRootFor(Me, info.Value.RootId, Permission.Read);
        if (!root.Ok) return Result<(SourceInfo, string)>.Fail(root.Failure!);
        if (root.Value.ProjectId != info.Value.ProjectId)
            return Result<(SourceInfo, string)>.Fail(LeafErrors.WorkspaceMismatch, "other_project");
        var inside = Names.Inside(root.Value.Path, info.Value.RelativePath);
        return inside.Ok ? Result<(SourceInfo, string)>.Success((info.Value, inside.Value))
            : Result<(SourceInfo, string)>.Fail(inside.Failure!);
    }

    private Result<ArtifactInfo?> Find(SourceInfo info)
    {
        var ids = _s.Reg.Connection.Query(
            "SELECT a.id FROM artifacts a JOIN provenance p ON p.artifact_id = a.id " +
            "WHERE a.project_id = ? AND p.source_id = ? AND p.relation = 'derived_from' AND a.sha256 = ? " +
            "AND a.state IN ('ready', 'approved') AND a.stale = 0 ORDER BY a.id LIMIT 1",
            LeafIds.Format(info.ProjectId), LeafIds.Format(info.Id), info.Sha256);
        if (ids.Count == 0) return Result<ArtifactInfo?>.Success(null);
        if (!LeafIds.TryParse<ArtifactId>(ids[0][0], out var id))
            return Result<ArtifactInfo?>.Fail(LeafErrors.DbError, "artifact_id");
        var artifact = _s.Artifacts.GetArtifact(Me, id);
        if (!artifact.Ok) return Result<ArtifactInfo?>.Fail(artifact.Failure!);
        return Result<ArtifactInfo?>.Success(artifact.Value is { Stale: false, State: ArtifactState.Ready or ArtifactState.Approved }
            ? artifact.Value : null);
    }

    private Result<ArtifactInfo> Publish(SourceInfo info, FileStream content)
    {
        var existing = Find(info);
        if (!existing.Ok) return Result<ArtifactInfo>.Fail(existing.Failure!);
        if (existing.Value is { } artifact) return Result<ArtifactInfo>.Success(artifact);

        var staged = _s.Artifacts.Stage(Me, info.ProjectId,
            new StageRequest(Path.GetFileName(info.RelativePath), info.MediaType, content,
                IdempotencyKey: "source-snapshot:" + LeafIds.Format(info.Id),
                Provenance: [new ProvenanceLink(Relation.DerivedFrom, info.Id, null)]));
        if (!staged.Ok) return staged;
        if (staged.Value.Sha256 != info.Sha256) return Result<ArtifactInfo>.Fail(LeafErrors.HashMismatch, "artifact");
        if (!staged.Value.Stale && staged.Value.State is ArtifactState.Ready or ArtifactState.Approved)
            return Find(info) is { Ok: true, Value: { } published } ? Result<ArtifactInfo>.Success(published)
                : Result<ArtifactInfo>.Fail(LeafErrors.IdempotencyConflict, "idempotency_key");
        if (staged.Value.Stale) return Result<ArtifactInfo>.Fail(LeafErrors.ArtifactState, "stale");

        var done = _s.Artifacts.Finalize(Me, staged.Value.Id, reviewRequired: false);
        if (!done.Ok && done.Failure!.Error == LeafErrors.ArtifactState &&
            Find(info) is { Ok: true, Value: { } raced })
            return Result<ArtifactInfo>.Success(raced);
        return done.Ok && done.Value.Sha256 != info.Sha256
            ? Result<ArtifactInfo>.Fail(LeafErrors.HashMismatch, "artifact") : done;
    }

    /// <summary>Not the registered version any more: missing, another length, or another time AND other content (a
    /// file only touched keeps its registered version: re-registering the same content keeps the old time, S6.3).</summary>
    private static bool Changed(SourceInfo source, string path)
    {
        var file = new FileInfo(path);
        if (file.Length != source.Length) return true;
        if (file.LastWriteTimeUtc == source.ModifiedAt.UtcDateTime) return false;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, FileOptions.SequentialScan);
        return Convert.ToHexStringLower(SHA256.HashData(stream)) != source.Sha256;
    }

    private static Result<ArtifactInfo> SourceChanged() =>
        Result<ArtifactInfo>.Fail(LeafErrors.FileChanged, "source_changed");
}
