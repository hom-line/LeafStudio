using System.Globalization;
using System.Security.Cryptography;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Workspace;

/// <summary>VW0a (V7, W1 A): a file or folder with its Leaf ID. <see cref="FullPath"/> is where it is now (for a reference:
/// the file outside the project folders). <see cref="State"/>: ok, changed (a reference whose original was changed), missing.</summary>
public sealed record FileAssetInfo(Guid Id, ProjectId ProjectId, RootId? RootId, string? RelPath, string FullPath, bool Folder,
    string? Volume, string? Index, long Length, DateTimeOffset Modified, string? Sha256, string State, DateTimeOffset Updated)
{
    public bool IsReference => RootId is null;
}

/// <summary>One line of what happened to a file (file_asset_events).</summary>
public sealed record FileAssetEvent(Guid Asset, DateTimeOffset At, string Kind, string? From, string? To, string By);

/// <summary>What <see cref="FileOps.BuildAssets"/> did. <see cref="NotDone"/>: folders not gone into, because the limit was reached.</summary>
public sealed record AssetBuild(int Added, int Known, int NotDone)
{
    public bool Cut => NotDone > 0;
}

/// <summary>W2 A: a file changed outside Leaf that was found again: 〈舊名〉被移動過，已更新位置，現在叫〈新名〉.</summary>
public sealed record AssetFound(Guid Asset, string OldPath, string NewPath);

/// <summary>A change the project watcher saw: created, deleted, changed or renamed (<see cref="From"/>: the old path).</summary>
public sealed record AssetChange(string Kind, string Path, bool Folder, string? From = null);

/// <summary>VW0a (spec _handoff/VW0_EXPLORER_BASE_SPEC_zh_TW.md 2-4, W1, W2, W4, W5 A): every file and folder of a project
/// has a Leaf ID that stays through 改名 and 搬移. Only the catalog is written here, never the person's files. In order: what
/// Leaf itself changed is followed directly; a rename the watcher saw is followed by its old name; a file that went and came
/// back elsewhere is the same one when Windows' file number on the same drive is the same, or, with no file number, when
/// size, time and SHA-256 are the same; nothing matches: 找不到 (missing). Files are read outside the lock, the catalog
/// written inside it.</summary>
public sealed partial class FileOps
{
    public const int MaxAssets = 20_000;

    /// <summary>Files larger than this get no SHA-256 when they have no file number (step 4 then needs size and time only).</summary>
    public const long MaxHashBytes = 256L << 20;

    private sealed record Seen(RootInfo Root, string Rel, string Full, bool Folder, long Length, DateTimeOffset Modified, FileIdentity.Id? Id, string? Sha);

    // ------------------------------------------------------------------ reading

    /// <summary>The project's files with an ID (references too), in path order.</summary>
    public Result<IReadOnlyList<FileAssetInfo>> Assets(ProjectId project) => _s.Locked(() => _s.Reg.Reading(() =>
    {
        var need = _s.Reg.Require(Me, project, Permission.Read, WhenArchived.Allow);
        if (!need.Ok) return Result<IReadOnlyList<FileAssetInfo>>.Fail(need.Failure!);
        return Result<IReadOnlyList<FileAssetInfo>>.Success(LoadAssets(project, Roots(project)).OrderBy(a => a.FullPath, StringComparer.OrdinalIgnoreCase).ToList());
    }));

    /// <summary>What happened to one file, oldest first.</summary>
    public Result<IReadOnlyList<FileAssetEvent>> AssetEvents(Guid asset) => _s.Locked(() => _s.Reg.Reading(() =>
    {
        string? project = _s.Reg.Connection.Scalar("SELECT project_id FROM file_assets WHERE id = ?", asset.ToString("D"));
        if (project is null || !LeafIds.TryParse<ProjectId>(project, out var p) || !_s.Reg.Require(Me, p, Permission.Read, WhenArchived.Allow).Ok)
            return Result<IReadOnlyList<FileAssetEvent>>.Fail(LeafErrors.RegistryNotFound, "asset");
        return Result<IReadOnlyList<FileAssetEvent>>.Success(_s.Reg.Connection.Query(
                "SELECT asset_id, at, kind, from_path, to_path, by FROM file_asset_events WHERE asset_id = ? ORDER BY at, rowid", asset.ToString("D"))
            .Select(r => new FileAssetEvent(Guid.Parse(r[0]!), ProjectRegistry.ParseStampOf(r[1]!), r[2]!, r[3], r[4], r[5]!)).ToList());
    }));

    /// <summary>Whether the project's IDs were built (W1 A: the first time its canvas opens). Until then nothing follows its files.</summary>
    public bool HasAssets(ProjectId project) => _s.Locked(() => _s.Reg.Reading(() => Result<bool>.Success(
        _s.Reg.Connection.Scalar("SELECT count(*) FROM file_assets WHERE project_id = ? AND root_id IS NOT NULL", LeafIds.Format(project)) != "0"))).Value;

    // ------------------------------------------------------------------ W1: building

    /// <summary>W1 A: gives every file and folder of the project's folders an ID (those that have one keep it), level by level,
    /// at most <paramref name="max"/>; the folders not gone into are counted. Links are not followed. Call off the UI thread.</summary>
    public Result<AssetBuild> BuildAssets(ProjectId project, CancellationToken cancel = default, int max = MaxAssets)
    {
        var need = _s.Locked(() => _s.Reg.Reading(() => _s.Reg.Require(Me, project, Permission.Read, WhenArchived.Allow)));
        if (!need.Ok) return Result<AssetBuild>.Fail(need.Failure!);
        var roots = _s.Locked(() => Result<List<RootInfo>>.Success(Roots(project))).Value;
        var known = _s.Locked(() => _s.Reg.Reading(() => Result<HashSet<string>>.Success(_s.Reg.Connection
            .Query("SELECT root_id, rel_path FROM file_assets WHERE project_id = ? AND root_id IS NOT NULL", LeafIds.Format(project))
            .Select(r => r[0] + "|" + r[1]).ToHashSet(StringComparer.OrdinalIgnoreCase)))).Value;
        var found = new List<Seen>();
        int notDone = 0, have = 0;
        var level = roots.Select(r => (Root: r, Rel: "", Full: r.Path.TrimEnd('\\'))).ToList();
        while (level.Count > 0)
        {
            var next = new List<(RootInfo Root, string Rel, string Full)>();
            for (int i = 0; i < level.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                var (root, rel, full) = level[i];
                if (have >= max)
                {
                    notDone += level.Count - i;
                    break;
                }
                foreach (var entry in Entries(full))
                {
                    string childRel = Join(rel, entry.Name), childFull = Path.Combine(full, entry.Name);
                    bool folder = (entry.Attributes & FileAttributes.Directory) != 0;
                    bool link = (entry.Attributes & FileAttributes.ReparsePoint) != 0;
                    if (have < max)
                    {
                        have++;
                        if (!known.Contains(LeafIds.Format(root.Id) + "|" + childRel)) found.Add(Look(root, childRel, childFull, entry));
                        if (folder && !link) next.Add((root, childRel, childFull));
                    }
                    else if (folder && !link) notDone++;
                }
            }
            level = have >= max ? [] : next;
            if (have >= max) notDone += next.Count;
        }
        var written = _s.Locked(() => _s.Reg.Writing(() =>
        {
            string now = _s.Reg.NowStamp();
            foreach (var s in found) Insert(project, s, now, "scan");
            return Result<int>.Success(found.Count);
        }));
        return written.Ok ? Result<AssetBuild>.Success(new AssetBuild(written.Value, known.Count, notDone)) : Result<AssetBuild>.Fail(written.Failure!);
    }

    private static IEnumerable<FileSystemInfo> Entries(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 })
                .Where(e => !IsTempName(e.Name)).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>What is at <paramref name="full"/> now: size, time, Windows' file number, and the SHA-256 when there is no file
    /// number (W2 step 4). A file only online is known by its name only: nothing is read from it.</summary>
    private static Seen Look(RootInfo root, string rel, string full, FileSystemInfo? info = null)
    {
        info ??= Directory.Exists(full) ? new DirectoryInfo(full) : new FileInfo(full);
        bool folder = (info.Attributes & FileAttributes.Directory) != 0;
        bool online = (info.Attributes & (FileAttributes.Offline | (FileAttributes)0x400000 | (FileAttributes)0x40000)) != 0;
        long length = !folder && info is FileInfo f ? f.Length : 0;
        var id = online ? null : FileIdentity.Of(full);
        string? sha = !folder && !online && id is null && length <= MaxHashBytes ? Hash(full) : null;
        return new Seen(root, rel, full, folder, length, info.LastWriteTimeUtc, id, sha);
    }

    private static string? Hash(string full)
    {
        try
        {
            using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Convert.ToHexStringLower(SHA256.HashData(stream));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    // ------------------------------------------------------------------ step 1: what Leaf itself changed

    /// <summary>Step 1 (W2 A, said to no one): a change made in Leaf (檔案總管 now, 專案畫布 from VW1). Inside the write of its
    /// file_operations row. <paramref name="action"/> as recorded; restore follows what it did (a target: moved back; none: gone).</summary>
    private void FollowLeaf(string action, List<RootInfo> roots, string fullPath, string? targetFullPath, string result)
    {
        if (result != "ok") return;
        var at = RootOf(roots, fullPath);
        var project = at?.Root.ProjectId ?? (targetFullPath is null ? null : RootOf(roots, targetFullPath)?.Root.ProjectId);
        if (project is not { } p || _s.Reg.Connection.Scalar("SELECT count(*) FROM file_assets WHERE project_id = ? AND root_id IS NOT NULL", LeafIds.Format(p)) == "0")
            return;
        string now = _s.Reg.NowStamp();
        bool moves = action is "rename" or "move" || action == "restore" && targetFullPath is not null;
        if (moves && targetFullPath is not null)
        {
            var asset = At(p, roots, fullPath);
            var target = RootOf(roots, targetFullPath);
            if (asset is null)
            {
                if (target is { } t && t.Root.ProjectId == p && t.Rel.Length > 0 && Exists(targetFullPath)) Insert(p, Look(t.Root, t.Rel, targetFullPath), now, "leaf");
                return;
            }
            if (target is not { } to || to.Root.ProjectId != p || to.Rel.Length == 0)
            {
                Missing(asset, now, "leaf", subtree: true);
                return;
            }
            Move(asset, to.Root, to.Rel, now, Kind(fullPath, targetFullPath), "leaf");
            return;
        }
        string madePath = targetFullPath ?? fullPath;
        if (action is "mkdir" or "newfile" or "copy" && RootOf(roots, madePath) is { } made
            && made.Root.ProjectId == p && made.Rel.Length > 0 && Exists(madePath) && At(p, roots, madePath) is null)
        {
            var seen = Look(made.Root, made.Rel, madePath);
            Insert(p, seen, now, "leaf");
            if (seen.Folder)
                foreach (var e in Directory.EnumerateFileSystemEntries(madePath, "*", SearchOption.AllDirectories).Take(MaxAssets))
                    if (RootOf(roots, e) is { } inner && At(p, roots, e) is null) Insert(p, Look(inner.Root, inner.Rel, e), now, "leaf");
            return;
        }
        if (action is "delete" or "delete_forever" or "restore" && At(p, roots, fullPath) is { } gone && !Exists(fullPath))
            Missing(gone, now, "leaf", subtree: true);
    }

    private static bool Exists(string full) => File.Exists(full) || Directory.Exists(full);

    private static string Kind(string from, string to) =>
        string.Equals(Path.GetDirectoryName(from), Path.GetDirectoryName(to), StringComparison.OrdinalIgnoreCase) ? "renamed" : "moved";

    // ------------------------------------------------------------------ steps 2-5: what the watcher saw

    /// <summary>W2 A steps 2-5: follows what the project watcher saw outside Leaf. Returns those found again under another name or
    /// in another folder (the page says so, with 不是這個); the items under a folder that moved are not said again. Nothing
    /// happens before the project's IDs are built. Call off the UI thread.</summary>
    public Result<IReadOnlyList<AssetFound>> FollowWatcher(ProjectId project, IReadOnlyList<AssetChange> changes)
    {
        if (changes.Count == 0 || !HasAssets(project)) return Result<IReadOnlyList<AssetFound>>.Success([]);
        var roots = _s.Locked(() => Result<List<RootInfo>>.Success(Roots(project))).Value;
        // read the files first, outside the lock
        var looks = new Dictionary<string, Seen>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in changes)
            if (c.Kind is "created" or "changed" or "renamed" && !looks.ContainsKey(c.Path) && RootOf(roots, c.Path) is { } place && place.Rel.Length > 0 && Exists(c.Path))
                looks[c.Path] = Look(place.Root, place.Rel, c.Path);
        var said = new List<AssetFound>();
        var done = _s.Locked(() => _s.Reg.Writing(() =>
        {
            string now = _s.Reg.NowStamp();
            var movedFolders = new List<string>();
            bool Under(string path) => movedFolders.Any(f => Within(path, f) && !string.Equals(path, f, StringComparison.OrdinalIgnoreCase));
            foreach (var c in changes)
            {
                var place = RootOf(roots, c.Path);
                if (place is not { } here || here.Rel.Length == 0) continue;
                switch (c.Kind)
                {
                    case "renamed" when c.From is not null:
                        if (At(project, roots, c.From) is { } was)
                        {
                            Move(was, here.Root, here.Rel, now, Kind(c.From, c.Path), "watcher");
                            if (!Under(c.Path)) said.Add(new AssetFound(was.Id, c.From, c.Path));
                            if (c.Folder) movedFolders.Add(c.Path);
                        }
                        else if (looks.TryGetValue(c.Path, out var made) && At(project, roots, c.Path) is null) Insert(project, made, now, "watcher");
                        break;
                    case "deleted":
                        if (At(project, roots, c.Path) is { State: not "missing" } gone && !Exists(c.Path)) Missing(gone, now, "watcher", subtree: false);
                        break;
                    case "changed":
                        if (At(project, roots, c.Path) is { } changed && looks.TryGetValue(c.Path, out var nowSeen))
                            Refresh(changed, nowSeen, now, "watcher");
                        break;
                    case "created":
                        if (!looks.TryGetValue(c.Path, out var seen)) break;
                        if (At(project, roots, c.Path) is { } there)
                        {
                            if (there.State == "missing") Refresh(there, seen, now, "watcher");
                            break;
                        }
                        if (Match(project, roots, seen) is { } same)
                        {
                            string old = same.FullPath;
                            Move(same, here.Root, here.Rel, now, Kind(old, c.Path), "watcher");
                            if (!Under(c.Path)) said.Add(new AssetFound(same.Id, old, c.Path));
                            if (seen.Folder) movedFolders.Add(c.Path);
                        }
                        else Insert(project, seen, now, "watcher");
                        break;
                }
            }
            return Result<int>.Success(said.Count);
        }));
        return done.Ok ? Result<IReadOnlyList<AssetFound>>.Success(said) : Result<IReadOnlyList<AssetFound>>.Fail(done.Failure!);
    }

    /// <summary>Steps 3 and 4: a file that is gone (missing, or not where it was) and is the same as <paramref name="seen"/>.</summary>
    private FileAssetInfo? Match(ProjectId project, List<RootInfo> roots, Seen seen)
    {
        var gone = LoadAssets(project, roots).Where(a => !a.IsReference && a.Folder == seen.Folder && (a.State == "missing" || !Exists(a.FullPath))).ToList();
        if (seen.Id is { } id)
            return gone.FirstOrDefault(a => a.Volume == id.Volume && a.Index == id.Index);
        if (seen.Folder || seen.Sha is null) return null;
        return gone.FirstOrDefault(a => a.Index is null && a.Length == seen.Length && a.Modified == Trim(seen.Modified) && a.Sha256 == seen.Sha);
    }

    /// <summary>不是這個 (W2 A): the last time this file was found again was wrong. It goes back to where it was, as 找不到; what is
    /// at the new place becomes a file of its own.</summary>
    public Result<FileAssetInfo> NotThis(Guid asset)
    {
        var done = _s.Locked(() => _s.Reg.Writing(() =>
        {
            var row = _s.Reg.Connection.Query("SELECT project_id FROM file_assets WHERE id = ?", asset.ToString("D")).FirstOrDefault();
            if (row is null || !LeafIds.TryParse<ProjectId>(row[0], out var p) || !_s.Reg.Require(Me, p, Permission.Read, WhenArchived.Allow).Ok)
                return Result<(FileAssetInfo, string)>.Fail(LeafErrors.RegistryNotFound, "asset");
            var last = _s.Reg.Connection.Query("SELECT from_path, to_path FROM file_asset_events WHERE asset_id = ? AND by = 'watcher' AND kind IN ('moved', 'renamed') " +
                "ORDER BY at DESC, rowid DESC LIMIT 1", asset.ToString("D")).FirstOrDefault();
            var roots = Roots(p);
            if (last is null || last[0] is not { } from || last[1] is not { } to || RootOf(roots, from) is not { } back || back.Rel.Length == 0)
                return Result<(FileAssetInfo, string)>.Fail(LeafErrors.RegistryNotFound, "found");
            var a = LoadAssets(p, roots).First(x => x.Id == asset);
            string now = _s.Reg.NowStamp();
            Move(a, back.Root, back.Rel, now, Kind(to, from), "leaf");
            var moved = LoadAssets(p, roots).First(x => x.Id == asset);
            Missing(moved, now, "leaf", subtree: true);
            return Result<(FileAssetInfo, string)>.Success((LoadAssets(p, roots).First(x => x.Id == asset), to));
        }));
        if (!done.Ok) return Result<FileAssetInfo>.Fail(done.Failure!);
        // what is at the new place is a file of its own (read outside the lock)
        var (missing, newPath) = done.Value;
        var roots2 = _s.Locked(() => Result<List<RootInfo>>.Success(Roots(missing.ProjectId))).Value;
        if (Exists(newPath) && RootOf(roots2, newPath) is { } place && place.Rel.Length > 0)
        {
            var seen = Look(place.Root, place.Rel, newPath);
            _s.Locked(() => _s.Reg.Writing(() =>
            {
                if (At(missing.ProjectId, roots2, newPath) is null) Insert(missing.ProjectId, seen, _s.Reg.NowStamp(), "leaf");
                return Result<int>.Success(0);
            }));
        }
        return Result<FileAssetInfo>.Success(missing);
    }

    // ------------------------------------------------------------------ W4, W5: references

    /// <summary>W5 A: a file or folder outside the project folders, kept by its full path, read only. <paramref name="whyNot"/>
    /// (the caller's rule: Leaf Studio's own folders, Windows' folder) refuses with its reason. Inside one of the project's
    /// folders it is not a reference: ROOT_INVALID (inside_project).</summary>
    public Result<FileAssetInfo> AddReference(ProjectId project, string fullPath, Func<string, string?>? whyNot = null)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || !Path.IsPathFullyQualified(fullPath)) return Result<FileAssetInfo>.Fail(LeafErrors.RootInvalid, "path");
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fullPath));
        if (whyNot?.Invoke(full) is { } why) return Result<FileAssetInfo>.Fail(LeafErrors.RootInvalid, why);
        if (!Exists(full)) return Result<FileAssetInfo>.Fail(LeafErrors.RegistryNotFound, "path");
        var roots = _s.Locked(() => Result<List<RootInfo>>.Success(Roots(project))).Value;
        if (RootOf(roots, full) is not null) return Result<FileAssetInfo>.Fail(LeafErrors.RootInvalid, "inside_project");
        var seen = Look(roots.FirstOrDefault() ?? new RootInfo(default, project, "", RootAccess.Read), "", full) with { Sha = null };
        return _s.Locked(() => _s.Reg.Writing(() =>
        {
            var need = _s.Reg.Require(Me, project, Permission.Edit);
            if (!need.Ok) return Result<FileAssetInfo>.Fail(need.Failure!);
            if (LoadAssets(project, roots).FirstOrDefault(a => a.IsReference && string.Equals(a.FullPath, full, StringComparison.OrdinalIgnoreCase)) is { } had)
                return Result<FileAssetInfo>.Success(had);
            Guid id = Insert(project, seen, _s.Reg.NowStamp(), "leaf", reference: true);
            return Result<FileAssetInfo>.Success(LoadAssets(project, roots).First(a => a.Id == id));
        }));
    }

    /// <summary>W4 A (when the canvas opens and every 5 minutes): compares each reference's size and time with what was kept.
    /// Different: changed (● 原件已更新) until <see cref="KnowChange"/>; gone: missing; back as it was: ok again. A file only
    /// online is compared by name only. Returns the references that are changed or missing now.</summary>
    public Result<IReadOnlyList<FileAssetInfo>> CheckReferences(ProjectId project)
    {
        var refs = _s.Locked(() => _s.Reg.Reading(() => Result<List<FileAssetInfo>>.Success(LoadAssets(project, []).Where(a => a.IsReference).ToList()))).Value;
        var now = refs.Select(r => (Ref: r, Here: Exists(r.FullPath), Info: Exists(r.FullPath) ? Facts(r.FullPath) : default)).ToList();
        var done = _s.Locked(() => _s.Reg.Writing(() =>
        {
            string stamp = _s.Reg.NowStamp();
            foreach (var (r, here, info) in now)
            {
                if (!here)
                {
                    if (r.State != "missing") SetState(r, "missing", stamp, "missing", "scan");
                    continue;
                }
                bool same = info.Online || info.Length == r.Length && Trim(info.Modified) == r.Modified;
                if (!same && r.State != "changed") SetState(r, "changed", stamp, "changed", "scan");
                else if (same && r.State != "ok") SetState(r, "ok", stamp, "found", "scan");
            }
            return Result<List<FileAssetInfo>>.Success(LoadAssets(project, []).Where(a => a.IsReference && a.State != "ok").ToList());
        }));
        return done.Ok ? Result<IReadOnlyList<FileAssetInfo>>.Success(done.Value) : Result<IReadOnlyList<FileAssetInfo>>.Fail(done.Failure!);
    }

    /// <summary>知道了 (W4 A): a changed reference is ok again, with the original's size and time as they are now.</summary>
    public Result<FileAssetInfo> KnowChange(Guid asset)
    {
        var row = _s.Locked(() => _s.Reg.Reading(() => Result<string?[]?>.Success(_s.Reg.Connection.Query(
            "SELECT project_id, full_path FROM file_assets WHERE id = ? AND state = 'changed'", asset.ToString("D")).FirstOrDefault()))).Value;
        if (row is null || !LeafIds.TryParse<ProjectId>(row[0], out var p) || row[1] is not { } full) return Result<FileAssetInfo>.Fail(LeafErrors.RegistryNotFound, "asset");
        var info = Facts(full);
        return _s.Locked(() => _s.Reg.Writing(() =>
        {
            var need = _s.Reg.Require(Me, p, Permission.Read, WhenArchived.Allow);
            if (!need.Ok) return Result<FileAssetInfo>.Fail(need.Failure!);
            string now = _s.Reg.NowStamp();
            _s.Reg.Connection.Execute("UPDATE file_assets SET state = 'ok', byte_length = ?, modified_at = ?, updated_at = ? WHERE id = ?",
                info.Length, ProjectRegistry.StampOf(Trim(info.Modified)), now, asset.ToString("D"));
            Event(asset, now, "found", full, full, "leaf");
            return Result<FileAssetInfo>.Success(LoadAssets(p, []).First(a => a.Id == asset));
        }));
    }

    private static (long Length, DateTimeOffset Modified, bool Online) Facts(string full)
    {
        FileSystemInfo info = Directory.Exists(full) ? new DirectoryInfo(full) : new FileInfo(full);
        bool online = (info.Attributes & (FileAttributes.Offline | (FileAttributes)0x400000 | (FileAttributes)0x40000)) != 0;
        return (info is FileInfo f ? f.Length : 0, info.LastWriteTimeUtc, online);
    }

    // ------------------------------------------------------------------ the catalog (inside the lock)

    private List<RootInfo> Roots(ProjectId project) => _s.Content(project) is { Ok: true } c ? c.Value.Roots.ToList() : [];

    private List<FileAssetInfo> LoadAssets(ProjectId project, List<RootInfo> roots)
    {
        var paths = roots.ToDictionary(r => LeafIds.Format(r.Id), r => r.Path.TrimEnd('\\'), StringComparer.OrdinalIgnoreCase);
        return _s.Reg.Connection.Query("SELECT id, root_id, rel_path, full_path, is_folder, volume, file_index, byte_length, modified_at, sha256, state, updated_at " +
                "FROM file_assets WHERE project_id = ?", LeafIds.Format(project))
            .Where(r => r[1] is null || paths.ContainsKey(r[1]!))
            .Select(r =>
            {
                RootId? root = r[1] is { } rid && LeafIds.TryParse<RootId>(rid, out var x) ? x : null;
                string full = r[3] ?? paths[r[1]!] + "\\" + r[2];
                return new FileAssetInfo(Guid.Parse(r[0]!), project, root, r[2], full, r[4] == "1", r[5], r[6],
                    long.Parse(r[7]!, CultureInfo.InvariantCulture), ProjectRegistry.ParseStampOf(r[8]!), r[9], r[10]!, ProjectRegistry.ParseStampOf(r[11]!));
            }).ToList();
    }

    private FileAssetInfo? At(ProjectId project, List<RootInfo> roots, string fullPath) =>
        RootOf(roots, fullPath) is { } place && place.Rel.Length > 0
            ? _s.Reg.Connection.Query("SELECT id FROM file_assets WHERE root_id = ? AND rel_path = ?", LeafIds.Format(place.Root.Id), place.Rel).FirstOrDefault() is { } row
                ? LoadAssets(project, roots).FirstOrDefault(a => a.Id == Guid.Parse(row[0]!)) : null
            : null;

    /// <summary>Times are kept to the 100 ns the catalog's stamps hold.</summary>
    private static DateTimeOffset Trim(DateTimeOffset t) => ProjectRegistry.ParseStampOf(ProjectRegistry.StampOf(t));

    private Guid Insert(ProjectId project, Seen s, string now, string by, bool reference = false)
    {
        Guid id = Guid.CreateVersion7();
        _s.Reg.Connection.Execute("INSERT INTO file_assets (id, project_id, root_id, rel_path, full_path, is_folder, volume, file_index, byte_length, modified_at, sha256, state, " +
            "version_group, created_at, updated_at) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, 'ok', NULL, ?, ?)",
            id.ToString("D"), LeafIds.Format(project), reference ? null : LeafIds.Format(s.Root.Id), reference ? null : s.Rel, reference ? s.Full : null,
            s.Folder ? 1 : 0, s.Id?.Volume, s.Id?.Index, s.Length, ProjectRegistry.StampOf(Trim(s.Modified)), s.Sha, now, now);
        Event(id, now, "found", null, s.Full, by);
        return id;
    }

    /// <summary>The file (and, for a folder, everything under it) is now at <paramref name="rel"/> in <paramref name="root"/>.</summary>
    private void Move(FileAssetInfo a, RootInfo root, string rel, string now, string kind, string by)
    {
        string to = root.Path.TrimEnd('\\') + "\\" + rel;
        _s.Reg.Connection.Execute("UPDATE file_assets SET root_id = ?, rel_path = ?, state = 'ok', updated_at = ? WHERE id = ?",
            LeafIds.Format(root.Id), rel, now, a.Id.ToString("D"));
        Event(a.Id, now, kind, a.FullPath, to, by);
        if (!a.Folder || a.RootId is not { } fromRoot) return;
        string prefix = a.RelPath + "\\";
        foreach (var row in _s.Reg.Connection.Query("SELECT id, rel_path FROM file_assets WHERE root_id = ? AND substr(rel_path, 1, ?) = ? COLLATE NOCASE",
                     LeafIds.Format(fromRoot), prefix.Length, prefix))
        {
            string childRel = rel + "\\" + row[1]![prefix.Length..];
            _s.Reg.Connection.Execute("UPDATE file_assets SET root_id = ?, rel_path = ?, updated_at = ? WHERE id = ?", LeafIds.Format(root.Id), childRel, now, row[0]);
            Event(Guid.Parse(row[0]!), now, "moved", a.FullPath + "\\" + row[1]![prefix.Length..], to + "\\" + row[1]![prefix.Length..], by);
        }
    }

    private void Missing(FileAssetInfo a, string now, string by, bool subtree)
    {
        SetState(a, "missing", now, "missing", by);
        if (!subtree || !a.Folder || a.RootId is not { } root) return;
        string prefix = a.RelPath + "\\";
        foreach (var row in _s.Reg.Connection.Query("SELECT id, rel_path FROM file_assets WHERE root_id = ? AND substr(rel_path, 1, ?) = ? COLLATE NOCASE AND state <> 'missing'",
                     LeafIds.Format(root), prefix.Length, prefix))
        {
            _s.Reg.Connection.Execute("UPDATE file_assets SET state = 'missing', updated_at = ? WHERE id = ?", now, row[0]);
            Event(Guid.Parse(row[0]!), now, "missing", null, null, by);
        }
    }

    private void Refresh(FileAssetInfo a, Seen s, string now, string by)
    {
        _s.Reg.Connection.Execute("UPDATE file_assets SET state = 'ok', byte_length = ?, modified_at = ?, sha256 = ?, volume = coalesce(?, volume), file_index = coalesce(?, file_index), " +
            "updated_at = ? WHERE id = ?", s.Length, ProjectRegistry.StampOf(Trim(s.Modified)), s.Sha, s.Id?.Volume, s.Id?.Index, now, a.Id.ToString("D"));
        Event(a.Id, now, a.State == "missing" ? "found" : "changed", null, s.Full, by);
    }

    private void SetState(FileAssetInfo a, string state, string now, string kind, string by)
    {
        _s.Reg.Connection.Execute("UPDATE file_assets SET state = ?, updated_at = ? WHERE id = ?", state, now, a.Id.ToString("D"));
        Event(a.Id, now, kind, kind == "missing" ? a.FullPath : null, kind == "missing" ? null : a.FullPath, by);
    }

    private void Event(Guid asset, string now, string kind, string? from, string? to, string by) =>
        _s.Reg.Connection.Execute("INSERT INTO file_asset_events (id, asset_id, at, kind, from_path, to_path, by) VALUES (?, ?, ?, ?, ?, ?, ?)",
            Guid.CreateVersion7().ToString("D"), asset.ToString("D"), now, kind, from, to, by);
}
