using System.Globalization;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Search;

namespace Leaf.Workspace;

/// <summary>S6.33: an artifact or a source that 搜尋全部 can find. <see cref="Name"/> is the file name, or a source's path in its
/// project folder.</summary>
public sealed record ContentItem(SearchKind Kind, Guid Id, ProjectId Project, string ProjectName, string Name, string MediaType, string Sha256, long Length,
    bool Approved, string Updated, bool FromChat = false);

/// <summary>S6.10 X7 A: the 專案 page's 搜尋 box. One project only (the selected one), S6.6's index, as the local
/// person; <see cref="PageSize"/> hits a page. The first search of a service rebuilds the index when it is empty (it is
/// only a cache: no note, artifact or source is touched).</summary>
public sealed class ProjectSearch
{
    public const int PageSize = 20;

    private readonly WorkspaceService _s;
    private bool _checked;

    internal ProjectSearch(WorkspaceService service) => _s = service;

    /// <summary>True once this service rebuilt the index because it was empty.</summary>
    public bool Rebuilt { get; private set; }

    public Result<SearchPage> Find(ProjectId project, string query, int offset = 0) => Find(project, null, query, Math.Max(0, offset), PageSize);

    /// <summary>S6.30 (G2 A), S6.33 (F1 A): the published artifacts and the registered sources of every project that is not
    /// archived; of a source only its newest version. Nothing is written.</summary>
    public Result<IReadOnlyList<ContentItem>> AllContent() => _s.Locked(() =>
    {
        var tree = _s.Tree(false);
        if (!tree.Ok) return Result<IReadOnlyList<ContentItem>>.Fail(tree.Failure!);
        var open = tree.Value.SelectMany(w => w.Projects).ToDictionary(p => LeafIds.Format(p.Project.Id), p => p.Project, StringComparer.Ordinal);
        return _s.Reg.Reading(() =>
        {
            var list = new List<ContentItem>();
            void Add(SearchKind kind, string sql)
            {
                foreach (var r in _s.Reg.Connection.Query(sql))
                    if (open.TryGetValue(r[1]!, out var p))
                        list.Add(new ContentItem(kind, Guid.Parse(r[0]!), p.Id, p.Name, r[2]!, r[3]!, r[4]!.ToLowerInvariant(),
                            long.Parse(r[5]!, CultureInfo.InvariantCulture), r[6] == "approved", r[7]!, r[8] == "1"));
            }
            Add(SearchKind.Source, "SELECT s.id, s.project_id, s.relative_path, s.media_type, s.sha256, s.byte_length, '', s.observed_at, '0' FROM sources s " +
                "WHERE s.version = (SELECT max(version) FROM sources t WHERE t.root_id = s.root_id AND t.relative_path = s.relative_path) AND NOT " + Schema.Cancelled("s"));
            Add(SearchKind.Artifact, "SELECT id, project_id, file_name, media_type, sha256, byte_length, state, coalesce(finalized_at, created_at), " +
                "CASE WHEN created_by = '" + Extraction.LeafChat.ActorId + "' OR created_by LIKE '" + Extraction.ProgramPrefix + "%' THEN '1' ELSE '0' END FROM artifacts " +
                "WHERE state IN ('ready', 'review_required', 'approved') AND id NOT IN " + Schema.Refused);
            return Result<IReadOnlyList<ContentItem>>.Success(list);
        });
    });

    /// <summary>S6.33: an artifact's content, to read. Its hash is for the caller to check.</summary>
    public Result<Stream> OpenContent(ContentItem artifact) => _s.Locked(() => _s.Artifacts.OpenRead(WorkspaceService.LocalUser, new ArtifactId(artifact.Id)));

    /// <summary>S6.46 (K7 A): what counts in the knowledge base of <paramref name="project"/>.</summary>
    public Result<KnowledgeCount> CountKnowledge(ProjectId project) => _s.Locked(() => _s.Index.CountKnowledge(WorkspaceService.LocalUser, project));

    /// <summary>S6.46 (K8 A): 重建索引 (the index is only a cache: no note, artifact or source is touched).</summary>
    public Result<RebuildReport> Rebuild() => _s.Locked(() =>
    {
        _checked = true;
        return _s.Index.Rebuild(WorkspaceService.LocalUser);
    });

    private Result<SearchPage> Find(ProjectId? project, IReadOnlyList<SearchKind>? kinds, string query, int offset, int limit) => _s.Locked(() =>
    {
        if (!_checked)
        {
            _checked = true;
            var empty = _s.Reg.Reading(() => Result<bool>.Success(_s.Reg.Connection.Scalar("SELECT count(*) FROM search_docs") == "0"));
            // refused when the local person does not own every workspace: then it is searched as it is
            if (empty is { Ok: true, Value: true }) Rebuilt = _s.Index.Rebuild(WorkspaceService.LocalUser).Ok;
        }
        return _s.Index.Search(WorkspaceService.LocalUser, query, new SearchOptions(project, kinds, false, offset, limit));
    });
}
