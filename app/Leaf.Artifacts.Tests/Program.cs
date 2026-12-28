using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Artifacts.Tests;

/// <summary>S6.3 A1-A12 (spec 4.3). Usage: Leaf.Artifacts.Tests [--repo &lt;root&gt;] [--evidence &lt;folder&gt;]
/// [--only &lt;prefix&gt;]. Prints "ARTIFACT TESTS: n passed, m failed, t total"; exit 0 only when nothing failed.
/// <c>--child &lt;point&gt; &lt;db&gt; &lt;data&gt; &lt;project&gt;</c> is the A8 child: it stages and finalizes one artifact and
/// stops at the fault point (prints "AT point" and waits) until the parent kills it. Everything is in one new
/// temporary folder, removed at the end. Error codes are compared as <see cref="LeafErrors"/> objects, never as text.</summary>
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

    private static readonly ActorContext Alice = User("alice"), Bob = User("bob");
    private static readonly ActorContext Agent = ActorContext.Create("agent-a", ActorType.Agent).Value;

    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj << >> endobj\ntrailer << >>\n%%EOF\n");

    private static int Main(string[] args)
    {
        if (args.Length >= 5 && args[0] == "--child") return Child(args[1], args[2], args[3], args[4]);
        _repo = Arg(args, "--repo") ?? FindRepo();
        string? evidence = Arg(args, "--evidence"), only = Arg(args, "--only");
        _temp = Path.Combine(Path.GetTempPath(), "LeafStudio-test-projects-artifacts-" + Guid.NewGuid().ToString("N")[..10]);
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
            Run("A1-schema-upgrade", A1Upgrade);
            Run("A2-source-registration", A2Sources);
            Run("A3-source-versions-and-stale", A3Versions);
            Run("A4-stage-and-finalize", A4Stage);
            Run("A5-idempotency", A5Idempotency);
            Run("A6-format-and-size", A6Format);
            Run("A7-access", A7Access);
            Run("A8-killed-at-each-fault-point", A8Kill);
            Run("A9-repair-report", A9Report);
            Run("A10-export-copy", A10Export);
            Run("A11-provenance", A11Provenance);
            Run("A12-source-scan", A12Source);
            Run("A13-refuse-and-restore", A13Refuse);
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
                ["schema"] = "leaf.artifacts-tests/1",
                ["results"] = new JsonArray([.. Results.Select(r => (JsonNode)new JsonObject
                    { ["name"] = r.Name, ["pass"] = r.Pass, ["detail"] = r.Detail, ["seconds"] = Math.Round(r.Seconds, 3) })]),
            };
            File.WriteAllText(Path.Combine(evidence, "artifacts_tests.json"), json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        Console.WriteLine($"ARTIFACT TESTS: {pass} passed, {fail} failed, {Results.Count} total");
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

    private static ActorContext User(string id) => ActorContext.Create(id, ActorType.User).Value;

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

    private static string NewDir(string name)
    {
        string dir = Path.Combine(_temp, name + "-" + ++_n);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string ShaFile(string file) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));

    private static byte[] ReadAll(Stream s)
    {
        using (s)
        {
            var m = new MemoryStream();
            s.CopyTo(m);
            return m.ToArray();
        }
    }

    private static StageRequest Req(string name, string media, byte[] content, LogicalArtifactId? logical = null, string? key = null,
        params ProvenanceLink[] links) => new(name, media, new MemoryStream(content), logical, key, links);

    private static byte[] PdfWith(string text) => [.. Pdf, .. Encoding.UTF8.GetBytes(text)];

    /// <summary>A world in its own folder: a registry with alice's workspace and projects P and Q, a store, and a
    /// folder registered to P (read) and one to P (read_write).</summary>
    private sealed class World : IDisposable
    {
        public readonly string Dir, DbFile, Data, Folder, Out;
        public readonly Clock Clock = new(new DateTimeOffset(2026, 11, 30, 3, 0, 0, TimeSpan.Zero));
        public ProjectRegistry Reg = null!;
        public ArtifactStore Store = null!;
        public WorkspaceInfo W = null!;
        public ProjectInfo P = null!, Q = null!;
        public RootInfo In = null!, Write = null!;

        public World()
        {
            Dir = NewDir("world");
            DbFile = Path.Combine(Dir, "catalog", "leaf.sqlite");
            Data = Path.Combine(Dir, "data");
            Folder = Path.Combine(Dir, "user-folder");
            Out = Path.Combine(Dir, "exports");
            Directory.CreateDirectory(Folder);
            Directory.CreateDirectory(Out);
            Open();
            W = Ok(Reg.CreateWorkspace(Alice, "w"), "workspace");
            P = Ok(Reg.CreateProject(Alice, W.Id, null, "P"), "P");
            Q = Ok(Reg.CreateProject(Alice, W.Id, null, "Q"), "Q");
            In = Ok(Reg.RegisterRoot(Alice, P.Id, Folder, RootAccess.Read), "folder");
            Write = Ok(Reg.RegisterRoot(Alice, P.Id, Out, RootAccess.ReadWrite), "exports");
        }

        public void Open()
        {
            Reg = Ok(ProjectRegistry.Open(DbFile, Clock), "open registry");
            Store = Ok(ArtifactStore.Create(Reg, Data), "store");
        }

        public string Staging => Path.Combine(Data, "staging");
        public string Blobs => Path.Combine(Data, "blobs", "sha256");
        public string BlobOf(string sha) => Path.Combine(Blobs, sha[..2], sha);
        public string[] StagingFiles => Directory.GetFiles(Staging);
        public string[] BlobFiles => Directory.GetFiles(Blobs, "*", SearchOption.AllDirectories);

        public ArtifactInfo Make(ProjectId project, string name, byte[] content, bool review = false, params ProvenanceLink[] links)
        {
            var staged = Ok(Store.Stage(Alice, project, Req(name, "application/pdf", content, null, null, links)), "stage " + name);
            return Ok(Store.Finalize(Alice, staged.Id, review), "finalize " + name);
        }

        public void Dispose() => Reg.Dispose();
    }

    private static void Junction(string link, string target)
    {
        var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in new[] { "/c", "mklink", "/J", link, target }) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        p.WaitForExit(30_000);
        True(p.ExitCode == 0 && Directory.Exists(link), "mklink /J made " + Path.GetFileName(link));
    }

    /// <summary>S6.36 (K4 A): 不採用 and 取回; an agent only its own, and only before a person decided.</summary>
    private static void A13Refuse()
    {
        using var w = new World();
        Ok(w.Reg.Grant(Alice, w.P.Id, Agent, GrantAccess.Edit, w.Clock.Now.AddDays(1)), "the agent edits P");
        var hers = w.Make(w.P.Id, "a.pdf", Pdf, true);
        var id = LeafIds.New<ArtifactId>();
        var staged = Ok(w.Store.Stage(Agent, w.P.Id, Req("b.pdf", "application/pdf", Pdf) with { NewId = id }), "stage");
        True(staged.Id == id && staged.CreatedBy == "agent-a", "its ID and maker");
        Code(LeafErrors.ArtifactState, w.Store.RefuseArtifact(Agent, id), "not finished");
        Ok(w.Store.Finalize(Agent, id, true), "finalize");
        Code(LeafErrors.RegistryAccessDenied, w.Store.RefuseArtifact(Agent, hers.Id), "not its own");
        Code(LeafErrors.RegistryNotFound, w.Store.RefuseArtifact(Bob, id), "a stranger");
        Ok(w.Store.RefuseArtifact(Agent, id), "its own");
        Code(LeafErrors.ArtifactState, w.Store.ApproveArtifact(Alice, id), "refused");
        Code(LeafErrors.RegistryAccessDenied, w.Store.RestoreArtifact(Agent, id), "only people bring back");
        True(!Ok(w.Store.RestoreArtifact(Alice, id), "取回").Stale, "not stale");
        Code(LeafErrors.ArtifactState, w.Store.RefuseArtifact(Agent, id), "a person decided");
        Ok(w.Store.ApproveArtifact(Alice, id), "採用");
        Code(LeafErrors.ArtifactState, w.Store.RefuseArtifact(Alice, id), "too late");
    }

    // ------------------------------------------------------------------ A1

    private static void A1Upgrade()
    {
        string dir = NewDir("upgrade"), file = Path.Combine(dir, "leaf.sqlite");
        ProjectId p;
        using (var v1 = Ok(ProjectRegistry.Open(file, TimeProvider.System, [Schema.V1]), "a version 1 database"))
        {
            Eq(1, v1.SchemaVersion, "version 1");
            var w = Ok(v1.CreateWorkspace(Alice, "w"), "workspace");
            p = Ok(v1.CreateProject(Alice, w.Id, null, "kept"), "project").Id;
            Ok(v1.AddMember(Alice, p, "bob", MemberRole.Viewer), "member");
        }
        using var v2 = Ok(ProjectRegistry.Open(file, TimeProvider.System, [Schema.V1, Schema.V2]), "opened by S6.3 (versions 1 and 2)");
        Eq(2, v2.SchemaVersion, "upgraded to version 2");
        Eq("kept", Ok(v2.GetProject(Bob, p), "project after the upgrade").Name, "projects and members are kept");
        var store = Ok(ArtifactStore.Create(v2, Path.Combine(dir, "data")), "store on the upgraded database");
        var staged = Ok(store.Stage(Alice, p, Req("a.pdf", "application/pdf", Pdf)), "the new tables work");
        Eq(ArtifactState.Staged, staged.State, "staged");
        string def = ArtifactStore.DefaultDataRoot();
        True(def.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), StringComparison.OrdinalIgnoreCase)
             && def.EndsWith("\\Leaf Studio\\projects", StringComparison.OrdinalIgnoreCase), "Z3 A data root (S6.20 R5 A; was \\Leaf): " + def);
        Code(LeafErrors.RootInvalid, ArtifactStore.Create(v2, "relative"), "a relative data root");
        Code(LeafErrors.RootInvalid, ArtifactStore.Create(v2, @"\\server\share"), "a network data root");
    }

    // ------------------------------------------------------------------ A2

    private static void A2Sources()
    {
        using var w = new World();
        string doc = Path.Combine(w.Folder, "doc.pdf");
        File.WriteAllBytes(doc, PdfWith("source"));
        Directory.CreateDirectory(Path.Combine(w.Folder, "sub"));
        var stamp = File.GetLastWriteTimeUtc(doc);
        string sha = ShaFile(doc);
        string[] before = Directory.GetFileSystemEntries(w.Folder, "*", SearchOption.AllDirectories);
        var s = Ok(w.Store.RegisterSource(Alice, w.P.Id, w.In.Id, "doc.pdf", "application/pdf"), "register");
        Eq(1, s.Version, "version 1");
        Eq(sha, s.Sha256, "SHA-256 of the file");
        Eq(new FileInfo(doc).Length, s.Length, "length");
        Eq(sha, ShaFile(doc), "the original is unchanged");
        Eq(stamp, File.GetLastWriteTimeUtc(doc), "its write time is unchanged");
        Eq(string.Join("|", before), string.Join("|", Directory.GetFileSystemEntries(w.Folder, "*", SearchOption.AllDirectories)), "nothing made in the folder");
        Eq(0, w.BlobFiles.Length, "the original is not copied into the blob store");
        Eq(s, Ok(w.Store.GetSource(Alice, s.Id), "get"), "get");

        foreach (var (path, what) in new (string, string)[]
                 {
                     (@"..\outside.pdf", "parent folder"), (@"sub\..\doc.pdf", "a .. inside"), (doc, "a full path"), ("C:doc.pdf", "drive-relative"),
                     ("missing.pdf", "missing"), ("sub", "a folder"), ("", "empty"), ("CON", "a device name"), (@"sub\a:b", "a stream"),
                 })
            Code(LeafErrors.SourceOutsideRoot, w.Store.RegisterSource(Alice, w.P.Id, w.In.Id, path, "application/pdf"), what);
        Code(LeafErrors.ArtifactFormat, w.Store.RegisterSource(Alice, w.P.Id, w.In.Id, "doc.pdf", "PDF"), "a bad media type");

        string elsewhere = NewDir("elsewhere");
        File.WriteAllBytes(Path.Combine(elsewhere, "x.pdf"), Pdf);
        Junction(Path.Combine(w.Folder, "link"), elsewhere);
        Code(LeafErrors.RootReparsePoint, w.Store.RegisterSource(Alice, w.P.Id, w.In.Id, @"link\x.pdf", "application/pdf"), "through a junction inside the folder");
        Code(LeafErrors.RegistryNotFound, w.Store.RegisterSource(Alice, w.Q.Id, w.In.Id, "doc.pdf", "application/pdf"), "P's folder for project Q");
        Ok(w.Reg.AddMember(Alice, w.P.Id, "bob", MemberRole.Viewer), "bob viewer");
        Code(LeafErrors.RegistryAccessDenied, w.Store.RegisterSource(Bob, w.P.Id, w.In.Id, "doc.pdf", "application/pdf"), "a viewer cannot register");
        Ok(w.Store.GetSource(Bob, s.Id), "a viewer reads it");
        Code(LeafErrors.RegistryNotFound, w.Store.GetSource(Agent, s.Id), "an agent without a grant");
    }

    // ------------------------------------------------------------------ A3

    private static void A3Versions()
    {
        using var w = new World();
        string doc = Path.Combine(w.Folder, "doc.pdf");
        File.WriteAllBytes(doc, PdfWith("one"));
        var v1 = Ok(w.Store.RegisterSource(Alice, w.P.Id, w.In.Id, "doc.pdf", "application/pdf"), "v1");
        Eq(v1, Ok(w.Store.RegisterSource(Alice, w.P.Id, w.In.Id, "DOC.pdf", "application/pdf"), "same content"), "the same content is the same version");
        var made = w.Make(w.P.Id, "out.pdf", PdfWith("made from one"), false, new ProvenanceLink(Relation.DerivedFrom, v1.Id, null));
        True(!made.Stale, "not stale yet");
        File.WriteAllBytes(doc, PdfWith("two"));
        var v2 = Ok(w.Store.RegisterSource(Alice, w.P.Id, w.In.Id, "doc.pdf", "application/pdf"), "v2");
        Eq(2, v2.Version, "new content: version 2");
        True(Ok(w.Store.GetArtifact(Alice, made.Id), "after").Stale, "made from version 1: stale now");
        True(w.Store.Events(made.Id).Any(e => e.Kind == "stale"), "a stale event");
        var fresh = w.Make(w.P.Id, "fresh.pdf", PdfWith("made from two"), false, new ProvenanceLink(Relation.DerivedFrom, v2.Id, null));
        Eq(2, Ok(w.Store.RegisterSource(Alice, w.P.Id, w.In.Id, "doc.pdf", "application/pdf"), "again").Version, "unchanged: still version 2");
        True(!Ok(w.Store.GetArtifact(Alice, fresh.Id), "fresh").Stale, "made from version 2: not stale");
        Eq("1,2", string.Join(",", Ok(w.Store.ListSourceVersions(Alice, v1.Id), "versions").Select(v => v.Version)), "both versions are kept");
        Ok(w.Store.MarkStale(Alice, fresh.Id), "mark stale by hand");
        True(Ok(w.Store.GetArtifact(Alice, fresh.Id), "fresh").Stale, "stale by hand");
    }

    // ------------------------------------------------------------------ A4

    private static void A4Stage()
    {
        using var w = new World();
        byte[] content = PdfWith("report");
        var staged = Ok(w.Store.Stage(Alice, w.P.Id, Req("report.pdf", "application/pdf", content)), "stage");
        Eq(ArtifactState.Staged, staged.State, "staged");
        Eq(Sha(content), staged.Sha256, "hash");
        Eq((long)content.Length, staged.Length, "length");
        Eq(1, staged.Version, "version 1");
        Eq(1, w.StagingFiles.Length, "one staging file");
        Eq(0, w.BlobFiles.Length, "nothing published yet");
        Code(LeafErrors.ArtifactState, w.Store.OpenRead(Alice, staged.Id), "a staged artifact cannot be read yet");
        var ready = Ok(w.Store.Finalize(Alice, staged.Id, false), "finalize");
        Eq(ArtifactState.Ready, ready.State, "ready");
        Eq(0, w.StagingFiles.Length, "the staging file is gone");
        string blob = w.BlobOf(ready.Sha256);
        True(File.Exists(blob), "the blob is at sha256\\ab\\<hash>");
        True((File.GetAttributes(blob) & FileAttributes.ReadOnly) != 0, "the blob is a read-only file");
        True(content.AsSpan().SequenceEqual(ReadAll(Ok(w.Store.OpenRead(Alice, ready.Id), "open"))), "the content reads back");
        Ok(w.Store.VerifyArtifactHash(Alice, ready.Id), "verify");
        Code(LeafErrors.ArtifactState, w.Store.Finalize(Alice, ready.Id, false), "finalize twice");

        var same = w.Make(w.Q.Id, "copy.pdf", content);
        Eq(1, w.BlobFiles.Length, "the same content in another project shares one blob");
        True(same.Id != ready.Id, "but it is its own artifact");

        var v2 = Ok(w.Store.Stage(Alice, w.P.Id, Req("report.pdf", "application/pdf", PdfWith("report v2"), ready.LogicalId)), "next version");
        Eq(2, v2.Version, "version 2");
        Eq(ready.LogicalId, v2.LogicalId, "same logical artifact");
        var review = Ok(w.Store.Finalize(Alice, v2.Id, true), "finalize for review");
        Eq(ArtifactState.ReviewRequired, review.State, "review required");
        Eq(ArtifactState.Approved, Ok(w.Store.ApproveArtifact(Alice, v2.Id), "approve").State, "approved by a person");
        Code(LeafErrors.ArtifactState, w.Store.ApproveArtifact(Alice, ready.Id), "a ready artifact needs no approval");
        Eq("1,2", string.Join(",", Ok(w.Store.ListVersions(Alice, ready.LogicalId), "versions").Select(v => v.Version)), "two versions");
        Code(LeafErrors.RegistryNotFound, w.Store.Stage(Alice, w.Q.Id, Req("x.pdf", "application/pdf", Pdf, ready.LogicalId)), "P's logical artifact from project Q");
        Eq("staged,finalized", string.Join(",", w.Store.Events(ready.Id).Select(e => e.Kind)), "events");
    }

    // ------------------------------------------------------------------ A5

    private static void A5Idempotency()
    {
        using var w = new World();
        var first = Ok(w.Store.Stage(Alice, w.P.Id, Req("a.pdf", "application/pdf", PdfWith("1"), null, "job-42:step-1")), "first");
        var second = Ok(w.Store.Stage(Alice, w.P.Id, Req("a.pdf", "application/pdf", PdfWith("different bytes"), null, "job-42:step-1")), "again");
        Eq(first.Id, second.Id, "the same key gives the first artifact");
        Eq(1, w.StagingFiles.Length, "the second call wrote nothing");
        Ok(w.Store.Finalize(Alice, first.Id, false), "finalize");
        Eq(first.Id, Ok(w.Store.Stage(Alice, w.P.Id, Req("a.pdf", "application/pdf", Pdf, null, "job-42:step-1")), "after finalize").Id, "still the first");
        Eq(0, w.StagingFiles.Length, "nothing new staged");
        Eq(1, w.BlobFiles.Length, "one blob");
        Code(LeafErrors.IdempotencyConflict, w.Store.Stage(Alice, w.P.Id, Req("b.pdf", "application/pdf", Pdf, null, "job-42:step-1")), "the same key for another file");
        True(Ok(w.Store.Stage(Alice, w.Q.Id, Req("a.pdf", "application/pdf", Pdf, null, "job-42:step-1")), "another project").Id != first.Id, "keys are per project");
        Code(LeafErrors.FieldType, w.Store.Stage(Alice, w.P.Id, Req("a.pdf", "application/pdf", Pdf, null, "bad key with spaces")), "a bad key");
    }

    // ------------------------------------------------------------------ A6

    private static void A6Format()
    {
        using var w = new World();
        Code(LeafErrors.ArtifactFormat, w.Store.Stage(Alice, w.P.Id, Req("a.pdf", "application/pdf", "hello"u8.ToArray())), "not a PDF");
        Code(LeafErrors.ArtifactFormat, w.Store.Stage(Alice, w.P.Id, Req("a.png", "application/pdf", Pdf)), "a .png that says PDF");
        Code(LeafErrors.ArtifactFormat, w.Store.Stage(Alice, w.P.Id, Req("a.png", "image/png", Pdf)), "a PDF that says PNG");
        Code(LeafErrors.ArtifactFormat, w.Store.Stage(Alice, w.P.Id, Req("empty.pdf", "application/pdf", [])), "an empty PDF");
        Code(LeafErrors.ArtifactFormat, w.Store.Stage(Alice, w.P.Id, Req("a.pdf", "PDF", Pdf)), "a bad media type");
        Ok(w.Store.Stage(Alice, w.P.Id, Req("png.png", "image/png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2])), "a real PNG header");
        Ok(w.Store.Stage(Alice, w.P.Id, Req("notes.txt", "text/plain", "任何內容"u8.ToArray())), "other types: hash and size only");
        foreach (string bad in new[] { "", " a.pdf", "a/b.pdf", @"a\b.pdf", "CON.pdf", "lpt1", "x.", "a:b.pdf", "a?.pdf", new string('n', 201) })
            Code(LeafErrors.FileNameInvalid, w.Store.Stage(Alice, w.P.Id, Req(bad, "application/pdf", Pdf)), "file name " + bad.Length);
        w.Store.Limit = 1000;
        Code(LeafErrors.ArtifactTooLarge, w.Store.Stage(Alice, w.P.Id, Req("big.bin", "application/octet-stream", new byte[1001])), "over the limit");
        Ok(w.Store.Stage(Alice, w.P.Id, Req("fits.bin", "application/octet-stream", new byte[1000])), "at the limit");
        w.Store.Limit = ArtifactStore.MaxBytes;
        Eq(4L << 30, ArtifactStore.MaxBytes, "4 GiB");
        Eq(3, w.StagingFiles.Length, "refused staging files are removed (only the 3 accepted remain)");
    }

    // ------------------------------------------------------------------ A7

    private static void A7Access()
    {
        using var w = new World();
        byte[] content = PdfWith("secret content");
        var inQ = w.Make(w.Q.Id, "q.pdf", content);
        var inP = w.Make(w.P.Id, "p.pdf", content);
        Ok(w.Reg.Grant(Alice, w.P.Id, Agent, GrantAccess.Read, w.Clock.Now.AddDays(1)), "agent reads P");
        Ok(w.Store.OpenRead(Agent, inP.Id), "the agent reads P's artifact").Dispose();
        foreach (var (what, f) in new (string, Failure?)[]
                 {
                     ("get", w.Store.GetArtifact(Agent, inQ.Id).Failure), ("open", w.Store.OpenRead(Agent, inQ.Id).Failure),
                     ("verify", w.Store.VerifyArtifactHash(Agent, inQ.Id).Failure), ("lineage", w.Store.GetArtifactLineage(Agent, inQ.Id).Failure),
                     ("versions", w.Store.ListVersions(Agent, inQ.LogicalId).Failure), ("export", w.Store.ExportCopy(Agent, inQ.Id, w.Write.Id).Failure),
                     ("approve", w.Store.ApproveArtifact(Agent, inQ.Id).Failure), ("stale", w.Store.MarkStale(Agent, inQ.Id).Failure),
                 })
            True(f is not null && ReferenceEquals(f.Error, LeafErrors.RegistryNotFound), what + " Q's artifact (same blob as P's): " + (f?.ToString() ?? "OK"));
        Code(LeafErrors.RegistryAccessDenied, w.Store.Stage(Agent, w.P.Id, Req("a.pdf", "application/pdf", Pdf)), "a read grant cannot stage");
        Code(LeafErrors.RegistryNotFound, w.Store.Stage(Agent, w.Q.Id, Req("a.pdf", "application/pdf", Pdf)), "nor see Q");

        var worker = ActorContext.Create("worker-ocr", ActorType.ServiceWorker).Value;
        Ok(w.Reg.Grant(Alice, w.P.Id, worker, GrantAccess.Edit, w.Clock.Now.AddDays(1)), "worker edits P");
        var made = Ok(w.Store.Stage(worker, w.P.Id, Req("w.pdf", "application/pdf", PdfWith("by worker"))), "the worker stages");
        Eq(ArtifactState.ReviewRequired, Ok(w.Store.Finalize(worker, made.Id, true), "the worker finalizes").State, "for review");
        Code(LeafErrors.RegistryAccessDenied, w.Store.ApproveArtifact(worker, made.Id), "only a person approves");
        Ok(w.Store.ApproveArtifact(Alice, made.Id), "alice approves");
        Code(LeafErrors.RegistryAccessDenied, w.Store.Reconcile(worker), "a worker cannot run the store-wide repair");

        // Provenance across projects needs a reference (S6.2 Y6 A).
        File.WriteAllBytes(Path.Combine(w.Folder, "s.pdf"), Pdf);
        var src = Ok(w.Store.RegisterSource(Alice, w.P.Id, w.In.Id, "s.pdf", "application/pdf"), "a source in P");
        Code(LeafErrors.RegistryNotFound, w.Store.Stage(Alice, w.Q.Id, Req("x.pdf", "application/pdf", Pdf, null, null, new ProvenanceLink(Relation.CitedBy, src.Id, null))),
            "Q cannot cite P's source without a reference");
        Ok(w.Reg.GrantReference(Alice, w.Q.Id, w.P.Id, w.Clock.Now.AddDays(1)), "Q may read P");
        Ok(w.Store.Stage(Alice, w.Q.Id, Req("x.pdf", "application/pdf", Pdf, null, null, new ProvenanceLink(Relation.CitedBy, src.Id, null))), "with the reference it can");
        var reader = ActorContext.Create("agent-reader", ActorType.Agent).Value;
        Ok(w.Reg.Grant(Alice, w.P.Id, reader, GrantAccess.Edit, w.Clock.Now.AddDays(1)), "another agent edits P only");
        Code(LeafErrors.RegistryNotFound, w.Store.Stage(reader, w.P.Id, Req("x.pdf", "application/pdf", Pdf, null, null, new ProvenanceLink(Relation.CitedBy, null, inQ.Id))),
            "an input in a project the actor cannot see is not found");
    }

    // ------------------------------------------------------------------ A8

    /// <summary>The child: stage and finalize one artifact; stop at <paramref name="point"/> until killed.</summary>
    private static int Child(string point, string db, string data, string project)
    {
        var reg = ProjectRegistry.Open(db).Value;
        var store = ArtifactStore.Create(reg, data).Value;
        store.Fault = p =>
        {
            if (p != point) return;
            Console.WriteLine("AT " + p);
            Console.Out.Flush();
            Thread.Sleep(Timeout.Infinite);
        };
        LeafIds.TryParse<ProjectId>(project, out var id);
        var staged = store.Stage(Alice, id, Req("killed.pdf", "application/pdf", PdfWith("killed at " + point)));
        if (staged.Ok) store.Finalize(Alice, staged.Value.Id, false);
        Console.WriteLine("END without stopping");
        return 3;
    }

    private static void KillAt(World w, string point)
    {
        w.Reg.Dispose();
        string host = Environment.ProcessPath!;
        var start = new ProcessStartInfo(host) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        if (Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        foreach (string a in new[] { "--child", point, w.DbFile, w.Data, LeafIds.Format(w.P.Id) }) start.ArgumentList.Add(a);
        using var child = Process.Start(start)!;
        var line = child.StandardOutput.ReadLineAsync();
        True(line.Wait(TimeSpan.FromSeconds(60)), "the child reached a fault point in time (" + point + ")");
        Eq("AT " + point, line.Result, "the child stopped at " + point);
        child.Kill(entireProcessTree: true);
        True(child.WaitForExit(30_000), "the child is gone");
        True(child.ExitCode != 0, "killed, not finished");
        w.Open();
    }

    private static void A8Kill()
    {
        foreach (string point in new[] { "staged_file", "staged_record", "blob_published", "before_ready" })
        {
            using var w = new World();
            KillAt(w, point);
            var artifacts = w.Reg.Connection.Query("SELECT id, state, finalize_to FROM artifacts");
            var report = Ok(w.Store.Reconcile(Alice, true, TimeSpan.Zero), "repair after " + point);
            switch (point)
            {
                case "staged_file":
                    Eq(0, artifacts.Count, "killed before the record: no artifact");
                    Eq(1, report.StagingDeleted.Count, "the orphan staging file is removed");
                    Eq(0, w.StagingFiles.Length, "staging is empty");
                    Eq(0, w.BlobFiles.Length, "no blob");
                    break;
                case "staged_record":
                    Eq("staged", artifacts.Single()[1], "recorded as staged");
                    Eq(1, report.StillStaged.Count, "Finalize had not started: it stays staged");
                    Eq(1, w.StagingFiles.Length, "its staging file is kept");
                    LeafIds.TryParse<ArtifactId>(artifacts[0][0], out var resume);
                    Eq(ArtifactState.Ready, Ok(w.Store.Finalize(Alice, resume, false), "finalize after the repair").State, "it can still be finalized");
                    break;
                case "blob_published":
                case "before_ready":
                    Eq("staged", artifacts.Single()[1], point + ": still staged in the database");
                    Eq("ready", artifacts.Single()[2], "Finalize had recorded its target");
                    Eq(1, report.Completed.Count, "the repair finishes it");
                    LeafIds.TryParse<ArtifactId>(artifacts[0][0], out var done);
                    var a = Ok(w.Store.GetArtifact(Alice, done), "after");
                    Eq(ArtifactState.Ready, a.State, "ready");
                    Ok(w.Store.VerifyArtifactHash(Alice, done), "its blob is right");
                    Eq(0, w.StagingFiles.Length, "no staging file left");
                    var kinds = string.Join(",", w.Store.Events(done).Select(e => e.Kind));
                    Eq("staged,reconciled", kinds, point == "before_ready" ? "the killed transaction left no event (rolled back)" : "events");
                    break;
            }
            Eq(0, report.Failed.Count, "nothing failed");
            True(!Ok(w.Store.Reconcile(Alice, true, TimeSpan.Zero), "second repair").Changed, "a second repair changes nothing (" + point + ")");
        }
    }

    // ------------------------------------------------------------------ A9

    private static void A9Report()
    {
        using var w = new World();
        var good = w.Make(w.P.Id, "good.pdf", PdfWith("good"));
        var broken = w.Make(w.P.Id, "broken.pdf", PdfWith("broken"));
        var gone = w.Make(w.P.Id, "gone.pdf", PdfWith("gone"));
        string brokenBlob = w.BlobOf(broken.Sha256), goneBlob = w.BlobOf(gone.Sha256);
        File.SetAttributes(brokenBlob, FileAttributes.Normal);
        File.WriteAllBytes(brokenBlob, PdfWith("changed on disk"));
        File.SetAttributes(goneBlob, FileAttributes.Normal);
        File.Delete(goneBlob);
        byte[] lonely = PdfWith("nobody uses me");
        string orphan = w.BlobOf(Sha(lonely));
        Directory.CreateDirectory(Path.GetDirectoryName(orphan)!);
        File.WriteAllBytes(orphan, lonely);
        Directory.CreateDirectory(Path.Combine(w.Blobs, "zz"));
        File.WriteAllText(Path.Combine(w.Staging, "notes.txt"), "not Leaf's");
        string young = Path.Combine(w.Staging, Guid.NewGuid().ToString("N") + ".part");
        File.WriteAllBytes(young, [1, 2, 3]);
        var staged = Ok(w.Store.Stage(Alice, w.P.Id, Req("lost.pdf", "application/pdf", PdfWith("lost"))), "a staged artifact");
        foreach (string f in w.StagingFiles.Where(f => f != young && f.EndsWith(".part", StringComparison.Ordinal))) File.Delete(f);   // its staging file is lost

        Code(LeafErrors.HashMismatch, w.Store.VerifyArtifactHash(Alice, broken.Id), "verify finds the changed blob");
        Code(LeafErrors.BlobMissing, w.Store.VerifyArtifactHash(Alice, gone.Id), "verify finds the missing blob");
        Code(LeafErrors.BlobMissing, w.Store.OpenRead(Alice, gone.Id), "open finds it too");
        Ok(w.Reg.AddMember(Alice, w.P.Id, "bob", MemberRole.Owner), "bob owns P but not the workspace");
        Code(LeafErrors.RegistryAccessDenied, w.Store.Reconcile(Bob), "only the owner of every workspace repairs");

        var report = Ok(w.Store.Reconcile(Alice), "repair with the default age");
        Eq(staged.Id, report.Failed.Single(), "the staged artifact without content fails");
        Eq(LeafErrors.ArtifactInterrupted.Code, Ok(w.Store.GetArtifact(Alice, staged.Id), "lost").ErrorCode, "with ARTIFACT_INTERRUPTED");
        Eq(0, report.StagingDeleted.Count, "a young staging file is not removed (a Stage may be writing it)");
        True(File.Exists(young), "it is still there");
        Eq(Sha(lonely), report.OrphanBlobs.Single(), "the unused blob is listed");
        True(File.Exists(orphan), "and not removed");
        Eq(broken.Id, report.CorruptBlobs.Single(), "the changed blob is listed");
        Eq(gone.Id, report.MissingBlobs.Single(), "the missing blob is listed");
        True(report.UnknownFiles.Contains(@"staging\notes.txt") && report.UnknownFiles.Contains(@"blobs\sha256\zz"), "unknown files listed: " + string.Join(",", report.UnknownFiles));
        True(File.Exists(Path.Combine(w.Staging, "notes.txt")) && Directory.Exists(Path.Combine(w.Blobs, "zz")), "unknown files are left alone");
        Ok(w.Store.VerifyArtifactHash(Alice, good.Id), "the good one is fine");
        Eq(ArtifactState.Ready, Ok(w.Store.GetArtifact(Alice, broken.Id), "broken").State, "listed, not changed");

        var now = Ok(w.Store.Reconcile(Alice, true, TimeSpan.Zero), "repair with no minimum age");
        Eq(Path.GetFileName(young), now.StagingDeleted.Single(), "now the orphan staging file is removed");
        True(!Ok(w.Store.Reconcile(Alice, true, TimeSpan.Zero), "again").Changed, "a second repair changes nothing");
    }

    // ------------------------------------------------------------------ A10

    private static void A10Export()
    {
        using var w = new World();
        string doc = Path.Combine(w.Folder, "doc.pdf");
        File.WriteAllBytes(doc, PdfWith("original"));
        string docSha = ShaFile(doc);
        var src = Ok(w.Store.RegisterSource(Alice, w.P.Id, w.In.Id, "doc.pdf", "application/pdf"), "source");
        byte[] content = PdfWith("translated");
        var a = w.Make(w.P.Id, "doc.pdf", content, false, new ProvenanceLink(Relation.TranslatedFrom, src.Id, null));
        File.WriteAllText(Path.Combine(w.Out, "doc.pdf"), "the user's own file");
        var e1 = Ok(w.Store.ExportCopy(Alice, a.Id, w.Write.Id), "export");
        Eq("doc (2).pdf", e1.RelativePath, "an existing file is never replaced: (2)");
        Eq("the user's own file", File.ReadAllText(Path.Combine(w.Out, "doc.pdf")), "the user's file is untouched");
        True(content.AsSpan().SequenceEqual(File.ReadAllBytes(e1.FullPath)), "the export has the content");
        Eq(a.Sha256, ShaFile(e1.FullPath), "and its hash");
        Eq("doc (3).pdf", Ok(w.Store.ExportCopy(Alice, a.Id, w.Write.Id), "again").RelativePath, "(3)");
        Directory.CreateDirectory(Path.Combine(w.Out, "out"));
        Eq(@"out\renamed.pdf", Ok(w.Store.ExportCopy(Alice, a.Id, w.Write.Id, "out", "renamed.pdf"), "to a subfolder").RelativePath, "subfolder and name");
        Code(LeafErrors.SourceOutsideRoot, w.Store.ExportCopy(Alice, a.Id, w.Write.Id, "missing"), "a missing subfolder");
        Code(LeafErrors.SourceOutsideRoot, w.Store.ExportCopy(Alice, a.Id, w.Write.Id, @"..\escape"), "outside the folder");
        Code(LeafErrors.FileNameInvalid, w.Store.ExportCopy(Alice, a.Id, w.Write.Id, null, "a/b.pdf"), "a bad name");
        Code(LeafErrors.RegistryAccessDenied, w.Store.ExportCopy(Alice, a.Id, w.In.Id), "a read-only folder");
        Ok(w.Reg.AddMember(Alice, w.P.Id, "bob", MemberRole.Viewer), "bob viewer");
        Code(LeafErrors.RegistryAccessDenied, w.Store.ExportCopy(Bob, a.Id, w.Write.Id), "a viewer cannot write to the folder");
        var staged = Ok(w.Store.Stage(Alice, w.P.Id, Req("s.pdf", "application/pdf", Pdf)), "staged");
        Code(LeafErrors.ArtifactState, w.Store.ExportCopy(Alice, staged.Id, w.Write.Id), "a staged artifact is not exported");
        True(!Directory.EnumerateFiles(w.Out, ".leaf-*", SearchOption.AllDirectories).Any(), "no temporary export file is left");
        Eq(3, w.Store.Events(a.Id).Count(e => e.Kind == "exported"), "three exports recorded");
        True(w.Store.Events(a.Id).First(e => e.Kind == "exported").Detail.EndsWith("|doc (2).pdf", StringComparison.Ordinal), "where it went");
        Eq(docSha, ShaFile(doc), "the source file is unchanged");
        Ok(w.Store.VerifyArtifactHash(Alice, a.Id), "the blob is unchanged");
        var lineage = Ok(w.Store.GetArtifactLineage(Alice, a.Id), "lineage");
        Eq(src.Id, lineage.Single().Source!.Id, "the export can be traced to its source (ART-03)");
    }

    // ------------------------------------------------------------------ A11

    private static void A11Provenance()
    {
        using var w = new World();
        File.WriteAllBytes(Path.Combine(w.Folder, "s.pdf"), Pdf);
        var src = Ok(w.Store.RegisterSource(Alice, w.P.Id, w.In.Id, "s.pdf", "application/pdf"), "source");
        string locator = """{"page":3,"bbox":[10,20,300,400],"layer":"text"}""";
        var first = w.Make(w.P.Id, "a.pdf", PdfWith("a"), false, new ProvenanceLink(Relation.ExtractedFrom, src.Id, null, locator));
        var second = w.Make(w.P.Id, "b.pdf", PdfWith("b"), false, new ProvenanceLink(Relation.DerivedFrom, null, first.Id, """{"step":"ocr"}"""));
        var lineage = Ok(w.Store.GetArtifactLineage(Alice, second.Id), "lineage");
        Eq(2, lineage.Count, "two steps up");
        Eq(1, lineage[0].Depth, "first the input artifact");
        Eq(first.Id, lineage[0].Input!.Id, "a.pdf");
        Eq(2, lineage[1].Depth, "then its source");
        Eq(src.Id, lineage[1].Source!.Id, "s.pdf");
        Eq(locator, lineage[1].Link.LocatorJson, "the locator comes back as stored");
        Eq(Relation.ExtractedFrom, lineage[1].Link.Relation, "the relation");

        ProvenanceLink L(string? json) => new(Relation.CitedBy, src.Id, null, json);
        foreach (var (link, what) in new (ProvenanceLink, string)[]
                 {
                     (L("""{"api_token":"x"}"""), "a token field"), (L("""{"a":{"Password":1}}"""), "a nested password field"),
                     (L("""{"cookie_jar":[]}"""), "a cookie field"), (L("{\"pad\":\"" + new string('x', 4100) + "\"}"), "over 4 KiB"),
                     (L("not json"), "not JSON"), (L("[1,2]"), "not an object"),
                     (new ProvenanceLink(Relation.CitedBy, src.Id, first.Id), "both a source and an input"),
                     (new ProvenanceLink(Relation.CitedBy, null, null), "neither"), (new ProvenanceLink((Relation)99, src.Id, null), "an unknown relation"),
                 })
            Code(LeafErrors.ProvenanceInvalid, w.Store.Stage(Alice, w.P.Id, Req("x.pdf", "application/pdf", Pdf, null, null, link)), what);
        Code(LeafErrors.ListTooLong, w.Store.Stage(Alice, w.P.Id, Req("x.pdf", "application/pdf", Pdf, null, null,
            [.. Enumerable.Repeat(L(null), ArtifactStore.MaxLinks + 1)])), "too many links");
        Code(LeafErrors.RegistryNotFound, w.Store.Stage(Alice, w.P.Id, Req("x.pdf", "application/pdf", Pdf, null, null,
            new ProvenanceLink(Relation.CitedBy, LeafIds.New<SourceId>(), null))), "a source that does not exist");
        Eq(0, w.StagingFiles.Length, "refused requests leave no staging file");
    }

    // ------------------------------------------------------------------ A12

    private static void A12Source()
    {
        string dir = Path.Combine(_repo, "app", "Leaf.Artifacts");
        var files = Directory.EnumerateFiles(dir, "*.cs", SearchOption.TopDirectoryOnly).ToList();
        True(files.Count >= 4, "source files found: " + files.Count);
        string all = string.Concat(files.Select(File.ReadAllText));
        // The network words are joined at run time (Shell.Tests' shell-no-telemetry looks for them as text).
        string[] forbidden = ["Http" + "Client", "Web" + "Request", "Socket", "Tcp" + "Client", "HttpListener", "Process", "File.WriteAll",
            "File.AppendAll", "File.Copy", "File.Replace", "File.Create", "File.Open", "StreamWriter", "Directory.Delete", "Directory.Move",
            "FileMode.Create", "FileMode.OpenOrCreate", "FileMode.Append", "FileMode.Truncate", "FileAccess.ReadWrite", "DllImport",
            "LibraryImport", "Microsoft.Win32", "DuplexScanPDF"];
        var hits = forbidden.Where(word => Regex.IsMatch(all, @"\b" + Regex.Escape(word) + @"\b(?!New)")).ToList();
        Eq("", string.Join(", ", hits), "network, process, unsafe file writes or user data in Leaf.Artifacts");
        Eq(2, Regex.Matches(all, @"FileMode\.CreateNew, FileAccess\.Write").Count, "two new files are ever made: a staging file and an export's temporary file");
        Eq(2, Regex.Matches(all, @"File\.Move\(").Count, "two renames: publish and export, both overwrite: false");
        Eq(2, Regex.Matches(all, @"overwrite: false").Count, "never overwrite");
        Eq(1, Regex.Matches(all, @"File\.Delete\(").Count, "one delete, in RemoveOwn (Leaf's own staging and export temporary files only)");
        Eq(3, Regex.Matches(all, @"Directory\.CreateDirectory\(").Count, "blobs, staging and one blob prefix folder");
        Eq(1, Regex.Matches(all, @"File\.SetAttributes\(").Count, "only marking a blob read-only");
        foreach (Match m in Regex.Matches(all, @"new FileStream\(([^;]*)"))
            True(m.Value.Contains("FileMode.Open, FileAccess.Read") || m.Value.Contains("FileMode.CreateNew, FileAccess.Write"), "every FileStream reads, or writes a new file: " + m.Value[..Math.Min(80, m.Value.Length)]);
        // S6.71 (I3 A; the user agreed 2026-12-21 to change this from 1 to 0): the default folder comes from
        // ProjectRegistry.LocalAppData (the LOCALAPPDATA variable first), never a known-folder lookup here
        Eq(0, Regex.Matches(all, @"GetFolderPath\(").Count, "no known-folder lookup of its own");
        True(all.Contains("ProjectRegistry.LocalAppData()", StringComparison.Ordinal) && !Regex.IsMatch(all, @"SpecialFolder\.ApplicationData\b"), "LOCALAPPDATA only (through ProjectRegistry.LocalAppData, S6.71)");
        string csproj = File.ReadAllText(Path.Combine(dir, "Leaf.Artifacts.csproj"));
        True(!csproj.Contains("<PackageReference", StringComparison.Ordinal), "no package");
        Eq(2, Regex.Matches(csproj, "<ProjectReference").Count, "two project references (Leaf.Registry, Leaf.Contracts)");
        var refs = typeof(ArtifactStore).Assembly.GetReferencedAssemblies().Select(n => n.Name!).ToList();
        True(refs.All(n => n.StartsWith("System", StringComparison.Ordinal) || n is "Leaf.Contracts" or "Leaf.Registry"), "only framework assemblies and Leaf: " + string.Join(",", refs));
        True(!refs.Any(n => n.StartsWith("System.Net", StringComparison.Ordinal)), "no System.Net assembly");
    }
}
