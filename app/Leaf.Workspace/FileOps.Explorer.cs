using Leaf.Artifacts;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Workspace;

/// <summary>S6.21 (E2 A): one folder of a project, as the 檔案總管 shows it under 專案資料夾. <see cref="Writable"/> is
/// the folder's 可以寫入 setting.</summary>
public sealed record ProjectFolder(ProjectId ProjectId, string Project, string Path, bool Writable, RootId RootId);

/// <summary>S6.24 (N4 A): a file that is a source now (its latest version). <see cref="Open"/>: its project is not
/// archived, so the registration can be cancelled.</summary>
public sealed record RegisteredSource(SourceId Source, ProjectId ProjectId, string Project, bool Open, string Path);

public sealed partial class FileOps
{
    /// <summary>取消登記 (S6.24, N1 A): the file is not touched; what was made from it stays.</summary>
    public Result<SourceInfo> CancelSource(SourceId source) => _s.Locked(() => _s.Artifacts.CancelSource(WorkspaceService.LocalUser, source));

    /// <summary>How many artifacts and notes use these sources, for the question before 取消登記.</summary>
    public Result<SourceUse> UseOf(IReadOnlyList<SourceId> sources) => _s.Locked(() => _s.Artifacts.UseOf(WorkspaceService.LocalUser, sources));

    /// <summary>The projects the file still is a source of (the local person's, archived ones too).</summary>
    public IReadOnlyList<string> SourceProjects(string fullPath) => AllSources() is { Ok: true } all
        ? all.Value.Where(x => string.Equals(x.Path, fullPath, StringComparison.OrdinalIgnoreCase)).Select(x => x.Project).Distinct().ToList() : [];

    /// <summary>S6.24 (N2, N4 A): every source, not cancelled, of every project the local person can see, archived ones
    /// too.</summary>
    public Result<IReadOnlyList<RegisteredSource>> AllSources() => _s.Locked(() =>
    {
        var all = _s.Tree(true);
        var open = _s.Tree(false);
        if (!all.Ok || !open.Ok) return Result<IReadOnlyList<RegisteredSource>>.Fail((all.Ok ? open : all).Failure!);
        var names = all.Value.SelectMany(w => w.Projects).ToDictionary(p => p.Project.Id, p => p.Project.Name);
        var live = open.Value.SelectMany(w => w.Projects).Select(p => p.Project.Id).ToHashSet();
        return _s.Reg.Reading(() =>
        {
            var list = new List<RegisteredSource>();
            foreach (var r in _s.Reg.Connection.Query("SELECT s.id, s.project_id, r.path, s.relative_path FROM sources s JOIN project_roots r ON r.id = s.root_id AND r.linked = 1 " +
                "WHERE s.version = (SELECT max(version) FROM sources t WHERE t.root_id = s.root_id AND t.relative_path = s.relative_path) AND NOT " +
                Schema.Cancelled("s") + " ORDER BY s.id"))
                if (LeafIds.TryParse<SourceId>(r[0], out var id) && LeafIds.TryParse<ProjectId>(r[1], out var project) && names.TryGetValue(project, out string? name))
                    list.Add(new RegisteredSource(id, project, name, live.Contains(project), System.IO.Path.Combine(r[2]!, r[3]!)));
            return Result<IReadOnlyList<RegisteredSource>>.Success(list);
        });
    });

    /// <summary>S6.21 (E1, E2 A): every folder of every project the local person can see that is not archived. The
    /// 檔案總管 lets a person change files only in the writable ones (and in the folders they allowed there).</summary>
    public Result<IReadOnlyList<ProjectFolder>> AllFolders()
    {
        var roots = VisibleRoots();
        return roots.Ok ? Result<IReadOnlyList<ProjectFolder>>.Success(roots.Value.Select(r => r.Folder).ToList())
            : Result<IReadOnlyList<ProjectFolder>>.Fail(roots.Failure!);
    }

    private Result<List<(ProjectFolder Folder, RootInfo Root)>> VisibleRoots() => _s.Locked(() =>
    {
        var tree = _s.Tree(false);
        if (!tree.Ok) return Result<List<(ProjectFolder, RootInfo)>>.Fail(tree.Failure!);
        var list = new List<(ProjectFolder, RootInfo)>();
        foreach (var w in tree.Value)
            foreach (var p in w.Projects)
            {
                var content = _s.Content(p.Project.Id);
                if (!content.Ok) continue;
                foreach (var r in content.Value.Roots)
                    list.Add((new ProjectFolder(p.Project.Id, p.Project.Name, r.Path, r.Access == RootAccess.ReadWrite, r.Id), r));
            }
        return Result<List<(ProjectFolder, RootInfo)>>.Success(list.OrderBy(x => x.Item1.Project, StringComparer.CurrentCulture).ThenBy(x => x.Item1.Path, StringComparer.OrdinalIgnoreCase).ToList());
    });

    /// <summary>S6.21 (E4 A): is <paramref name="fullPath"/>, or anything under it, a registered source of any project
    /// (SOURCE_IN_USE: the 檔案總管 neither moves nor removes it)?</summary>
    public bool IsSourceInUse(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || !System.IO.Path.IsPathFullyQualified(fullPath)) return false;
        string full = System.IO.Path.GetFullPath(fullPath).TrimEnd('\\');
        return _s.Locked(() => Result<bool>.Success(InUse(full))).Value;
    }

    /// <summary>S6.21 (E4 A): a 新資料夾, 改名, 複製 or 搬移 done in the 檔案總管 inside a project folder is one row of
    /// file_operations, like the ones done in the 專案 page. Paths outside every project folder are not recorded here
    /// (the 檔案總管 keeps its own record of everything). <paramref name="sha256"/>: of a copied file (S6.28).
    /// Returns whether a row was added. <paramref name="by"/> (VW0a, W7 A): "explorer" or "canvas", the row's detail.
    /// VW0a (W8 A): also 新檔案 (newfile), 刪除 to the 資源回收筒 (delete), 永久刪除 (delete_forever) and 復原 (restore:
    /// <paramref name="undid"/> says what was turned back, written after the source: "explorer:rename"). In the same write,
    /// the project's file IDs follow the change (W2 step 1).</summary>
    public bool RecordFromExplorer(string action, string fullPath, string? targetFullPath, string result, string? sha256 = null, string by = "explorer",
        string? undid = null)
    {
        if (by is not ("explorer" or "canvas")) by = "explorer";
        if (action is not ("mkdir" or "rename" or "copy" or "move" or "newfile" or "delete" or "delete_forever" or "restore")) return false;
        if (action == "restore" && undid is { Length: > 0 } u && u.All(c => char.IsAsciiLetterLower(c) || c == '_')) by += ":" + u;
        var visible = VisibleRoots();
        if (!visible.Ok) return false;
        var roots = visible.Value.Select(v => v.Root).ToList();
        var done = _s.Locked(() => _s.Reg.Writing(() =>
        {
            var at = RootOf(roots, fullPath);
            var target = targetFullPath is null ? null : RootOf(roots, targetFullPath);
            if (at is null && target is null) return Result<bool>.Success(false);
            // brought in from outside every project folder: the row is the target's
            if (at is null) Record(action, target!.Value.Root, target.Value.Rel, null, null, sha256, by + ":from_outside", result);
            else Record(action, at.Value.Root, at.Value.Rel, target?.Root.Id, target?.Rel, sha256, by, result);
            FollowLeaf(action, roots, fullPath, targetFullPath, result);          // VW0a (W2 step 1)
            return Result<bool>.Success(true);
        }));
        return done.Ok && done.Value;
    }

    private static (RootInfo Root, string Rel)? RootOf(List<RootInfo> roots, string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || !System.IO.Path.IsPathFullyQualified(fullPath)) return null;
        string full = System.IO.Path.GetFullPath(fullPath).TrimEnd('\\');
        var best = roots.Where(r => Within(full, r.Path)).OrderByDescending(r => r.Path.Length).FirstOrDefault();
        if (best is null) return null;
        string rel = full.Length <= best.Path.TrimEnd('\\').Length ? "" : full[(best.Path.TrimEnd('\\').Length + 1)..];
        return (best, rel);
    }
}
