using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Artifacts;

public sealed partial class ArtifactStore
{
    /// <summary>The youngest staging file without a record that repair removes: a Stage that is writing right now has a
    /// file and no record yet, and must not lose it.</summary>
    public static readonly TimeSpan DefaultStagingAge = TimeSpan.FromMinutes(10);

    /// <summary>Z7 A (ADR-0009): repairs what a crash between the file steps and the database leaves. Only the owner of
    /// every workspace in the registry may run it (the store is shared by all of them).
    /// <list type="bullet">
    /// <item>STAGED, Finalize had started (its state was recorded) and the content is safe (staging file or blob with
    /// the right hash): published and finished.</item>
    /// <item>STAGED, Finalize not started, staging file intact: left STAGED (Finalize can still be called).</item>
    /// <item>STAGED, staging file changed, or both staging file and blob gone: FAILED.</item>
    /// <item>A staging file Leaf named (32 hex digits + ".part") with no STAGED record, older than
    /// <paramref name="minStagingAge"/>: removed. Any other file there is only listed.</item>
    /// <item>A blob no artifact uses: only listed, never removed.</item>
    /// <item>A published artifact whose blob is missing or (with <paramref name="verifyHashes"/>) changed: only
    /// listed.</item>
    /// </list>
    /// A second run right after changes nothing.</summary>
    public Result<ReconcileReport> Reconcile(ActorContext actor, bool verifyHashes = true) => Reconcile(actor, verifyHashes, DefaultStagingAge);

    internal Result<ReconcileReport> Reconcile(ActorContext actor, bool verifyHashes, TimeSpan minStagingAge)
    {
        var allowed = _reg.Reading(() => Result<bool>.Success(_reg.OwnsEveryWorkspace(actor)));
        if (!allowed.Ok) return Result<ReconcileReport>.Fail(allowed.Failure!);
        if (!allowed.Value) return Result<ReconcileReport>.Fail(LeafErrors.RegistryAccessDenied, "owner_of_every_workspace");
        try
        {
            return Run(actor, verifyHashes, minStagingAge);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Result<ReconcileReport>.Fail(LeafErrors.ArtifactInterrupted, "reconcile_io");
        }
    }

    private Result<ReconcileReport> Run(ActorContext actor, bool verifyHashes, TimeSpan minStagingAge)
    {
        List<ArtifactId> completed = [], failed = [], still = [], missing = [], corrupt = [];
        List<string> deleted = [], orphans = [], unknown = [];

        var staged = _reg.Reading(() => Result<List<(ArtifactInfo A, string? Staging, string? To)>>.Success(
            Db.Query("SELECT id, staging_name, finalize_to FROM artifacts WHERE state = 'staged' ORDER BY created_at, id")
                .Select(r => (LoadArtifact(LeafIds.TryParse<ArtifactId>(r[0], out var id) ? id : default)!, r[1], r[2])).ToList()));
        if (!staged.Ok) return Result<ReconcileReport>.Fail(staged.Failure!);
        foreach (var (a, stagingName, to) in staged.Value)
        {
            string? staging = stagingName is not null && Names.IsStagingName(stagingName) ? Path.Combine(_staging, stagingName) : null;
            bool hasStaging = staging is not null && File.Exists(staging);
            bool hasBlob = File.Exists(BlobPath(a.Sha256)) && Names.HashFile(BlobPath(a.Sha256)).Sha == a.Sha256;
            if (hasStaging && Names.HashFile(staging!) is var (sha, length) && (sha != a.Sha256 || length != a.Length))
            {
                RemoveOwn(staging!);
                MarkFailed(a.Id, actor.ActorId, LeafErrors.HashMismatch);
                failed.Add(a.Id);
                continue;
            }
            if (!hasStaging && !hasBlob)
            {
                MarkFailed(a.Id, actor.ActorId, LeafErrors.ArtifactInterrupted);
                failed.Add(a.Id);
                continue;
            }
            if (to is null)
            {
                still.Add(a.Id);
                continue;
            }
            var published = Publish(a, actor.ActorId);
            if (!published.Ok) { failed.Add(a.Id); continue; }
            var done = Complete(a.Id, actor.ActorId, "reconciled", "completed");
            (done.Ok ? completed : failed).Add(a.Id);
        }

        var referenced = _reg.Reading(() => Result<(HashSet<string> Staging, HashSet<string> Blobs)>.Success((
            Db.Query("SELECT staging_name FROM artifacts WHERE state = 'staged' AND staging_name IS NOT NULL").Select(r => r[0]!).ToHashSet(StringComparer.OrdinalIgnoreCase),
            Db.Query("SELECT DISTINCT sha256 FROM artifacts WHERE state <> 'failed'").Select(r => r[0]!).ToHashSet(StringComparer.Ordinal))));
        if (!referenced.Ok) return Result<ReconcileReport>.Fail(referenced.Failure!);

        foreach (string file in Directory.EnumerateFileSystemEntries(_staging).OrderBy(f => f, StringComparer.Ordinal))
        {
            string name = Path.GetFileName(file);
            if (!Names.IsStagingName(name) || Directory.Exists(file)) { unknown.Add("staging\\" + name); continue; }
            if (referenced.Value.Staging.Contains(name)) continue;
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < minStagingAge) continue;
            RemoveOwn(file);
            if (!File.Exists(file)) deleted.Add(name);
        }

        string shaRoot = Path.Combine(_blobs, "sha256");
        foreach (string dir in Directory.EnumerateFileSystemEntries(shaRoot).OrderBy(f => f, StringComparer.Ordinal))
        {
            string prefix = Path.GetFileName(dir);
            if (!Directory.Exists(dir) || prefix.Length != 2 || !prefix.All(Uri.IsHexDigit) || prefix != prefix.ToLowerInvariant())
            {
                unknown.Add("blobs\\sha256\\" + prefix);
                continue;
            }
            foreach (string file in Directory.EnumerateFileSystemEntries(dir).OrderBy(f => f, StringComparer.Ordinal))
            {
                string name = Path.GetFileName(file);
                if (!Names.IsSha(name) || name[..2] != prefix || Directory.Exists(file)) unknown.Add("blobs\\sha256\\" + prefix + "\\" + name);
                else if (!referenced.Value.Blobs.Contains(name)) orphans.Add(name);
            }
        }

        var published2 = _reg.Reading(() => Result<List<ArtifactInfo>>.Success(
            LoadArtifacts("state IN ('ready', 'review_required', 'approved') ORDER BY created_at, id")));
        if (!published2.Ok) return Result<ReconcileReport>.Fail(published2.Failure!);
        foreach (var a in published2.Value)
        {
            if (!File.Exists(BlobPath(a.Sha256))) missing.Add(a.Id);
            else if (verifyHashes && CheckBlob(a) is { } bad && bad.Failure!.Error == LeafErrors.HashMismatch) corrupt.Add(a.Id);
        }
        return Result<ReconcileReport>.Success(new ReconcileReport(completed, failed, still, deleted, orphans, missing, corrupt, unknown));
    }
}
