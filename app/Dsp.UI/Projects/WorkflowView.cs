extern alias leafcore;

using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Records;
using leafcore::Leaf.Agents;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>S6.12 (G2-G7 A, ADR-0031): the 專案 page's 工作流程 tab. The project's runs; the open run's owner, nodes
/// (in the plan's order, indented under what they depend on) and 誰做了什麼 for the chosen node; its commands (交出…,
/// 取消 run, 從這個節點重新開始, 繼續); its handoffs (接手…, 取消這個交接); the project's roles. Every question is a panel in
/// the page. What may be done is the orchestrator's answer: the page only greys out what cannot apply.</summary>
public sealed class WorkflowView : UserControl
{
    public static class Names
    {
        public const string View = "ProjectsFlow", Runs = "ProjectsFlowRuns", None = "ProjectsFlowNone", Head = "ProjectsFlowHead", Nodes = "ProjectsFlowNodes",
            Trace = "ProjectsFlowTrace", HandoffTo = "ProjectsFlowHandoffTo", Handoff = "ProjectsFlowHandoff", CancelRun = "ProjectsFlowCancelRun",
            Restart = "ProjectsFlowRestart", Advance = "ProjectsFlowAdvance", AskPanel = "ProjectsFlowAsk", AskText = "ProjectsFlowAskText",
            Yes = "ProjectsFlowYes", No = "ProjectsFlowNo", PacketPanel = "ProjectsFlowPacket", PacketText = "ProjectsFlowPacketText",
            PacketCopy = "ProjectsFlowPacketCopy", PacketClose = "ProjectsFlowPacketClose", Handoffs = "ProjectsFlowHandoffs", Accept = "ProjectsFlowAccept",
            CancelHandoff = "ProjectsFlowCancelHandoff", AcceptPanel = "ProjectsFlowAcceptPanel", AcceptRole = "ProjectsFlowAcceptRole",
            AcceptGo = "ProjectsFlowAcceptGo", AcceptCancel = "ProjectsFlowAcceptCancel", Roles = "ProjectsFlowRoles", NewRole = "ProjectsFlowNewRole",
            DisableRole = "ProjectsFlowDisableRole", RolePanel = "ProjectsFlowRolePanel", RoleName = "ProjectsFlowRoleName",
            RoleSummary = "ProjectsFlowRoleSummary", RoleTools = "ProjectsFlowRoleTools", RoleGo = "ProjectsFlowRoleGo", RoleCancel = "ProjectsFlowRoleCancel";

        /// <summary>The tool check box i of the new role panel.</summary>
        public static string RoleTool(int i) => "ProjectsFlowRoleTool" + i.ToString(CultureInfo.InvariantCulture);
    }

    private readonly ProjectsViewModel _vm;
    private readonly Func<string, string> _t;
    private readonly UiPrefs? _prefs;
    private readonly StatusMemory _runStates, _nodeStates;
    private readonly ListBox _runs, _nodes, _handoffs, _roles;
    private readonly TextBlock _none, _head, _trace, _askText, _packetText;
    private readonly ComboBox _handoffTo, _acceptRole;
    private readonly LeafButton _handoff, _cancelRun, _restart, _advance, _yes, _no, _packetCopy, _packetClose, _accept, _cancelHandoff, _acceptGo,
        _acceptCancel, _newRole, _disableRole, _roleGo, _roleCancel;
    private readonly Control _askPanel, _packetPanel, _acceptPanel, _rolePanel, _runPart;
    private readonly TextBox _roleName, _roleSummary;
    private readonly StackPanel _roleTools;
    private IReadOnlyList<string> _toolsShown = [];
    private bool _updating;

    public WorkflowView(ProjectsViewModel vm, Func<string, string> text, UiPrefs? prefs, bool english)
    {
        _vm = vm;
        _t = text;
        _prefs = prefs;
        Name = Names.View;
        LeafButton Btn(string name, string key, LeafButtonKind kind, Func<Task> action) =>
            RecordsUi.Button(name, T(key), kind, prefs, english, () => _ = action());
        static Task Done(Action a)
        {
            a();
            return Task.CompletedTask;
        }

        _runs = List(Names.Runs, "projects.flow.runs", 130, o => o is RunInfo r ? RunCell(r) : new TextBlock());
        _runStates = new StatusMemory(_runs);
        _runs.SelectionChanged += (_, _) => { if (!_updating && Item(_runs) is RunInfo r) _ = _vm.OpenRun(r); };
        _none = RecordsUi.Label(Names.None, T("projects.flow.none"), LeafMetrics.Small, wrap: true, token: "Muted");
        _head = RecordsUi.Label(Names.Head, "", LeafMetrics.Small, wrap: true);

        _handoffTo = Combo(Names.HandoffTo, "projects.flow.handoff.to");
        _handoff = Btn(Names.Handoff, "projects.flow.handoff", LeafButtonKind.Secondary, () => _vm.AskHandoff(_handoffTo.SelectedItem as FlowChoice));
        _cancelRun = Btn(Names.CancelRun, "projects.flow.cancel", LeafButtonKind.Secondary, () => Done(_vm.AskCancelRun));
        _restart = Btn(Names.Restart, "projects.flow.restart", LeafButtonKind.Secondary, () => _vm.AskRestart());
        _advance = Btn(Names.Advance, "projects.flow.advance", LeafButtonKind.Primary, () => _vm.Advance());

        _askText = RecordsUi.Label(Names.AskText, "", LeafMetrics.Small, wrap: true, token: "Warn");
        _yes = Btn(Names.Yes, "projects.flow.yes", LeafButtonKind.Primary, () => _vm.Confirm(true));
        _no = Btn(Names.No, "projects.flow.no", LeafButtonKind.Secondary, () => _vm.Confirm(false));
        _askPanel = Stack(_askText, RecordsUi.Wrap(_yes, _no));
        _askPanel.Name = Names.AskPanel;

        _packetText = RecordsUi.Label(Names.PacketText, "", LeafMetrics.Small, wrap: true);
        _packetText.FontFamily = new FontFamily("Consolas, Microsoft JhengHei UI, monospace");
        _packetText.FlowDirection = Avalonia.Media.FlowDirection.LeftToRight;   // S6.58 (L4 A): code keeps its direction
        _packetCopy = Btn(Names.PacketCopy, "projects.flow.packet.copy", LeafButtonKind.Secondary, () => _vm.CopyPacket());
        _packetClose = Btn(Names.PacketClose, "projects.flow.packet.close", LeafButtonKind.Secondary, () => Done(_vm.ClosePacket));
        _packetPanel = Stack(new ScrollViewer { Content = _packetText, MaxHeight = 180 }, RecordsUi.Wrap(_packetCopy, _packetClose));
        _packetPanel.Name = Names.PacketPanel;

        _nodes = List(Names.Nodes, "projects.flow.nodes", 0, o => o is WorkflowNode n ? NodeCell(n) : new TextBlock());
        _nodeStates = new StatusMemory(_nodes);
        _nodes.SelectionChanged += (_, _) => { if (!_updating) _vm.SelectNode((Item(_nodes) as WorkflowNode)?.Id); };
        _trace = RecordsUi.Label(Names.Trace, "", LeafMetrics.Small, wrap: true);
        var traceHeading = RecordsUi.Label("", T("projects.flow.trace"), LeafMetrics.Small);
        traceHeading.FontWeight = FontWeight.SemiBold;
        var nodesAndTrace = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 8 };
        var nodesCard = Card(_nodes, 120);
        var traceCard = Stack(traceHeading, new ScrollViewer { Content = _trace, MaxHeight = 240 });
        Grid.SetColumn(nodesCard, 0);
        Grid.SetColumn(traceCard, 1);
        nodesAndTrace.Children.Add(nodesCard);
        nodesAndTrace.Children.Add(traceCard);

        var handoffsHeading = RecordsUi.Label("", T("projects.handoffs"), LeafMetrics.Small);
        handoffsHeading.FontWeight = FontWeight.SemiBold;
        _handoffs = List(Names.Handoffs, "projects.flow.handoffs", 0, o => o is HandoffInfo h ? HandoffCell(h) : new TextBlock());
        _handoffs.SelectionChanged += (_, _) => { if (!_updating) _vm.SelectFlowHandoff(Item(_handoffs) as HandoffInfo); };
        _accept = Btn(Names.Accept, "projects.flow.accept", LeafButtonKind.Primary, () => Done(() => _vm.AskAccept(_vm.FlowHandoff)));
        _cancelHandoff = Btn(Names.CancelHandoff, "projects.flow.handoff.cancel", LeafButtonKind.Secondary, () => _vm.CancelFlowHandoff(_vm.FlowHandoff));
        _acceptRole = Combo(Names.AcceptRole, "projects.flow.accept.role");
        _acceptGo = Btn(Names.AcceptGo, "projects.flow.accept.go", LeafButtonKind.Primary, () => _vm.Accept(_acceptRole.SelectedItem as FlowChoice));
        _acceptCancel = Btn(Names.AcceptCancel, "projects.flow.accept.cancel", LeafButtonKind.Secondary, () => Done(_vm.CancelAccept));
        _acceptPanel = Stack(RecordsUi.Label("", T("projects.flow.accept.ask"), LeafMetrics.Small, wrap: true), RecordsUi.Wrap(_acceptRole, _acceptGo, _acceptCancel));
        _acceptPanel.Name = Names.AcceptPanel;

        _runPart = Stack(_head, RecordsUi.Wrap(_handoffTo, _handoff, _cancelRun, _restart, _advance), _askPanel, _packetPanel, nodesAndTrace,
            handoffsHeading, Card(_handoffs, 60), RecordsUi.Wrap(_accept, _cancelHandoff), _acceptPanel);

        var rolesHeading = RecordsUi.Label("", T("projects.flow.roles"), LeafMetrics.Small);
        rolesHeading.FontWeight = FontWeight.SemiBold;
        _roles = List(Names.Roles, "projects.flow.roles", 0, o => o is ProfileInfo p ? RoleCell(p) : new TextBlock());
        _roles.SelectionChanged += (_, _) => { if (!_updating) Sync(); };
        _newRole = Btn(Names.NewRole, "projects.flow.role.new", LeafButtonKind.Secondary, () => Done(_vm.StartRole));
        _disableRole = Btn(Names.DisableRole, "projects.flow.role.disable", LeafButtonKind.Secondary, () => Done(() => _vm.AskDisableRole(Item(_roles) as ProfileInfo)));
        _roleName = new TextBox { Name = Names.RoleName, PlaceholderText = T("projects.flow.role.name"), MaxLength = 64, MinWidth = 140 };
        AutomationProperties.SetName(_roleName, T("projects.flow.role.name"));
        _roleSummary = new TextBox { Name = Names.RoleSummary, PlaceholderText = T("projects.flow.role.summary"), MaxLength = 500, MinWidth = 200 };
        AutomationProperties.SetName(_roleSummary, T("projects.flow.role.summary"));
        _roleTools = new StackPanel { Name = Names.RoleTools, Spacing = 2 };
        _roleGo = Btn(Names.RoleGo, "projects.flow.role.go", LeafButtonKind.Primary, () => _vm.CreateRole(_roleName.Text ?? "", _roleSummary.Text ?? "",
            _roleTools.Children.OfType<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag!).ToList()));
        _roleCancel = Btn(Names.RoleCancel, "projects.flow.role.cancel", LeafButtonKind.Secondary, () => Done(_vm.CancelRole));
        _rolePanel = Stack(RecordsUi.Label("", T("projects.flow.role.hint"), LeafMetrics.Small, wrap: true, token: "Muted"), RecordsUi.Wrap(_roleName, _roleSummary),
            _roleTools, RecordsUi.Wrap(_roleGo, _roleCancel));
        _rolePanel.Name = Names.RolePanel;

        var all = Stack(Card(_runs, 60), _none, _runPart, rolesHeading, Card(_roles, 40), RecordsUi.Wrap(_newRole, _disableRole), _rolePanel);
        Content = new ScrollViewer { Content = all };
        Sync();
    }

    // ------------------------------------------------------------------ showing the state

    public void Sync()
    {
        _updating = true;
        try
        {
            var vm = _vm;
            var runs = vm.Work?.Runs ?? [];
            _runStates.Set(_runs, runs.Select(r => (r.Id.ToString(), WorkStatus.Of(r))));
            SetItems(_runs, runs, x => x is RunInfo r && r.Id == vm.Flow?.Run.Id);
            var flow = vm.Flow;
            _none.IsVisible = flow is null;
            _none.Text = T(runs.Count == 0 ? "projects.flow.empty" : "projects.flow.none");
            _runPart.IsVisible = flow is not null;
            if (flow is not null)
            {
                var r = flow.Run;
                _head.Text = string.Format(CultureInfo.InvariantCulture, T("projects.flow.head"), RunState(r.State), r.Owner, r.StartedBy,
                    r.PlanSha256.Length >= 12 ? r.PlanSha256[..12] : r.PlanSha256, r.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
                    + (vm.HasOpenHandoff ? "\n" + T("projects.flow.head.open") : "")
                    + (!vm.IsLocalOwner && !vm.RunEnded ? "\n" + T("projects.flow.head.not_owner") : "");
                _nodeStates.Set(_nodes, flow.Nodes.Select(n => (r.Id + " " + n.Id, WorkStatus.Node(n.Status.Status))));
                SetItems(_nodes, flow.Nodes, x => x is WorkflowNode n && n.Id == vm.FlowNode);
                _trace.Text = vm.FlowNode is null ? T("projects.flow.trace.none") : TraceText(vm.NodeTrace);
                SetItems(_handoffs, flow.Handoffs, x => x is HandoffInfo h && h.Id == vm.FlowHandoff?.Id);
            }
            var keepTo = _handoffTo.SelectedItem as FlowChoice;
            _handoffTo.ItemsSource = vm.HandoffTargets;
            _handoffTo.SelectedItem = vm.HandoffTargets.FirstOrDefault(c => c.Actor == keepTo?.Actor) ?? vm.HandoffTargets.FirstOrDefault();
            bool live = flow is not null && !vm.RunEnded;
            bool change = !vm.ProjectArchived;   // S6.25 (C3 A): only cancelling is left
            _handoff.IsEnabled = change && live && vm.Asking == FlowAsk.None;
            _handoffTo.IsEnabled = change && live;
            _cancelRun.IsEnabled = live;
            _restart.IsEnabled = change && live && vm.FlowNode is not null;
            _advance.IsEnabled = vm.CanAdvance;
            bool open = vm.FlowHandoff is { State: "open" };
            _accept.IsEnabled = change && open && vm.Accepting is null;
            _cancelHandoff.IsEnabled = open;

            _askPanel.IsVisible = vm.Asking != FlowAsk.None;
            _askText.Text = AskText(vm);
            _packetPanel.IsVisible = vm.MadeHandoff is not null;
            _packetText.Text = vm.MadeHandoff is { } made ? PacketText(made) : "";
            _acceptPanel.IsVisible = vm.Accepting is not null;
            var roles = vm.AcceptRoles;
            var keepRole = _acceptRole.SelectedItem as FlowChoice;
            _acceptRole.ItemsSource = roles;
            _acceptRole.SelectedItem = roles.FirstOrDefault(c => c.Profile == keepRole?.Profile) ?? roles[0];

            var keepPick = Item(_roles) as ProfileInfo;
            SetItems(_roles, vm.Roles, x => x is ProfileInfo p && p.Id == keepPick?.Id);
            _disableRole.IsEnabled = change && Item(_roles) is ProfileInfo { Disabled: false } && vm.Asking == FlowAsk.None;
            _newRole.IsEnabled = change && vm.Project is not null && !vm.MakingRole;
            _rolePanel.IsVisible = vm.MakingRole;
            if (!vm.MakingRole)
            {
                _roleName.Text = "";
                _roleSummary.Text = "";
            }
            SyncTools(vm.MakingRole);
        }
        finally { _updating = false; }
    }

    /// <summary>The new role's tool check boxes: one per tool of the catalog, made again only when the catalog changes
    /// (and cleared when the panel closes).</summary>
    private void SyncTools(bool open)
    {
        var ids = _vm.ToolCatalog.Select(t => t.ToolId).ToList();
        if (!ids.SequenceEqual(_toolsShown, StringComparer.Ordinal))
        {
            _roleTools.Children.Clear();
            for (int i = 0; i < _vm.ToolCatalog.Count; i++)
            {
                var m = _vm.ToolCatalog[i];
                var box = RecordsUi.Check(Names.RoleTool(i), m.ToolId + " " + m.Version + "  " + m.Summary);
                box.Tag = m.ToolId;
                _roleTools.Children.Add(box);
            }
            _toolsShown = ids;
        }
        if (!open)
            foreach (var c in _roleTools.Children.OfType<CheckBox>()) c.IsChecked = false;
    }

    private string AskText(ProjectsViewModel vm)
    {
        switch (vm.Asking)
        {
            case FlowAsk.Handoff when vm.PendingHandoff is { } p:
                var k = p.Packet;
                string text = string.Format(CultureInfo.InvariantCulture, T("projects.flow.ask.handoff"), vm.PendingTo ?? T("projects.handoff.anyone"),
                    k.CompletedSteps.Count == 0 ? "—" : string.Join(", ", k.CompletedSteps), k.RemainingSteps.Count == 0 ? "—" : string.Join(", ", k.RemainingSteps),
                    k.SourceVersions.Count, k.KnownErrors.Count);
                return p.ReplacesOpen ? text + "\n" + T("projects.flow.ask.replaces") : text;
            case FlowAsk.CancelRun:
                return T("projects.flow.ask.cancel");
            case FlowAsk.Restart:
                return string.Format(CultureInfo.InvariantCulture, T("projects.flow.ask.restart"), vm.RestartFrom, string.Join(", ", vm.RestartNodes));
            case FlowAsk.DisableRole when vm.PendingRole is { } role:
                return string.Format(CultureInfo.InvariantCulture, T("projects.flow.ask.disable"), role.Name);
            default:
                return "";
        }
    }

    private string PacketText(HandoffInfo h)
    {
        var k = h.Packet;
        return string.Format(CultureInfo.InvariantCulture, T("projects.flow.packet.head"), h.PacketSha256, k.FromActorId, k.ToActorId ?? T("projects.handoff.anyone"),
                   string.Join(", ", k.CompletedSteps), string.Join(", ", k.RemainingSteps), k.SourceVersions.Count, k.KnownErrors.Count)
               + "\n\n" + h.PacketJson;
    }

    private string TraceText(IReadOnlyList<TraceStep> steps)
    {
        if (steps.Count == 0) return T("projects.flow.trace.empty");
        var lines = new List<string>();
        foreach (var s in steps)
        {
            lines.Add(string.Format(CultureInfo.InvariantCulture, T("projects.flow.trace.task"), Short(LeafIds.Format(s.Task)), s.SubmittedBy, RoleName(s.Profile),
                          s.QaPassed switch { true => T("projects.flow.qa.passed"), false => T("projects.flow.qa.failed"), _ => T("projects.flow.qa.none") })
                      + (s.Handoff is not null ? T("projects.flow.trace.handoff") : "") + (s.Replaced ? T("projects.flow.trace.replaced") : ""));
            if (s.Calls.Count == 0) lines.Add("  " + T("projects.flow.trace.no_calls"));
            foreach (var c in s.Calls)
            {
                string when = c.StartedAt.ToLocalTime().ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                              + (c.FinishedAt is { } f ? " – " + f.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) : "");
                lines.Add("  " + c.ToolId + "  " + c.ActorId + (c.WorkerId is { } w ? " / " + w : "") + "  "
                          + (c.Allowed ? T("projects.flow.call.allowed") : T("projects.flow.call.denied") + " " + c.DenyCode + (c.DenyDetail is { Length: > 0 } d ? " " + d : "")));
                lines.Add("    " + when + "  " + (c.Outcome ?? T("projects.flow.call.open")));
                if (c.Outputs.Count > 0) lines.Add("    " + T("projects.flow.call.outputs") + string.Join(", ", c.Outputs.Select(o => Short(LeafIds.Format(o)))));
                if (c.ErrorCode is { } e) lines.Add("    " + T("projects.flow.call.error") + e + (c.VerifiedRootCause is { } why ? "  " + T("projects.flow.call.cause") + why : ""));
            }
        }
        return string.Join("\n", lines);
    }

    private static string Short(string id) => id.Length > 8 ? id[..8] : id;

    private string RoleName(Guid? profile) => profile is not { } id ? T("projects.flow.role.none")
        : _vm.Roles.FirstOrDefault(r => r.Id == id)?.Name ?? id.ToString("D")[..8];

    private string RunState(string state) => T("projects.run.state." + state) is var s && s.StartsWith("projects.", StringComparison.Ordinal) ? state : s;

    private string NodeState(string status) => T("projects.node." + status) is var s && s.StartsWith("projects.", StringComparison.Ordinal) ? status : s;

    // ------------------------------------------------------------------ cells

    private Control RunCell(RunInfo r) =>
        RecordsUi.WithStatus(new StatusIcon(WorkStatus.Of(r), _prefs, _runStates.Change(r.Id.ToString())),
            Line(RunState(r.State) + "  " + r.Owner, string.Join("  ", r.Nodes.Select(n => n.NodeId + ":" + NodeState(n.Status))), r.State is "failed" or "blocked"),
            RunState(r.State) + "  " + r.Owner);

    private Control NodeCell(WorkflowNode n)
    {
        var s = n.Status;
        string task = s.TaskState is { } ts ? _vm.StateText(ts) : T("projects.flow.node.no_task");
        string qa = s.QaPassed switch { true => T("projects.flow.qa.passed"), false => T("projects.flow.qa.failed"), _ => T("projects.flow.qa.none") };
        var cell = Line((n.Depth > 0 ? "└ " : "") + n.Id + "  " + n.ToolId + " " + n.ToolVersion,
            NodeState(s.Status) + "  " + task + "  " + (s.SubmittedBy ?? "—") + "  " + RoleName(s.Profile) + "  " + qa,
            s.Status is "failed" or "stale" or "qa_missing" or "review");
        cell = RecordsUi.WithStatus(new StatusIcon(WorkStatus.Node(s.Status), _prefs, _nodeStates.Change(_vm.Flow?.Run.Id + " " + n.Id)), cell, n.Id + ", " + NodeState(s.Status));
        cell.Margin = new Thickness(n.Depth * 16, 0, 0, 0);
        cell.Tag = s.Status;
        return cell;
    }

    private Control HandoffCell(HandoffInfo h)
    {
        string state = T("projects.handoff.state." + h.State) is var s && s.StartsWith("projects.", StringComparison.Ordinal) ? h.State : s;
        string sub = h.From + " → " + (h.To ?? T("projects.handoff.anyone")) + "  "
                     + string.Format(CultureInfo.InvariantCulture, T("projects.handoff.counts"), h.Packet.CompletedSteps.Count, h.Packet.RemainingSteps.Count)
                     + "  " + h.PacketSha256[..12];
        var cell = Line(state + (h.Reason is { Length: > 0 } why && h.State == "blocked" ? "  " + _vm.BlockedText(why) : ""), sub, h.State == "blocked");
        cell.Tag = h.State;
        return cell;
    }

    private Control RoleCell(ProfileInfo p) =>
        Line(p.Name + (p.Disabled ? T("projects.flow.role.disabled") : ""), p.Summary + "  " + string.Join(", ", p.Tools) + "  " + p.CreatedBy, p.Disabled);

    private static Control Line(string main, string sub, bool warn = false)
    {
        var a = RecordsUi.Label("", main, LeafMetrics.Small, token: warn ? "Warn" : "Text");
        a.FontWeight = FontWeight.SemiBold;
        a.TextTrimming = TextTrimming.CharacterEllipsis;
        var b = RecordsUi.Label("", sub, LeafMetrics.Small, token: "Muted");
        b.TextTrimming = TextTrimming.CharacterEllipsis;
        var panel = new StackPanel { Spacing = 1, Background = Brushes.Transparent };
        panel.Children.Add(a);
        panel.Children.Add(b);
        AutomationProperties.SetName(panel, main);
        return panel;
    }

    // ------------------------------------------------------------------ helpers

    private sealed record Indexed(int Index, object Item);

    private static object? Item(ListBox list) => (list.SelectedItem as Indexed)?.Item;

    private static void SetItems<T>(ListBox list, IReadOnlyList<T> items, Func<object, bool> selected) where T : class
    {
        var rows = items.Select((x, i) => new Indexed(i, x)).ToList();
        list.ItemsSource = rows;
        list.SelectedIndex = rows.FindIndex(r => selected(r.Item));
    }

    private ListBox List(string name, string labelKey, double maxHeight, Func<object, Control> cell)
    {
        var list = new ListBox
        {
            Name = name, SelectionMode = SelectionMode.Single,
            ItemTemplate = new FuncDataTemplate<Indexed>((x, _) =>
            {
                if (x is null) return new TextBlock();
                var c = cell(x.Item);
                c.Name = ProjectsPage.Names.Row(name, x.Index);
                return c;
            }, supportsRecycling: false),
        };
        if (maxHeight > 0) list.MaxHeight = maxHeight;
        list[!ListBox.BackgroundProperty] = Leaf.Res("Card");
        AutomationProperties.SetName(list, T(labelKey));
        return list;
    }

    private ComboBox Combo(string name, string labelKey)
    {
        var box = new ComboBox { Name = name, MinWidth = 160, ItemTemplate = new FuncDataTemplate<FlowChoice>((c, _) => new TextBlock { Text = c?.Text ?? "" }) };
        AutomationProperties.SetName(box, T(labelKey));
        return box;
    }

    private static Control Card(Control child, double minHeight) =>
        new Border { CornerRadius = new CornerRadius(LeafMetrics.RowRadius), ClipToBounds = true, Child = child, MinHeight = minHeight };

    private static StackPanel Stack(params Control[] children)
    {
        var s = new StackPanel { Spacing = 6 };
        foreach (var c in children) s.Children.Add(c);
        return s;
    }

    private string T(string key) => _t(key);
}
