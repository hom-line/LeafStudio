using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Leaf.Contracts;

namespace Leaf.Registry.Tests;

/// <summary>S6.2 R1-R12 (spec 4.3), S6.10 R13. Usage: Leaf.Registry.Tests [--repo &lt;repository root&gt;] [--evidence &lt;folder&gt;]
/// [--only &lt;prefix&gt;]. Prints "REGISTRY TESTS: n passed, m failed, t total"; exit 0 only when nothing failed.
/// Every database and folder is made in one new temporary folder, which is removed at the end. Error codes are always
/// compared as <see cref="LeafErrors"/> objects, never as text (Leaf.Contracts.Tests K3 looks for code text).</summary>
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
    private static int _files;

    private static readonly ActorContext Alice = User("alice"), Bob = User("bob"), Carol = User("carol"), Dave = User("dave"),
        Eve = User("eve");
    private static readonly ActorContext AgentA = ActorContext.Create("agent-a", ActorType.Agent).Value,
        Worker = ActorContext.Create("worker-ocr", ActorType.ServiceWorker).Value,
        Guest = ActorContext.Create("guest-1", ActorType.Guest).Value;

    private static int Main(string[] args)
    {
        _repo = Arg(args, "--repo") ?? FindRepo();
        string? evidence = Arg(args, "--evidence"), only = Arg(args, "--only");
        _temp = Path.Combine(Path.GetTempPath(), "LeafStudio-test-projects-registry-" + Guid.NewGuid().ToString("N")[..10]);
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
            Run("R1-migrations", R1Migrations);
            Run("R2-workspaces-and-projects", R2Projects);
            Run("R3-no-cycles", R3Cycles);
            Run("R4-same-workspace", R4Workspace);
            Run("R5-revision-conflict", R5Revision);
            Run("R6-roles", R6Roles);
            Run("R7-no-leaks", R7NoLeaks);
            Run("R8-grants-expire-and-revoke", R8Grants);
            Run("R9-cross-project-references", R9References);
            Run("R10-project-folders", R10Roots);
            Run("R11-archive", R11Archive);
            Run("R12-source-scan", R12Source);
            Run("R13-root-access", R13RootAccess);
            Run("R14-v9-note-refs-and-backup", R14NoteRefsAndBackup);
            Run("R15-v10-source-cancellations", R15SourceCancellations);
            Run("R16-archived-read-only", R16ArchivedReadOnly);
            Run("R17-v13-file-operations-remade", R17FileOperationsRemade);          // VW0a (W8 A)
        }
        finally
        {
            // The folder can be held for a moment after SQLite closes (WAL files, a virus scanner): try a few times.
            for (int i = 0; i < 10 && Directory.Exists(_temp); i++)
            {
                try { Directory.Delete(_temp, recursive: true); }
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
                ["schema"] = "leaf.registry-tests/1",
                ["results"] = new JsonArray([.. Results.Select(r => (JsonNode)new JsonObject
                    { ["name"] = r.Name, ["pass"] = r.Pass, ["detail"] = r.Detail, ["seconds"] = Math.Round(r.Seconds, 3) })]),
            };
            File.WriteAllText(Path.Combine(evidence, "registry_tests.json"), json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        Console.WriteLine($"REGISTRY TESTS: {pass} passed, {fail} failed, {Results.Count} total");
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

    private static string NewFile() => Path.Combine(_temp, "db" + ++_files, "leaf.sqlite");

    private static string NewDir(string name)
    {
        string dir = Path.Combine(_temp, name + "-" + ++_files);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static ProjectRegistry Open(string file, Clock? clock = null) => Ok(ProjectRegistry.Open(file, clock), "open " + file);

    private static Clock NewClock() => new(new DateTimeOffset(2026, 11, 30, 3, 0, 0, TimeSpan.Zero));

    private static string Sha(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));

    private static List<string> Tables(string file)
    {
        using var db = new Sqlite(file, create: false);
        return db.Query("SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name").Select(r => r[0]!).ToList();
    }

    /// <summary>A directory junction made with cmd's mklink /J (no administrator rights needed), inside the test folder.</summary>
    private static void Junction(string link, string target)
    {
        var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in new[] { "/c", "mklink", "/J", link, target }) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        p.WaitForExit(30_000);
        True(p.ExitCode == 0 && Directory.Exists(link), "mklink /J made " + Path.GetFileName(link));
        True((new DirectoryInfo(link).Attributes & FileAttributes.ReparsePoint) != 0, "the junction is a reparse point");
    }

    private static (ProjectRegistry R, WorkspaceInfo W, ProjectInfo A, ProjectInfo A1, ProjectInfo B, Clock C) World()
    {
        var clock = NewClock();
        var r = Open(NewFile(), clock);
        var w = Ok(r.CreateWorkspace(Alice, "工作區"), "workspace");
        var a = Ok(r.CreateProject(Alice, w.Id, null, "secret-A"), "A");
        var a1 = Ok(r.CreateProject(Alice, w.Id, a.Id, "secret-A1"), "A1");
        var b = Ok(r.CreateProject(Alice, w.Id, null, "B"), "B");
        return (r, w, a, a1, b, clock);
    }

    // ------------------------------------------------------------------ R1

    private static void R1Migrations()
    {
        string file = NewFile();
        using (var r = Open(file)) Eq(Schema.Latest, r.SchemaVersion, "a new file is brought to the latest version");
        // S6.3 (Z2 A, user 2026-11-30): version 2 adds the source and artifact tables, so the latest is 2, not 1.
        // S6.10 (X9 A, user 2026-12-01): version 8 adds file_operations, so the latest is 8.
        // S6.15 (K2 A, user 2026-12-02): version 9 lets note_refs hold links between notes, so the latest is 9.
        // S6.34 (H6, H7 A, user 2026-12-08): version 11 adds agent_actions and agent_projects, so the latest is 11.
        // VW0a (W8 A, the user 2026-12-28: 「Yes, change both」): version 13 adds file_assets and remakes file_operations, so the latest is 13.
        Eq(13, Schema.Latest, "VW0a has schema version 13");          // S6.83w (Q3 A, the user 2026-12-27): was 11; VW0a: was 12
        foreach (string t in new[] { "schema_migrations", "workspaces", "projects", "project_members", "project_grants", "cross_project_refs", "project_roots" })
            True(Tables(file).Contains(t), "table " + t);
        using (var r = Open(file)) Eq(Schema.Latest, r.SchemaVersion, "opened again");
        using (var db = new Sqlite(file, create: false))
        {
            Eq(Schema.Latest.ToString(System.Globalization.CultureInfo.InvariantCulture), db.Scalar("SELECT count(*) FROM schema_migrations"), "each version applied once");
            Eq("wal", db.Scalar("PRAGMA journal_mode"), "WAL");
        }

        // A database made by a newer version: refused, and the file is not changed.
        string newer = NewFile();
        Directory.CreateDirectory(Path.GetDirectoryName(newer)!);
        using (var db = new Sqlite(newer, create: true))
        {
            db.Script("CREATE TABLE schema_migrations (version INTEGER PRIMARY KEY, applied_at TEXT NOT NULL); CREATE TABLE future (x);");
            db.Execute("INSERT INTO schema_migrations VALUES (1, 'x'), (99, 'x')");
        }
        string before = Sha(newer);
        Code(LeafErrors.SchemaTooNew, ProjectRegistry.Open(newer), "newer database");
        Eq(before, Sha(newer), "the newer database is unchanged");
        True(!File.Exists(newer + "-wal"), "no WAL file made for it");

        // The version after the latest fails: it is rolled back whole, the earlier versions stay, and the next open
        // still works. (S6.2 used version 2 here; S6.3 made 2 a real version, so this is "latest + 1" now.)
        int next = Schema.Latest + 1;
        string latestText = Schema.Latest.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string failing = NewFile();
        var bad = new List<Migration>(Schema.All) { new(next, "CREATE TABLE half_done (x); THIS IS NOT SQL;") };
        Code(LeafErrors.DbError, ProjectRegistry.Open(failing, NewClock(), bad), "a failing next version");
        True(!Tables(failing).Contains("half_done"), "the failing version rolled back whole");
        using (var db = new Sqlite(failing, create: false)) Eq(latestText, db.Scalar("SELECT max(version) FROM schema_migrations"), "the earlier versions kept");
        using (var r = Open(failing)) Eq(Schema.Latest, r.SchemaVersion, "it still opens");
        var good = new List<Migration>(Schema.All) { new(next, "CREATE TABLE later (x);") };
        using (var r = Ok(ProjectRegistry.Open(failing, NewClock(), good), "a working next version")) Eq(next, r.SchemaVersion, "the next version applied");
        Code(LeafErrors.SchemaTooNew, ProjectRegistry.Open(failing), "now newer than this build");

        Code(LeafErrors.DbError, ProjectRegistry.Open("relative.sqlite"), "relative path");
        Code(LeafErrors.DbError, ProjectRegistry.Open(@"\\server\share\leaf.sqlite"), "network path");
        string def = ProjectRegistry.DefaultPath();
        True(def.EndsWith(Path.Combine("Leaf Studio", "projects", "catalog", "leaf.sqlite"), StringComparison.OrdinalIgnoreCase), "Y3 A path (S6.20 R5 A): " + def);
        True(def.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), StringComparison.OrdinalIgnoreCase), "under LOCALAPPDATA");
        True(!def.Contains("DuplexScanPDF", StringComparison.OrdinalIgnoreCase), "not the DuplexScanPDF folders");
        var closed = Open(NewFile());
        closed.Dispose();
        Code(LeafErrors.DbError, closed.CreateWorkspace(Alice, "x"), "a closed registry");
    }

    // ------------------------------------------------------------------ R2

    private static void R2Projects()
    {
        using var r = Open(NewFile());
        var w = Ok(r.CreateWorkspace(Alice, "我的工作區"), "workspace");
        Eq("alice", w.OwnerId, "owner");
        Eq(7, w.Id.Value.Version, "Guid v7");
        Code(LeafErrors.RegistryAccessDenied, r.CreateWorkspace(AgentA, "x"), "an agent cannot make a workspace");
        Code(LeafErrors.RegistryAccessDenied, r.CreateWorkspace(Guest, "x"), "a guest cannot make a workspace");
        Code(LeafErrors.ActorInvalid, r.CreateWorkspace(new ActorContext("Not Valid", ActorType.User), "x"), "a bad actor ID");
        foreach (string bad in new[] { "", "   ", " a", "a ", new string('x', ProjectRegistry.MaxName + 1), "a\nb", "a\0b", "a\tb" })
            Code(LeafErrors.NameInvalid, r.CreateProject(Alice, w.Id, null, bad), "bad name " + bad.Length);
        Ok(r.CreateProject(Alice, w.Id, null, new string('名', ProjectRegistry.MaxName)), "200 characters");
        var a = Ok(r.CreateProject(Alice, w.Id, null, "論文"), "top project");
        var a1 = Ok(r.CreateProject(Alice, w.Id, a.Id, "第一章"), "subproject");
        var a11 = Ok(r.CreateProject(Alice, w.Id, a1.Id, "圖表"), "sub-subproject");
        Eq(a1.Id, Ok(r.GetProject(Alice, a11.Id), "get").ParentId, "parent");
        Eq(0L, a11.Revision, "revision 0");
        Code(LeafErrors.RegistryNotFound, r.CreateProject(Alice, LeafIds.New<WorkspaceId>(), null, "x"), "no such workspace");
        Code(LeafErrors.RegistryNotFound, r.CreateProject(Alice, w.Id, LeafIds.New<ProjectId>(), "x"), "no such parent");
        Code(LeafErrors.RegistryNotFound, r.GetProject(Alice, LeafIds.New<ProjectId>()), "no such project");
        var tree = Ok(r.ListProjectTree(Alice, w.Id), "tree");
        Eq("名名|論文|第一章|圖表", string.Join("|", tree.Select(p => p.Name.Length > 4 ? p.Name[..2] : p.Name)), "parents before children, siblings by name");
        var over = Ok(r.GetProjectOverview(Alice, a.Id), "overview");
        Eq(1, over.VisibleSubprojects, "one direct subproject");
        Eq(0, over.Roots, "no folders");
        Eq(w, Ok(r.GetWorkspace(Alice, w.Id), "get workspace"), "workspace round trip");
    }

    // ------------------------------------------------------------------ R3

    private static void R3Cycles()
    {
        using var r = Open(NewFile());
        var w = Ok(r.CreateWorkspace(Alice, "w"), "workspace");
        var a = Ok(r.CreateProject(Alice, w.Id, null, "A"), "A");
        var b = Ok(r.CreateProject(Alice, w.Id, a.Id, "B"), "B");
        var c = Ok(r.CreateProject(Alice, w.Id, b.Id, "C"), "C");
        string before = string.Join(",", Ok(r.ListProjectTree(Alice, w.Id), "tree").Select(p => p.Name + "<" + p.ParentId + "@" + p.Revision));
        Code(LeafErrors.ProjectCycle, r.Move(Alice, a.Id, a.Id, 0), "A under A");
        Code(LeafErrors.ProjectCycle, r.Move(Alice, a.Id, b.Id, 0), "A under its child B");
        Code(LeafErrors.ProjectCycle, r.Move(Alice, a.Id, c.Id, 0), "A under its grandchild C");
        Code(LeafErrors.ProjectCycle, r.Move(Alice, b.Id, c.Id, 0), "B under its child C");
        Eq(before, string.Join(",", Ok(r.ListProjectTree(Alice, w.Id), "tree").Select(p => p.Name + "<" + p.ParentId + "@" + p.Revision)), "nothing changed");
        var moved = Ok(r.Move(Alice, c.Id, a.Id, 0), "C up to A");
        Eq(a.Id, moved.ParentId, "C is under A");
        Eq(1L, moved.Revision, "revision 1");
        var top = Ok(r.Move(Alice, c.Id, null, 1), "C to the top");
        Eq<ProjectId?>(null, top.ParentId, "C at the top");
        Ok(r.Move(Alice, a.Id, c.Id, 0), "A under C is fine now");
    }

    // ------------------------------------------------------------------ R4

    private static void R4Workspace()
    {
        using var r = Open(NewFile());
        var w1 = Ok(r.CreateWorkspace(Alice, "w1"), "w1");
        var w2 = Ok(r.CreateWorkspace(Alice, "w2"), "w2");
        var a = Ok(r.CreateProject(Alice, w1.Id, null, "A"), "A");
        var x = Ok(r.CreateProject(Alice, w2.Id, null, "X"), "X");
        Code(LeafErrors.WorkspaceMismatch, r.CreateProject(Alice, w1.Id, x.Id, "child"), "parent in another workspace");
        Code(LeafErrors.WorkspaceMismatch, r.Move(Alice, a.Id, x.Id, 0), "move into another workspace");
        Code(LeafErrors.WorkspaceMismatch, r.GrantReference(Alice, a.Id, x.Id, NewClock().Now.AddYears(10)), "reference to another workspace");
        Eq(1, Ok(r.ListProjectTree(Alice, w1.Id), "w1").Count, "w1 has only A");
        Eq(1, Ok(r.ListProjectTree(Alice, w2.Id), "w2").Count, "w2 has only X");
        // Same name in two workspaces: still two projects.
        var a2 = Ok(r.CreateProject(Alice, w2.Id, null, "A"), "A in w2");
        True(a2.Id != a.Id, "same name, different project");
    }

    // ------------------------------------------------------------------ R5

    private static void R5Revision()
    {
        string file = NewFile();
        using var one = Open(file);
        var w = Ok(one.CreateWorkspace(Alice, "w"), "workspace");
        var p = Ok(one.CreateProject(Alice, w.Id, null, "start"), "project");
        using var two = Open(file);
        Eq(0L, Ok(two.GetProject(Alice, p.Id), "seen by the second connection").Revision, "both read revision 0");
        Eq(1L, Ok(one.Rename(Alice, p.Id, "one", 0), "first writer").Revision, "first writer wins");
        Code(LeafErrors.RevisionConflict, two.Rename(Alice, p.Id, "two", 0), "second writer with the old revision");
        Eq("one", Ok(two.GetProject(Alice, p.Id), "after").Name, "the first name is kept");
        Code(LeafErrors.RevisionConflict, two.Archive(Alice, p.Id, 0), "archive with the old revision");
        Code(LeafErrors.RevisionConflict, two.Move(Alice, p.Id, null, 5), "move with a future revision");
        Eq("two", Ok(two.Rename(Alice, p.Id, "two", 1), "with the new revision").Name, "then it works");
        Eq(2L, Ok(one.GetProject(Alice, p.Id), "first sees it").Revision, "revision 2");
    }

    // ------------------------------------------------------------------ R6

    private static void R6Roles()
    {
        var (r, w, a, a1, b, _) = World();
        using (r)
        {
            Ok(r.AddMember(Alice, a.Id, "bob", MemberRole.Viewer), "bob viewer");
            Ok(r.AddMember(Alice, a.Id, "carol", MemberRole.Editor), "carol editor");
            Ok(r.AddMember(Alice, a.Id, "dave", MemberRole.Owner), "dave owner");
            Eq<Permission?>(Permission.Manage, Ok(r.PermissionOn(Alice, a1.Id), "alice"), "workspace owner manages everything");
            Eq<Permission?>(Permission.Read, Ok(r.PermissionOn(Bob, a1.Id), "bob"), "viewer, inherited by the subproject");
            Eq<Permission?>(Permission.Edit, Ok(r.PermissionOn(Carol, a1.Id), "carol"), "editor");
            Eq<Permission?>(Permission.Manage, Ok(r.PermissionOn(Dave, a1.Id), "dave"), "project owner");
            Eq<Permission?>(null, Ok(r.PermissionOn(Eve, a.Id), "eve"), "no access by default");
            Eq<Permission?>(null, Ok(r.PermissionOn(Bob, b.Id), "bob on B"), "a role on A says nothing about B");

            Ok(r.GetProject(Bob, a1.Id), "bob reads A1");
            Code(LeafErrors.RegistryAccessDenied, r.Rename(Bob, a.Id, "x", 0), "a viewer cannot rename");
            Code(LeafErrors.RegistryAccessDenied, r.CreateProject(Bob, w.Id, a.Id, "x"), "a viewer cannot add a subproject");
            var renamed = Ok(r.Rename(Carol, a1.Id, "A1 renamed", 0), "an editor renames");
            Ok(r.CreateProject(Carol, w.Id, a.Id, "by carol"), "an editor adds a subproject");
            Code(LeafErrors.RegistryAccessDenied, r.AddMember(Carol, a.Id, "eve", MemberRole.Viewer), "an editor cannot add members");
            Code(LeafErrors.RegistryAccessDenied, r.Archive(Carol, a1.Id, renamed.Revision), "an editor cannot archive");
            Code(LeafErrors.RegistryAccessDenied, r.Move(Carol, a1.Id, a.Id, renamed.Revision), "an editor cannot move");
            Code(LeafErrors.RegistryAccessDenied, r.Grant(Carol, a.Id, AgentA, GrantAccess.Read, NewClock().Now.AddDays(1)), "an editor cannot grant");
            Ok(r.AddMember(Dave, a1.Id, "eve", MemberRole.Viewer), "a project owner adds a member");
            Code(LeafErrors.RegistryAccessDenied, r.Move(Dave, a1.Id, null, renamed.Revision), "only the workspace owner moves to the top");
            Code(LeafErrors.RegistryAccessDenied, r.CreateProject(Dave, w.Id, null, "x"), "only the workspace owner adds top projects");
            Code(LeafErrors.RegistryNotFound, r.CreateProject(User("zed"), w.Id, null, "x"), "a stranger does not even see the workspace");
            Code(LeafErrors.RegistryNotFound, r.GetProject(Eve, a.Id), "eve is a member of A1 only, not A");
            Ok(r.GetProject(Eve, a1.Id), "eve reads A1");
            Eq<ProjectId?>(null, Ok(r.GetProject(Eve, a1.Id), "eve").ParentId, "eve is not told A1 has a parent");
            Eq(3, Ok(r.ListMembers(Dave, a.Id), "members").Count, "three members of A");
            Code(LeafErrors.RegistryAccessDenied, r.ListMembers(Bob, a.Id), "a viewer cannot list members");

            // Agents are never members: a member record with an agent's ID gives the agent nothing.
            Ok(r.AddMember(Alice, a.Id, "agent-a", MemberRole.Owner), "member record named like the agent");
            Eq<Permission?>(null, Ok(r.PermissionOn(AgentA, a.Id), "agent"), "an agent gets nothing from member records");
            True(Ok(r.RemoveMember(Alice, a.Id, "bob"), "remove bob"), "bob removed");
            Code(LeafErrors.RegistryNotFound, r.GetProject(Bob, a1.Id), "bob no longer sees A1");
            Code(LeafErrors.ActorInvalid, r.AddMember(Alice, a.Id, "Bad Name", MemberRole.Viewer), "bad member ID");
        }
    }

    // ------------------------------------------------------------------ R7

    private static void R7NoLeaks()
    {
        var (r, w, a, a1, b, clock) = World();
        using (r)
        {
            Code(LeafErrors.RegistryNotFound, r.ListProjectTree(AgentA, w.Id), "no grant: the workspace is not found");
            Code(LeafErrors.RegistryNotFound, r.GetWorkspace(AgentA, w.Id), "no grant: get workspace");
            Ok(r.Grant(Alice, b.Id, AgentA, GrantAccess.Edit, clock.Now.AddDays(1)), "grant on B");
            Ok(r.AddMember(Alice, b.Id, "dave", MemberRole.Owner), "dave owns B, cannot see A");
            var tree = Ok(r.ListProjectTree(AgentA, w.Id, includeArchived: true), "agent's tree");
            Eq("B", string.Join(",", tree.Select(p => p.Name)), "only B");
            Ok(r.GetWorkspace(AgentA, w.Id), "the workspace is visible now");
            var day = clock.Now.AddDays(1);
            var checks = new List<(string, Failure?)>
            {
                ("get", r.GetProject(AgentA, a.Id).Failure),
                ("rename", r.Rename(AgentA, a.Id, "x", 0).Failure),
                ("move", r.Move(AgentA, a.Id, b.Id, 0).Failure),
                ("move under", r.Move(Dave, b.Id, a.Id, 0).Failure),
                ("archive", r.Archive(AgentA, a.Id, 0).Failure),
                ("overview", r.GetProjectOverview(AgentA, a.Id).Failure),
                ("subproject", r.CreateProject(AgentA, w.Id, a.Id, "x").Failure),
                ("roots", r.ListRoots(AgentA, a.Id).Failure),
                ("register root", r.RegisterRoot(AgentA, a.Id, _temp, RootAccess.Read).Failure),
                ("add member", r.AddMember(AgentA, a.Id, "x", MemberRole.Viewer).Failure),
                ("members", r.ListMembers(AgentA, a.Id).Failure),
                ("grant", r.Grant(AgentA, a.Id, Worker, GrantAccess.Read, day).Failure),
                ("grants", r.ListGrants(AgentA, a.Id).Failure),
                ("across", r.CanReadAcross(AgentA, a.Id, b.Id).Failure),
                ("reference", r.GrantReference(AgentA, a.Id, b.Id, day).Failure),
                ("reference to", r.GrantReference(AgentA, b.Id, a.Id, day).Failure),
                ("subproject get", r.GetProject(AgentA, a1.Id).Failure),
            };
            foreach (var (what, f) in checks)
            {
                True(f is not null && ReferenceEquals(f.Error, LeafErrors.RegistryNotFound), what + ": " + (f?.ToString() ?? "OK"));
                True(!f!.Detail.Contains("secret", StringComparison.Ordinal) && !f.Detail.Contains(a.Id.ToString(), StringComparison.Ordinal), what + ": the detail tells nothing");
            }
            Eq<Permission?>(null, Ok(r.PermissionOn(AgentA, a.Id), "permission"), "no permission on A");
            Eq(0, Ok(r.GetProjectOverview(Alice, b.Id), "B overview").VisibleSubprojects, "B has no subprojects");

            // A grant on a subproject only: the parent is not shown, not even as a parent ID.
            Ok(r.Grant(Alice, a1.Id, Worker, GrantAccess.Read, clock.Now.AddDays(1)), "worker on A1");
            var wt = Ok(r.ListProjectTree(Worker, w.Id), "worker's tree");
            Eq("secret-A1", string.Join(",", wt.Select(p => p.Name)), "only A1");
            Eq<ProjectId?>(null, wt[0].ParentId, "A1 shown at the top");
            Eq<ProjectId?>(null, Ok(r.GetProjectOverview(Worker, a1.Id), "worker overview").Project.ParentId, "overview hides the parent");
            Code(LeafErrors.RegistryNotFound, r.GetProject(Worker, a.Id), "worker cannot see A");

            // Counts only of what the actor sees.
            Ok(r.CreateProject(Alice, w.Id, b.Id, "hidden child"), "a child of B");
            var b1 = Ok(r.ListProjectTree(Alice, w.Id), "tree").Single(p => p.Name == "hidden child");
            Ok(r.Grant(Alice, b.Id, Guest, GrantAccess.Read, clock.Now.AddDays(1)), "guest on B");
            Eq(1, Ok(r.GetProjectOverview(Guest, b.Id), "guest overview").VisibleSubprojects, "the guest sees B's child (grants cover subprojects)");
            Ok(r.Archive(Alice, b1.Id, b1.Revision), "archive it");
            Eq(0, Ok(r.GetProjectOverview(Guest, b.Id), "guest overview").VisibleSubprojects, "archived children are not counted");
        }
    }

    // ------------------------------------------------------------------ R8

    private static void R8Grants()
    {
        var (r, w, a, a1, _, clock) = World();
        using (r)
        {
            var g = Ok(r.Grant(Alice, a.Id, AgentA, GrantAccess.Read, clock.Now.AddHours(1)), "one hour");
            Ok(r.GetProject(AgentA, a1.Id), "the grant covers subprojects");
            Code(LeafErrors.RegistryAccessDenied, r.Rename(AgentA, a.Id, "x", 0), "read grant cannot rename");
            clock.Now = clock.Now.AddHours(1);
            Code(LeafErrors.RegistryNotFound, r.GetProject(AgentA, a.Id), "expired at the expiry time");
            clock.Now = clock.Now.AddMinutes(-1);
            Ok(r.GetProject(AgentA, a.Id), "a minute before, still valid");
            Ok(r.Revoke(Alice, g.Id), "revoke");
            Code(LeafErrors.RegistryNotFound, r.GetProject(AgentA, a.Id), "revoked: gone at once");
            True(Ok(r.ListGrants(Alice, a.Id), "grants").Single().Revoked, "the grant is kept, marked revoked");
            Ok(r.Revoke(Alice, g.Id), "revoking twice is fine");

            Code(LeafErrors.GrantExpired, r.Grant(Alice, a.Id, AgentA, GrantAccess.Read, clock.Now), "expiry now");
            Code(LeafErrors.GrantExpired, r.Grant(Alice, a.Id, AgentA, GrantAccess.Read, clock.Now.AddSeconds(-1)), "expiry in the past");
            Code(LeafErrors.ActorInvalid, r.Grant(Alice, a.Id, Bob, GrantAccess.Read, clock.Now.AddDays(1)), "people are members, not grants");
            Code(LeafErrors.ActorInvalid, r.Grant(Alice, a.Id, Guest, GrantAccess.Edit, clock.Now.AddDays(1)), "a guest only reads");
            Ok(r.Grant(Alice, a.Id, Guest, GrantAccess.Read, clock.Now.AddDays(1)), "guest read");
            Ok(r.GetProject(Guest, a1.Id), "the guest reads");
            Code(LeafErrors.RegistryAccessDenied, r.Rename(Guest, a1.Id, "x", 0), "the guest cannot rename");

            var edit = Ok(r.Grant(Alice, a.Id, Worker, GrantAccess.Edit, clock.Now.AddDays(1)), "worker edit");
            Ok(r.Rename(Worker, a1.Id, "by worker", 0), "edit grant renames");
            Ok(r.CreateProject(Worker, w.Id, a.Id, "worker child"), "edit grant adds a subproject");
            Code(LeafErrors.RegistryAccessDenied, r.AddMember(Worker, a.Id, "x", MemberRole.Viewer), "a grant never manages");
            Code(LeafErrors.RegistryAccessDenied, r.Archive(Worker, a.Id, 0), "a grant never archives");
            Code(LeafErrors.RegistryAccessDenied, r.Revoke(Worker, edit.Id), "a grant cannot revoke itself");
            Code(LeafErrors.RegistryNotFound, r.Revoke(Eve, edit.Id), "a stranger: not found");
            Code(LeafErrors.RegistryNotFound, r.Revoke(Alice, LeafIds.New<GrantId>()), "no such grant");
            // The same agent ID as a different type gets nothing.
            var sameIdWorker = ActorContext.Create("agent-a", ActorType.ServiceWorker).Value;
            Ok(r.Grant(Alice, a.Id, AgentA, GrantAccess.Read, clock.Now.AddDays(1)), "agent again");
            Code(LeafErrors.RegistryNotFound, r.GetProject(sameIdWorker, a.Id), "type is part of who it is");
        }
    }

    // ------------------------------------------------------------------ R9

    private static void R9References()
    {
        var (r, _, a, _, b, clock) = World();
        using (r)
        {
            True(!Ok(r.CanReadAcross(Alice, a.Id, b.Id), "none yet"), "no reference: cannot read");
            var reference = Ok(r.GrantReference(Alice, a.Id, b.Id, clock.Now.AddDays(1)), "A may read B");
            True(Ok(r.CanReadAcross(Alice, a.Id, b.Id), "A to B"), "A reads B");
            True(!Ok(r.CanReadAcross(Alice, b.Id, a.Id), "B to A"), "not the other way");
            clock.Now = clock.Now.AddDays(1);
            True(!Ok(r.CanReadAcross(Alice, a.Id, b.Id), "expired"), "expired");
            clock.Now = clock.Now.AddDays(-1);
            Ok(r.RevokeReference(Alice, reference.Id), "revoke");
            True(!Ok(r.CanReadAcross(Alice, a.Id, b.Id), "revoked"), "revoked");
            Code(LeafErrors.GrantExpired, r.GrantReference(Alice, a.Id, b.Id, clock.Now.AddSeconds(-5)), "expiry in the past");
            Code(LeafErrors.ContextInvalid, r.GrantReference(Alice, a.Id, a.Id, clock.Now.AddDays(1)), "to itself");
            Ok(r.AddMember(Alice, b.Id, "carol", MemberRole.Editor), "carol edits B");
            Ok(r.AddMember(Alice, a.Id, "carol", MemberRole.Viewer), "carol reads A");
            Code(LeafErrors.RegistryAccessDenied, r.GrantReference(Carol, a.Id, b.Id, clock.Now.AddDays(1)), "sharing B needs Manage on B");
            Ok(r.AddMember(Alice, b.Id, "dave", MemberRole.Owner), "dave owns B");
            Code(LeafErrors.RegistryNotFound, r.GrantReference(Dave, a.Id, b.Id, clock.Now.AddDays(1)), "dave cannot see A");
            var second = Ok(r.GrantReference(Alice, a.Id, b.Id, clock.Now.AddDays(2)), "again");
            Code(LeafErrors.RegistryNotFound, r.RevokeReference(Carol, second.Id), "an editor cannot revoke");
            Ok(r.RevokeReference(Dave, second.Id), "the owner of B can revoke");
            Code(LeafErrors.RegistryNotFound, r.CanReadAcross(AgentA, a.Id, b.Id), "an agent that cannot see A");
            Code(LeafErrors.RegistryNotFound, r.RevokeReference(Alice, LeafIds.New<ReferenceId>()), "no such reference");
        }
    }

    // ------------------------------------------------------------------ R10

    private static void R10Roots()
    {
        var (r, _, a, _, b, _) = World();
        using (r)
        {
            string folder = NewDir("folder");
            File.WriteAllText(Path.Combine(folder, "keep.txt"), "user file");
            string[] before = Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories);
            var root = Ok(r.RegisterRoot(Alice, a.Id, folder + Path.DirectorySeparatorChar, RootAccess.Read), "register");
            Eq(folder, root.Path, "the stored path is normalized (no trailing separator)");
            Eq(root.Id, Ok(r.RegisterRoot(Alice, a.Id, folder.ToUpperInvariant(), RootAccess.Read), "again").Id, "the same folder gives the first record");
            Eq(1, Ok(r.ListRoots(Alice, a.Id), "roots").Count, "one folder");
            Eq(root, Ok(r.ResolveRoot(Alice, root.Id), "resolve"), "resolves");
            Eq(string.Join("|", before), string.Join("|", Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories)), "nothing made in the folder");
            Eq("user file", File.ReadAllText(Path.Combine(folder, "keep.txt")), "the user's file is untouched");
            Ok(r.RegisterRoot(Alice, b.Id, folder, RootAccess.ReadWrite), "the same folder in another project is its own record");

            string file = Path.Combine(folder, "keep.txt");
            foreach (var (path, what) in new (string, string)[]
                     {
                         ("", "empty"), ("relative\\folder", "relative"), ("C:folder", "drive-relative"), (@"\\server\share", "network"),
                         (@"\\?\" + folder, "device path"), ("//server/share", "forward-slash network"), (Path.Combine(folder, "missing"), "missing"),
                         (file, "a file"), (folder + ":stream", "stream"), (folder + "\0x", "control character"), (new string('a', 1100), "too long"),
                     })
                Code(LeafErrors.RootInvalid, r.RegisterRoot(Alice, a.Id, path, RootAccess.Read), what);

            string target = NewDir("target");
            Directory.CreateDirectory(Path.Combine(target, "inside"));
            string link = Path.Combine(_temp, "junction-" + ++_files);
            Junction(link, target);
            Code(LeafErrors.RootReparsePoint, r.RegisterRoot(Alice, a.Id, link, RootAccess.Read), "a junction");
            Code(LeafErrors.RootReparsePoint, r.RegisterRoot(Alice, a.Id, Path.Combine(link, "inside"), RootAccess.Read), "a folder under a junction");

            // Checked again on use: replaced by a junction, or deleted, after it was registered.
            string later = NewDir("later");
            var laterRoot = Ok(r.RegisterRoot(Alice, a.Id, later, RootAccess.Read), "register later");
            Directory.Delete(later);
            Code(LeafErrors.RootInvalid, r.ResolveRoot(Alice, laterRoot.Id), "deleted after registering");
            Junction(later, target);
            Code(LeafErrors.RootReparsePoint, r.ResolveRoot(Alice, laterRoot.Id), "replaced by a junction");
            Directory.Delete(later);
            True(Directory.Exists(Path.Combine(target, "inside")), "removing the junction left its target");

            Ok(r.AddMember(Alice, a.Id, "bob", MemberRole.Viewer), "bob viewer");
            Code(LeafErrors.RegistryAccessDenied, r.RegisterRoot(Bob, a.Id, folder, RootAccess.Read), "a viewer cannot register a folder");
            Ok(r.ResolveRoot(Bob, root.Id), "a viewer resolves");
            Code(LeafErrors.RegistryNotFound, r.ResolveRoot(Eve, root.Id), "a stranger: not found");
            Code(LeafErrors.RegistryNotFound, r.ResolveRoot(Alice, LeafIds.New<RootId>()), "no such folder");
        }
    }

    // ------------------------------------------------------------------ R11

    private static void R11Archive()
    {
        var (r, w, a, a1, b, clock) = World();
        using (r)
        {
            string folder = NewDir("archive");
            Ok(r.RegisterRoot(Alice, a.Id, folder, RootAccess.Read), "folder");
            Ok(r.GrantReference(Alice, b.Id, a.Id, clock.Now.AddDays(1)), "B reads A");
            Ok(r.Grant(Alice, a.Id, AgentA, GrantAccess.Read, clock.Now.AddDays(1)), "agent on A");
            var archived = Ok(r.Archive(Alice, a.Id, 0), "archive A");
            True(archived.Archived, "archived");
            Eq(1L, archived.Revision, "revision 1");
            Eq("B", string.Join(",", Ok(r.ListProjectTree(Alice, w.Id), "tree").Select(p => p.Name)), "A and A1 hidden");
            var all = Ok(r.ListProjectTree(Alice, w.Id, includeArchived: true), "tree with archived");
            Eq("B,secret-A,secret-A1", string.Join(",", all.Select(p => p.Name)), "shown when asked");
            True(all.Single(p => p.Id == a.Id).Archived && !all.Single(p => p.Id == a1.Id).Archived, "only A is marked archived");
            Eq(a.Id, all.Single(p => p.Id == a1.Id).ParentId, "A1 is still under A");
            Eq(1, Ok(r.ListRoots(Alice, a.Id), "roots").Count, "the folder record stays");
            True(Ok(r.CanReadAcross(Alice, b.Id, a.Id), "reference"), "the reference stays");
            Ok(r.GetProject(AgentA, a1.Id), "the grant stays");
            Eq(1, Ok(r.GetProjectOverview(Alice, a.Id), "overview").VisibleSubprojects, "A1 itself is not archived: still counted under A");
            var back = Ok(r.Unarchive(Alice, a.Id, 1), "unarchive");
            True(!back.Archived, "back");
            Eq(2L, back.Revision, "revision 2");
            Eq(3, Ok(r.ListProjectTree(Alice, w.Id), "tree").Count, "all three again");
            True(Directory.Exists(folder), "the folder was never touched");
        }
    }

    /// <summary>R17 (VW0a, W8 A): version 13 makes file_operations again with newfile, delete, delete_forever and restore. A
    /// catalog at version 12 is backed up first; every row comes over with the same content in the same order; the two guards
    /// are back; file_assets and file_asset_events are there, their events append only. A 13 that fails leaves version 12 whole.</summary>
    private static void R17FileOperationsRemade()
    {
        string file = Path.Combine(Path.GetDirectoryName(NewFile())!, "v12", "leaf.sqlite");
        string folder = NewDir("r17-root");
        const string rows = "SELECT id, project_id, actor_id, actor_type, action, root_id, path, target_root_id, target_path, sha256, detail, result, created_at FROM file_operations ORDER BY rowid";
        static string[] Rows(Sqlite db, string sql) => db.Query(sql).Select(row => string.Join("|", row.Select(x => x ?? "(null)"))).ToArray();
        ProjectId project;
        RootId root;
        using (var old = Ok(ProjectRegistry.Open(file, NewClock(), Schema.All.Where(m => m.Version <= 12).ToArray()), "open v12"))
        {
            Eq(12, old.SchemaVersion, "fixture version");
            var workspace = Ok(old.CreateWorkspace(Alice, "w"), "workspace");
            project = Ok(old.CreateProject(Alice, workspace.Id, null, "p"), "project").Id;
            root = Ok(old.RegisterRoot(Alice, project, folder, RootAccess.Read), "root").Id;
            Ok(old.SetRootAccess(Alice, root, RootAccess.ReadWrite), "writable");          // one row, root_access
            Ok(old.Writing(() =>
            {
                old.RecordFileOperation(Alice, project, "mkdir", root, "a", null, null, null, "explorer", "ok");
                old.RecordFileOperation(Alice, project, "move", root, "a", root, "b", null, "explorer", "ok");
                old.RecordFileOperation(Alice, project, "copy", root, "c.txt", null, null, new string('a', 64), "explorer:from_outside", "ok");
                return Result<int>.Success(0);
            }), "rows");
            Code(LeafErrors.DbError, old.Writing(() =>
            {
                old.RecordFileOperation(Alice, project, "delete", root, "c.txt", null, null, null, "explorer", "ok");
                return Result<int>.Success(0);
            }), "version 12 refuses a delete row");
        }
        string[] before;
        using (var db = new Sqlite(file, create: false)) before = Rows(db, rows);
        Eq(4, before.Length, "four rows before");

        // a 13 that fails half way: rolled back whole, version 12 and its rows as they were
        string copy = Path.Combine(NewDir("r17-copy"), "leaf.sqlite");
        File.Copy(file, copy);
        var broken = Schema.All.Where(m => m.Version <= 12).Append(new Migration(13, Schema.V13.Sql + "\nTHIS IS NOT SQL;")).ToArray();
        Code(LeafErrors.DbError, ProjectRegistry.Open(copy, NewClock(), broken), "a failing 13");
        using (var db = new Sqlite(copy, create: false))
        {
            Eq("12", db.Scalar("SELECT max(version) FROM schema_migrations"), "still version 12");
            Eq(string.Join("\n", before), string.Join("\n", Rows(db, rows)), "the rows as they were");
            Eq("2", db.Scalar("SELECT count(*) FROM sqlite_master WHERE type = 'trigger' AND tbl_name = 'file_operations'"), "the guards as they were");
            Eq("0", db.Scalar("SELECT count(*) FROM sqlite_master WHERE name IN ('file_assets', 'file_operations_v13')"), "nothing half made");
        }

        using (var upgraded = Open(file))
        {
            Eq(13, upgraded.SchemaVersion, "upgraded");
            string backup = Directory.GetFiles(Path.Combine(Path.GetDirectoryName(file)!, "backup"), "leaf-v12-*.sqlite").Single();
            Eq(backup, upgraded.LastBackupPath, "backed up first");
            using (var snapshot = new Sqlite(backup, create: false)) Eq(12, Schema.CurrentVersion(snapshot), "the backup is version 12");
            Ok(upgraded.Writing(() =>
            {
                foreach (string action in new[] { "newfile", "delete", "delete_forever", "restore" })
                    upgraded.RecordFileOperation(Alice, project, action, root, "d.txt", null, null, null, "explorer", "ok");
                return Result<int>.Success(0);
            }), "the new actions are kept");
            Eq("copy,move,mkdir,root_access", string.Join(",", Ok(upgraded.ListFileOperations(Alice, project), "list").Select(o => o.Action).Skip(4)), "the old rows, newest first, after the new ones");
        }
        using (var db = new Sqlite(file, create: false))
        {
            Eq(string.Join("\n", before), string.Join("\n", Rows(db, rows).Take(4)), "every old row, the same content, the same order");
            foreach (string sql in new[] { "UPDATE file_operations SET result = 'x'", "DELETE FROM file_operations" })
                True(Throws(() => db.Execute(sql)), "guarded: " + sql);
            Eq("8", db.Scalar("SELECT count(*) FROM file_operations"), "all eight rows kept");
            foreach (string t in new[] { "file_assets", "file_asset_events" })
                Eq("1", db.Scalar("SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = ?", t), "table " + t);
            Eq("0", db.Scalar("SELECT count(*) FROM sqlite_master WHERE name = 'file_operations_v13'"), "no table left over");
            string asset = Guid.NewGuid().ToString("D");
            db.Execute("INSERT INTO file_assets (id, project_id, root_id, rel_path, full_path, is_folder, byte_length, modified_at, state, created_at, updated_at) " +
                "VALUES (?, ?, ?, 'x.txt', NULL, 0, 1, 'now', 'ok', 'now', 'now')", asset, LeafIds.Format(project), LeafIds.Format(root));
            True(Throws(() => db.Execute("INSERT INTO file_assets (id, project_id, root_id, rel_path, full_path, is_folder, byte_length, modified_at, state, created_at, updated_at) " +
                "VALUES (?, ?, NULL, NULL, NULL, 0, 1, 'now', 'ok', 'now', 'now')", Guid.NewGuid().ToString("D"), LeafIds.Format(project))), "a file is in a project folder or has a full path");
            db.Execute("INSERT INTO file_asset_events (id, asset_id, at, kind, from_path, to_path, by) VALUES (?, ?, 'now', 'found', NULL, 'x.txt', 'scan')", Guid.NewGuid().ToString("D"), asset);
            foreach (string sql in new[] { "UPDATE file_asset_events SET kind = 'moved'", "DELETE FROM file_asset_events" })
                True(Throws(() => db.Execute(sql)), "events guarded: " + sql);
        }
    }

    private static bool Throws(Action a)
    {
        try { a(); return false; }
        catch (SqliteError) { return true; }
    }

    /// <summary>R16 (S6.25 C3 A): in an archived project and the ones below it only reading, looking at who has access and
    /// unarchiving work; a reference can still be taken back from the end that is not archived.</summary>
    private static void R16ArchivedReadOnly()
    {
        var (r, w, a, a1, b, clock) = World();
        using (r)
        {
            var day = clock.Now.AddDays(1);
            var root = Ok(r.RegisterRoot(Alice, a1.Id, NewDir("archived"), RootAccess.Read), "folder");
            var grant = Ok(r.Grant(Alice, a1.Id, AgentA, GrantAccess.Edit, day), "agent");
            Ok(r.AddMember(Alice, a1.Id, "bob", MemberRole.Viewer), "bob");
            var both = Ok(r.GrantReference(Alice, a.Id, a1.Id, day), "both ends in A");
            var one = Ok(r.GrantReference(Alice, b.Id, a1.Id, day), "B reads A1");
            Ok(r.Archive(Alice, a.Id, 0), "archive A");
            foreach (var (what, failure) in new (string, Failure?)[]
                     {
                         ("rename", r.Rename(Alice, a1.Id, "x", 0).Failure), ("agent", r.Rename(AgentA, a1.Id, "x", 0).Failure),
                         ("move", r.Move(Alice, a1.Id, null, 0).Failure), ("move in", r.Move(Alice, b.Id, a1.Id, 0).Failure),
                         ("sub", r.CreateProject(Alice, w.Id, a1.Id, "x").Failure), ("folder", r.RegisterRoot(Alice, a1.Id, NewDir("x"), RootAccess.Read).Failure),
                         ("access", r.SetRootAccess(Alice, root.Id, RootAccess.ReadWrite).Failure), ("member", r.AddMember(Alice, a1.Id, "carol", MemberRole.Viewer).Failure),
                         ("remove", r.RemoveMember(Alice, a1.Id, "bob").Failure), ("grant", r.Grant(Alice, a1.Id, AgentA, GrantAccess.Read, day).Failure),
                         ("revoke", r.Revoke(Alice, grant.Id).Failure), ("reference", r.GrantReference(Alice, b.Id, a1.Id, day).Failure),
                         ("take back", r.RevokeReference(Alice, both.Id).Failure), ("itself", r.Rename(Alice, a.Id, "x", 1).Failure),
                     })
                Eq(LeafErrors.ProjectArchived, failure?.Error, what);
            Eq(LeafErrors.RegistryAccessDenied, r.Rename(Bob, a1.Id, "x", 0).Failure?.Error, "a viewer could not do it anyway");
            Eq(LeafErrors.RegistryNotFound, r.Rename(Eve, a1.Id, "x", 0).Failure?.Error, "a stranger hears nothing");
            Eq(1, Ok(r.ListMembers(Alice, a1.Id), "members").Count, "members are listed");
            Eq(1, Ok(r.ListGrants(Alice, a1.Id), "grants").Count, "grants too");
            Ok(r.ResolveRoot(Alice, root.Id), "the folder can be read");
            Ok(r.RevokeReference(Alice, one.Id), "taken back from B, which is not archived");
            Ok(r.Unarchive(Alice, a.Id, 1), "unarchive");
            Ok(r.Rename(Alice, a1.Id, "x", 0), "changes work again");
        }
    }

    private static void R14NoteRefsAndBackup()
    {
        string file = Path.Combine(Path.GetDirectoryName(NewFile())!, "catalog's", "leaf.sqlite");
        string folder = Path.Combine(Path.GetDirectoryName(file)!, "backup");
        const string first = "00000000-0000-4000-8000-000000000001";
        const string second = "00000000-0000-4000-8000-000000000002";
        const string references = "SELECT note_id, revision_number, kind, ref_id FROM note_refs ORDER BY 1, 2, 3, 4";
        const string digests = "SELECT note_id, number, document_sha256 FROM note_revisions ORDER BY 1, 2";

        using (var old = Ok(ProjectRegistry.Open(file, NewClock(), Schema.All.Where(m => m.Version <= 8).ToArray()), "open v8"))
        {
            Eq(8, old.SchemaVersion, "fixture version");
            var workspace = Ok(old.CreateWorkspace(Alice, "w"), "workspace");
            var project = Ok(old.CreateProject(Alice, workspace.Id, null, "p"), "project");
            foreach (string note in new[] { first, second })
            {
                old.Connection.Execute("INSERT INTO notes (id, project_id, title, lifecycle, revision, created_by, created_at, updated_at) " +
                    "VALUES (?, ?, 'test', 'pinned', 1, 'alice', 'now', 'now')", note, LeafIds.Format(project.Id));
                old.Connection.Execute("INSERT INTO note_revisions (id, note_id, number, document_json, document_sha256, author_id, author_type, created_at) " +
                    "VALUES (?, ?, 1, '{}', ?, 'alice', 'user', 'now')", note, note, new string(note[^1], 64));
            }
            old.Connection.Execute("INSERT INTO note_refs VALUES (?, 1, 'artifact', ?), (?, 1, 'source', ?), (?, 1, 'task', ?)",
                first, first, first, second, second, first);
        }

        static string[] Rows(Sqlite db, string sql) => db.Query(sql).Select(row => string.Join("|", row)).ToArray();
        string[] beforeRefs, beforeDigests;
        string? beforeNotes, beforeRevisions;
        using (var old = new Sqlite(file, create: false))
        {
            beforeRefs = Rows(old, references);
            beforeDigests = Rows(old, digests);
            beforeNotes = old.Scalar("SELECT count(*) FROM notes");
            beforeRevisions = old.Scalar("SELECT count(*) FROM note_revisions");
        }

        using (var upgraded = Open(file))
        {
            Eq(13, upgraded.SchemaVersion, "upgraded version");          // S6.83w (Q3 A): was 11; VW0a (W8 A, the user 2026-12-28): was 12
            string backup = Directory.GetFiles(folder, "leaf-v8-*.sqlite").Single();
            Eq(backup, upgraded.LastBackupPath, "reported backup path");
            using (var snapshot = new Sqlite(backup, create: false))
            {
                snapshot.Script("PRAGMA query_only = ON;");
                Eq(8, Schema.CurrentVersion(snapshot), "backup version");
                Eq(beforeRefs.Length.ToString(), snapshot.Scalar("SELECT count(*) FROM note_refs"), "backup reference count");
            }

            var db = upgraded.Connection;
            True(beforeRefs.SequenceEqual(Rows(db, references)), "reference rows preserved");
            True(beforeDigests.SequenceEqual(Rows(db, digests)), "revision hashes preserved");
            Eq(beforeNotes, db.Scalar("SELECT count(*) FROM notes"), "note count preserved");
            Eq(beforeRevisions, db.Scalar("SELECT count(*) FROM note_revisions"), "revision count preserved");
            Eq(1, db.Execute("INSERT INTO note_refs VALUES (?, 1, 'note', ?)", first, second), "note kind accepted");

            static void Refused(Action write, string message)
            {
                try { write(); }
                catch (SqliteError error) when (error.Code == 19) { return; }
                throw new Failed(message);
            }

            Refused(() => db.Execute("INSERT INTO note_refs VALUES (?, 1, 'other', ?)", first, second), "other kind refused by CHECK");
            Refused(() => db.Execute("DELETE FROM note_refs WHERE note_id = ?", first), "delete refused for a pinned note");
        }
        using (var reopened = Open(file)) Eq<string?>(null, reopened.LastBackupPath, "latest has no new backup");
        Eq(1, Directory.GetFiles(folder).Length, "original backup only");

        string seed = Directory.GetFiles(folder).Single();
        string blocked = NewFile();
        string blockedFolder = Path.Combine(Path.GetDirectoryName(blocked)!, "backup");
        Directory.CreateDirectory(Path.GetDirectoryName(blocked)!);
        File.Copy(seed, blocked);
        File.WriteAllText(blockedFolder, "cannot create a directory here");
        string unchanged = Sha(blocked);
        var refusal = ProjectRegistry.Open(blocked);
        Code(LeafErrors.DbError, refusal, "backup failure");
        Eq("backup", refusal.Failure!.Detail, "backup failure detail");
        Eq(unchanged, Sha(blocked), "failed backup leaves catalog unchanged");

        string collision = NewFile();
        string collisionFolder = Path.Combine(Path.GetDirectoryName(collision)!, "backup");
        Directory.CreateDirectory(collisionFolder);
        File.Copy(seed, collision);
        var clock = NewClock();
        string stamp = clock.GetUtcNow().UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'");
        string existing = Path.Combine(collisionFolder, "leaf-v8-" + stamp + ".sqlite");
        File.Copy(seed, existing);
        string oldBackupSha = Sha(existing);
        using (var r = Open(collision, clock))
            Eq(Path.Combine(collisionFolder, "leaf-v8-" + stamp + "-2.sqlite"), r.LastBackupPath, "collision gets a new name");
        Eq(oldBackupSha, Sha(existing), "existing backup unchanged");

        string empty = NewFile();
        using (var fresh = Open(empty)) Eq(13, fresh.SchemaVersion, "new database directly at v13");          // S6.83w (Q3 A): was 11
        True(!Directory.Exists(Path.Combine(Path.GetDirectoryName(empty)!, "backup")), "new database has no backup folder");
    }

    // ------------------------------------------------------------------ R15 (S6.24 N1, N6 A)

    /// <summary>R15: a version 9 catalog is backed up, then upgraded; its sources are the same and none is cancelled. A
    /// program that knows only version 9 does not open it and changes nothing.</summary>
    private static void R15SourceCancellations()
    {
        string file = NewFile();
        var nine = Schema.All.Where(m => m.Version <= 9).ToArray();
        const string rows = "SELECT group_concat(id || '|' || root_id || '|' || relative_path || '|' || version || '|' || sha256, ';') FROM (SELECT * FROM sources ORDER BY id)";
        string? before;
        using (var old = Ok(ProjectRegistry.Open(file, NewClock(), nine), "open v9"))
        {
            var w = Ok(old.CreateWorkspace(Alice, "w"), "workspace");
            var p = Ok(old.CreateProject(Alice, w.Id, null, "p"), "project");
            string files = Path.Combine(Path.GetDirectoryName(file)!, "files");
            Directory.CreateDirectory(files);
            var root = Ok(old.RegisterRoot(Alice, p.Id, files, RootAccess.Read), "folder");
            foreach (int v in new[] { 1, 2 })
                old.Connection.Execute("INSERT INTO sources VALUES (?, ?, ?, 'a.txt', ?, ?, 1, 'now', 'text/plain', 'now', 'alice')",
                    "s" + v, LeafIds.Format(p.Id), LeafIds.Format(root.Id), v, new string('a', 64));
            before = old.Connection.Scalar(rows);
        }
        using (var now = Open(file))
        {
            Eq(13, now.SchemaVersion, "upgraded");          // S6.83w (Q3 A): was 11; VW0a (W8 A, the user 2026-12-28): was 12
            Eq(before, now.Connection.Scalar(rows), "the sources are the same");
            Eq("0", now.Connection.Scalar("SELECT count(*) FROM sources WHERE " + Schema.Cancelled("sources")), "none is cancelled");
            using var backup = new Sqlite(now.LastBackupPath!, create: false);
            Eq(9, Schema.CurrentVersion(backup), "the backup is version 9");
            Eq(before, backup.Scalar(rows), "with the sources");
        }
        string sha = Sha(file);
        Code(LeafErrors.SchemaTooNew, ProjectRegistry.Open(file, NewClock(), nine), "an older program");
        Eq(sha, Sha(file), "changes nothing");
    }

    // ------------------------------------------------------------------ R13 (S6.10 X2, X9 A)

    private static void R13RootAccess()
    {
        string file = NewFile();
        var clock = NewClock();
        var r = Open(file, clock);
        var w = Ok(r.CreateWorkspace(Alice, "工作區"), "workspace");
        var a = Ok(r.CreateProject(Alice, w.Id, null, "A"), "A");
        var b = Ok(r.CreateProject(Alice, w.Id, null, "B"), "B");
        using (r)
        {
            string folder = NewDir("access");
            File.WriteAllText(Path.Combine(folder, "keep.txt"), "user file");
            var root = Ok(r.RegisterRoot(Alice, a.Id, folder, RootAccess.Read), "register read-only");
            Eq(RootAccess.Read, root.Access, "read-only");
            Eq(0, Ok(r.ListFileOperations(Alice, a.Id), "record").Count, "nothing recorded yet");

            var rw = Ok(r.SetRootAccess(Alice, root.Id, RootAccess.ReadWrite), "make writable");
            Eq(RootAccess.ReadWrite, rw.Access, "writable");
            Eq(RootAccess.ReadWrite, Ok(r.ResolveRoot(Alice, root.Id), "resolve").Access, "stored");
            Eq(RootAccess.ReadWrite, Ok(r.ListRoots(Alice, a.Id), "list").Single().Access, "listed");
            var ops = Ok(r.ListFileOperations(Alice, a.Id), "record");
            Eq(1, ops.Count, "one row");
            Eq("root_access", ops[0].Action, "the action");
            Eq("read_write", ops[0].Detail, "the new access");
            Eq("alice", ops[0].ActorId, "who");
            Eq(root.Id, ops[0].RootId, "which folder");
            Eq("ok", ops[0].Result, "the result");
            Eq(clock.Now, ops[0].At, "when");
            Ok(r.SetRootAccess(Alice, root.Id, RootAccess.ReadWrite), "the same access again");
            Eq(1, Ok(r.ListFileOperations(Alice, a.Id), "record").Count, "the same access changes and records nothing");
            clock.Now = clock.Now.AddMinutes(1);
            Eq(RootAccess.Read, Ok(r.SetRootAccess(Alice, root.Id, RootAccess.Read), "back to read-only").Access, "read-only again");
            ops = Ok(r.ListFileOperations(Alice, a.Id), "record");
            Eq("read,read_write", string.Join(",", ops.Select(o => o.Detail)), "newest first");

            // Only a person with Manage: an editor, a viewer, an agent with edit, a stranger.
            Ok(r.AddMember(Alice, a.Id, "bob", MemberRole.Editor), "bob editor");
            Ok(r.AddMember(Alice, a.Id, "carol", MemberRole.Viewer), "carol viewer");
            Ok(r.AddMember(Alice, a.Id, "dave", MemberRole.Owner), "dave owner");
            Ok(r.Grant(Alice, a.Id, AgentA, GrantAccess.Edit, clock.Now.AddDays(1)), "agent edit");
            Code(LeafErrors.RegistryAccessDenied, r.SetRootAccess(Bob, root.Id, RootAccess.ReadWrite), "an editor cannot");
            Code(LeafErrors.RegistryAccessDenied, r.SetRootAccess(Carol, root.Id, RootAccess.ReadWrite), "a viewer cannot");
            var agent = r.SetRootAccess(AgentA, root.Id, RootAccess.ReadWrite);
            Code(LeafErrors.RegistryAccessDenied, agent, "an agent cannot, even with edit");
            // A grant is at most Edit, so Manage alone would refuse it too: the detail shows it is the people-only rule.
            Eq("only_users", agent.Failure!.Detail, "refused because it is not a person");
            Code(LeafErrors.RegistryNotFound, r.SetRootAccess(Eve, root.Id, RootAccess.ReadWrite), "a stranger: not found");
            Code(LeafErrors.RegistryNotFound, r.SetRootAccess(Alice, LeafIds.New<RootId>(), RootAccess.ReadWrite), "no such folder");
            Code(LeafErrors.RootInvalid, r.SetRootAccess(Alice, root.Id, (RootAccess)7), "an unknown access");
            Eq(RootAccess.Read, Ok(r.ResolveRoot(Alice, root.Id), "resolve").Access, "nothing changed by the refusals");
            Ok(r.SetRootAccess(Dave, root.Id, RootAccess.ReadWrite), "a member owner can");
            Code(LeafErrors.RegistryNotFound, r.ListFileOperations(Eve, a.Id), "a stranger cannot read the record");
            Eq(3, Ok(r.ListFileOperations(Carol, a.Id), "a viewer reads the record").Count, "three rows");
            Code(LeafErrors.ListTooLong, r.ListFileOperations(Alice, a.Id, 0), "limit 0");
            Code(LeafErrors.ListTooLong, r.ListFileOperations(Alice, a.Id, 1001), "limit 1001");
            Eq(0, Ok(r.ListFileOperations(Alice, b.Id), "B").Count, "another project's record is its own");

            // Checked again: deleted, or replaced by a junction.
            string later = NewDir("access-later");
            var laterRoot = Ok(r.RegisterRoot(Alice, a.Id, later, RootAccess.Read), "register later");
            Directory.Delete(later);
            Code(LeafErrors.RootInvalid, r.SetRootAccess(Alice, laterRoot.Id, RootAccess.ReadWrite), "deleted after registering");
            string target = NewDir("access-target");
            Junction(later, target);
            Code(LeafErrors.RootReparsePoint, r.SetRootAccess(Alice, laterRoot.Id, RootAccess.ReadWrite), "replaced by a junction");
            Directory.Delete(later);

            // The record cannot be changed or deleted, and the user's folder was never touched.
            r.Dispose();
            using (var db = new Sqlite(file, create: false))
            {
                Eq("3", db.Scalar("SELECT count(*) FROM file_operations"), "three rows in the file");
                foreach (string sql in new[] { "UPDATE file_operations SET result = 'x'", "UPDATE file_operations SET detail = NULL", "DELETE FROM file_operations" })
                {
                    bool refused = false;
                    try { db.Execute(sql); }
                    catch (SqliteError) { refused = true; }
                    True(refused, "refused: " + sql);
                }
                Eq("3", db.Scalar("SELECT count(*) FROM file_operations"), "still three rows");
            }
            Eq("user file", File.ReadAllText(Path.Combine(folder, "keep.txt")), "the folder is untouched");
            Eq(1, Directory.GetFileSystemEntries(folder).Length, "nothing made in it");
        }
    }

    // ------------------------------------------------------------------ R12

    private static void R12Source()
    {
        string dir = Path.Combine(_repo, "app", "Leaf.Registry");
        var files = Directory.EnumerateFiles(dir, "*.cs", SearchOption.TopDirectoryOnly).ToList();
        True(files.Count >= 5, "source files found: " + files.Count);
        // The three network words are joined at run time (Shell.Tests' shell-no-telemetry looks for them as text).
        string[] forbidden = ["Http" + "Client", "Web" + "Request", "Socket", "Tcp" + "Client", "HttpListener", "Process", "File.Write",
            "File.Create", "File.Delete", "File.Move", "File.Copy", "File.Replace", "File.Open", "FileStream", "StreamWriter",
            "Directory.Delete", "Directory.Move", "Microsoft.Win32", "LibraryImport", "DuplexScanPDF"];
        var hits = new List<string>();
        string all = "";
        foreach (string f in files)
        {
            string text = File.ReadAllText(f);
            all += text;
            foreach (string word in forbidden)
                if (Regex.IsMatch(text, @"\b" + Regex.Escape(word) + @"\b")) hits.Add(Path.GetFileName(f) + ": " + word);
        }
        Eq("", string.Join(", ", hits), "network, process, file-writing or user-data calls in Leaf.Registry");
        Eq(1, Regex.Matches(all, @"Directory\.CreateDirectory\(").Count, "one folder creation (the database's folder)");
        Eq(1, Regex.Matches(all, @"GetFolderPath\(").Count, "one known-folder lookup");
        True(all.Contains("Environment.SpecialFolder.LocalApplicationData", StringComparison.Ordinal), "LOCALAPPDATA");
        True(!Regex.IsMatch(all, @"SpecialFolder\.ApplicationData\b"), "never the roaming APPDATA");
        var dlls = Regex.Matches(all, "\"([^\"]+\\.dll)\"").Select(m => m.Groups[1].Value).Distinct().ToList();
        Eq("winsqlite3.dll", string.Join(",", dlls), "the only native library");
        True(Regex.Matches(all, @"\[DllImport\(Dll,").Count >= 10 && !Regex.IsMatch(all, @"\[DllImport\((?!Dll,)"), "every DllImport uses it");
        True(Regex.Matches(all, @"DllImportSearchPath\.System32\)").Count == Regex.Matches(all, @"\[DllImport\(").Count, "System32 only");
        string csproj = File.ReadAllText(Path.Combine(dir, "Leaf.Registry.csproj"));
        True(!csproj.Contains("<PackageReference", StringComparison.Ordinal), "no package");
        Eq(1, Regex.Matches(csproj, "<ProjectReference").Count, "one project reference");
        True(csproj.Contains(@"..\Leaf.Contracts\Leaf.Contracts.csproj", StringComparison.Ordinal), "only Leaf.Contracts");
        var refs = typeof(ProjectRegistry).Assembly.GetReferencedAssemblies().Select(n => n.Name!).ToList();
        True(refs.All(n => n.StartsWith("System", StringComparison.Ordinal) || n == "Leaf.Contracts"), "only framework assemblies and Leaf.Contracts: " + string.Join(",", refs));
        True(!refs.Any(n => n.StartsWith("System.Net", StringComparison.Ordinal)), "no System.Net assembly");
    }
}
