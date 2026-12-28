using Leaf.Contracts;

namespace Leaf.Registry;

/// <summary>S6.83w: a project folder that came from another computer and has no folder on this one yet (Q3, P3 A).</summary>
public sealed record UnlinkedRootInfo(RootId Id, ProjectId ProjectId, string Name, RootAccess Access);

/// <summary>S6.83w: a workspace as the project sync sends it (only its name and times).</summary>
internal sealed record SyncWorkspaceRow(WorkspaceId Id, string Name, string CreatedAt, string? UpdatedAt);

/// <summary>S6.83w: a project as the project sync sends it.</summary>
internal sealed record SyncProjectRow(ProjectId Id, WorkspaceId WorkspaceId, ProjectId? ParentId, string Name, string? ArchivedAt,
    string CreatedAt, string? UpdatedAt);

/// <summary>S6.83w: a project folder as the project sync sends it: its ID, its folder's name and its access, never its path.</summary>
internal sealed record SyncRootRow(RootId Id, ProjectId ProjectId, string Name, RootAccess Access);

public sealed partial class ProjectRegistry
{
    /// <summary>S6.83w: a folder's name as another computer shows it: the last part of its path.</summary>
    public static string FolderName(string path)
    {
        string trimmed = (path ?? "").TrimEnd('\\', '/');
        string name = Path.GetFileName(trimmed);
        return name.Length > 0 ? name : trimmed;
    }

    private const string UnlinkedPrefix = "unlinked:";

    /// <summary>S6.83w (P3 A): Read. The project's folders from another computer that have no folder here yet.</summary>
    public Result<IReadOnlyList<UnlinkedRootInfo>> ListUnlinkedRoots(ActorContext actor, ProjectId project) => Guard(() =>
    {
        var need = Need(actor, project, Permission.Read);
        if (!need.Ok) return Result<IReadOnlyList<UnlinkedRootInfo>>.Fail(need.Failure!);
        return Result<IReadOnlyList<UnlinkedRootInfo>>.Success(UnlinkedRows("project_id = ?", LeafIds.Format(project)));
    });

    /// <summary>S6.83w (P3 A): 連結資料夾…: a person (actor type user) with Edit picks this computer's folder for a folder from another
    /// computer. The folder must pass <see cref="Roots.Check"/> (Y7) like any folder; one the project has already is ROOT_INVALID
    /// "already" (that folder is linked once). The folder keeps its ID, so its files' records stay with it.</summary>
    public Result<RootInfo> LinkRoot(ActorContext actor, RootId root, string path) => Write(() =>
    {
        if (BadActor(actor) is { } bad) return Result<RootInfo>.Fail(bad);
        var found = UnlinkedRows("id = ?", LeafIds.Format(root));
        if (found.Count == 0 || !Need(actor, found[0].ProjectId, Permission.Read).Ok) return Result<RootInfo>.Fail(LeafErrors.RegistryNotFound, "root");
        if (actor.Type != ActorType.User) return Result<RootInfo>.Fail(LeafErrors.RegistryAccessDenied, "only_users");
        var need = Need(actor, found[0].ProjectId, Permission.Edit);
        if (!need.Ok) return Result<RootInfo>.Fail(need.Failure!);
        var check = Roots.Check(path);
        if (!check.Ok) return Result<RootInfo>.Fail(check.Failure!);
        if (LoadRoots("project_id = ? AND path = ?", LeafIds.Format(found[0].ProjectId), check.Value).Count > 0)
            return Result<RootInfo>.Fail(LeafErrors.RootInvalid, "already");
        Db.Execute("UPDATE project_roots SET path = ?, linked = 1, registered_by = ?, registered_at = ? WHERE id = ? AND linked = 0",
            check.Value, actor.ActorId, Now(), LeafIds.Format(root));
        return Result<RootInfo>.Success(new RootInfo(root, found[0].ProjectId, check.Value, found[0].Access));
    });

    private List<UnlinkedRootInfo> UnlinkedRows(string where, params object?[] args) =>
        Db.Query($"SELECT id, project_id, name, access FROM project_roots WHERE linked = 0 AND ({where}) ORDER BY name, id", args)
            .Select(r =>
            {
                LeafIds.TryParse<RootId>(r[0], out var id);
                TryProject(r[1], out var project);
                return new UnlinkedRootInfo(id, project, r[2] ?? "", r[3] == "read" ? RootAccess.Read : RootAccess.ReadWrite);
            }).ToList();

    // ------------------------------------------------------------------ for the project sync (Leaf.Workspace)
    // A person's own workspaces only: the sync runs as the local person (W3 A), who owns what it sends and what it writes.

    private bool SyncActor(ActorContext actor) => BadActor(actor) is null && actor.Type == ActorType.User;

    /// <summary>The workspaces <paramref name="actor"/> owns.</summary>
    internal Result<IReadOnlyList<SyncWorkspaceRow>> SyncWorkspaces(ActorContext actor) => Guard(() =>
    {
        if (!SyncActor(actor)) return Result<IReadOnlyList<SyncWorkspaceRow>>.Fail(LeafErrors.RegistryAccessDenied, "only_users");
        return Result<IReadOnlyList<SyncWorkspaceRow>>.Success(Db.Query(
                "SELECT id, name, created_at, updated_at FROM workspaces WHERE owner_id = ? ORDER BY created_at, id", actor.ActorId)
            .Select(r =>
            {
                LeafIds.TryParse<WorkspaceId>(r[0], out var id);
                return new SyncWorkspaceRow(id, r[1]!, r[2]!, r[3]);
            }).ToList());
    });

    /// <summary>Every project of a workspace <paramref name="actor"/> owns, archived ones too.</summary>
    internal Result<IReadOnlyList<SyncProjectRow>> SyncProjects(ActorContext actor, WorkspaceId workspace) => Guard(() =>
    {
        if (!SyncActor(actor) || LoadWorkspace(workspace) is not { } ws || !IsOwner(actor, ws))
            return Result<IReadOnlyList<SyncProjectRow>>.Fail(LeafErrors.RegistryNotFound, "workspace");
        return Result<IReadOnlyList<SyncProjectRow>>.Success(Db.Query(
                "SELECT id, workspace_id, parent_project_id, name, archived_at, created_at, updated_at FROM projects WHERE workspace_id = ? ORDER BY created_at, id",
                LeafIds.Format(workspace))
            .Select(ToSyncProject).ToList());
    });

    private static SyncProjectRow ToSyncProject(string?[] r)
    {
        LeafIds.TryParse<ProjectId>(r[0], out var id);
        LeafIds.TryParse<WorkspaceId>(r[1], out var ws);
        ProjectId? parent = LeafIds.TryParse<ProjectId>(r[2], out var p) ? p : null;
        return new SyncProjectRow(id, ws, parent, r[3]!, r[4], r[5]!, r[6]);
    }

    /// <summary>The project's folders, linked or not, as names.</summary>
    internal Result<IReadOnlyList<SyncRootRow>> SyncRoots(ActorContext actor, ProjectId project) => Guard(() =>
    {
        if (!SyncActor(actor) || !OwnsProject(actor, project)) return Result<IReadOnlyList<SyncRootRow>>.Fail(LeafErrors.RegistryNotFound, "project");
        return Result<IReadOnlyList<SyncRootRow>>.Success(Db.Query(
                "SELECT id, project_id, path, access, linked, name FROM project_roots WHERE project_id = ? ORDER BY registered_at, id", LeafIds.Format(project))
            .Select(r =>
            {
                LeafIds.TryParse<RootId>(r[0], out var id);
                TryProject(r[1], out var p);
                string name = r[4] == "0" ? r[5] ?? "" : FolderName(r[2]!);
                return new SyncRootRow(id, p, name, r[3] == "read" ? RootAccess.Read : RootAccess.ReadWrite);
            }).ToList());
    });

    private bool OwnsProject(ActorContext actor, ProjectId project) =>
        LoadProject(project) is { } row && LoadWorkspace(row.WorkspaceId) is { } ws && IsOwner(actor, ws);

    /// <summary>Makes the workspace (with the same ID) or takes the newer name. True when something changed.</summary>
    internal Result<bool> ImportWorkspace(ActorContext actor, SyncWorkspaceRow row) => Write(() =>
    {
        if (!SyncActor(actor)) return Result<bool>.Fail(LeafErrors.RegistryAccessDenied, "only_users");
        if (BadName(row.Name) is { } badName) return Result<bool>.Fail(badName);
        var local = LoadWorkspace(row.Id);
        if (local is null)
        {
            Db.Execute("INSERT INTO workspaces (id, owner_id, name, revision, created_at, updated_at) VALUES (?, ?, ?, 0, ?, ?)",
                LeafIds.Format(row.Id), actor.ActorId, row.Name, row.CreatedAt, row.UpdatedAt);
            return Result<bool>.Success(true);
        }
        if (!IsOwner(actor, local)) return Result<bool>.Fail(LeafErrors.RegistryNotFound, "workspace");
        string? mine = Db.Scalar("SELECT updated_at FROM workspaces WHERE id = ?", LeafIds.Format(row.Id));
        if (local.Name == row.Name || !Newer(row.UpdatedAt, mine)) return Result<bool>.Success(false);
        Db.Execute("UPDATE workspaces SET name = ?, revision = revision + 1, updated_at = ? WHERE id = ?", row.Name, row.UpdatedAt, LeafIds.Format(row.Id));
        return Result<bool>.Success(true);
    });

    /// <summary>Makes the project (with the same ID) or takes the other computer's name, parent and archive when its change is
    /// newer (P4, P5 A). A parent that is not here yet, or one that would make a cycle, is left as it is. True when something changed.</summary>
    internal Result<bool> ImportProject(ActorContext actor, SyncProjectRow row) => Write(() =>
    {
        if (!SyncActor(actor)) return Result<bool>.Fail(LeafErrors.RegistryAccessDenied, "only_users");
        if (BadName(row.Name) is { } badName) return Result<bool>.Fail(badName);
        if (LoadWorkspace(row.WorkspaceId) is not { } ws || !IsOwner(actor, ws)) return Result<bool>.Fail(LeafErrors.RegistryNotFound, "workspace");
        string id = LeafIds.Format(row.Id);
        ProjectId? parent = row.ParentId is { } p && LoadProject(p) is { } pr && pr.WorkspaceId == row.WorkspaceId && p != row.Id
                                                 && !Ancestry(pr).Contains(row.Id) ? p : null;
        var rows = Db.Query("SELECT id, workspace_id, parent_project_id, name, archived_at, created_at, updated_at FROM projects WHERE id = ?", id);
        if (rows.Count == 0)
        {
            Db.Execute("INSERT INTO projects (id, workspace_id, parent_project_id, name, revision, archived_at, created_at, updated_at) VALUES (?, ?, ?, ?, 0, ?, ?, ?)",
                id, LeafIds.Format(row.WorkspaceId), parent is { } q ? LeafIds.Format(q) : null, row.Name, row.ArchivedAt, row.CreatedAt, row.UpdatedAt);
            return Result<bool>.Success(true);
        }
        var local = ToSyncProject(rows[0]);
        if (local.WorkspaceId != row.WorkspaceId) return Result<bool>.Fail(LeafErrors.WorkspaceMismatch, "project");
        var wanted = row with { ParentId = parent ?? (row.ParentId is null ? null : local.ParentId) };
        bool same = wanted.ParentId == local.ParentId && wanted.Name == local.Name && wanted.ArchivedAt == local.ArchivedAt;
        // the newer change wins; an equal one still finishes what a missing parent held back before
        if (same || !(Newer(row.UpdatedAt, local.UpdatedAt) || row.UpdatedAt == local.UpdatedAt)) return Result<bool>.Success(false);
        Db.Execute("UPDATE projects SET parent_project_id = ?, name = ?, archived_at = ?, updated_at = ?, revision = revision + 1 WHERE id = ?",
            wanted.ParentId is { } w ? LeafIds.Format(w) : null, wanted.Name, wanted.ArchivedAt, row.UpdatedAt, id);
        return Result<bool>.Success(true);
    });

    /// <summary>A folder from another computer that is not here: kept as not linked, with its folder's name (Q3 A). True when made.</summary>
    internal Result<bool> ImportRoot(ActorContext actor, SyncRootRow row) => Write(() =>
    {
        if (!SyncActor(actor) || !OwnsProject(actor, row.ProjectId)) return Result<bool>.Fail(LeafErrors.RegistryNotFound, "project");
        string id = LeafIds.Format(row.Id);
        if (Db.Scalar("SELECT count(*) FROM project_roots WHERE id = ?", id) != "0") return Result<bool>.Success(false);
        string name = BadName(row.Name) is null ? row.Name : "?";
        Db.Execute("INSERT INTO project_roots (id, project_id, path, access, registered_by, registered_at, linked, name) VALUES (?, ?, ?, ?, ?, ?, 0, ?)",
            id, LeafIds.Format(row.ProjectId), UnlinkedPrefix + id, row.Access == RootAccess.Read ? "read" : "read_write", actor.ActorId, Now(), name);
        return Result<bool>.Success(true);
    });

    /// <summary>True when <paramref name="a"/> is a later stamp than <paramref name="b"/> (null: never changed).</summary>
    internal static bool Newer(string? a, string? b) => string.CompareOrdinal(a ?? "", b ?? "") > 0;
}
