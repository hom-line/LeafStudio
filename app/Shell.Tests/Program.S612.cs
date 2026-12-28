extern alias leafcore;

using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Projects;
using leafcore::Leaf.Agents;
using leafcore::Leaf.Artifacts;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Registry;
using leafcore::Leaf.Tools;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.12 T343-T352 (spec _handoff/S6_12_WORKFLOW_HANDOFF_UI_SPEC_zh_TW.md 4.3): the 專案 page's 工作流程 tab in
/// the real shell (headless). The run is made through the Leaf core on a second connection: agent-a starts it, worker-1
/// runs its first node (a test tool), the next two nodes are the engine's (a standard tool, which the page's own core
/// knows too). Also <c>--seed-workflow &lt;folder&gt;</c>: the same, in a new demo Leaf folder for the user's own check.</summary>
internal static partial class Program
{
    private static readonly ActorContext S612AgentA = ActorContext.Create("agent-a", ActorType.Agent).Value;
    private static readonly ActorContext S612AgentB = ActorContext.Create("agent-b", ActorType.Agent).Value;

    private sealed record S612Run(RunInfo Run, Guid AgentRole, Guid WorkerRole, ArtifactInfo Text, ArtifactInfo Pdf);

    private sealed record S612World(Window Window, ShellViewModel Vm, ProjectsPage Page, ProjectsViewModel Pvm, S69Seed Seed, ProjectInfo P, S612Run Flow);

    /// <summary>On project <paramref name="p"/> (worker-1 already granted): agent-a and agent-b granted, a role for agent-a
    /// and one for worker-1, the run started by agent-a, n1 run by worker-1 and n2 submitted.</summary>
    private static S612Run S612Build(S69Seed seed, ProjectId p, string? roleSuffix = null)
    {
        string suffix = roleSuffix ?? "";
        T Must<T>(Result<T> r, string what) => r.Ok ? r.Value : throw new InvalidOperationException(what + ": " + r.Failure);
        var until = DateTimeOffset.UtcNow.AddYears(1);
        if (!seed.Reg.ListGrants(S69Me, p).Value.Any(g => g.ActorId == "agent-a"))
        {
            Must(seed.Reg.Grant(S69Me, p, S612AgentA, GrantAccess.Edit, until), "grant agent-a");
            Must(seed.Reg.Grant(S69Me, p, S612AgentB, GrantAccess.Edit, until), "grant agent-b");
        }
        string[] tools = ["test.extract", StandardTools.DspEngine];
        var agentRole = Must(seed.Orch.CreateProfile(S69Me, p, "translator" + suffix, "譯者", tools), "agent role").Id;
        var workerRole = Must(seed.Orch.CreateProfile(S69Me, p, "worker" + suffix, "工作程式", tools), "worker role").Id;
        var text = seed.Text(p, "in.txt", "hello");
        var staged = Must(seed.Art.Stage(S69Me, p, new StageRequest("a.pdf", "application/pdf", new MemoryStream(S612Pdf()))), "stage pdf");
        var pdf = Must(seed.Art.Finalize(S69Me, staged.Id, false), "pdf");
        static JsonObject Node(string id, string tool, string version, string input, string[] deps, string? operation)
        {
            var o = new JsonObject
            {
                ["id"] = id, ["tool"] = tool, ["version"] = version, ["inputs"] = new JsonArray(JsonValue.Create(input)),
                ["depends_on"] = new JsonArray([.. deps.Select(d => (JsonNode)JsonValue.Create(d)!)]), ["expect"] = new JsonObject { ["outputs"] = 1 },
            };
            if (operation is not null) o["parameters"] = operation == "render"
                ? new JsonObject { ["operation"] = operation, ["page"] = 1, ["width"] = 600 }
                : new JsonObject { ["operation"] = operation };
            return o;
        }
        string engine = DspEngineTool.Manifest.Version;
        var plan = new JsonObject
        {
            ["schema"] = "leaf.plan/1",
            ["nodes"] = new JsonArray(
                Node("n1", "test.extract", "1.0.0", "artifact:" + LeafIds.Format(text.Id), [], null),
                Node("n2", StandardTools.DspEngine, engine, "artifact:" + LeafIds.Format(pdf.Id), ["n1"], "render"),
                Node("n3", StandardTools.DspEngine, engine, "artifact:" + LeafIds.Format(pdf.Id), ["n2"], "text")),
        };
        var run = Must(seed.Orch.Start(S612AgentA, p, Must(Plan.Parse(plan.ToJsonString()), "plan"), agentRole), "start");
        for (int i = 0; i < 5; i++)
        {
            var lease = Must(seed.Tasks.ClaimNext(S69Worker, ["cpu", "io"]), "claim");
            if (lease is null) break;
            Must(seed.Orch.RunNode(S69Worker, lease, workerRole), "run node");
        }
        Must(seed.Orch.Advance(S612AgentA, run.Id), "agent-a submits n2");
        return new S612Run(Must(seed.Orch.GetRun(S69Me, run.Id), "run"), agentRole, workerRole, text, pdf);
    }

    /// <summary>S6.13: a small valid one-page PDF (Helvetica text), made here, so the engine can really read it.</summary>
    private static byte[] S612Pdf()
    {
        const string stream = "BT /F1 18 Tf 30 100 Td (Leaf workflow demo) Tj ET\n";
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 160] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "<< /Length " + Encoding.ASCII.GetByteCount(stream) + " >>\nstream\n" + stream + "endstream",
        ];
        using var memory = new MemoryStream();
        void Write(string s) => memory.Write(Encoding.ASCII.GetBytes(s));
        Write("%PDF-1.4\n");
        var offsets = new List<long>();
        for (int i = 0; i < objects.Length; i++)
        {
            offsets.Add(memory.Position);
            Write((i + 1) + " 0 obj\n" + objects[i] + "\nendobj\n");
        }
        long xref = memory.Position;
        Write("xref\n0 6\n0000000000 65535 f \n");
        foreach (long offset in offsets) Write(offset.ToString("D10", System.Globalization.CultureInfo.InvariantCulture) + " 00000 n \n");
        Write("trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n" + xref + "\n%%EOF\n");
        return memory.ToArray();
    }

    /// <summary>The page with project P, its run, and the 工作流程 tab shown with the run open.</summary>
    private static S612World S612Open(Action<S69Seed, ProjectId, S612Run>? before = null)
    {
        string leaf = NewDir("s612-leaf");
        var (window, vm, view) = OpenS69(leaf);
        var (page, pvm) = ShowProjects(vm, view);
        var seed = new S69Seed(leaf);
        var p = S69Project(page, pvm, seed);
        var flow = S612Build(seed, p.Id);
        before?.Invoke(seed, p.Id, flow);
        S69Click(page, ProjectsPage.Names.Rename);   // reads everything again (as T319)
        Named<RadioButton>(page, ProjectsPage.Names.TabFlows).IsChecked = true;
        Pump(() => !pvm.Busy && pvm.Tab == ProjectsViewModel.FlowsTab);
        Pump(() => !pvm.Busy);
        S69Select(page, WorkflowView.Names.Runs, 0);
        Pump(() => pvm.Flow is not null);
        return new S612World(window, vm, page, pvm, seed, p, flow);
    }

    private static void S612Close(S612World w)
    {
        Close(w.Window, w.Vm);
        w.Seed.Dispose();
    }

    private static string S612Texts(Control root, string name) =>
        string.Join("\n", Named<Control>(root, name).GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

    private static void S612Pick(ProjectsPage page, string combo, Func<FlowChoice, bool> which)
    {
        var box = Named<ComboBox>(page, combo);
        box.SelectedItem = box.ItemsSource!.OfType<FlowChoice>().First(which);
        Pump(() => true);
    }

    private static HandoffInfo S612Store(S612World w, HandoffId id) => w.Seed.Orch.GetHandoff(S69Me, id).Value;

    /// <summary>Selects the run's handoff <paramref name="id"/> in the tab's list.</summary>
    private static void S612PickHandoff(S612World w, HandoffId id)
    {
        int i = w.Pvm.Flow!.Handoffs.Select((h, k) => (h, k)).First(x => x.h.Id == id).k;
        S69Select(w.Page, WorkflowView.Names.Handoffs, i);
        Pump(() => w.Pvm.FlowHandoff?.Id == id);
    }

    /// <summary>接手… with no role.</summary>
    private static void S612Accept(S612World w, HandoffId id)
    {
        S612PickHandoff(w, id);
        S69Click(w.Page, WorkflowView.Names.Accept);
        True(Named<Control>(w.Page, WorkflowView.Names.AcceptPanel).IsVisible, "the role question is shown");
        S612Pick(w.Page, WorkflowView.Names.AcceptRole, c => c.Profile is null);
        S69Click(w.Page, WorkflowView.Names.AcceptGo);
    }

    // ------------------------------------------------------------------ T343 the tab and its runs (G2 A)

    private static void T343FlowTab()
    {
        var w = S612Open();
        try
        {
            var (page, pvm) = (w.Page, w.Pvm);
            Eq(ProjectsViewModel.FlowsTab, pvm.Tab, "the 工作流程 tab");
            True(Named<WorkflowView>(page, WorkflowView.Names.View).IsVisible, "its view is shown");
            Eq(w.Flow.Run.Id, pvm.Flow!.Run.Id, "the run is open");
            string head = S69Text(page, WorkflowView.Names.Head);
            True(head.Contains("agent-a", StringComparison.Ordinal) && head.Contains(w.Flow.Run.PlanSha256[..12], StringComparison.Ordinal), "owner and plan hash: " + head);
            True(head.Contains(vm(w).T("projects.flow.head.not_owner"), StringComparison.Ordinal), "the page says who may continue");
            True(!Named<Button>(page, WorkflowView.Names.Advance).IsEffectivelyEnabled, "agent-a owns it, no handoff open: 繼續 is still off");
            // the right column's run opens the tab (G2 A)
            Named<RadioButton>(page, ProjectsPage.Names.TabFiles).IsChecked = true;
            Pump(() => pvm.Tab == 0);
            S69Select(page, ProjectsPage.Names.Runs, 0);
            Pump(() => pvm.Tab == ProjectsViewModel.FlowsTab && !pvm.Busy);
            Eq(ProjectsViewModel.FlowsTab, pvm.Tab, "a run of the right column opens the tab");
            True(Named<RadioButton>(page, ProjectsPage.Names.TabFlows).IsChecked == true, "and its tab button");
            // --seed-workflow: a new folder only, never the real one
            string demo = Path.Combine(NewDir("s612-demo"), "kit");
            Eq(0, SeedWorkflow(demo), "the demo folder is made");
            True(File.Exists(Path.Combine(demo, "leaf", "catalog", "leaf.sqlite")), "with its database");
            True(SeedWorkflow(demo) != 0, "an existing folder is refused");
            True(SeedWorkflow("relative") != 0, "a relative path is refused");
            string real = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Leaf");
            True(SeedWorkflow(real) != 0, "the real Leaf folder is refused");
            True(SeedWorkflow(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Leaf Studio", "projects")) != 0,
                "the real Leaf Studio folder is refused (S6.20)");
        }
        finally { S612Close(w); }

        static ShellViewModel vm(S612World w) => w.Vm;
    }

    // ------------------------------------------------------------------ T344 nodes and 誰做了什麼 (G3 A)

    private static void T344FlowNodes()
    {
        var w = S612Open();
        try
        {
            var page = w.Page;
            var rows = Enumerable.Range(0, 3).Select(i => Named<Control>(page, ProjectsPage.Names.Row(WorkflowView.Names.Nodes, i))).ToList();
            Eq("done,running,pending", string.Join(",", rows.Select(r => r.Tag)), "each node's status, in the plan's order");
            True(rows[0].Margin.Left < rows[1].Margin.Left && rows[1].Margin.Left < rows[2].Margin.Left, "indented under what it depends on");
            string nodes = S612Texts(page, WorkflowView.Names.Nodes);
            True(nodes.Contains("test.extract 1.0.0", StringComparison.Ordinal) && nodes.Contains("agent-a", StringComparison.Ordinal)
                 && nodes.Contains("translator", StringComparison.Ordinal) && nodes.Contains(w.Vm.T("projects.flow.qa.passed"), StringComparison.Ordinal),
                "tool, who submitted it, its role and QA: " + nodes);
            S69Select(page, WorkflowView.Names.Nodes, 0);
            Pump(() => w.Pvm.FlowNode == "n1");
            string trace = S69Text(page, WorkflowView.Names.Trace);
            True(trace.Contains("worker-1", StringComparison.Ordinal) && trace.Contains(w.Vm.T("projects.flow.call.allowed"), StringComparison.Ordinal), "which worker, allowed: " + trace);
            True(trace.Contains(w.Vm.T("projects.flow.call.outputs"), StringComparison.Ordinal), "what it made");
            S69Select(page, WorkflowView.Names.Nodes, 1);
            Pump(() => w.Pvm.FlowNode == "n2");
            string all = S612Texts(page, WorkflowView.Names.View);
            True(!all.Contains("render", StringComparison.Ordinal) && !all.Contains("600", StringComparison.Ordinal), "a node's parameters are never shown");
        }
        finally { S612Close(w); }
    }

    // ------------------------------------------------------------------ T345 交出: to someone, then to anyone (G4 A)

    private static void T345FlowHandoff()
    {
        var w = S612Open();
        try
        {
            var page = w.Page;
            var targets = Named<ComboBox>(page, WorkflowView.Names.HandoffTo).ItemsSource!.OfType<FlowChoice>().ToList();
            Eq("-,agent-a,agent-b,worker-1", string.Join(",", targets.Select(t => t.Actor ?? "-")), "anyone, or who already has a grant");
            S612Pick(page, WorkflowView.Names.HandoffTo, c => c.Actor == "agent-b");
            S69Click(page, WorkflowView.Names.Handoff);
            True(Named<Control>(page, WorkflowView.Names.AskPanel).IsVisible, "asks first");
            string ask = S69Text(page, WorkflowView.Names.AskText);
            True(ask.Contains("agent-b", StringComparison.Ordinal) && ask.Contains("n1", StringComparison.Ordinal) && ask.Contains("n2, n3", StringComparison.Ordinal),
                "what the packet holds: " + ask);
            Eq(0, w.Seed.Orch.ListHandoffs(S69Me, w.Flow.Run.Id).Value.Count, "nothing written before 確定");
            S69Click(page, WorkflowView.Names.No);
            Eq(0, w.Seed.Orch.ListHandoffs(S69Me, w.Flow.Run.Id).Value.Count, "不要: nothing written");
            S69Click(page, WorkflowView.Names.Handoff);
            S69Click(page, WorkflowView.Names.Yes);
            var first = w.Seed.Orch.ListHandoffs(S69Me, w.Flow.Run.Id).Value.Single();
            Eq("agent-b", first.To, "to agent-b");
            Eq(w.Vm.T("projects.flow.done.handoff"), w.Pvm.Message, "said");
            S612Pick(page, WorkflowView.Names.HandoffTo, c => c.Actor is null);
            S69Click(page, WorkflowView.Names.Handoff);
            True(S69Text(page, WorkflowView.Names.AskText).Contains(w.Vm.T("projects.flow.ask.replaces"), StringComparison.Ordinal), "the old one will be replaced");
            S69Click(page, WorkflowView.Names.Yes);
            Eq("superseded", S612Store(w, first.Id).State, "replaced");
            var second = w.Seed.Orch.ListHandoffs(S69Me, w.Flow.Run.Id).Value.Single(h => h.State == "open");
            Eq(null, second.To, "to anyone who may");
            string list = S612Texts(page, WorkflowView.Names.Handoffs);
            True(list.Contains(w.Vm.T("projects.handoff.state.superseded"), StringComparison.Ordinal), "both are listed");
            True(!Named<Button>(page, WorkflowView.Names.Advance).IsEffectivelyEnabled, "繼續 is off while a handoff is open");
        }
        finally { S612Close(w); }
    }

    // ------------------------------------------------------------------ T346 the packet: shown, copied, its hash (G4 A)

    private static void T346FlowPacket()
    {
        var w = S612Open();
        try
        {
            var page = w.Page;
            string? copied = null;
            w.Pvm.CopyText = t => { copied = t; return Task.CompletedTask; };
            S69Click(page, WorkflowView.Names.Handoff);
            S69Click(page, WorkflowView.Names.Yes);
            True(Named<Control>(page, WorkflowView.Names.PacketPanel).IsVisible, "the packet is shown");
            var made = w.Seed.Orch.ListHandoffs(S69Me, w.Flow.Run.Id).Value.Single();
            string shown = S69Text(page, WorkflowView.Names.PacketText);
            True(shown.Contains(made.PacketSha256, StringComparison.Ordinal) && shown.Contains(made.PacketJson, StringComparison.Ordinal), "its SHA-256 and JSON");
            True(!shown.Contains("\"render\"", StringComparison.Ordinal) && !shown.Contains("\"width\"", StringComparison.Ordinal), "no parameters in the packet");
            S69Click(page, WorkflowView.Names.PacketCopy);
            Eq(made.PacketJson, copied, "複製交接包 copies its JSON");
            Eq(made.PacketSha256, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(copied!))), "the hash is the copied text's");
            S69Click(page, WorkflowView.Names.PacketClose);
            True(!Named<Control>(page, WorkflowView.Names.PacketPanel).IsVisible, "closed");
        }
        finally { S612Close(w); }
    }

    // ------------------------------------------------------------------ T347 接手 (G5 A, AGENT-04)

    private static void T347FlowAccept()
    {
        HandoffInfo? h = null;
        var w = S612Open((seed, _, flow) => h = seed.Orch.CreateHandoff(S612AgentA, flow.Run.Id).Value);
        try
        {
            var n1 = w.Flow.Run.Nodes.First(n => n.NodeId == "n1").Task;
            S612Accept(w, h!.Id);
            Eq("accepted", S612Store(w, h.Id).State, "taken over in the store");
            var run = w.Seed.Orch.GetRun(S69Me, w.Flow.Run.Id).Value;
            Eq("local-user", run.Owner, "the local person owns the run");
            Eq(n1, run.Nodes.First(n => n.NodeId == "n1").Task, "n1 is not redone");
            Eq("local-user", run.Nodes.First(n => n.NodeId == "n2").SubmittedBy, "n2 submitted again by the new owner");
            Eq(w.Vm.T("projects.flow.done.accept"), w.Pvm.Message, "the tasks wait for a worker");
            True(!Named<Control>(w.Page, WorkflowView.Names.AcceptPanel).IsVisible, "the question is gone");
            True(S69Text(w.Page, WorkflowView.Names.Head).Contains("local-user", StringComparison.Ordinal), "the page shows the new owner");
        }
        finally { S612Close(w); }
    }

    // ------------------------------------------------------------------ T348 接手 refused: the reason in words (G5 A)

    private static void T348FlowRefused()
    {
        HandoffInfo? toB = null;
        var w = S612Open((seed, _, flow) => toB = seed.Orch.CreateHandoff(S612AgentA, flow.Run.Id, "agent-b").Value);
        try
        {
            S612Accept(w, toB!.Id);
            True(w.Pvm.Message.Contains(w.Vm.T("projects.flow.why.not_addressed"), StringComparison.Ordinal), "not addressed to you: " + w.Pvm.Message);
            Eq("open", S612Store(w, toB.Id).State, "it stays open for agent-b");
            var n2 = w.Seed.Orch.GetRun(S69Me, w.Flow.Run.Id).Value.Nodes.First(n => n.NodeId == "n2").Task!.Value;
            w.Seed.Tasks.Claim(S69Worker, n2, w.Seed.Tasks.GetTask(S69Me, n2).Value.Revision);
            var any = w.Seed.Orch.CreateHandoff(S612AgentA, w.Flow.Run.Id).Value;
            S69Click(w.Page, ProjectsPage.Names.Rename);
            S612Accept(w, any.Id);
            True(w.Pvm.Message.Contains(w.Vm.T("projects.flow.why.lease_held"), StringComparison.Ordinal), "someone is still working: " + w.Pvm.Message);
            Eq("open", S612Store(w, any.Id).State, "open: try again later");
            True(w.Vm.T("projects.flow.why.stale_artifact").Contains("{0}", StringComparison.Ordinal), "a changed artifact is named");
            True(w.Pvm.BlockedText("stale:node:n1").Contains("n1", StringComparison.Ordinal), "a stale node is named");
            True(w.Pvm.BlockedText("waiting_permission:tool:leaf.dsp-engine").Contains("leaf.dsp-engine", StringComparison.Ordinal), "the tool a role lacks is named");
            foreach (string reason in new[] { "waiting_permission:project", "waiting_permission:guest", "stale:checkpoint", "lease_held", "not_addressed" })
                True(!w.Pvm.BlockedText(reason).StartsWith("projects.", StringComparison.Ordinal) && !w.Pvm.BlockedText(reason).Contains(reason, StringComparison.Ordinal),
                    "said in words: " + reason);
        }
        finally { S612Close(w); }
    }

    // ------------------------------------------------------------------ T349 取消 run (G6 A)

    private static void T349FlowCancel()
    {
        var w = S612Open();
        try
        {
            var page = w.Page;
            S69Click(page, WorkflowView.Names.CancelRun);
            True(S69Text(page, WorkflowView.Names.AskText) == w.Vm.T("projects.flow.ask.cancel"), "asks first");
            S69Click(page, WorkflowView.Names.No);
            Eq("running", w.Seed.Orch.GetRun(S69Me, w.Flow.Run.Id).Value.State, "不要: still running");
            S69Click(page, WorkflowView.Names.CancelRun);
            S69Click(page, WorkflowView.Names.Yes);
            Eq("cancelled", w.Seed.Orch.GetRun(S69Me, w.Flow.Run.Id).Value.State, "cancelled in the store");
            Eq(w.Vm.T("projects.flow.done.cancel"), w.Pvm.Message, "said");
            foreach (string name in new[] { WorkflowView.Names.Handoff, WorkflowView.Names.CancelRun, WorkflowView.Names.Restart, WorkflowView.Names.Advance })
                True(!Named<Button>(page, name).IsEffectivelyEnabled, name + " is off on a cancelled run");
        }
        finally { S612Close(w); }
    }

    // ------------------------------------------------------------------ T350 從這個節點重新開始 (G6 A)

    private static void T350FlowRestart()
    {
        var w = S612Open();
        try
        {
            var page = w.Page;
            True(!Named<Button>(page, WorkflowView.Names.Restart).IsEffectivelyEnabled, "no node chosen: off");
            S69Select(page, WorkflowView.Names.Nodes, 1);
            Pump(() => w.Pvm.FlowNode == "n2");
            var old = w.Seed.Orch.GetRun(S69Me, w.Flow.Run.Id).Value.Nodes.First(n => n.NodeId == "n2").Task;
            S69Click(page, WorkflowView.Names.Restart);
            string ask = S69Text(page, WorkflowView.Names.AskText);
            True(ask.Contains("n2, n3", StringComparison.Ordinal), "lists what goes along: " + ask);
            S69Click(page, WorkflowView.Names.Yes);
            Eq(w.Vm.T("projects.flow.done.restart"), w.Pvm.Message, "said");
            var trace = w.Seed.Orch.Trace(S69Me, w.Flow.Run.Id).Value;
            True(trace.Any(t => t.Task == old && t.Replaced), "the old task is kept, replaced");
            S69Select(page, WorkflowView.Names.Nodes, 1);
            Pump(() => w.Pvm.FlowNode == "n2");
            True(S69Text(page, WorkflowView.Names.Trace).Contains(w.Vm.T("projects.flow.trace.replaced").Trim(), StringComparison.Ordinal), "and shown as replaced");
        }
        finally { S612Close(w); }
    }

    // ------------------------------------------------------------------ T351 繼續: only the owner (G6 A)

    private static void T351FlowAdvance()
    {
        HandoffInfo? h = null;
        var w = S612Open((seed, _, flow) => h = seed.Orch.CreateHandoff(S612AgentA, flow.Run.Id).Value);
        try
        {
            var page = w.Page;
            True(!Named<Button>(page, WorkflowView.Names.Advance).IsEffectivelyEnabled, "agent-a owns it, a handoff is open: off");
            S612Accept(w, h!.Id);
            True(Named<Button>(page, WorkflowView.Names.Advance).IsEffectivelyEnabled, "now the local person owns it: on");
            True(!S69Text(page, WorkflowView.Names.Head).Contains(w.Vm.T("projects.flow.head.not_owner"), StringComparison.Ordinal), "no longer says who may");
            S69Click(page, WorkflowView.Names.Advance);
            Eq(w.Vm.T("projects.flow.done.advance"), w.Pvm.Message, "繼續 asked the orchestrator");
            Eq("pending", w.Seed.Orch.GetRun(S69Me, w.Flow.Run.Id).Value.Nodes.First(n => n.NodeId == "n3").Status, "n3 still waits for n2");
            w.Seed.Orch.CreateHandoff(S69Me, w.Flow.Run.Id);
            S69Click(page, ProjectsPage.Names.Rename);
            True(!Named<Button>(page, WorkflowView.Names.Advance).IsEffectivelyEnabled, "the owner, with a handoff open: off");
            True(S69Text(page, WorkflowView.Names.Head).Contains(w.Vm.T("projects.flow.head.open"), StringComparison.Ordinal), "and the page says why");
        }
        finally { S612Close(w); }
    }

    // ------------------------------------------------------------------ T352 roles (G7 A)

    private static void T352FlowRoles()
    {
        var w = S612Open();
        try
        {
            var page = w.Page;
            string roles = S612Texts(page, WorkflowView.Names.Roles);
            True(roles.Contains("translator", StringComparison.Ordinal) && roles.Contains("worker", StringComparison.Ordinal), "the roles: " + roles);
            True(!Named<Control>(page, WorkflowView.Names.RolePanel).IsVisible, "the new role panel is closed");
            S69Click(page, WorkflowView.Names.NewRole);
            True(Named<Control>(page, WorkflowView.Names.RolePanel).IsVisible, "新增角色 opens it");
            var boxes = Named<StackPanel>(page, WorkflowView.Names.RoleTools).Children.OfType<CheckBox>().ToList();
            True(boxes.Select(b => (string)b.Tag!).SequenceEqual(w.Pvm.ToolCatalog.Select(t => t.ToolId)), "one box per tool of the catalog");
            Named<TextBox>(page, WorkflowView.Names.RoleName).Text = "Bad Name";
            boxes.First(b => (string)b.Tag! == StandardTools.NoteExport).IsChecked = true;
            S69Click(page, WorkflowView.Names.RoleGo);
            Eq(w.Vm.T("projects.error.name_invalid"), w.Pvm.Message, "a bad name is refused");
            True(Named<Control>(page, WorkflowView.Names.RolePanel).IsVisible, "the panel stays open");
            Named<TextBox>(page, WorkflowView.Names.RoleName).Text = "proofreader";
            Named<TextBox>(page, WorkflowView.Names.RoleSummary).Text = "校對";
            S69Click(page, WorkflowView.Names.RoleGo);
            Eq(w.Vm.T("projects.flow.done.role"), w.Pvm.Message, "made");
            var made = w.Seed.Orch.ListProfiles(S69Me, w.P.Id).Value.Single(p => p.Name == "proofreader");
            Eq(StandardTools.NoteExport, made.Tools.Single(), "with the ticked tool");
            Eq("local-user", made.CreatedBy, "by the local person");
            int i = w.Pvm.Roles.Select((r, k) => (r, k)).First(x => x.r.Id == made.Id).k;
            S69Select(page, WorkflowView.Names.Roles, i);
            S69Click(page, WorkflowView.Names.DisableRole);
            True(S69Text(page, WorkflowView.Names.AskText).Contains("proofreader", StringComparison.Ordinal), "asks first");
            S69Click(page, WorkflowView.Names.Yes);
            True(w.Seed.Orch.ListProfiles(S69Me, w.P.Id).Value.Single(p => p.Id == made.Id).Disabled, "disabled in the store");
            Eq(3, w.Pvm.Roles.Count, "still listed");
            True(S612Texts(page, WorkflowView.Names.Roles).Contains("proofreader" + w.Vm.T("projects.flow.role.disabled"), StringComparison.Ordinal), "as disabled");
            True(w.Pvm.AcceptRoles.All(c => c.Profile != made.Id), "a disabled role is not offered for 接手");
            True(_maxUiSlice < 1.5, "the GUI never stopped for 1.5 s: " + _maxUiSlice);
        }
        finally { S612Close(w); }
    }

    // ------------------------------------------------------------------ --seed-workflow <folder> (G9 A)

    /// <summary>Makes a demo folder for the user's own check: <paramref name="folder"/> must be a new (or empty) full path,
    /// never the real <c>%LOCALAPPDATA%\Leaf</c> or <c>%APPDATA%\DuplexScanPDF</c>. Its <c>leaf</c> folder gets project
    /// 工作流程示範 with two runs: one handed over to anyone (taken over on the page), one handed over to agent-b (the page
    /// says why it cannot be taken over). Open it with <c>DSP_SHELL_DATA=&lt;folder&gt;</c>.</summary>
    private static int SeedWorkflow(string folder)
    {
        if (!Path.IsPathFullyQualified(folder))
        {
            Console.Error.WriteLine("--seed-workflow needs a full path.");
            return 2;
        }
        string full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
        foreach (string guarded in new[]
                 {
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Leaf"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DuplexScanPDF"),
                     // S6.20 (R5 A): the Leaf Studio folders
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Leaf Studio"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Leaf Studio"),
                 })
        {
            string g = Path.GetFullPath(guarded).TrimEnd(Path.DirectorySeparatorChar);
            if (full.Equals(g, StringComparison.OrdinalIgnoreCase) || full.StartsWith(g + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || g.StartsWith(full + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine("--seed-workflow refuses the real user data folder: " + guarded);
                return 2;
            }
        }
        if (File.Exists(full) || (Directory.Exists(full) && Directory.EnumerateFileSystemEntries(full).Any()))
        {
            Console.Error.WriteLine("--seed-workflow needs a new or empty folder: " + full);
            return 2;
        }
        string leaf = Path.Combine(full, "leaf");
        Directory.CreateDirectory(leaf);
        string temp = Path.Combine(full, "temp");
        Directory.CreateDirectory(temp);
        ProjectId project;
        using (var service = WorkspaceService.Open(leaf, temp).Value)
        {
            var ws = service.CreateWorkspace("示範").Value;
            project = service.CreateProject(ws.Id, null, "工作流程示範").Value.Id;
        }
        using (var seed = new S69Seed(leaf))
        {
            seed.Reg.Grant(S69Me, project, S69Worker, GrantAccess.Edit, DateTimeOffset.UtcNow.AddYears(1));
            var first = S612Build(seed, project);
            seed.Orch.CreateHandoff(S612AgentA, first.Run.Id);
            var second = S612Build(seed, project, "-2");
            seed.Orch.CreateHandoff(S612AgentA, second.Run.Id, "agent-b");
        }
        Console.WriteLine("Made the demo Leaf folder: " + leaf);
        Console.WriteLine("Open the app with DSP_SHELL_DATA set to: " + full);
        return 0;
    }
}
