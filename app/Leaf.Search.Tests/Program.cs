using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Tasks;

namespace Leaf.Search.Tests;

/// <summary>S6.6 SR1-SR13 (spec 4.3). Usage: Leaf.Search.Tests [--repo &lt;root&gt;] [--evidence &lt;folder&gt;]
/// [--only &lt;prefix&gt;]. Prints "SEARCH TESTS: n passed, m failed, t total"; exit 0 only when nothing failed.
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
    private static readonly JsonObject Measures = [];
    private static string _repo = "", _temp = "";
    private static int _n;

    private static readonly ActorContext Alice = ActorContext.Create("alice", ActorType.User).Value;
    private static readonly ActorContext Bob = ActorContext.Create("bob", ActorType.User).Value;
    private static readonly ActorContext Agent = ActorContext.Create("agent-a", ActorType.Agent).Value;

    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj << >> endobj\ntrailer << >>\n%%EOF\n");

    private static int Main(string[] args)
    {
        _repo = Arg(args, "--repo") ?? FindRepo();
        string? evidence = Arg(args, "--evidence"), only = Arg(args, "--only");
        _temp = Path.Combine(Path.GetTempPath(), "LeafStudio-test-projects-search-" + Guid.NewGuid().ToString("N")[..10]);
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
            Run("SR1-schema-upgrade", SR1Upgrade);
            Run("SR2-chinese-exact", SR2Chinese);
            Run("SR3-every-block-kind", SR3Kinds);
            Run("SR4-index-catches-up", SR4CatchUp);
            Run("SR5-permissions", SR5Permissions);
            Run("SR6-revoked-grants", SR6Revoked);
            Run("SR7-layers", SR7Layers);
            Run("SR8-stale", SR8Stale);
            Run("SR9-archived-and-cache-notes", SR9Archived);
            Run("SR10-cache-keys", SR10Cache);
            Run("SR11-synthetic-baseline", SR11Baseline);
            Run("SR12-source-scan", SR12Source);
            Run("SR13-lone-character-inside", SR13LoneInside);
            Run("SR14-knowledge-notes", SR14KnowledgeNotes);
            Run("SR15-knowledge-files", SR15KnowledgeFiles);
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
                ["schema"] = "leaf.search-tests/1",
                ["results"] = new JsonArray([.. Results.Select(r => (JsonNode)new JsonObject
                    { ["name"] = r.Name, ["pass"] = r.Pass, ["detail"] = r.Detail, ["seconds"] = Math.Round(r.Seconds, 3) })]),
                ["baseline"] = Measures.DeepClone(),
            };
            File.WriteAllText(Path.Combine(evidence, "search_tests.json"), json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        if (Measures.Count > 0) Console.WriteLine("  baseline: " + Measures.ToJsonString());
        Console.WriteLine($"SEARCH TESTS: {pass} passed, {fail} failed, {Results.Count} total");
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

    private static string Sha(string text) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>A world in its own folder: alice's workspace with projects P and Q, the artifact, task and note stores and
    /// the search index; agent-a has Edit on P (<see cref="AgentGrant"/>); bob has nothing; P has a folder with s.txt.</summary>
    private sealed class World : IDisposable
    {
        public readonly string Dir, DbFile, Data, Src;
        public readonly Clock Clock = new(new DateTimeOffset(2026, 11, 30, 3, 0, 0, TimeSpan.Zero));
        public ProjectRegistry Reg = null!;
        public ArtifactStore Art = null!;
        public TaskStore Tasks = null!;
        public NoteStore Notes = null!;
        public SearchIndex Search = null!;
        public ProjectInfo P = null!, Q = null!;
        public GrantInfo AgentGrant = null!;
        public RootInfo Root = null!;

        public World()
        {
            Dir = NewDir("world");
            DbFile = Path.Combine(Dir, "catalog", "leaf.sqlite");
            Data = Path.Combine(Dir, "data");
            Src = Path.Combine(Dir, "src");
            Directory.CreateDirectory(Src);
            Open();
            var ws = Ok(Reg.CreateWorkspace(Alice, "w"), "workspace");
            P = Ok(Reg.CreateProject(Alice, ws.Id, null, "P"), "P");
            Q = Ok(Reg.CreateProject(Alice, ws.Id, null, "Q"), "Q");
            AgentGrant = Ok(Reg.Grant(Alice, P.Id, Agent, GrantAccess.Edit, Clock.Now.AddYears(5)), "grant agent");
            Root = Ok(Reg.RegisterRoot(Alice, P.Id, Src, RootAccess.Read), "root");
        }

        public void Open()
        {
            Reg = Ok(ProjectRegistry.Open(DbFile, Clock), "open registry");
            Art = Ok(ArtifactStore.Create(Reg, Data), "artifact store");
            Tasks = Ok(TaskStore.Create(Reg, Art), "task store");
            Notes = Ok(NoteStore.Create(Reg, Art, Tasks), "note store");
            Search = Ok(SearchIndex.Create(Reg), "search index");
        }

        public NoteInfo Note(string title, Lifecycle life, params NoteBlock[] blocks) => Note(P.Id, title, life, blocks);

        public NoteInfo Note(ProjectId project, string title, Lifecycle life, params NoteBlock[] blocks) =>
            Ok(Notes.CreateNote(Alice, project, title, life, Doc(blocks), life == Lifecycle.Temp ? Clock.Now.AddDays(1) : null,
                life == Lifecycle.GeneratedDraft ? "summarizer/1" : null), "note " + title);

        public ArtifactInfo Make(ProjectId project, string name, bool review = false, params ProvenanceLink[] links)
        {
            var staged = Ok(Art.Stage(Alice, project, new StageRequest(name, "application/pdf", new MemoryStream([.. Pdf, .. Encoding.UTF8.GetBytes(name)]),
                Provenance: links)), "stage " + name);
            return Ok(Art.Finalize(Alice, staged.Id, review), "finalize " + name);
        }

        public SourceInfo Source(string name, string content)
        {
            File.WriteAllText(Path.Combine(Src, name), content);
            return Ok(Art.RegisterSource(Alice, P.Id, Root.Id, name, "text/plain"), "source " + name);
        }

        public SearchPage Find(ActorContext who, string query, SearchOptions? options = null) => Ok(Search.Search(who, query, options), "search " + query);

        public int Count(string query) => Find(Alice, query).Total;

        public void Dispose() => Reg.Dispose();
    }

    // ------------------------------------------------------------------ SR1

    private static void SR1Upgrade()
    {
        string dir = NewDir("upgrade"), file = Path.Combine(dir, "leaf.sqlite");
        ProjectId p;
        ArtifactId a;
        TaskId t;
        NoteId n;
        using (var v4 = Ok(ProjectRegistry.Open(file, TimeProvider.System, [Schema.V1, Schema.V2, Schema.V3, Schema.V4]), "a version 4 database"))
        {
            Eq(4, v4.SchemaVersion, "version 4");
            var w = Ok(v4.CreateWorkspace(Alice, "w"), "workspace");
            p = Ok(v4.CreateProject(Alice, w.Id, null, "kept"), "project").Id;
            var art = Ok(ArtifactStore.Create(v4, Path.Combine(dir, "data")), "store");
            var staged = Ok(art.Stage(Alice, p, new StageRequest("upgrade.pdf", "application/pdf", new MemoryStream(Pdf))), "stage");
            a = Ok(art.Finalize(Alice, staged.Id, false), "finalize").Id;
            var tasks = Ok(TaskStore.Create(v4, art), "tasks");
            t = Ok(tasks.CreateTask(Alice, p, Req()), "task").Id;
            n = Ok(Ok(NoteStore.Create(v4, art, tasks), "notes").CreateNote(Alice, p, "kept note", Lifecycle.Pinned, Doc(Para("升級之前的筆記"))), "note").Id;
            Eq("0", v4.Connection.Scalar("SELECT count(*) FROM sqlite_master WHERE name = 'search_docs'"), "no search table before the upgrade");
        }
        Eq(5, Schema.All[4].Version, "S6.6 added schema version 5");
        using var v5 = Ok(ProjectRegistry.Open(file, TimeProvider.System, [Schema.V1, Schema.V2, Schema.V3, Schema.V4, Schema.V5]), "opened with the S6.6 migrations");
        Eq(5, v5.SchemaVersion, "upgraded to version 5");
        Eq("kept", Ok(v5.GetProject(Alice, p), "project").Name, "projects are kept");
        var store = Ok(ArtifactStore.Create(v5, Path.Combine(dir, "data")), "artifact store");
        Ok(store.VerifyArtifactHash(Alice, a), "artifacts and their blobs are kept");
        var tasks5 = Ok(TaskStore.Create(v5, store), "task store");
        Eq(TaskState.Created, Ok(tasks5.GetTask(Alice, t), "task").State, "tasks are kept");
        var notes = Ok(NoteStore.Create(v5, store, tasks5), "note store");
        Eq(1, Ok(notes.GetNote(Alice, n), "note").Revision, "notes are kept");
        var search = Ok(SearchIndex.Create(v5), "search");
        var hit = Ok(search.Search(Alice, "升級之前"), "search the upgraded database").Hits.Single();
        Eq(n.Value, hit.ItemId, "the old note is found");
        Eq(1, Ok(search.Search(Alice, "upgrade.pdf"), "the old artifact").Total, "the old artifact is found");
        Eq("5", v5.Connection.Scalar("SELECT count(*) FROM schema_migrations"), "each version applied once");
    }

    // ------------------------------------------------------------------ SR2

    private static void SR2Chinese()
    {
        using var w = new World();
        var a = Para("雙面掃描的 ＰＤＦ 合併。繁體中文精確查詢");
        var b = Para("精確，查詢分開寫");
        var c = Para("Leaf notes and English Words");
        var d = Para("精確，確查");      // the pairs 精確 and 確查 are next to each other here, the characters are not
        var note = w.Note("標題字", Lifecycle.Pinned, a, b, c, d);
        SearchHit One(string q, string what)
        {
            var page = w.Find(Alice, q);
            Eq(1, page.Total, what + " (" + q + ")");
            return page.Hits[0];
        }
        var exact = One("精確查詢", "an exact Chinese phrase");
        Eq(a.Id, exact.BlockId, "found in the right block");
        True(exact.Snippet.Contains("精確查詢", StringComparison.Ordinal), "the snippet shows the match: " + exact.Snippet);
        Eq(0, w.Count("精查"), "characters there but not next to each other");
        Eq(a.Id, One("精確查", "token pairs next to each other, characters not").BlockId, "the exact check keeps only the real match");
        Eq(0, w.Count("確查詢分"), "not across two blocks");
        Eq(b.Id, One("精確 查詢分開", "two terms, both needed").BlockId, "two terms in one block");
        Eq(2, w.Count("精確 查詢"), "two terms in two blocks (not 精確，確查)");
        Eq(a.Id, One("pdf", "a full-width word by its half-width form").BlockId, "NFKC");
        Eq(a.Id, One("ＰＤＦ 合併", "a full-width query").BlockId, "a full-width query");
        Eq(c.Id, One("NOTES", "upper case").BlockId, "case does not matter");
        Eq(c.Id, One("\"english words\"", "a quoted phrase").BlockId, "a quoted phrase");
        Eq(0, w.Count("\"words english\""), "a phrase in the wrong order");
        Eq(a.Id, One("繁", "a single Chinese character").BlockId, "a single character is found by the exact check");
        var title = One("標題字", "the note's title");
        Eq((note.Id.Value, (Guid?)null), (title.ItemId, title.BlockId), "a title hit has no block");
        foreach (string bad in new[] { "", "   ", "!!!", "\"open", new string('字', 201), string.Join(" ", Enumerable.Range(0, 21).Select(i => "w" + i)), "a\u0001b" })
            Code(LeafErrors.SearchQueryInvalid, w.Search.Search(Alice, bad), "a bad query: " + (bad.Length > 20 ? bad[..20] : bad));
        Code(LeafErrors.SearchQueryInvalid, w.Search.Search(Alice, "x", new SearchOptions(Limit: 101)), "a page over 100");
    }

    // ------------------------------------------------------------------ SR3

    private static void SR3Kinds()
    {
        using var w = new World();
        var img = w.Make(w.P.Id, "pic.pdf");
        var blocks = new[]
        {
            B("heading", """{"text":"headword","level":2}"""),
            B("list", """{"ordered":false,"items":["one","listword"]}"""),
            B("quote", """{"text":"quoteword","cite":"citeword"}"""),
            B("table", """{"columns":[{"name":"colword"}],"rows":[["x"],["表格儲存格"]]}"""),
            B("code", """{"text":"def codeword():\n    pass\n","language":"python","filename":"tool.py"}"""),
            B("formula", """{"latex":"e^{\\alpha}"}"""),
            B("image", $$"""{"artifact_ref":"artifact:{{G(img.Id)}}","alt":"圖片說明"}"""),
            B("graph", """{"layout":"flowchart","nodes":[{"id":"a","label":"nodeword"},{"id":"b","label":"B"}],"edges":[{"id":"e","from":"a","to":"b","label":"edgeword"}]}"""),
        };
        var note = w.Note("kinds", Lifecycle.Pinned, blocks);
        var expect = new (string Query, int Block)[]
        {
            ("headword", 0), ("listword", 1), ("quoteword", 2), ("citeword", 2), ("colword", 3), ("儲存格", 3), ("codeword", 4), ("tool.py", 4),
            ("alpha", 5), ("說明", 6), ("nodeword", 7), ("edgeword", 7),
        };
        foreach (var (q, i) in expect)
        {
            var page = w.Find(Alice, q);
            Eq(1, page.Total, "found once: " + q);
            Eq(blocks[i].Id, page.Hits[0].BlockId, "in its block: " + q);
        }
        // A block from a later Leaf: kept, but not understood, so not searched (and no error).
        string future = "{\"block_id\":\"" + Guid.CreateVersion7().ToString("D") + "\",\"kind\":\"timeline\",\"schema_version\":1,\"data\":{\"text\":\"futureword\"},\"provenance_refs\":[]}";
        string json = "{\"schema\":\"leaf.note/1\",\"blocks\":[" + DocumentJson.BlockJson(blocks[0]) + "," + future + "]}";
        w.Reg.Connection.Execute("INSERT INTO note_revisions (id, note_id, number, document_json, document_sha256, author_id, author_type, reason, created_at) " +
            "VALUES (?, ?, 2, ?, ?, 'alice', 'user', 'future', ?)", Guid.CreateVersion7().ToString("D"), G(note.Id), json, Sha(json), ProjectRegistry.StampOf(w.Clock.Now));
        w.Reg.Connection.Execute("UPDATE notes SET revision = 2 WHERE id = ?", G(note.Id));
        Eq(0, w.Count("futureword"), "an unknown block is not searched");
        Eq(1, w.Count("headword"), "the rest of that version is");
        Eq(0, w.Count("listword"), "the old version's words are gone");
    }

    // ------------------------------------------------------------------ SR4

    private static void SR4CatchUp()
    {
        using var w = new World();
        var block = Para("oldword 舊的字");
        var note = w.Note("catch up", Lifecycle.Pinned, block);
        Eq(1, w.Count("oldword"), "the first version");
        var v2 = Ok(w.Notes.SaveRevision(Alice, note.Id, 1, Doc(block with { Data = J("""{"text":"newword 新的字"}""") })), "save version 2");
        Eq(1, w.Count("newword"), "the new word at once");
        Eq(1, w.Count("新的字"), "the new Chinese at once");
        Eq(0, w.Count("oldword"), "the old word is gone");
        Ok(w.Notes.RestoreRevision(Alice, note.Id, 1, v2.Revision), "go back");
        Eq(1, w.Count("oldword"), "back again after restoring");
        Eq(0, w.Count("newword"), "and the newer word is gone");
        w.Make(w.P.Id, "fresh-artifact.pdf");
        Eq(1, w.Count("fresh-artifact"), "a new artifact at once");
        string Snapshot() => string.Join("|", new[] { "oldword", "舊的", "fresh", "catch" }.SelectMany(q => w.Find(Alice, q).Hits)
            .Select(h => h.Kind + ":" + h.ItemId + ":" + h.BlockId + ":" + h.Snippet));
        string before = Snapshot();
        Code(LeafErrors.RegistryAccessDenied, w.Search.Rebuild(Agent), "an agent rebuilds");
        var report = Ok(w.Search.Rebuild(Alice), "rebuild");
        Eq((1, 1, 0), (report.Notes, report.Artifacts, report.Sources), "everything indexed again");
        Eq(before, Snapshot(), "the same results after rebuilding");
        Eq(3L, long.Parse(w.Reg.Connection.Scalar("SELECT count(*) FROM note_revisions")!), "rebuilding touched no note");
    }

    // ------------------------------------------------------------------ SR5

    private static void SR5Permissions()
    {
        using var w = new World();
        w.Note("P 的筆記", Lifecycle.Pinned, Para("共用的字 shared"));
        w.Note(w.Q.Id, "Q 的祕密標題", Lifecycle.Pinned, Para("共用的字 shared"));
        w.Make(w.Q.Id, "shared-q.pdf");
        Eq(3, w.Count("shared"), "alice sees both projects");
        var bob = w.Find(Bob, "shared");
        Eq((0, 0), (bob.Total, bob.Hits.Count), "bob sees nothing, not even a count");
        Eq(0, w.Find(Bob, "祕密").Total, "bob cannot find Q's title");
        var agent = w.Find(Agent, "shared");
        Eq(1, agent.Total, "the agent sees only P");
        True(agent.Hits.All(h => h.ProjectId == w.P.Id), "only P's hits");
        Eq(0, w.Find(Agent, "祕密").Total, "the agent cannot find Q's title");
        Eq(0, w.Find(Agent, "shared-q").Total, "nor Q's artifact");
        Code(LeafErrors.RegistryNotFound, w.Search.Search(Agent, "shared", new SearchOptions(Project: w.Q.Id)), "the agent asks for Q");
        Code(LeafErrors.RegistryNotFound, w.Search.Search(Bob, "shared", new SearchOptions(Project: w.P.Id)), "bob asks for P");
        Eq(2, w.Find(Alice, "shared", new SearchOptions(Project: w.Q.Id)).Total, "alice limits to Q");
        Eq(1, w.Find(Alice, "shared", new SearchOptions(Kinds: [SearchKind.Artifact])).Total, "artifacts only");
        True(w.Find(Alice, "shared").Hits.All(h => h.Snippet.Length <= 82 + 2), "a snippet is a short piece, not the whole note");
    }

    // ------------------------------------------------------------------ SR6

    private static void SR6Revoked()
    {
        using var w = new World();
        w.Note("p", Lifecycle.Pinned, Para("grantword"));
        Eq(1, w.Find(Agent, "grantword").Total, "with the grant");
        Ok(w.Reg.Revoke(Alice, w.AgentGrant.Id), "revoke");
        Eq(0, w.Find(Agent, "grantword").Total, "gone at the next query after revoking");
        var agent2 = ActorContext.Create("agent-b", ActorType.Agent).Value;
        Ok(w.Reg.Grant(Alice, w.P.Id, agent2, GrantAccess.Read, w.Clock.Now.AddHours(1)), "a short grant");
        Eq(1, w.Find(agent2, "grantword").Total, "before it expires");
        w.Clock.Now = w.Clock.Now.AddHours(2);
        Eq(0, w.Find(agent2, "grantword").Total, "gone once it expired");
    }

    // ------------------------------------------------------------------ SR7

    private static void SR7Layers()
    {
        using var w = new World();
        var cache = w.Note("cache layerword", Lifecycle.Cache, Para("x"));
        var draft = w.Note("draft layerword", Lifecycle.GeneratedDraft, Para("x"));
        var review = w.Make(w.P.Id, "layerword-approved.pdf", review: true);
        var approved = Ok(w.Art.ApproveArtifact(Alice, review.Id), "approve");
        var ready = w.Make(w.P.Id, "layerword-ready.pdf");
        var pinned = w.Note("pinned layerword", Lifecycle.Pinned, Para("x"));
        var hits = w.Find(Alice, "layerword").Hits;
        Eq("Pinned,ApprovedArtifact,Reference,Draft,Cache", string.Join(",", hits.Select(h => h.Layer)), "the layers in order");
        Eq("pinned,approved,ready,draft,cache", string.Join(",", hits.Select(h => h.ReviewStatus)), "the review status of each");
        Eq((SearchKind.Note, pinned.Id.Value, (Guid?)null, 1), (hits[0].Kind, hits[0].ItemId, hits[0].BlockId, hits[0].Version), "the pinned note's title");
        Eq((SearchKind.Artifact, approved.Id.Value, approved.Version, false), (hits[1].Kind, hits[1].ItemId, hits[1].Version, hits[1].Stale), "the approved artifact");
        Eq(ready.Id.Value, hits[2].ItemId, "the ready artifact");
        Eq(draft.Id.Value, hits[3].ItemId, "the draft");
        Eq(cache.Id.Value, hits[4].ItemId, "the cache note");
        True(hits.All(h => h.ProjectId == w.P.Id && h.Matches >= 1), "project and match count");
        var page = w.Find(Alice, "layerword", new SearchOptions(Offset: 1, Limit: 2));
        Eq((5, 2), (page.Total, page.Hits.Count), "a page");
        Eq(hits[1].ItemId, page.Hits[0].ItemId, "the page starts at the offset");
        var twice = w.Note("twice", Lifecycle.Pinned, Para("rankword rankword"));
        var once = w.Note("once", Lifecycle.Pinned, Para("rankword"));
        Eq(twice.Id.Value, w.Find(Alice, "rankword").Hits[0].ItemId, "more matches first within a layer");
        Eq(once.Id.Value, w.Find(Alice, "rankword").Hits[1].ItemId, "then the rest");
    }

    // ------------------------------------------------------------------ SR8

    private static void SR8Stale()
    {
        using var w = new World();
        var v1 = w.Source("s.txt", "one");
        var made = w.Make(w.P.Id, "staleword-made.pdf", false, new ProvenanceLink(Relation.DerivedFrom, v1.Id, null));
        var note = w.Note("staleword note", Lifecycle.Pinned, B("source_embed", $$"""{"source_ref":"source:{{G(v1.Id)}}"}"""));
        var before = w.Find(Alice, "staleword").Hits;
        Eq(2, before.Count, "the artifact and the note");
        True(before.All(h => !h.Stale), "nothing stale yet");
        True(before.Single(h => h.Kind == SearchKind.Artifact).SourceRefs.Contains("source:" + G(v1.Id)), "the artifact names its source");
        True(before.Single(h => h.Kind == SearchKind.Note).SourceRefs.Contains("source:" + G(v1.Id)), "the note names its source");
        Eq(false, w.Find(Alice, "s.txt").Hits.Single().Stale, "the source itself");
        var v2 = w.Source("s.txt", "two");
        Eq(2, v2.Version, "a new version of the source");
        var after = w.Find(Alice, "staleword").Hits;
        True(after.Single(h => h.Kind == SearchKind.Artifact).Stale, "the artifact made from version 1 is stale");
        True(after.Single(h => h.ItemId == note.Id.Value).Stale, "the note citing version 1 is stale");
        var sources = w.Find(Alice, "s.txt").Hits;
        Eq(2, sources.Count, "both versions of the source");
        True(sources.Single(h => h.Version == 1).Stale && !sources.Single(h => h.Version == 2).Stale, "only the old version is stale");
        var fixedNote = Ok(w.Notes.SaveRevision(Alice, note.Id, 1, Doc(B("source_embed", $$"""{"source_ref":"source:{{G(v2.Id)}}"}"""))), "cite version 2");
        True(!w.Find(Alice, "staleword").Hits.Single(h => h.ItemId == note.Id.Value).Stale, "citing the new version is not stale");
        Eq(2, fixedNote.Revision, "a new revision");
        Eq(made.Id.Value, after.Single(h => h.Kind == SearchKind.Artifact).ItemId, "the same artifact");
    }

    // ------------------------------------------------------------------ SR9

    private static void SR9Archived()
    {
        using var w = new World();
        var temp = w.Note("temp", Lifecycle.Temp, Para("tempword"));
        var cache = w.Note("cache", Lifecycle.Cache, Para("cacheword"));
        Eq(1, w.Count("tempword"), "a temp note before it expires");
        w.Clock.Now = w.Clock.Now.AddDays(2);
        Ok(w.Notes.ArchiveExpired(Alice), "archive");
        Eq(0, w.Count("tempword"), "archived: not found by default");
        var all = w.Find(Alice, "tempword", new SearchOptions(IncludeArchived: true));
        Eq(temp.Id.Value, all.Hits.Single().ItemId, "found when asked");
        Eq(1, w.Count("cacheword"), "a cache note");
        Ok(w.Notes.PurgeCache(Alice), "clear caches");
        Eq(0, w.Count("cacheword"), "gone after clearing");
        Eq(0L, long.Parse(w.Reg.Connection.Scalar("SELECT count(*) FROM search_docs WHERE item_id = ?", G(cache.Id))!), "its index rows are gone too");
    }

    // ------------------------------------------------------------------ SR10

    private static void SR10Cache()
    {
        string src = Sha("source bytes"), prompt = Sha("prompt");
        var parts = new CacheKeyParts(src, "1", "ocr-tool", "1.0.0", "project:p", "leaf-2b", "2026.11", """{"b":1,"a":[1,2],"c":{"y":1,"x":2}}""", prompt, 3);
        string key = Ok(CacheKey.Compute(parts), "a key");
        Eq(64, key.Length, "64 hex characters");
        Eq(key, Ok(CacheKey.Compute(parts), "again"), "the same parts give the same key");
        Eq(key, Ok(CacheKey.Compute(parts with { ParametersJson = """ { "c" : {"x":2,"y":1}, "a":[1,2], "b":1 } """ }), "reordered"), "key order and spaces do not matter");
        var variants = new[]
        {
            parts with { SourceSha256 = Sha("other") }, parts with { SourceRevision = "2" }, parts with { ToolId = "ocr-tool-2" },
            parts with { ToolVersion = "1.0.1" }, parts with { ModelId = "leaf-4b" }, parts with { ModelVersion = "2026.12" },
            parts with { ParametersJson = """{"b":2,"a":[1,2],"c":{"y":1,"x":2}}""" }, parts with { ParametersJson = """{"b":1,"a":[2,1],"c":{"y":1,"x":2}}""" },
            parts with { PromptSha256 = Sha("other prompt") }, parts with { PromptSha256 = null }, parts with { ReviewRevision = 4 },
            parts with { PolicyScope = "project:q" }, parts with { ModelId = null, ModelVersion = null },
        };
        var keys = variants.Select(v => Ok(CacheKey.Compute(v), "variant")).Append(key).ToList();
        Eq(keys.Count, keys.Distinct().Count(), "any change in any part gives another key");
        var incomplete = new[]
        {
            parts with { SourceSha256 = "abc" }, parts with { SourceRevision = " " }, parts with { ToolId = "" }, parts with { ToolVersion = "" },
            parts with { PolicyScope = "" }, parts with { ModelVersion = null }, parts with { ParametersJson = "[1]" },
            parts with { ParametersJson = """{"api_token":"x"}""" }, parts with { PromptSha256 = "xyz" }, parts with { ReviewRevision = -1 },
        };
        foreach (var bad in incomplete) Code(LeafErrors.CacheKeyIncomplete, CacheKey.Compute(bad), "incomplete: " + bad);
        Code(LeafErrors.CacheKeyIncomplete, CacheKey.Compute(null), "no parts");

        using var w = new World();
        var v1 = w.Source("in.txt", "one");
        var used = w.Note("used note", Lifecycle.Pinned, Para("used"));
        var target = w.Note("cache target", Lifecycle.Cache, Para("cachehit"));
        var other = w.Note("other cache", Lifecycle.Cache, Para("othercache"));
        var pinned = w.Note("pinned", Lifecycle.Pinned, Para("p"));
        CacheKeyParts Scope(string s) => parts with { PolicyScope = s, ModelId = null, ModelVersion = null };
        var bySource = Ok(w.Search.RegisterCache(Agent, w.P.Id, Scope("source"), SearchKind.Note, target.Id.Value, new CacheDependencies(Sources: [v1.Id])), "register (source)");
        True(bySource.Valid, "valid when made");
        Eq(bySource.Key, Ok(w.Search.RegisterCache(Agent, w.P.Id, Scope("source"), SearchKind.Note, target.Id.Value), "again").Key, "registering again gives the entry");
        Code(LeafErrors.IdempotencyConflict, w.Search.RegisterCache(Agent, w.P.Id, Scope("source"), SearchKind.Note, other.Id.Value), "the same key for another target");
        var byNote = Ok(w.Search.RegisterCache(Agent, w.P.Id, Scope("note"), SearchKind.Note, other.Id.Value, new CacheDependencies(Notes: [(used.Id, 1)])), "register (note)");
        var byGrant = Ok(w.Search.RegisterCache(Agent, w.P.Id, Scope("grant"), SearchKind.Note, other.Id.Value, new CacheDependencies(Grants: [w.AgentGrant.Id])), "register (grant)");
        var byModel = Ok(w.Search.RegisterCache(Alice, w.P.Id, parts with { PolicyScope = "model" }, SearchKind.Note, other.Id.Value), "register (model)");
        var byTool = Ok(w.Search.RegisterCache(Alice, w.P.Id, Scope("tool"), SearchKind.Note, other.Id.Value), "register (tool)");
        Code(LeafErrors.CacheKeyIncomplete, w.Search.RegisterCache(Alice, w.P.Id, Scope("x"), SearchKind.Note, pinned.Id.Value), "a pinned note is no cache target");
        Code(LeafErrors.CacheKeyIncomplete, w.Search.RegisterCache(Alice, w.Q.Id, Scope("x"), SearchKind.Note, other.Id.Value), "a target in another project");
        Code(LeafErrors.RegistryNotFound, w.Search.RegisterCache(Agent, w.Q.Id, Scope("x"), SearchKind.Note, other.Id.Value), "the agent registers in Q");
        Code(LeafErrors.RegistryNotFound, w.Search.GetCache(Bob, bySource.Key), "bob cannot see the entry");
        Eq(1, w.Count("cachehit"), "a cache note with a valid entry is found");

        Ok(w.Notes.SaveRevision(Alice, used.Id, 1, Doc(Para("changed"))), "the used note changes");
        Code(LeafErrors.CacheInvalidated, w.Search.GetCache(Alice, byNote.Key), "a used note changed");
        Eq("note_changed", w.Reg.Connection.Scalar("SELECT reason FROM cache_entries WHERE key = ?", byNote.Key), "marked, with why");
        Ok(w.Reg.Revoke(Alice, w.AgentGrant.Id), "revoke the agent's grant");
        Code(LeafErrors.CacheInvalidated, w.Search.GetCache(Alice, byGrant.Key), "a grant revoked");
        Code(LeafErrors.RegistryAccessDenied, w.Search.InvalidateStale(Agent), "an agent sweeps");
        var report = Ok(w.Search.InvalidateStale(Alice, new Dictionary<string, string> { ["other-tool"] = "9" }, new Dictionary<string, string> { ["leaf-2b"] = "2026.12" }), "sweep");
        True(report.Invalidated.Any(x => x.Key == byModel.Key && x.Reason == "model_version"), "a newer model version");
        Ok(w.Search.GetCache(Alice, bySource.Key), "the source entry is still valid");
        w.Source("in.txt", "two");
        Code(LeafErrors.CacheInvalidated, w.Search.GetCache(Alice, bySource.Key), "the source has a new version");
        Eq(0, w.Count("cachehit"), "a cache note whose entry is invalid is not found");
        Code(LeafErrors.CacheInvalidated, w.Search.RegisterCache(Alice, w.P.Id, Scope("source"), SearchKind.Note, target.Id.Value), "an invalid key cannot come back");
        var tools = Ok(w.Search.InvalidateStale(Alice, new Dictionary<string, string> { ["ocr-tool"] = "2.0.0" }), "a newer tool");
        True(tools.Invalidated.Any(x => x.Key == byTool.Key && x.Reason == "tool_version"), "a newer tool version");
        Throws(() => w.Reg.Connection.Execute("UPDATE cache_entries SET target_id = 'x' WHERE key = ?", byTool.Key), "changing an entry");
        Throws(() => w.Reg.Connection.Execute("UPDATE cache_entries SET invalidated_at = NULL, reason = NULL WHERE key = ?", byTool.Key), "making an entry valid again");
        Throws(() => w.Reg.Connection.Execute("DELETE FROM cache_entries WHERE key = ?", byTool.Key), "deleting an entry");
        Ok(w.Notes.GetNote(Alice, target.Id), "invalidating deleted no note");
        Eq(5L, long.Parse(w.Reg.Connection.Scalar("SELECT count(*) FROM cache_entries")!), "every entry is kept");
    }

    // ------------------------------------------------------------------ SR11

    private static void SR11Baseline()
    {
        using var w = new World();
        const int notes = 1000, artifacts = 1000;
        var words = new[] { "掃描", "合併", "翻譯", "筆記", "成果", "來源", "表格", "公式", "雙面", "頁面" };
        var make = Stopwatch.StartNew();
        for (int i = 0; i < notes; i++)
            Ok(w.Notes.CreateNote(Alice, i % 2 == 0 ? w.P.Id : w.Q.Id, "筆記 " + i, Lifecycle.Pinned,
                Doc(Para(words[i % 10] + "的第" + i + "段 item" + i), Para("第二段 " + words[(i + 3) % 10]), Para("third block " + i), Para("第四段" + words[(i + 7) % 10]))), "note " + i);
        for (int i = 0; i < artifacts; i++) w.Make(i % 2 == 0 ? w.P.Id : w.Q.Id, "file-" + i + ".pdf");
        double made = make.Elapsed.TotalSeconds;
        string revisionsBefore = w.Reg.Connection.Scalar("SELECT count(*) FROM note_revisions")!;
        var first = Stopwatch.StartNew();
        var page = w.Find(Alice, "item999");
        double firstSeconds = first.Elapsed.TotalSeconds;
        Eq(1, page.Total, "one note has item999");
        var times = new List<double>();
        var queries = new[] { "掃描", "合併的第", "item5", "file-42", "third block", "翻譯 第二段", "頁面", "item1000", "公式的第1", "file" };
        for (int round = 0; round < 5; round++)
            foreach (string q in queries)
            {
                var sw = Stopwatch.StartNew();
                Ok(w.Search.Search(Alice, q), q);
                times.Add(sw.Elapsed.TotalMilliseconds);
            }
        times.Sort();
        double p95 = times[(int)Math.Ceiling(times.Count * 0.95) - 1], median = times[times.Count / 2];
        var scan = w.Find(Alice, "掃描", new SearchOptions(Limit: 100));
        Eq((300, 100), (scan.Total, scan.Hits.Count), "掃描 is in 300 blocks (first, second and fourth); one page of 100");
        Code(LeafErrors.SearchQueryTooShort, w.Search.Search(Alice, "字"), "a single character over 5000 documents");
        Eq(revisionsBefore, w.Reg.Connection.Scalar("SELECT count(*) FROM note_revisions"), "searching wrote no note");
        Measures["notes"] = notes;
        Measures["artifacts"] = artifacts;
        Measures["documents"] = long.Parse(w.Reg.Connection.Scalar("SELECT count(*) FROM search_docs")!);
        Measures["make_seconds"] = Math.Round(made, 2);
        Measures["first_query_with_indexing_seconds"] = Math.Round(firstSeconds, 3);
        Measures["query_median_ms"] = Math.Round(median, 1);
        Measures["query_p95_ms"] = Math.Round(p95, 1);
        Measures["queries"] = times.Count;
    }

    // ------------------------------------------------------------------ SR13

    /// <summary>S6.33.1: a word with a single Chinese character between numbers, letters or signs, such as a date.</summary>
    private static void SR13LoneInside()
    {
        using var w = new World();
        var a = Para("我們在3月5日開會，第2版A型B款，（甲）乙丙");
        var b = Para("3年5日，2版，A和B");
        w.Note("標題", Lifecycle.Pinned, a, b);
        foreach (string q in new[] { "3月5日", "3月5", "月5日開會", "在3月5日開", "第2版A型B款", "A型B", "（甲）乙丙", "\"3月5日\" 乙丙" })
        {
            var page = w.Find(Alice, q);
            Eq((1, (Guid?)a.Id), (page.Total, page.Hits.FirstOrDefault()?.BlockId), "found by " + q);
        }
        foreach (string q in new[] { "3日5月", "3月15日", "A型C" }) Eq(0, w.Count(q), "not there: " + q);
    }

    // ------------------------------------------------------------------ SR12

    private static void SR12Source()
    {
        string dir = Path.Combine(_repo, "app", "Leaf.Search");
        var files = Directory.EnumerateFiles(dir, "*.cs", SearchOption.TopDirectoryOnly).ToList();
        True(files.Count >= 5, "source files found: " + files.Count);
        string all = string.Concat(files.Select(File.ReadAllText));
        // The network words are joined at run time (Shell.Tests' shell-no-telemetry looks for them as text).
        string[] forbidden = ["Http" + "Client", "Web" + "Request", "Socket", "Tcp" + "Client", "HttpListener", "WebUtility", "Process", "File", "Directory",
            "FileStream", "StreamWriter", "FileInfo", "DllImport", "LibraryImport", "Microsoft.Win32", "DuplexScanPDF", "GetFolderPath",
            "Notes.Core", "TestNotes", "Thread", "Timer", "Onnx", "InferenceSession", "Embedding", "Vector", "Tensor"];
        var hits = forbidden.Where(word => Regex.IsMatch(all, @"\b" + Regex.Escape(word) + @"\b", RegexOptions.IgnoreCase)).ToList();
        Eq("", string.Join(", ", hits), "network, processes, files, timers, user data, the notes centre or models in Leaf.Search");
        string csproj = File.ReadAllText(Path.Combine(dir, "Leaf.Search.csproj"));
        True(!csproj.Contains("<PackageReference", StringComparison.Ordinal), "no package");
        Eq(5, Regex.Matches(csproj, "<ProjectReference").Count, "five project references (Blocks, Tasks, Artifacts, Registry, Contracts)");
        var refs = typeof(SearchIndex).Assembly.GetReferencedAssemblies().Select(n => n.Name!).ToList();
        True(refs.All(n => n.StartsWith("System", StringComparison.Ordinal) || n.StartsWith("Leaf.", StringComparison.Ordinal)),
            "only framework assemblies and Leaf: " + string.Join(",", refs));
        True(!refs.Any(n => n.StartsWith("System.Net", StringComparison.Ordinal)), "no System.Net assembly");
        True(all.Contains("fts4", StringComparison.Ordinal) || File.ReadAllText(Path.Combine(_repo, "app", "Leaf.Registry", "Schema.cs")).Contains("USING fts4", StringComparison.Ordinal),
            "the index is FTS4 in the registry's database");
    }

    // ------------------------------------------------------------------ SR14, SR15 (S6.46 K3 A)

    /// <summary>SR14: the knowledge base finds passages with only some of the words (a Chinese question too), scores them by BM25, leaves out
    /// drafts, caches and what is archived (temp notes count), keeps two passages of one note at most, cuts long blocks, and keeps to what the actor may read.</summary>
    private static void SR14KnowledgeNotes()
    {
        using var w = new World();
        var a = Para("apple apple banana");
        var b = Para("apple cherry cherry cherry");
        w.Note("n1", Lifecycle.Evidence, a);
        w.Note("n2", Lifecycle.Evidence, b);
        w.Note("n3", Lifecycle.Evidence, Para("durian"));
        var page = Ok(w.Search.Retrieve(Alice, w.P.Id, "apple banana"), "retrieve");
        Eq(2, page.Looked, "two passages have a word");
        Eq(2, page.Passages.Count, "both");
        // by hand: n = 2, average length 3.5; idf(apple) = ln(1 + 0.5 / 2.5), idf(banana) = ln(1 + 1.5 / 1.5)
        double apple = Math.Log(1.2), banana = Math.Log(2.0);
        double n1 = apple * 2 * 2.2 / (2 + 1.2 * (0.25 + 0.75 * 3 / 3.5)) + banana * 1 * 2.2 / (1 + 1.2 * (0.25 + 0.75 * 3 / 3.5));
        double n2 = apple * 1 * 2.2 / (1 + 1.2 * (0.25 + 0.75 * 4 / 3.5));
        Eq(a.Id, page.Passages[0].BlockId, "n1 first");
        Eq(Math.Round(n1, 6), page.Passages[0].Score, "n1's BM25");
        Eq(Math.Round(n2, 6), page.Passages[1].Score, "n2's BM25");

        var wgan = Para("WGAN 的學習率設為 0.0002，判別器每步更新 5 次。");
        w.Note("WGAN 實驗紀錄", Lifecycle.Pinned, wgan);
        Eq(0, w.Count("WGAN 的學習率設多少"), "the search of 搜尋 needs every word");
        var asked = Ok(w.Search.Retrieve(Alice, w.P.Id, "WGAN 的學習率設多少"), "a Chinese question");
        Eq(wgan.Id, asked.Passages[0].BlockId, "found by some of its words");
        True(asked.Passages[0] is { Pinned: true, Title: "WGAN 實驗紀錄", Kind: SearchKind.Note }, "pinned, with the note's title");

        w.Note("draft", Lifecycle.GeneratedDraft, Para("draftonly"));
        w.Note("temp", Lifecycle.Temp, Para("temponly"));
        w.Note("cache", Lifecycle.Cache, Para("cacheonly"));
        foreach (string q in new[] { "draftonly", "cacheonly" })
            Eq(0, Ok(w.Search.Retrieve(Alice, w.P.Id, q), q).Passages.Count, "not in the knowledge base: " + q);
        Eq(1, Ok(w.Search.Retrieve(Alice, w.P.Id, "temponly"), "temp").Passages.Count, "a note the person writes (temp until pinned) counts");

        var many = Enumerable.Range(0, 5).Select(i => Para("repeat word " + i)).ToArray();
        w.Note("many", Lifecycle.Evidence, many);
        var per = Ok(w.Search.Retrieve(Alice, w.P.Id, "repeat"), "repeat");
        Eq(2, per.Passages.Count, "two passages of one note at most");
        Eq(3, Ok(w.Search.Retrieve(Alice, w.P.Id, "repeat", new KnowledgeOptions(PerItem: 3)), "three").Passages.Count, "unless asked");

        string longText = string.Join("", Enumerable.Range(0, 40).Select(i => "longword 第" + i + "句很長的內容。"));
        w.Note("long", Lifecycle.Evidence, Para(longText));
        var cut = Ok(w.Search.Retrieve(Alice, w.P.Id, "longword", new KnowledgeOptions(MaxChars: 150, PerItem: 10, Limit: 10)), "long");
        True(cut.Passages.Count > 1 && cut.Passages.All(p => p.Text.Length <= 150), "a long block is cut into passages");

        w.Note(w.Q.Id, "Q", Lifecycle.Pinned, Para("apple secret"));
        True(Ok(w.Search.Retrieve(Alice, w.P.Id, "apple secret"), "P only").Passages.All(p => p.Title != "Q"), "only the project asked for");
        Code(LeafErrors.RegistryNotFound, w.Search.Retrieve(Bob, w.P.Id, "apple"), "bob cannot read P");
        Code(LeafErrors.RegistryNotFound, w.Search.Retrieve(Agent, w.Q.Id, "apple"), "the agent cannot read Q");
        Eq(0, Ok(w.Search.Retrieve(Alice, w.P.Id, "的"), "one character").Passages.Count, "a CJK character alone is not a word");
        foreach (string bad in new[] { "", "  ", new string('字', 201), "a\u0001b" })
            Code(LeafErrors.SearchQueryInvalid, w.Search.Retrieve(Alice, w.P.Id, bad), "a bad question");
        Code(LeafErrors.SearchQueryInvalid, w.Search.Retrieve(Alice, w.P.Id, "apple", new KnowledgeOptions(Limit: 11)), "more than 10");
        var archived = w.Note("old", Lifecycle.Evidence, Para("archivedword"));
        w.Reg.Connection.Execute("UPDATE notes SET archived_at = ? WHERE id = ?", ProjectRegistry.StampOf(w.Clock.Now), G(archived.Id));
        Eq(0, Ok(w.Search.Retrieve(Alice, w.P.Id, "archivedword"), "archived").Passages.Count, "archived: left out");
    }

    /// <summary>SR15: the words read from inside files (the text cache) count for approved artifacts and the newest version of a source;
    /// without the text cache only notes count; the count of the knowledge base.</summary>
    private static void SR15KnowledgeFiles()
    {
        using var w = new World();
        using var texts = TextCache.Open(Path.Combine(w.Dir, "search-text.sqlite"));
        var src = w.Source("plan.txt", "預算表 v1");
        texts.Put(src.Sha256, TextCache.Done, [new TextPart(0, "第一版預算：機器學習經費五萬元。")]);
        var approved = w.Make(w.P.Id, "ocr.pdf", review: true);
        Ok(w.Art.ApproveArtifact(Alice, approved.Id), "approve");
        var waiting = w.Make(w.P.Id, "wait.pdf", review: true);
        texts.Put(approved.Sha256, TextCache.Done, [new TextPart(3, "掃描結果：經費核銷流程說明。")]);
        texts.Put(waiting.Sha256, TextCache.Done, [new TextPart(1, "經費還沒審核的內容。")]);

        var found = Ok(w.Search.Retrieve(Alice, w.P.Id, "經費多少", null, texts), "files");
        True(found.Passages.Any(p => p is { Kind: SearchKind.Source, Title: "plan.txt", Page: 0 } && p.ItemId == src.Id.Value), "the source");
        True(found.Passages.Any(p => p is { Kind: SearchKind.Artifact, Page: 3 } && p.ItemId == approved.Id.Value), "the approved artifact, with its page");
        True(found.Passages.All(p => p.ItemId != waiting.Id.Value), "not an artifact waiting for review");
        Eq(0, Ok(w.Search.Retrieve(Alice, w.P.Id, "經費多少"), "no cache").Passages.Count, "without the text cache only notes count");
        Eq(0, Ok(w.Search.Retrieve(Alice, w.P.Id, "經費多少", new KnowledgeOptions(Artifacts: false, Sources: false), texts), "kinds").Passages.Count, "kinds left out");

        File.WriteAllText(Path.Combine(w.Src, "plan.txt"), "預算表 v2");
        var newer = Ok(w.Art.RegisterSource(Alice, w.P.Id, w.Root.Id, "plan.txt", "text/plain"), "version 2");
        texts.Put(newer.Sha256, TextCache.Done, [new TextPart(0, "第二版預算：經費十萬元。")]);
        var now = Ok(w.Search.Retrieve(Alice, w.P.Id, "經費", null, texts), "newest");
        True(now.Passages.Any(p => p.ItemId == newer.Id.Value) && now.Passages.All(p => p.ItemId != src.Id.Value), "only the newest version");

        w.Note("n", Lifecycle.Pinned, Para("x"));
        w.Note("d", Lifecycle.GeneratedDraft, Para("y"));
        w.Note("t", Lifecycle.Temp, Para("z"));
        var count = Ok(w.Search.CountKnowledge(Alice, w.P.Id), "count");
        Eq((2, 1, 1), (count.Notes, count.Artifacts, count.Sources), "two notes (pinned and temp, not the draft), one approved artifact, one source");
        Code(LeafErrors.RegistryNotFound, w.Search.CountKnowledge(Bob, w.P.Id), "bob");
    }
}
