using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Leaf.Contracts;

namespace Leaf.Registry;

/// <summary>S6.2 (V5.5 section 3, F2): workspaces, projects and subprojects, members, grants, cross-project references
/// and project folders, in one SQLite file. Every call takes the <see cref="ActorContext"/> that asks and checks it
/// first (ADR-0006): nothing is allowed by default, and anything the actor cannot see is REGISTRY_NOT_FOUND. Bad input
/// and database failures come back as a <see cref="Failure"/>, never as an exception. One instance is one connection:
/// not for use from two threads at once.</summary>
public sealed partial class ProjectRegistry : IDisposable
{
    public const int MaxName = 200;
    private const int MaxDepth = 10_000;

    private Sqlite? _db;
    private readonly TimeProvider _clock;

    private ProjectRegistry(Sqlite db, TimeProvider clock)
    {
        _db = db;
        _clock = clock;
        _v12 = Schema.CurrentVersion(db) >= 12;
    }

    /// <summary>S6.83w (Q3 A): the file has V12 (an older one, opened with older migrations by a test, has no linked or updated_at).</summary>
    private readonly bool _v12;
    private string LinkedOnly => _v12 ? "linked = 1 AND " : "";

    /// <summary>Y3 A: where Leaf keeps the registry, %LOCALAPPDATA%\Leaf Studio\projects\catalog\leaf.sqlite (S6.20 R5 A;
    /// was %LOCALAPPDATA%\Leaf\catalog). Only the path (the program opens it under ShellServices' base folder); the
    /// tests always use a temporary folder.</summary>
    public static string DefaultPath() => Path.Combine(
        LocalAppData(), "Leaf Studio", "projects", "catalog", "leaf.sqlite");

    /// <summary>S6.71 (I3 A): the LOCALAPPDATA variable first (a test kit sets it; GetFolderPath does not read it on
    /// Windows), else the known folder. Same rule as DataFolders.LocalAppData, which this project cannot refer to.</summary>
    public static string LocalAppData() =>
        (Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? "").Trim() is { Length: > 0 } local ? Path.GetFullPath(local)
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>Opens (or creates) the registry file and brings its schema up to date. A database made by a newer
    /// version is SCHEMA_TOO_NEW and is not changed. Backs up an older schema before applying migrations.</summary>
    public static Result<ProjectRegistry> Open(string path, TimeProvider? clock = null) =>
        Open(path, clock ?? TimeProvider.System, Schema.All);

    internal static Result<ProjectRegistry> Open(string path, TimeProvider clock, IReadOnlyList<Migration> migrations)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal))
            return Result<ProjectRegistry>.Fail(LeafErrors.DbError, "path");
        Sqlite? db = null;
        try
        {
            EnsureDirectory(Path.GetDirectoryName(path)!);
            db = new Sqlite(path, create: true);
            db.BusyTimeout(5000);
            int current = Schema.CurrentVersion(db);
            int latest = migrations.Max(m => m.Version);
            if (current > latest)
            {
                db.Dispose();
                return Result<ProjectRegistry>.Fail(LeafErrors.SchemaTooNew, current + ">" + latest);
            }
            string? backup = null;
            if (current > 0 && current < latest)
            {
                try { backup = Backup(db, path, current, clock.GetUtcNow()); }
                catch (Exception e) when (e is SqliteError or IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
                {
                    db.Dispose();
                    return Result<ProjectRegistry>.Fail(LeafErrors.DbError, "backup");
                }
            }
            db.Script("PRAGMA foreign_keys = ON;");
            db.Script("PRAGMA journal_mode = WAL;");
            Schema.Apply(db, migrations, Stamp(clock.GetUtcNow()));
            return Result<ProjectRegistry>.Success(new ProjectRegistry(db, clock) { LastBackupPath = backup });
        }
        catch (Exception e) when (e is SqliteError or IOException or UnauthorizedAccessException)
        {
            db?.Dispose();
            return Result<ProjectRegistry>.Fail(LeafErrors.DbError, e is SqliteError ? e.Message : "folder");
        }
    }

    /// <summary>The backup created by this open, if it upgraded an existing catalog.</summary>
    public string? LastBackupPath { get; private init; }

    private static void EnsureDirectory(string folder)
    {
        if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);
    }

    private static string Backup(Sqlite db, string databasePath, int version, DateTimeOffset now)
    {
        string folder = Path.Combine(Path.GetDirectoryName(databasePath)!, "backup");
        // Serialize backup names for concurrent opens of catalogs in this directory (the page and the local worker run
        // in the same session; Local\ needs no privilege, unlike Global\).
        string identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(folder).ToUpperInvariant())));
        using var backupGate = new Mutex(false, @"Local\Leaf.Registry.Backup." + identity);
        try
        {
            if (!backupGate.WaitOne(TimeSpan.FromSeconds(5))) throw new IOException("backup lock");
        }
        catch (AbandonedMutexException) { } // This caller now owns the mutex.

        try
        {
            EnsureDirectory(folder);
            string timestamp = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
            string stem = "leaf-v" + version.ToString(CultureInfo.InvariantCulture) + "-" + timestamp;
            for (int number = 1; ; number++)
            {
                string suffix = number == 1 ? "" : "-" + number.ToString(CultureInfo.InvariantCulture);
                string path = Path.Combine(folder, stem + suffix + ".sqlite");
                if (File.Exists(path) || Directory.Exists(path)) continue;
                db.Script("VACUUM INTO '" + path.Replace("'", "''", StringComparison.Ordinal) + "'");
                return path;
            }
        }
        finally { backupGate.ReleaseMutex(); }
    }

    /// <summary>The schema version of the open database.</summary>
    public int SchemaVersion => Guard(() => Result<int>.Success(Schema.CurrentVersion(Db))).Value;

    public void Dispose()
    {
        _db?.Dispose();
        _db = null;
    }

    // ------------------------------------------------------------------ workspaces

    /// <summary>Only a person (actor type user) can make a workspace; they become its owner.</summary>
    public Result<WorkspaceInfo> CreateWorkspace(ActorContext actor, string name) => Guard(() =>
    {
        if (BadActor(actor) is { } bad) return Result<WorkspaceInfo>.Fail(bad);
        if (actor.Type != ActorType.User) return Result<WorkspaceInfo>.Fail(LeafErrors.RegistryAccessDenied, "only_users");
        if (BadName(name) is { } badName) return Result<WorkspaceInfo>.Fail(badName);
        var id = LeafIds.New<WorkspaceId>();
        Db.Execute("INSERT INTO workspaces (id, owner_id, name, revision, created_at) VALUES (?, ?, ?, 0, ?)",
            LeafIds.Format(id), actor.ActorId, name, Now());
        return Result<WorkspaceInfo>.Success(new WorkspaceInfo(id, actor.ActorId, name, 0));
    });

    /// <summary>The workspace, for its owner or for anyone who can see at least one of its projects.</summary>
    public Result<WorkspaceInfo> GetWorkspace(ActorContext actor, WorkspaceId id) => Guard(() =>
    {
        if (BadActor(actor) is { } bad) return Result<WorkspaceInfo>.Fail(bad);
        var ws = LoadWorkspace(id);
        if (ws is null || !(IsOwner(actor, ws) || LoadProjects(id).Any(p => Access(actor, p, ws) is not null)))
            return Result<WorkspaceInfo>.Fail(LeafErrors.RegistryNotFound, "workspace");
        return Result<WorkspaceInfo>.Success(ws);
    });

    // ------------------------------------------------------------------ projects

    /// <summary>A project at the top of the workspace (its owner only) or a subproject (Edit on the parent, which must be
    /// in the same workspace).</summary>
    public Result<ProjectInfo> CreateProject(ActorContext actor, WorkspaceId workspace, ProjectId? parent, string name) =>
        Write(() =>
        {
            if (BadActor(actor) is { } bad) return Result<ProjectInfo>.Fail(bad);
            if (BadName(name) is { } badName) return Result<ProjectInfo>.Fail(badName);
            var ws = LoadWorkspace(workspace);
            if (ws is null) return Result<ProjectInfo>.Fail(LeafErrors.RegistryNotFound, "workspace");
            if (parent is { } parentId)
            {
                var need = Need(actor, parentId, Permission.Edit);
                if (!need.Ok) return Result<ProjectInfo>.Fail(need.Failure!);
                if (need.Value.WorkspaceId != workspace) return Result<ProjectInfo>.Fail(LeafErrors.WorkspaceMismatch, "parent");
            }
            else if (!IsOwner(actor, ws))
                return Result<ProjectInfo>.Fail(GetWorkspace(actor, workspace).Ok ? LeafErrors.RegistryAccessDenied : LeafErrors.RegistryNotFound,
                    "top_level");
            var id = LeafIds.New<ProjectId>();
            Db.Execute("INSERT INTO projects (id, workspace_id, parent_project_id, name, revision, archived_at, created_at) VALUES (?, ?, ?, ?, 0, NULL, ?)",
                LeafIds.Format(id), LeafIds.Format(workspace), parent is { } p ? LeafIds.Format(p) : null, name, Now());
            return Result<ProjectInfo>.Success(new ProjectInfo(id, workspace, parent, name, 0, false));
        });

    public Result<ProjectInfo> GetProject(ActorContext actor, ProjectId id) => Guard(() =>
    {
        var need = Need(actor, id, Permission.Read);
        return need.Ok ? Result<ProjectInfo>.Success(Seen(actor, need.Value)) : Result<ProjectInfo>.Fail(need.Failure!);
    });

    /// <summary>Edit; REVISION_CONFLICT when <paramref name="expectedRevision"/> is not the stored one.</summary>
    public Result<ProjectInfo> Rename(ActorContext actor, ProjectId id, string name, long expectedRevision) => Write(() =>
    {
        if (BadName(name) is { } badName) return Result<ProjectInfo>.Fail(badName);
        var need = Need(actor, id, Permission.Edit);
        if (!need.Ok) return Result<ProjectInfo>.Fail(need.Failure!);
        return Update(actor, id, expectedRevision, "name = ?", name);
    });

    /// <summary>Manage on the project, and Edit on the new parent (or the workspace's owner, to move it to the top).
    /// A parent in another workspace is WORKSPACE_MISMATCH; the project itself or one of its subprojects is
    /// PROJECT_CYCLE. Nothing changes when it is refused.</summary>
    public Result<ProjectInfo> Move(ActorContext actor, ProjectId id, ProjectId? newParent, long expectedRevision) => Write(() =>
    {
        var need = Need(actor, id, Permission.Manage);
        if (!need.Ok) return Result<ProjectInfo>.Fail(need.Failure!);
        var project = need.Value;
        if (newParent is { } parentId)
        {
            var target = Need(actor, parentId, Permission.Edit);
            if (!target.Ok) return Result<ProjectInfo>.Fail(target.Failure!);
            if (target.Value.WorkspaceId != project.WorkspaceId) return Result<ProjectInfo>.Fail(LeafErrors.WorkspaceMismatch, "parent");
            if (parentId == id || Ancestry(target.Value).Contains(id)) return Result<ProjectInfo>.Fail(LeafErrors.ProjectCycle, "parent");
            return Update(actor, id, expectedRevision, "parent_project_id = ?", LeafIds.Format(parentId));
        }
        if (!IsOwner(actor, LoadWorkspace(project.WorkspaceId)!))
            return Result<ProjectInfo>.Fail(LeafErrors.RegistryAccessDenied, "top_level");
        return Update(actor, id, expectedRevision, "parent_project_id = ?", null);
    });

    /// <summary>Manage. Archiving hides the project and its subprojects from the tree; nothing is deleted (V5.5 3.1
    /// step 3: soft delete), and its members, grants, folders and references stay. Until it is unarchived it can only
    /// be read (S6.25 C3 A): see <see cref="WhenArchived"/>.</summary>
    public Result<ProjectInfo> Archive(ActorContext actor, ProjectId id, long expectedRevision) =>
        SetArchived(actor, id, expectedRevision, true);

    public Result<ProjectInfo> Unarchive(ActorContext actor, ProjectId id, long expectedRevision) =>
        SetArchived(actor, id, expectedRevision, false);

    private Result<ProjectInfo> SetArchived(ActorContext actor, ProjectId id, long expectedRevision, bool archived) => Write(() =>
    {
        var need = Need(actor, id, Permission.Manage, WhenArchived.Allow);
        if (!need.Ok) return Result<ProjectInfo>.Fail(need.Failure!);
        return Update(actor, id, expectedRevision, "archived_at = ?", archived ? Now() : null);
    });

    /// <summary>The projects of a workspace the actor can see, parents before children, siblings by name. The access
    /// check comes first: a project the actor cannot see is not in the list, and nothing tells how many there are.
    /// A visible project under a hidden parent is shown at the top.</summary>
    public Result<IReadOnlyList<ProjectInfo>> ListProjectTree(ActorContext actor, WorkspaceId workspace, bool includeArchived = false) =>
        Guard(() =>
        {
            if (BadActor(actor) is { } bad) return Result<IReadOnlyList<ProjectInfo>>.Fail(bad);
            var ws = LoadWorkspace(workspace);
            if (ws is null) return Result<IReadOnlyList<ProjectInfo>>.Fail(LeafErrors.RegistryNotFound, "workspace");
            var all = LoadProjects(workspace).ToDictionary(p => p.Id);
            var visible = all.Values.Where(p => Access(actor, p, ws) is not null).ToList();
            if (visible.Count == 0 && !IsOwner(actor, ws))
                return Result<IReadOnlyList<ProjectInfo>>.Fail(LeafErrors.RegistryNotFound, "workspace");
            if (!includeArchived) visible = visible.Where(p => !p.Archived && !Ancestry(p).Any(a => all[a].Archived)).ToList();
            var shown = visible.Select(p => p.Id).ToHashSet();
            var seen = visible.Select(p => p with { ParentId = p.ParentId is { } q && shown.Contains(q) ? q : null }).ToList();
            var ordered = new List<ProjectInfo>();
            void Add(ProjectId? parent)
            {
                foreach (var p in seen.Where(p => p.ParentId == parent).OrderBy(p => p.Name, StringComparer.Ordinal).ThenBy(p => p.Id.Value))
                {
                    ordered.Add(p);
                    Add(p.Id);
                }
            }
            Add(null);
            return Result<IReadOnlyList<ProjectInfo>>.Success(ordered);
        });

    /// <summary>Read. Only counts of what the actor can see (notes and tasks come with F3 to F5).</summary>
    public Result<ProjectOverview> GetProjectOverview(ActorContext actor, ProjectId id) => Guard(() =>
    {
        var need = Need(actor, id, Permission.Read);
        if (!need.Ok) return Result<ProjectOverview>.Fail(need.Failure!);
        var ws = LoadWorkspace(need.Value.WorkspaceId)!;
        int children = LoadProjects(need.Value.WorkspaceId).Count(p => p.ParentId == id && !p.Archived && Access(actor, p, ws) is not null);
        int roots = int.Parse(Db.Scalar($"SELECT count(*) FROM project_roots WHERE {LinkedOnly}project_id = ?", LeafIds.Format(id))!, CultureInfo.InvariantCulture);
        return Result<ProjectOverview>.Success(new ProjectOverview(Seen(actor, need.Value), children, roots));
    });

    // ------------------------------------------------------------------ members and grants

    /// <summary>Manage. Members are people (actor type user); the role covers the project and its subprojects.</summary>
    public Result<MemberInfo> AddMember(ActorContext actor, ProjectId project, string memberId, MemberRole role) => Write(() =>
    {
        if (!ActorContext.IsActorId(memberId) || !Enum.IsDefined(role)) return Result<MemberInfo>.Fail(LeafErrors.ActorInvalid, "member");
        var need = Need(actor, project, Permission.Manage);
        if (!need.Ok) return Result<MemberInfo>.Fail(need.Failure!);
        Db.Execute("INSERT INTO project_members (project_id, actor_id, role, added_by, added_at) VALUES (?, ?, ?, ?, ?) " +
                   "ON CONFLICT (project_id, actor_id) DO UPDATE SET role = excluded.role, added_by = excluded.added_by, added_at = excluded.added_at",
            LeafIds.Format(project), memberId, RoleText(role), actor.ActorId, Now());
        return Result<MemberInfo>.Success(new MemberInfo(memberId, role));
    });

    public Result<bool> RemoveMember(ActorContext actor, ProjectId project, string memberId) => Write(() =>
    {
        var need = Need(actor, project, Permission.Manage);
        if (!need.Ok) return Result<bool>.Fail(need.Failure!);
        return Result<bool>.Success(Db.Execute("DELETE FROM project_members WHERE project_id = ? AND actor_id = ?",
            LeafIds.Format(project), memberId ?? "") > 0);
    });

    public Result<IReadOnlyList<MemberInfo>> ListMembers(ActorContext actor, ProjectId project) => Guard(() =>
    {
        var need = Need(actor, project, Permission.Manage, WhenArchived.Allow);
        if (!need.Ok) return Result<IReadOnlyList<MemberInfo>>.Fail(need.Failure!);
        return Result<IReadOnlyList<MemberInfo>>.Success(Db.Query(
                "SELECT actor_id, role FROM project_members WHERE project_id = ? ORDER BY actor_id", LeafIds.Format(project))
            .Select(r => new MemberInfo(r[0]!, ParseRole(r[1]!))).ToList());
    });

    /// <summary>Manage. Access for an agent, a service worker or a guest, on the project and its subprojects, until
    /// <paramref name="expiresAt"/> (required, in the future: GRANT_EXPIRED). People are members instead, and a guest
    /// can only read (ACTOR_INVALID).</summary>
    public Result<GrantInfo> Grant(ActorContext actor, ProjectId project, ActorContext grantee, GrantAccess access,
        DateTimeOffset expiresAt) => Write(() =>
    {
        if (BadActor(grantee) is not null || grantee.Type == ActorType.User || !Enum.IsDefined(access))
            return Result<GrantInfo>.Fail(LeafErrors.ActorInvalid, "grantee");
        if (grantee.Type == ActorType.Guest && access != GrantAccess.Read)
            return Result<GrantInfo>.Fail(LeafErrors.ActorInvalid, "guest_read_only");
        var need = Need(actor, project, Permission.Manage);
        if (!need.Ok) return Result<GrantInfo>.Fail(need.Failure!);
        if (expiresAt <= _clock.GetUtcNow()) return Result<GrantInfo>.Fail(LeafErrors.GrantExpired, "expires_at");
        var id = LeafIds.New<GrantId>();
        Db.Execute("INSERT INTO project_grants (id, project_id, actor_type, actor_id, actions, expires_at, issuer_id, created_at, revoked_at) " +
                   "VALUES (?, ?, ?, ?, ?, ?, ?, ?, NULL)",
            LeafIds.Format(id), LeafIds.Format(project), TypeText(grantee.Type), grantee.ActorId,
            access == GrantAccess.Read ? "read" : "edit", Stamp(expiresAt), actor.ActorId, Now());
        return Result<GrantInfo>.Success(new GrantInfo(id, project, grantee.Type, grantee.ActorId, access, expiresAt, false));
    });

    /// <summary>Manage on the grant's project. A revoked grant stops at once (the next call already does not see it).</summary>
    public Result<GrantInfo> Revoke(ActorContext actor, GrantId grant) => Write(() =>
    {
        var row = Db.Query("SELECT project_id FROM project_grants WHERE id = ?", LeafIds.Format(grant));
        if (row.Count == 0 || !TryProject(row[0][0], out var project)) return Result<GrantInfo>.Fail(LeafErrors.RegistryNotFound, "grant");
        var need = Need(actor, project, Permission.Manage);
        if (!need.Ok) return Result<GrantInfo>.Fail(need.Failure!.Error == LeafErrors.RegistryNotFound ? new Failure(LeafErrors.RegistryNotFound, "grant") : need.Failure!);
        Db.Execute("UPDATE project_grants SET revoked_at = coalesce(revoked_at, ?) WHERE id = ?", Now(), LeafIds.Format(grant));
        return Result<GrantInfo>.Success(LoadGrants("id = ?", LeafIds.Format(grant))[0]);
    });

    public Result<IReadOnlyList<GrantInfo>> ListGrants(ActorContext actor, ProjectId project) => Guard(() =>
    {
        var need = Need(actor, project, Permission.Manage, WhenArchived.Allow);
        if (!need.Ok) return Result<IReadOnlyList<GrantInfo>>.Fail(need.Failure!);
        return Result<IReadOnlyList<GrantInfo>>.Success(LoadGrants("project_id = ?", LeafIds.Format(project)));
    });

    /// <summary>What the actor may do on the project: null when it cannot see it (as REGISTRY_NOT_FOUND would say).</summary>
    public Result<Permission?> PermissionOn(ActorContext actor, ProjectId project) => Guard(() =>
    {
        if (BadActor(actor) is { } bad) return Result<Permission?>.Fail(bad);
        var row = LoadProject(project);
        return Result<Permission?>.Success(row is null ? null : Access(actor, row, LoadWorkspace(row.WorkspaceId)!));
    });

    // ------------------------------------------------------------------ cross-project references (Y6 A)

    /// <summary>Lets <paramref name="from"/> read <paramref name="to"/> until <paramref name="expiresAt"/> (required).
    /// Manage on <paramref name="to"/> (the data being shared) and Read on <paramref name="from"/>; same workspace
    /// only (cross-workspace sharing is still undecided: V5.5 section 23). Read only.</summary>
    public Result<ReferenceInfo> GrantReference(ActorContext actor, ProjectId from, ProjectId to, DateTimeOffset expiresAt) => Write(() =>
    {
        var source = Need(actor, from, Permission.Read);
        if (!source.Ok) return Result<ReferenceInfo>.Fail(source.Failure!);
        var target = Need(actor, to, Permission.Manage);
        if (!target.Ok) return Result<ReferenceInfo>.Fail(target.Failure!);
        if (from == to) return Result<ReferenceInfo>.Fail(LeafErrors.ContextInvalid, "same_project");
        if (source.Value.WorkspaceId != target.Value.WorkspaceId) return Result<ReferenceInfo>.Fail(LeafErrors.WorkspaceMismatch, "to");
        if (expiresAt <= _clock.GetUtcNow()) return Result<ReferenceInfo>.Fail(LeafErrors.GrantExpired, "expires_at");
        var id = LeafIds.New<ReferenceId>();
        Db.Execute("INSERT INTO cross_project_refs (id, from_project_id, to_project_id, scope, expires_at, issuer_id, created_at, revoked_at) " +
                   "VALUES (?, ?, ?, 'read', ?, ?, ?, NULL)",
            LeafIds.Format(id), LeafIds.Format(from), LeafIds.Format(to), Stamp(expiresAt), actor.ActorId, Now());
        return Result<ReferenceInfo>.Success(new ReferenceInfo(id, from, to, expiresAt, false));
    });

    /// <summary>Manage on either end.</summary>
    public Result<ReferenceInfo> RevokeReference(ActorContext actor, ReferenceId reference) => Write(() =>
    {
        var found = LoadReferences("id = ?", LeafIds.Format(reference));
        if (found.Count == 0) return Result<ReferenceInfo>.Fail(LeafErrors.RegistryNotFound, "reference");
        var r = found[0];
        var from = Need(actor, r.From, Permission.Manage);
        var to = Need(actor, r.To, Permission.Manage);
        if (!from.Ok && !to.Ok)
            return from.Failure!.Error == LeafErrors.ProjectArchived || to.Failure!.Error == LeafErrors.ProjectArchived
                ? Result<ReferenceInfo>.Fail(LeafErrors.ProjectArchived, "project") : Result<ReferenceInfo>.Fail(LeafErrors.RegistryNotFound, "reference");
        Db.Execute("UPDATE cross_project_refs SET revoked_at = coalesce(revoked_at, ?) WHERE id = ?", Now(), LeafIds.Format(reference));
        return Result<ReferenceInfo>.Success(LoadReferences("id = ?", LeafIds.Format(reference))[0]);
    });

    /// <summary>Read on <paramref name="from"/>: may work in <paramref name="from"/> read <paramref name="to"/>?
    /// True only with a reference from one to the other that is not revoked or expired.</summary>
    public Result<bool> CanReadAcross(ActorContext actor, ProjectId from, ProjectId to) => Guard(() =>
    {
        var source = Need(actor, from, Permission.Read);
        if (!source.Ok) return Result<bool>.Fail(source.Failure!);
        var now = _clock.GetUtcNow();
        return Result<bool>.Success(LoadReferences("from_project_id = ? AND to_project_id = ?", LeafIds.Format(from), LeafIds.Format(to))
            .Any(r => !r.Revoked && r.ExpiresAt > now));
    });

    // ------------------------------------------------------------------ project folders (Y7 A)

    /// <summary>Edit. The folder must pass <see cref="Roots.Check"/>; the same folder twice gives the first record back.
    /// The registry never reads, writes or lists anything in the folder.</summary>
    public Result<RootInfo> RegisterRoot(ActorContext actor, ProjectId project, string path, RootAccess access) => Write(() =>
    {
        if (!Enum.IsDefined(access)) return Result<RootInfo>.Fail(LeafErrors.RootInvalid, "access");
        var need = Need(actor, project, Permission.Edit);
        if (!need.Ok) return Result<RootInfo>.Fail(need.Failure!);
        var check = Roots.Check(path);
        if (!check.Ok) return Result<RootInfo>.Fail(check.Failure!);
        var existing = LoadRoots("project_id = ? AND path = ?", LeafIds.Format(project), check.Value);
        if (existing.Count > 0) return Result<RootInfo>.Success(existing[0]);
        var id = LeafIds.New<RootId>();
        Db.Execute("INSERT INTO project_roots (id, project_id, path, access, registered_by, registered_at) VALUES (?, ?, ?, ?, ?, ?)",
            LeafIds.Format(id), LeafIds.Format(project), check.Value, access == RootAccess.Read ? "read" : "read_write", actor.ActorId, Now());
        return Result<RootInfo>.Success(new RootInfo(id, project, check.Value, access));
    });

    /// <summary>Read. Checks the folder again before anyone uses it: it may have been deleted, or replaced by a
    /// junction, since it was registered.</summary>
    public Result<RootInfo> ResolveRoot(ActorContext actor, RootId root) => Guard(() =>
    {
        var found = LoadRoots("id = ?", LeafIds.Format(root));
        if (found.Count == 0) return Result<RootInfo>.Fail(LeafErrors.RegistryNotFound, "root");
        var need = Need(actor, found[0].ProjectId, Permission.Read);
        if (!need.Ok) return Result<RootInfo>.Fail(LeafErrors.RegistryNotFound, "root");
        var check = Roots.Check(found[0].Path);
        if (!check.Ok) return Result<RootInfo>.Fail(check.Failure!);
        if (!string.Equals(check.Value, found[0].Path, StringComparison.OrdinalIgnoreCase))
            return Result<RootInfo>.Fail(LeafErrors.RootInvalid, "changed");
        return Result<RootInfo>.Success(found[0]);
    });

    public Result<IReadOnlyList<RootInfo>> ListRoots(ActorContext actor, ProjectId project) => Guard(() =>
    {
        var need = Need(actor, project, Permission.Read);
        if (!need.Ok) return Result<IReadOnlyList<RootInfo>>.Fail(need.Failure!);
        return Result<IReadOnlyList<RootInfo>>.Success(LoadRoots("project_id = ?", LeafIds.Format(project)));
    });

    /// <summary>S6.10 X2 A (ADR-0029): makes a project folder writable or read-only again. A person (actor type user)
    /// with Manage only; the folder is checked again first (Roots.Check) and must still be the registered path. The
    /// change is recorded in file_operations. Asking for the access it already has changes nothing and records nothing.</summary>
    public Result<RootInfo> SetRootAccess(ActorContext actor, RootId root, RootAccess access) => Write(() =>
    {
        if (!Enum.IsDefined(access)) return Result<RootInfo>.Fail(LeafErrors.RootInvalid, "access");
        if (BadActor(actor) is { } bad) return Result<RootInfo>.Fail(bad);
        var found = LoadRoots("id = ?", LeafIds.Format(root));
        if (found.Count == 0 || !Need(actor, found[0].ProjectId, Permission.Read).Ok) return Result<RootInfo>.Fail(LeafErrors.RegistryNotFound, "root");
        if (actor.Type != ActorType.User) return Result<RootInfo>.Fail(LeafErrors.RegistryAccessDenied, "only_users");
        var need = Need(actor, found[0].ProjectId, Permission.Manage);
        if (!need.Ok) return Result<RootInfo>.Fail(need.Failure!);
        var check = Roots.Check(found[0].Path);
        if (!check.Ok) return Result<RootInfo>.Fail(check.Failure!);
        if (!string.Equals(check.Value, found[0].Path, StringComparison.OrdinalIgnoreCase))
            return Result<RootInfo>.Fail(LeafErrors.RootInvalid, "changed");
        if (found[0].Access == access) return Result<RootInfo>.Success(found[0]);
        string text = access == RootAccess.Read ? "read" : "read_write";
        Db.Execute("UPDATE project_roots SET access = ? WHERE id = ?", text, LeafIds.Format(root));
        RecordFileOperation(actor, found[0].ProjectId, "root_access", root, "", null, null, null, text, "ok");
        return Result<RootInfo>.Success(found[0] with { Access = access });
    });

    /// <summary>Read: the newest <paramref name="limit"/> file operations of the project (1 to 1000), newest first.</summary>
    public Result<IReadOnlyList<FileOperationInfo>> ListFileOperations(ActorContext actor, ProjectId project, int limit = 100) => Guard(() =>
    {
        if (limit is < 1 or > 1000) return Result<IReadOnlyList<FileOperationInfo>>.Fail(LeafErrors.ListTooLong, "limit");
        var need = Need(actor, project, Permission.Read);
        if (!need.Ok) return Result<IReadOnlyList<FileOperationInfo>>.Fail(need.Failure!);
        return Result<IReadOnlyList<FileOperationInfo>>.Success(Db.Query(
                "SELECT id, project_id, actor_id, action, root_id, path, target_root_id, target_path, sha256, detail, result, created_at " +
                "FROM file_operations WHERE project_id = ? ORDER BY created_at DESC, rowid DESC LIMIT ?", LeafIds.Format(project), limit)
            .Select(r =>
            {
                TryProject(r[1], out var p);
                LeafIds.TryParse<RootId>(r[4], out var rootId);
                RootId? target = LeafIds.TryParse<RootId>(r[6], out var t) ? t : null;
                return new FileOperationInfo(Guid.Parse(r[0]!), p, r[2]!, r[3]!, rootId, r[5]!, target, r[7], r[8], r[9], r[10]!, ParseStamp(r[11]!));
            }).ToList());
    });

    /// <summary>Adds one row to file_operations. Only inside a write (<see cref="Writing{T}"/>), after the access
    /// check: the record and the decision are in one transaction.</summary>
    internal void RecordFileOperation(ActorContext actor, ProjectId project, string action, RootId root, string path, RootId? targetRoot,
        string? targetPath, string? sha256, string? detail, string result) =>
        Db.Execute("INSERT INTO file_operations (id, project_id, actor_id, actor_type, action, root_id, path, target_root_id, target_path, sha256, detail, result, created_at) " +
                   "VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
            Guid.CreateVersion7().ToString("D"), LeafIds.Format(project), actor.ActorId, actor.Type == ActorType.User ? "user" : TypeText(actor.Type), action,
            LeafIds.Format(root), path, targetRoot is { } tr ? LeafIds.Format(tr) : null, targetPath, sha256, detail, result, Now());

    /// <summary>The project folder's record, checked again like <see cref="ResolveRoot"/>, when the actor has at least
    /// <paramref name="need"/> on its project (Leaf.Workspace's file commands ask for Edit).</summary>
    internal Result<RootInfo> ResolveRootFor(ActorContext actor, RootId root, Permission need) => Guard(() =>
    {
        var found = LoadRoots("id = ?", LeafIds.Format(root));
        if (found.Count == 0 || !Need(actor, found[0].ProjectId, Permission.Read).Ok) return Result<RootInfo>.Fail(LeafErrors.RegistryNotFound, "root");
        var have = Need(actor, found[0].ProjectId, need);
        if (!have.Ok) return Result<RootInfo>.Fail(have.Failure!);
        var check = Roots.Check(found[0].Path);
        if (!check.Ok) return Result<RootInfo>.Fail(check.Failure!);
        if (!string.Equals(check.Value, found[0].Path, StringComparison.OrdinalIgnoreCase))
            return Result<RootInfo>.Fail(LeafErrors.RootInvalid, "changed");
        return Result<RootInfo>.Success(found[0]);
    });

    // ------------------------------------------------------------------ access (ADR-0006)

    /// <summary>The project, when the actor can see it and has at least <paramref name="need"/>; REGISTRY_NOT_FOUND
    /// when it does not exist or the actor cannot see it; REGISTRY_ACCESS_DENIED when it can see it but not do this.
    /// S6.25 (C3 A, ADR-0042): more than Read on an archived project, or one below it, is PROJECT_ARCHIVED unless
    /// <paramref name="archived"/> lets it through. This is the one place with that rule.</summary>
    private Result<ProjectInfo> Need(ActorContext actor, ProjectId id, Permission need, WhenArchived archived = WhenArchived.Refuse)
    {
        if (BadActor(actor) is { } bad) return Result<ProjectInfo>.Fail(bad);
        var row = LoadProject(id);
        if (row is null) return Result<ProjectInfo>.Fail(LeafErrors.RegistryNotFound, "project");
        var have = Access(actor, row, LoadWorkspace(row.WorkspaceId)!);
        if (have is null) return Result<ProjectInfo>.Fail(LeafErrors.RegistryNotFound, "project");
        if (have < need) return Result<ProjectInfo>.Fail(LeafErrors.RegistryAccessDenied, need.ToString().ToLowerInvariant());
        if (need > Permission.Read && archived != WhenArchived.Allow && IsArchived(row)
            && !(archived == WhenArchived.AllowLeaseHolder && HoldsLease(actor, id)))
            return Result<ProjectInfo>.Fail(LeafErrors.ProjectArchived, "project");
        return Result<ProjectInfo>.Success(row);
    }

    /// <summary>The project or one above it is archived.</summary>
    private bool IsArchived(ProjectInfo project) =>
        project.Archived || Ancestry(project).Any(above => LoadProject(above) is { Archived: true });

    /// <summary>C4 A: a service worker whose task of this project was running when the project was archived: it may
    /// finish it and keep the results.</summary>
    private bool HoldsLease(ActorContext actor, ProjectId project) =>
        actor.Type == ActorType.ServiceWorker && Db.Scalar("SELECT count(*) FROM tasks WHERE project_id = ? AND lease_owner = ? AND lease_token IS NOT NULL " +
            "AND needs_inspection = 0 AND lease_until > ?", LeafIds.Format(project), actor.ActorId, Now()) != "0";

    /// <summary>The workspace's owner may do everything. Otherwise the best of: the person's member roles on the
    /// project and the projects above it; or, for an agent, service worker or guest, its grants there that are not
    /// revoked or expired. Nothing else: no access by default.</summary>
    private Permission? Access(ActorContext actor, ProjectInfo project, WorkspaceInfo workspace)
    {
        if (IsOwner(actor, workspace)) return Permission.Manage;
        var chain = Ancestry(project).Prepend(project.Id).Select(LeafIds.Format).ToList();
        string marks = string.Join(", ", chain.Select(_ => "?"));
        Permission? best = null;
        if (actor.Type == ActorType.User)
        {
            foreach (var r in Db.Query($"SELECT role FROM project_members WHERE actor_id = ? AND project_id IN ({marks})",
                         [actor.ActorId, .. chain]))
                best = Max(best, ParseRole(r[0]!) switch { MemberRole.Owner => Permission.Manage, MemberRole.Editor => Permission.Edit, _ => Permission.Read });
            return best;
        }
        var now = _clock.GetUtcNow();
        foreach (var r in Db.Query($"SELECT actions, expires_at FROM project_grants WHERE actor_type = ? AND actor_id = ? AND revoked_at IS NULL AND project_id IN ({marks})",
                     [TypeText(actor.Type), actor.ActorId, .. chain]))
        {
            if (ParseStamp(r[1]!) <= now) continue;
            var p = r[0] == "edit" && actor.Type != ActorType.Guest ? Permission.Edit : Permission.Read;
            best = Max(best, p);
        }
        return best;
    }

    private static Permission? Max(Permission? a, Permission b) => a is { } x && x >= b ? x : b;

    private static bool IsOwner(ActorContext actor, WorkspaceInfo workspace) =>
        actor.Type == ActorType.User && actor.ActorId == workspace.OwnerId;

    /// <summary>The project as the actor sees it: a parent it cannot see is not shown.</summary>
    private ProjectInfo Seen(ActorContext actor, ProjectInfo p)
    {
        if (p.ParentId is not { } parent) return p;
        var row = LoadProject(parent);
        return row is not null && Access(actor, row, LoadWorkspace(row.WorkspaceId)!) is not null ? p : p with { ParentId = null };
    }

    /// <summary>The IDs of the projects above <paramref name="project"/>, nearest first.</summary>
    private List<ProjectId> Ancestry(ProjectInfo project)
    {
        var up = new List<ProjectId>();
        var at = project;
        while (at.ParentId is { } parent && up.Count < MaxDepth)
        {
            if (up.Contains(parent) || parent == project.Id) break;   // a cycle cannot be stored, but never loop on one
            up.Add(parent);
            var next = LoadProject(parent);
            if (next is null) break;
            at = next;
        }
        return up;
    }

    // ------------------------------------------------------------------ rows

    private Result<ProjectInfo> Update(ActorContext actor, ProjectId id, long expectedRevision, string set, object? value)
    {
        // S6.83w: updated_at is when it last changed (the project sync keeps the newer one)
        int changed = _v12
            ? Db.Execute($"UPDATE projects SET {set}, revision = revision + 1, updated_at = ? WHERE id = ? AND revision = ?", value, Now(), LeafIds.Format(id), expectedRevision)
            : Db.Execute($"UPDATE projects SET {set}, revision = revision + 1 WHERE id = ? AND revision = ?", value, LeafIds.Format(id), expectedRevision);
        if (changed == 0)
        {
            var now = LoadProject(id);
            return Result<ProjectInfo>.Fail(LeafErrors.RevisionConflict, $"expected {expectedRevision}, is {now?.Revision}");
        }
        return Result<ProjectInfo>.Success(Seen(actor, LoadProject(id)!));
    }

    private WorkspaceInfo? LoadWorkspace(WorkspaceId id)
    {
        var rows = Db.Query("SELECT id, owner_id, name, revision FROM workspaces WHERE id = ?", LeafIds.Format(id));
        return rows.Count == 0 ? null : new WorkspaceInfo(id, rows[0][1]!, rows[0][2]!, long.Parse(rows[0][3]!, CultureInfo.InvariantCulture));
    }

    private ProjectInfo? LoadProject(ProjectId id)
    {
        var rows = Db.Query("SELECT id, workspace_id, parent_project_id, name, revision, archived_at FROM projects WHERE id = ?", LeafIds.Format(id));
        return rows.Count == 0 ? null : ToProject(rows[0]);
    }

    private List<ProjectInfo> LoadProjects(WorkspaceId workspace) =>
        Db.Query("SELECT id, workspace_id, parent_project_id, name, revision, archived_at FROM projects WHERE workspace_id = ?",
            LeafIds.Format(workspace)).Select(ToProject).ToList();

    private static ProjectInfo ToProject(string?[] r)
    {
        LeafIds.TryParse<ProjectId>(r[0], out var id);
        LeafIds.TryParse<WorkspaceId>(r[1], out var ws);
        ProjectId? parent = LeafIds.TryParse<ProjectId>(r[2], out var p) ? p : null;
        return new ProjectInfo(id, ws, parent, r[3]!, long.Parse(r[4]!, CultureInfo.InvariantCulture), r[5] is not null);
    }

    private List<GrantInfo> LoadGrants(string where, params object?[] args) =>
        Db.Query($"SELECT id, project_id, actor_type, actor_id, actions, expires_at, revoked_at FROM project_grants WHERE {where} ORDER BY created_at, id", args)
            .Select(r =>
            {
                LeafIds.TryParse<GrantId>(r[0], out var id);
                TryProject(r[1], out var project);
                return new GrantInfo(id, project, ParseType(r[2]!), r[3]!, r[4] == "edit" ? GrantAccess.Edit : GrantAccess.Read,
                    ParseStamp(r[5]!), r[6] is not null);
            }).ToList();

    private List<ReferenceInfo> LoadReferences(string where, params object?[] args) =>
        Db.Query($"SELECT id, from_project_id, to_project_id, expires_at, revoked_at FROM cross_project_refs WHERE {where} ORDER BY created_at, id", args)
            .Select(r =>
            {
                LeafIds.TryParse<ReferenceId>(r[0], out var id);
                TryProject(r[1], out var from);
                TryProject(r[2], out var to);
                return new ReferenceInfo(id, from, to, ParseStamp(r[3]!), r[4] is not null);
            }).ToList();

    /// <summary>S6.83w (Q3 A): only linked folders. One from another computer that is not linked yet is never a folder here.</summary>
    private List<RootInfo> LoadRoots(string where, params object?[] args) =>
        Db.Query($"SELECT id, project_id, path, access FROM project_roots WHERE {LinkedOnly}({where}) ORDER BY registered_at, id", args)
            .Select(r =>
            {
                LeafIds.TryParse<RootId>(r[0], out var id);
                TryProject(r[1], out var project);
                return new RootInfo(id, project, r[2]!, r[3] == "read" ? RootAccess.Read : RootAccess.ReadWrite);
            }).ToList();

    private static bool TryProject(string? text, out ProjectId id) => LeafIds.TryParse(text, out id);

    // ------------------------------------------------------------------ for Leaf.Artifacts (S6.3 Z2 A)
    // The source and artifact tables are in the same database; Leaf.Artifacts uses this connection so that its access
    // check and its change are in one transaction. Internal: only Leaf.Artifacts (InternalsVisibleTo) sees these.

    internal Sqlite Connection => Db;

    internal TimeProvider Clock => _clock;

    internal Result<ProjectInfo> Require(ActorContext actor, ProjectId project, Permission need, WhenArchived archived = WhenArchived.Refuse) =>
        Need(actor, project, need, archived);

    /// <summary>PROJECT_ARCHIVED when the project or one above it is archived, else null. For commands that a run's or a
    /// handoff's owner may give without Edit; the caller has checked that the actor can see the project.</summary>
    internal Failure? ArchivedFailure(ProjectId project) =>
        LoadProject(project) is { } row && IsArchived(row) ? new Failure(LeafErrors.ProjectArchived, "project") : null;

    internal Result<T> Reading<T>(Func<Result<T>> body) => Guard(body);

    internal Result<T> Writing<T>(Func<Result<T>> body) => Write(body);

    private int _together;          // the thread whose writes are one transaction now; 0: none

    private sealed class NotTogether<T>(Result<T> result) : Exception
    {
        public Result<T> Result { get; } = result;
    }

    /// <summary>S6.35 (Leaf.Bridge): the writes the body makes with this registry and its stores, on this thread, are one
    /// transaction: all of them when the body succeeds, none when it fails or throws.</summary>
    internal Result<T> Together<T>(Func<Result<T>> body)
    {
        try
        {
            return Guard(() => Db.Transaction(() =>
            {
                _together = Environment.CurrentManagedThreadId;
                try
                {
                    var done = body();
                    return done.Ok ? done : throw new NotTogether<T>(done);
                }
                finally { _together = 0; }
            }));
        }
        catch (NotTogether<T> e) { return e.Result; }
    }

    /// <summary>The actor owns every workspace in this registry (and there is at least one): store-wide repair.</summary>
    internal bool OwnsEveryWorkspace(ActorContext actor) =>
        actor.Type == ActorType.User && BadActor(actor) is null
        && Db.Query("SELECT owner_id FROM workspaces").Select(r => r[0]) is var owners
        && owners.Any() && owners.All(o => o == actor.ActorId);

    internal string NowStamp() => Now();

    internal static string StampOf(DateTimeOffset t) => Stamp(t);

    internal static DateTimeOffset ParseStampOf(string text) => ParseStamp(text);

    // ------------------------------------------------------------------ small helpers

    private Sqlite Db => _db ?? throw new ObjectDisposedException(nameof(ProjectRegistry));

    /// <summary>Runs a read; a database failure is DB_ERROR, a closed registry too.</summary>
    private Result<T> Guard<T>(Func<Result<T>> body)
    {
        if (_db is null) return Result<T>.Fail(LeafErrors.DbError, "closed");
        try { return body(); }
        catch (SqliteError e) { return Result<T>.Fail(LeafErrors.DbError, e.Message); }
    }

    /// <summary>Runs a write in one BEGIN IMMEDIATE transaction: the checks and the change see the same data.</summary>
    private Result<T> Write<T>(Func<Result<T>> body) =>
        Guard(() => _together == Environment.CurrentManagedThreadId ? Db.Inner(body) : Db.Transaction(body));

    private string Now() => Stamp(_clock.GetUtcNow());

    private static string Stamp(DateTimeOffset t) => t.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseStamp(string text) =>
        DateTimeOffset.ParseExact(text, "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    private static Failure? BadActor(ActorContext? actor) =>
        actor is null || !ActorContext.IsActorId(actor.ActorId) || !Enum.IsDefined(actor.Type) ? new Failure(LeafErrors.ActorInvalid, "actor") : null;

    /// <summary>NAME_INVALID: empty, only spaces, spaces at either end, longer than <see cref="MaxName"/>, or a
    /// control character.</summary>
    internal static Failure? BadName(string? name) =>
        string.IsNullOrWhiteSpace(name) || name.Length > MaxName || name != name.Trim() || name.Any(char.IsControl)
            ? new Failure(LeafErrors.NameInvalid, "name") : null;

    private static string RoleText(MemberRole role) => role switch { MemberRole.Owner => "owner", MemberRole.Editor => "editor", _ => "viewer" };

    private static MemberRole ParseRole(string text) => text switch { "owner" => MemberRole.Owner, "editor" => MemberRole.Editor, _ => MemberRole.Viewer };

    private static string TypeText(ActorType type) => type switch { ActorType.Agent => "agent", ActorType.ServiceWorker => "service_worker", _ => "guest" };

    private static ActorType ParseType(string text) => text switch { "agent" => ActorType.Agent, "service_worker" => ActorType.ServiceWorker, _ => ActorType.Guest };
}
