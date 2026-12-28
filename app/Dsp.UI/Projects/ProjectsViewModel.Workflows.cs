extern alias leafcore;

using System.Globalization;
using leafcore::Leaf.Agents;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Registry;
using leafcore::Leaf.Tools;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>A choice of 交出 or 接手: an actor (null = anyone in the project who may) or a role (null = none).</summary>
public sealed record FlowChoice(string? Actor, Guid? Profile, string Text);

/// <summary>What the 工作流程 tab is asking before it acts (S6.12 G4, G6, G7 A).</summary>
public enum FlowAsk
{
    None,
    /// <summary>交出: the packet's summary, then 確定 makes it.</summary>
    Handoff,
    CancelRun,
    /// <summary>從這個節點重新開始: lists the nodes that go along.</summary>
    Restart,
    DisableRole,
}

/// <summary>S6.12 (G1-G7 A, ADR-0031): the 工作流程 tab. The page shows what the orchestrator says and asks it for
/// every command; it never decides who may hand over, take over, restart or advance. Every call runs on a pool thread.</summary>
public sealed partial class ProjectsViewModel
{
    public const int FlowsTab = 3;

    /// <summary>The run open in the tab, its nodes and handoffs (null = none chosen).</summary>
    public RunDetail? Flow { get; private set; }
    /// <summary>The open run's tasks and tool calls, oldest first.</summary>
    public IReadOnlyList<TraceStep> FlowTrace { get; private set; } = [];
    /// <summary>The node whose 誰做了什麼 is shown (null = none).</summary>
    public string? FlowNode { get; private set; }
    /// <summary>The handoff chosen in the tab (null = none).</summary>
    public HandoffInfo? FlowHandoff { get; private set; }
    public IReadOnlyList<ProfileInfo> Roles { get; private set; } = [];
    public IReadOnlyList<ToolManifest> ToolCatalog { get; private set; } = [];
    /// <summary>交出 to: anyone who may, or someone who already has a grant in the project (G8 A: no grant is made here).</summary>
    public IReadOnlyList<FlowChoice> HandoffTargets { get; private set; } = [];

    public FlowAsk Asking { get; private set; }
    /// <summary>What 交出 would make (while <see cref="Asking"/> is Handoff).</summary>
    public HandoffPreview? PendingHandoff { get; private set; }
    public string? PendingTo { get; private set; }
    /// <summary>The nodes a restart takes along (while asking).</summary>
    public IReadOnlyList<string> RestartNodes { get; private set; } = [];
    public string? RestartFrom { get; private set; }
    public ProfileInfo? PendingRole { get; private set; }
    /// <summary>The handoff just made: its packet is shown (copyable) with its SHA-256.</summary>
    public HandoffInfo? MadeHandoff { get; private set; }
    /// <summary>接手…: the handoff waiting for a role choice (null = not asking).</summary>
    public HandoffInfo? Accepting { get; private set; }
    /// <summary>新增角色: the panel is open.</summary>
    public bool MakingRole { get; private set; }

    public bool IsLocalOwner => Flow?.Run.Owner == WorkspaceService.LocalUser.ActorId;
    public bool HasOpenHandoff => Flow?.Handoffs.Any(h => h.State == "open") ?? false;
    public bool RunEnded => Flow?.Run.State is "cancelled" or "completed";
    /// <summary>繼續: only the owner, and not while a handoff is open (G6 A; the orchestrator checks again).</summary>
    public bool CanAdvance => !ProjectArchived && Flow is not null && IsLocalOwner && !HasOpenHandoff && !RunEnded;

    /// <summary>The roles 接手 may use: none (a person may work without one), or an enabled role.</summary>
    public IReadOnlyList<FlowChoice> AcceptRoles =>
        [new FlowChoice(null, null, _t("projects.flow.role.none")), .. Roles.Where(r => !r.Disabled).Select(r => new FlowChoice(null, r.Id, r.Name))];

    // ------------------------------------------------------------------ opening

    /// <summary>The 工作流程 tab was shown, or the project changed: the roles, tools and grants are read again.</summary>
    private async Task LoadFlows()
    {
        if (_service is not { } s || Project is not { } p)
        {
            Flow = null;
            FlowTrace = [];
            Roles = [];
            HandoffTargets = [];
            return;
        }
        var id = p.Id;
        Roles = await Call(() => s.Workflows.Profiles(id), quiet: true) ?? [];
        ChangeBusy(+1);
        try { ToolCatalog = await Task.Run(() => s.Workflows.Tools()); }
        finally { ChangeBusy(-1); }
        var grants = await Call(() => s.Grants(id), quiet: true) ?? [];
        var now = DateTimeOffset.UtcNow;
        HandoffTargets = [new FlowChoice(null, null, _t("projects.handoff.anyone")),
            .. grants.Where(g => !g.Revoked && g.ExpiresAt > now && g.ActorId != WorkspaceService.LocalUser.ActorId)
                .Select(g => g.ActorId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(a => new FlowChoice(a, null, a))];
        if (Flow is { } open) await LoadRun(open.Run.Id);
    }

    private async Task LoadRun(RunId run, bool quiet = false)
    {
        if (_service is not { } s) return;
        var detail = await Call(() => s.Workflows.Detail(run), quiet);
        if (detail is null)
        {
            Flow = null;
            FlowTrace = [];
            return;
        }
        Flow = detail;
        FlowTrace = await Call(() => s.Workflows.Trace(run), quiet) ?? [];
        if (FlowNode is { } n && detail.Nodes.All(x => x.Id != n)) FlowNode = null;
        if (FlowHandoff is { } h) FlowHandoff = detail.Handoffs.FirstOrDefault(x => x.Id == h.Id);
        await LoadExtract(quiet);
    }

    /// <summary>A run of the right column, or of the tab's list: shown in the 工作流程 tab (G2 A).</summary>
    public Task OpenRun(RunInfo? run) => Working(() => OpenRunNow(run));

    private async Task OpenRunNow(RunInfo? run)
    {
        if (run is null) return;
        bool same = Flow?.Run.Id == run.Id;
        if (!same)
        {
            FlowNode = null;
            FlowHandoff = null;
            ClearAsk();
        }
        if (Tab != FlowsTab)
        {
            Tab = FlowsTab;
            await LoadFlows();
        }
        await LoadRun(run.Id);
        Notify();
    }

    /// <summary>A handoff of the right column: its run opens in the tab, with the handoff chosen.</summary>
    public Task OpenHandoff(HandoffInfo? handoff) => Working(() => OpenHandoffNow(handoff));

    private async Task OpenHandoffNow(HandoffInfo? handoff)
    {
        if (handoff is null || Work?.Runs.FirstOrDefault(r => r.Id == handoff.Run) is not { } run) return;
        await OpenRunNow(run);
        FlowHandoff = Flow?.Handoffs.FirstOrDefault(h => h.Id == handoff.Id);
        Notify();
    }

    public void SelectNode(string? node)
    {
        if (FlowNode == node) return;
        FlowNode = node;
        Notify();
    }

    public void SelectFlowHandoff(HandoffInfo? handoff)
    {
        if (FlowHandoff?.Id == handoff?.Id) return;
        FlowHandoff = handoff;
        Notify();
    }

    /// <summary>The steps of <see cref="FlowNode"/>: its tasks (replaced ones too) and their calls.</summary>
    public IReadOnlyList<TraceStep> NodeTrace => FlowNode is { } n ? FlowTrace.Where(t => t.NodeId == n).ToList() : [];

    // ------------------------------------------------------------------ 交出 and 接手 (G4, G5 A)

    /// <summary>交出…: first what the packet would hold (nothing is written).</summary>
    public Task AskHandoff(FlowChoice? to) => Working(() => AskHandoffNow(to));

    private async Task AskHandoffNow(FlowChoice? to)
    {
        if (_service is not { } s || Flow is not { } f) return;
        string? actor = to?.Actor;
        var preview = await Call(() => s.Workflows.PreviewHandoff(f.Run.Id, actor));
        if (preview is null)
        {
            Notify();
            return;
        }
        ClearAsk();
        PendingHandoff = preview;
        PendingTo = actor;
        Asking = FlowAsk.Handoff;
        Notify();
    }

    public Task Confirm(bool yes) => Working(() => ConfirmNow(yes));

    private async Task ConfirmNow(bool yes)
    {
        var ask = Asking;
        var run = Flow?.Run.Id;
        string? to = PendingTo, from = RestartFrom;
        var role = PendingRole;
        ClearAsk();
        if (!yes || run is null || _service is null)
        {
            Notify();
            return;
        }
        switch (ask)
        {
            case FlowAsk.Handoff:
                var made = await FlowAct(s => s.Workflows.Handoff(run.Value, to), "projects.flow.done.handoff");
                if (made is not null)
                {
                    MadeHandoff = made;
                    FlowHandoff = Flow?.Handoffs.FirstOrDefault(h => h.Id == made.Id);
                }
                break;
            case FlowAsk.CancelRun:
                await FlowAct(s => s.Workflows.CancelRun(run.Value), "projects.flow.done.cancel");
                Decided?.Invoke();
                break;
            case FlowAsk.Restart when from is not null:
                await FlowAct(s => s.Workflows.Restart(run.Value, from), "projects.flow.done.restart");
                break;
            case FlowAsk.DisableRole when role is not null:
                await FlowAct(s => s.Workflows.DisableProfile(role.Id), "projects.flow.done.disable");
                break;
        }
        Notify();
    }

    public void ClosePacket()
    {
        MadeHandoff = null;
        Notify();
    }

    /// <summary>The packet's JSON to the clipboard (G4 A: copyable).</summary>
    public Task CopyPacket() => Working(() => CopyPacketNow());

    private async Task CopyPacketNow()
    {
        if (MadeHandoff is not { } h || CopyText is not { } copy) return;
        await copy(h.PacketJson);
        SetMessage(_t("projects.flow.done.copied"));
        Notify();
    }

    /// <summary>接手…: asks which role to take it over with.</summary>
    public void AskAccept(HandoffInfo? handoff)
    {
        if (handoff is null) return;
        ClearAsk();
        Accepting = handoff;
        Notify();
    }

    /// <summary>接手 under <paramref name="role"/>'s profile (null = none): the orchestrator checks everything again; a
    /// refusal is said with its reason (G5 A).</summary>
    public Task Accept(FlowChoice? role) => Working(() => AcceptNow(role));

    private async Task AcceptNow(FlowChoice? role)
    {
        if (Accepting is not { } h)
        {
            Notify();
            return;
        }
        Accepting = null;
        var profile = role?.Profile;
        await FlowAct(s => s.Workflows.Accept(h.Id, profile), "projects.flow.done.accept");
        Notify();
    }

    public void CancelAccept()
    {
        Accepting = null;
        Notify();
    }

    public Task CancelFlowHandoff(HandoffInfo? handoff) => Working(() => CancelFlowHandoffNow(handoff));

    private async Task CancelFlowHandoffNow(HandoffInfo? handoff)
    {
        if (handoff is null) return;
        await FlowAct(s => s.Workflows.CancelHandoff(handoff.Id), "projects.done.handoff");
        Notify();
    }

    // ------------------------------------------------------------------ the run's commands (G6 A)

    public void AskCancelRun()
    {
        if (Flow is null) return;
        ClearAsk();
        Asking = FlowAsk.CancelRun;
        Notify();
    }

    /// <summary>從這個節點重新開始: lists the nodes that go along before asking.</summary>
    public Task AskRestart() => Working(() => AskRestartNow());

    private async Task AskRestartNow()
    {
        if (_service is not { } s || Flow is not { } f) return;
        if (FlowNode is not { } node)
        {
            await Say("projects.flow.need.node");
            return;
        }
        var set = await Call(() => s.Workflows.RestartSet(f.Run.Id, node));
        if (set is null)
        {
            Notify();
            return;
        }
        ClearAsk();
        RestartFrom = node;
        RestartNodes = set;
        Asking = FlowAsk.Restart;
        Notify();
    }

    /// <summary>繼續: the owner submits what can run now.</summary>
    public Task Advance() => Working(() => AdvanceNow());

    private async Task AdvanceNow()
    {
        if (Flow is not { } f) return;
        await FlowAct(s => s.Workflows.Advance(f.Run.Id), "projects.flow.done.advance");
        Notify();
    }

    // ------------------------------------------------------------------ roles (G7 A)

    public void StartRole()
    {
        ClearAsk();
        MakingRole = true;
        Notify();
    }

    public void CancelRole()
    {
        MakingRole = false;
        Notify();
    }

    public Task CreateRole(string name, string summary, IReadOnlyList<string> tools) => Working(() => CreateRoleNow(name, summary, tools));

    private async Task CreateRoleNow(string name, string summary, IReadOnlyList<string> tools)
    {
        if (Project is not { } p) return;
        var made = await FlowAct(s => s.Workflows.CreateProfile(p.Id, name.Trim(), summary.Trim(), tools), "projects.flow.done.role");
        if (made is not null) MakingRole = false;
        Notify();
    }

    public void AskDisableRole(ProfileInfo? role)
    {
        if (role is null || role.Disabled) return;
        ClearAsk();
        PendingRole = role;
        Asking = FlowAsk.DisableRole;
        Notify();
    }

    // ------------------------------------------------------------------ texts

    /// <summary>Why a handoff could not be taken over, from the orchestrator's reason (G5 A), in the page's words.</summary>
    public string BlockedText(string? reason)
    {
        if (string.IsNullOrEmpty(reason)) return "";
        string Key(string k, params object[] args)
        {
            string text = _t("projects.flow.why." + k);
            return args.Length == 0 ? text : string.Format(CultureInfo.InvariantCulture, text, args);
        }
        if (reason == "not_addressed") return Key("not_addressed");
        if (reason == "lease_held") return Key("lease_held");
        if (reason == "stale:checkpoint") return Key("checkpoint");
        if (reason.StartsWith("stale:artifact:", StringComparison.Ordinal)) return Key("stale_artifact", reason["stale:artifact:".Length..]);
        if (reason.StartsWith("stale:node:", StringComparison.Ordinal)) return Key("stale_node", reason["stale:node:".Length..]);
        if (reason.StartsWith("waiting_permission:tool:", StringComparison.Ordinal)) return Key("role_tool", reason["waiting_permission:tool:".Length..]);
        return reason switch
        {
            "waiting_permission:project" => Key("permission"),
            "waiting_permission:guest" => Key("guest"),
            "waiting_permission:artifact" => Key("artifact"),
            "waiting_permission:profile" or "waiting_permission:profile_disabled" or "waiting_permission:profile_required" => Key("role"),
            _ => string.Format(CultureInfo.InvariantCulture, _t("projects.flow.why.other"), reason),
        };
    }

    /// <summary>A failure of a 工作流程 command: the error's sentence, and the reason when the orchestrator gave one.</summary>
    public string FlowError(Failure f)
    {
        string text = ErrorText(f);
        if (f.Error == LeafErrors.HandoffBlocked && f.Detail.Length > 0) return text + " " + BlockedText(f.Detail);
        if (f.Error == LeafErrors.WorkflowState && f.Detail == "not_owner") return text + " " + _t("projects.flow.why.not_owner");
        return text;
    }

    // ------------------------------------------------------------------ plumbing

    /// <summary>A whole 工作流程 action counts as busy until the page has been told (tests wait for it).</summary>
    private async Task Working(Func<Task> work)
    {
        ChangeBusy(+1);
        try { await work(); }
        finally { ChangeBusy(-1); }
        Notify();
    }

    private void ClearAsk()
    {
        Asking = FlowAsk.None;
        PendingHandoff = null;
        PendingTo = null;
        RestartNodes = [];
        RestartFrom = null;
        PendingRole = null;
        Accepting = null;
        MakingRole = false;
    }

    /// <summary>A 工作流程 command on a pool thread: says how it went (with the reason when refused), then reads the
    /// run, the roles and the right column again.</summary>
    private async Task<T?> FlowAct<T>(Func<WorkspaceService, Result<T>> command, string doneKey) where T : class
    {
        if (_service is not { } s) return null;
        ChangeBusy(+1);
        Result<T> r;
        try { r = await Task.Run(() => command(s)); }
        finally { ChangeBusy(-1); }
        SetMessage(r.Ok ? _t(doneKey) : FlowError(r.Failure!));
        if (Project is { } p)
        {
            var id = p.Id;
            Work = await Call(() => s.Work(id), quiet: true) ?? Work;
        }
        await LoadFlows();
        return r.Ok ? r.Value : null;
    }
}
