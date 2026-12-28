using System.Text;
using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Search;
using Leaf.Tasks;

namespace Leaf.Tools.Tests;

internal static partial class Program
{
    // ------------------------------------------------------------------ TL10

    private static void TL10Export()
    {
        using var w = new World();
        var para = Para("繁體中文段落 with **text**");
        var table = B("table", """{"columns":[{"name":"n","type":"text"},{"name":"v","type":"number"}],"rows":[["x","1"],["y","2"]]}""");
        var formula = B("formula", """{"latex":"E = mc^2","display":true}""");
        var note = w.Note("export me", para, table, formula);
        foreach (var (format, info) in NoteExportTool.Formats)
        {
            var r = w.RunOne(Alice, new ToolStep(StandardTools.NoteExport, NoteExportTool.Version, null, NoteParams(note, format)));
            Eq("succeeded", r.Outcome, format + ": exported");
            var a = Ok(w.Art.GetArtifact(Alice, r.Outputs.Single()), format + ": artifact");
            Eq(info.MediaType, a.MediaType, format + ": media type");
            Eq(ArtifactState.Ready, a.State, format + ": no review needed");
            True(a.FileName.EndsWith(info.Extension, StringComparison.Ordinal), format + ": file name " + a.FileName);
            string text = Text(w.Art, a.Id);
            Eq(NoteExportTool.Render(note.Document, info.Format), text, format + ": the content is the rendered note");
            var block = BlockCopy.CopyAs(table, info.Format);
            var plainTable = BlockCopy.CopyAs(table, CopyFormat.PlainText);
            string? expected = block.Ok ? block.Value : plainTable.Ok ? plainTable.Value : null;
            if (expected is not null) True(text.Contains(expected, StringComparison.Ordinal), format + ": the table is copied as BlockCopy copies it");
            else True(!text.Contains("x,1", StringComparison.Ordinal) && !text.Contains("| x", StringComparison.Ordinal), format + ": a table with neither format is left out");
            True(text.Contains(Ok(BlockCopy.CopyAs(para, info.Format) is { Ok: true } p ? p : BlockCopy.CopyAs(para, CopyFormat.PlainText), "para"),
                StringComparison.Ordinal), format + ": the paragraph too");
            var rec = w.Call(r.CallId);
            True(rec.InputsJson.Contains(G(note.Id), StringComparison.Ordinal) && rec.InputsJson.Contains("\"revision\":1", StringComparison.Ordinal),
                format + ": the record names the note and its revision");
            True(rec.OutputsJson!.Contains(G(a.Id), StringComparison.Ordinal), format + ": and the output");
        }
        Eq("繁體中文段落 with **text**", Ok(BlockCopy.CopyAs(para, CopyFormat.Markdown), "markdown para"), "BlockCopy keeps the text");

        // Artifact export: to a folder registered on the task's project, a new file with the same hash.
        var pdf = w.MakePdf("report.pdf");
        Directory.CreateDirectory(Path.Combine(w.Export, "out"));   // S6.3: an export goes into an existing folder
        string Root(RootInfo r) => new JsonObject { ["root"] = G(r.Id), ["subfolder"] = "out" }.ToJsonString();
        var ex = w.RunOne(Alice, new ToolStep(StandardTools.ArtifactExport, "1.0.0", [Ref(pdf)], Root(w.ExportRoot)), "io");
        Eq("succeeded", ex.Outcome, "exported (" + ex.Failure + ")");
        var missingFolder = w.RunOne(Alice, new ToolStep(StandardTools.ArtifactExport, "1.0.0", [Ref(pdf)],
            new JsonObject { ["root"] = G(w.ExportRoot.Id), ["subfolder"] = "missing" }.ToJsonString()), "io");
        Eq("failed", missingFolder.Outcome, "a folder that does not exist");
        True(ReferenceEquals(missingFolder.Failure!.Error, LeafErrors.SourceOutsideRoot) && missingFolder.Failure.Detail == "no_such_folder", "no_such_folder: " + missingFolder.Failure);
        Eq(0, ex.Outputs.Count, "an export makes no artifact");
        string file = Path.Combine(w.Export, "out", "report.pdf");
        True(File.Exists(file), "the file is in the registered folder");
        Eq(pdf.Sha256, Sha(File.ReadAllBytes(file)), "with the artifact's content");
        var exRec = w.Call(ex.CallId);
        var exports = (JsonNode.Parse(exRec.OutputsJson!)!["exports"] as JsonArray)!;
        Eq(1, exports.Count, "the export is recorded");
        Eq(pdf.Sha256, (string)exports[0]!["sha256"]!, "with its hash");
        Eq("out\\report.pdf", ((string)exports[0]!["relative_path"]!).Replace('/', '\\'), "and its path inside the folder");
        var again = w.RunOne(Alice, new ToolStep(StandardTools.ArtifactExport, "1.0.0", [Ref(pdf)], Root(w.ExportRoot)), "io");
        Eq("succeeded", again.Outcome, "exported again");
        True(File.Exists(Path.Combine(w.Export, "out", "report (2).pdf")), "never over the first file");
        Eq(pdf.Sha256, Sha(File.ReadAllBytes(file)), "the first file is unchanged");

        string qDir = Path.Combine(w.Dir, "q-export");
        Directory.CreateDirectory(qDir);
        var qRoot = Ok(w.Reg.RegisterRoot(Alice, w.Q.Id, qDir, RootAccess.ReadWrite), "Q's folder");
        var wrong = w.RunOne(Alice, new ToolStep(StandardTools.ArtifactExport, "1.0.0", [Ref(pdf)], Root(qRoot)), "io");
        Eq("failed", wrong.Outcome, "a folder of another project");
        Eq(LeafErrors.ToolPermissionDenied.Code, wrong.Task!.ErrorCode, "refused");
        Eq("export_root", wrong.Failure!.Detail, "export_root");
        Eq(0, Directory.EnumerateFileSystemEntries(qDir).Count(), "nothing was written there");
        var bad = w.RunOne(Alice, new ToolStep(StandardTools.ArtifactExport, "1.0.0", [Ref(pdf)], """{"root":"not-a-root"}"""), "io");
        Eq(LeafErrors.ToolInputInvalid.Code, bad.Task!.ErrorCode, "a root that is not an ID");
        Code(LeafErrors.TaskInvalid, w.Bus.Submit(Alice, w.P.Id, new ToolTaskRequest("t", [new ToolStep(StandardTools.ArtifactExport, "1.0.0", [Ref(pdf)], Root(w.ExportRoot))], "cpu")),
            "the task's resource class must be the tool's", "resource_class");

        // The engine tool is only registered: checked and recorded, then unavailable.
        var engine = w.RunOne(Alice, new ToolStep(StandardTools.DspEngine, "0.9.2", [Ref(pdf)], """{"operation":"render"}"""));
        Eq("failed", engine.Outcome, "the engine tool");
        Eq(LeafErrors.ToolUnavailable.Code, engine.Task!.ErrorCode, "unavailable");
        Eq("adapter_not_connected", engine.Failure!.Detail, "not connected yet");
        var engineRec = w.Call(engine.CallId);
        Eq("not_retryable", engineRec.Retryability, "not retryable");
        True(engineRec.LogRef is not null, "its log is kept");
    }

    // ------------------------------------------------------------------ TL11

    private static void TL11Ocr()
    {
        string exe = TesseractExe() ?? throw new Failed("Tesseract not found (TESSERACT_CMD or C:\\Program Files\\Tesseract-OCR\\tesseract.exe)");
        using var w = new World(exe);
        byte[] png = File.ReadAllBytes(SamplePng());
        var image = w.Make(w.P.Id, "english.png", "image/png", png);
        var r = w.RunOne(Agent, new ToolStep("leaf.ocr", "1.0.0", [Ref(image)], """{"languages":"eng"}"""));
        Eq("succeeded", r.Outcome, "recognised");
        var a = Ok(w.Art.GetArtifact(Alice, r.Outputs.Single()), "the text");
        Eq(ArtifactState.ReviewRequired, a.State, "an OCR result always needs review");
        Eq("text/plain", a.MediaType, "plain text");
        var direct = new NativeOcr(exe, NewDir("direct-ocr")).Recognize(png, "eng");
        string expected = string.Join("\n", direct.Lines.Select(l => l.Text));
        True(expected.Length > 10, "the sample has text");
        Eq(expected, Text(w.Art, a.Id), "the same lines as NativeOcr");
        var lineage = Ok(w.Art.GetArtifactLineage(Alice, a.Id), "lineage");
        True(lineage.Any(e => e.Link.Relation == Relation.DerivedFrom && e.Link.Input == image.Id), "derived from the image");
        True(w.Call(r.CallId).LogRef is not null, "the log is kept");
        var cached = w.RunOne(Agent, new ToolStep("leaf.ocr", "1.0.0", [Ref(image)], """{"languages":"eng"}"""));
        Eq("cached", cached.Outcome, "the same image again comes from the cache");
        Eq(a.Id, cached.Outputs.Single(), "the same text artifact");

        using var none = new World(Path.Combine(w.Dir, "no-such", "tesseract.exe"));
        var image2 = none.Make(none.P.Id, "english.png", "image/png", png);
        var missing = none.RunOne(Alice, new ToolStep("leaf.ocr", "1.0.0", [Ref(image2)]));
        Eq("failed", missing.Outcome, "without Tesseract");
        Eq(LeafErrors.ToolUnavailable.Code, missing.Task!.ErrorCode, "unavailable, not a made-up success");
        Eq("tesseract_missing", missing.Failure!.Detail, "tesseract_missing");
        Eq(0, missing.Outputs.Count, "no output");
    }

    // ------------------------------------------------------------------ TL12

    private static void TL12Cache()
    {
        var counter = new Fake(r => OneText("count of " + r.Artifacts[0].Info.FileName));
        using var w = new World(null, (M("test.count", ReadCreate, minIn: 1, maxIn: 1, keepsLog: false, cacheable: true), counter));
        var note = w.Note("cached", Para("version one"));
        var step = new ToolStep(StandardTools.NoteExport, NoteExportTool.Version, null, NoteParams(note, "markdown"));
        var first = w.RunOne(Alice, step);
        Eq("succeeded", first.Outcome, "first run");
        int count = w.ArtifactCount();
        var second = w.RunOne(Alice, step);
        Eq("cached", second.Outcome, "second run comes from the cache");
        Eq(first.Outputs.Single(), second.Outputs.Single(), "the same artifact");
        Eq(count, w.ArtifactCount(), "nothing new was made");
        True(Ok(w.Tasks.GetSteps(Alice, second.Task!.Id), "steps")[0].Done, "the step is done with the cached artifact");
        Eq(w.Call(first.CallId).CacheKey, w.Call(second.CallId).CacheKey, "the same key");
        True(w.Call(first.CallId).CacheKey is { Length: 64 }, "a key was registered");
        var html = w.RunOne(Alice, new ToolStep(StandardTools.NoteExport, NoteExportTool.Version, null, NoteParams(note, "html")));
        Eq("succeeded", html.Outcome, "other parameters are another key");

        // The note changes: a new revision is a new key, and the old entry is invalid.
        Ok(w.Notes.SaveRevision(Alice, note.Id, note.Revision, Doc(Para("version two"))), "new revision");
        var third = w.RunOne(Alice, step);
        Eq("succeeded", third.Outcome, "the changed note runs again");
        True(third.Outputs.Single() != first.Outputs.Single(), "a new artifact");
        Code(LeafErrors.CacheInvalidated, w.Search.GetCache(Alice, w.Call(first.CallId).CacheKey!), "the old entry", "note_changed");

        // A fake tool counts its runs.
        var t = w.MakeText("a.txt", "a");
        Eq("succeeded", w.RunOne(Agent, new ToolStep("test.count", "1.0.0", [Ref(t)])).Outcome, "count 1");
        var hit = w.RunOne(Agent, new ToolStep("test.count", "1.0.0", [Ref(t)]));
        Eq("cached", hit.Outcome, "count again");
        Eq(1, counter.Runs, "the tool ran once");
        string key = w.Call(hit.CallId).CacheKey!;
        // A grant revoked: the entry depends on it.
        Ok(w.Reg.Revoke(Alice, w.AgentGrant.Id), "revoke agent-a");
        Ok(w.Reg.Grant(Alice, w.P.Id, Agent, GrantAccess.Edit, w.Clock.Now.AddDays(1)), "a new grant");
        Eq("succeeded", w.RunOne(Agent, new ToolStep("test.count", "1.0.0", [Ref(t)])).Outcome, "runs again under the new grant");
        Eq(2, counter.Runs, "the tool ran again");
        Code(LeafErrors.CacheInvalidated, w.Search.GetCache(Alice, key), "the old entry", "grant_revoked");

        // The input's source has a new version: the input is stale (refused), and the entry is invalid.
        string src = Path.Combine(w.Dir, "src");
        Directory.CreateDirectory(src);
        var root = Ok(w.Reg.RegisterRoot(Alice, w.P.Id, src, RootAccess.Read), "source folder");
        File.WriteAllText(Path.Combine(src, "s.txt"), "source one");
        var source = Ok(w.Art.RegisterSource(Alice, w.P.Id, root.Id, "s.txt", "text/plain"), "source");
        var derived = w.Make(w.P.Id, "d.txt", "text/plain", Encoding.UTF8.GetBytes("from the source"), false,
            new ProvenanceLink(Relation.ExtractedFrom, source.Id, null));
        var made = w.RunOne(Alice, new ToolStep("test.count", "1.0.0", [Ref(derived)]));
        Eq("succeeded", made.Outcome, "from the derived artifact");
        string sourceKey = w.Call(made.CallId).CacheKey!;
        Ok(w.Search.GetCache(Alice, sourceKey), "valid before the source changes");
        File.WriteAllText(Path.Combine(src, "s.txt"), "source two");
        Ok(w.Art.RegisterSource(Alice, w.P.Id, root.Id, "s.txt", "text/plain"), "source version 2");
        Code(LeafErrors.ToolInputInvalid, w.Bus.Submit(Alice, w.P.Id, new ToolTaskRequest("t", [new ToolStep("test.count", "1.0.0", [Ref(derived)])])),
            "the stale input is refused when submitting", "input_stale");
        Code(LeafErrors.CacheInvalidated, w.Search.GetCache(Alice, sourceKey), "the entry made from the old source");
    }

    // ------------------------------------------------------------------ TL13

    private static void TL13Failures()
    {
        TaskId? cancelMe = null;
        TaskStore? second = null;
        var slow = new Fake(r => { r.Cancel.WaitHandle.WaitOne(TimeSpan.FromSeconds(10)); return OneText("late"); });
        var asks = new Fake(r =>
        {
            Ok(second!.RequestCancel(Alice, cancelMe!.Value), "cancel from another connection");
            r.Cancel.WaitHandle.WaitOne(TimeSpan.FromSeconds(10));
            return OneText("late");
        });
        var thrower = new Fake(_ => throw new InvalidOperationException("boom with password=hunter2"));
        var failer = new Fake(r =>
        {
            r.Log("about to fail, token: xyz123456");
            return ToolOutcome.Fail(LeafErrors.ToolFailed, "exit_3", 3, "run it with password=abc123 again");
        });
        var logger = new Fake(r =>
        {
            r.Log("connecting with password=hunter2 and Authorization: Bearer abcdefghijklmnop");
            r.Log("token: xyz123456 then sk-ABCDEFGHIJKLMNOPQRSTUV");
            r.Log("ordinary line 42");
            return OneText("done");
        });
        using var w = new World(null,
            (M("test.slow", ReadCreate, timeout: 1), slow),
            (M("test.cancel", ReadCreate, timeout: 60), asks),
            (M("test.patient", ReadCreate, timeout: 60), slow),
            (M("test.throw", ReadCreate), thrower),
            (M("test.fail", ReadCreate, RiskTier.Medium, Idempotency.NeverRetry), failer),
            (M("test.log", ReadCreate), logger));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var timedOut = w.RunOne(Alice, new ToolStep("test.slow", "1.0.0"));
        Eq("timed_out", timedOut.Outcome, "the time limit");
        True(sw.Elapsed.TotalSeconds is >= 0.9 and < 8, "stopped near its limit: " + sw.Elapsed.TotalSeconds);
        Eq(TaskState.Failed, timedOut.Task!.State, "the task failed");
        Eq(LeafErrors.ToolTimeout.Code, timedOut.Task.ErrorCode, "the time-out error");
        var tr = w.Call(timedOut.CallId);
        Eq("retryable", tr.Retryability, "a time-out can be retried");
        Eq("unavailable", tr.ErrorCategory, "its category");

        using (var reg2 = w.Second())
        {
            second = Ok(TaskStore.Create(reg2, Ok(ArtifactStore.Create(reg2, w.Data), "store 2")), "tasks 2");
            var (task, lease) = w.Start(Alice, "cpu", new ToolStep("test.cancel", "1.0.0"));
            cancelMe = task.Id;
            var cancelled = Ok(w.Bus.RunStep(Worker, lease, 0), "run and cancel");
            Eq("cancelled", cancelled.Outcome, "stopped by the cancel request");
            Eq(TaskState.Cancelled, Ok(w.Tasks.GetTask(Alice, task.Id), "task").State, "the task is cancelled");
            Eq("cancelled", w.Call(cancelled.CallId).Outcome, "recorded");
        }

        using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300)))
        {
            var stopped = w.RunOne(Alice, new ToolStep("test.patient", "1.0.0"), cancel: cts.Token);
            Eq("cancelled", stopped.Outcome, "stopped by the caller's token");
            Eq(TaskState.Failed, stopped.Task!.State, "the task failed");
            Eq(LeafErrors.ToolFailed.Code, stopped.Task.ErrorCode, "the tool-failed error");
        }

        var thrown = w.RunOne(Alice, new ToolStep("test.throw", "1.0.0"));
        Eq("failed", thrown.Outcome, "an exception");
        Eq(LeafErrors.ToolFailed.Code, thrown.Task!.ErrorCode, "the tool-failed error");
        Eq("exception:InvalidOperationException", thrown.Failure!.Detail, "the exception's type, not its message");
        var thrownRec = w.Call(thrown.CallId);
        Eq("internal", thrownRec.ErrorCategory, "internal");
        True(thrownRec.Hypothesis is null && thrownRec.VerifiedRootCause is null, "no root cause is guessed");
        True(!Text(w.Art, thrownRec.LogRef!.Value).Contains("hunter2", StringComparison.Ordinal), "the message is not in the log");

        var failed = w.RunOne(Alice, new ToolStep("test.fail", "1.0.0"));
        var fr = w.Call(failed.CallId);
        Eq((int?)3, fr.ExitCode, "the exit code");
        Eq("person_decides", fr.Retryability, "a never-retry task: a person decides");
        True(fr.ReproSteps is not null && !fr.ReproSteps.Contains("abc123", StringComparison.Ordinal) && fr.ReproSteps.Contains(Scrub.Mask, StringComparison.Ordinal),
            "the repro steps are scrubbed");
        True(!Text(w.Art, fr.LogRef!.Value).Contains("xyz123456", StringComparison.Ordinal), "the failing tool's log is scrubbed");

        var logged = w.RunOne(Alice, new ToolStep("test.log", "1.0.0"));
        Eq("succeeded", logged.Outcome, "logged");
        var lr = w.Call(logged.CallId);
        string log = Text(w.Art, lr.LogRef!.Value);
        foreach (string secret in new[] { "hunter2", "abcdefghijklmnop", "xyz123456", "sk-ABCDEFGHIJKLMNOPQRSTUV" })
            True(!log.Contains(secret, StringComparison.Ordinal), "the log has no " + secret);
        True(log.Contains(Scrub.Mask, StringComparison.Ordinal) && log.Contains("ordinary line 42", StringComparison.Ordinal), "masked, the rest kept");
        Eq(ArtifactState.Ready, Ok(w.Art.GetArtifact(Alice, lr.LogRef.Value), "log artifact").State, "the log is a ready artifact");

        // A root cause is a person's to write, once.
        Code(LeafErrors.ToolPermissionDenied, w.Bus.AnnotateFailure(Agent, thrown.CallId, "h", null), "an agent", "only_users");
        Code(LeafErrors.RegistryNotFound, w.Bus.AnnotateFailure(Bob, thrown.CallId, "h", null), "bob");
        var noted = Ok(w.Bus.AnnotateFailure(Alice, thrown.CallId, "maybe the fake tool, token=zzz999", null), "a hypothesis");
        True(noted.Hypothesis!.Contains(Scrub.Mask, StringComparison.Ordinal) && !noted.Hypothesis.Contains("zzz999", StringComparison.Ordinal), "scrubbed");
        Code(LeafErrors.ToolInputInvalid, w.Bus.AnnotateFailure(Alice, thrown.CallId, "again", null), "a second hypothesis", "already_written");
        Eq("it throws on purpose", Ok(w.Bus.AnnotateFailure(Alice, thrown.CallId, null, "it throws on purpose"), "verified").VerifiedRootCause, "the verified cause");
        Code(LeafErrors.ToolInputInvalid, w.Bus.AnnotateFailure(Alice, logged.CallId, "h", null), "a call that succeeded", "not_failed");
        Code(LeafErrors.ToolInputInvalid, w.Bus.AnnotateFailure(Alice, timedOut.CallId, new string('x', ToolBus.MaxNote + 1), null), "too long", "length");

        // Scrub by itself.
        foreach (var (input, gone) in new[]
        {
            ("-----BEGIN RSA PRIVATE KEY-----\nMIIEow\n-----END RSA PRIVATE KEY-----", "MIIEow"),
            ("jwt eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N", "eyJhbGciOiJIUzI1NiJ9"),
            ("key ghp_ABCDEFGHIJKLMNOPQRSTUVWXYZ012345", "ghp_ABCDEFGHIJKLMNOPQRSTUVWXYZ012345"),
            ("aws AKIAABCDEFGHIJKLMNOP", "AKIAABCDEFGHIJKLMNOP"),
            ("api_key = 'shh-quiet'", "shh-quiet"),
            ("Cookie: session=abc", "session=abc"),
        })
        {
            string s = Scrub.Text(input);
            True(!s.Contains(gone, StringComparison.Ordinal) && s.Contains(Scrub.Mask, StringComparison.Ordinal), "scrubbed: " + input[..Math.Min(20, input.Length)]);
        }
        Eq("page 3 of 10, sha 4b0dec92", Scrub.Text("page 3 of 10, sha 4b0dec92"), "ordinary text is kept");
        Eq("", Scrub.Text(null), "null");
        // S6.LH1 (H7 A): Google API keys; and ForModel, for what goes to a cloud model, keeps JSON whole
        const string google = "AIzaSyA1234567890abcdefghijklmnopqrstuv";
        True(!Scrub.Text("key " + google + " end").Contains(google, StringComparison.Ordinal), "AIza key scrubbed");
        Eq("AIza is a prefix", Scrub.Text("AIza is a prefix"), "the word alone is kept");
        string json = "{\"text\":\"password=\\\"hunter2\\\", token: abc123, ok\",\"n\":1}";
        string sent = Scrub.ForModel(json);
        True(!sent.Contains("hunter2", StringComparison.Ordinal) && !sent.Contains("abc123", StringComparison.Ordinal) && sent.Contains(", ok", StringComparison.Ordinal), "ForModel: " + sent);
        True(System.Text.Json.Nodes.JsonNode.Parse(sent) is System.Text.Json.Nodes.JsonObject { Count: 2 }, "still JSON: " + sent);
        Eq("", Scrub.ForModel(null), "ForModel null");
    }

    // ------------------------------------------------------------------ TL14

    private static void TL14Source()
    {
        string app = Path.Combine(_repo, "app");
        True(Directory.Exists(Path.Combine(app, "Leaf.Tools")), "the repo is found: " + _repo);
        string[] network = ["Http" + "Client", "Web" + "Client", "Web" + "Request", "Tcp" + "Client", "Sock" + "et", "System" + ".Net", "Dns" + ".", "Uri" + "Builder",
            "ht" + "tp:", "ht" + "tps:"];
        foreach (string project in new[] { "Leaf.Tools", "Leaf.Tools.Ocr" })
        {
            var files = Directory.EnumerateFiles(Path.Combine(app, project), "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                         && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal)).ToList();
            True(files.Count > 0, project + " has sources");
            string all = string.Join("\n", files.Select(File.ReadAllText));
            foreach (string word in network) True(!all.Contains(word, StringComparison.Ordinal), project + ": no network (" + word + ")");
            foreach (string word in new[] { "Process" + ".Start", "Process" + "StartInfo", "System.Diagnostics." + "Process", "cmd" + ".exe", "power" + "shell" })
                True(!all.Contains(word, StringComparison.OrdinalIgnoreCase), project + ": runs no program itself (" + word + ")");
            foreach (string word in new[] { "File" + ".Delete", "File" + ".Move", "File" + ".Write", "File" + ".Copy", "File" + ".Create", "File" + ".Read", "File" + ".Open" })
                True(!all.Contains(word, StringComparison.Ordinal), project + ": no file of its own is read or written (" + word + ")");
            foreach (string word in new[] { "APP" + "DATA", "Special" + "Folder", "test" + "_notes", "Notes" + ".Core", "engine" + "\\\\bin", "engine" + "/bin", "Dsp" + "Engine.exe" })
                True(!all.Contains(word, StringComparison.OrdinalIgnoreCase), project + ": no user data, notes centre or engine files (" + word + ")");
            True(!all.Contains("GetEnvironment" + "Variable", StringComparison.Ordinal), project + ": no settings from the environment");
        }
        string bus = File.ReadAllText(Path.Combine(app, "Leaf.Tools", "ToolBus.cs"));
        Eq(1, System.Text.RegularExpressions.Regex.Matches(bus, @"Directory\.Delete\(").Count, "one delete: the bus's own work folder");
        True(bus.Contains("Directory.Delete(folder, recursive: true)", StringComparison.Ordinal), "and it is the run's folder");
        string tools = string.Join("\n", Directory.EnumerateFiles(Path.Combine(app, "Leaf.Tools"), "*.cs").Select(File.ReadAllText));
        True(!tools.Contains("DuplexScanPDF", StringComparison.Ordinal), "Leaf.Tools does not use the older code");
        True(!File.ReadAllText(Path.Combine(app, "Leaf.Tools", "Leaf.Tools.csproj")).Contains("Dsp.Core", StringComparison.Ordinal), "nor reference it");
        True(!tools.Contains("JsonNode.Parse(File", StringComparison.Ordinal) && !tools.Contains(".tool.json", StringComparison.Ordinal), "no tool definitions read from files");
        string ocr = File.ReadAllText(Path.Combine(app, "Leaf.Tools.Ocr", "OcrTool.cs"));
        True(ocr.Contains("new NativeOcr(", StringComparison.Ordinal), "OCR goes through NativeOcr");
    }
}
