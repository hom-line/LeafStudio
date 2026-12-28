extern alias leafcore;

using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Projects;
using leafcore::Leaf.Agents;
using leafcore::Leaf.Artifacts;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Registry;
using leafcore::Leaf.Tasks;
using leafcore::Leaf.Tools;
using leafcore::Leaf.Worker;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.13 T353-T360 (spec _handoff/S6_13_LOCAL_WORKER_ENGINE_SPEC_zh_TW.md B8, B9): the local worker on the
/// 專案 page in the real shell (headless). The worker gets the standard tools and two test tools (its own catalog);
/// tasks are queued through the Leaf core on a second connection (<see cref="S69Seed"/>), as the person or another
/// part of the program would. The engine tool here is the standard one without an engine.</summary>
internal static partial class Program
{
    private sealed record S613World(Window Window, ShellViewModel Vm, ProjectsPage Page, ProjectsViewModel Pvm, S69Seed Seed, ProjectInfo P);

    internal static ToolManifest S613Manifest(string id, bool review = false)
    {
        var d = ToolDescriptor.Create(id, "1.0.0", RiskTier.Low, [ToolPermission.Read, ToolPermission.Create], "cpu", Idempotency.Safe, 60).Value;
        return new ToolManifest(d, new InputSchema(1, 1, null, []), new OutputSchema(1, ["text/plain"], 1 << 20, review), new DataHandling(), "test tool");
    }

    /// <summary>The page's worker: the standard tools, test.extract and test.review, a short poll.</summary>
    private static Func<string, LocalWorker?> S613Worker(Func<string?>? engine = null) => leaf =>
    {
        var catalog = StandardTools.Catalog();
        if (!catalog.Register(S613Manifest("test.extract"), new S69Fake()).Ok || !catalog.Register(S613Manifest("test.review", review: true), new S69Fake()).Ok)
            throw new InvalidOperationException("worker tools");
        return LocalWorker.Create(leaf, catalog, new WorkerOptions { Poll = TimeSpan.FromMilliseconds(100), EngineCheck = engine }).Value;
    };

    /// <summary>The page with project P selected and the worker running (its switch still off).</summary>
    private static S613World S613Open(Func<string?>? engine = null)
    {
        string leaf = NewDir("s613-leaf");
        var (window, vm, view) = OpenS69(leaf, worker: S613Worker(engine));
        var (page, pvm) = ShowProjects(vm, view);
        var seed = new S69Seed(leaf);
        var p = S69Project(page, pvm, seed);
        S69Select(page, ProjectsPage.Names.Tree, S69TreeIndex(pvm, "P"));
        Pump(() => pvm.WorkerHere is not null && pvm.Worker?.Status.State == WorkerState.Idle);
        return new S613World(window, vm, page, pvm, seed, p);
    }

    private static void S613Close(S613World w)
    {
        Close(w.Window, w.Vm);
        w.Seed.Dispose();
    }

    /// <summary>Turns the switch on through the page: check it, then 打開工作程式.</summary>
    private static void S613On(S613World w)
    {
        Named<CheckBox>(w.Page, ProjectsPage.Names.WorkerSwitch).IsChecked = true;
        Pump(() => w.Pvm.AskingWorker && !w.Pvm.Busy);
        S69Click(w.Page, ProjectsPage.Names.WorkerYes);
        Pump(() => w.Pvm.WorkerHere is { Enabled: true });
    }

    /// <summary>A READY tool task queued by the local person in the project.</summary>
    private static TaskInfo S613Queue(S613World w, ProjectId p, string tool, string text = "hello")
    {
        var input = w.Seed.Text(p, "in-" + Guid.NewGuid().ToString("N")[..6] + ".txt", text);
        var t = w.Seed.Bus.Submit(S69Me, p, new ToolTaskRequest("tool", [new ToolStep(tool, "1.0.0", ["artifact:" + LeafIds.Format(input.Id)])])).Value;
        return t.State == TaskState.Ready ? t : w.Seed.Tasks.MakeReady(S69Me, t.Id, t.Revision).Value;
    }

    private static TaskState S613State(S613World w, TaskId id) => w.Seed.Tasks.GetTask(S69Me, id).Value.State;

    private static IReadOnlyList<GrantInfo> S613Grants(S613World w) =>
        [.. w.Seed.Reg.ListGrants(S69Me, w.P.Id).Value.Where(g => g.ActorId == WorkerSwitch.Identity.ActorId)];

    private static IReadOnlyList<ProfileInfo> S613Roles(S613World w) =>
        [.. w.Seed.Orch.ListProfiles(S69Me, w.P.Id).Value.Where(r => r.Name == WorkerSwitch.RoleName)];

    // ------------------------------------------------------------------ T353 the line, and when the worker starts (B2, B8 A)

    private static void T353WorkerLine()
    {
        // Without a worker: the line says so.
        string bare = NewDir("s613-bare");
        var (window0, vm0, view0) = OpenS69(bare);
        try
        {
            var (page0, pvm0) = ShowProjects(vm0, view0);
            True(pvm0.Worker is null, "no worker without a factory");
            Eq(T353Zh("projects.worker.none"), S69Text(page0, ProjectsPage.Names.Worker), "not started");
        }
        finally { Close(window0, vm0); }

        string leaf = NewDir("s613-leaf");
        int made = 0;
        var factory = S613Worker();
        var (window, vm, view) = OpenS69(leaf, worker: l => { made++; return factory(l); });
        try
        {
            Pump(() => true);
            Eq(0, made, "no worker before the 專案 page is shown");
            True(!File.Exists(Path.Combine(leaf, "catalog", "leaf.sqlite")), "no database before the page");
            var (page, pvm) = ShowProjects(vm, view);
            Eq(1, made, "made once, when the database was opened");
            True(pvm.Worker is { Running: true }, "worker thread running");
            Pump(() => pvm.Worker!.Status.State == WorkerState.Idle);
            Pump(() => S69Text(page, ProjectsPage.Names.Worker).StartsWith(T353Zh("projects.worker.idle"), StringComparison.Ordinal), 10);
            var sw = Named<CheckBox>(page, ProjectsPage.Names.WorkerSwitch);
            True(!sw.IsEffectivelyEnabled, "switch off without a project");
            True(!Named<Control>(page, ProjectsPage.Names.WorkerConfirm).IsVisible, "no question shown");
            vm.Navigate(ShellViewModel.Home);
            Pump(() => true);
            var (_, again) = ShowProjects(vm, view);
            Eq(1, made, "not made again on a second visit");
            True(ReferenceEquals(pvm, again), "same page state");
        }
        finally { Close(window, vm); }
    }

    private static string T353Zh(string key) => ShellText.Get(ShellText.Zh, key);

    // ------------------------------------------------------------------ T354 the switch asks first (B3 A)

    private static void T354WorkerAsk()
    {
        var w = S613Open();
        try
        {
            var sw = Named<CheckBox>(w.Page, ProjectsPage.Names.WorkerSwitch);
            True(sw.IsEffectivelyEnabled && sw.IsChecked != true, "switch shown, off");
            Eq(0, S613Grants(w).Count, "no grant yet");
            sw.IsChecked = true;
            Pump(() => w.Pvm.AskingWorker && !w.Pvm.Busy);
            True(Named<Control>(w.Page, ProjectsPage.Names.WorkerConfirm).IsVisible, "the question is shown");
            string ask = S69Text(w.Page, ProjectsPage.Names.WorkerConfirmText);
            foreach (string tool in new[] { StandardTools.DspEngine, StandardTools.NoteExport, StandardTools.ArtifactExport })
                True(ask.Contains(tool, StringComparison.Ordinal), "lists " + tool + ": " + ask);
            True(ask.Contains("不刪檔", StringComparison.Ordinal) && ask.Contains("不連網", StringComparison.Ordinal) && ask.Contains("一年", StringComparison.Ordinal),
                "says what it allows: " + ask);
            Eq(0, S613Grants(w).Count, "asking gives nothing");
            Eq(0, S613Roles(w).Count, "no role while asking");
            S69Click(w.Page, ProjectsPage.Names.WorkerNo);
            Pump(() => !w.Pvm.AskingWorker);
            True(!Named<Control>(w.Page, ProjectsPage.Names.WorkerConfirm).IsVisible, "question gone");
            True(sw.IsChecked != true, "switch back off");
            Eq(0, S613Grants(w).Count, "不要打開 gives nothing");
            Eq(false, w.Pvm.WorkerHere?.Enabled, "still off");
        }
        finally { S613Close(w); }
    }

    // ------------------------------------------------------------------ T355 on and off: the grant and the role (B3 A)

    private static void T355WorkerSwitch()
    {
        var w = S613Open();
        try
        {
            S613On(w);
            var grants = S613Grants(w);
            Eq(1, grants.Count, "one grant");
            var g = grants[0];
            True(g.Access == GrantAccess.Edit && g.ActorType == ActorType.ServiceWorker && !g.Revoked, "an Edit grant for the service worker");
            double days = (g.ExpiresAt - DateTimeOffset.UtcNow).TotalDays;
            True(days > 364 && days < 366, "one year: " + days);
            var roles = S613Roles(w);
            Eq(1, roles.Count, "one role");
            True(!roles[0].Disabled && roles[0].Tools.Contains(StandardTools.DspEngine), "role lists the tools");
            True(S69Text(w.Page, ProjectsPage.Names.WorkerNote).Length > 0, "on until … shown");
            Eq(T353Zh("projects.worker.done.on"), w.Pvm.Message, "said");
            True(Named<CheckBox>(w.Page, ProjectsPage.Names.WorkerSwitch).IsChecked == true, "switch on");

            // On again (a second visit, then turned on once more): nothing doubled.
            S69Click(w.Page, ProjectsPage.Names.Rename);
            Pump(() => w.Pvm.WorkerHere is { Enabled: true });
            var again = w.Pvm.ConfirmWorkerOn();
            Pump(() => again.IsCompleted && !w.Pvm.Busy);
            Eq(T353Zh("projects.worker.done.on"), w.Pvm.Message, "on again: still fine");
            Eq(1, S613Grants(w).Count(x => !x.Revoked), "still one live grant");
            Eq(1, S613Roles(w).Count(r => !r.Disabled), "still one role");

            Named<CheckBox>(w.Page, ProjectsPage.Names.WorkerSwitch).IsChecked = false;
            Pump(() => w.Pvm.WorkerHere is { Enabled: false } && !w.Pvm.Busy);
            True(S613Grants(w).All(x => x.Revoked), "off: revoked");
            True(S613Roles(w).All(r => r.Disabled), "off: role disabled");
            True(w.Seed.Reg.ListGrants(S69Me, w.P.Id).Value.Any(g => g.ActorId == S69Worker.ActorId && !g.Revoked), "other workers' grants untouched");
            Eq(T353Zh("projects.worker.done.off"), w.Pvm.Message, "said off");
            True(!Named<Control>(w.Page, ProjectsPage.Names.WorkerConfirm).IsVisible, "no question for off");
            True(S69Text(w.Page, ProjectsPage.Names.WorkerNote).Length == 0, "note gone");
        }
        finally { S613Close(w); }
    }

    // ------------------------------------------------------------------ T356 a queued task is done (B4 A)

    private static void T356WorkerDone()
    {
        var w = S613Open();
        try
        {
            S613On(w);
            var t = S613Queue(w, w.P.Id, "test.extract");
            Pump(() => S613State(w, t.Id) == TaskState.Completed, 20);
            var calls = w.Seed.Bus.ListCalls(S69Me, w.P.Id).Value;
            True(calls.Any(c => c.Task == t.Id && c.WorkerId == LocalWorker.Identity.ActorId && c.Outcome == "succeeded"), "run by local-worker");
            Pump(() => w.Pvm.Work?.Tasks.Any(x => x.Id == t.Id && x.State == TaskState.Completed) == true, 10);
            Pump(() => S69Text(w.Page, ProjectsPage.Names.Worker).Contains("做完 1 個", StringComparison.Ordinal), 10);
            Eq(0, w.Pvm.Worker!.Status.Failed, "no failure");
        }
        finally { S613Close(w); }
    }

    // ------------------------------------------------------------------ T357 a result to review waits (B4, B7 A)

    private static void T357WorkerReview()
    {
        var w = S613Open();
        try
        {
            S613On(w);
            var t = S613Queue(w, w.P.Id, "test.review");
            Pump(() => S613State(w, t.Id) == TaskState.NeedsReview, 20);
            Thread.Sleep(400);
            Eq(TaskState.NeedsReview, S613State(w, t.Id), "still waiting for a person");
            Pump(() => w.Pvm.Work?.Tasks.Any(x => x.Id == t.Id && x.State == TaskState.NeedsReview) == true && !w.Pvm.Busy, 10);
            int row = w.Pvm.Work!.Tasks.Select((x, i) => (x, i)).First(z => z.x.Id == t.Id).i;
            S69Select(w.Page, ProjectsPage.Names.Tasks, row);
            Pump(() => w.Pvm.Detail?.Task.Id == t.Id);
            True(Named<Control>(w.Page, ProjectsPage.Names.Approve).IsVisible, "the person can approve it");
            Eq(0, w.Pvm.Worker!.Status.Completed, "the worker counted nothing completed");
        }
        finally { S613Close(w); }
    }

    // ------------------------------------------------------------------ T358 only where it was turned on (B3 A)

    private static void T358WorkerOnly()
    {
        var w = S613Open();
        try
        {
            var before = S613Queue(w, w.P.Id, "test.extract");
            Thread.Sleep(700);
            Pump(() => true);
            Eq(TaskState.Ready, S613State(w, before.Id), "switch off: not taken");
            S613On(w);
            Pump(() => S613State(w, before.Id) == TaskState.Completed, 20);
            Named<CheckBox>(w.Page, ProjectsPage.Names.WorkerSwitch).IsChecked = false;
            Pump(() => w.Pvm.WorkerHere is { Enabled: false } && !w.Pvm.Busy);
            var after = S613Queue(w, w.P.Id, "test.extract");
            Thread.Sleep(700);
            Pump(() => true);
            Eq(TaskState.Ready, S613State(w, after.Id), "turned off: not taken");
            Eq<string?>(null, w.Seed.Tasks.GetTask(S69Me, after.Id).Value.LeaseOwner, "no lease");
        }
        finally { S613Close(w); }
    }

    // ------------------------------------------------------------------ T359 the engine is missing (B6, B7, B8 A)

    private static void T359WorkerEngine()
    {
        var w = S613Open(() => "engine_not_found");
        try
        {
            Pump(() => S69Text(w.Page, ProjectsPage.Names.Worker).Contains("engine_not_found", StringComparison.Ordinal), 10);
            True(S69Text(w.Page, ProjectsPage.Names.Worker).Contains("引擎不能用", StringComparison.Ordinal), "says the engine cannot be used");
            S613On(w);
            var staged = w.Seed.Art.Stage(S69Me, w.P.Id, new StageRequest("a.pdf", "application/pdf", new MemoryStream("%PDF-1.4 a"u8.ToArray()))).Value;
            var pdf = w.Seed.Art.Finalize(S69Me, staged.Id, false).Value;
            var plan = new JsonObject
            {
                ["schema"] = "leaf.plan/1",
                ["nodes"] = new JsonArray(new JsonObject
                {
                    ["id"] = "n1", ["tool"] = StandardTools.DspEngine, ["version"] = DspEngineTool.Manifest.Version,
                    ["inputs"] = new JsonArray(JsonValue.Create("artifact:" + LeafIds.Format(pdf.Id))),
                    ["parameters"] = new JsonObject { ["operation"] = "inspect" }, ["expect"] = new JsonObject { ["outputs"] = 1 },
                }),
            };
            var run = w.Seed.Orch.Start(S69Me, w.P.Id, Plan.Parse(plan.ToJsonString()).Value).Value;
            var task = run.Nodes.Single().Task!.Value;
            Pump(() => S613State(w, task) == TaskState.Failed, 20);
            var info = w.Seed.Tasks.GetTask(S69Me, task).Value;
            Eq(LeafErrors.ToolUnavailable.Code, info.ErrorCode, "TOOL_UNAVAILABLE, never a pretend success");
            Pump(() => S69Text(w.Page, ProjectsPage.Names.Worker).Contains(T353Zh("projects.error.tool_unavailable"), StringComparison.Ordinal), 10);
            True(w.Pvm.Worker!.Status.State != WorkerState.Stopped, "the worker goes on");
        }
        finally { S613Close(w); }
    }

    // ------------------------------------------------------------------ T360 closing stops it (B5 A)

    private static void T360WorkerClose()
    {
        Eq(LocalWorker.Identity.ActorId, WorkerSwitch.Identity.ActorId, "one identity");
        Eq(LocalWorker.Identity.Type, WorkerSwitch.Identity.Type, "a service worker");
        Eq(LocalWorker.RoleName, WorkerSwitch.RoleName, "one role name");
        string kit = NewDir("s613-default");
        var made = ShellServices.DefaultLocalWorker(kit);
        True(made is not null && !made.Running, "the default factory makes a worker and does not start it");
        made!.Dispose();

        var w = S613Open();
        var worker = w.Pvm.Worker!;
        True(worker.Running, "running");
        var sw = Stopwatch.StartNew();
        S613Close(w);
        True(sw.Elapsed.TotalSeconds < 5, "closed within 5 s: " + sw.Elapsed.TotalSeconds);
        True(!worker.Running, "worker stopped");
        Eq(WorkerState.Stopped, worker.Status.State, "stopped");
        True(w.Pvm.Worker is null, "page let go of it");
    }
}
