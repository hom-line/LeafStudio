using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Leaf.Artifacts;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Tasks;

namespace Leaf.Blocks.Tests;

/// <summary>S6.5 BC1-BC12 (spec 4.3). Usage: Leaf.Blocks.Tests [--repo &lt;root&gt;] [--evidence &lt;folder&gt;]
/// [--only &lt;prefix&gt;]. Prints "BLOCK TESTS: n passed, m failed, t total"; exit 0 only when nothing failed.
/// Everything is in one new temporary folder, removed at the end. Error codes are compared as
/// <see cref="LeafErrors"/> objects, never as text.</summary>
internal static class Program
{
    private sealed class Failed(string why) : Exception(why);

    private sealed class Clock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static readonly List<(string Name, bool Pass, string Detail, double Seconds)> Results = [];
    private static string _repo = "", _temp = "";
    private static int _n;

    private static readonly ActorContext Alice = ActorContext.Create("alice", ActorType.User).Value;
    private static readonly ActorContext Bob = ActorContext.Create("bob", ActorType.User).Value;
    private static readonly ActorContext Agent = ActorContext.Create("agent-a", ActorType.Agent).Value;

    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj << >> endobj\ntrailer << >>\n%%EOF\n");
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4, 5, 6, 7, 8];

    private const string SafeSvg = "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" viewBox=\"0 0 10 10\">" +
        "<defs><linearGradient id=\"g\"><stop offset=\"0\"/></linearGradient></defs><style>rect { fill: url(#g); }</style>" +
        "<rect width=\"10\" height=\"10\" style=\"fill:url(#g)\"/><use xlink:href=\"#g\"/></svg>";

    private static int Main(string[] args)
    {
        _repo = Arg(args, "--repo") ?? FindRepo();
        string? evidence = Arg(args, "--evidence"), only = Arg(args, "--only");
        _temp = Path.Combine(Path.GetTempPath(), "LeafStudio-test-notes-blocks-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(_temp);
        void Run(string name, Action test)
        {
            if (only is not null && !name.StartsWith(only, StringComparison.Ordinal)) return;
            var sw = Stopwatch.StartNew();
            try { test(); Results.Add((name, true, "", sw.Elapsed.TotalSeconds)); }
            catch (Exception e) { Results.Add((name, false, e.GetType().Name + ": " + e.Message, sw.Elapsed.TotalSeconds)); }
            var r = Results[^1];
            Console.WriteLine($"  {(r.Pass ? "PASS" : "FAIL")}  {name}{(r.Pass ? "" : "  " + r.Detail)}");
        }
        try
        {
            Run("BC1-schema-upgrade", BC1Upgrade);
            Run("BC2-every-kind-round-trip", BC2RoundTrip);
            Run("BC3-data-checks", BC3Checks);
            Run("BC4-unknown-blocks", BC4Unknown);
            Run("BC5-versions-and-conflicts", BC5Versions);
            Run("BC6-proposals", BC6Proposals);
            Run("BC7-lifecycles", BC7Lifecycles);
            Run("BC8-copy", BC8Copy);
            Run("BC9-code-language", BC9Language);
            Run("BC10-graph", BC10Graph);
            Run("BC11-references-and-svg", BC11References);
            Run("BC12-source-scan", BC12Source);
            Run("BC13-note-mark-shape", BC13NoteMarkShape);
            Run("BC14-note-link-saved", BC14NoteLinkSaved);
            Run("BC15-note-link-refused", BC15NoteLinkRefused);
            Run("BC16-note-link-target-gone", BC16NoteLinkTargetGone);
            Run("BC17-backlinks-and-rename", BC17BacklinksAndRename);
            Run("BC18-note-link-copy", BC18NoteLinkCopy);
            Run("BC19-embedded-content-rule", BC19EmbeddedContent);
            Run("BC20-drafts-and-withdrawn-proposals", BC20Drafts);
        }
        finally
        {
            for (int i = 0; i < 10 && Directory.Exists(_temp); i++)
            {
                try
                {
                    foreach (string f in Directory.EnumerateFiles(_temp, "*", SearchOption.AllDirectories))
                        File.SetAttributes(f, FileAttributes.Normal);           // blobs are read-only files
                    Directory.Delete(_temp, recursive: true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(200); }
            }
            if (Directory.Exists(_temp)) Console.WriteLine("  note: temporary folder not removed: " + _temp);
        }
        int pass = Results.Count(r => r.Pass), fail = Results.Count - pass;
        if (evidence is not null)
        {
            Directory.CreateDirectory(evidence);
            var json = new JsonObject
            {
                ["schema"] = "leaf.blocks-tests/1",
                ["results"] = new JsonArray([.. Results.Select(r => (JsonNode)new JsonObject
                    { ["name"] = r.Name, ["pass"] = r.Pass, ["detail"] = r.Detail, ["seconds"] = Math.Round(r.Seconds, 3) })]),
            };
            File.WriteAllText(Path.Combine(evidence, "blocks_tests.json"), json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        Console.WriteLine($"BLOCK TESTS: {pass} passed, {fail} failed, {Results.Count} total");
        return fail == 0 && Results.Count > 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ helpers

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static string FindRepo()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "suite_components.json"))) return d.FullName;
        return "";
    }

    private static void True(bool ok, string what)
    {
        if (!ok) throw new Failed(what);
    }

    private static void Eq<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Failed($"{what}: expected {expected}, got {actual}");
    }

    private static T Ok<T>(Result<T> r, string what)
    {
        if (!r.Ok) throw new Failed($"{what}: expected OK, got {r.Failure}");
        return r.Value;
    }

    private static void Code<T>(LeafError expected, Result<T> r, string what)
    {
        if (r.Ok) throw new Failed($"{what}: expected {expected.Code}, got OK");
        if (!ReferenceEquals(r.Failure!.Error, expected)) throw new Failed($"{what}: expected {expected.Code}, got {r.Failure}");
    }

    private static void Throws(Action a, string what)
    {
        try { a(); }
        catch (Exception) { return; }
        throw new Failed(what + ": expected the database to refuse it");
    }

    private static string NewDir(string name)
    {
        string dir = Path.Combine(_temp, name + "-" + ++_n);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static JsonObject J(string json) => (JsonObject)JsonNode.Parse(json)!;

    private static NoteBlock B(string kind, string data, params string[] provenance) => NoteBlock.Of(kind, J(data), provenance);

    private static NoteBlock Para(string text) => NoteBlock.Of("paragraph", new JsonObject { ["text"] = text });

    private static BlockDocument Doc(params NoteBlock[] blocks) => new(blocks);

    private static string G<T>(T id) where T : struct, ILeafId<T> => LeafIds.Format(id);

    private static TaskRequest Req() => new("ocr-pages", [new StepRequest("tool-0")], Idempotency.Safe, "cpu", 0, null, null, 3, null);

    private static long Count(World w, string sql, params object?[] args) => long.Parse(w.Reg.Connection.Scalar(sql, args) ?? "0");

    /// <summary>A world in its own folder: a registry with alice's workspace and projects P and Q, an artifact store, a
    /// task store and a note store; agent-a has Edit on P; bob has nothing. P has a PNG, a WAV, a safe SVG, a source and
    /// a task.</summary>
    private sealed class World : IDisposable
    {
        public readonly string Dir, DbFile, Data;
        public readonly Clock Clock = new(new DateTimeOffset(2026, 11, 30, 3, 0, 0, TimeSpan.Zero));
        public ProjectRegistry Reg = null!;
        public ArtifactStore Art = null!;
        public TaskStore Tasks = null!;
        public NoteStore Notes = null!;
        public ProjectInfo P = null!, Q = null!;
        public ArtifactInfo Image = null!, Audio = null!, Svg = null!, OtherImage = null!;
        public SourceInfo Source = null!;
        public TaskInfo Task = null!;

        public World()
        {
            Dir = NewDir("world");
            DbFile = Path.Combine(Dir, "catalog", "leaf.sqlite");
            Data = Path.Combine(Dir, "data");
            Open();
            var ws = Ok(Reg.CreateWorkspace(Alice, "w"), "workspace");
            P = Ok(Reg.CreateProject(Alice, ws.Id, null, "P"), "P");
            Q = Ok(Reg.CreateProject(Alice, ws.Id, null, "Q"), "Q");
            Ok(Reg.Grant(Alice, P.Id, Agent, GrantAccess.Edit, Clock.Now.AddYears(5)), "grant agent");
            Image = Make(P.Id, "a.png", "image/png", Png);
            Audio = Make(P.Id, "a.wav", "audio/wav", Encoding.ASCII.GetBytes("RIFF....WAVEfmt "));
            Svg = Make(P.Id, "d.svg", "image/svg+xml", Encoding.UTF8.GetBytes(SafeSvg));
            OtherImage = Make(Q.Id, "q.png", "image/png", Png);
            string src = Path.Combine(Dir, "src");
            Directory.CreateDirectory(src);
            File.WriteAllText(Path.Combine(src, "s.txt"), "source text");
            var root = Ok(Reg.RegisterRoot(Alice, P.Id, src, RootAccess.Read), "root");
            Source = Ok(Art.RegisterSource(Alice, P.Id, root.Id, "s.txt", "text/plain"), "source");
            Task = Ok(Tasks.CreateTask(Alice, P.Id, Req()), "task");
        }

        public void Open()
        {
            Reg = Ok(ProjectRegistry.Open(DbFile, Clock), "open registry");
            Art = Ok(ArtifactStore.Create(Reg, Data), "artifact store");
            Tasks = Ok(TaskStore.Create(Reg, Art), "task store");
            Notes = Ok(NoteStore.Create(Reg, Art, Tasks), "note store");
        }

        public void Reopen()
        {
            Reg.Dispose();
            Open();
        }

        public ArtifactInfo Make(ProjectId project, string name, string media, byte[] bytes)
        {
            var staged = Ok(Art.Stage(Alice, project, new StageRequest(name, media, new MemoryStream(bytes))), "stage " + name);
            return Ok(Art.Finalize(Alice, staged.Id, false), "finalize " + name);
        }

        public ArtifactInfo MakeSvg(string text) => Make(P.Id, "x" + ++_n + ".svg", "image/svg+xml", Encoding.UTF8.GetBytes(text));

        /// <summary>One block of every kind of this stage, all referring to P's things.</summary>
        public NoteBlock[] Every() =>
        [
            B("paragraph", """{"text":"Hello world","marks":[{"start":0,"end":5,"kind":"bold"}]}""", "source:" + G(Source.Id)),
            B("heading", """{"text":"Title","level":2}"""),
            B("list", """{"ordered":true,"items":["one","two"]}"""),
            B("quote", """{"text":"To be","cite":"W."}"""),
            B("table", """{"columns":[{"name":"n","type":"text"},{"name":"v","type":"number"}],"rows":[["x","1"],["y","2"]]}"""),
            B("code", """{"text":"print(1)\n","language":"python","filename":"a.py"}"""),
            B("formula", """{"latex":"e^{i\\pi}+1=0","display":true}"""),
            B("image", $$$"""{"artifact_ref":"artifact:{{{G(Image.Id)}}}","alt":"pic","crop":{"x":0,"y":0,"w":8,"h":8}}"""),
            B("audio", $$"""{"artifact_ref":"artifact:{{G(Audio.Id)}}","start_ms":0,"end_ms":1000}"""),
            B("svg", $$"""{"artifact_ref":"artifact:{{G(Svg.Id)}}","alt":"drawing"}"""),
            B("source_embed", $$$"""{"source_ref":"source:{{{G(Source.Id)}}}","locator":{"page":1}}"""),
            B("task_card", $$"""{"task_ref":"task:{{G(Task.Id)}}"}"""),
            B("graph", """{"layout":"mindmap","nodes":[{"id":"r","label":"root"},{"id":"a","label":"A","shape":"round"}],"edges":[{"id":"e1","from":"r","to":"a"}]}"""),
        ];

        public void Dispose() => Reg.Dispose();
    }

    // ------------------------------------------------------------------ BC1

    private static void BC1Upgrade()
    {
        string dir = NewDir("upgrade"), file = Path.Combine(dir, "leaf.sqlite");
        ProjectId p;
        ArtifactId a;
        TaskId t;
        using (var v3 = Ok(ProjectRegistry.Open(file, TimeProvider.System, [Schema.V1, Schema.V2, Schema.V3]), "a version 3 database"))
        {
            Eq(3, v3.SchemaVersion, "version 3");
            var w = Ok(v3.CreateWorkspace(Alice, "w"), "workspace");
            p = Ok(v3.CreateProject(Alice, w.Id, null, "kept"), "project").Id;
            var art = Ok(ArtifactStore.Create(v3, Path.Combine(dir, "data")), "store");
            var staged = Ok(art.Stage(Alice, p, new StageRequest("a.pdf", "application/pdf", new MemoryStream(Pdf))), "stage");
            a = Ok(art.Finalize(Alice, staged.Id, false), "finalize").Id;
            t = Ok(Ok(TaskStore.Create(v3, art), "tasks").CreateTask(Alice, p, Req()), "task").Id;
            Eq("0", v3.Connection.Scalar("SELECT count(*) FROM sqlite_master WHERE name = 'notes'"), "no note table before the upgrade");
        }
        // S6.6: the newest version is 5 now; this test still upgrades to version 4 with S6.5's migrations (SR1 tests 5).
        Eq(4, Schema.All[3].Version, "S6.5's schema version 4");
        using var v4 = Ok(ProjectRegistry.Open(file, TimeProvider.System, [Schema.V1, Schema.V2, Schema.V3, Schema.V4]), "opened with S6.5's migrations");
        Eq(4, v4.SchemaVersion, "upgraded to version 4");
        Eq("kept", Ok(v4.GetProject(Alice, p), "project after the upgrade").Name, "projects are kept");
        var store = Ok(ArtifactStore.Create(v4, Path.Combine(dir, "data")), "artifact store");
        Eq(ArtifactState.Ready, Ok(store.GetArtifact(Alice, a), "artifact after the upgrade").State, "artifacts are kept");
        Ok(store.VerifyArtifactHash(Alice, a), "its blob is untouched");
        var tasks = Ok(TaskStore.Create(v4, store), "task store");
        Eq(TaskState.Created, Ok(tasks.GetTask(Alice, t), "task after the upgrade").State, "tasks are kept");
        var notes = Ok(NoteStore.Create(v4, store, tasks), "note store");
        Eq(1, Ok(notes.CreateNote(Alice, p, "n", Lifecycle.Pinned, Doc(Para("hi"))), "a note on the upgraded database").Revision, "notes work");
        Eq("4", v4.Connection.Scalar("SELECT count(*) FROM schema_migrations"), "each version applied once");
    }

    // ------------------------------------------------------------------ BC2

    private static void BC2RoundTrip()
    {
        using var w = new World();
        var blocks = w.Every();
        Eq(BlockKinds.Known.Count, blocks.Select(b => b.Kind).Distinct().Count(), "one block of each of the 13 kinds");
        Eq(13, BlockKinds.Known.Count, "13 kinds");
        var doc = Doc(blocks);
        string expected = DocumentJson.Write(doc);
        var note = Ok(w.Notes.CreateNote(Alice, w.P.Id, "every kind", Lifecycle.Pinned, doc), "create");
        w.Reopen();
        var back = Ok(w.Notes.GetNote(Alice, note.Id), "read back after reopening");
        Eq(expected, DocumentJson.Write(back.Document), "the same JSON after reopening");
        Eq(expected, w.Reg.Connection.Scalar("SELECT document_json FROM note_revisions WHERE note_id = ?", G(note.Id)), "stored exactly");
        Eq(13, back.Document.Blocks.Count(b => !b.IsUnknown), "every block is understood");
        for (int i = 0; i < blocks.Length; i++) Eq(blocks[i].Id, back.Document.Blocks[i].Id, "block order and IDs " + i);
        Eq(3L, Count(w, "SELECT count(DISTINCT ref_id) FROM note_refs WHERE note_id = ? AND kind = 'artifact'", G(note.Id)),
            "the three artifacts are indexed");
        Eq(1L, Count(w, "SELECT count(*) FROM note_refs WHERE note_id = ? AND kind = 'task'", G(note.Id)), "the task is indexed");
    }

    // ------------------------------------------------------------------ BC3

    private static void BC3Checks()
    {
        using var w = new World();
        string img = "artifact:" + G(w.Image.Id);
        string bigLocator = "{\"x\":\"" + new string('a', 5000) + " \"}";
        var bad = new (string Why, NoteBlock Block)[]
        {
            ("paragraph text not a string", B("paragraph", """{"text":5}""")),
            ("heading level 7", B("heading", """{"text":"t","level":7}""")),
            ("empty list", B("list", """{"ordered":false,"items":[]}""")),
            ("quote without text", B("quote", """{"cite":"c"}""")),
            ("table row width", B("table", """{"columns":[{"name":"a"},{"name":"b"}],"rows":[["1"]]}""")),
            ("table column names repeat", B("table", """{"columns":[{"name":"a"},{"name":"a"}],"rows":[]}""")),
            ("code language", B("code", """{"text":"x","language":"C Sharp!"}""")),
            ("empty formula", B("formula", """{"latex":"  "}""")),
            ("image refers to a source", B("image", $$"""{"artifact_ref":"source:{{G(w.Source.Id)}}","alt":"a"}""")),
            ("audio ends at its start", B("audio", $$"""{"artifact_ref":"{{img}}","start_ms":5,"end_ms":5}""")),
            ("svg without its artifact", B("svg", """{"alt":"a"}""")),
            ("source locator too big", B("source_embed", $$"""{"source_ref":"source:{{G(w.Source.Id)}}","locator":{{bigLocator}}}""")),
            ("task card bad ref", B("task_card", """{"task_ref":"task:not-a-guid"}""")),
            ("graph dangling edge", B("graph", """{"layout":"flowchart","nodes":[{"id":"a","label":"A"}],"edges":[{"id":"e","from":"a","to":"z"}]}""")),
            ("unknown field", B("paragraph", """{"text":"x","colour":"red"}""")),
            ("password field", B("paragraph", """{"text":"x","password":"hunter2"}""")),
            ("data: URI", B("image", $$"""{"artifact_ref":"{{img}}","alt":"data:image/png;base64,iVBORw0KGgo="}""")),
            ("base64 content", Para(Convert.ToBase64String(new byte[600]))),
            ("task as provenance", B("paragraph", """{"text":"x"}""", "task:" + G(w.Task.Id))),
            ("an artifact of another project", B("image", $$"""{"artifact_ref":"artifact:{{G(w.OtherImage.Id)}}","alt":"a"}""")),
            ("an artifact that does not exist", B("image", $$"""{"artifact_ref":"artifact:{{Guid.CreateVersion7():D}}","alt":"a"}""")),
            ("a source of no project", B("source_embed", $$"""{"source_ref":"source:{{Guid.CreateVersion7():D}}"}""")),
            ("a wrong block version", B("heading", """{"text":"t","level":1}""") with { SchemaVersion = 2 }),
            ("an empty block ID", Para("x") with { Id = Guid.Empty }),
        };
        foreach (var (why, block) in bad)
            Code(LeafErrors.BlockInvalid, w.Notes.CreateNote(Alice, w.P.Id, "bad", Lifecycle.Pinned, Doc(Para("ok"), block)), why);
        var one = Para("same id");
        Code(LeafErrors.BlockInvalid, w.Notes.CreateNote(Alice, w.P.Id, "bad", Lifecycle.Pinned, Doc(one, one)), "two blocks with one ID");
        var big = Enumerable.Range(0, 11).Select(i => Para(string.Concat(Enumerable.Repeat("ab cd ", 16_000)))).ToArray();
        Code(LeafErrors.NoteTooLarge, w.Notes.CreateNote(Alice, w.P.Id, "big", Lifecycle.Pinned, Doc(big)), "a note over 1 MiB");
        Code(LeafErrors.NameInvalid, w.Notes.CreateNote(Alice, w.P.Id, " ", Lifecycle.Pinned, Doc(Para("x"))), "an empty title");
        Code(LeafErrors.RegistryNotFound, w.Notes.CreateNote(Agent, w.Q.Id, "q", Lifecycle.GeneratedDraft, Doc(Para("x")), generatedBy: "agent-a"),
            "an agent without a grant on Q (hidden like a missing project)");
        Eq(0L, Count(w, "SELECT count(*) FROM notes"), "nothing was written");
        Eq(0L, Count(w, "SELECT count(*) FROM note_revisions"), "no version was written");
        foreach (string kind in BlockKinds.Known)
            True(bad.Any(b => b.Block.Kind == kind), "a bad block of kind " + kind);
    }

    // ------------------------------------------------------------------ BC4

    private static void BC4Unknown()
    {
        using var w = new World();
        var note = Ok(w.Notes.CreateNote(Alice, w.P.Id, "future", Lifecycle.Pinned, Doc(Para("now"))), "create");
        Guid g1 = Guid.CreateVersion7(), g2 = Guid.CreateVersion7();
        string future = "{\"block_id\":\"" + g1.ToString("D") + "\",\"kind\":\"timeline\",\"schema_version\":1,\"data\":{\"events\":[1,2]},\"provenance_refs\":[]}";
        string newer = "{\"block_id\":\"" + g2.ToString("D") + "\",\"kind\":\"paragraph\",\"schema_version\":2,\"data\":{\"text\":\"v2\",\"style\":\"x\"},\"provenance_refs\":[],\"extra\":true}";
        string known = DocumentJson.BlockJson(note.Document.Blocks[0]);
        string json = "{\"schema\":\"leaf.note/1\",\"blocks\":[" + known + "," + future + "," + newer + "]}";
        // As a later Leaf would have written it: version 2 holds two blocks this Leaf does not understand.
        w.Reg.Connection.Execute("INSERT INTO note_revisions (id, note_id, number, document_json, document_sha256, author_id, author_type, reason, created_at) " +
            "VALUES (?, ?, 2, ?, ?, 'alice', 'user', 'future', ?)", Guid.CreateVersion7().ToString("D"), G(note.Id), json, DocumentJson.Sha256(json),
            ProjectRegistry.StampOf(w.Clock.Now));
        w.Reg.Connection.Execute("UPDATE notes SET revision = 2 WHERE id = ?", G(note.Id));
        var read = Ok(w.Notes.GetNote(Alice, note.Id), "a note with unknown blocks opens");
        Eq(2, read.Document.Blocks.Count(b => b.IsUnknown), "a future kind and a future version are kept as unknown");
        Eq(json, DocumentJson.Write(read.Document), "written back byte for byte");
        Eq(0, BlockCopy.Capabilities(read.Document.Blocks[1]).Count, "nothing to copy from an unknown block");
        Code(LeafErrors.CopyFormatUnsupported, BlockCopy.CopyAs(read.Document.Blocks[1], CopyFormat.PlainText), "an unknown block is not copied");
        // Kept as it is, moved, and saved with a new block: the unknown blocks are stored exactly.
        var moved = Doc(read.Document.Blocks[2], read.Document.Blocks[0], read.Document.Blocks[1], Para("added"));
        var saved = Ok(w.Notes.SaveRevision(Alice, note.Id, 2, moved), "save around the unknown blocks");
        Eq(3, saved.Revision, "a new version");
        string stored = w.Reg.Connection.Scalar("SELECT document_json FROM note_revisions WHERE note_id = ? AND number = 3", G(note.Id))!;
        True(stored.Contains(future, StringComparison.Ordinal) && stored.Contains(newer, StringComparison.Ordinal), "the unknown blocks are stored unchanged");
        // Changing one is refused, and so is making one up.
        var changed = saved.Document.Blocks[0] with { Data = J("""{"text":"edited","style":"x"}""") };
        Code(LeafErrors.BlockReadOnly, w.Notes.SaveRevision(Alice, note.Id, 3, Doc(changed, saved.Document.Blocks[1])), "an unknown block's data changed");
        var forged = new NoteBlock(Guid.CreateVersion7(), "timeline", 1, J("""{"events":[]}"""), []) { Raw = future.Replace(g1.ToString("D"), Guid.CreateVersion7().ToString("D")) };
        Code(LeafErrors.BlockReadOnly, w.Notes.SaveRevision(Alice, note.Id, 3, Doc(forged)), "an unknown block made up");
        Code(LeafErrors.BlockReadOnly, w.Notes.CreateNote(Alice, w.P.Id, "x", Lifecycle.Pinned, Doc(saved.Document.Blocks[0])), "an unknown block into another note");
        Eq(3, Ok(w.Notes.GetNote(Alice, note.Id), "after the refusals").Revision, "nothing was written");
        // Removing it is allowed.
        Eq(4, Ok(w.Notes.SaveRevision(Alice, note.Id, 3, Doc(saved.Document.Blocks[1])), "remove the unknown blocks").Revision, "removed");
    }

    // ------------------------------------------------------------------ BC5

    private static void BC5Versions()
    {
        using var w = new World();
        NoteBlock a = Para("A"), b = Para("B"), c = Para("C"), d = Para("D");
        var note = Ok(w.Notes.CreateNote(Alice, w.P.Id, "v", Lifecycle.ProjectKnowledge, Doc(a, b, c)), "create");
        var a2 = a with { Data = J("""{"text":"A changed"}""") };
        var v2 = Ok(w.Notes.SaveRevision(Alice, note.Id, 1, Doc(c, a2, d), "edit"), "save version 2");
        Eq(2, v2.Revision, "version 2");
        Code(LeafErrors.RevisionConflict, w.Notes.SaveRevision(Alice, note.Id, 1, Doc(Para("stale"))), "a save from version 1");
        Eq(2L, Count(w, "SELECT count(*) FROM note_revisions WHERE note_id = ?", G(note.Id)), "the conflict wrote nothing");
        Eq(2, Ok(w.Notes.GetNote(Alice, note.Id), "after the conflict").Revision, "still version 2");
        Throws(() => w.Reg.Connection.Execute("UPDATE note_revisions SET reason = 'x' WHERE note_id = ?", G(note.Id)), "changing a version");
        Throws(() => w.Reg.Connection.Execute("DELETE FROM note_revisions WHERE note_id = ?", G(note.Id)), "deleting a version");
        Throws(() => w.Reg.Connection.Execute("DELETE FROM notes WHERE id = ?", G(note.Id)), "deleting the note");
        var changes = Ok(w.Notes.CompareRevisions(Alice, note.Id, 1, 2), "compare").Select(x => (x.BlockId, x.Kind)).ToHashSet();
        var expected = new HashSet<(Guid, ChangeKind)> { (d.Id, ChangeKind.Added), (b.Id, ChangeKind.Removed), (a.Id, ChangeKind.Changed), (a.Id, ChangeKind.Moved) };
        True(expected.SetEquals(changes), "added D, removed B, changed and moved A: " + string.Join(",", changes));
        Eq(0, Ok(w.Notes.CompareRevisions(Alice, note.Id, 2, 2), "same").Count, "a version against itself");
        var same = Ok(w.Notes.SaveRevision(Alice, note.Id, 2, v2.Document), "the same content again");
        Eq(2, same.Revision, "the same content is no new version");
        var back = Ok(w.Notes.RestoreRevision(Alice, note.Id, 1, 2), "go back to version 1");
        Eq(3, back.Revision, "going back is a new version");
        Eq(DocumentJson.Write(Doc(a, b, c)), DocumentJson.Write(back.Document), "with version 1's content");
        var list = Ok(w.Notes.ListRevisions(Alice, note.Id), "versions");
        Eq("1,2,3", string.Join(",", list.Select(r => r.Number)), "every version kept");
        Eq("restore 1", list[^1].Reason, "the reason says where it came from");
        Eq(DocumentJson.Write(Doc(c, a2, d)), DocumentJson.Write(Ok(w.Notes.GetRevision(Alice, note.Id, 2), "version 2")), "version 2 unchanged");
        Code(LeafErrors.RegistryNotFound, w.Notes.GetRevision(Alice, note.Id, 9), "a version that does not exist");
        Code(LeafErrors.RegistryNotFound, w.Notes.GetNote(Bob, note.Id), "bob cannot see it");
    }

    // ------------------------------------------------------------------ BC6

    private static void BC6Proposals()
    {
        using var w = new World();
        var note = Ok(w.Notes.CreateNote(Alice, w.P.Id, "pinned", Lifecycle.Pinned, Doc(Para("original"))), "create");
        string original = DocumentJson.Write(note.Document);
        Code(LeafErrors.NoteLifecycleDenied, w.Notes.SaveRevision(Agent, note.Id, 1, Doc(Para("agent edit"))), "an agent edits a pinned note");
        Code(LeafErrors.NoteLifecycleDenied, w.Notes.CreateNote(Agent, w.P.Id, "p", Lifecycle.Pinned, Doc(Para("x"))), "an agent makes a pinned note");
        Code(LeafErrors.NoteLifecycleDenied, w.Notes.CreateNote(Agent, w.P.Id, "k", Lifecycle.ProjectKnowledge, Doc(Para("x"))), "an agent makes project knowledge");
        Code(LeafErrors.NoteLifecycleDenied, w.Notes.RestoreRevision(Agent, note.Id, 1, 1), "an agent restores a pinned note");
        var p1 = Ok(w.Notes.Propose(Agent, note.Id, 1, Doc(Para("proposed"))), "an agent proposes");
        Eq(ProposalState.Open, p1.State, "open");
        Eq(original, DocumentJson.Write(Ok(w.Notes.GetNote(Alice, note.Id), "after proposing").Document), "the note is unchanged");
        Code(LeafErrors.NoteLifecycleDenied, w.Notes.AcceptProposal(Agent, p1.Id), "an agent accepts");
        var after = Ok(w.Notes.AcceptProposal(Alice, p1.Id), "alice accepts");
        Eq(2, after.Revision, "a new version");
        Eq("""{"text":"proposed"}""", after.Document.Blocks[0].Data.ToJsonString(), "with the proposal's content");
        var rev = Ok(w.Notes.ListRevisions(Alice, note.Id), "versions")[^1];
        Eq(("alice", ActorType.User, "agent-a"), (rev.AuthorId, rev.AuthorType, rev.ProposedBy), "the author is alice; the proposer is recorded");
        Code(LeafErrors.ProposalState, w.Notes.AcceptProposal(Alice, p1.Id), "accepted twice");
        var p2 = Ok(w.Notes.Propose(Agent, note.Id, 2, Doc(Para("rejected one"))), "a second proposal");
        Eq(ProposalState.Rejected, Ok(w.Notes.RejectProposal(Alice, p2.Id), "reject").State, "rejected");
        Code(LeafErrors.ProposalState, w.Notes.AcceptProposal(Alice, p2.Id), "a rejected proposal accepted");
        Eq(2, Ok(w.Notes.GetNote(Alice, note.Id), "after rejecting").Revision, "rejecting changes nothing");
        var p3 = Ok(w.Notes.Propose(Agent, note.Id, 1, Doc(Para("based on version 1"))), "a proposal from version 1");
        Code(LeafErrors.RevisionConflict, w.Notes.AcceptProposal(Alice, p3.Id), "a proposal from an old version");
        Eq(ProposalState.Open, Ok(w.Notes.ListProposals(Alice, note.Id), "proposals").Single(x => x.Id == p3.Id).State, "it stays open");
        Code(LeafErrors.RegistryNotFound, w.Notes.Propose(Bob, note.Id, 2, Doc(Para("x"))), "bob cannot propose");
        Throws(() => w.Reg.Connection.Execute("UPDATE note_proposals SET state = 'open' WHERE id = ?", p1.Id.ToString("D")), "re-opening a decided proposal");
    }

    // ------------------------------------------------------------------ BC7

    private static void BC7Lifecycles()
    {
        using var w = new World();
        Code(LeafErrors.NoteLifecycleDenied, w.Notes.CreateNote(Agent, w.P.Id, "d", Lifecycle.GeneratedDraft, Doc(Para("x"))), "a draft without its generator");
        var draft = Ok(w.Notes.CreateNote(Agent, w.P.Id, "draft", Lifecycle.GeneratedDraft, Doc(Para("draft")), generatedBy: "summarizer/1"), "an agent's draft");
        Eq("summarizer/1", draft.GeneratedBy, "the generator is recorded");
        Ok(w.Notes.SaveRevision(Agent, draft.Id, 1, Doc(Para("draft 2"))), "an agent edits its draft");
        foreach (var to in new[] { Lifecycle.Pinned, Lifecycle.ProjectKnowledge, Lifecycle.Temp, Lifecycle.Evidence })
            Code(LeafErrors.NoteLifecycleDenied, w.Notes.SetLifecycle(Agent, draft.Id, to, w.Clock.Now.AddDays(1)), "an agent promotes its draft to " + to);
        Eq(Lifecycle.Pinned, Ok(w.Notes.SetLifecycle(Alice, draft.Id, Lifecycle.Pinned), "alice promotes it").Lifecycle, "promoted");
        Code(LeafErrors.NoteLifecycleDenied, w.Notes.SetLifecycle(Agent, draft.Id, Lifecycle.GeneratedDraft, generatedBy: "x"), "an agent demotes a pinned note");
        Code(LeafErrors.NoteLifecycleDenied, w.Notes.CreateNote(Alice, w.P.Id, "t", Lifecycle.Temp, Doc(Para("x"))), "temp without an end date");
        Code(LeafErrors.NoteLifecycleDenied, w.Notes.CreateNote(Alice, w.P.Id, "t", Lifecycle.Temp, Doc(Para("x")), w.Clock.Now.AddYears(2)), "temp for two years");
        Code(LeafErrors.NoteLifecycleDenied, w.Notes.CreateNote(Alice, w.P.Id, "t", Lifecycle.Pinned, Doc(Para("x")), w.Clock.Now.AddDays(1)), "an end date on a pinned note");
        var temp = Ok(w.Notes.CreateNote(Agent, w.P.Id, "temp", Lifecycle.Temp, Doc(Para("temp")), w.Clock.Now.AddDays(1)), "temp");
        var cache = Ok(w.Notes.CreateNote(Agent, w.P.Id, "cache", Lifecycle.Cache, Doc(Para("cache"))), "cache");
        var evidence = Ok(w.Notes.CreateNote(Agent, w.P.Id, "evidence", Lifecycle.Evidence,
            Doc(B("image", $$"""{"artifact_ref":"artifact:{{G(w.Image.Id)}}","alt":"proof"}"""))), "evidence");
        var other = Ok(w.Notes.CreateNote(Agent, w.P.Id, "draft 2", Lifecycle.GeneratedDraft, Doc(Para("d")), generatedBy: "summarizer/1"), "another draft");
        Ok(w.Notes.Propose(Agent, cache.Id, 1, Doc(Para("cache proposal"))), "a proposal on the cache note");
        Code(LeafErrors.NoteLifecycleDenied, w.Notes.SetLifecycle(Alice, other.Id, Lifecycle.Cache), "a note becomes a cache note");
        Code(LeafErrors.NoteLifecycleDenied, w.Notes.SetLifecycle(Alice, cache.Id, Lifecycle.Pinned), "a cache note becomes pinned");
        Eq(0, Ok(w.Notes.ArchiveExpired(Alice), "before the end date").Archived.Count, "nothing expired yet");
        w.Clock.Now = w.Clock.Now.AddDays(2);
        Code(LeafErrors.RegistryAccessDenied, w.Notes.ArchiveExpired(Agent), "an agent archives");
        Eq(temp.Id, Ok(w.Notes.ArchiveExpired(Alice), "after the end date").Archived.Single(), "the temp note is archived");
        True(Ok(w.Notes.GetNote(Alice, temp.Id), "an archived note still opens").Archived, "archived, not deleted");
        True(Ok(w.Notes.ListNotes(Alice, w.P.Id), "list").All(n => n.Id != temp.Id), "hidden from the list");
        True(Ok(w.Notes.ListNotes(Alice, w.P.Id, includeArchived: true), "list all").Any(n => n.Id == temp.Id), "shown when asked");
        Code(LeafErrors.NoteLifecycleDenied, w.Notes.SaveRevision(Alice, temp.Id, 1, Doc(Para("x"))), "an archived note is not edited");
        Code(LeafErrors.RegistryAccessDenied, w.Notes.PurgeCache(Agent), "an agent clears caches");
        Eq(cache.Id, Ok(w.Notes.PurgeCache(Alice), "clear caches").Deleted.Single(), "only the cache note is deleted");
        Code(LeafErrors.RegistryNotFound, w.Notes.GetNote(Alice, cache.Id), "the cache note is gone");
        foreach (var kept in new[] { draft, temp, evidence, other })
            Ok(w.Notes.GetNote(Alice, kept.Id), "kept: " + kept.Title);
        Eq(0L, Count(w, "SELECT count(*) FROM note_revisions WHERE note_id = ?", G(cache.Id))
            + Count(w, "SELECT count(*) FROM note_proposals WHERE note_id = ?", G(cache.Id))
            + Count(w, "SELECT count(*) FROM note_refs WHERE note_id = ?", G(cache.Id)), "nothing of the cache note is left");
        Throws(() => w.Reg.Connection.Execute("DELETE FROM notes WHERE id = ?", G(evidence.Id)), "the database refuses to delete an evidence note");
        // The trigger alone (a note row with no versions, so no foreign key is in the way).
        string bare = Guid.CreateVersion7().ToString("D"), stamp = ProjectRegistry.StampOf(w.Clock.Now);
        w.Reg.Connection.Execute("INSERT INTO notes (id, project_id, title, lifecycle, revision, created_by, created_at, updated_at) VALUES (?, ?, 'bare', 'evidence', 1, 'alice', ?, ?)",
            bare, G(w.P.Id), stamp, stamp);
        Throws(() => w.Reg.Connection.Execute("DELETE FROM notes WHERE id = ?", bare), "the trigger refuses to delete a note that is not a cache note");
        Eq(5L, Count(w, "SELECT count(*) FROM note_revisions"), "every other version is kept (draft 2, temp, evidence, the other draft)");
    }

    // ------------------------------------------------------------------ BC8

    private static void BC8Copy()
    {
        var table = B("table", """{"columns":[{"name":"name"},{"name":"note"}],"rows":[["a\tb","line1\nline2"],["say \"hi\"","plain"]]}""");
        Eq(CopyFormat.Tsv, BlockCopy.Capabilities(table)[0].Format, "a table copies as TSV by default");
        Eq("name\tnote\r\n\"a\tb\"\t\"line1\nline2\"\r\n\"say \"\"hi\"\"\"\tplain\r\n", Ok(BlockCopy.CopyAs(table, CopyFormat.Tsv), "TSV"), "TSV");
        Eq("name,note\r\na\tb,\"line1\nline2\"\r\n\"say \"\"hi\"\"\",plain\r\n", Ok(BlockCopy.CopyAs(table, CopyFormat.Csv), "CSV"), "CSV (RFC 4180)");
        var html = B("table", """{"columns":[{"name":"<b>&"}],"rows":[["x<y \"q\""]]}""");
        Eq("<table><thead><tr><th>&lt;b&gt;&amp;</th></tr></thead><tbody><tr><td>x&lt;y &quot;q&quot;</td></tr></tbody></table>",
            Ok(BlockCopy.CopyAs(html, CopyFormat.Html), "HTML"), "HTML is escaped");
        Eq("| a\\|b |\n| --- |\n| x<br>y |\n", Ok(BlockCopy.CopyAs(B("table", """{"columns":[{"name":"a|b"}],"rows":[["x\ny"]]}"""), CopyFormat.Markdown), "markdown"),
            "a Markdown table");
        var code = B("code", """{"text":"a\n```\nb","language":"python"}""");
        Eq("a\n```\nb", Ok(BlockCopy.CopyAs(code, CopyFormat.PlainText), "source"), "the source exactly");
        Eq("````python\na\n```\nb\n````\n", Ok(BlockCopy.CopyAs(code, CopyFormat.FencedMarkdown), "fenced"), "a longer fence than the code's");
        Eq("```\nx\n```\n", BlockCopy.Fenced("x\n", null), "a plain fence");
        var formula = B("formula", """{"latex":"\\frac{a}{b}"}""");
        Eq("\\frac{a}{b}", Ok(BlockCopy.CopyAs(formula, CopyFormat.Latex), "latex"), "a formula as LaTeX");
        foreach (var f in new[] { CopyFormat.MathMl, CopyFormat.Omml, CopyFormat.Png })
        {
            var cap = BlockCopy.Capabilities(formula).Single(c => c.Format == f);
            True(!cap.Enabled && !string.IsNullOrWhiteSpace(cap.Reason), f + " is disabled with a reason");
            var r = BlockCopy.CopyAs(formula, f);
            Code(LeafErrors.CopyFormatUnsupported, r, f + " refused");
            Eq(cap.Reason, r.Failure!.Detail, f + " says why");
        }
        True(BlockCopy.Capabilities(table).Any(c => c.Format == CopyFormat.Rtf && !c.Enabled), "RTF is listed as disabled");
        True(BlockCopy.Capabilities(B("graph", """{"layout":"flowchart","nodes":[{"id":"a","label":"A"}],"edges":[]}""")).Any(c => c.Format == CopyFormat.Visio && !c.Enabled),
            "Visio is listed as disabled");
        Code(LeafErrors.CopyFormatUnsupported, BlockCopy.CopyAs(table, CopyFormat.Latex), "a table as LaTeX");
        Eq("## T", Ok(BlockCopy.CopyAs(B("heading", """{"text":"T","level":2}"""), CopyFormat.Markdown), "heading"), "a heading in Markdown");
        Eq("1. a\n2. b", Ok(BlockCopy.CopyAs(B("list", """{"ordered":true,"items":["a","b"]}"""), CopyFormat.Markdown), "list"), "an ordered list");
        Eq("<p>a &amp; b</p>", Ok(BlockCopy.CopyAs(Para("a & b"), CopyFormat.Html), "paragraph"), "a paragraph in HTML");
    }

    // ------------------------------------------------------------------ BC9

    private static void BC9Language()
    {
        const string cs = "using System;\r\nnamespace A;\r\n\tpublic class B { string s = \"é ✓\"; }\r\n";
        Eq(new LanguageGuess("python", LanguageSource.Manual, 1.0), CodeLanguage.Detect(cs, "python", "b.cs"), "a person's choice first");
        Eq(new LanguageGuess(CodeLanguage.PlainText, LanguageSource.Manual, 1.0), CodeLanguage.Detect(cs, "plaintext", "b.cs"), "a person can choose plaintext");
        Eq(new LanguageGuess("csharp", LanguageSource.Extension, 0.95), CodeLanguage.Detect("```python\nx\n```", null, "b.cs"), "then the extension");
        Eq(new LanguageGuess("rust", LanguageSource.Fence, 0.9), CodeLanguage.Detect("```rust\nfn main() {}\n```", null, "notes.unknownext"), "then the fence");
        Eq(new LanguageGuess("csharp", LanguageSource.Fence, 0.9), CodeLanguage.Detect("~~~ cs\nx\n~~~"), "a fence alias");
        Eq(new LanguageGuess("csharp", LanguageSource.Content, 0.8), CodeLanguage.Detect(cs), "then the content");
        Eq(new LanguageGuess("python", LanguageSource.Content, 0.75), CodeLanguage.Detect("import os\n\ndef run(x):\n    return x\n"), "python content");
        Eq(new LanguageGuess("json", LanguageSource.Content, 0.7), CodeLanguage.Detect("{\"a\": 1}"), "json content");
        Eq(new LanguageGuess(CodeLanguage.PlainText, LanguageSource.None, 0), CodeLanguage.Detect("just some words"), "nothing found is plaintext");
        Eq(new LanguageGuess(CodeLanguage.PlainText, LanguageSource.None, 0), CodeLanguage.Detect(""), "empty");
        True(CodeLanguage.Detect(cs, "Not Valid!").Source != LanguageSource.Manual, "an invalid manual tag is ignored");
        using var w = new World();
        var block = NoteBlock.Of("code", new JsonObject { ["text"] = cs, ["language"] = "csharp", ["filename"] = "b.cs" });
        var note = Ok(w.Notes.CreateNote(Alice, w.P.Id, "code", Lifecycle.Pinned, Doc(block)), "store the code");
        w.Reopen();
        var back = Ok(w.Notes.GetNote(Alice, note.Id), "read back").Document.Blocks[0];
        Eq(cs, back.Data["text"]!.GetValue<string>(), "the code is unchanged, every character");
        Eq(cs, Ok(BlockCopy.CopyAs(back, CopyFormat.PlainText), "copy"), "copied unchanged");
        Eq(cs, block.Data["text"]!.GetValue<string>(), "detecting changed nothing");
    }

    // ------------------------------------------------------------------ BC10

    private static void BC10Graph()
    {
        void Bad(string data, string why) => Eq(LeafErrors.BlockInvalid, BlockKinds.Validate(B("graph", data))?.Error, why);
        Bad("""{"layout":"flowchart","nodes":[{"id":"a","label":"A"},{"id":"a","label":"B"}],"edges":[]}""", "two nodes with one ID");
        Bad("""{"layout":"flowchart","nodes":[{"id":"a","label":"A"},{"id":"b","label":"B"}],"edges":[{"id":"e","from":"a","to":"b"},{"id":"e","from":"b","to":"a"}]}""", "two edges with one ID");
        Bad("""{"layout":"flowchart","nodes":[{"id":"a","label":"A"}],"edges":[{"id":"e","from":"z","to":"a"}]}""", "an edge from nothing");
        Bad("""{"layout":"mindmap","nodes":[{"id":"a","label":"A"},{"id":"b","label":"B"}],"edges":[]}""", "a mind map with two roots");
        Bad("""{"layout":"mindmap","nodes":[{"id":"r","label":"R"},{"id":"a","label":"A"},{"id":"b","label":"B"}],"edges":[{"id":"e1","from":"a","to":"b"},{"id":"e2","from":"b","to":"a"}]}""",
            "a mind map with a cycle");
        Bad("""{"layout":"mindmap","nodes":[{"id":"r","label":"R"},{"id":"a","label":"A"},{"id":"b","label":"B"}],"edges":[{"id":"e1","from":"r","to":"b"},{"id":"e2","from":"a","to":"b"},{"id":"e3","from":"r","to":"a"}]}""",
            "a node with two parents");
        Bad("""{"layout":"mindmap","nodes":[{"id":"r","label":"R"}],"edges":[{"id":"e1","from":"r","to":"r"}]}""", "a node its own parent");
        Bad("""{"layout":"radial","nodes":[{"id":"r","label":"R"}],"edges":[]}""", "an unknown layout");
        Bad("""{"layout":"flowchart","nodes":[{"id":"a b","label":"R"}],"edges":[]}""", "a node ID with a space");
        Eq(null, BlockKinds.Validate(B("graph", """{"layout":"flowchart","nodes":[{"id":"a","label":"A"},{"id":"b","label":"B"}],"edges":[{"id":"e1","from":"a","to":"b"},{"id":"e2","from":"b","to":"a"}]}""")),
            "a flowchart may have a cycle");
        var g = B("graph", """{"layout":"flowchart","nodes":[{"id":"start","label":"say \"x\" | y #1"},{"id":"end","label":"B","shape":"round"}],"edges":[{"id":"e1","from":"start","to":"end","label":"go|now"}]}""");
        Eq("flowchart LR\n  n0[\"say #quot;x#quot; #124; y #35;1\"]\n  n1(\"B\")\n  n0 -->|go#124;now| n1\n", Ok(BlockCopy.CopyAs(g, CopyFormat.Mermaid), "mermaid"),
            "Mermaid with escaped labels");
        Eq(g.Data.ToJsonString(), Ok(BlockCopy.CopyAs(g, CopyFormat.GraphJson), "graph json"), "GraphIR JSON");
    }

    // ------------------------------------------------------------------ BC11

    private static void BC11References()
    {
        using var w = new World();
        var card = B("task_card", $$"""{"task_ref":"task:{{G(w.Task.Id)}}"}""");
        var note = Ok(w.Notes.CreateNote(Alice, w.P.Id, "tasks", Lifecycle.TaskMemory, Doc(card)), "a task card");
        Eq(TaskState.Created, Ok(w.Notes.ResolveTaskCards(Alice, note.Id), "resolve").Single().Task.State, "the task's state now");
        Ok(w.Tasks.MakeReady(Alice, w.Task.Id, w.Task.Revision), "the task moves");
        Eq(TaskState.Ready, Ok(w.Notes.ResolveTaskCards(Alice, note.Id), "resolve again").Single().Task.State, "the card shows the new state");
        True(!card.Data.ToJsonString().Contains("state", StringComparison.Ordinal), "a card stores no state");
        var otherTask = Ok(w.Tasks.CreateTask(Alice, w.Q.Id, Req()), "a task in Q");
        Code(LeafErrors.BlockInvalid, w.Notes.CreateNote(Alice, w.P.Id, "x", Lifecycle.TaskMemory, Doc(B("task_card", $$"""{"task_ref":"task:{{G(otherTask.Id)}}"}"""))),
            "a card for another project's task");

        var proof = Ok(w.Notes.CreateNote(Alice, w.P.Id, "proof", Lifecycle.Evidence,
            Doc(B("image", $$"""{"artifact_ref":"artifact:{{G(w.Image.Id)}}","alt":"proof"}"""))), "an evidence note");
        Eq(0, Ok(w.Notes.VerifyReferences(Alice, proof.Id), "verify").Count, "the evidence is intact");
        string blob = Directory.EnumerateFiles(w.Data, w.Image.Sha256, SearchOption.AllDirectories).Single();
        File.SetAttributes(blob, FileAttributes.Normal);
        var bytes = File.ReadAllBytes(blob);
        bytes[^1] ^= 0xFF;
        File.WriteAllBytes(blob, bytes);
        var broken = Ok(w.Notes.VerifyReferences(Alice, proof.Id), "verify after the damage");
        Eq(LeafErrors.HashMismatch.Code, broken.Single().Code, "the changed blob is found");
        Eq(w.Image.Id, broken.Single().Artifact, "and named");

        var svgBlock = B("svg", $$"""{"artifact_ref":"artifact:{{G(w.Svg.Id)}}"}""");
        Ok(w.Notes.CreateNote(Alice, w.P.Id, "svg", Lifecycle.Pinned, Doc(svgBlock)), "a safe SVG");
        Eq(SafeSvg, Ok(w.Notes.ReadSvgSource(Alice, svgBlock), "svg source"), "its source exactly");
        var unsafeSvgs = new (string Why, string Text)[]
        {
            ("script", "<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>"),
            ("on attribute", "<svg xmlns=\"http://www.w3.org/2000/svg\" onload=\"alert(1)\"/>"),
            ("outside link", "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\"><image xlink:href=\"https://example.invalid/a.png\"/></svg>"),
            ("plain href", "<svg xmlns=\"http://www.w3.org/2000/svg\"><a href=\"javascript:alert(1)\"><text>x</text></a></svg>"),
            ("foreignObject", "<svg xmlns=\"http://www.w3.org/2000/svg\"><foreignObject><div/></foreignObject></svg>"),
            ("style url", "<svg xmlns=\"http://www.w3.org/2000/svg\"><style>rect { fill: url(https://example.invalid/x) }</style></svg>"),
            ("style attribute url", "<svg xmlns=\"http://www.w3.org/2000/svg\"><rect style=\"background:url('file:///c:/x')\"/></svg>"),
            ("import", "<svg xmlns=\"http://www.w3.org/2000/svg\"><style>@import 'x.css';</style></svg>"),
            ("DTD", "<!DOCTYPE svg [<!ENTITY x \"y\">]><svg xmlns=\"http://www.w3.org/2000/svg\">&x;</svg>"),
            ("not svg", "<html><body/></html>"),
            ("not XML", "<svg"),
        };
        foreach (var (why, text) in unsafeSvgs)
        {
            var a = w.MakeSvg(text);
            Code(LeafErrors.BlockInvalid, w.Notes.CreateNote(Alice, w.P.Id, "bad svg", Lifecycle.Pinned, Doc(B("svg", $$"""{"artifact_ref":"artifact:{{G(a.Id)}}"}"""))), why);
        }
        Code(LeafErrors.BlockInvalid, w.Notes.CreateNote(Alice, w.P.Id, "png as svg", Lifecycle.Pinned, Doc(B("svg", $$"""{"artifact_ref":"artifact:{{G(w.Image.Id)}}"}"""))),
            "a PNG in an SVG block");
        Code(LeafErrors.RegistryNotFound, w.Notes.GetNote(Bob, proof.Id), "bob cannot see another person's project's note");
        True(!w.Notes.ListNotes(Bob, w.P.Id).Ok, "bob cannot list P's notes");
        Code(LeafErrors.RegistryNotFound, w.Notes.ResolveTaskCards(Bob, note.Id), "bob cannot read the task cards");
    }

    private static JsonObject Mark(NoteId note, int start = 0, int end = 1) =>
        new() { ["start"] = start, ["end"] = end, ["kind"] = "note", ["note_id"] = G(note) };

    private static NoteBlock Linked(NoteId note, string text = "link", int start = 0, int end = 1) =>
        NoteBlock.Of("paragraph", new JsonObject { ["text"] = text, ["marks"] = new JsonArray(Mark(note, start, end)) });

    private static void LinkFailure<T>(LeafError error, string detail, Result<T> result)
    {
        Code(error, result, detail);
        Eq(detail, result.Failure!.Detail, "failure detail");
    }

    private static NoteInfo NewNote(World w, string title, Lifecycle life = Lifecycle.TaskMemory,
        DateTimeOffset? expiresAt = null, BlockDocument? document = null, ProjectId? project = null) =>
        Ok(w.Notes.CreateNote(Alice, project ?? w.P.Id, title, life, document ?? Doc(Para(title)), expiresAt), "create " + title);

    private static void BC13NoteMarkShape()
    {
        var note = LeafIds.New<NoteId>();
        NoteBlock WithMarks(string kind, JsonObject data, params JsonNode[] marks)
        {
            data["marks"] = new JsonArray(marks);
            return NoteBlock.Of(kind, data);
        }

        Eq<Failure?>(null, BlockKinds.Validate(Linked(note)), "paragraph mark");
        Eq<Failure?>(null, BlockKinds.Validate(WithMarks("heading", J("""{"text":"link","level":2}"""), Mark(note))), "heading mark");
        Eq<Failure?>(null, BlockKinds.Validate(WithMarks("quote", J("""{"text":"link"}"""), Mark(note))), "quote mark");

        var list = J("""{"items":["a","b"],"ordered":false}""");
        var a = Mark(note);
        a["item"] = 0;
        var b = Mark(note);
        b["item"] = 1;
        var listBlock = WithMarks("list", (JsonObject)list.DeepClone(), a, b);
        Eq<Failure?>(null, BlockKinds.Validate(listBlock), "different list items may use the same offsets");
        True(BlockKinds.NoteLinks(listBlock).SequenceEqual(new[] { note.Value }), "only one distinct target");

        var absent = Mark(note);
        absent.Remove("note_id");
        var malformed = Mark(note);
        malformed["note_id"] = "invalid";
        var uppercase = Mark(note);
        uppercase["note_id"] = "ABCDEF00-0000-4000-8000-000000000001";
        var bold = Mark(note);
        bold["kind"] = "bold";
        foreach (var mark in new[] { absent, malformed, uppercase, bold, Mark(note, end: 5) })
            BadMark(WithMarks("paragraph", J("""{"text":"link"}"""), mark));
        BadMark(WithMarks("paragraph", J("""{"text":"link"}"""), Mark(note, 1, 3), Mark(note, 0, 2)));
        BadMark(WithMarks("list", (JsonObject)list.DeepClone(), Mark(note)));
        var outOfRange = Mark(note);
        outOfRange["item"] = 2;
        BadMark(WithMarks("list", (JsonObject)list.DeepClone(), outOfRange));

        var provenance = B("paragraph", """{"text":"link"}""", "note:" + G(note));
        Eq(LeafErrors.BlockInvalid, BlockKinds.Validate(provenance)!.Error, "note is not a provenance ref");

        static void BadMark(NoteBlock block)
        {
            var error = BlockKinds.Validate(block);
            Eq(LeafErrors.BlockInvalid, error?.Error, "invalid mark");
            Eq(block.Kind + ".marks", error?.Detail, "mark field detail");
        }
    }

    private static void BC14NoteLinkSaved()
    {
        using var w = new World();
        var target = NewNote(w, "target");
        var source = NewNote(w, "source");
        var block = Linked(target.Id);
        var saved = Ok(w.Notes.SaveRevision(Alice, source.Id, source.Revision, Doc(block, Linked(target.Id))), "save links");
        Eq(2, saved.Revision, "new revision");
        Eq(1L, Count(w, "SELECT count(*) FROM note_refs WHERE note_id = ? AND revision_number = ? AND kind = 'note' AND ref_id = ?",
            G(source.Id), saved.Revision, G(target.Id)), "one ref for repeated target");
        True(BlockKinds.NoteLinks(saved.Document.Blocks[0]).SequenceEqual(new[] { target.Id.Value }), "stored block target");
        True(!BlockKinds.References(block).Any(), "link is separate from provenance");
    }

    private static void BC15NoteLinkRefused()
    {
        using var w = new World();
        var source = NewNote(w, "source");
        var target = NewNote(w, "target");
        var other = NewNote(w, "other project", project: w.Q.Id);
        var worker = ActorContext.Create("worker", ActorType.ServiceWorker).Value;
        Ok(w.Reg.Grant(Alice, w.P.Id, worker, GrantAccess.Edit, w.Clock.Now.AddDays(1)), "worker edit");

        var absent = LeafIds.New<NoteId>();
        foreach (var invalid in new[] { other.Id, absent, source.Id })
            LinkFailure(LeafErrors.BlockInvalid, "paragraph.note_ref",
                w.Notes.SaveRevision(Alice, source.Id, 1, Doc(Linked(invalid))));
        LinkFailure(LeafErrors.NoteLifecycleDenied, "only_users",
            w.Notes.SaveRevision(worker, source.Id, 1, Doc(Linked(target.Id))));

        var proposal = Ok(w.Notes.Propose(worker, source.Id, 1, Doc(Linked(target.Id))), "worker proposes a new link");
        var accepted = Ok(w.Notes.AcceptProposal(Alice, proposal.Id), "user accepts");
        Eq(2, accepted.Revision, "proposal saved by person");
        var kept = Ok(w.Notes.SaveRevision(worker, source.Id, accepted.Revision, Doc(Linked(target.Id, "link kept"))), "worker keeps link");
        Eq(3, kept.Revision, "worker can edit other text");

        var broken = Ok(w.Notes.Propose(worker, source.Id, kept.Revision, Doc(Linked(absent))), "defer target validation");
        LinkFailure(LeafErrors.BlockInvalid, "paragraph.note_ref", w.Notes.AcceptProposal(Alice, broken.Id));
    }

    private static void BC16NoteLinkTargetGone()
    {
        using var w = new World();
        var temp = NewNote(w, "temp", Lifecycle.Temp, w.Clock.Now.AddMinutes(1));
        var cache = NewNote(w, "cache", Lifecycle.Cache);
        var source = NewNote(w, "source", document: Doc(Linked(temp.Id), Linked(cache.Id)));
        w.Clock.Now = w.Clock.Now.AddMinutes(2);
        Ok(w.Notes.ArchiveExpired(Alice), "archive target");
        True(Ok(w.Notes.GetNote(Alice, temp.Id), "read archived target").Archived, "temp target archived");
        var afterArchive = Ok(w.Notes.SaveRevision(Alice, source.Id, 1, Doc(Linked(temp.Id, "changed"), Linked(cache.Id))), "save after archive");

        Ok(w.Notes.PurgeCache(Alice), "purge target");
        Code(LeafErrors.RegistryNotFound, w.Notes.GetNote(Alice, cache.Id), "cache target gone");
        var afterPurge = Ok(w.Notes.SaveRevision(Alice, source.Id, afterArchive.Revision, Doc(Linked(temp.Id), Linked(cache.Id, "changed"))), "save after purge");
        var removed = Ok(w.Notes.SaveRevision(Alice, source.Id, afterPurge.Revision, Doc(Para("unlinked"))), "remove links");
        var restored = Ok(w.Notes.RestoreRevision(Alice, source.Id, 1, removed.Revision), "restore old links");
        True(restored.Document.Blocks.SelectMany(BlockKinds.NoteLinks).SequenceEqual(new[] { temp.Id.Value, cache.Id.Value }),
            "archived and missing targets restored");
    }

    private static void BC17BacklinksAndRename()
    {
        using var w = new World();
        var c = NewNote(w, "C", Lifecycle.Pinned);
        var b = NewNote(w, "B", Lifecycle.Temp, w.Clock.Now.AddMinutes(1), Doc(Linked(c.Id)));
        var a = NewNote(w, "A", document: Doc(Linked(c.Id)));
        IReadOnlyList<BacklinkInfo> Links() => Ok(w.Notes.Backlinks(Alice, c.Id), "backlinks");

        True(Links().SequenceEqual(new[] { new BacklinkInfo(a.Id, "A", a.Lifecycle, 1), new BacklinkInfo(b.Id, "B", b.Lifecycle, 1) }),
            "latest sources sorted by title");
        var renamed = Ok(w.Notes.RenameNote(Alice, c.Id, "New title"), "rename");
        Eq("New title", renamed.Title, "new title");
        Eq(c.Revision, renamed.Revision, "rename keeps revision");
        Eq(1L, Count(w, "SELECT count(*) FROM note_revisions WHERE note_id = ?", G(c.Id)), "rename writes no revision row");
        LinkFailure(LeafErrors.NameInvalid, "title", w.Notes.RenameNote(Alice, c.Id, " "));
        var worker = ActorContext.Create("worker", ActorType.ServiceWorker).Value;
        Ok(w.Reg.Grant(Alice, w.P.Id, worker, GrantAccess.Edit, w.Clock.Now.AddDays(1)), "worker edit");
        LinkFailure(LeafErrors.NoteLifecycleDenied, "only_users", w.Notes.RenameNote(worker, c.Id, "worker title"));

        Ok(w.Notes.SaveRevision(Alice, a.Id, 1, Doc(Para("unlinked"))), "A removes link");
        Eq(b.Id, Links().Single().Note, "only B still links in its latest version");
        w.Clock.Now = w.Clock.Now.AddMinutes(2);
        Ok(w.Notes.ArchiveExpired(Alice), "archive B");
        Eq(0, Links().Count, "archived source hidden");
        LinkFailure(LeafErrors.NoteLifecycleDenied, "archived", w.Notes.RenameNote(Alice, b.Id, "archived title"));
        LinkFailure(LeafErrors.RegistryNotFound, "note", w.Notes.GetNote(Bob, c.Id));
        LinkFailure(LeafErrors.RegistryNotFound, "note", w.Notes.Backlinks(Bob, c.Id));
    }

    private static void BC18NoteLinkCopy()
    {
        var target = LeafIds.New<NoteId>();
        const string label = "[x]\\<&";
        var block = Linked(target, "before " + label + " after", 7, 7 + label.Length);
        string? Resolve(Guid note) => note == target.Value ? "A #100%? &\"'" : null;
        string Copy(NoteBlock value, CopyFormat format, Func<Guid, string?>? lookup) =>
            Ok(BlockCopy.CopyAs(value, format, lookup), "copy " + format);

        Eq("""before [\[x\]\\<&](<A #100%? &"'.md>) after""", Copy(block, CopyFormat.Markdown, Resolve), "Markdown link");
        Eq("""<p>before <a href="A%20%23100%25%3F%20&amp;&quot;&#39;.html">[x]\&lt;&amp;</a> after</p>""",
            Copy(block, CopyFormat.Html, Resolve), "HTML link");
        Eq("before " + label + " after", Copy(block, CopyFormat.PlainText, Resolve), "plain text");
        foreach (var format in new[] { CopyFormat.Markdown, CopyFormat.Html, CopyFormat.PlainText })
        {
            var plain = Para("before " + label + " after");
            string original = Ok(BlockCopy.CopyAs(plain, format), "original overload");
            Eq(original, Copy(plain, format, Resolve), "unmarked output");
            Eq(original, Copy(block, format, _ => null), "missing target");
            Eq(original, Copy(block, format, null), "missing resolver");
        }

        var headingData = new JsonObject { ["text"] = "link", ["level"] = 2, ["marks"] = new JsonArray(Mark(target)) };
        Eq("## [l](<t.md>)ink", Copy(NoteBlock.Of("heading", headingData), CopyFormat.Markdown, _ => "t"), "heading prefix");
        Eq("> [l](<t.md>)ink\n> next", Copy(NoteBlock.Of("quote", Linked(target, "link\nnext").Data),
            CopyFormat.Markdown, _ => "t"), "quote prefixes");
        var listMark = Mark(target);
        listMark["item"] = 1;
        var data = J("""{"ordered":false,"items":["one","two"]}""");
        data["marks"] = new JsonArray(listMark);
        Eq("- one\n- [t](<t.md>)wo", Copy(NoteBlock.Of("list", data), CopyFormat.Markdown, _ => "t"), "list item scope");

        Eq("a_b_c_", BlockCopy.LinkFileName("a/b:c?"), "replace Windows filename characters");
        Eq("x", BlockCopy.LinkFileName("  .x. "), "trim");
        Eq("note", BlockCopy.LinkFileName(""), "empty title");
        Eq(new string('x', 100), BlockCopy.LinkFileName(new string('x', 120)), "cap file stem length");
    }

    // ------------------------------------------------------------------ BC12

    private static void BC12Source()
    {
        string dir = Path.Combine(_repo, "app", "Leaf.Blocks");
        var files = Directory.EnumerateFiles(dir, "*.cs", SearchOption.TopDirectoryOnly).ToList();
        True(files.Count >= 5, "source files found: " + files.Count);
        string all = string.Concat(files.Select(File.ReadAllText));
        // The network words are joined at run time (Shell.Tests' shell-no-telemetry looks for them as text).
        string[] forbidden = ["Http" + "Client", "Web" + "Request", "Socket", "Tcp" + "Client", "HttpListener", "WebUtility", "Process", "File", "Directory",
            "FileStream", "StreamWriter", "FileInfo", "DllImport", "LibraryImport", "Microsoft.Win32", "DuplexScanPDF", "GetFolderPath",
            "Notes.Core", "TestNotes", "Thread", "Timer", "Assembly.Load", "Compile", "Eval"];
        var hits = forbidden.Where(word => Regex.IsMatch(all, @"\b" + Regex.Escape(word) + @"\b")).ToList();
        Eq("", string.Join(", ", hits), "network, processes, files, timers, user data, the notes centre or running code in Leaf.Blocks");
        True(!all.Contains("DtdProcessing.Parse", StringComparison.Ordinal) && all.Contains("DtdProcessing.Prohibit", StringComparison.Ordinal), "SVG is read without a DTD");
        string csproj = File.ReadAllText(Path.Combine(dir, "Leaf.Blocks.csproj"));
        True(!csproj.Contains("<PackageReference", StringComparison.Ordinal), "no package");
        Eq(4, Regex.Matches(csproj, "<ProjectReference").Count, "four project references (Tasks, Artifacts, Registry, Contracts)");
        var refs = typeof(NoteStore).Assembly.GetReferencedAssemblies().Select(n => n.Name!).ToList();
        True(refs.All(n => n.StartsWith("System", StringComparison.Ordinal) || n is "Leaf.Contracts" or "Leaf.Registry" or "Leaf.Artifacts" or "Leaf.Tasks"),
            "only framework assemblies and Leaf: " + string.Join(",", refs));
        True(!refs.Any(n => n.StartsWith("System.Net", StringComparison.Ordinal)), "no System.Net assembly");
        string tnote = Path.Combine(_repo, "notes", "Notes.Core", "Vendor", "TestNotes");
        True(!Directory.Exists(tnote) || Directory.EnumerateFiles(tnote, "*.cs", SearchOption.AllDirectories)
            .All(f => !File.ReadAllText(f).Contains("Leaf.Blocks", StringComparison.Ordinal)), "the .tnote code does not know block notes");
    }

    /// <summary>S6.16 (the user, 2026-12-02: 幫我修改): only what really is file content is refused. A data: URI (RFC 2397)
    /// and long base64 that decodes still are; "Data: 2026", a long separator line and ordinary text are not.</summary>
    private static void BC19EmbeddedContent()
    {
        using var w = new World();
        var random = new Random(1615);
        var bytes = new byte[600];
        random.NextBytes(bytes);
        foreach (var (why, text) in new[]
                 {
                     ("a data: URI", "data:image/png;base64,iVBORw0KGgo="), ("a data: URI with no type", "data:,hello"),
                     ("an upper-case data: URI", "  DATA:text/plain;charset=utf-8,hi"), ("base64 of zeros", Convert.ToBase64String(new byte[600])),
                     ("base64 of random bytes", Convert.ToBase64String(bytes)), ("base64url", Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=')),
                 })
            Code(LeafErrors.BlockInvalid, w.Notes.CreateNote(Alice, w.P.Id, "bad", Lifecycle.Pinned, Doc(Para(text))), why);
        foreach (var (why, text) in new[]
                 {
                     ("Data: and a year", "Data: 2026"), ("data: in a sentence", "data: the results are below, see table 2"),
                     ("a separator line", new string('-', 600)), ("a line of equals signs", new string('=', 600)),
                     ("long text with spaces", string.Concat(Enumerable.Repeat("abc def ", 100))),
                 })
            Ok(w.Notes.CreateNote(Alice, w.P.Id, why, Lifecycle.Pinned, Doc(Para(text))), why + " is text");
    }

    /// <summary>S6.35 (Q3, Q5 A): who takes back a proposal or archives a draft, and several writes as one.</summary>
    private static void BC20Drafts()
    {
        using var w = new World();
        NoteInfo Draft() => Ok(w.Notes.CreateNote(Agent, w.P.Id, "d", Lifecycle.GeneratedDraft, Doc(Para("a")), generatedBy: "x"), "draft");
        var pinned = Ok(w.Notes.CreateNote(Alice, w.P.Id, "n", Lifecycle.Pinned, Doc(Para("old"))), "note");
        var p = Ok(w.Notes.Propose(Agent, pinned.Id, 1, Doc(Para("new"))), "propose");
        Code(LeafErrors.RegistryAccessDenied, w.Notes.WithdrawProposal(Alice, p.Id), "a person rejects, and does not take back somebody else's");
        Eq(ProposalState.Rejected, Ok(w.Notes.WithdrawProposal(Agent, p.Id), "take back").State, "closed");
        Code(LeafErrors.ProposalState, w.Notes.WithdrawProposal(Agent, p.Id), "once");
        Code(LeafErrors.ProposalState, w.Notes.AcceptProposal(Alice, p.Id), "cannot be accepted any more");
        Eq(1, Ok(w.Notes.GetNote(Alice, pinned.Id), "note").Revision, "the note is as it was");

        Code(LeafErrors.NoteLifecycleDenied, w.Notes.ArchiveDraft(Alice, pinned.Id), "only a draft");
        var d = Draft();
        True(Ok(w.Notes.ArchiveDraft(Agent, d.Id), "its own").Archived, "archived");
        True(Ok(w.Notes.ListNotes(Alice, w.P.Id), "list").All(n => n.Id != d.Id), "out of the list");
        Code(LeafErrors.NoteLifecycleDenied, w.Notes.RestoreDraft(Agent, d.Id), "only a person brings it back");
        w.Clock.Now = w.Clock.Now.AddMinutes(1);
        True(!Ok(w.Notes.RestoreDraft(Alice, d.Id), "back").Archived, "back");
        Code(LeafErrors.NoteLifecycleDenied, w.Notes.ArchiveDraft(Agent, d.Id), "a person wants it");
        True(Ok(w.Notes.ArchiveDraft(Alice, d.Id), "a person archives any draft").Archived, "archived again");
        var renamed = Draft();
        w.Clock.Now = w.Clock.Now.AddMinutes(1);
        Ok(w.Notes.RenameNote(Alice, renamed.Id, "mine"), "rename");
        Code(LeafErrors.NoteLifecycleDenied, w.Notes.ArchiveDraft(Agent, renamed.Id), "renamed by a person");
        var edited = Draft();
        Ok(w.Notes.SaveRevision(Alice, edited.Id, 1, Doc(Para("b"))), "edit");
        Code(LeafErrors.NoteLifecycleDenied, w.Notes.ArchiveDraft(Agent, edited.Id), "changed by a person");
        var theirs = Ok(w.Notes.CreateNote(Alice, w.P.Id, "t", Lifecycle.GeneratedDraft, Doc(Para("a")), generatedBy: "x"), "another's draft");
        Code(LeafErrors.NoteLifecycleDenied, w.Notes.ArchiveDraft(Agent, theirs.Id), "another's draft");

        int Count() => Ok(w.Notes.ListNotes(Alice, w.P.Id), "list").Count;
        int before = Count();
        Code(LeafErrors.NameInvalid, w.Reg.Together(() =>
        {
            Draft();
            return w.Notes.RenameNote(Alice, pinned.Id, "");
        }), "the second write fails");
        Eq(before, Count(), "so the first is not there either");
        Ok(w.Reg.Together(() =>
        {
            Code(LeafErrors.NameInvalid, w.Notes.RenameNote(Alice, pinned.Id, ""), "a failure the body can live with");
            Draft();
            return w.Notes.GetNote(Alice, Draft().Id);
        }), "both");
        Eq(before + 2, Count(), "both are there");
        Draft();
        Eq(before + 3, Count(), "and the next write is one of its own");
    }
}
