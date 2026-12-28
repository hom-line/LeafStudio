using System.Text.Json.Nodes;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Search;

/// <summary>S6.6 G8 A (ADR-0019): which cache note or artifact a cache key names, and what it depends on. An entry is
/// valid while its target is still there (a cache note, or a usable artifact), every source it used has no newer
/// version, every note it used is still at that revision and every grant is still in force; a newer tool or model
/// version is caught by <see cref="InvalidateStale"/>. An invalid entry is marked once and kept; nothing of a person's
/// is deleted (cache notes are cleared by S6.5's PurgeCache).</summary>
public sealed partial class SearchIndex
{
    private const string EntryCols = "key, project_id, target_kind, target_id, depends_json, invalidated_at, reason";

    /// <summary>Edit on <paramref name="project"/>. <paramref name="parts"/> are what the key was computed from (the key
    /// is computed again here, so it cannot be made up). The target is a cache note or a ready, review-required or
    /// approved artifact of the project; every dependency is in the project too. The same key again with the same
    /// target gives the entry back; an invalid key cannot come back (CACHE_INVALIDATED).</summary>
    public Result<CacheEntry> RegisterCache(ActorContext actor, ProjectId project, CacheKeyParts parts, SearchKind targetKind, Guid targetId,
        CacheDependencies? depends = null) => Write(() =>
    {
        var r = _reg.Require(actor, project, Permission.Edit, WhenArchived.AllowLeaseHolder);
        if (!r.Ok) throw new Abort(r.Failure!);
        var key = CacheKey.Compute(parts);
        if (!key.Ok) throw new Abort(key.Failure!);
        string p = LeafIds.Format(project), target = targetId.ToString("D");
        bool targetOk = targetKind switch
        {
            SearchKind.Note => Db.Scalar("SELECT count(*) FROM notes WHERE id = ? AND project_id = ? AND lifecycle = 'cache' AND archived_at IS NULL", target, p) == "1",
            SearchKind.Artifact => Db.Scalar("SELECT count(*) FROM artifacts WHERE id = ? AND project_id = ? AND state IN ('ready', 'review_required', 'approved')", target, p) == "1",
            _ => false,
        };
        if (!targetOk) throw new Abort(LeafErrors.CacheKeyIncomplete, "target");
        depends ??= new CacheDependencies();
        var sources = new JsonArray();
        foreach (var s in (depends.Sources ?? []).Distinct())
        {
            if (Db.Scalar("SELECT count(*) FROM sources WHERE id = ? AND project_id = ?", LeafIds.Format(s), p) != "1") throw new Abort(LeafErrors.CacheKeyIncomplete, "source");
            sources.Add(LeafIds.Format(s));
        }
        var notes = new JsonArray();
        foreach (var (n, rev) in (depends.Notes ?? []).Distinct())
        {
            if (Db.Scalar("SELECT count(*) FROM note_revisions v JOIN notes n ON n.id = v.note_id WHERE v.note_id = ? AND v.number = ? AND n.project_id = ?",
                    LeafIds.Format(n), rev, p) != "1") throw new Abort(LeafErrors.CacheKeyIncomplete, "note");
            notes.Add(new JsonObject { ["id"] = LeafIds.Format(n), ["revision"] = rev });
        }
        var grants = new JsonArray();
        foreach (var g in (depends.Grants ?? []).Distinct())
        {
            if (Db.Scalar("SELECT count(*) FROM project_grants WHERE id = ? AND project_id = ?", LeafIds.Format(g), p) != "1") throw new Abort(LeafErrors.CacheKeyIncomplete, "grant");
            grants.Add(LeafIds.Format(g));
        }
        var json = new JsonObject
        {
            ["sources"] = sources,
            ["notes"] = notes,
            ["grants"] = grants,
            ["tool"] = new JsonObject { ["id"] = parts.ToolId, ["version"] = parts.ToolVersion },
            ["model"] = parts.ModelId is null ? null : new JsonObject { ["id"] = parts.ModelId, ["version"] = parts.ModelVersion },
        };
        var existing = Db.Query("SELECT " + EntryCols + " FROM cache_entries WHERE key = ?", key.Value);
        if (existing.Count > 0)
        {
            var e = existing[0];
            if (e[5] is not null) throw new Abort(LeafErrors.CacheInvalidated, e[6]!);
            if (e[1] != p || e[2] != KindText(targetKind) || e[3] != target) throw new Abort(LeafErrors.IdempotencyConflict, "cache_key");
            return Result<CacheEntry>.Success(Entry(e, Problem(e)));
        }
        Db.Execute("INSERT INTO cache_entries (key, project_id, target_kind, target_id, depends_json, created_by, created_at) VALUES (?, ?, ?, ?, ?, ?, ?)",
            key.Value, p, KindText(targetKind), target, json.ToJsonString(), actor.ActorId, _reg.NowStamp());
        var row = Db.Query("SELECT " + EntryCols + " FROM cache_entries WHERE key = ?", key.Value)[0];
        return Result<CacheEntry>.Success(Entry(row, Problem(row)));
    });

    /// <summary>Read on the entry's project: the entry if it is still valid; otherwise it is marked invalid (once) and
    /// the answer is CACHE_INVALIDATED with the reason. A key the actor cannot see is REGISTRY_NOT_FOUND.</summary>
    public Result<CacheEntry> GetCache(ActorContext actor, string key) => Write(() =>
    {
        var rows = Db.Query("SELECT " + EntryCols + " FROM cache_entries WHERE key = ?", key ?? "");
        if (rows.Count == 0) throw new Abort(LeafErrors.RegistryNotFound, "cache");
        var e = rows[0];
        var r = _reg.Require(actor, Project(e[1]), Permission.Read);
        if (!r.Ok) throw new Abort(LeafErrors.RegistryNotFound, "cache");
        if (Problem(e) is { } why)
        {
            Mark(e, why);
            return Result<CacheEntry>.Fail(LeafErrors.CacheInvalidated, why);   // returned, not thrown: the mark is kept
        }
        return Result<CacheEntry>.Success(Entry(e, null));
    });

    /// <summary>The owner of every workspace: marks every entry that is no longer valid, and every entry made with a
    /// tool or model whose current version (<paramref name="currentTools"/>, <paramref name="currentModels"/>: id to
    /// version) is another one.</summary>
    public Result<InvalidationReport> InvalidateStale(ActorContext actor, IReadOnlyDictionary<string, string>? currentTools = null,
        IReadOnlyDictionary<string, string>? currentModels = null) => Write(() =>
    {
        if (!_reg.OwnsEveryWorkspace(actor)) throw new Abort(LeafErrors.RegistryAccessDenied, "owner");
        var list = new List<(string, string)>();
        foreach (var e in Db.Query("SELECT " + EntryCols + " FROM cache_entries WHERE invalidated_at IS NULL ORDER BY created_at, key"))
        {
            var d = JsonNode.Parse(e[4]!)!.AsObject();
            string? why = Problem(e);
            string tool = d["tool"]!["id"]!.GetValue<string>(), toolVersion = d["tool"]!["version"]!.GetValue<string>();
            if (why is null && currentTools is not null && currentTools.TryGetValue(tool, out var tv) && tv != toolVersion) why = "tool_version";
            if (why is null && currentModels is not null && d["model"] is JsonObject m && currentModels.TryGetValue(m["id"]!.GetValue<string>(), out var mv)
                && mv != m["version"]!.GetValue<string>()) why = "model_version";
            if (why is null) continue;
            Mark(e, why);
            list.Add((e[0]!, why));
        }
        return Result<InvalidationReport>.Success(new InvalidationReport(list));
    });

    /// <summary>Why the entry is not valid now, or null.</summary>
    private string? Problem(string?[] e)
    {
        if (e[5] is not null) return e[6];
        bool target = e[2] == "note"
            ? Db.Scalar("SELECT count(*) FROM notes WHERE id = ? AND lifecycle = 'cache' AND archived_at IS NULL", e[3]) == "1"
            : Db.Scalar("SELECT count(*) FROM artifacts WHERE id = ? AND stale = 0 AND state IN ('ready', 'review_required', 'approved')", e[3]) == "1";
        if (!target) return "target_gone";
        var d = JsonNode.Parse(e[4]!)!.AsObject();
        foreach (var s in d["sources"]!.AsArray())
            if (Db.Scalar("SELECT count(*) FROM sources s WHERE s.id = ? AND NOT EXISTS (SELECT 1 FROM sources n WHERE n.root_id = s.root_id " +
                          "AND n.relative_path = s.relative_path AND n.version > s.version)", s!.GetValue<string>()) != "1")
                return "source_changed";
        foreach (var n in d["notes"]!.AsArray())
            if (Db.Scalar("SELECT revision FROM notes WHERE id = ?", n!["id"]!.GetValue<string>()) != n["revision"]!.GetValue<int>().ToString(System.Globalization.CultureInfo.InvariantCulture))
                return "note_changed";
        string now = _reg.NowStamp();
        foreach (var g in d["grants"]!.AsArray())
            if (Db.Scalar("SELECT count(*) FROM project_grants WHERE id = ? AND revoked_at IS NULL AND expires_at > ?", g!.GetValue<string>(), now) != "1")
                return "grant_revoked";
        return null;
    }

    private void Mark(string?[] e, string why)
    {
        if (e[5] is null)
            Db.Execute("UPDATE cache_entries SET invalidated_at = ?, reason = ? WHERE key = ? AND invalidated_at IS NULL", _reg.NowStamp(), why, e[0]);
    }

    private static CacheEntry Entry(string?[] e, string? problem)
    {
        var d = JsonNode.Parse(e[4]!)!.AsObject();
        var model = d["model"] as JsonObject;
        return new CacheEntry(e[0]!, Project(e[1]), e[2] == "note" ? SearchKind.Note : SearchKind.Artifact, Guid.Parse(e[3]!),
            d["tool"]!["id"]!.GetValue<string>(), d["tool"]!["version"]!.GetValue<string>(), model?["id"]?.GetValue<string>(),
            model?["version"]?.GetValue<string>(), problem is null, problem);
    }
}
