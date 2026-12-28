using Leaf.Agents;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Tools;

namespace Leaf.Workspace;

/// <summary>Whether the local worker works in a project, and with which tools (B3 A).</summary>
public sealed record WorkerSetting(bool Enabled, DateTimeOffset? Until, IReadOnlyList<string> Tools);

/// <summary>S6.13 (B3 A, ADR-0032): the 專案 page's switch 讓本機工作程式在這個專案工作. On: the local person gives the
/// service worker <see cref="Identity"/> Edit on the project for one year and a role <see cref="RoleName"/> listing
/// the tools it may use (every registered tool: none of them may run a shell or send). Off: every grant it has on the
/// project is revoked and every such role disabled. The worker itself is started by the program, never here (WS12):
/// this only writes the grant and the role, through the registry and the orchestrator, under the service's lock.</summary>
public sealed class WorkerSwitch
{
    /// <summary>The local worker's fixed identity (the same as Leaf.Worker's LocalWorker.Identity).</summary>
    public static readonly ActorContext Identity = new("local-worker", ActorType.ServiceWorker);

    /// <summary>The role's name (the same as Leaf.Worker's LocalWorker.RoleName).</summary>
    public const string RoleName = "local-worker";

    /// <summary>B3 A: how long a grant given by the switch lasts.</summary>
    public static readonly TimeSpan GrantLength = TimeSpan.FromDays(365);

    private readonly WorkspaceService _s;

    internal WorkerSwitch(WorkspaceService service) => _s = service;

    private static ActorContext Me => WorkspaceService.LocalUser;

    /// <summary>On only when the worker has a live Edit grant on the project and an enabled role.</summary>
    public Result<WorkerSetting> Get(ProjectId project) => _s.Locked(() => Read(project));

    /// <summary>True when <see cref="Get"/> says on (the page's switch).</summary>
    public bool IsEnabled(ProjectId project) => Get(project) is { Ok: true, Value.Enabled: true };

    /// <summary>The tools the role will list: every tool the bus knows.</summary>
    public IReadOnlyList<string> Tools() => _s.Locked(() => Result<IReadOnlyList<string>>.Success([.. _s.Bus.Tools.Select(m => m.ToolId)])).Value;

    /// <summary>Turns it on: a new grant unless a live one is there, a new role unless an enabled one is there.</summary>
    public Result<WorkerSetting> Enable(ProjectId project) => _s.Locked(() =>
    {
        var now = Read(project);
        if (!now.Ok) return now;
        if (!LiveGrants(project, out var grants, out var failure)) return Result<WorkerSetting>.Fail(failure!);
        if (grants.Count == 0)
        {
            var g = _s.Reg.Grant(Me, project, Identity, GrantAccess.Edit, _s.Reg.Clock.GetUtcNow() + GrantLength);
            if (!g.Ok) return Result<WorkerSetting>.Fail(g.Failure!);
        }
        var roles = Roles(project);
        if (!roles.Ok) return Result<WorkerSetting>.Fail(roles.Failure!);
        if (roles.Value.Count == 0)
        {
            var tools = _s.Bus.Tools.Select(m => m.ToolId).ToList();
            var made = NewRole(project, tools);
            if (!made.Ok) return Result<WorkerSetting>.Fail(made.Failure!);
        }
        return Read(project);
    });

    /// <summary>S6.14: while on, the role lists every tool the bus knows now (a tool added later, such as leaf.ocr, was
    /// not in a role made before it): when one is missing, a new role with them all is made and the older ones are
    /// disabled (the worker takes the newest). Off: nothing changes.</summary>
    public Result<WorkerSetting> Refresh(ProjectId project) => _s.Locked(() =>
    {
        var now = Read(project);
        if (!now.Ok || !now.Value.Enabled) return now;
        var tools = _s.Bus.Tools.Select(m => m.ToolId).ToList();
        if (tools.All(now.Value.Tools.Contains)) return now;
        var roles = Roles(project);
        if (!roles.Ok) return Result<WorkerSetting>.Fail(roles.Failure!);
        // an enabled role's name is unique: the old ones are disabled first
        foreach (var r in roles.Value)
        {
            var off = _s.Orch.DisableProfile(Me, r.Id);
            if (!off.Ok) return Result<WorkerSetting>.Fail(off.Failure!);
        }
        var made = NewRole(project, tools);
        if (!made.Ok) return Result<WorkerSetting>.Fail(made.Failure!);
        return Read(project);
    });

    /// <summary>Turns it off: revokes every live grant of the worker on the project and disables every enabled role.</summary>
    public Result<WorkerSetting> Disable(ProjectId project) => _s.Locked(() =>
    {
        if (!LiveGrants(project, out var grants, out var failure)) return Result<WorkerSetting>.Fail(failure!);
        foreach (var g in grants)
        {
            var revoked = _s.Reg.Revoke(Me, g.Id);
            if (!revoked.Ok) return Result<WorkerSetting>.Fail(revoked.Failure!);
        }
        var roles = Roles(project);
        if (!roles.Ok) return Result<WorkerSetting>.Fail(roles.Failure!);
        foreach (var r in roles.Value)
        {
            var off = _s.Orch.DisableProfile(Me, r.Id);
            if (!off.Ok) return Result<WorkerSetting>.Fail(off.Failure!);
        }
        return Read(project);
    });

    private Result<WorkerSetting> Read(ProjectId project)
    {
        if (!LiveGrants(project, out var grants, out var failure)) return Result<WorkerSetting>.Fail(failure!);
        var roles = Roles(project);
        if (!roles.Ok) return Result<WorkerSetting>.Fail(roles.Failure!);
        var role = roles.Value.OrderByDescending(r => r.CreatedAt).FirstOrDefault();
        bool on = grants.Count > 0 && role is not null;
        return Result<WorkerSetting>.Success(new WorkerSetting(on, on ? grants.Max(g => g.ExpiresAt) : null, role?.Tools ?? []));
    }

    private bool LiveGrants(ProjectId project, out List<GrantInfo> grants, out Failure? failure)
    {
        grants = [];
        failure = null;
        var list = _s.Reg.ListGrants(Me, project);
        if (!list.Ok)
        {
            failure = list.Failure;
            return false;
        }
        var now = _s.Reg.Clock.GetUtcNow();
        grants = [.. list.Value.Where(g => g.ActorId == Identity.ActorId && g.ActorType == ActorType.ServiceWorker && g.Access == GrantAccess.Edit
            && !g.Revoked && g.ExpiresAt > now)];
        return true;
    }

    /// <summary><see cref="RoleName"/> or <see cref="RoleName"/>-N (S6.14: a role's name stays taken after it is disabled,
    /// so turning the switch on again, or refreshing the tools, makes local-worker-2, -3...).</summary>
    public static bool IsRoleName(string? name) =>
        name == RoleName || (name is not null && name.Length > RoleName.Length + 1 && name.StartsWith(RoleName + "-", StringComparison.Ordinal)
                             && name[(RoleName.Length + 1)..].All(char.IsAsciiDigit));

    /// <summary>A new role with <paramref name="tools"/>, under the first of local-worker, local-worker-2... not taken.</summary>
    private Result<ProfileInfo> NewRole(ProjectId project, IReadOnlyList<string> tools)
    {
        var all = _s.Orch.ListProfiles(Me, project);
        if (!all.Ok) return Result<ProfileInfo>.Fail(all.Failure!);
        var taken = all.Value.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        string name = RoleName;
        for (int n = 2; taken.Contains(name); n++) name = RoleName + "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return _s.Orch.CreateProfile(Me, project, name, "本機工作程式 local worker", tools);
    }

    private Result<List<ProfileInfo>> Roles(ProjectId project)
    {
        var list = _s.Orch.ListProfiles(Me, project);
        return list.Ok ? Result<List<ProfileInfo>>.Success([.. list.Value.Where(p => IsRoleName(p.Name) && !p.Disabled)])
            : Result<List<ProfileInfo>>.Fail(list.Failure!);
    }
}
