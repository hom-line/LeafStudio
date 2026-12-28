using System.Text.Json.Nodes;
using Leaf.Artifacts;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Bridge.Tests;

/// <summary>S6.45 BR32-BR34 (spec _handoff/S6_45_CHAT_TOOLS_SPEC_zh_TW.md, U1 and U6 A): the Leaf Chat inside Leaf Studio (no pipe, no pairing)
/// and 去背, 合併 PDF.</summary>
internal static partial class Program
{
    private sealed partial class Window
    {
        public Func<ProjectId, SourceId, Result<Stream>> Background = (_, _) => Result<Stream>.Success(new MemoryStream([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13]));
        public Func<ProjectId, IReadOnlyList<SourceId>, Result<Stream>> Merging = (_, _) => Result<Stream>.Success(new MemoryStream("%PDF-1.7 made"u8.ToArray()));
        public List<IReadOnlyList<SourceId>> Merged = [];

        public Task<Result<Stream>> RemoveBackground(ProjectId project, SourceId source, CancellationToken cancel) => Task.FromResult(Background(project, source));

        public Task<Result<Stream>> MergePdf(ProjectId project, IReadOnlyList<SourceId> sources, CancellationToken cancel)
        {
            Merged.Add(sources);
            return Task.FromResult(Merging(project, sources));
        }
    }

    private static JsonObject Local(World w, string action, ProjectInfo? project, JsonObject input, CancellationToken cancel = default) =>
        w.Host.InvokeLocal(action, project?.Id.Value, input, "Leaf-M1-V8.0-2B", true, cancel).GetAwaiter().GetResult();

    private static string Status(JsonObject r) => (string?)r["status"] ?? "";

    /// <summary>BR32 (U1 A): the same checks, permissions, limits and record as the pipe, without a pairing; R2 and its undo.</summary>
    private static void BR32Local()
    {
        using var w = new World();
        True(w.Host.Paired is null, "nobody is paired");
        var none = Local(w, "project.list", null, new JsonObject());
        Eq("succeeded", Status(none), "project.list");
        Eq(0, ((JsonArray)none["output"]!["projects"]!).Count, "nothing is open to Leaf Chat yet");
        Ok(w.Store.SetRead(w.A.Id, true), "read A");
        var listed = Local(w, "project.list", null, new JsonObject());
        True(((JsonArray)listed["output"]!["projects"]!).Any(p => (string?)p!["id"] == Id(w.A.Id.Value)) && !((JsonArray)listed["output"]!["projects"]!).Any(p => (string?)p!["id"] == Id(w.B.Id.Value)),
            "A, not B");
        Denied(LeafErrors.RegistryNotFound.Code, Local(w, "note.read", w.B, new JsonObject { ["noteId"] = Id(w.NoteB.Id.Value) }), "B is not open to Leaf Chat");
        var read = Local(w, "note.read", w.A, new JsonObject { ["noteId"] = Id(w.NoteA.Id.Value) });
        Eq("succeeded", Status(read), "note.read in A");
        Denied(BridgeFault.Schema, Local(w, "note.read", w.A, new JsonObject { ["noteId"] = "not an id" }), "a wrong argument");
        Denied(BridgeFault.Unsupported, Local(w, "terminal.run", w.A, new JsonObject()), "an action that is not there");

        // the record: this program's own pairing, local
        var rows = w.Reg.Connection.Query("SELECT pairing_id, model_location, model_id, user_initiated FROM agent_actions WHERE action_id = 'note.read' ORDER BY created_at");
        True(rows.Count == 3 && rows.All(r => r[0] == Id(BridgeHost.LocalPairingId) && r[1] == "local" && r[2] == "Leaf-M1-V8.0-2B"), "recorded as the Leaf Chat inside Leaf Studio");

        // R2: not without the edit permission; then a draft, and its undo
        var draft = new JsonObject { ["title"] = "會議整理", ["markdown"] = "三月五日" };
        Denied(BridgeStore.NoWrite.Code, Local(w, "note.create_draft", w.A, draft), "read only");
        Ok(w.Store.SetWrite(w.A.Id, true), "write A");
        var made = Local(w, "note.create_draft", w.A, draft);
        Eq("succeeded", Status(made), "a draft");
        string invocation = (string)made["invocationId"]!;
        var undone = Local(w, BridgeContract.Undo, null, new JsonObject { ["invocationId"] = invocation });
        Eq("succeeded", Status(undone), "taken back");
        Eq("already taken back", (string?)Local(w, BridgeContract.Undo, null, new JsonObject { ["invocationId"] = invocation })["summary"], "again: the same");
        Denied(BridgeFault.Schema, Local(w, BridgeContract.Undo, null, new JsonObject()), "undo without its invocation");

        // after 停止 (the host is gone) nothing more
        w.Host.Dispose();
        Denied(BridgeFault.Revoked, Local(w, "project.list", null, new JsonObject()), "after the host stopped");
        w.Host = w.New();
    }

    /// <summary>BR33 (U4 A): R3 waits for Leaf Studio's window, then answers what was done; 停止 takes it back while it waits.</summary>
    private static void BR33LocalAsk()
    {
        using var w = new World();
        Ok(w.Store.SetRead(w.A.Id, true), "read");
        Ok(w.Store.SetWrite(w.A.Id, true), "write");
        w.Window.Next();
        var asking = w.Host.InvokeLocal("note.export", w.A.Id.Value, Export(w.NoteA, SomeRoot), "m", true, CancellationToken.None);
        Wait(() => w.Window.Shown == 1, "the window asks");
        True(!asking.IsCompleted, "it waits for the person");
        w.Window.Answer.SetResult(true);
        var done = asking.GetAwaiter().GetResult();
        Eq("succeeded", Status(done), "exported after 同意: " + done.ToJsonString());
        Eq(1, w.Window.Done, "carried out once");

        w.Window.Next();
        var no = w.Host.InvokeLocal("note.export", w.A.Id.Value, Export(w.NoteA, SomeRoot), "m", true, CancellationToken.None);
        Wait(() => w.Window.Shown == 2, "asked again");
        w.Window.Answer.SetResult(false);
        Denied(BridgeFault.Rejected, no.GetAwaiter().GetResult(), "不同意");
        Eq(1, w.Window.Done, "nothing more done");

        w.Window.Next();
        using var stop = new CancellationTokenSource();
        var stopped = w.Host.InvokeLocal("note.export", w.A.Id.Value, Export(w.NoteA, SomeRoot), "m", true, stop.Token);
        Wait(() => w.Window.Shown == 3, "asked a third time");
        stop.Cancel();
        var r = stopped.GetAwaiter().GetResult();
        Eq("cancelled", Status(r), "停止 takes it back");
        Eq(1, w.Window.Done, "still nothing more done");
    }

    /// <summary>BR34 (U6 A): image.remove_background and pdf.merge: a new artifact to review, from the sources Leaf Studio copied; nothing of the
    /// person's changes; failures add nothing; undo.</summary>
    private static void BR34Made()
    {
        using var w = new World();
        string folder = Path.Combine(w.Dir, "圖片");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "貓.png"), [0x89, 0x50, 0x4E, 0x47, 9, 9]);
        File.WriteAllBytes(Path.Combine(folder, "報告.pdf"), "%PDF-1.4 x"u8.ToArray());
        var root = Ok(w.Reg.RegisterRoot(Me, w.A.Id, folder, RootAccess.Read), "root");
        var picture = Ok(w.Art.RegisterSource(Me, w.A.Id, root.Id, "貓.png", "image/png"), "picture");
        var pdf = Ok(w.Art.RegisterSource(Me, w.A.Id, root.Id, "報告.pdf", "application/pdf"), "pdf");
        Ok(w.Store.SetRead(w.A.Id, true), "read");
        True(BridgeContract.Actions.Contains("image.remove_background") && BridgeContract.Actions.Contains("pdf.merge"), "two new actions");
        Eq("R2", BridgeContract.Risk("image.remove_background"), "去背 adds something");
        Eq("R2", BridgeContract.Risk("pdf.merge"), "合併 adds something");
        foreach (string a in BridgeContract.Actions.Append(BridgeContract.Undo))
            True(!BridgeContract.ToolSchema(a).ToJsonString().Contains("$ref", StringComparison.Ordinal), "a model's schema has no $ref: " + a);

        JsonObject Bg(Guid source) => new() { ["sourceId"] = Id(source) };
        Denied(BridgeStore.NoWrite.Code, Local(w, "image.remove_background", w.A, Bg(picture.Id.Value)), "read only");
        Ok(w.Store.SetWrite(w.A.Id, true), "write");
        Denied(LeafErrors.ArtifactFormat.Code, Local(w, "image.remove_background", w.A, Bg(w.Source.Id.Value)), "a text file is not a picture");
        Denied(LeafErrors.RegistryNotFound.Code, Local(w, "image.remove_background", w.A, Bg(Guid.CreateVersion7())), "no such source");
        int before = w.Reg.Connection.Query("SELECT 1 FROM artifacts").Count;
        var made = Local(w, "image.remove_background", w.A, Bg(picture.Id.Value));
        Eq("succeeded", Status(made), "去背: " + made.ToJsonString());
        Eq("review_required", (string?)made["output"]!["state"], "for the person to review");
        var id = ArtifactId.FromGuid(Guid.Parse((string)made["output"]!["artifactId"]!));
        var info = Ok(w.Art.GetArtifact(Me, id), "the new artifact");
        True(info is { MediaType: "image/png", FileName: "貓-去背.png" }, "a PNG named after the picture: " + info.FileName);
        True(w.Reg.Connection.Query("SELECT 1 FROM provenance WHERE artifact_id = ? AND source_id = ? AND relation = 'derived_from'", LeafIds.Format(id), LeafIds.Format(picture.Id)).Count == 1,
            "it comes from the picture");
        True(File.ReadAllBytes(Path.Combine(folder, "貓.png")).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 9, 9 }), "the picture did not change");
        Eq("succeeded", Status(Local(w, BridgeContract.Undo, null, new JsonObject { ["invocationId"] = (string)made["invocationId"]! })), "去背 taken back");

        // a failure adds nothing
        w.Window.Background = (_, _) => Result<Stream>.Fail(LeafErrors.ToolUnavailable, "BG_MODEL_MISSING");
        int now = w.Reg.Connection.Query("SELECT 1 FROM artifacts").Count;
        Denied(LeafErrors.ToolUnavailable.Code, Local(w, "image.remove_background", w.A, Bg(picture.Id.Value)), "no background model");
        w.Window.Background = (_, _) => Result<Stream>.Success(new MemoryStream(new byte[(int)BridgeActions.MaxMadeBytes + 1]));
        Denied(LeafErrors.ArtifactTooLarge.Code, Local(w, "image.remove_background", w.A, Bg(picture.Id.Value)), "too large");
        Eq(now, w.Reg.Connection.Query("SELECT 1 FROM artifacts").Count, "nothing added by the failures");
        True(now > before, "the first one was added");

        // 合併 PDF: the order given, PDFs and pictures only, at least two
        JsonObject Merge(params Guid[] ids) => new() { ["sourceIds"] = new JsonArray([.. ids.Select(i => (JsonNode)Id(i))]), ["fileName"] = "全部" };
        Denied(BridgeFault.Schema, Local(w, "pdf.merge", w.A, Merge(pdf.Id.Value)), "one is not a merge");
        Denied(BridgeFault.Schema, Local(w, "pdf.merge", w.A, Merge(pdf.Id.Value, pdf.Id.Value)), "the same one twice");
        Denied(LeafErrors.ArtifactFormat.Code, Local(w, "pdf.merge", w.A, Merge(pdf.Id.Value, w.Source.Id.Value)), "a text file is not merged");
        var merged = Local(w, "pdf.merge", w.A, Merge(pdf.Id.Value, picture.Id.Value));
        Eq("succeeded", Status(merged), "合併: " + merged.ToJsonString());
        True(w.Window.Merged.Last().SequenceEqual([pdf.Id, picture.Id]), "in the order given");
        var pdfInfo = Ok(w.Art.GetArtifact(Me, ArtifactId.FromGuid(Guid.Parse((string)merged["output"]!["artifactId"]!))), "the merged artifact");
        True(pdfInfo is { MediaType: "application/pdf", FileName: "全部.pdf" }, "a PDF with the given name: " + pdfInfo.FileName);
        Denied(LeafErrors.FileNameInvalid.Code, Local(w, "pdf.merge", w.A, new JsonObject { ["sourceIds"] = new JsonArray(Id(pdf.Id.Value), Id(picture.Id.Value)), ["fileName"] = "CON" }),
            "a device name");
    }

    /// <summary>BR35 (agy S6.45 #3, #4, #5, #11): ④ knows who asked; 停止 before anything is done; 去背 takes what it can read; Leaf Studio's own
    /// Leaf Chat has its own limits; a project closed while the window asked gives no file names.</summary>
    private static void BR35AgyFixes()
    {
        using var w = new World();
        Ok(w.Store.SetRead(w.A.Id, true), "read");
        Ok(w.Store.SetWrite(w.A.Id, true), "write");
        string folder = Path.Combine(w.Dir, "圖片");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "掃描.bmp"), [0x42, 0x4D, 0, 0]);
        File.WriteAllText(Path.Combine(folder, "文.pdf"), "%PDF-1.4");
        var root = Ok(w.Reg.RegisterRoot(Me, w.A.Id, folder, RootAccess.Read), "root");
        var bmp = Ok(w.Art.RegisterSource(Me, w.A.Id, root.Id, "掃描.bmp", "image/bmp"), "bmp");
        var pdf = Ok(w.Art.RegisterSource(Me, w.A.Id, root.Id, "文.pdf", "application/pdf"), "pdf");

        // #3: translate.prepare tells Leaf Studio which pairing asked (here: its own Leaf Chat, with nobody paired on the pipe)
        True(w.Host.Paired is null, "nobody paired");
        Eq("succeeded", Status(Local(w, "translate.prepare", w.A, new JsonObject { ["sourceId"] = Id(pdf.Id.Value) })), "④ prepared");
        Eq(BridgeHost.LocalPairingId, w.Window.Callers.Last(), "as Leaf Studio's own Leaf Chat");

        // #4: 停止 first: nothing is written, not even taken back
        using (var stopped = new CancellationTokenSource())
        {
            stopped.Cancel();
            int notes = w.Reg.Connection.Query("SELECT 1 FROM notes").Count;
            var r = Local(w, "note.create_draft", w.A, new JsonObject { ["title"] = "停", ["markdown"] = "x" }, stopped.Token);
            True(Status(r) is "cancelled" or "denied", "stopped: " + r.ToJsonString());
            Eq(notes, w.Reg.Connection.Query("SELECT 1 FROM notes").Count, "no draft");
            Eq("cancelled", Status(Local(w, BridgeContract.Undo, null, new JsonObject { ["invocationId"] = Guid.CreateVersion7().ToString("D") }, stopped.Token)), "undo stopped too");
        }

        // #5: 去背 only for PNG, JPEG, WebP
        Denied(LeafErrors.ArtifactFormat.Code, Local(w, "image.remove_background", w.A, new JsonObject { ["sourceId"] = Id(bmp.Id.Value) }), "a BMP is not read by ⑥");

        // #11: the program outside and Leaf Chat inside have separate limits
        using var c = w.Paired();
        for (int i = 0; i < BridgeHost.MaxPerMinute; i++) Local(w, "project.list", null, new JsonObject());
        Eq(BridgeFault.RateLimit, Error(Local(w, "project.list", null, new JsonObject())), "Leaf Chat inside reached its limit");
        True(c.Invoke("project.list", null, new JsonObject())["error"] is null, "the program outside still may");

        // #11: closed while the window asked: no file names to Leaf Chat inside either
        using var later = new World();
        Ok(later.Store.SetRead(later.A.Id, true), "read");
        Ok(later.Store.SetWrite(later.A.Id, true), "write");
        later.Window.Next();
        later.Window.Carrying = _ => Ok(later.Store.SetRead(later.A.Id, false), "closed meanwhile");
        var asking = later.Host.InvokeLocal("note.export", later.A.Id.Value, Export(later.NoteA, SomeRoot), "m", true, CancellationToken.None);
        Wait(() => later.Window.Shown == 1, "asked");
        later.Window.Answer.SetResult(true);
        var closed = asking.GetAwaiter().GetResult();
        True(closed["output"] is null, "no file names: " + closed.ToJsonString());
    }
}
