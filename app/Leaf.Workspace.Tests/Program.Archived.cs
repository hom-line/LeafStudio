using System.Text.Json.Nodes;
using Leaf.Agents;
using Leaf.Artifacts;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Tasks;

namespace Leaf.Workspace.Tests;

/// <summary>S6.25 WS102-WS104 (spec _handoff/S6_25_REPLACE_ARCHIVE_SPEC_zh_TW.md C3, C4 A, ADR-0042): an archived project
/// can only be looked at, and what was running finishes.</summary>
internal static partial class Program
{
    /// <summary>WS102: in an archived project, and in one below it, every change is PROJECT_ARCHIVED and nothing on disk
    /// changes; looking, opening and searching work. After 取消封存 all is as before.</summary>
    private static void WS102ArchivedReadOnly()
    {
        var (s, p, root, folder) = FilesWorld();
        using var _s = s;
        Write(Path.Combine(folder, "a.txt"), "one");
        Write(Path.Combine(folder, "b.txt"), "two");
        int entries = Directory.GetFileSystemEntries(folder).Length;
        var source = Ok(s.RegisterSource(p.Id, root.Id, "a.txt"), "a source");
        var note = Ok(s.Notes.Create(p.Id, "kiwi"), "a note");
        using var seed = new Seed(s);
        var artifact = seed.Text(p.Id, "made.txt", "made");
        var waiting = seed.NewTask(p.Id, "waiting");
        Ok(seed.Reg.Grant(Me, p.Id, AgentA, GrantAccess.Edit, TheClock.GetUtcNow().AddYears(1)), "an agent");
        var bob = ActorContext.Create("bob", ActorType.User).Value;
        var w = Ok(s.Tree(false), "tree")[0].Workspace;
        var top = Ok(s.CreateProject(w.Id, null, "Top"), "Top");
        var other = Ok(s.CreateProject(w.Id, null, "Other"), "Other");
        p = Ok(s.Move(p.Id, top.Id, p.Revision), "P below Top");
        foreach (var which in new[] { top, p })
        {
            string at = which.Name + " archived: ";
            var now = Ok(s.Archive(which.Id, which.Revision), "archive " + which.Name);
            var b = Entry(s, root.Id, "b.txt");
            Code(LeafErrors.ProjectArchived, s.AddFolder(p.Id, NewDir("more")), at + "add a folder");
            Code(LeafErrors.ProjectArchived, s.FileOps.SetRootAccess(root.Id, RootAccess.Read), at + "folder access");
            Code(LeafErrors.ProjectArchived, s.FileOps.CreateFolder(root.Id, "", "new"), at + "new folder");
            Code(LeafErrors.ProjectArchived, s.FileOps.Rename(root.Id, b, "c.txt"), at + "rename a file");
            Code(LeafErrors.ProjectArchived, s.RegisterSource(p.Id, root.Id, "b.txt"), at + "register");
            Code(LeafErrors.ProjectArchived, s.FileOps.CancelSource(source.Id), at + "cancel a source");
            Code(LeafErrors.ProjectArchived, s.Notes.Create(p.Id, "n"), at + "new note");
            Code(LeafErrors.ProjectArchived, s.Notes.Save(note.Id, note.Revision, [NoteEditing.Paragraph(null, "y")]), at + "save a note");
            Code(LeafErrors.ProjectArchived, s.Notes.Rename(note.Id, "z"), at + "rename a note");
            Code(LeafErrors.ProjectArchived, s.Notes.Pin(note.Id), at + "pin");
            Code(LeafErrors.ProjectArchived, s.CreateProject(w.Id, p.Id, "sub"), at + "subproject");
            Code(LeafErrors.ProjectArchived, s.Rename(p.Id, "Q", p.Revision), at + "rename");
            Code(LeafErrors.ProjectArchived, s.Move(p.Id, other.Id, p.Revision), at + "move out");
            Code(LeafErrors.ProjectArchived, s.Move(other.Id, p.Id, other.Revision), at + "move in");
            Code(LeafErrors.ProjectArchived, s.Worker.Enable(p.Id), at + "the worker's switch");
            Code(LeafErrors.ProjectArchived, seed.Tasks.CreateTask(Me, p.Id, new TaskRequest("t", [new StepRequest("test.extract")], Idempotency.Safe)), at + "new task");
            Code(LeafErrors.ProjectArchived, seed.Art.Stage(Me, p.Id, new StageRequest("x.txt", "text/plain", new MemoryStream("x"u8.ToArray()))), at + "new artifact");
            Code(LeafErrors.ProjectArchived, seed.Art.ExportCopy(Me, artifact.Id, root.Id), at + "export into its folder");
            Code(LeafErrors.ProjectArchived, seed.Art.MarkStale(AgentA, artifact.Id), at + "an agent is limited too");
            Code(LeafErrors.RegistryNotFound, seed.Notes.GetNote(bob, note.Id), at + "a stranger still sees nothing");
            Code(LeafErrors.RegistryNotFound, seed.Reg.Rename(bob, p.Id, "x", 0), at + "nor hears that it is archived");

            Eq(1, Ok(s.Content(p.Id), at + "content").Sources.Count, at + "content");
            Ok(s.Files(root.Id, ""), at + "files");
            Ok(s.Notes.Open(note.Id), at + "open a note");
            Ok(s.OpenArtifact(artifact.Id), at + "open an artifact");
            True(Ok(s.Search.Find(p.Id, "kiwi"), at + "search").Total > 0, at + "found");
            True(File.ReadAllText(Path.Combine(folder, "a.txt")) == "one" && File.Exists(Path.Combine(folder, "b.txt"))
                 && Directory.GetFileSystemEntries(folder).Length == entries, at + "nothing on disk changed");
            Ok(s.Unarchive(which.Id, now.Revision), "unarchive " + which.Name);
        }
        Ok(s.FileOps.CreateFolder(root.Id, "", "new"), "changes work again");
        Ok(s.Notes.Rename(note.Id, "z"), "notes too");
        Eq(TaskState.Ready, Ok(seed.Tasks.GetTask(Me, waiting.Id), "the waiting task").State, "the task waited");
    }

    /// <summary>WS103 (C4 A): the task running when the project is archived finishes and keeps its result, though
    /// several steps check permissions; the next node and the other run's ready task are not taken, even while that
    /// lease is held, until 取消封存. The lease lets the worker do nothing else.</summary>
    private static void WS103RunningTaskFinishes()
    {
        var (s, p, root, folder) = FilesWorld();
        using var _s = s;
        Write(Path.Combine(folder, "c.txt"), "c");
        using var seed = new Seed(s);
        seed.GrantWorker(p.Id);
        var role = Ok(seed.Orch.CreateProfile(Me, p.Id, "worker", "w", ["test.extract"]), "role").Id;
        var text = seed.Text(p.Id, "in.txt", "hello");
        var mine = Ok(s.Notes.Create(p.Id, "mine"), "a note");
        RunInfo Start()
        {
            JsonObject Node(string id, JsonArray deps) => new()
            {
                ["id"] = id, ["tool"] = "test.extract", ["version"] = "1.0.0", ["inputs"] = new JsonArray("artifact:" + LeafIds.Format(text.Id)),
                ["depends_on"] = deps, ["expect"] = new JsonObject { ["outputs"] = 1 },
            };
            var plan = new JsonObject { ["schema"] = "leaf.plan/1", ["nodes"] = new JsonArray(Node("n1", new JsonArray()), Node("n2", new JsonArray("n1"))) };
            return Ok(seed.Orch.Start(Me, p.Id, Ok(Plan.Parse(plan.ToJsonString()), "plan")), "start");
        }
        var first = Start();
        var second = Start();
        Eq(2, Ok(s.Workflows.OpenTasks(p.Id), "open"), "two tasks have not ended");
        var lease = Ok(seed.Tasks.ClaimNext(Worker, ["cpu"]), "claim")!;
        var w = Ok(s.Tree(false), "tree")[0].Workspace;
        var top = Ok(s.CreateProject(w.Id, null, "Top"), "Top");
        Ok(s.Move(p.Id, top.Id, p.Revision), "P below Top");
        Eq(2, Ok(s.Workflows.OpenTasks(top.Id), "open"), "counted from above too");
        int had = Ok(s.Content(p.Id), "content").Artifacts.Count;
        var archived = Ok(s.Archive(top.Id, top.Revision), "archive Top while it runs");

        True(Ok(seed.Tasks.ClaimNext(Worker, ["cpu"]), "nothing to take") is null, "the other ready task waits, even for the lease holder");
        Code(LeafErrors.ProjectArchived, seed.Notes.RenameNote(Worker, mine.Id, "x"), "the lease is for its task only");
        Code(LeafErrors.ProjectArchived, seed.Art.RegisterSource(Worker, p.Id, root.Id, "c.txt", "text/plain"), "no source either");
        var done = Ok(seed.Orch.RunNode(Worker, lease, role), "the running one");
        True(done.Failure is null && done.Task?.State == TaskState.Completed, "finishes: " + done.Failure);
        Eq(had + 2, Ok(s.Content(p.Id), "content").Artifacts.Count, "its result and the check are kept");
        Code(LeafErrors.ProjectArchived, seed.Art.Stage(Worker, p.Id, new StageRequest("x.txt", "text/plain", new MemoryStream("x"u8.ToArray()))), "without the lease: refused");
        True(Ok(s.Workflows.Detail(first.Id), "first").Run.Nodes.Any(n => n.Status == "ready")
             || Ok(s.Workflows.Detail(second.Id), "second").Run.Nodes.Any(n => n.Status == "ready"), "the next node could go on");
        var runs = new[] { first, second }.Where(r => Ok(s.Workflows.Detail(r.Id), "run").Run.Nodes.Any(n => n.Status == "ready")).ToList();
        Code(LeafErrors.ProjectArchived, seed.Orch.Advance(Me, runs.Single().Id), "繼續: refused");
        True(Ok(seed.Tasks.ClaimNext(Worker, ["cpu"]), "nothing") is null, "still nothing to take");

        Ok(s.Unarchive(top.Id, archived.Revision), "unarchive");
        for (int i = 0; i < 6; i++)
        {
            _ = seed.Orch.Advance(Me, first.Id);
            _ = seed.Orch.Advance(Me, second.Id);
            if (Ok(seed.Tasks.ClaimNext(Worker, ["cpu"]), "claim") is { } next) Ok(seed.Orch.RunNode(Worker, next, role), "run");
        }
        Eq("completed,completed", Ok(s.Workflows.Detail(first.Id), "first").Run.State + "," + Ok(s.Workflows.Detail(second.Id), "second").Run.State, "both runs go on to the end");
    }

    /// <summary>WS104 (C3 A): what is still open can be stopped in an archived project: a task, a running one (its worker
    /// hears it), an open handoff, a run. 接手 is refused and the handoff stays open; retry, restart, a new handoff and
    /// a new role are refused.</summary>
    private static void WS104ArchivedCancel()
    {
        using var f = Flow();
        var (s, seed) = (f.S, f.Seed);
        var handoff = Ok(seed.Orch.CreateHandoff(AgentA, f.Run.Id), "a handoff");
        var ready = seed.NewTask(f.P.Id, "ready");
        var failed = seed.NewTask(f.P.Id, "failed");
        Ok(seed.Tasks.Move(Worker, seed.Claim(failed), TaskState.Failed, error: LeafErrors.ToolFailed), "one failed");
        var running = seed.NewTask(f.P.Id, "running");
        var lease = seed.Claim(running);
        var archived = Ok(s.Archive(f.P.Id, f.P.Revision), "archive");
        Code(LeafErrors.ProjectArchived, s.RetryTask(failed.Id), "retry");
        Code(LeafErrors.ProjectArchived, seed.Orch.AcceptHandoff(Me, handoff.Id, null), "接手");
        Eq("open", Ok(seed.Orch.GetHandoff(Me, handoff.Id), "handoff").State, "it stays open");
        Code(LeafErrors.ProjectArchived, seed.Orch.PreviewHandoff(AgentA, f.Run.Id), "a new handoff");
        Code(LeafErrors.ProjectArchived, s.Workflows.Restart(f.Run.Id, "n1"), "restart");
        Code(LeafErrors.ProjectArchived, seed.Orch.CreateProfile(Me, f.P.Id, "r", "r", ["test.extract"]), "a role");

        Eq(TaskState.Cancelled, Ok(s.CancelTask(ready.Id), "cancel a ready one").State, "cancelled");
        Eq(TaskState.CancelRequested, Ok(s.CancelTask(running.Id), "cancel a running one").State, "asked to stop");
        True(Ok(seed.Tasks.Heartbeat(Worker, lease), "its worker").CancelRequested, "its worker hears it");
        Eq(TaskState.Cancelled, Ok(seed.Tasks.Move(Worker, lease, TaskState.Cancelled), "and stops").State, "stopped");
        Eq("cancelled", Ok(s.CancelHandoff(handoff.Id), "cancel the handoff").State, "cancelled");
        Eq("cancelled", Ok(seed.Orch.Cancel(Me, f.Run.Id), "cancel the run").State, "cancelled");
        Eq(0, Ok(s.Workflows.OpenTasks(f.P.Id), "open"), "nothing is left open");
        Ok(s.Unarchive(f.P.Id, archived.Revision), "unarchive");
        Ok(s.RetryTask(failed.Id), "now it can be retried");
    }
}
