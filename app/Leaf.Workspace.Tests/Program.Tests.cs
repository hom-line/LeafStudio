using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Leaf.Agents;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Tasks;

namespace Leaf.Workspace.Tests;

internal static partial class Program
{
    // ------------------------------------------------------------------ WS1 opening the database (W2, W3 A)

    private static void WS1Open()
    {
        string b = NewDir("base"), t = NewDir("temp");
        string db = Path.Combine(b, "catalog", "leaf.sqlite");
        True(!File.Exists(db), "no database before the first open");
        var s = Ok(WorkspaceService.Open(b, t, TheClock), "first open");
        Eq(db, s.DatabasePath, "the database is catalog\\leaf.sqlite under the base folder");
        True(File.Exists(db), "the first open made the database");
        Eq(Schema.Latest, s.SchemaVersion, "brought up to the latest schema");
        var w = Ok(s.CreateWorkspace("我的工作區"), "a workspace");
        Eq("local-user", w.OwnerId, "the local person owns what it makes");
        s.Dispose();
        Code(LeafErrors.DbError, s.Tree(), "a closed service refuses", "closed");
        using (var again = Ok(WorkspaceService.Open(b, t, TheClock), "second open"))
        {
            var tree = Ok(again.Tree(), "tree after reopening");
            Eq(1, tree.Count, "the workspace is still there");
            Eq(w.Id, tree[0].Workspace.Id, "the same workspace, the same local person");
        }
        // S6.71 (I3 A; the user agreed 2026-12-21): the LOCALAPPDATA variable first (a test kit, this suite), else the known folder
        string? variable = (Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? "").Trim() is { Length: > 0 } v ? Path.GetFullPath(v) : null;
        string local = Path.Combine(variable ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Leaf Studio", "projects");
        Eq(local, WorkspaceService.DefaultBaseFolder(), "the base folder is %LOCALAPPDATA%\\Leaf Studio\\projects, the variable first (S6.71 I3 A; S6.20 R5 A)");
        True(!db.StartsWith(local + "\\", StringComparison.OrdinalIgnoreCase), "the tests never use the real folder");

        string nb = NewDir("newer"), newer = Path.Combine(nb, "catalog", "leaf.sqlite");
        Directory.CreateDirectory(Path.GetDirectoryName(newer)!);
        using (var raw = new Sqlite(newer, create: true))
        {
            raw.Script("CREATE TABLE schema_migrations (version INTEGER PRIMARY KEY, applied_at TEXT NOT NULL); CREATE TABLE future (x);");
            raw.Execute("INSERT INTO schema_migrations VALUES (1, 'x'), (99, 'x')");
        }
        string before = Sha(newer);
        Code(LeafErrors.SchemaTooNew, WorkspaceService.Open(nb, t, TheClock), "a newer database");
        Eq(before, Sha(newer), "the newer database is not changed");
        Code(LeafErrors.RootInvalid, WorkspaceService.Open("relative\\folder", t, TheClock), "a relative base folder");
        Code(LeafErrors.RootInvalid, WorkspaceService.Open(@"\\server\share\Leaf", t, TheClock), "a network base folder");
    }

    // ------------------------------------------------------------------ WS2 the project tree (W5 A)

    private static void WS2Tree()
    {
        var (s, _, _) = Open();
        using var _s = s;
        var w = Ok(s.CreateWorkspace("W"), "workspace");
        var a = Ok(s.CreateProject(w.Id, null, "A"), "A");
        var a1 = Ok(s.CreateProject(w.Id, a.Id, "A1"), "A1");
        var b = Ok(s.CreateProject(w.Id, null, "B"), "B");
        var tree = Ok(s.Tree(), "tree")[0].Projects;
        Eq("A,A1,B", string.Join(",", tree.Select(r => r.Project.Name)), "parents before children, by name");
        Eq("0,1,0", string.Join(",", tree.Select(r => r.Depth)), "depths");

        var renamed = Ok(s.Rename(a.Id, "A 改名", a.Revision), "rename");
        Code(LeafErrors.RevisionConflict, s.Rename(a.Id, "again", a.Revision), "an old revision is a conflict");
        Code(LeafErrors.NameInvalid, s.Rename(a.Id, "", renamed.Revision), "an empty name");

        var targets = Ok(s.MoveTargets(renamed.Id), "move targets of A").Select(p => p.Id).ToList();
        True(!targets.Contains(renamed.Id) && !targets.Contains(a1.Id), "A cannot go under itself or its subproject");
        True(targets.Contains(b.Id), "A can go under B");
        Code(LeafErrors.ProjectCycle, s.Move(renamed.Id, a1.Id, renamed.Revision), "the registry refuses a cycle too");
        var moved = Ok(s.Move(a1.Id, b.Id, a1.Revision), "A1 under B");
        Eq(b.Id, moved.ParentId, "A1's new parent");

        var archived = Ok(s.Archive(b.Id, b.Revision), "archive B");
        Eq("A 改名", string.Join(",", Ok(s.Tree(), "tree")[0].Projects.Select(r => r.Project.Name)), "B and A1 are hidden");
        Eq(3, Ok(s.Tree(includeArchived: true), "tree with archived")[0].Projects.Count, "shown with 顯示封存的");
        Ok(s.Unarchive(b.Id, archived.Revision), "unarchive B");
        Eq(3, Ok(s.Tree(), "tree")[0].Projects.Count, "back in the tree");
        Eq(0, Ok(s.Members(b.Id), "members").Count, "no members added: the owner needs none");
        Eq(0, Ok(s.Grants(b.Id), "grants").Count, "and no grants");
    }

    // ------------------------------------------------------------------ WS3 isolation (PRJ-01)

    private static void WS3Isolation()
    {
        var (s, _, _) = Open();
        using var _s = s;
        var w1 = Ok(s.CreateWorkspace("一"), "workspace 1");
        var w2 = Ok(s.CreateWorkspace("二"), "workspace 2");
        var p1 = Ok(s.CreateProject(w1.Id, null, "同名"), "same name in 1");
        var p2 = Ok(s.CreateProject(w2.Id, null, "同名"), "same name in 2");
        True(p1.Id != p2.Id, "two projects");
        var tree = Ok(s.Tree(), "tree");
        Eq(2, tree.Count, "two workspaces");
        Eq(p1.Id, tree[0].Projects.Single().Project.Id, "workspace 1 has its own");
        Eq(p2.Id, tree[1].Projects.Single().Project.Id, "workspace 2 has its own");
        using var seed = new Seed(s);
        seed.Text(p1.Id, "only-in-1.txt", "one");
        Eq(1, Ok(s.Content(p1.Id), "content 1").Artifacts.Count, "the artifact is in project 1");
        Eq(0, Ok(s.Content(p2.Id), "content 2").Artifacts.Count, "and not in project 2");

        var bw = Ok(seed.Reg.CreateWorkspace(Bob, "bob 的"), "bob's workspace");
        var bp = Ok(seed.Reg.CreateProject(Bob, bw.Id, null, "bob 的專案"), "bob's project");
        Eq(2, Ok(s.Tree(), "tree").Count, "bob's workspace is not shown");
        Code(LeafErrors.RegistryNotFound, s.Content(bp.Id), "bob's project cannot be read");
        Code(LeafErrors.RegistryNotFound, s.Work(bp.Id), "nor its tasks");
        Code(LeafErrors.RegistryNotFound, s.CreateProject(bw.Id, bp.Id, "x"), "nor changed");
    }

    // ------------------------------------------------------------------ WS4 the file list (W6 A)

    private static void WS4Files()
    {
        var (s, _, _) = Open();
        using var _s = s;
        var w = Ok(s.CreateWorkspace("W"), "workspace");
        var p = Ok(s.CreateProject(w.Id, null, "P"), "P");
        string folder = NewDir("files"), outside = NewDir("outside");
        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
        Directory.CreateDirectory(Path.Combine(folder, "sub"));
        File.WriteAllText(Path.Combine(folder, "sub", "b.pdf"), "%PDF-1.4 b");
        File.WriteAllText(Path.Combine(outside, "secret.txt"), "s");
        Junction(Path.Combine(folder, "link"), outside);
        var root = Ok(s.AddFolder(p.Id, folder), "add the folder");
        Eq(RootAccess.Read, root.Access, "read-only by default");
        Eq(1, Ok(s.Content(p.Id), "content").Roots.Count, "the project has the folder");

        var top = Ok(s.Files(root.Id), "the folder");
        Eq("sub,a.txt", string.Join(",", top.Entries.Select(e => e.Name)), "folders first, then files; the link is left out");
        Eq(1, top.LinksHidden, "one link hidden");
        True(top.Entries[0].IsFolder && !top.Entries[1].IsFolder && top.Entries[1].Length == 1, "kinds and sizes");
        var sub = Ok(s.Files(root.Id, "sub"), "the subfolder");
        Eq("sub\\b.pdf", sub.Entries.Single().RelativePath, "paths from the project folder");
        Code(LeafErrors.SourceOutsideRoot, s.Files(root.Id, ".."), "not above the folder");
        Code(LeafErrors.SourceOutsideRoot, s.Files(root.Id, "sub\\..\\.."), "not above it in steps");
        Code(LeafErrors.SourceOutsideRoot, s.Files(root.Id, outside), "not an absolute path");
        Code(LeafErrors.RootReparsePoint, s.Files(root.Id, "link"), "not through a junction");
        Code(LeafErrors.SourceOutsideRoot, s.Files(root.Id, "missing"), "a folder that is not there", "not_a_folder");
        Code(LeafErrors.SourceOutsideRoot, s.Files(root.Id, "a.txt"), "a file is not a folder", "not_a_folder");
        Code(LeafErrors.RegistryNotFound, s.Files(LeafIds.New<RootId>()), "an unknown folder");

        string many = NewDir("many");
        for (int i = 0; i < WorkspaceService.MaxEntries + 5; i++) File.WriteAllText(Path.Combine(many, "f" + i + ".txt"), "");
        var big = Ok(s.Files(Ok(s.AddFolder(p.Id, many), "add many").Id), "a big folder");
        True(big.Truncated && big.Entries.Count == WorkspaceService.MaxEntries, "a big folder is cut off at the limit");
    }

    // ------------------------------------------------------------------ WS5 registering a source

    private static void WS5Source()
    {
        var (s, _, _) = Open();
        using var _s = s;
        var w = Ok(s.CreateWorkspace("W"), "workspace");
        var p = Ok(s.CreateProject(w.Id, null, "P"), "P");
        string folder = NewDir("files");
        Directory.CreateDirectory(Path.Combine(folder, "sub"));
        string file = Path.Combine(folder, "sub", "b.pdf");
        File.WriteAllText(file, "%PDF-1.4 b");
        string before = Sha(file);
        var root = Ok(s.AddFolder(p.Id, folder), "add the folder");
        var src = Ok(s.RegisterSource(p.Id, root.Id, "sub\\b.pdf"), "register");
        Eq(1, src.Version, "version 1");
        Eq("application/pdf", src.MediaType, "media type from the extension");
        Eq(before, src.Sha256, "the SHA-256 of the file");
        Eq(before, Sha(file), "the file is not changed");
        Eq(src.Id, Ok(s.RegisterSource(p.Id, root.Id, "sub\\b.pdf"), "again").Id, "the same content is the same version");
        var listed = Ok(s.Content(p.Id), "content").Sources.Single();
        Eq(src.Id, listed.Source.Id, "listed");
        Eq(root.Path, listed.RootPath, "with its folder");
        Eq(file, Ok(s.SourcePath(src.Id), "source path"), "its full path for opening");
        Code(LeafErrors.SourceOutsideRoot, s.RegisterSource(p.Id, root.Id, "..\\x.pdf"), "not outside the folder");
        Eq("application/octet-stream", WorkspaceService.MediaTypeOf("x.unknown"), "an unknown extension");
    }

    // ------------------------------------------------------------------ WS6 opening an artifact (W8 A)

    private static void WS6OpenArtifact()
    {
        var (s, b, t) = Open();
        using var _s = s;
        var w = Ok(s.CreateWorkspace("W"), "workspace");
        var p = Ok(s.CreateProject(w.Id, null, "P"), "P");
        using var seed = new Seed(s);
        var a = seed.Text(p.Id, "結果.txt", "hello");
        string path = Ok(s.OpenArtifact(a.Id), "open");
        True(path.StartsWith(Path.Combine(t, "Leaf-open") + "\\", StringComparison.OrdinalIgnoreCase), "a copy in the temporary folder");
        True(!path.StartsWith(b + "\\", StringComparison.OrdinalIgnoreCase), "not the stored blob");
        Eq("結果.txt", Path.GetFileName(path), "with the artifact's file name");
        Eq("hello", File.ReadAllText(path), "the same content");
        Eq("hello", File.ReadAllText(Ok(s.OpenArtifact(a.Id), "open again")), "opening again replaces the copy");
        Code(LeafErrors.RegistryNotFound, s.OpenArtifact(LeafIds.New<ArtifactId>()), "an unknown artifact");
    }

    // ------------------------------------------------------------------ WS7 the task list (TASK-01, TASK-04)

    /// <summary>A project with tasks in six states, made through the task store as a granted worker would.</summary>
    private static (ProjectId P, Dictionary<string, TaskInfo> Tasks, Seed Seed, WorkspaceService S) Tasks()
    {
        var (s, _, _) = Open();
        var w = Ok(s.CreateWorkspace("W"), "workspace");
        var p = Ok(s.CreateProject(w.Id, null, "P"), "P");
        var seed = new Seed(s);
        seed.GrantWorker(p.Id);
        var map = new Dictionary<string, TaskInfo>();
        TaskInfo Review(string name)
        {
            var t = seed.NewTask(p.Id, name);
            var lease = seed.Claim(t);
            var output = seed.Text(p.Id, name + ".txt", name);
            int seq = Ok(seed.Tasks.GetSteps(Me, t.Id), "steps")[0].Sequence;
            Ok(seed.Tasks.CompleteStep(Worker, lease, seq, [output.Id]), "step done " + name);
            return Ok(seed.Tasks.Move(Worker, lease, TaskState.NeedsReview), "needs review " + name);
        }
        TaskInfo Fail(string name, Idempotency idem = Idempotency.Safe, int max = 3)
        {
            var t = seed.NewTask(p.Id, name, idem, max);
            return Ok(seed.Tasks.Move(Worker, seed.Claim(t), TaskState.Failed, error: LeafErrors.ToolFailed), "failed " + name);
        }
        map["review"] = Review("review");
        map["reject"] = Review("reject");
        var bare = seed.NewTask(p.Id, "bare");
        map["bare"] = Ok(seed.Tasks.Move(Worker, seed.Claim(bare), TaskState.NeedsReview), "needs review, no output");
        map["failed"] = Fail("failed");
        map["never"] = Fail("never", Idempotency.NeverRetry);
        map["used"] = Fail("used", max: 1);
        map["ready"] = seed.NewTask(p.Id, "ready");
        map["claimed"] = Ok(seed.Tasks.GetTask(Me, seed.NewTask(p.Id, "said.done").Id), "a task whose name says done");
        var running = seed.NewTask(p.Id, "running");
        seed.Claim(running);
        map["running"] = Ok(seed.Tasks.GetTask(Me, running.Id), "running");
        var cancelled = seed.NewTask(p.Id, "cancelled");
        map["cancelled"] = Ok(seed.Tasks.RequestCancel(Me, cancelled.Id), "cancelled");
        return (p.Id, map, seed, s);
    }

    private static void WS7Tasks()
    {
        var (p, map, seed, s) = Tasks();
        using var _seed = seed;
        using var _s = s;
        var work = Ok(s.Work(p), "work");
        Eq(map.Count, work.Tasks.Count, "every task listed");
        Eq(map["cancelled"].Id, work.Tasks[0].Id, "newest first");
        foreach (var t in work.Tasks)
            Eq(Ok(seed.Tasks.GetTask(Me, t.Id), "store").State, t.State, "the state is the store's: " + t.TaskType);
        Eq(TaskState.Ready, work.Tasks.Single(t => t.Id == map["claimed"].Id).State, "a task whose type says done is still ready (TASK-01)");
        var states = work.Tasks.Select(t => t.State).ToHashSet();
        foreach (var st in new[] { TaskState.NeedsReview, TaskState.Failed, TaskState.Ready, TaskState.Running, TaskState.Cancelled })
            True(states.Contains(st), "a task in state " + st);
        var d = Ok(s.TaskDetails(map["review"].Id), "detail");
        Eq(Ok(seed.Tasks.GetTaskEvents(Me, map["review"].Id), "events").Count, d.Events.Count, "the whole event timeline");
        Eq(1, d.Steps.Count, "its step");
        Eq(1, d.Attempts.Count, "its attempt");
        Eq(1, d.Outputs.Count, "its output");
        True(d.Events.Select(e => e.Seq).SequenceEqual(d.Events.Select(e => e.Seq).Order()), "events in order");
        Code(LeafErrors.RegistryNotFound, s.TaskDetails(LeafIds.New<TaskId>()), "an unknown task");
    }

    // ------------------------------------------------------------------ WS8 task actions

    private static void WS8Actions()
    {
        var (p, map, seed, s) = Tasks();
        using var _seed = seed;
        using var _s = s;
        Eq(1, Ok(s.ReviewEvidence(map["review"].Id), "evidence").Count, "approving gives the step's output");
        var approved = Ok(s.Review(map["review"].Id, approve: true), "approve");
        Eq(TaskState.Completed, approved.State, "approved is completed");
        True(approved.Evidence.Count == 1, "with the output as evidence");
        Eq(TaskState.Failed, Ok(s.Review(map["reject"].Id, approve: false), "reject").State, "rejected is failed");
        Code(LeafErrors.EvidenceRequired, s.Review(map["bare"].Id, approve: true), "nothing to approve with", "no_good_output");
        Eq(TaskState.NeedsReview, Ok(seed.Tasks.GetTask(Me, map["bare"].Id), "bare").State, "and nothing changed");
        Code(LeafErrors.TransitionNotAllowed, s.Review(map["ready"].Id, approve: false), "only a task that waits for review");
        // a stale output is no evidence: the page must not offer 核准 with it
        var staleTask = seed.NewTask(p, "stale");
        var staleLease = seed.Claim(staleTask);
        var staleOut = seed.Text(p, "stale.txt", "stale");
        Ok(seed.Tasks.CompleteStep(Worker, staleLease, Ok(seed.Tasks.GetSteps(Me, staleTask.Id), "steps")[0].Sequence, [staleOut.Id]), "stale step done");
        Ok(seed.Tasks.Move(Worker, staleLease, TaskState.NeedsReview), "stale needs review");
        Eq(1, Ok(s.ReviewEvidence(staleTask.Id), "evidence before").Count, "a ready output counts");
        Ok(seed.Art.MarkStale(Me, staleOut.Id), "mark stale");
        Eq(0, Ok(s.ReviewEvidence(staleTask.Id), "evidence after").Count, "a stale output does not count");
        Code(LeafErrors.EvidenceRequired, s.Review(staleTask.Id, approve: true), "a stale output cannot be approved with", "no_good_output");

        Eq(TaskState.Ready, Ok(s.RetryTask(map["failed"].Id), "retry").State, "retried is ready");
        Eq(TaskState.Ready, Ok(s.RetryTask(map["never"].Id), "retry never-retry").State, "a person may retry a never-retry task");
        Code(LeafErrors.TaskRetryNotAllowed, s.RetryTask(map["used"].Id), "no attempts left", "attempts_used");
        Code(LeafErrors.TransitionNotAllowed, s.RetryTask(map["running"].Id), "only a failed task");

        Eq(TaskState.Cancelled, Ok(s.CancelTask(map["ready"].Id), "cancel ready").State, "a ready task is cancelled at once");
        Eq(TaskState.CancelRequested, Ok(s.CancelTask(map["running"].Id), "cancel running").State, "a running one is asked to stop");
        True(!s.CancelTask(map["cancelled"].Id).Ok, "a cancelled task cannot be cancelled again");
        Eq(TaskState.Cancelled, Ok(seed.Tasks.GetTask(Me, map["cancelled"].Id), "store").State, "it stays cancelled");
        Eq(Ok(seed.Tasks.GetTask(Me, map["running"].Id), "store").State, Ok(s.TaskDetails(map["running"].Id), "detail").Task.State, "the page sees the store");
    }

    // ------------------------------------------------------------------ WS9 workflow runs and handoffs

    private static void WS9Workflow()
    {
        var (s, _, _) = Open();
        using var _s = s;
        var w = Ok(s.CreateWorkspace("W"), "workspace");
        var p = Ok(s.CreateProject(w.Id, null, "P"), "P");
        using var seed = new Seed(s);
        seed.GrantWorker(p.Id);
        var input = seed.Text(p.Id, "in.txt", "x");
        var role = Ok(seed.Orch.CreateProfile(Me, p.Id, "extractor", "runs test.extract", ["test.extract"]), "role");
        string plan = "{\"schema\":\"leaf.plan/1\",\"nodes\":[" +
                      "{\"id\":\"one\",\"tool\":\"test.extract\",\"version\":\"1.0.0\",\"inputs\":[\"artifact:" + LeafIds.Format(input.Id) + "\"],\"expect\":{\"outputs\":1}}," +
                      "{\"id\":\"two\",\"tool\":\"test.extract\",\"version\":\"1.0.0\",\"inputs\":[\"node:one:0\"],\"depends_on\":[\"one\"],\"expect\":{\"outputs\":1}}]}";
        var run = Ok(seed.Orch.Start(Me, p.Id, Ok(Plan.Parse(plan), "plan")), "start");
        var lease = Ok(seed.Tasks.ClaimNext(Worker, ["cpu"]), "claim")!;
        Ok(seed.Orch.RunNode(Worker, lease, role.Id), "run node one");
        Ok(seed.Orch.Advance(Me, run.Id), "advance");

        var shown = Ok(s.Run(run.Id), "the run");
        var store = Ok(seed.Orch.GetRun(Me, run.Id), "the orchestrator's run");
        Eq(store.State, shown.State, "the same run state");
        Eq(string.Join(",", store.Nodes.Select(n => n.NodeId + "=" + n.Status)), string.Join(",", shown.Nodes.Select(n => n.NodeId + "=" + n.Status)),
            "the same node states");
        Eq("done", shown.Nodes[0].Status, "node one is done");
        Eq(true, shown.Nodes[0].QaPassed, "with its QA");

        var handoff = Ok(seed.Orch.CreateHandoff(Me, run.Id), "handoff");
        var work = Ok(s.Work(p.Id), "work");
        Eq(1, work.Runs.Count, "one run");
        Eq(handoff.Id, work.Handoffs.Single().Id, "its handoff");
        Eq("open", work.Handoffs[0].State, "open");
        True(work.Handoffs[0].Packet.RequiresNewAuthorization, "the packet carries no permission");
        Eq("cancelled", Ok(s.CancelHandoff(handoff.Id), "cancel").State, "cancelled from the page");
        True(!s.CancelHandoff(handoff.Id).Ok, "a handoff ends once");
        Code(LeafErrors.RegistryNotFound, s.Run(LeafIds.New<RunId>()), "an unknown run");
    }

    // ------------------------------------------------------------------ WS10 the read-only lists (W8 A)

    private static void WS10Lists()
    {
        var (s, _, _) = Open();
        using var _s = s;
        var w = Ok(s.CreateWorkspace("W"), "workspace");
        var p = Ok(s.CreateProject(w.Id, null, "P"), "P");
        using var seed = new Seed(s);
        string folder = NewDir("files"), file = Path.Combine(folder, "a.txt");
        File.WriteAllText(file, "v1");
        var root = Ok(s.AddFolder(p.Id, folder), "folder");
        var v1 = Ok(s.RegisterSource(p.Id, root.Id, "a.txt"), "v1");
        var staged = Ok(seed.Art.Stage(Me, p.Id, new StageRequest("from-a.txt", "text/plain", new MemoryStream(Encoding.UTF8.GetBytes("made")),
            Provenance: [new ProvenanceLink(Relation.ExtractedFrom, v1.Id, null)])), "stage from the source");
        var made = Ok(seed.Art.Finalize(Me, staged.Id, false), "made from v1");
        var plain = seed.Text(p.Id, "plain.txt", "plain");
        var second = Ok(seed.Art.Stage(Me, p.Id, new StageRequest("plain.txt", "text/plain", new MemoryStream(Encoding.UTF8.GetBytes("plain 2")), LogicalId: plain.LogicalId)), "v2 of plain");
        Ok(seed.Art.Finalize(Me, second.Id, false), "finalize v2");
        File.WriteAllText(file, "v2 changed");
        var v2 = Ok(s.RegisterSource(p.Id, root.Id, "a.txt"), "v2");
        Ok(seed.Notes.CreateNote(Me, p.Id, "固定的筆記", Lifecycle.Pinned, new BlockDocument([])), "a note");

        var c = Ok(s.Content(p.Id), "content");
        Eq(v2.Id, c.Sources.Single().Source.Id, "only the latest version of a source");
        Eq(2, c.Sources[0].Source.Version, "version 2");
        Eq(2, c.Artifacts.Count, "one row for each artifact");
        Eq(true, c.Artifacts.Single(a => a.Id == made.Id).Stale, "the artifact from the old version is marked stale");
        Eq(2, c.Artifacts.Single(a => a.LogicalId == plain.LogicalId).Version, "the latest version of an artifact");
        Eq("固定的筆記", c.Notes.Single().Title, "the note");
        Eq(Lifecycle.Pinned, c.Notes[0].Lifecycle, "fixed");
        Eq(1, c.Overview.Roots, "the overview counts the folder");

        // W7, W8 A: the page cannot edit notes, make tasks, run tools or take a handoff over.
        string[] allowed = ["Open", "DefaultBaseFolder", "Dispose", "Tree", "CreateWorkspace", "CreateProject", "Rename", "Move", "Archive", "Unarchive",
            "MoveTargets", "Members", "Grants", "Content", "AddFolder", "Files", "RegisterSource", "OpenArtifact", "SourcePath", "Work", "TaskDetails",
            "CancelTask", "RetryTask", "Review", "ReviewEvidence", "Run", "CancelHandoff"];
        var methods = typeof(WorkspaceService).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName).Select(m => m.Name).Distinct().ToList();
        foreach (var m in methods) True(allowed.Contains(m), "no other command on the service: " + m);
    }

    // ------------------------------------------------------------------ WS11 timings on synthetic data (baseline only)

    private static void WS11Timings()
    {
        var (s, _, _) = Open();
        using var _s = s;
        using var seed = new Seed(s);
        var w = Ok(s.CreateWorkspace("big"), "workspace");
        var first = Ok(s.CreateProject(w.Id, null, "p0000"), "first project");
        for (int i = 1; i < 1000; i++) Ok(seed.Reg.CreateProject(Me, w.Id, i % 10 == 0 ? null : first.Id, "p" + i.ToString("D4")), "project " + i);
        for (int i = 0; i < 1000; i++) seed.NewTask(first.Id, "t" + i);
        double Time(string name, Action a)
        {
            a();
            var times = new List<double>();
            for (int i = 0; i < 5; i++)
            {
                var sw = Stopwatch.StartNew();
                a();
                times.Add(sw.Elapsed.TotalMilliseconds);
            }
            double median = times.Order().ElementAt(2);
            Timings[name] = Math.Round(median, 2);
            Console.WriteLine($"    {name}: median {median:F1} ms");
            return median;
        }
        Time("tree_1000_projects", () => Eq(1000, Ok(s.Tree(), "tree")[0].Projects.Count, "1000 projects"));
        Time("work_1000_tasks", () => Eq(1000, Ok(s.Work(first.Id), "work").Tasks.Count, "1000 tasks"));
        Time("content", () => Ok(s.Content(first.Id), "content"));
        var one = Ok(s.Work(first.Id), "work").Tasks[0];
        Time("task_detail", () => Ok(s.TaskDetails(one.Id), "detail"));
    }

    // ------------------------------------------------------------------ WS12 source scan

    private static void WS12Source()
    {
        string dir = Path.Combine(_repo, "app", "Leaf.Workspace");
        True(Directory.Exists(dir), "the repo is found: " + _repo);
        var files = Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                     && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal)).ToList();
        True(files.Count >= 2, "Leaf.Workspace has its sources");
        string all = string.Join("\n", files.Select(File.ReadAllText));
        string[] network = ["Http" + "Client", "Web" + "Client", "Web" + "Request", "Tcp" + "Client", "Sock" + "et", "System" + ".Net", "Dns" + ".", "Uri" + "Builder",
            "ht" + "tp:", "ht" + "tps:"];
        foreach (string word in network) True(!all.Contains(word, StringComparison.Ordinal), "no network (" + word + ")");
        foreach (string word in new[] { "Process" + ".Start", "Process" + "StartInfo", "System.Diagnostics." + "Process", "cmd" + ".exe", "power" + "shell" })
            True(!all.Contains(word, StringComparison.OrdinalIgnoreCase), "runs no program (" + word + ")");
        foreach (string word in new[] { "Ava" + "lonia", "Dispatcher" })
            True(!all.Contains(word, StringComparison.Ordinal), "no user interface code (" + word + ")");
        foreach (string word in new[] { "APP" + "DATA", "Special" + "Folder", "test" + "_notes", "Notes" + ".Core", "engine" + "\\\\bin", "Dsp" + "Engine.exe", "DuplexScan" + "PDF" })
            True(!all.Contains(word, StringComparison.OrdinalIgnoreCase), "no user data, notes centre, engine or older code (" + word + ")");
        True(!all.Contains("GetEnvironment" + "Variable", StringComparison.Ordinal), "no settings from the environment");
        True(!all.Contains("Thread" + "(", StringComparison.Ordinal) && !all.Contains("Task" + ".Run", StringComparison.Ordinal) && !all.Contains("Timer", StringComparison.Ordinal),
            "no thread or timer of its own (the page decides when to call)");
        foreach (string word in new[] { ".Submit(", ".RunNode(", ".RunStep(", ".CreateTask(", ".ClaimNext(" })
            True(!all.Contains(word, StringComparison.Ordinal), "makes and runs nothing (" + word + ")");
        // S6.12 (G1 A; the user, 2026-12-01: only Workflows.cs): 繼續 and 接手 are the orchestrator's, asked once each
        // from the 工作流程 tab's service; the orchestrator decides and submits.
        // S6.14 (J4 A; the user, 2026-12-02): 擷取文字 and 匯出 start a run, and this page's runs go on, through the
        // orchestrator once each in Extraction.cs (.Start( there only, .Advance( there and in Workflows.cs).
        foreach (var (word, allowed) in new[]
                 {
                     (".Start(", new[] { "Extraction.cs" }), (".Advance(", new[] { "Extraction.cs", "Workflows.cs" }), (".AcceptHandoff(", new[] { "Workflows.cs" }),
                 })
        {
            var where = files.Where(f => File.ReadAllText(f).Contains(word, StringComparison.Ordinal)).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal).ToList();
            Eq(string.Join(",", allowed), string.Join(",", where), word + " only in " + string.Join(", ", allowed));
            foreach (string f in files.Where(f => allowed.Contains(Path.GetFileName(f))))
                Eq(1, Regex.Matches(File.ReadAllText(f), Regex.Escape(word)).Count, word + " only once in " + Path.GetFileName(f));
        }
        // S6.11 (E4 A; the user, 2026-12-01: only NoteEditing.cs): 儲存 a note is the one SaveRevision, in the note editor
        var saves = files.Where(f => File.ReadAllText(f).Contains(".SaveRevision(", StringComparison.Ordinal)).Select(Path.GetFileName).ToList();
        Eq("NoteEditing.cs", string.Join(",", saves), "SaveRevision only in the note editor");
        Eq(1, Regex.Matches(all, @"\.SaveRevision\(").Count, "and only once");
        string csproj = File.ReadAllText(Path.Combine(dir, "Leaf.Workspace.csproj"));
        True(!csproj.Contains("PackageReference", StringComparison.Ordinal), "no packages");
        True(!csproj.Contains("Dsp.", StringComparison.Ordinal) && !csproj.Contains("Ava" + "lonia", StringComparison.Ordinal), "no older or UI project referenced");
    }
}
