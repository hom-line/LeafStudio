using Leaf.Contracts;

namespace Leaf.Registry;

/// <summary>A project folder's ID (S6.2). Kept here, not in Leaf.Contracts: only the registry uses it.</summary>
public readonly record struct RootId(Guid Value) : ILeafId<RootId>
{
    public static string Kind => "project_root";
    public static RootId FromGuid(Guid value) => new(value);
    public override string ToString() => Value.ToString("D");
}

/// <summary>A grant's ID (S6.2): access given to an agent, a service worker or a guest.</summary>
public readonly record struct GrantId(Guid Value) : ILeafId<GrantId>
{
    public static string Kind => "project_grant";
    public static GrantId FromGuid(Guid value) => new(value);
    public override string ToString() => Value.ToString("D");
}

/// <summary>A cross-project reference's ID (S6.2 Y6 A).</summary>
public readonly record struct ReferenceId(Guid Value) : ILeafId<ReferenceId>
{
    public static string Kind => "project_reference";
    public static ReferenceId FromGuid(Guid value) => new(value);
    public override string ToString() => Value.ToString("D");
}

/// <summary>S6.2 Y5 A (ADR-0006): a member's role on a project and its subprojects. Only people (actor type user)
/// are members; agents, service workers and guests get a <see cref="GrantAccess"/> with an expiry instead.</summary>
public enum MemberRole { Viewer, Editor, Owner }

/// <summary>What a grant allows on a project and its subprojects. A guest can only have <see cref="Read"/>.</summary>
public enum GrantAccess { Read, Edit }

/// <summary>A project folder's access, as registered (the registry itself never reads or writes in it).</summary>
public enum RootAccess { Read, ReadWrite }

/// <summary>What an actor may do on one project. <see cref="Manage"/> is members, grants, references, moving and
/// archiving; <see cref="Edit"/> is renaming, subprojects and folders; <see cref="Read"/> is seeing it.</summary>
public enum Permission { Read, Edit, Manage }

public sealed record WorkspaceInfo(WorkspaceId Id, string OwnerId, string Name, long Revision);

/// <summary>A project as one actor sees it. <see cref="ParentId"/> is null when the project is at the top of the
/// workspace, or when the actor cannot see its parent (the parent's existence is not shown).</summary>
public sealed record ProjectInfo(ProjectId Id, WorkspaceId WorkspaceId, ProjectId? ParentId, string Name, long Revision,
    bool Archived);

/// <summary>Counts of what the actor can see under one project (spec 4.2: notes and tasks are not connected yet).</summary>
public sealed record ProjectOverview(ProjectInfo Project, int VisibleSubprojects, int Roots);

public sealed record MemberInfo(string ActorId, MemberRole Role);

public sealed record GrantInfo(GrantId Id, ProjectId ProjectId, ActorType ActorType, string ActorId, GrantAccess Access,
    DateTimeOffset ExpiresAt, bool Revoked);

public sealed record ReferenceInfo(ReferenceId Id, ProjectId From, ProjectId To, DateTimeOffset ExpiresAt, bool Revoked);

public sealed record RootInfo(RootId Id, ProjectId ProjectId, string Path, RootAccess Access);

/// <summary>S6.10 (X9 A): one row of the file operation record. <see cref="Action"/> is mkdir, rename, copy, move or
/// root_access; <see cref="Result"/> is "ok", "skipped" or an error code.</summary>
public sealed record FileOperationInfo(Guid Id, ProjectId ProjectId, string ActorId, string Action, RootId RootId, string Path,
    RootId? TargetRootId, string? TargetPath, string? Sha256, string? Detail, string Result, DateTimeOffset At);
