using System.Text;
using System.Text.Json.Nodes;
using Leaf.Agents;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Search;
using Leaf.Tasks;
using Leaf.Tools;
using Leaf.Workspace;

namespace Leaf.Bridge.Tests;

/// <summary>S6.36 BR18-BR21 (spec _handoff/S6_36_CHAT_ARTIFACTS_SPEC_zh_TW.md, K1-K6 A): artifacts, extractions and tasks.</summary>
internal static partial class Program
{
    private static JsonObject File1(string name, string kind = "text/plain", string text = "內容\n第二行", params JsonObject[] sources) => new()
    {
        ["fileName"] = name, ["mediaType"] = kind, ["text"] = text, ["sources"] = new JsonArray([.. sources]),
    };

    private static ArtifactId Saved(JsonObject answer)
    {
        Eq(null, Error(answer), "saved");
        return ArtifactId.FromGuid(Guid.Parse((string)answer["output"]!["artifactId"]!));
    }

    /// <summary>K2-K4 A: six kinds of text with their own extensions; it waits for the person, who keeps it, refuses it and brings it back.</summary>
    private static void BR18Artifacts()
    {
        using var w = new World();
        using var c = w.Paired();
        Ok(w.Store.SetRead(w.A.Id, true), "read");
        Denied(LeafErrors.RegistryAccessDenied.Code, c.Invoke("artifact.save", w.A, File1("a.txt")), "reading is not writing");
        Writable(w, w.A);
        string before = w.Data();
        foreach (var (name, kind) in new[]
                 {
                     ("a.bat", "text/plain"), ("a.js", "text/plain"), ("a.lnk", "text/plain"), ("a.html.exe", "text/html"), ("a.hta", "text/html"), ("a.htm", "text/html"), ("a.txt", "text/html"), ("a.html", "text/plain"),
                     ("a", "text/plain"), (".txt", "text/plain"), (" .txt", "text/plain"), ("a.txt ", "text/plain"), ("a.txt.", "text/plain"), ("CON.txt", "text/plain"), ("lpt1.x.txt", "text/plain"),
                     ("gnp‮exe.txt", "text/plain"), ("a​.txt", "text/plain"), ("a.tx​t", "text/plain"), ("a﻿.txt", "text/plain"), ("é.txt", "text/plain"), ("a.txt ", "text/plain"),
                 })
        {
            w.Clock.Now += TimeSpan.FromSeconds(5);
            Denied(LeafErrors.FileNameInvalid.Code, c.Invoke("artifact.save", w.A, File1(name, kind)), "the name " + name);
        }
        w.Clock.Now += TimeSpan.FromMinutes(1);
        foreach (var (input, what) in new (JsonObject, string)[]
                 {
                     (File1("../a.txt"), "a path"), (File1("c:a.txt"), "a drive"), (File1("a.txt:x.txt"), "a stream"), (File1("a\n.txt"), "two lines"), (File1("a.png", "image/png"), "a picture"),
                     (File1("a.txt", text: ""), "empty"), (File1("a.txt", text: "a\0"), "a control character"), (File1("a.txt", text: new string('a', 1_000_001)), "too long"),
                     (new JsonObject { ["fileName"] = "a.txt", ["mediaType"] = "text/plain", ["uploadId"] = Id(Guid.NewGuid()) }, "an upload"),
                 })
            Denied("BRIDGE_SCHEMA", c.Invoke("artifact.save", w.A, input), what);
        Denied(LeafErrors.RegistryNotFound.Code, c.Invoke("artifact.save", w.A1, File1("a.txt", sources: Item("source", w.Source.Id.Value))), "another project's source");
        Denied(LeafErrors.RegistryNotFound.Code, c.Invoke("artifact.save", w.B, File1("a.txt")), "a closed project");
        Denied("BRIDGE_CLOUD_DENIED", c.Invoke("artifact.save", w.A, File1("a.txt"), cloud: true), "a cloud model");
        Eq("succeeded", (string?)c.Invoke("artifact.save", w.A, File1("a.txt"), dry: true)["status"], "a dry run");
        Eq(before, w.Data(), "nothing written");
        w.Clock.Now += TimeSpan.FromMinutes(1);

        foreach (var (name, kind) in new[] { ("說明.md", "text/markdown"), ("a.csv", "text/csv"), ("a.json", "application/json"), ("頁 1.HTML", "text/html"), ("a.svg", "image/svg+xml") })
            Ok(w.Store.Restore(Saved(c.Invoke("artifact.save", w.A, File1(name, kind)))), name);
        var answer = c.Invoke("artifact.save", w.A, File1("成果.txt", text: "一\r\n二", sources: [Item("source", w.Source.Id.Value), Item("artifact", w.Artifact.Id.Value)]));
        True((string?)answer["risk"] == "R2" && (bool?)answer["undo"]!["available"] == true && (string?)answer["output"]!["state"] == "review_required", "the answer");
        var id = Saved(answer);
        var a = Ok(w.Art.GetArtifact(Me, id), "the artifact");
        True(a is { State: ArtifactState.ReviewRequired, Version: 1, CreatedBy: "leaf-chat", FileName: "成果.txt" } && a.ProjectId == w.A.Id && a.LogicalId != w.Artifact.LogicalId, "a new one, though the name is there already");
        Eq("一\r\n二", new StreamReader(Ok(w.Art.OpenRead(Me, id), "content")).ReadToEnd(), "as it was sent");
        Eq(2, Ok(w.Art.GetArtifactLineage(Me, id), "from").Count(l => l.Depth == 1), "where it comes from");
        True(!w.Art.ApproveArtifact(BridgeStore.Identity, id).Ok, "Leaf Chat cannot approve");
        BridgeWaiting? One(ArtifactId x) => Ok(w.Store.Waiting(), "waiting").SingleOrDefault(r => r.Artifact == x.Value);
        bool Listed(ArtifactId x) => ((JsonArray)c.Invoke("project.content.list", w.A, new JsonObject { ["limit"] = 100, ["kinds"] = new JsonArray("artifact") })["output"]!["items"]!).Any(i => (string)i!["id"]! == Id(x.Value));
        int Found() => (int)c.Invoke("search.query", w.A, new JsonObject { ["query"] = "成果" })["output"]!["total"]!;
        True(One(id) is { Archived: false, Title: "成果.txt", ProjectName: "甲專案", Proposal: null } && Listed(id) && Found() == 2, "it waits");

        Ok(w.Art.RefuseArtifact(Me, id), "不採用");
        True(One(id) is { Archived: true } && !Listed(id) && Found() == 1, "out of the lists");
        True(!w.Art.ApproveArtifact(Me, id).Ok && !w.Art.RestoreArtifact(BridgeStore.Identity, id).Ok, "first 取回, and only by the person");
        Denied(LeafErrors.RegistryNotFound.Code, c.Invoke("content.read_text", w.A, new JsonObject { ["item"] = Item("artifact", id.Value) }), "gone for Leaf Chat");
        Ok(w.Store.Restore(id), "取回");
        True(One(id) is { Archived: false } && Listed(id), "back");
        Ok(w.Art.ApproveArtifact(Me, id), "採用");
        True(One(id) is null && Listed(id) && !w.Art.RefuseArtifact(Me, id).Ok, "decided");
        var old = ArtifactId.FromGuid(Ok(w.Store.Waiting(), "waiting")[0].Artifact!.Value);
        Ok(w.Art.RefuseArtifact(Me, old), "不採用");
        w.Clock.Now += TimeSpan.FromDays(29);
        True(One(old) is not null, "29 days");
        w.Clock.Now += TimeSpan.FromDays(2);
        True(One(old) is null && Ok(w.Art.OpenRead(Me, old), "kept").Length > 0, "31 days: not shown, not deleted");

        Writable(w, w.A);
        int open = Ok(w.Store.Waiting(), "waiting").Count;
        for (int i = open; i < BridgeStore.MaxWaiting; i++) Saved(c.Invoke("artifact.save", w.A, File1("x" + i + ".txt")));
        Denied("BRIDGE_WAITING_FULL", c.Invoke("artifact.save", w.A, File1("x.txt")), "20 wait");
        Denied("BRIDGE_WAITING_FULL", c.Invoke("note.create_draft", w.A, Draft("x")), "together with the drafts");
    }

    /// <summary>Once, also at once; a failure leaves no record; undo only of what nobody decided.</summary>
    private static void BR19ArtifactOnce()
    {
        using var w = new World();
        Writable(w, w.A);
        using var c = w.Paired();
        using var other = new Client(w.Pipe);
        other.Hello(c.PairingId, Client.Proof(c.Key, (string)other.Hello(c.PairingId)["result"]!["challenge"]!));
        int Count() => w.Reg.Connection.Query("SELECT id FROM artifacts WHERE created_by = 'leaf-chat'").Count;
        string call = Id(Guid.CreateVersion7());
        string first = c.Invoke("artifact.save", w.A, File1("a.txt"), invocation: call).ToJsonString();
        Eq(first, other.Invoke("artifact.save", w.A, File1("a.txt"), invocation: call).ToJsonString(), "the same answer");
        Denied("BRIDGE_SCHEMA", c.Invoke("artifact.save", w.A, File1("a.txt", text: "y"), invocation: call), "another text with the same ID");
        string both = Id(Guid.CreateVersion7());
        var results = new JsonObject[2];
        Parallel.Invoke(() => results[0] = c.Invoke("artifact.save", w.A, File1("b.txt"), invocation: both), () => results[1] = other.Invoke("artifact.save", w.A, File1("b.txt"), invocation: both));
        True(results.Any(r => Error(r) is null) && results.All(r => Error(r) is null or "BRIDGE_RATE_LIMIT"), "two at once");
        Eq(2, Count(), "two artifacts");
        string before = w.Data();
        foreach (string stop in new[] { "BEFORE INSERT ON artifacts", "BEFORE UPDATE ON artifacts", "BEFORE UPDATE ON agent_actions WHEN NEW.status = 'succeeded'" })
        {
            w.Reg.Connection.Script("CREATE TRIGGER broken " + stop + " BEGIN SELECT RAISE(ABORT, 'power'); END;");
            string id = Id(Guid.CreateVersion7());
            Denied(LeafErrors.DbError.Code, c.Invoke("artifact.save", w.A, File1("c" + stop.Length + ".txt", text: stop), invocation: id), stop);
            Eq(before, w.Data(), "nothing of it is left");
            w.Reg.Connection.Script("DROP TRIGGER broken;");
            Eq(null, Error(c.Invoke("artifact.save", w.A, File1("c" + stop.Length + ".txt", text: stop), invocation: id)), "again");
            before = w.Data();
        }
        Eq(5, Count(), "each once");
        string all = string.Join("\n", w.Reg.Connection.Query("SELECT * FROM agent_actions").Select(r => string.Join("|", r)));
        True(all.Contains("artifact:", StringComparison.Ordinal) && !all.Contains("a.txt", StringComparison.Ordinal), "the record has IDs, no names");

        Eq("succeeded", (string?)c.Undo(call)["status"], "taken back");
        Eq("succeeded", (string?)c.Undo(call)["status"], "twice is once");
        var mine = Saved(c.Invoke("artifact.save", w.A, File1("d.txt"), invocation: call = Id(Guid.CreateVersion7())));
        Ok(w.Art.ApproveArtifact(Me, mine), "採用");
        Denied("BRIDGE_UNDO_CONFLICT", c.Undo(call), "kept");
        mine = Saved(c.Invoke("artifact.save", w.A, File1("e.txt"), invocation: call = Id(Guid.CreateVersion7())));
        Ok(w.Art.RefuseArtifact(Me, mine), "不採用");
        Ok(w.Art.RestoreArtifact(Me, mine), "取回");
        Denied("BRIDGE_UNDO_CONFLICT", c.Undo(call), "the person decided");
        True(!w.Art.RefuseArtifact(BridgeStore.Identity, w.Artifact.Id).Ok, "never what is not its own");
    }

    // ------------------------------------------------------------------ extractions

    private sealed class Tool(Func<ToolRun, ToolOutcome> run) : IToolAdapter
    {
        public ToolOutcome Run(ToolRun r) => run(r);
    }

    private static void AddOcr(ToolCatalog c)
    {
        var d = Ok(ToolDescriptor.Create("leaf.ocr", "1.0.0", RiskTier.Low, [ToolPermission.Read, ToolPermission.Create], "cpu", Idempotency.Safe, 300), "ocr");
        Ok(c.Register(new ToolManifest(d, new InputSchema(1, 1, ["image/png"], [new ParamField("languages", ParamType.Enum, MaxLength: 16, Values: ["eng", "chi_tra", "chi_tra+eng"])]),
            new OutputSchema(1, ["text/plain"], 1 << 20, ReviewRequired: true), new DataHandling(KeepsLog: true, Cacheable: true), "ocr (test)"),
            new Tool(_ => ToolOutcome.Done(new ToolOutput("ocr.txt", "text/plain", "OCR"u8.ToArray())))), "register");
    }

    /// <summary>The person's service (the page) and the local worker, with an engine of this test.</summary>
    private sealed class Work : IDisposable
    {
        public readonly WorkspaceService Page;
        public readonly SourceInfo Pdf;
        private readonly World _w;
        private readonly TaskStore _tasks;
        private readonly Orchestrator _orch;

        public Work(World w)
        {
            _w = w;
            string folder = Path.Combine(w.Dir, "pdf");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "掃描.pdf"), "%PDF-1.7\n%%EOF\n");
            Pdf = Ok(w.Art.RegisterSource(Me, w.A.Id, Ok(w.Reg.RegisterRoot(Me, w.A.Id, folder, RootAccess.Read), "root").Id, "掃描.pdf", "application/pdf"), "pdf");
            Page = Ok(WorkspaceService.Open(w.Dir, Path.Combine(w.Dir, "temp"), w.Clock, AddOcr), "page");
            w.Window.Snapshots = (p, s, cancel) => Page.Extraction.PrepareForChat(p, s, cancel) is { Ok: true } r ? Result<ArtifactId>.Success(r.Value.Id) : Result<ArtifactId>.Fail(Page.Extraction.PrepareForChat(p, s, cancel).Failure!);
            _tasks = Ok(TaskStore.Create(w.Reg, w.Art), "tasks");
            byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
            var catalog = StandardTools.Catalog(new Tool(r => ToolOutcome.Done((string)r.Parameters["operation"]! == "text"
                ? new ToolOutput("text.txt", "text/plain", Encoding.UTF8.GetBytes("--- page 1 ---\nHello")) : new ToolOutput("page.png", "image/png", png))));
            AddOcr(catalog);
            var bus = Ok(ToolBus.Create(w.Reg, w.Art, _tasks, w.Notes, Ok(SearchIndex.Create(w.Reg), "search"), catalog, Path.Combine(w.Dir, "worker")), "bus");
            _orch = Ok(Orchestrator.Create(w.Reg, w.Art, _tasks, bus), "orchestrator");
        }

        /// <summary>As the local worker does; how many nodes ran.</summary>
        public int Run()
        {
            for (int n = 0; ; n++)
            {
                if (Ok(_tasks.ClaimNext(WorkerSwitch.Identity, ["cpu", "io"]), "claim") is not { } lease) return n;
                var role = Ok(_orch.ListProfiles(WorkerSwitch.Identity, _w.A.Id), "roles").First(p => WorkerSwitch.IsRoleName(p.Name) && !p.Disabled);
                var ran = Ok(_orch.RunNode(WorkerSwitch.Identity, lease, role.Id), "node");
                True(ran.Failure is null, "node " + ran.Failure);
            }
        }

        public JsonObject In(string? mode = null, int first = 0, int last = 0)
        {
            var o = new JsonObject { ["sourceId"] = Id(Pdf.Id.Value) };
            if (mode is not null) o["mode"] = mode;
            if (first != 0) (o["firstPage"], o["lastPage"]) = (first, last);
            return o;
        }

        public void Dispose() => Page.Dispose();
    }

    private static JsonObject RunIn(string id, string kind = "run") => new() { ["id"] = id, ["kind"] = kind };

    /// <summary>K5 A: as Leaf Chat, with its own role; the worker must be on; one at a time; the person approves every step.</summary>
    private static void BR20Extraction()
    {
        using var w = new World();
        using var work = new Work(w);
        using var c = w.Paired();
        string Start(JsonObject input) { var r = c.Invoke("extract.start", w.A, input); Eq(null, Error(r), "started"); return (string)r["output"]!["runId"]!; }
        JsonObject Get(string id, string kind = "run") => c.Invoke("task.get", w.A, RunIn(id, kind));
        string State(string id) => (string)Get(id)["output"]!["state"]!;
        Ok(w.Store.SetRead(w.A.Id, true), "read");
        Denied(LeafErrors.RegistryAccessDenied.Code, c.Invoke("extract.start", w.A, work.In()), "reading is not enough");
        Writable(w, w.A);
        string before = w.Data();
        Denied(LeafErrors.ToolUnavailable.Code, c.Invoke("extract.start", w.A, work.In()), "the worker is off");
        Eq(before, w.Data(), "and stays off");
        Ok(work.Page.Worker.Enable(w.A.Id), "the person turns it on");
        before = w.Data();
        Denied(LeafErrors.ArtifactFormat.Code, c.Invoke("extract.start", w.A, new JsonObject { ["sourceId"] = Id(w.Source.Id.Value) }), "not a PDF");
        Denied(LeafErrors.RegistryNotFound.Code, c.Invoke("extract.start", w.A1, work.In()), "another project's");
        Denied(LeafErrors.FieldType.Code, c.Invoke("extract.start", w.A, work.In("ocr", 1, 21)), "21 pages");
        Denied(LeafErrors.FieldType.Code, c.Invoke("extract.start", w.A, work.In("ocr", 1, int.MaxValue)), "all pages");
        Denied(LeafErrors.FieldType.Code, c.Invoke("extract.start", w.A, work.In("ocr", 3, 2)), "backwards");
        Eq("succeeded", (string?)c.Invoke("extract.start", w.A, work.In(), dry: true)["status"], "a dry run");
        Eq(before, w.Data(), "nothing started");

        string call = Id(Guid.CreateVersion7());
        string run = (string)c.Invoke("extract.start", w.A, work.In("ocr", 1, 2), invocation: call)["output"]!["runId"]!;
        Eq(run, (string?)c.Invoke("extract.start", w.A, work.In("ocr", 1, 2), invocation: call)["output"]!["runId"], "the same call is the same run");
        Denied(LeafErrors.TaskResourceBusy.Code, c.Invoke("extract.start", w.A, work.In()), "one at a time");
        var id = RunId.FromGuid(Guid.Parse(run));
        True(Ok(work.Page.Workflows.Detail(id), "run").Run is { StartedBy: "leaf-chat", OwnerType: ActorType.Agent }, "in its own name");
        var role = Ok(work.Page.Workflows.Profiles(w.A.Id), "roles").Single(p => p.Name == BridgeStore.RoleName);
        True(role.Tools.Order(StringComparer.Ordinal).SequenceEqual(Extraction.Tools.Order(StringComparer.Ordinal)), "two tools");
        True(State(run) == "running" && Ok(w.Store.Reviews(), "reviews") == "", "nothing to review yet");
        Eq(2, work.Run(), "two pictures");
        var got = (JsonObject)Get(run)["output"]!;
        True((string)got["state"]! == "waiting_review" && (int)got["done"]! == 0 && (int)got["total"]! == 4 && ((JsonArray)got["artifactIds"]!).Count == 2, "they wait: " + got.ToJsonString());
        True(Ok(w.Store.Waiting(), "waiting").Single() is { Title: "掃描.pdf", Archived: false } wait && wait.Run == id.Value && Ok(w.Store.Reviews(), "reviews").Split(',').Length == 2, "for the person");
        Ok(work.Page.Extraction.ApproveAll(id), "全部核准");
        Eq(2, work.Run(), "the next step was sent: OCR");
        Ok(work.Page.Extraction.ApproveAll(id), "全部核准");
        True(State(run) == "completed" && Ok(w.Store.Waiting(), "waiting").Count == 0, "done");
        Denied("BRIDGE_UNDO_CONFLICT", c.Undo(call), "too late");
        Denied(LeafErrors.WorkflowState.Code, c.Invoke("task.cancel", w.A, RunIn(run)), "too late");

        // the permission ends: the next step is not sent
        w.Clock.Now += TimeSpan.FromMinutes(1);
        run = Start(work.In("ocr", 1, 1));
        id = RunId.FromGuid(Guid.Parse(run));
        Eq(1, work.Run(), "the picture");
        Ok(w.Store.SetWrite(w.A.Id, false), "no more writing");
        Ok(work.Page.Extraction.ApproveAll(id), "the person approves all the same");
        work.Page.Extraction.ContinueAll(w.A.Id);
        Eq(0, work.Run(), "nothing is sent");
        Ok(w.Store.SetWrite(w.A.Id, true), "again");
        work.Page.Extraction.ContinueAll(w.A.Id);
        Eq(1, work.Run(), "and now it is");
        Ok(work.Page.Workflows.CancelRun(id), "the person may cancel every run");

        Ok(work.Page.Workflows.DisableProfile(role.Id), "the person disables the role");
        Denied(LeafErrors.AgentProfileDenied.Code, c.Invoke("extract.start", w.A, work.In()), "it is not made again");
        File.AppendAllText(Path.Combine(w.Dir, "pdf", "掃描.pdf"), "x");
        Ok(work.Page.Workflows.CreateProfile(w.A.Id, "leaf-chat-2", "again", Extraction.Tools), "a new role by the person");
        True(Error(c.Invoke("extract.start", w.A, work.In())) is { } changed && changed != LeafErrors.AgentProfileDenied.Code, "the file changed");
    }

    /// <summary>K5 A: seeing needs reading; cancelling needs writing, and only its own.</summary>
    private static void BR21Tasks()
    {
        using var w = new World();
        using var work = new Work(w);
        Writable(w, w.A);
        Ok(work.Page.Worker.Enable(w.A.Id), "worker");
        var c = w.Paired();
        var person = Ok(work.Page.Extraction.Start(new ExtractRequest(work.Pdf.Id, ExtractMode.TextLayer)), "the person's own");
        string mine = LeafIds.Format(person.Id);
        True((string?)c.Invoke("task.get", w.A, RunIn(mine))["output"]!["state"] == "running", "it can be seen");
        Denied(LeafErrors.RegistryAccessDenied.Code, c.Invoke("task.cancel", w.A, RunIn(mine)), "not cancelled");
        string task = LeafIds.Format(person.Nodes[0].Task!.Value);
        var seen = c.Invoke("task.get", w.A, RunIn(task, "task"))["output"]!;
        True((string?)seen["state"] == "ready" && (int?)seen["total"] == 1, "a task " + seen.ToJsonString());
        Denied("BRIDGE_UNSUPPORTED", c.Invoke("task.cancel", w.A, RunIn(task, "task")), "one task");
        Denied(LeafErrors.RegistryNotFound.Code, c.Invoke("task.get", w.A1, RunIn(mine)), "another project");
        Denied(LeafErrors.RegistryNotFound.Code, c.Invoke("task.get", w.A, RunIn(Id(Guid.NewGuid()))), "no such run");

        string call = Id(Guid.CreateVersion7());
        string run = (string)c.Invoke("extract.start", w.A, work.In(), invocation: call)["output"]!["runId"]!;
        Ok(w.Store.SetWrite(w.A.Id, false), "reading only");
        Denied(LeafErrors.RegistryAccessDenied.Code, c.Invoke("task.cancel", w.A, RunIn(run)), "cancelling is writing");
        Eq(null, Error(c.Invoke("task.get", w.A, RunIn(run))), "seeing is reading");
        Ok(w.Store.SetWrite(w.A.Id, true), "again");
        var cancelled = c.Invoke("task.cancel", w.A, RunIn(run));
        True((string?)cancelled["output"]?["state"] == "cancelled" && cancelled["undo"] is null, "cancelled " + cancelled.ToJsonString());
        Eq("cancelled", (string?)c.Invoke("task.cancel", w.A, RunIn(run))["output"]?["state"], "twice is once");
        Eq(1, work.Run(), "only the person's own runs");
        Eq(1, Ok(work.Page.Extraction.Results(person.Id), "results").WaitingReview, "it waits");
        Eq(0, Ok(w.Store.Waiting(), "waiting").Count, "not as Leaf Chat's");

        string undone = (string)c.Invoke("extract.start", w.A, work.In(), invocation: call = Id(Guid.CreateVersion7()))["output"]!["runId"]!;
        Eq("succeeded", (string?)c.Undo(call)["status"], "undo cancels");
        Eq("cancelled", (string?)c.Invoke("task.get", w.A, RunIn(undone))["output"]!["state"], "cancelled");
        string late = (string)c.Invoke("extract.start", w.A, work.In())["output"]!["runId"]!;
        // closed while the PDF is copied: nothing starts
        var snapshots = w.Window.Snapshots;
        Ok(work.Page.Workflows.CancelRun(RunId.FromGuid(Guid.Parse(late))), "cancel");
        w.Window.Snapshots = (p, s, cancel) => { Ok(w.Store.SetRead(w.A.Id, false), "closed"); return snapshots(p, s, cancel); };
        int runs = w.Reg.Connection.Query("SELECT id FROM workflow_runs").Count;
        Denied(LeafErrors.RegistryNotFound.Code, c.Invoke("extract.start", w.A, work.In()), "closed meanwhile");
        Eq(runs, w.Reg.Connection.Query("SELECT id FROM workflow_runs").Count, "no run");
        // agy: cancelled during the copy is 'cancelled'; nothing is copied when a run would not start anyway
        Writable(w, w.A);
        using (var slow = w.Again(c))
        {
            var copying = new ManualResetEventSlim();
            w.Window.Snapshots = (_, _, cancel) => { copying.Set(); cancel.WaitHandle.WaitOne(10_000); return Result<ArtifactId>.Fail(LeafErrors.SourceUnstable, "cancelled"); };
            var going = Task.Run(() => { try { slow.Invoke("extract.start", w.A, work.In()); } catch (Exception) { } });
            True(copying.Wait(10_000), "copying");
            slow.Dispose();
            going.Wait(10_000);
        }
        Wait(() => (string?)w.Reg.Connection.Scalar("SELECT status FROM agent_actions ORDER BY rowid DESC LIMIT 1") == "cancelled", "recorded as cancelled");
        w.Window.Snapshots = snapshots;
        late = (string)c.Invoke("extract.start", w.A, work.In())["output"]!["runId"]!;
        using var next = w.Paired();
        Denied(LeafErrors.RegistryAccessDenied.Code, next.Invoke("task.cancel", w.A, RunIn(late)), "another pairing's");
        int copies = 0;
        w.Window.Snapshots = (p, s, cancel) => { copies++; return snapshots(p, s, cancel); };
        Denied(LeafErrors.TaskResourceBusy.Code, next.Invoke("extract.start", w.A, work.In()), "one at a time");
        Eq(0, copies, "nothing was copied");
        c.Dispose();
    }
}
