using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Workspace;

/// <summary>VW0b (W12 A): where a file is. <see cref="Asset"/>: its Leaf ID (null: in a project folder, but the project's IDs
/// are not built yet). <see cref="Reference"/>: a file outside the project folders that the project refers to. <see cref="State"/>:
/// ok, changed or missing (for missing, <see cref="FullPath"/> is the last place Leaf knew).</summary>
public sealed record FileLocation(ProjectId Project, Guid? Asset, string FullPath, bool Reference, string State);

public sealed partial class FileOps
{
    /// <summary>VW0b (W12 A): the project and Leaf ID of <paramref name="fullPath"/>: a file in a project folder the local person
    /// can see, else a reference of such a project; null when it is neither. Reads the catalog only. Call off the UI thread.</summary>
    public FileLocation? IdOf(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || !System.IO.Path.IsPathFullyQualified(fullPath)) return null;
        string full = System.IO.Path.GetFullPath(fullPath).TrimEnd('\\');
        var visible = VisibleRoots();
        if (!visible.Ok) return null;
        var roots = visible.Value.Select(v => v.Root).ToList();
        return _s.Locked(() => _s.Reg.Reading(() =>
        {
            if (RootOf(roots, full) is { } place && place.Rel.Length > 0)
            {
                var row = _s.Reg.Connection.Query("SELECT id, state FROM file_assets WHERE root_id = ? AND rel_path = ?",
                    LeafIds.Format(place.Root.Id), place.Rel).FirstOrDefault();
                return Result<FileLocation?>.Success(new FileLocation(place.Root.ProjectId, row is null ? null : Guid.Parse(row[0]!), full, false,
                    row?[1] ?? "ok"));
            }
            var projects = roots.Select(r => LeafIds.Format(r.ProjectId)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var r in _s.Reg.Connection.Query("SELECT id, project_id, state FROM file_assets WHERE root_id IS NULL AND full_path = ?", full))
                if (projects.Contains(r[1]!) && LeafIds.TryParse<ProjectId>(r[1], out var p))
                    return Result<FileLocation?>.Success(new FileLocation(p, Guid.Parse(r[0]!), full, true, r[2]!));
            return Result<FileLocation?>.Success(null);
        })).Value;
    }

    /// <summary>VW0b (W12 A): where the file with Leaf ID <paramref name="asset"/> is now; null when there is no such ID or the local
    /// person cannot see its project. Nothing is searched: a missing file gives its last known place.</summary>
    public FileLocation? PathOf(Guid asset) => _s.Locked(() => _s.Reg.Reading(() =>
    {
        var row = _s.Reg.Connection.Query("SELECT project_id FROM file_assets WHERE id = ?", asset.ToString("D")).FirstOrDefault();
        if (row is null || !LeafIds.TryParse<ProjectId>(row[0], out var p) || !_s.Reg.Require(Me, p, Permission.Read, WhenArchived.Allow).Ok)
            return Result<FileLocation?>.Success(null);
        var a = LoadAssets(p, Roots(p)).FirstOrDefault(x => x.Id == asset);
        return Result<FileLocation?>.Success(a is null ? null : new FileLocation(p, a.Id, a.FullPath, a.IsReference, a.State));
    })).Value;

    /// <summary>VW0b (W9 A): the checks of <see cref="Preview"/> without reading the file: the listed file's full path, so the
    /// preview service may read it (permission, inside the folder, not changed since the page listed it).</summary>
    public Result<string> PreviewPath(RootId root, FileEntry item) => _s.Locked(() =>
    {
        var r = _s.Reg.ResolveRoot(Me, root);
        if (!r.Ok) return Result<string>.Fail(r.Failure!);
        if (item is null || item.IsFolder) return Result<string>.Fail(LeafErrors.SourceOutsideRoot, "not_a_file");
        return Item(r.Value, item);
    });
}
