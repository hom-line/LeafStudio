using System.Globalization;
using System.Text;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Search;

/// <summary>S6.6 (V5.5 section 7.1, F6): project-scoped knowledge search over block notes, artifacts and sources.
/// <list type="bullet">
/// <item>Permission first (G5 A): only projects the actor may read are searched; nothing of another project shows,
/// not even a count. Permissions are worked out again on every query, so a revoked grant counts at once.</item>
/// <item>The index catches up before each query (G4 A): notes whose revision moved on, new artifacts and sources,
/// purged notes. Leaf.Blocks, Leaf.Artifacts and Leaf.Tasks are not changed.</item>
/// <item>FTS4 finds candidates by tokens (<see cref="SearchText"/>); every candidate is then checked character by
/// character, so a hit always contains each query term exactly (G2 A).</item>
/// <item>Results come in layers (G6 A) with review status, staleness (G7 A) and the sources they rest on.</item>
/// </list>
/// It writes no files. Not for use from two threads at once (one registry connection).</summary>
public sealed partial class SearchIndex
{
    public const int MaxPage = 100;
    public const int MaxTerms = 20;
    public const int MaxQuery = 200;
    public const int ScanLimit = 5000;

    private readonly ProjectRegistry _reg;

    private SearchIndex(ProjectRegistry registry) => _reg = registry;

    public static Result<SearchIndex> Create(ProjectRegistry registry) =>
        registry is null ? Result<SearchIndex>.Fail(LeafErrors.SearchQueryInvalid, "registry") : Result<SearchIndex>.Success(new SearchIndex(registry));

    // ------------------------------------------------------------------ searching

    /// <summary>Read on each project searched. The terms are separated by spaces and must all be there; "..." is one
    /// term with its spaces. At most 20 terms and 200 characters; no wildcards, no patterns.</summary>
    public Result<SearchPage> Search(ActorContext actor, string query, SearchOptions? options = null) => Write(() =>
    {
        options ??= new SearchOptions();
        if (options.Limit is < 1 or > MaxPage || options.Offset < 0) throw new Abort(LeafErrors.SearchQueryInvalid, "page");
        var terms = Terms(query);
        var projects = Readable(actor, options.Project);
        Refresh();
        if (projects.Count == 0) return Result<SearchPage>.Success(new SearchPage([], 0));

        var where = new StringBuilder(" AND d.project_id IN (" + string.Join(",", projects.Select(_ => "?")) + ")");
        var args = new List<object?>(projects);
        var kinds = options.Kinds ?? [SearchKind.Note, SearchKind.Artifact, SearchKind.Source];
        if (kinds.Count == 0 || kinds.Any(k => !Enum.IsDefined(k))) throw new Abort(LeafErrors.SearchQueryInvalid, "kinds");
        where.Append(" AND d.kind IN (" + string.Join(",", kinds.Distinct().Select(k => "'" + KindText(k) + "'")) + ")");

        var phrases = terms.Select(t => SearchText.Tokens(t, loneCjk: false)).Where(t => t.Count > 0).ToList();
        List<string?[]> rows;
        const string cols = "SELECT d.id, d.kind, d.item_id, d.project_id, d.block_id, d.norm FROM search_docs d WHERE 1 = 1";
        if (phrases.Count > 0)
        {
            string match = string.Join(" ", phrases.Select(p => "\"" + string.Join(" ", p) + "\""));
            rows = Db.Query(cols + where + " AND d.id IN (SELECT docid FROM search_fts WHERE search_fts MATCH ?)", [.. args, match]);
        }
        else
        {
            // Only lone CJK characters: no token to look up, so the documents in reach are read and checked.
            if (Int(Db.Scalar("SELECT count(*) FROM search_docs d WHERE 1 = 1" + where, [.. args])) > ScanLimit)
                throw new Abort(LeafErrors.SearchQueryTooShort, "scan_limit");
            rows = Db.Query(cols + where, [.. args]);
        }

        var hits = new List<(SearchHit Hit, string Updated)>();
        var notes = new Dictionary<string, NoteFacts?>(StringComparer.Ordinal);
        foreach (var r in rows)
        {
            string norm = r[5]!;
            if (!terms.All(t => norm.Contains(t, StringComparison.Ordinal))) continue;
            int matches = terms.Sum(t => SearchText.Count(norm, t));
            string snippet = SearchText.Snippet(norm, terms[0]);
            var hit = r[1] switch
            {
                "note" => NoteHit(r, notes, options.IncludeArchived, snippet, matches),
                "artifact" => ArtifactHit(r, snippet, matches),
                _ => SourceHit(r, snippet, matches),
            };
            if (hit is { } h) hits.Add(h);
        }
        var ordered = hits.OrderBy(h => h.Hit.Layer).ThenByDescending(h => h.Hit.Matches).ThenByDescending(h => h.Updated, StringComparer.Ordinal)
            .ThenBy(h => h.Hit.Kind).ThenBy(h => h.Hit.ItemId).ThenBy(h => h.Hit.BlockId ?? Guid.Empty).Select(h => h.Hit).ToList();
        return Result<SearchPage>.Success(new SearchPage(ordered.Skip(options.Offset).Take(options.Limit).ToList(), ordered.Count));
    });

    /// <summary>The owner of every workspace: empties the index and builds it again (it is only a cache; no note,
    /// artifact or source is touched).</summary>
    public Result<RebuildReport> Rebuild(ActorContext actor) => Write(() =>
    {
        if (!_reg.OwnsEveryWorkspace(actor)) throw new Abort(LeafErrors.RegistryAccessDenied, "owner");
        Db.Execute("DELETE FROM search_fts");
        Db.Execute("DELETE FROM search_docs");
        Db.Execute("DELETE FROM search_state");
        Refresh();
        int Count(string kind) => Int(Db.Scalar("SELECT count(*) FROM search_state WHERE kind = ?", kind));
        return Result<RebuildReport>.Success(new RebuildReport(Count("note"), Count("artifact"), Count("source"),
            Int(Db.Scalar("SELECT count(*) FROM search_docs"))));
    });

    /// <summary>The query's terms, normalised, or SEARCH_QUERY_INVALID.</summary>
    internal static List<string> Terms(string? query)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > MaxQuery) throw new Abort(LeafErrors.SearchQueryInvalid, "length");
        var terms = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;
        void Flush()
        {
            string t = SearchText.Normalize(current.ToString());
            current.Clear();
            if (t.Length == 0) return;
            if (!t.Any(c => char.IsLetterOrDigit(c) || SearchText.IsCjk(c))) throw new Abort(LeafErrors.SearchQueryInvalid, "term");
            if (!terms.Contains(t)) terms.Add(t);
        }
        foreach (char c in query)
        {
            if (char.IsControl(c)) throw new Abort(LeafErrors.SearchQueryInvalid, "control");
            if (c == '"') { Flush(); quoted = !quoted; }
            else if (!quoted && char.IsWhiteSpace(c)) Flush();
            else current.Append(c);
        }
        if (quoted) throw new Abort(LeafErrors.SearchQueryInvalid, "quote");
        Flush();
        if (terms.Count == 0 || terms.Count > MaxTerms) throw new Abort(LeafErrors.SearchQueryInvalid, "terms");
        return terms;
    }

    /// <summary>The projects searched: the one asked for (REGISTRY_NOT_FOUND when the actor cannot read it), or every
    /// project the actor can read.</summary>
    private List<string> Readable(ActorContext actor, ProjectId? only)
    {
        if (actor is null || !ActorContext.IsActorId(actor.ActorId)) throw new Abort(LeafErrors.ActorInvalid, "actor");
        if (only is { } p)
        {
            var r = _reg.Require(actor, p, Permission.Read);
            if (!r.Ok) throw new Abort(r.Failure!);
            return [LeafIds.Format(p)];
        }
        var list = new List<string>();
        foreach (var row in Db.Query("SELECT id FROM projects ORDER BY id"))
            if (LeafIds.TryParse<ProjectId>(row[0], out var id) && _reg.Require(actor, id, Permission.Read).Ok) list.Add(row[0]!);
        return list;
    }

    // ------------------------------------------------------------------ hits, read live

    private sealed record NoteFacts(string Title, string Lifecycle, int Revision, bool Archived, string Updated, bool Stale,
        IReadOnlyList<string> Refs, bool CacheInvalid);

    private (SearchHit, string)? NoteHit(string?[] r, Dictionary<string, NoteFacts?> seen, bool archived, string snippet, int matches)
    {
        string id = r[2]!;
        if (!seen.TryGetValue(id, out var f)) seen[id] = f = LoadNote(id);
        if (f is null || (f.Archived && !archived) || f.CacheInvalid) return null;
        var (layer, status) = f.Lifecycle switch
        {
            "pinned" => (SearchLayer.Pinned, "pinned"),
            "project_knowledge" => (SearchLayer.Pinned, "approved"),
            "task_memory" or "evidence" => (SearchLayer.Reference, "ready"),
            "generated_draft" => (SearchLayer.Draft, "draft"),
            "temp" => (SearchLayer.Draft, "temp"),
            _ => (SearchLayer.Cache, "cache"),
        };
        return (new SearchHit(SearchKind.Note, Guid.Parse(id), Project(r[3]), f.Title, r[4] is null ? null : Guid.Parse(r[4]!), snippet,
            layer, status, f.Stale, f.Revision, f.Refs, matches), f.Updated);
    }

    private NoteFacts? LoadNote(string id)
    {
        var rows = Db.Query("SELECT title, lifecycle, revision, archived_at, updated_at FROM notes WHERE id = ?", id);
        if (rows.Count == 0) return null;
        var n = rows[0];
        int revision = Int(n[2]);
        var refs = Db.Query("SELECT kind, ref_id FROM note_refs WHERE note_id = ? AND revision_number = ? AND kind IN ('source', 'artifact') ORDER BY kind, ref_id",
            id, revision).Select(x => x[0] + ":" + x[1]).ToList();
        bool stale = Int(Db.Scalar(
            "SELECT count(*) FROM note_refs r JOIN sources s ON r.kind = 'source' AND s.id = r.ref_id WHERE r.note_id = ? AND r.revision_number = ? " +
            "AND EXISTS (SELECT 1 FROM sources n WHERE n.root_id = s.root_id AND n.relative_path = s.relative_path AND n.version > s.version)", id, revision)) > 0
            || Int(Db.Scalar(
            "SELECT count(*) FROM note_refs r JOIN artifacts a ON r.kind = 'artifact' AND a.id = r.ref_id WHERE r.note_id = ? AND r.revision_number = ? " +
            "AND (a.stale = 1 OR a.state = 'failed')", id, revision)) > 0;
        bool cacheInvalid = n[1] == "cache" && Db.Query("SELECT " + EntryCols + " FROM cache_entries WHERE target_kind = 'note' AND target_id = ?", id)
            .Any(e => Problem(e) is not null);
        return new NoteFacts(n[0]!, n[1]!, revision, n[3] is not null, n[4]!, stale, refs, cacheInvalid);
    }

    private (SearchHit, string)? ArtifactHit(string?[] r, string snippet, int matches)
    {
        var rows = Db.Query("SELECT file_name, state, stale, version, coalesce(finalized_at, created_at) FROM artifacts WHERE id = ? AND id NOT IN " + Schema.Refused, r[2]);
        if (rows.Count == 0) return null;
        var a = rows[0];
        if (a[1] is not ("ready" or "review_required" or "approved")) return null;
        var refs = Db.Query("SELECT source_id, input_artifact_id FROM provenance WHERE artifact_id = ? ORDER BY created_at, id", r[2])
            .Select(x => x[0] is not null ? "source:" + x[0] : "artifact:" + x[1]).Distinct().ToList();
        return (new SearchHit(SearchKind.Artifact, Guid.Parse(r[2]!), Project(r[3]), a[0]!, null, snippet,
            a[1] == "approved" ? SearchLayer.ApprovedArtifact : SearchLayer.Reference, a[1]!, a[2] == "1", Int(a[3]), refs, matches), a[4]!);
    }

    private (SearchHit, string)? SourceHit(string?[] r, string snippet, int matches)
    {
        var rows = Db.Query("SELECT s.relative_path, s.version, s.observed_at, " +
            "EXISTS (SELECT 1 FROM sources n WHERE n.root_id = s.root_id AND n.relative_path = s.relative_path AND n.version > s.version) FROM sources s WHERE s.id = ? AND NOT " + Schema.Cancelled("s"), r[2]);
        if (rows.Count == 0) return null;
        var s = rows[0];
        return (new SearchHit(SearchKind.Source, Guid.Parse(r[2]!), Project(r[3]), s[0]!, null, snippet, SearchLayer.Reference, "source",
            s[3] == "1", Int(s[1]), [], matches), s[2]!);
    }

    // ------------------------------------------------------------------ keeping the index up to date (G4 A)

    /// <summary>Inside the caller's transaction: index what changed since the last query.</summary>
    private void Refresh()
    {
        foreach (var gone in Db.Query("SELECT item_id FROM search_state WHERE kind = 'note' AND item_id NOT IN (SELECT id FROM notes)"))
            Remove("note", gone[0]!);
        var notes = Db.Query("SELECT n.id, n.project_id, n.title, n.revision FROM notes n LEFT JOIN search_state s ON s.kind = 'note' AND s.item_id = n.id " +
                             "WHERE s.indexed_version IS NULL OR s.indexed_version <> n.revision");
        foreach (var n in notes)
        {
            Remove("note", n[0]!);
            int revision = Int(n[3]);
            Add("note", n[0]!, n[1]!, null, n[2]!);
            string? json = Db.Scalar("SELECT document_json FROM note_revisions WHERE note_id = ? AND number = ?", n[0], revision);
            if (json is not null && DocumentJson.Read(json) is { Ok: true } doc)
                foreach (var b in doc.Value.Blocks)
                    if (SearchText.BlockText(b) is { Length: > 0 } text) Add("note", n[0]!, n[1]!, b.Id.ToString("D"), text);
            Db.Execute("INSERT INTO search_state (kind, item_id, indexed_version) VALUES ('note', ?, ?)", n[0], revision);
        }
        foreach (var a in Db.Query("SELECT id, project_id, file_name, media_type FROM artifacts a " +
                                   "WHERE NOT EXISTS (SELECT 1 FROM search_state s WHERE s.kind = 'artifact' AND s.item_id = a.id)"))
        {
            Add("artifact", a[0]!, a[1]!, null, a[2] + "\n" + a[3]);
            Db.Execute("INSERT INTO search_state (kind, item_id, indexed_version) VALUES ('artifact', ?, 1)", a[0]);
        }
        foreach (var s in Db.Query("SELECT id, project_id, relative_path, media_type FROM sources x " +
                                   "WHERE NOT EXISTS (SELECT 1 FROM search_state s WHERE s.kind = 'source' AND s.item_id = x.id)"))
        {
            Add("source", s[0]!, s[1]!, null, s[2] + "\n" + s[3]);
            Db.Execute("INSERT INTO search_state (kind, item_id, indexed_version) VALUES ('source', ?, 1)", s[0]);
        }
    }

    private void Add(string kind, string item, string project, string? block, string text)
    {
        string norm = SearchText.Normalize(text);
        Db.Execute("INSERT INTO search_docs (kind, item_id, project_id, block_id, text, norm) VALUES (?, ?, ?, ?, ?, ?)", kind, item, project, block, text, norm);
        long docid = long.Parse(Db.Scalar("SELECT last_insert_rowid()")!, CultureInfo.InvariantCulture);
        Db.Execute("INSERT INTO search_fts (docid, tokens) VALUES (?, ?)", docid, string.Join(" ", SearchText.Tokens(norm)));
    }

    private void Remove(string kind, string item)
    {
        Db.Execute("DELETE FROM search_fts WHERE docid IN (SELECT id FROM search_docs WHERE kind = ? AND item_id = ?)", kind, item);
        Db.Execute("DELETE FROM search_docs WHERE kind = ? AND item_id = ?", kind, item);
        Db.Execute("DELETE FROM search_state WHERE kind = ? AND item_id = ?", kind, item);
    }

    // ------------------------------------------------------------------ plumbing

    private sealed class Abort(Failure failure) : Exception(failure.ToString())
    {
        public Failure Failure { get; } = failure;
        public Abort(LeafError error, string detail) : this(new Failure(error, detail)) { }
    }

    private Sqlite Db => _reg.Connection;

    private Result<T> Write<T>(Func<Result<T>> body)
    {
        try { return _reg.Writing(body); }
        catch (Abort a) { return Result<T>.Fail(a.Failure); }
    }

    private Result<T> Read<T>(Func<Result<T>> body)
    {
        try { return _reg.Reading(body); }
        catch (Abort a) { return Result<T>.Fail(a.Failure); }
    }

    private static ProjectId Project(string? text) => LeafIds.TryParse<ProjectId>(text, out var p) ? p : default;

    private static int Int(string? text) => int.Parse(text ?? "0", CultureInfo.InvariantCulture);

    internal static string KindText(SearchKind k) => k switch
    {
        SearchKind.Note => "note",
        SearchKind.Artifact => "artifact",
        _ => "source",
    };
}
