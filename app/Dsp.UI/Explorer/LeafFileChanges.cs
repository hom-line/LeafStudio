namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>VW0a (V21 A, W6 A, W7 A): the one place where Leaf Studio changes the person's files. The 檔案總管 and, from VW1,
/// the 專案畫布 both take their <see cref="ExplorerOps"/> here, so both have the same checks (a folder must allow changes,
/// FILE_CHANGED, SOURCE_IN_USE, names, links not followed, 刪除 to the 資源回收筒), the same records and one 復原 list.
/// <paramref name="by"/> says where a change was made ("explorer" or "canvas"): it is written in operations.jsonl and in
/// the project's file_operations.</summary>
public sealed class LeafFileChanges
{
    public const string ByExplorer = "explorer", ByCanvas = "canvas";

    private readonly ExplorerPlaces _places;
    private readonly GrantStore _grants;
    private readonly ExplorerProjects? _projects;
    private readonly IRecycleBin _bin;
    private readonly string _data;
    private readonly TimeProvider _clock;

    public LeafFileChanges(ExplorerPlaces places, GrantStore grants, ExplorerProjects? projects, IRecycleBin bin, string dataFolder,
        ExplorerHistory? history = null, TimeProvider? clock = null)
    {
        _places = places;
        _grants = grants;
        _projects = projects;
        _bin = bin;
        _data = dataFolder;
        _clock = clock ?? TimeProvider.System;
        History = history ?? new ExplorerHistory();
    }

    public ExplorerHistory History { get; }

    /// <summary>VW0b (B2 A): a file deleted or deleted forever here takes its preview pictures with it.</summary>
    public Preview.PreviewService? Previews { get; init; }
    public GrantStore Grants => _grants;
    public ExplorerProjects? Projects => _projects;

    /// <summary>The changes for <paramref name="scope"/> (null: the ordinary files view) as the catalog was last read.
    /// <paramref name="from"/>: the project whose view the items were cut in.</summary>
    public ExplorerOps For(ExplorerScope? scope, ExplorerScope? from = null, string by = ByExplorer)
    {
        var projects = _projects;
        return new ExplorerOps(
            new ExplorerPolicy(_places, _grants, () => projects?.Folders.Select(f => (f.Path, f.Writable)).ToList() ?? []) { Scope = scope, From = from },
            _bin, _data, projects is { } p ? p.InUse : null, null, _clock)
        {
            By = by,
            ProjectRecord = projects is { } q ? (action, path, target, result, sha, undid) =>
            {
                q.Record(action, path, target, result, sha, by, undid);
                if (Previews is { } previews && result == "ok" && action is "delete" or "delete_forever")
                {
                    var owner = q.PreviewOwner(path);
                    previews.Forget(owner?.Project, owner?.Asset, path);
                }
            } : null,
        };
    }

    /// <summary>Reads the catalog again first, so a project that was archived or made read only meanwhile is followed
    /// (an archived one: everything read only). Call off the UI thread.</summary>
    public ExplorerOps Now(ExplorerScope? scope, ExplorerScope? from = null, string by = ByExplorer)
    {
        _projects?.Reload();
        ExplorerScope? Fresh(ExplorerScope? s) => s is null ? null : _projects?.Now(s) ?? s with { Archived = true };
        return For(Fresh(scope), Fresh(from), by);
    }
}
