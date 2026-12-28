using System.Text;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Workspace.Tests;

/// <summary>S6.83w WS112-WS117 (spec _handoff/SYNC_S3_SPEC_zh_TW.md P1–P7, questions _handoff/S6_83w_QUESTIONS_zh_TW.md Q1–Q6 all A,
/// the user 2026-12-27): <see cref="ProjectTransfer"/> between two computers' catalogs, with no sync folder in between (Shell.Tests
/// T931–T935 has the folder, the first sync's choice and the screen).</summary>
internal static partial class Program
{
    private const string CopyTail = "（另一台的版本）";

    /// <summary>Every project of <paramref name="from"/> into <paramref name="to"/> (parents first), the files read from
    /// <paramref name="from"/>. The results in the same order.</summary>
    private static List<ProjectImport> Pass(WorkspaceService from, WorkspaceService to)
    {
        var all = Ok(from.Transfer.ExportAll(), "export");
        return all.Select(p => to.Transfer.Import(p.Json, (sha, _) => from.Transfer.Blob(sha), (title, _) => title + CopyTail)).ToList();
    }

    /// <summary>Each project's package SHA-256, by project.</summary>
    private static string Packages(WorkspaceService s) =>
        string.Join(";", Ok(s.Transfer.ExportAll(), "export").Select(p => LeafIds.Format(p.Id) + "=" + p.Sha256).Order(StringComparer.Ordinal));

    private static NoteInfo PinnedNote(WorkspaceService s, ProjectId project, string title, params string[] versions)
    {
        var n = Ok(s.Notes.Create(project, title, [NoteEditing.Paragraph(null, versions[0])]), "note " + title);
        foreach (string text in versions.Skip(1)) n = Ok(s.Notes.Save(n.Id, n.Revision, [NoteEditing.Paragraph(null, text)]), "save " + text);
        return Ok(s.Notes.Pin(n.Id), "pin " + title);
    }

    private static string Words(WorkspaceService s, NoteId note) => Ok(s.Notes.TextOf(note), "text");

    private static void Later() => TheClock.Now = TheClock.Now.AddMinutes(1);

    /// <summary>WS112 (P1, P2, Q4, Q5, Q6 A): a workspace, a project and its subproject, a pinned note with both versions and a
    /// finished file reach the other computer with the same IDs; a temporary note does not. Afterwards both computers make the same
    /// package, so nothing goes back and forth; reading it again changes nothing.</summary>
    private static void WS112TransferTravels()
    {
        var (a, _, _) = Open();
        var (b, _, _) = Open();
        using (a)
        using (b)
        {
            var ws = Ok(a.CreateWorkspace("研究所"), "workspace");
            var p = Ok(a.CreateProject(ws.Id, null, "論文"), "project");
            var c = Ok(a.CreateProject(ws.Id, p.Id, "第二章"), "subproject");
            var note = PinnedNote(a, p.Id, "大綱", "第一版", "第二版");
            Ok(a.Notes.Create(p.Id, "暫存的"), "a temporary note");
            using (var seed = new Seed(a)) seed.Text(p.Id, "資料.txt", "內容");

            var first = Pass(a, b);
            True(first.All(r => r.Error is null && !r.Busy && r.Changed), "both projects came: " + string.Join(";", first));
            Eq("1|1", $"{first.Sum(r => r.Notes)}|{first.Sum(r => r.Files)}", "one note and one file");
            var tree = Ok(b.Tree(), "tree").Single();
            Eq((ws.Id, "研究所"), (tree.Workspace.Id, tree.Workspace.Name), "the same workspace");
            Eq("論文|第二章", string.Join("|", tree.Projects.Select(r => r.Project.Name)), "both projects");
            Eq((p.Id, c.Id, (ProjectId?)p.Id), (tree.Projects[0].Project.Id, tree.Projects[1].Project.Id, tree.Projects[1].Project.ParentId), "the same IDs and parent");
            var there = Ok(b.Content(p.Id), "content");
            var arrived = there.Notes.Single();
            Eq((note.Id, Lifecycle.Pinned), (arrived.Id, arrived.Lifecycle), "only the pinned note, the same ID");
            Eq("第二版", Words(b, note.Id), "its words");
            Eq("第一版|第二版", string.Join("|", Ok(b.Notes.History(note.Id), "history").OrderBy(r => r.Number).Select(r => Words2(b, note.Id, r.Number))), "both versions");
            var file = there.Artifacts.Single();
            Eq(Ok(a.Content(p.Id), "mine").Artifacts.Single().Sha256, file.Sha256, "the same file");
            True(b.Transfer.HasBlob(file.Sha256), "its content");

            Eq(Packages(a), Packages(b), "both computers make the same packages");
            var again = Pass(a, b);
            True(again.All(r => !r.Changed && r.Notes == 0 && r.Files == 0), "read again: nothing changes");
            True(Pass(b, a).All(r => !r.Changed), "and back: nothing changes");
        }
    }

    private static string Words2(WorkspaceService s, NoteId note, int number) =>
        string.Join("\n", Ok(s.Notes.Revision(note, number), "revision").Blocks.Select(Leaf.Search.SearchText.BlockText));

    /// <summary>WS113 (P3, Q3 A): a project folder goes by its name only (never its path); on the other computer it is a folder not
    /// linked yet, not a folder of the project; 連結資料夾… links it (checked like 加資料夾: a folder already the project's is refused).</summary>
    private static void WS113TransferFolder()
    {
        var (a, _, _) = Open();
        var (b, _, _) = Open();
        using (a)
        using (b)
        {
            var ws = Ok(a.CreateWorkspace("w"), "workspace");
            var p = Ok(a.CreateProject(ws.Id, null, "p"), "project");
            string mine = NewDir("我的資料夾");
            Ok(a.AddFolder(p.Id, mine), "a folder");
            var package = Ok(a.Transfer.ExportAll(), "export").Single();
            string json = Encoding.UTF8.GetString(package.Json);
            True(!json.Contains(mine.Replace("\\", "\\\\", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase)
                || json.Contains(mine, StringComparison.OrdinalIgnoreCase), "the path never goes");

            Pass(a, b);
            var c = Ok(b.Content(p.Id), "content");
            Eq(0, c.Roots.Count, "not a folder of the project here");
            var unlinked = c.Unlinked.Single();
            True(unlinked.Name.StartsWith("我的資料夾", StringComparison.Ordinal), "its name: " + unlinked.Name);
            Eq(0, c.Overview.Roots, "the overview does not count it");

            Code(LeafErrors.RootInvalid, b.Transfer.LinkFolder(unlinked.Id, Path.Combine(NewDir("x"), "沒有這個")), "a folder that does not exist", null);
            string here = NewDir("這台的資料夾");
            var linked = Ok(b.Transfer.LinkFolder(unlinked.Id, here), "連結資料夾…");
            Eq(here, linked.Path, "this computer's folder");
            var after = Ok(b.Content(p.Id), "content after");
            Eq((1, 0), (after.Roots.Count, after.Unlinked.Count), "a folder of the project now");
            True(Ok(b.Files(linked.Id), "list it").Root.Id == linked.Id, "its files can be listed");
            True(!Encoding.UTF8.GetString(Ok(b.Transfer.ExportAll(), "export b").Single().Json).Contains("這台的資料夾", StringComparison.Ordinal), "this path never goes either");

            Pass(a, b);
            Eq((1, 0), (Ok(b.Content(p.Id), "c").Roots.Count, Ok(b.Content(p.Id), "c").Unlinked.Count), "syncing again keeps the link");
        }
    }

    /// <summary>WS114 (P4 A): both computers saved another version of the same note: the newer one is the note's, the older one is kept
    /// as a note of its own (the title says so); every version stays in the history. Both end with the same notes.</summary>
    private static void WS114TransferBothChanged()
    {
        var (a, _, _) = Open();
        var (b, _, _) = Open();
        using (a)
        using (b)
        {
            var ws = Ok(a.CreateWorkspace("w"), "workspace");
            var p = Ok(a.CreateProject(ws.Id, null, "p"), "project");
            var n = PinnedNote(a, p.Id, "筆記", "一");
            Pass(a, b);
            Later();
            var na = Ok(a.Notes.Open(n.Id), "a");
            Ok(a.Notes.Save(n.Id, na.Revision, [NoteEditing.Paragraph(null, "A 改的")]), "a saves");
            Later();
            var nb = Ok(b.Notes.Open(n.Id), "b");
            Ok(b.Notes.Save(n.Id, nb.Revision, [NoteEditing.Paragraph(null, "B 改的")]), "b saves later");

            var toB = Pass(a, b).Single();
            Eq(1, toB.Copies, "one note both changed");
            Eq("B 改的", Words(b, n.Id), "the newer version stays the note's");
            var copy = Ok(b.Content(p.Id), "b content").Notes.Single(x => x.Id != n.Id);
            Eq("筆記" + CopyTail, copy.Title, "the older one is a note of its own");
            Eq("A 改的", Words(b, copy.Id), "with its words");
            True(Ok(b.Notes.History(n.Id), "history").Count >= 3, "every version stays in the history");

            Pass(b, a);
            Eq("B 改的", Words(a, n.Id), "the other computer: the newer version");
            Eq("A 改的", Words(a, copy.Id), "and the copy");
            Eq(Packages(a), Packages(b), "both the same");
            True(Pass(a, b).All(r => !r.Changed && r.Copies == 0), "no more copies");
        }
    }

    /// <summary>WS115 (P4 A): both computers made version 2 of the same file: the one made first stays version 2, the other becomes
    /// version 3, on both computers; neither is lost.</summary>
    private static void WS115TransferFileVersions()
    {
        var (a, _, _) = Open();
        var (b, _, _) = Open();
        using (a)
        using (b)
        using (var sa = new Seed(a))
        using (var sb = new Seed(b))
        {
            var ws = Ok(a.CreateWorkspace("w"), "workspace");
            var p = Ok(a.CreateProject(ws.Id, null, "p"), "project");
            var v1 = sa.Text(p.Id, "表.txt", "一");
            Pass(a, b);
            Later();
            var staged = Ok(sa.Art.Stage(Me, p.Id, new StageRequest("表.txt", "text/plain", new MemoryStream(Encoding.UTF8.GetBytes("A 的二")), v1.LogicalId)), "a: v2");
            var va = Ok(sa.Art.Finalize(Me, staged.Id, false), "a: finish");
            Later();
            staged = Ok(sb.Art.Stage(Me, p.Id, new StageRequest("表.txt", "text/plain", new MemoryStream(Encoding.UTF8.GetBytes("B 的二")), v1.LogicalId)), "b: v2");
            var vb = Ok(sb.Art.Finalize(Me, staged.Id, false), "b: finish");
            Eq((2, 2), (va.Version, vb.Version), "both made version 2");

            Pass(a, b);
            Pass(b, a);
            string Versions(Seed s) => string.Join("|", Ok(s.Art.ListVersions(Me, v1.LogicalId), "versions")
                .OrderBy(x => x.Version).Select(x => $"{x.Version}:{(x.Id == v1.Id ? "1" : x.Id == va.Id ? "A" : x.Id == vb.Id ? "B" : "?")}"));
            Eq("1:1|2:A|3:B", Versions(sa), "this computer: the first made stays 2");
            Eq("1:1|2:A|3:B", Versions(sb), "the other: the same");
            Eq(Packages(a), Packages(b), "both the same");
        }
    }

    /// <summary>WS116 (P5 A): what never goes: who may work in the project (grants), tasks, temporary notes and AI drafts' proposals.
    /// The package holds only the workspace, the project, folder names, sources, files and notes.</summary>
    private static void WS116TransferNeverGoes()
    {
        var (a, _, _) = Open();
        var (b, _, _) = Open();
        using (a)
        using (b)
        using (var seed = new Seed(a))
        {
            var ws = Ok(a.CreateWorkspace("w"), "workspace");
            var p = Ok(a.CreateProject(ws.Id, null, "p"), "project");
            seed.GrantWorker(p.Id);
            seed.NewTask(p.Id, "secret.job");
            Ok(a.Notes.Create(p.Id, "暫存的筆記"), "a temporary note");
            PinnedNote(a, p.Id, "固定的筆記", "內容");
            var package = Ok(a.Transfer.ExportAll(), "export").Single();
            var o = System.Text.Json.Nodes.JsonNode.Parse(package.Json)!.AsObject();
            Eq("artifacts|notes|project|roots|schema|sources|workspace", string.Join("|", o.Select(x => x.Key).Order(StringComparer.Ordinal)), "only these");
            string json = Encoding.UTF8.GetString(package.Json);
            foreach (string never in new[] { "worker-1", "secret.job", "暫存的筆記", "grant", "task" })
                True(!json.Contains(never, StringComparison.OrdinalIgnoreCase), "never: " + never);

            Pass(a, b);
            Eq(0, Ok(b.Grants(p.Id), "grants there").Count(g => g.ActorId == "worker-1"), "no grant there");
            Eq(0, Ok(b.Work(p.Id), "work there").Tasks.Count, "no task there");
            Eq("固定的筆記", Ok(b.Content(p.Id), "content").Notes.Single().Title, "only the pinned note");
        }
    }

    /// <summary>WS117 (P6 A): a project with a running task on this computer is left for next time: nothing of it is written.</summary>
    private static void WS117TransferBusy()
    {
        var (a, _, _) = Open();
        var (b, _, _) = Open();
        using (a)
        using (b)
        {
            var ws = Ok(a.CreateWorkspace("w"), "workspace");
            var p = Ok(a.CreateProject(ws.Id, null, "p"), "project");
            Pass(a, b);
            using (var seed = new Seed(b))
            {
                seed.GrantWorker(p.Id);
                seed.Claim(seed.NewTask(p.Id, "running"));
            }
            True(b.Transfer.Busy(p.Id), "busy here");
            PinnedNote(a, p.Id, "新的", "內容");
            var r = Pass(a, b).Single();
            True(r.Busy && !r.Changed && r.Notes == 0, "left for next time: " + r);
            Eq(0, Ok(b.Content(p.Id), "content").Notes.Count, "nothing written");
        }
    }
}
