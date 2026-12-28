using System.Text.Json.Nodes;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Workspace;

namespace Leaf.Bridge.Tests;

/// <summary>S6.37 BR22-BR25 (spec _handoff/S6_37_CHAT_FILES_SPEC_zh_TW.md, Y1-Y7 A): nothing is done before the person agrees.</summary>
internal static partial class Program
{
    private sealed partial class Window
    {
        public TaskCompletionSource<bool> Answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Shown, Done;
        public ChatRequest? Last;
        public Action<Func<bool>>? Carrying;
        private static readonly RootInfo At = new(LeafIds.New<RootId>(), LeafIds.New<ProjectId>(), @"C:\x", RootAccess.ReadWrite);

        public Task<Result<FolderListing>> Files(ProjectId project, RootId root, string folder, CancellationToken cancel) => Task.FromResult(Result<FolderListing>.Success(
            new FolderListing(At, folder, [new FileEntry("子", "子", true, 0, default), new FileEntry("大.bin", "子\\大.bin", false, 5_000_000_000, new DateTimeOffset(2026, 12, 9, 1, 2, 3, TimeSpan.Zero).AddTicks(7))], 0, false)));

        public Task<Result<IReadOnlyList<ChatFileStep>>> Plan(ProjectId project, IReadOnlyList<ChatFileAsk> asks, CancellationToken cancel) =>
            Task.FromResult(asks[0].Path == "bad" ? Result<IReadOnlyList<ChatFileStep>>.Fail(LeafErrors.SourceInUse, "operations[0] source")
                : Result<IReadOnlyList<ChatFileStep>>.Success([.. asks.Select(a => new ChatFileStep(a.Op, At, a.Path, null, At, "", a.Path, false))]));

        public Task<Result<ChatExport>> PlanExport(ProjectId project, NoteId note, string format, RootId root, string subfolder, CancellationToken cancel) =>
            Task.FromResult(Result<ChatExport>.Success(new ChatExport(note, "會議", 1, format, At, subfolder, "會議.md")));

        public async Task<bool> Confirm(ChatRequest request, CancellationToken cancel)
        {
            var answer = Answer.Task;
            Last = request;
            Interlocked.Increment(ref Shown);
            return await answer.WaitAsync(cancel);
        }

        public Task<Result<ChatCarried>> Carry(ChatRequest request, Func<bool> still)
        {
            Interlocked.Increment(ref Done);
            Carrying?.Invoke(still);
            return Task.FromResult(Result<ChatCarried>.Success(request.Export is null ? new ChatCarried([.. request.Steps!.Select(s => new ItemResult(s.Path, ItemOutcome.Done, s.Path, null))])
                : new ChatCarried([], LeafIds.New<RunId>(), new ExportInfo(LeafIds.New<ArtifactId>(), At.Id, "會議.md", @"C:\x\會議.md", new string('a', 64)))));
        }

        public void Next() => Answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static readonly Guid SomeRoot = Guid.CreateVersion7();

    private static JsonObject Op(string op, Guid root, string path) => new() { ["op"] = op, ["rootId"] = Id(root), ["path"] = path };

    private static JsonObject Organize(params JsonObject[] operations) => new() { ["operations"] = new JsonArray([.. operations]) };

    private static JsonObject Export(NoteInfo note, Guid root) => new() { ["noteId"] = Id(note.Id.Value), ["format"] = "markdown", ["rootId"] = Id(root) };

    private static JsonObject NewFolder(string name = "新") => Organize(Op("create_folder", SomeRoot, name));

    private static string Row(World w, string invocation) =>
        string.Join("/", w.Reg.Connection.Query("SELECT status, coalesce(error_code, ''), risk, targets FROM agent_actions WHERE invocation_id = ? ORDER BY rowid DESC LIMIT 1", invocation)[0]);

    /// <summary>Asks the same thing again until it came to its end.</summary>
    private static JsonObject Ended(World w, Client c, JsonObject input, string invocation, string action = "file.organize")
    {
        for (int i = 0; i < 500; i++)
        {
            var r = c.Invoke(action, w.A, (JsonObject)input.DeepClone(), invocation: invocation);
            if ((string?)r["status"] is not ("awaiting_confirmation" or "accepted")) return r;
            w.Clock.Now += TimeSpan.FromSeconds(5);
            Thread.Sleep(10);
        }
        throw new Failed("no end");
    }

    /// <summary>BR22: it waits, the person agrees, it is done once; the events and the record.</summary>
    private static void BR22Agreed()
    {
        using var w = new World();
        using var c = w.Paired();
        Writable(w, w.A);
        string id = Guid.CreateVersion7().ToString("D");
        var first = c.Invoke("file.organize", w.A, NewFolder(), invocation: id);
        True((string?)first["status"] == "awaiting_confirmation" && (string?)first["risk"] == "R3" && first["output"] is null, "it waits: " + first.ToJsonString());
        Wait(() => w.Window.Shown == 1, "shown");
        True(w.Window.Last is { ProjectName: "甲專案", Model: "Leaf-M1-V8.0-2B", Cloud: false, Client.Name: "leaf-desktop", Steps.Count: 1 }, "who asks and for what");
        Eq("awaiting_confirmation", (string?)c.Invoke("file.organize", w.A, NewFolder(), invocation: id)["status"], "asked again: still waiting");
        Denied("BRIDGE_SCHEMA", c.Invoke("file.organize", w.A, NewFolder("別的"), invocation: id), "the same ID for something else");
        Denied("BRIDGE_BUSY", c.Invoke("note.export", w.A, Export(w.NoteA, SomeRoot)), "one at a time");
        True(w.Window.Done == 0 && Row(w, id).StartsWith("started//R3/[\"files:1\"]", StringComparison.Ordinal), "nothing done yet: " + Row(w, id));
        w.Window.Answer.SetResult(true);
        var end = Ended(w, c, NewFolder(), id);
        True((string?)end["status"] == "succeeded" && (int)end["output"]!["done"]! == 1 && (string?)end["output"]!["items"]![0]!["newPath"] == "新", "done: " + end.ToJsonString());
        True(w.Window is { Done: 1, Shown: 1 } && Row(w, id).StartsWith("succeeded//", StringComparison.Ordinal), "once");
        Wait(() =>
        {
            c.Call("action.list");
            return c.Events.Any(e => (string?)e["method"] == "event.action.completed" && (string?)e["params"]!["status"] == "succeeded");
        }, "the event of the end");
        Eq("shown,approved", string.Join(",", c.Events.Where(e => (string?)e["method"] == "event.action.confirmation").Select(e => (string?)e["params"]!["state"])), "the events");

        w.Window.Next();
        w.Clock.Now += TimeSpan.FromMinutes(2);
        id = Guid.CreateVersion7().ToString("D");
        c.Invoke("note.export", w.A, Export(w.NoteA, SomeRoot), invocation: id);
        w.Window.Answer.SetResult(true);
        Eq("會議.md", (string?)Ended(w, c, Export(w.NoteA, SomeRoot), id, "note.export")["output"]!["relativePath"], "an export");
        Eq(LeafErrors.RegistryNotFound.Code, Error(c.Undo(id)), "Leaf Chat cannot undo it");
        Denied(LeafErrors.RegistryNotFound.Code, c.Invoke("note.export", w.A, Export(w.NoteB, SomeRoot)), "a note of another project");
    }

    /// <summary>BR23: refused, too late, taken back, the program left, the permission gone, revoked, 停止: nothing is done.</summary>
    private static void BR23NotDone()
    {
        using var w = new World();
        using var c = w.Paired();
        Writable(w, w.A);
        string Ask(Client from)
        {
            w.Clock.Now += TimeSpan.FromMinutes(2);
            w.Window.Next();
            string id = Guid.CreateVersion7().ToString("D");
            int shown = w.Window.Shown;
            JsonObject r = [];
            Wait(() => Error(r = from.Invoke("file.organize", w.A, NewFolder(), invocation: id)) != "BRIDGE_BUSY", "the one before is over");
            Eq("awaiting_confirmation", (string?)r["status"], "asked: " + r.ToJsonString());
            Wait(() => w.Window.Shown == shown + 1, "shown");
            return id;
        }
        void Ends(string id, string how) => Wait(() => Row(w, id).StartsWith(how, StringComparison.Ordinal), how);

        string no = Ask(c);
        w.Window.Answer.SetResult(false);
        Ends(no, "denied/BRIDGE_USER_REJECTED/");
        Denied("BRIDGE_USER_REJECTED", Ended(w, c, NewFolder(), no), "asked again with the same ID: the same answer");
        Eq(1, w.Window.Shown, "and the person is not asked again");

        string back = Ask(c);
        True((bool)c.Call("action.cancel", new JsonObject { ["invocationId"] = back })["result"]!["accepted"]!, "taken back");
        Ends(back, "cancelled/BRIDGE_CANCELLED/");

        using (var other = w.Again(c))
        {
            string left = Ask(other);
            other.Dispose();
            Ends(left, "cancelled/BRIDGE_CANCELLED/");
        }
        string closed = Ask(c);
        Ok(w.Store.SetWrite(w.A.Id, false), "the permission is taken away");
        w.Window.Answer.SetResult(true);
        Ends(closed, "failed/" + LeafErrors.RegistryAccessDenied.Code + "/");
        Ok(w.Store.SetWrite(w.A.Id, true), "again");
        Eq(0, w.Window.Done, "nothing was done");

        // taken away while it works: what comes next is not done
        bool before = false, after = true;
        w.Window.Carrying = still =>
        {
            before = still();
            w.Store.SetWrite(w.A.Id, false);
            after = still();
        };
        string mid = Ask(c);
        w.Window.Answer.SetResult(true);
        Ends(mid, "succeeded/");
        True(before && !after, "asked before every change");
        w.Window.Carrying = null;
        Ok(w.Store.SetWrite(w.A.Id, true), "again");

        w.Clock.Now += TimeSpan.FromMinutes(2);
        Denied("BRIDGE_CLOUD_DENIED", c.Invoke("file.organize", w.A, NewFolder(), cloud: true), "a cloud model");
        Wait(() => Error(c.Invoke("file.organize", w.A, NewFolder("bad"))) == LeafErrors.SourceInUse.Code, "a request that is not allowed is not shown");
        int seen = w.Window.Shown;
        Eq("succeeded", (string?)c.Invoke("file.organize", w.A, NewFolder(), dry: true)["status"], "a dry run");
        Eq(seen, w.Window.Shown, "the person is not asked");

        string revoked = Ask(c);
        w.Host.RevokeAll();
        Ends(revoked, "cancelled/BRIDGE_CANCELLED/");
        Eq(1, w.Window.Done, "only the one that was agreed to");

        w.Host.Dispose();
        w.ConfirmTime = TimeSpan.FromMilliseconds(300);
        w.Host = w.New();
        using (var d = w.Paired())
        {
            Writable(w, w.A);
            string late = Ask(d);
            Ends(late, "cancelled/BRIDGE_CONFIRM_EXPIRED/");
        }
        w.Host.Dispose();
        w.ConfirmTime = TimeSpan.FromMinutes(1);
        w.Host = w.New();
        using var e = w.Paired();
        string stop = Ask(e);
        w.Host.Dispose();
        True(Row(w, stop).StartsWith("cancelled/", StringComparison.Ordinal), "停止: " + Row(w, stop));
        Eq(1, w.Window.Done, "nothing more");
    }

    /// <summary>BR24: the same call at the same time, after a new start, and after a crash in the middle is never done twice.</summary>
    private static void BR24Once()
    {
        using var w = new World();
        using var c = w.Paired();
        using var d = w.Again(c);
        Writable(w, w.A);
        string id = Guid.CreateVersion7().ToString("D");
        var both = new[] { c, d }.Select(x => Task.Run(() => (string?)x.Invoke("file.organize", w.A, NewFolder(), invocation: id)["status"])).ToArray();
        Task.WaitAll(both);
        True(both.All(b => b.Result == "awaiting_confirmation"), "both wait for the one answer");
        w.Window.Answer.SetResult(true);
        Ended(w, c, NewFolder(), id);
        True(w.Window is { Shown: 1, Done: 1 }, "once");

        string crashed = Guid.CreateVersion7().ToString("D");
        w.Reg.Connection.Execute("INSERT INTO agent_actions SELECT ?, ?, created_at, actor_id, pairing_id, project_id, action_id, risk, input_hmac, targets, model_id, model_location, user_initiated, 'started', NULL, NULL " +
                                 "FROM agent_actions WHERE invocation_id = ? AND status = 'succeeded'", Guid.NewGuid().ToString("D"), crashed, id);
        w.Host.Dispose();
        w.Host = w.New();
        using var e = new Client(w.Pipe);
        e.Hello(c.PairingId, Client.Proof(c.Key, (string)e.Hello(c.PairingId)["result"]!["challenge"]!));
        var again = e.Invoke("file.organize", w.A, NewFolder(), invocation: id);
        True((string?)again["status"] == "succeeded" && again["output"] is null, "done before the new start: " + again.ToJsonString());
        Denied("BRIDGE_FAILED", e.Invoke("file.organize", w.A, NewFolder(), invocation: crashed), "not finished: not gone on with");
        True(w.Window is { Shown: 1, Done: 1 }, "still once");
    }

    /// <summary>BR25 (Y3, Y6 A): only the names in writable folders; the limits of 24 hours.</summary>
    private static void BR25Names()
    {
        using var w = new World();
        using var c = w.Paired();
        Writable(w, w.A);
        JsonObject List(Guid? root = null, string? folder = null)
        {
            var o = new JsonObject { ["kinds"] = new JsonArray("file") };
            if (root is { } r) o["rootId"] = Id(r);
            if (folder is not null) o["folder"] = folder;
            return c.Invoke("project.content.list", w.A, o);
        }
        var at = w.Source.RootId;
        Eq(0, (int)List()["output"]!["total"]!, "the folder is read-only");
        Denied(LeafErrors.RegistryNotFound.Code, List(at.Value), "nor when it is named");
        Ok(w.Reg.SetRootAccess(Me, at, RootAccess.ReadWrite), "改成可以寫入");
        var roots = (JsonArray)List()["output"]!["items"]!;
        True(roots.Count == 1 && (string?)roots[0]!["name"] == "資料夾" && (bool)roots[0]!["folder"]! && !((string)roots[0]!["relativePath"]!).Contains(':', StringComparison.Ordinal), "the folder's name, not where it is");
        var file = List(at.Value, "子")["output"]!["items"]![1]!;
        True((string?)file["relativePath"] == "子/大.bin" && (long)file["length"]! == 5_000_000_000 && (string?)file["modified"] == "2026-12-09T01:02:03.0000007Z", "the name, the size and the time: " + file.ToJsonString());
        var op = Op("rename", at.Value, "子/大.bin");
        (op["newName"], op["expectedLength"], op["expectedModified"]) = ("小.bin", file["length"]!.DeepClone(), file["modified"]!.DeepClone());
        Eq("succeeded", (string?)c.Invoke("file.organize", w.A, Organize(op), dry: true)["status"], "they can be sent back");
        Denied("BRIDGE_SCHEMA", c.Invoke("project.content.list", w.A, new JsonObject { ["folder"] = "子" }), "a folder without its root");

        w.Store.DayBytes = 100;
        var saved = c.Invoke("artifact.save", w.A, File1("a.txt", text: new string('a', 60)));
        Eq(null, Error(saved), "60 bytes");
        Eq("succeeded", (string?)c.Undo((string)saved["invocationId"]!)["status"], "taken back");
        Denied("BRIDGE_RATE_LIMIT", c.Invoke("artifact.save", w.A, File1("b.txt", text: new string('a', 60))), "it counts all the same");
        w.Clock.Now += TimeSpan.FromHours(25);
        Eq(null, Error(c.Invoke("artifact.save", w.A, File1("b.txt", text: new string('a', 60)))), "a day later");
        w.Store.DayRuns = 0;
        True(w.Store.CannotRun(w.A.Id) is { Code: "BRIDGE_RATE_LIMIT", Detail: "day" }, "so many extractions a day");
    }
}
