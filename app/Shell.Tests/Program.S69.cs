extern alias leafcore;

using System.Text;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Projects;
using leafcore::Leaf.Agents;
using leafcore::Leaf.Artifacts;
using leafcore::Leaf.Blocks;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Registry;
using leafcore::Leaf.Search;
using leafcore::Leaf.Tasks;
using leafcore::Leaf.Tools;
using leafcore::Leaf.Worker;
using leafcore::Leaf.Workspace;
using EN = DuplexScanPDF.Shell.UI.Explorer.ExplorerPage.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.9 T311-T322 (spec 4.3): the 專案 page in the real shell (headless), on a database in a temporary
/// folder given through <see cref="ShellServices.LeafBase"/>. What the page only shows (tasks in each state, a run, a
/// handoff) is made through the Leaf core on a second connection, as the local person and a granted worker.</summary>
internal static partial class Program
{
    private static readonly ActorContext S69Me = WorkspaceService.LocalUser;
    private static readonly ActorContext S69Worker = ActorContext.Create("worker-1", ActorType.ServiceWorker).Value;

    /// <summary>The shell with the 專案 page's Leaf folder <paramref name="leafBase"/> (null = none given).</summary>
    private static (Window Window, ShellViewModel Vm, ShellView View) OpenS69(string? leafBase, Action<string>? openInSystem = null,
        Func<string, LocalWorker?>? worker = null, string? shellData = null, UI.Explorer.IRecycleBin? bin = null,
        Func<DuplexScanPDF.Notes.Engine.IPdfEngine?>? searchEngine = null, string? previewData = null)
    {
        string shell = shellData ?? NewDir("s69-shell");
        var services = Services(NotesEnv([], out _), shell, openInSystem: openInSystem);
        services = new ShellServices
        {
            Records = services.Records, OpenInSystem = services.OpenInSystem, Notes = services.Notes, Camera = services.Camera,
            RestoreCameraTempRoot = services.RestoreCameraTempRoot, Settings = services.Settings, LocateAlgo = services.LocateAlgo,
            AlgoSessionBase = services.AlgoSessionBase, AlgoStartDelay = null, HandwritingUserData = services.HandwritingUserData,
            CreateNotes = services.CreateNotes, EngineStatus = services.EngineStatus,
            LeafBase = leafBase, TempRoot = NewDir("s69-temp"), LocalWorker = worker, SearchEngine = searchEngine,
            RecycleBin = bin ?? new S621Bin(NewDir("s69-bin")),          // never Windows' real one
            PreviewData = previewData,          // VW0b: a test folder, or memory only
        };
        return Open(services);
    }

    /// <summary>Shows the 專案 page and waits until it opened the database (or said why not) and read everything.</summary>
    private static (ProjectsPage Page, ProjectsViewModel Vm) ShowProjects(ShellViewModel vm, ShellView view)
    {
        vm.Navigate(ShellViewModel.ProjectsKey);
        Pump(() => vm.Projects is { } p && (p.IsOpen || p.Error is not null) && !p.Busy);
        var page = (ProjectsPage)view.CurrentPage!;
        return (page, vm.Projects!);
    }

    /// <summary>Clicks a button of the page and waits for the page's work to finish.</summary>
    private static void S69Click(ProjectsPage page, string name)
    {
        var b = Named<Button>(page, name);
        True(b.IsEffectivelyEnabled, name + " is enabled");
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(() => !page.ViewModel.Busy);
        Pump(() => !page.ViewModel.Busy);
    }

    private static void S69Name(ProjectsPage page, string text) => Named<TextBox>(page, ProjectsPage.Names.NameBox).Text = text;

    /// <summary>Selects row <paramref name="index"/> of a list of the page and waits.</summary>
    private static void S69Select(ProjectsPage page, string list, int index)
    {
        Named<ListBox>(page, list).SelectedIndex = index;
        Pump(() => !page.ViewModel.Busy);
        Pump(() => !page.ViewModel.Busy);
    }

    private static int S69TreeIndex(ProjectsViewModel vm, string name) =>
        vm.Rows.Select((r, i) => (r, i)).First(x => (x.r.Project?.Name ?? x.r.Workspace.Name) == name).i;

    private static string S69Text(ProjectsPage page, string name) => Named<TextBlock>(page, name).Text ?? "";

    /// <summary>The same database through the Leaf core's own stores (a second connection).</summary>
    private sealed class S69Seed : IDisposable
    {
        public readonly ProjectRegistry Reg;
        public readonly ArtifactStore Art;
        public readonly TaskStore Tasks;
        public readonly Orchestrator Orch;
        public readonly ToolBus Bus;

        public S69Seed(string leafBase)
        {
            Reg = ProjectRegistry.Open(Path.Combine(leafBase, "catalog", "leaf.sqlite")).Value;
            Art = ArtifactStore.Create(Reg, leafBase).Value;
            Tasks = TaskStore.Create(Reg, Art).Value;
            var notes = NoteStore.Create(Reg, Art, Tasks).Value;
            var search = SearchIndex.Create(Reg).Value;
            var catalog = StandardTools.Catalog();
            var d = ToolDescriptor.Create("test.extract", "1.0.0", RiskTier.Low, [ToolPermission.Read, ToolPermission.Create], "cpu", Idempotency.Safe, 60).Value;
            var m = new ToolManifest(d, new InputSchema(1, 1, null, []), new OutputSchema(1, ["text/plain"], 1 << 20, false), new DataHandling(), "test tool");
            if (!catalog.Register(m, new S69Fake()).Ok) throw new InvalidOperationException("fake tool");
            if (!catalog.Register(S613Manifest("test.review", review: true), new S69Fake()).Ok) throw new InvalidOperationException("fake review tool");
            Bus = ToolBus.Create(Reg, Art, Tasks, notes, search, catalog, Path.Combine(leafBase, "seed-work")).Value;
            Orch = Orchestrator.Create(Reg, Art, Tasks, Bus).Value;
        }

        public ArtifactInfo Text(ProjectId p, string name, string text)
        {
            var staged = Art.Stage(S69Me, p, new StageRequest(name, "text/plain", new MemoryStream(Encoding.UTF8.GetBytes(text)))).Value;
            return Art.Finalize(S69Me, staged.Id, false).Value;
        }

        public TaskInfo Ready(ProjectId p, string type)
        {
            var t = Tasks.CreateTask(S69Me, p, new TaskRequest(type, [new StepRequest("test.extract")], Idempotency.Safe)).Value;
            return Tasks.MakeReady(S69Me, t.Id, t.Revision).Value;
        }

        public Lease Claim(TaskInfo t) => Tasks.Claim(S69Worker, t.Id, Tasks.GetTask(S69Me, t.Id).Value.Revision).Value;

        public void Dispose() => Reg.Dispose();
    }

    private sealed class S69Fake : IToolAdapter
    {
        public ToolOutcome Run(ToolRun r) => ToolOutcome.Done(new ToolOutput("out.txt", "text/plain", Encoding.UTF8.GetBytes("x")));
    }

    /// <summary>A workspace "W" with project "P" made on the page, the worker granted on P.</summary>
    private static ProjectInfo S69Project(ProjectsPage page, ProjectsViewModel pvm, S69Seed seed)
    {
        S69Name(page, "W");
        S69Click(page, ProjectsPage.Names.NewWorkspace);
        S69Select(page, ProjectsPage.Names.Tree, S69TreeIndex(pvm, "W"));
        S69Name(page, "P");
        S69Click(page, ProjectsPage.Names.NewProject);
        var p = pvm.Rows.First(r => r.Project?.Name == "P").Project!;
        seed.Reg.Grant(S69Me, p.Id, S69Worker, GrantAccess.Edit, DateTimeOffset.UtcNow.AddYears(1));
        return p;
    }

    // ------------------------------------------------------------------ T311 the nav entry and when the database opens (W2 A)

    private static void T311ProjectsNav()
    {
        string leaf = Path.Combine(NewDir("s69-leaf"), "Leaf");
        string db = Path.Combine(leaf, "catalog", "leaf.sqlite");
        var (window, vm, view) = OpenS69(leaf);
        try
        {
            True(vm.Nav.Any(n => n.Key == ShellViewModel.ProjectsKey), "專案 is in the navigation bar");
            Eq("專案", vm.Nav.First(n => n.Key == ShellViewModel.ProjectsKey).Label, "its Chinese name");
            foreach (var key in new[] { ShellViewModel.Home, ShellViewModel.HistoryKey, ShellViewModel.HelpKey, ShellViewModel.SettingsKey })
            {
                vm.Navigate(key);
                Pump(() => true);
            }
            True(vm.Projects is null, "the 專案 page's model is made only when the page is first shown");
            System.Threading.Thread.Sleep(300);   // give a stray background open the time to show up
            Pump(() => true);
            True(!File.Exists(db) && !Directory.Exists(leaf), "starting and the other pages never touch the Leaf folder");
            var (page, pvm) = ShowProjects(vm, view);
            True(pvm.IsOpen && pvm.Error is null, "the page opened the database");
            True(File.Exists(db), "the first visit made catalog\\leaf.sqlite");
            True(Named<TextBlock>(page, ProjectsPage.Names.Empty).IsVisible, "an empty database says how to start");
            vm.Navigate(ShellViewModel.Home);
            Pump(() => true);
            var (_, again) = ShowProjects(vm, view);
            True(ReferenceEquals(pvm, again), "the page keeps its state");
        }
        finally { Close(window, vm); }
        True(File.Exists(db), "the database stays after closing");
    }

    // ------------------------------------------------------------------ T312 the tree: create, rename, archive (W5 A)

    private static void T312ProjectsTree()
    {
        string leaf = NewDir("s69-leaf");
        var (window, vm, view) = OpenS69(leaf);
        try
        {
            var (page, pvm) = ShowProjects(vm, view);
            S69Name(page, "我的工作區");
            S69Click(page, ProjectsPage.Names.NewWorkspace);
            Eq("我的工作區", pvm.Rows.Single().Text, "the workspace is in the tree");
            S69Select(page, ProjectsPage.Names.Tree, 0);
            S69Name(page, "論文");
            S69Click(page, ProjectsPage.Names.NewProject);
            S69Select(page, ProjectsPage.Names.Tree, S69TreeIndex(pvm, "論文"));
            S69Name(page, "第一章");
            S69Click(page, ProjectsPage.Names.NewSub);
            Eq("我的工作區,論文,第一章", string.Join(",", pvm.Rows.Select(r => r.Text)), "workspace, project, subproject");
            Eq("0,1,2", string.Join(",", pvm.Rows.Select(r => r.Depth)), "indented by depth");
            True(Named<Control>(page, ProjectsPage.Names.Row(ProjectsPage.Names.Tree, 2)) is not null, "the rows are named");

            S69Select(page, ProjectsPage.Names.Tree, S69TreeIndex(pvm, "論文"));
            S69Name(page, "論文（改）");
            S69Click(page, ProjectsPage.Names.Rename);
            True(pvm.Rows.Any(r => r.Text == "論文（改）"), "renamed");
            Eq(vm.T("projects.done.rename"), S69Text(page, ProjectsPage.Names.Message), "the page says so");
            Eq("論文（改）", S69Text(page, ProjectsPage.Names.Title), "the middle column shows the project");
            S69Name(page, "");
            S69Click(page, ProjectsPage.Names.Rename);
            Eq(vm.T("projects.error.name_invalid"), S69Text(page, ProjectsPage.Names.Message), "an empty name is refused in the page's words");

            S69Click(page, ProjectsPage.Names.Archive);
            Eq("我的工作區", string.Join(",", pvm.Rows.Select(r => r.Text)), "the archived project and its subproject are hidden");
            Named<CheckBox>(page, ProjectsPage.Names.ShowArchived).IsChecked = true;
            Pump(() => !pvm.Busy);
            Pump(() => !pvm.Busy);
            True(pvm.Rows.Any(r => r.Text == "論文（改）" + vm.T("projects.archived.mark")), "shown with 顯示封存的, marked");
            S69Select(page, ProjectsPage.Names.Tree, pvm.Rows.Select((r, i) => (r, i)).First(x => x.r.Project?.Archived == true).i);
            True(Named<Button>(page, ProjectsPage.Names.Unarchive).IsVisible && !Named<Button>(page, ProjectsPage.Names.Archive).IsVisible, "取消封存 instead of 封存");
            S69Click(page, ProjectsPage.Names.Unarchive);
            True(pvm.Rows.Any(r => r.Text == "論文（改）"), "unarchived");
        }
        finally { Close(window, vm); }
    }

    // ------------------------------------------------------------------ T313 移到…

    private static void T313ProjectsMove()
    {
        string leaf = NewDir("s69-leaf");
        var (window, vm, view) = OpenS69(leaf);
        try
        {
            var (page, pvm) = ShowProjects(vm, view);
            S69Name(page, "W");
            S69Click(page, ProjectsPage.Names.NewWorkspace);
            foreach (var name in new[] { "A", "B" })
            {
                S69Select(page, ProjectsPage.Names.Tree, S69TreeIndex(pvm, "W"));
                S69Name(page, name);
                S69Click(page, ProjectsPage.Names.NewProject);
            }
            S69Select(page, ProjectsPage.Names.Tree, S69TreeIndex(pvm, "A"));
            S69Name(page, "A1");
            S69Click(page, ProjectsPage.Names.NewSub);
            S69Select(page, ProjectsPage.Names.Tree, S69TreeIndex(pvm, "A"));
            var combo = Named<ComboBox>(page, ProjectsPage.Names.MoveChoices);
            var choices = combo.ItemsSource!.Cast<MoveChoice>().ToList();
            Eq(vm.T("projects.move.top") + ",B", string.Join(",", choices.Select(c => c.Text)), "A can go to the top or under B: not under itself or A1");
            combo.SelectedItem = choices.Single(c => c.Text == "B");
            S69Click(page, ProjectsPage.Names.Move);
            Eq("W,B,A,A1", string.Join(",", pvm.Rows.Select(r => r.Text)), "A and its subproject under B");
            Eq("0,1,2,3", string.Join(",", pvm.Rows.Select(r => r.Depth)), "depths after the move");
            S69Click(page, ProjectsPage.Names.Move);
            Eq(vm.T("projects.need.target"), S69Text(page, ProjectsPage.Names.Message), "no choice, no move");
        }
        finally { Close(window, vm); }
    }

    // ------------------------------------------------------------------ T314 the file list (W6 A)

    private static void T314ProjectsFiles()
    {
        string leaf = NewDir("s69-leaf"), folder = NewDir("s69-files");
        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
        Directory.CreateDirectory(Path.Combine(folder, "sub"));
        File.WriteAllText(Path.Combine(folder, "sub", "b.pdf"), "%PDF-1.4 b");
        var opened = new List<string>();
        var (window, vm, view) = OpenS69(leaf, opened.Add);
        try
        {
            var (page, pvm) = ShowProjects(vm, view);
            using var seed = new S69Seed(leaf);
            S69Project(page, pvm, seed);
            page.PickFolder = () => Task.FromResult<string?>(folder);
            S69Click(page, ProjectsPage.Names.AddFolder);
            Eq(vm.T("projects.done.folder"), S69Text(page, ProjectsPage.Names.Message), "the folder was added");
            Eq("sub,a.txt", string.Join(",", pvm.Listing!.Entries.Select(e => e.Name)), "folders first, then files");
            Eq(folder, pvm.Files.Folder, "at the top of the folder");
            S610SelectFiles(page, "sub");
            True(!S621Has(page, EN.Action("source")), "a folder cannot be registered");
            S628Act(page, "open");
            Eq("sub\\b.pdf", pvm.Listing!.Entries.Single().RelativePath, "opening a folder enters it");
            Eq(Path.Combine(folder, "sub"), Named<StackPanel>(page, EN.Crumbs).Children.OfType<Button>().Last(b => b.Tag is string).Tag, "the address shows where");
            S628Click(page, EN.Up);
            Eq(("", "projects"), (pvm.Listing!.RelativePath, vm.CurrentKey), "上一層 goes back to the top");
            S610SelectFiles(page, "a.txt");
            S628Act(page, "open");
            S683eInBench(vm, Path.Combine(folder, "a.txt"), opened, ShellViewModel.ProjectsKey);          // S6.83e (Q1 A): in the 工作台, not Windows
            S628Click(page, EN.Up);
            Pump(() => vm.Explorer is { Loading: false });
            Eq(("explorer", Path.GetDirectoryName(folder)), (vm.CurrentKey, vm.Explorer!.Folder), "above the top is the ordinary files view");
            Eq(folder, pvm.Files.Folder, "the project view never shows it");
        }
        finally { Close(window, vm); }
    }

    // ------------------------------------------------------------------ T315 registering a source, then the sources tab

    private static void T315ProjectsSource()
    {
        string leaf = NewDir("s69-leaf"), folder = NewDir("s69-files");
        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
        string before = Sha(Path.Combine(folder, "a.txt"));
        var opened = new List<string>();
        var (window, vm, view) = OpenS69(leaf, opened.Add);
        try
        {
            var (page, pvm) = ShowProjects(vm, view);
            using var seed = new S69Seed(leaf);
            var p = S69Project(page, pvm, seed);
            page.PickFolder = () => Task.FromResult<string?>(folder);
            S69Click(page, ProjectsPage.Names.AddFolder);
            S610SelectFiles(page, "a.txt");
            S628Act(page, "source");
            Eq(string.Format(CultureInfo.CurrentCulture, vm.T("explorer.source.done"), 1), S628Said(page), "registered");
            Eq(before, Sha(Path.Combine(folder, "a.txt")), "the file is not changed");
            seed.Text(p.Id, "結果.txt", "made");
            Named<RadioButton>(page, ProjectsPage.Names.TabSources).IsChecked = true;
            Pump(() => true);
            S69Click(page, ProjectsPage.Names.Rename);   // any action reads the columns again; the name box holds "P"
            True(Named<ListBox>(page, ProjectsPage.Names.Sources).IsEffectivelyVisible, "the sources tab is shown");
            Eq(1, pvm.Content!.Sources.Count, "the source is listed");
            Eq(1, pvm.Content.Artifacts.Count, "and the artifact");
            True(S69Text(page, ProjectsPage.Names.Overview).Contains('1'), "the overview counts them");
            S69Select(page, ProjectsPage.Names.Sources, 1);
            S69Click(page, ProjectsPage.Names.OpenSource);
            True(opened.Count == 1 && Path.GetFileName(opened[0]) == "結果.txt" && File.ReadAllText(opened[0]) == "made", "an artifact opens as a copy");
            True(!opened[0].StartsWith(leaf, StringComparison.OrdinalIgnoreCase), "never the stored blob");
            Named<RadioButton>(page, ProjectsPage.Names.TabNotes).IsChecked = true;
            Pump(() => true);
            True(Named<ListBox>(page, ProjectsPage.Names.Notes).IsEffectivelyVisible && !Named<ListBox>(page, ProjectsPage.Names.Sources).IsEffectivelyVisible,
                "one tab at a time");
        }
        finally { Close(window, vm); }
    }

    // ------------------------------------------------------------------ T316-T318 the task panel (W7 A, TASK-01, TASK-04)

    /// <summary>Tasks in five states on P: completed, failed, needs review (with an output), cancelled, ready.</summary>
    private static Dictionary<string, TaskInfo> S69Tasks(S69Seed seed, ProjectId p)
    {
        var map = new Dictionary<string, TaskInfo>();
        var done = seed.Ready(p, "done");
        var l1 = seed.Claim(done);
        var out1 = seed.Text(p, "done.txt", "d");
        int seq = seed.Tasks.GetSteps(S69Me, done.Id).Value[0].Sequence;
        seed.Tasks.CompleteStep(S69Worker, l1, seq, [out1.Id]);
        seed.Tasks.Move(S69Worker, l1, TaskState.Verifying);
        map["done"] = seed.Tasks.Move(S69Worker, l1, TaskState.Completed, [out1.Id]).Value;
        var failed = seed.Ready(p, "failed");
        map["failed"] = seed.Tasks.Move(S69Worker, seed.Claim(failed), TaskState.Failed, error: LeafErrors.ToolFailed).Value;
        var review = seed.Ready(p, "review");
        var l3 = seed.Claim(review);
        var out3 = seed.Text(p, "review.txt", "r");
        seed.Tasks.CompleteStep(S69Worker, l3, seed.Tasks.GetSteps(S69Me, review.Id).Value[0].Sequence, [out3.Id]);
        map["review"] = seed.Tasks.Move(S69Worker, l3, TaskState.NeedsReview).Value;
        var bare = seed.Ready(p, "bare");
        map["bare"] = seed.Tasks.Move(S69Worker, seed.Claim(bare), TaskState.NeedsReview).Value;
        map["cancelled"] = seed.Tasks.RequestCancel(S69Me, seed.Ready(p, "cancelled").Id).Value;
        map["ready"] = seed.Ready(p, "ready");
        foreach (var k in map.Keys.ToList()) map[k] = seed.Tasks.GetTask(S69Me, map[k].Id).Value;
        return map;
    }

    private static int S69TaskIndex(ProjectsViewModel pvm, TaskInfo t) => pvm.Work!.Tasks.Select((x, i) => (x, i)).First(x => x.x.Id == t.Id).i;

    private static void T316ProjectsTasks()
    {
        string leaf = NewDir("s69-leaf");
        var (window, vm, view) = OpenS69(leaf);
        try
        {
            var (page, pvm) = ShowProjects(vm, view);
            using var seed = new S69Seed(leaf);
            var p = S69Project(page, pvm, seed);
            var map = S69Tasks(seed, p.Id);
            S69Click(page, ProjectsPage.Names.Rename);
            Eq(map.Count, pvm.Work!.Tasks.Count, "every task listed");
            foreach (var t in pvm.Work.Tasks)
                Eq(seed.Tasks.GetTask(S69Me, t.Id).Value.State, t.State, "the store's state: " + t.TaskType);
            var marks = new[] { TaskState.Completed, TaskState.Failed, TaskState.Cancelled, TaskState.NeedsReview }.Select(WorkStatus.Of).ToList();
            Eq(4, marks.Distinct().Count(), "failed, cancelled, waiting for review and completed have their own marks (TASK-04)");
            var words = new[] { TaskState.Completed, TaskState.Failed, TaskState.Cancelled, TaskState.NeedsReview }.Select(pvm.StateText).ToList();
            Eq(4, words.Distinct().Count(), "and their own words");
            var tasks = Named<ListBox>(page, ProjectsPage.Names.Tasks);
            True(tasks.GetVisualDescendants().OfType<TextBlock>().All(t => t.Text?.IndexOfAny(['✓', '✕', '⊘', '▶', '⏸', '↷', '○']) is null or < 0), "no text symbols left");
            // S6.32 (N5 A): the mark is a picture, the words are still there
            foreach (var t in map.Values)
            {
                var row = Named<Control>(page, ProjectsPage.Names.Row(ProjectsPage.Names.Tasks, S69TaskIndex(pvm, t)));
                string text = string.Join("\n", row.GetVisualDescendants().OfType<TextBlock>().Select(x => x.Text));
                True(row.GetVisualDescendants().OfType<UI.Design.StatusIcon>().Single().Status == WorkStatus.Of(t.State)
                     && text.Contains(t.TaskType, StringComparison.Ordinal) && text.Contains(pvm.StateText(t.State), StringComparison.Ordinal),
                    "row of " + t.TaskType + " shows its mark and state");
            }
            Eq(vm.T("projects.state.completed"), pvm.StateText(map["done"].State), "完成 only when the store says completed");
        }
        finally { Close(window, vm); }
    }

    private static void T317ProjectsTaskDetail()
    {
        string leaf = NewDir("s69-leaf");
        var (window, vm, view) = OpenS69(leaf);
        try
        {
            var (page, pvm) = ShowProjects(vm, view);
            using var seed = new S69Seed(leaf);
            var p = S69Project(page, pvm, seed);
            var map = S69Tasks(seed, p.Id);
            S69Click(page, ProjectsPage.Names.Rename);
            Eq(vm.T("projects.task.none"), S69Text(page, ProjectsPage.Names.Detail), "nothing opened yet");
            S69Select(page, ProjectsPage.Names.Tasks, S69TaskIndex(pvm, map["failed"]));
            string detail = S69Text(page, ProjectsPage.Names.Detail);
            var events = seed.Tasks.GetTaskEvents(S69Me, map["failed"].Id).Value;
            Eq(events.Count, pvm.Detail!.Events.Count, "the whole event timeline");
            foreach (string key in new[] { "projects.task.steps", "projects.task.attempts", "projects.task.events" })
                True(detail.Contains(vm.T(key), StringComparison.Ordinal), "the detail has " + key);
            True(detail.Contains("test.extract", StringComparison.Ordinal), "its step's tool");
            True(detail.Contains("worker-1", StringComparison.Ordinal), "who tried it");
            True(detail.Contains(LeafErrors.ToolFailed.Code, StringComparison.Ordinal), "its error code");
            True(detail.Contains(vm.T("projects.state.failed"), StringComparison.Ordinal), "its state");
        }
        finally { Close(window, vm); }
    }

    private static void T318ProjectsTaskActions()
    {
        string leaf = NewDir("s69-leaf");
        var (window, vm, view) = OpenS69(leaf);
        try
        {
            var (page, pvm) = ShowProjects(vm, view);
            using var seed = new S69Seed(leaf);
            var p = S69Project(page, pvm, seed);
            var map = S69Tasks(seed, p.Id);
            S69Click(page, ProjectsPage.Names.Rename);
            bool Shown(string name) => Named<Button>(page, name).IsVisible;
            bool On(string name) => Named<Button>(page, name).IsEffectivelyEnabled;

            S69Select(page, ProjectsPage.Names.Tasks, S69TaskIndex(pvm, map["done"]));
            True(!Shown(ProjectsPage.Names.Cancel) && !Shown(ProjectsPage.Names.Retry) && !Shown(ProjectsPage.Names.Approve), "a completed task has no action");
            S69Select(page, ProjectsPage.Names.Tasks, S69TaskIndex(pvm, map["ready"]));
            True(Shown(ProjectsPage.Names.Cancel) && !Shown(ProjectsPage.Names.Retry) && !Shown(ProjectsPage.Names.Approve), "a ready task: only 取消");
            S69Select(page, ProjectsPage.Names.Tasks, S69TaskIndex(pvm, map["bare"]));
            True(Shown(ProjectsPage.Names.Approve) && !On(ProjectsPage.Names.Approve) && On(ProjectsPage.Names.Reject), "nothing to approve with: 核准 is off, 退回 on");
            S69Select(page, ProjectsPage.Names.Tasks, S69TaskIndex(pvm, map["review"]));
            True(On(ProjectsPage.Names.Approve), "a reviewable output: 核准 is on");
            S69Click(page, ProjectsPage.Names.Approve);
            Eq(TaskState.Completed, seed.Tasks.GetTask(S69Me, map["review"].Id).Value.State, "approved in the store");
            Eq(vm.T("projects.done.approve"), S69Text(page, ProjectsPage.Names.Message), "the page says so");
            S69Select(page, ProjectsPage.Names.Tasks, S69TaskIndex(pvm, map["failed"]));
            True(Shown(ProjectsPage.Names.Retry), "a failed task: 重試");
            S69Click(page, ProjectsPage.Names.Retry);
            Eq(TaskState.Ready, seed.Tasks.GetTask(S69Me, map["failed"].Id).Value.State, "retried in the store");
            S69Select(page, ProjectsPage.Names.Tasks, S69TaskIndex(pvm, map["ready"]));
            S69Click(page, ProjectsPage.Names.Cancel);
            Eq(TaskState.Cancelled, seed.Tasks.GetTask(S69Me, map["ready"].Id).Value.State, "cancelled in the store");
            S69Select(page, ProjectsPage.Names.Tasks, S69TaskIndex(pvm, map["bare"]));
            S69Click(page, ProjectsPage.Names.Reject);
            Eq(TaskState.Failed, seed.Tasks.GetTask(S69Me, map["bare"].Id).Value.State, "rejected in the store");
            True(page.GetVisualDescendants().OfType<Button>().All(b => b.Name is null || !b.Name.Contains("Create", StringComparison.Ordinal)),
                "no button makes a task");
        }
        finally { Close(window, vm); }
    }

    // ------------------------------------------------------------------ T319 workflow runs and handoffs

    private static void T319ProjectsRuns()
    {
        string leaf = NewDir("s69-leaf");
        var (window, vm, view) = OpenS69(leaf);
        try
        {
            var (page, pvm) = ShowProjects(vm, view);
            using var seed = new S69Seed(leaf);
            var p = S69Project(page, pvm, seed);
            var input = seed.Text(p.Id, "in.txt", "x");
            string plan = "{\"schema\":\"leaf.plan/1\",\"nodes\":[{\"id\":\"one\",\"tool\":\"test.extract\",\"version\":\"1.0.0\",\"inputs\":[\"artifact:"
                          + LeafIds.Format(input.Id) + "\"],\"expect\":{\"outputs\":1}}]}";
            var run = seed.Orch.Start(S69Me, p.Id, Plan.Parse(plan).Value).Value;
            var handoff = seed.Orch.CreateHandoff(S69Me, run.Id).Value;
            S69Click(page, ProjectsPage.Names.Rename);
            Eq(1, pvm.Work!.Runs.Count, "the run is listed");
            Eq(seed.Orch.GetRun(S69Me, run.Id).Value.State, pvm.Work.Runs[0].State, "its state is the orchestrator's");
            string runs = string.Join("\n", Named<ListBox>(page, ProjectsPage.Names.Runs).GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
            True(runs.Contains("one:", StringComparison.Ordinal), "its node is shown");
            Eq(handoff.Id, pvm.Work.Handoffs.Single().Id, "the handoff is listed");
            True(!Named<Button>(page, ProjectsPage.Names.CancelHandoff).IsEffectivelyEnabled, "nothing selected: 取消交接 is off");
            S69Select(page, ProjectsPage.Names.Handoffs, 0);
            True(Named<Button>(page, ProjectsPage.Names.CancelHandoff).IsEffectivelyEnabled, "an open handoff can be cancelled");
            S69Click(page, ProjectsPage.Names.CancelHandoff);
            Eq("cancelled", seed.Orch.GetHandoff(S69Me, handoff.Id).Value.State, "cancelled in the store");
            string shown = string.Join("\n", Named<ListBox>(page, ProjectsPage.Names.Handoffs).GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
            True(shown.Contains(vm.T("projects.handoff.state.cancelled"), StringComparison.Ordinal), "the page shows it cancelled");
        }
        finally { Close(window, vm); }
    }

    // ------------------------------------------------------------------ T320 a database that cannot be opened (W2 A)

    private static void T320ProjectsBroken()
    {
        string leaf = NewDir("s69-leaf");
        string db = Path.Combine(leaf, "catalog", "leaf.sqlite");
        Directory.CreateDirectory(Path.GetDirectoryName(db)!);
        File.WriteAllText(db, "this is not a database, and it must stay as it is");
        string before = Sha(db);
        var (window, vm, view) = OpenS69(leaf);
        try
        {
            var (page, pvm) = ShowProjects(vm, view);
            True(!pvm.IsOpen && pvm.Error is not null, "the page could not open it");
            var error = Named<TextBlock>(page, ProjectsPage.Names.Error);
            True(error.IsVisible && (error.Text ?? "").Contains(db, StringComparison.Ordinal), "the page shows the error and the path");
            True(!(error.Text ?? "").Contains("Exception", StringComparison.Ordinal), "in its own words, not an exception");
            True(!page.GetVisualDescendants().OfType<ListBox>().First(l => l.Name == ProjectsPage.Names.Tree).IsEffectivelyEnabled, "the columns are off");
            Eq(before, Sha(db), "the file is not changed");
            vm.Navigate(ShellViewModel.HistoryKey);
            Pump(() => true);
            Eq(ShellViewModel.HistoryKey, vm.CurrentKey, "the other pages still work");
        }
        finally { Close(window, vm); }
        var (w2, vm2, view2) = OpenS69(null);
        try
        {
            var (page2, pvm2) = ShowProjects(vm2, view2);
            Eq(vm2.T("projects.error.no_folder"), S69Text(page2, ProjectsPage.Names.Error), "no Leaf folder given: the page says so");
            True(!pvm2.IsOpen, "and opens nothing");
        }
        finally { Close(w2, vm2); }
    }

    // ------------------------------------------------------------------ T321 the 2-second reading stops when the page is left (W4 A)

    private static void T321ProjectsPolling()
    {
        string leaf = NewDir("s69-leaf");
        var (window, vm, view) = OpenS69(leaf);
        try
        {
            var (page, pvm) = ShowProjects(vm, view);
            using var seed = new S69Seed(leaf);
            var p = S69Project(page, pvm, seed);
            True(pvm.Polling, "reading while the page is shown");
            var t = seed.Ready(p.Id, "late");
            int before = pvm.PollCount;
            try { Pump(() => pvm.PollCount > before && pvm.Work!.Tasks.Any(x => x.Id == t.Id), 10); }
            catch (TimeoutException) { throw new InvalidOperationException($"polls {pvm.PollCount} (before {before}), polling {pvm.Polling}, busy {pvm.Busy}, tasks {pvm.Work?.Tasks.Count}, project {pvm.Project?.Name}"); }
            True(pvm.Work!.Tasks.Any(x => x.Id == t.Id), "a task made elsewhere shows up without pressing anything");
            vm.Navigate(ShellViewModel.Home);
            Pump(() => true);
            True(!pvm.Polling, "leaving the page stops the reading");
            int stopped = pvm.PollCount;
            var until = DateTime.UtcNow.AddSeconds(ProjectsViewModel.PollInterval.TotalSeconds * 2 + 0.5);
            while (DateTime.UtcNow < until) Pump(() => true);
            Eq(stopped, pvm.PollCount, "no reading while away");
            ShowProjects(vm, view);
            True(pvm.Polling, "coming back starts it again");
        }
        finally { Close(window, vm); }
    }

    // ------------------------------------------------------------------ T322 texts in both languages

    private static void T322ProjectsTexts()
    {
        string root = FindRepo();
        string src = string.Join("\n", Directory.EnumerateFiles(Path.Combine(root, "app", "Dsp.UI", "Projects"), "*.cs").Select(File.ReadAllText));
        var keys = System.Text.RegularExpressions.Regex.Matches(src, "\"(projects\\.[a-z_.]*[a-z_])\"").Select(m => m.Groups[1].Value).ToHashSet();
        keys.Add("nav.projects");
        foreach (var s in Enum.GetValues<TaskState>()) keys.Add("projects.state." + ProjectsViewModel.StateKey(s));
        foreach (var s in new[] { "running", "waiting_review", "blocked", "completed", "failed", "cancelled" }) keys.Add("projects.run.state." + s);
        foreach (var s in new[] { "pending", "ready", "running", "review", "failed", "cancelled", "done", "qa_missing", "stale" }) keys.Add("projects.node." + s);
        foreach (var s in new[] { "open", "accepted", "blocked", "cancelled", "superseded" }) keys.Add("projects.handoff.state." + s);
        foreach (var s in new[] { "staged", "ready", "review", "approved", "failed" }) keys.Add("projects.artifact." + s);
        True(keys.Count > 100, "the keys were found: " + keys.Count);
        foreach (var k in keys)
        {
            string zh = ShellText.Get(ShellText.Zh, k), en = ShellText.Get(ShellText.En, k);
            True(zh != k, "Chinese text for " + k);
            True(en != k && en != zh, "English text for " + k);
        }
        Eq(14, Enum.GetValues<TaskState>().Select(s => ShellText.Get(ShellText.Zh, "projects.state." + ProjectsViewModel.StateKey(s))).Distinct().Count(),
            "every task state has its own words");
        var (window, vm, view) = OpenS69(NewDir("s69-leaf"));
        try
        {
            vm.SetLanguage(ShellText.En);
            Pump(() => true);
            Eq("Projects", vm.Nav.First(n => n.Key == ShellViewModel.ProjectsKey).Label, "English nav entry");
        }
        finally { Close(window, vm); }
    }
}
