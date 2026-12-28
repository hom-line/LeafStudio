using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Workspace;

/// <summary>S6.83w: one project as the project sync sends it: its JSON (<see cref="ProjectTransfer.Schema"/>), the SHA-256 of
/// that JSON, how deep it is (parents first), and the artifact contents it needs (SHA-256, length).</summary>
public sealed record ProjectPackage(ProjectId Id, int Depth, byte[] Json, string Sha256, IReadOnlyList<(string Sha256, long Length)> Blobs,
    int Notes, int Files);

/// <summary>S6.83w: what writing one project from another computer did. <see cref="Busy"/>: a task runs in it, so nothing was
/// written (P6 A: next time). <see cref="Skipped"/>: notes left out (open with changes not saved here, or refused).</summary>
public sealed record ProjectImport(bool Changed, bool Busy, int Notes, int Copies, int Files, int Skipped, int MissingBlobs, string? Error = null);

/// <summary>S6.83w (P7 A): how many projects, project notes and files this computer has (for the first sync's question).</summary>
public sealed record ProjectTotals(int Projects, int Notes, int Files);

/// <summary>S6.83w (P1-P6 A, Q1-Q6 A): the projects of the local person as packages for the project sync, and packages from
/// another computer written back through the core's own import methods (they check who asks; the database file is never
/// copied or changed from outside). What travels: workspaces, projects and subprojects, project folders by name (never a path
/// or a file in them), source records (SHA-256 and name), the notes of <see cref="NoteStore.SyncedLifecycles"/> with every
/// version, and finished or approved artifacts with their content. What stays: tasks, tool calls, approvals, the outbox, AI
/// grants and identities, members, the search index and caches.</summary>
public sealed class ProjectTransfer
{
    public const string Schema = "leaf.project/1";
    private static readonly ActorContext Me = WorkspaceService.LocalUser;
    private readonly WorkspaceService _s;

    internal ProjectTransfer(WorkspaceService service) => _s = service;

    /// <summary>Every project of every workspace the local person owns, archived ones too, parents first.</summary>
    public Result<IReadOnlyList<ProjectPackage>> ExportAll() => _s.Locked(() =>
    {
        var spaces = _s.Reg.SyncWorkspaces(Me);
        if (!spaces.Ok) return Result<IReadOnlyList<ProjectPackage>>.Fail(spaces.Failure!);
        var list = new List<ProjectPackage>();
        foreach (var ws in spaces.Value)
        {
            var projects = _s.Reg.SyncProjects(Me, ws.Id);
            if (!projects.Ok) return Result<IReadOnlyList<ProjectPackage>>.Fail(projects.Failure!);
            var byId = projects.Value.ToDictionary(p => p.Id);
            foreach (var p in projects.Value)
            {
                var one = Package(ws, p, Depth(p, byId));
                if (!one.Ok) return Result<IReadOnlyList<ProjectPackage>>.Fail(one.Failure!);
                list.Add(one.Value);
            }
        }
        return Result<IReadOnlyList<ProjectPackage>>.Success(list.OrderBy(p => p.Depth).ThenBy(p => p.Id.Value).ToList());
    });

    private static int Depth(SyncProjectRow p, Dictionary<ProjectId, SyncProjectRow> all)
    {
        int depth = 0;
        var at = p;
        while (at.ParentId is { } parent && all.TryGetValue(parent, out var up) && depth < 1000) { depth++; at = up; }
        return depth;
    }

    private Result<ProjectPackage> Package(SyncWorkspaceRow ws, SyncProjectRow p, int depth)
    {
        var roots = _s.Reg.SyncRoots(Me, p.Id);
        var sources = roots.Ok ? _s.Artifacts.SyncSources(Me, p.Id) : Result<IReadOnlyList<SyncSourceRow>>.Fail(roots.Failure!);
        var artifacts = sources.Ok ? _s.Artifacts.SyncArtifacts(Me, p.Id) : Result<IReadOnlyList<SyncArtifactRow>>.Fail(sources.Failure!);
        var notes = artifacts.Ok ? _s.NoteStore.SyncNotes(Me, p.Id) : Result<IReadOnlyList<SyncNoteRow>>.Fail(artifacts.Failure!);
        if (!notes.Ok) return Result<ProjectPackage>.Fail(notes.Failure!);
        var json = new JsonObject
        {
            ["schema"] = Schema,
            ["workspace"] = new JsonObject { ["id"] = Id(ws.Id), ["name"] = ws.Name, ["createdAt"] = ws.CreatedAt, ["updatedAt"] = ws.UpdatedAt },
            ["project"] = new JsonObject
            {
                ["id"] = Id(p.Id), ["parent"] = p.ParentId is { } q ? Id(q) : null, ["name"] = p.Name, ["archivedAt"] = p.ArchivedAt,
                ["createdAt"] = p.CreatedAt, ["updatedAt"] = p.UpdatedAt,
            },
            ["roots"] = new JsonArray(roots.Value.Select(r => (JsonNode)new JsonObject
                { ["id"] = Id(r.Id), ["name"] = r.Name, ["access"] = r.Access == RootAccess.Read ? "read" : "read_write" }).ToArray()),
            ["sources"] = new JsonArray(sources.Value.Select(s => (JsonNode)new JsonObject
            {
                ["id"] = Id(s.Id), ["root"] = Id(s.RootId), ["path"] = s.RelativePath, ["version"] = s.Version, ["sha256"] = s.Sha256, ["length"] = s.Length,
                ["modifiedAt"] = s.ModifiedAt, ["mediaType"] = s.MediaType, ["observedAt"] = s.ObservedAt, ["by"] = s.RegisteredBy,
            }).ToArray()),
            ["artifacts"] = new JsonArray(artifacts.Value.Select(a => (JsonNode)new JsonObject
            {
                ["id"] = Id(a.Id), ["logical"] = a.LogicalId, ["version"] = a.Version, ["state"] = a.State, ["stale"] = a.Stale, ["mediaType"] = a.MediaType,
                ["name"] = a.FileName, ["sha256"] = a.Sha256, ["length"] = a.Length, ["by"] = a.CreatedBy, ["createdAt"] = a.CreatedAt, ["finalizedAt"] = a.FinalizedAt,
                ["provenance"] = new JsonArray(a.Provenance.Select(l => (JsonNode)new JsonObject
                {
                    ["id"] = l.Id, ["relation"] = l.Relation, ["source"] = l.SourceId, ["input"] = l.InputArtifactId, ["locator"] = l.LocatorJson, ["at"] = l.CreatedAt,
                }).ToArray()),
            }).ToArray()),
            ["notes"] = new JsonArray(notes.Value.Select(n => (JsonNode)new JsonObject
            {
                ["id"] = Id(n.Id), ["title"] = n.Title, ["lifecycle"] = n.Lifecycle, ["generatedBy"] = n.GeneratedBy, ["expiresAt"] = n.ExpiresAt,
                ["archivedAt"] = n.ArchivedAt, ["createdBy"] = n.CreatedBy, ["createdAt"] = n.CreatedAt, ["updatedAt"] = n.UpdatedAt,
                ["revisions"] = new JsonArray(n.Revisions.Select(r => (JsonNode)new JsonObject
                {
                    ["sha256"] = r.Sha256, ["document"] = r.DocumentJson, ["author"] = r.AuthorId, ["authorType"] = r.AuthorType,
                    ["proposedBy"] = r.ProposedBy, ["reason"] = r.Reason, ["at"] = r.CreatedAt,
                }).ToArray()),
            }).ToArray()),
        };
        byte[] bytes = Encoding.UTF8.GetBytes(json.ToJsonString());
        var blobs = artifacts.Value.Select(a => (a.Sha256, a.Length)).Distinct().ToList();
        return Result<ProjectPackage>.Success(new ProjectPackage(p.Id, depth, bytes, Convert.ToHexStringLower(SHA256.HashData(bytes)), blobs,
            notes.Value.Count, artifacts.Value.Count));
    }

    /// <summary>An artifact's content, when this computer has it.</summary>
    public byte[]? Blob(string sha256)
    {
        string? path = _s.Locked(() => Result<string?>.Success(_s.Artifacts.SyncBlob(sha256))).Value;
        if (path is null) return null;
        try { return File.ReadAllBytes(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Whether this computer has an artifact's content.</summary>
    public bool HasBlob(string sha256) => _s.Locked(() => Result<bool>.Success(_s.Artifacts.SyncBlob(sha256) is not null)).Value;

    /// <summary>P6 A: a task of the project is running (or being checked): it is not written now.</summary>
    public bool Busy(ProjectId project) => _s.Locked(() => _s.Reg.Reading(() => Result<bool>.Success(
        _s.Reg.Connection.Scalar("SELECT count(*) FROM tasks WHERE project_id = ? AND state IN ('running', 'verifying')", Id(project)) != "0"))).Value;

    /// <summary>P7 A: how many projects, project notes that travel and finished files this computer has.</summary>
    public Result<ProjectTotals> Totals()
    {
        var all = ExportAll();
        return all.Ok ? Result<ProjectTotals>.Success(new ProjectTotals(all.Value.Count, all.Value.Sum(p => p.Notes), all.Value.Sum(p => p.Files)))
            : Result<ProjectTotals>.Fail(all.Failure!);
    }

    /// <summary>P7 A (只用另一邊的): puts a project of this computer away. Nothing is deleted (projects only get archived): it is
    /// archived, and the sync does not send it again.</summary>
    public Result<ProjectInfo> PutAway(ProjectId project) => _s.Locked(() =>
    {
        var p = _s.Reg.GetProject(Me, project);
        if (!p.Ok) return p;
        return p.Value.Archived ? p : _s.Reg.Archive(Me, project, p.Value.Revision);
    });

    /// <summary>P7 A (只用另一邊的): a copy of this computer's projects in <paramref name="folder"/> (a new folder): the database as
    /// <c>catalog\leaf.sqlite</c> (a consistent copy, made by the database itself) and the artifact contents as <c>blobs</c>.</summary>
    /// <summary>S6.83w (P3 A): 連結資料夾…: this computer's folder for a folder from another computer (checked like 加資料夾).</summary>
    public Result<RootInfo> LinkFolder(RootId root, string path) => _s.Locked(() => _s.Reg.LinkRoot(WorkspaceService.LocalUser, root, path));

    public Result<string> BackupTo(string folder) => _s.Locked(() =>
    {
        try
        {
            if (Directory.Exists(folder) || File.Exists(folder)) return Result<string>.Fail(LeafErrors.RootInvalid, "backup_exists");
            string catalog = Path.Combine(folder, "catalog");
            Directory.CreateDirectory(catalog);
            string db = Path.Combine(catalog, "leaf.sqlite");
            var copied = _s.Reg.Reading(() =>
            {
                _s.Reg.Connection.Script("VACUUM INTO '" + db.Replace("'", "''", StringComparison.Ordinal) + "'");
                return Result<bool>.Success(true);
            });
            if (!copied.Ok) return Result<string>.Fail(copied.Failure!);
            string blobs = Path.Combine(_s.BaseFolder, "blobs");
            if (Directory.Exists(blobs))
                foreach (var file in Directory.EnumerateFiles(blobs, "*", SearchOption.AllDirectories))
                {
                    string to = Path.Combine(folder, "blobs", Path.GetRelativePath(blobs, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    // a new folder: never over a file (FileMode.CreateNew)
                    using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                    using var output = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    input.CopyTo(output);
                }
            return Result<string>.Success(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Result<string>.Fail(LeafErrors.DbError, "backup");
        }
    });

    /// <summary>Reads a package's project ID and how deep it is, or null when it is not a package.</summary>
    public static (ProjectId Id, string? Parent)? Peek(byte[] json)
    {
        try
        {
            var o = JsonNode.Parse(json) as JsonObject;
            if (o?["schema"]?.GetValue<string>() != Schema) return null;
            var p = o["project"] as JsonObject;
            return LeafIds.TryParse<ProjectId>(p?["id"]?.GetValue<string>(), out var id) ? (id, p!["parent"]?.GetValue<string>()) : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { return null; }
    }

    /// <summary>Writes a package from another computer, in one transaction (all of it or none). <paramref name="blob"/> gives an
    /// artifact's content (SHA-256, length) that this computer does not have yet; an artifact whose content is not there is
    /// left out, and so is a note that points at nothing it can write. <paramref name="keep"/>: notes not to write now (open
    /// with changes not saved). <paramref name="copyTitle"/>: (title, time) → the title of the older version's own note.</summary>
    public ProjectImport Import(byte[] json, Func<string, long, byte[]?> blob, Func<string, string, string> copyTitle, ISet<Guid>? keep = null)
    {
        JsonObject o;
        try { o = JsonNode.Parse(json) as JsonObject ?? throw new JsonException(); }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return new ProjectImport(false, false, 0, 0, 0, 0, 0, LeafErrors.JsonInvalid.Code); }
        try
        {
            if (Str(o, "schema") != Schema) return new ProjectImport(false, false, 0, 0, 0, 0, 0, LeafErrors.SchemaUnsupported.Code);
            var wsJson = Obj(o, "workspace");
            var pJson = Obj(o, "project");
            var ws = new SyncWorkspaceRow(Parse<WorkspaceId>(Str(wsJson, "id")), Str(wsJson, "name")!, Str(wsJson, "createdAt")!, Str(wsJson, "updatedAt"));
            var project = new SyncProjectRow(Parse<ProjectId>(Str(pJson, "id")), ws.Id,
                Str(pJson, "parent") is { } parent ? Parse<ProjectId>(parent) : null, Str(pJson, "name")!, Str(pJson, "archivedAt"),
                Str(pJson, "createdAt")!, Str(pJson, "updatedAt"));
            if (Busy(project.Id)) return new ProjectImport(false, true, 0, 0, 0, 0, 0);
            var roots = Arr(o, "roots").Select(r => new SyncRootRow(Parse<RootId>(Str(r, "id")), project.Id, Str(r, "name") ?? "?",
                Str(r, "access") == "read" ? RootAccess.Read : RootAccess.ReadWrite)).ToList();
            var sources = Arr(o, "sources").Select(s => new SyncSourceRow(Parse<SourceId>(Str(s, "id")), project.Id, Parse<RootId>(Str(s, "root")),
                Str(s, "path")!, Int(s, "version"), Str(s, "sha256")!, Long(s, "length"), Str(s, "modifiedAt")!, Str(s, "mediaType")!, Str(s, "observedAt")!,
                Str(s, "by")!)).ToList();
            var artifacts = Arr(o, "artifacts").Select(a => new SyncArtifactRow(Parse<ArtifactId>(Str(a, "id")), Str(a, "logical")!, Int(a, "version"), project.Id,
                Str(a, "state")!, a["stale"]?.GetValue<bool>() == true, Str(a, "mediaType")!, Str(a, "name")!, Str(a, "sha256")!, Long(a, "length"),
                Str(a, "by")!, Str(a, "createdAt")!, Str(a, "finalizedAt"),
                Arr(a, "provenance").Select(l => new SyncProvenanceRow(Str(l, "id")!, Str(l, "relation")!, Str(l, "source"), Str(l, "input"), Str(l, "locator"),
                    Str(l, "at")!)).ToList())).ToList();
            var notes = Arr(o, "notes").Select(n => new SyncNoteRow(Parse<NoteId>(Str(n, "id")), project.Id, Str(n, "title")!, Str(n, "lifecycle")!,
                Str(n, "generatedBy"), Str(n, "expiresAt"), Str(n, "archivedAt"), Str(n, "createdBy")!, Str(n, "createdAt")!, Str(n, "updatedAt")!,
                Arr(n, "revisions").Select(r => new SyncRevisionRow(Str(r, "document")!, Str(r, "sha256")!, Str(r, "author")!, Str(r, "authorType")!,
                    Str(r, "proposedBy"), Str(r, "reason") ?? "", Str(r, "at")!)).ToList())).ToList();

            // the contents first (files, outside the database): an artifact whose content cannot be had is left out
            int missing = 0;
            var have = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (sha, length) in artifacts.Select(a => (a.Sha256, a.Length)).Distinct())
            {
                if (HasBlob(sha)) { have.Add(sha); continue; }
                var bytes = blob(sha, length);
                Result<bool>? put = bytes is null ? null : _s.Locked(() => _s.Artifacts.ImportBlob(sha, length, bytes));
                if (put is { Ok: true }) have.Add(sha);
                else missing++;
            }
            int noteCount = 0, copies = 0, files = 0, skipped = 0;
            bool changed = false;
            var done = _s.Locked(() => _s.Reg.Together(() =>
            {
                var w = _s.Reg.ImportWorkspace(Me, ws);
                if (!w.Ok) return Result<bool>.Fail(w.Failure!);
                var p = _s.Reg.ImportProject(Me, project);
                if (!p.Ok) return Result<bool>.Fail(p.Failure!);
                changed |= w.Value | p.Value;
                foreach (var r in roots)
                {
                    var one = _s.Reg.ImportRoot(Me, r);
                    if (!one.Ok) return Result<bool>.Fail(one.Failure!);
                    changed |= one.Value;
                }
                foreach (var s in sources)
                {
                    var one = _s.Artifacts.ImportSource(Me, s);
                    if (one.Ok) changed |= one.Value;
                    else skipped++;
                }
                foreach (var a in artifacts.Where(a => have.Contains(a.Sha256)))
                {
                    var one = _s.Artifacts.ImportArtifact(Me, a);
                    if (!one.Ok) { skipped++; continue; }
                    if (one.Value) { files++; changed = true; }
                }
                foreach (var n in notes)
                {
                    if (keep is not null && keep.Contains(n.Id.Value)) { skipped++; continue; }
                    var one = _s.NoteStore.ImportNote(Me, n, copyTitle);
                    if (!one.Ok) { skipped++; continue; }
                    if (one.Value.Changed) { noteCount++; changed = true; }
                    if (one.Value.Copy is not null) copies++;
                }
                return Result<bool>.Success(true);
            }));
            if (!done.Ok) return new ProjectImport(false, false, 0, 0, 0, 0, missing, done.Failure!.Error.Code);
            return new ProjectImport(changed, false, noteCount, copies, files, skipped, missing);
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or NullReferenceException or KeyNotFoundException)
        {
            return new ProjectImport(false, false, 0, 0, 0, 0, 0, LeafErrors.JsonInvalid.Code);
        }
    }

    private static string Id<T>(T id) where T : struct, ILeafId<T> => LeafIds.Format(id);

    private static T Parse<T>(string? text) where T : struct, ILeafId<T> =>
        LeafIds.TryParse<T>(text, out var id) ? id : throw new FormatException(T.Kind);

    private static string? Str(JsonObject o, string key) => o[key] is JsonValue v ? v.GetValue<string>() : null;

    private static int Int(JsonObject o, string key) => o[key]!.GetValue<int>();

    private static long Long(JsonObject o, string key) => o[key]!.GetValue<long>();

    private static JsonObject Obj(JsonObject o, string key) => o[key] as JsonObject ?? throw new FormatException(key);

    private static IEnumerable<JsonObject> Arr(JsonObject o, string key) =>
        (o[key] as JsonArray ?? throw new FormatException(key)).Select(x => x as JsonObject ?? throw new FormatException(key));
}
