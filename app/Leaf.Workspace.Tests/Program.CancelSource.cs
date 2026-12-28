using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Tasks;

namespace Leaf.Workspace.Tests;

/// <summary>S6.24 WS98-WS101 (spec _handoff/S6_24_SOURCE_CANCEL_SPEC_zh_TW.md N1-N5 A, ADR-0041): cancelling a source
/// registration.</summary>
internal static partial class Program
{
    /// <summary>WS98: cancelled: the file is not touched and no longer locked, nor is its folder; it leaves the list and
    /// the search. What was made from it stays, not stale, and a note that names it can still be saved.</summary>
    private static void WS98CancelSource()
    {
        var (s, p, root, folder) = FilesWorld();
        using var _s = s;
        Directory.CreateDirectory(Path.Combine(folder, "src"));
        string file = Path.Combine(folder, "src", "zebra.pdf");
        Write(file, "%PDF-1.4 one");
        var v1 = Ok(s.RegisterSource(p.Id, root.Id, @"src\zebra.pdf"), "version 1");
        Write(file, "%PDF-1.4 two");
        var v2 = Ok(s.RegisterSource(p.Id, root.Id, @"src\zebra.pdf"), "version 2");
        var copy = Ok(s.Snapshots.Snapshot(v2.Id), "an artifact of it");
        using var seed = new Seed(s);
        var second = Ok(seed.Art.Stage(Me, p.Id, new StageRequest("t.txt", "text/plain", new MemoryStream("t"u8.ToArray()),
            Provenance: [new ProvenanceLink(Relation.ExtractedFrom, null, copy.Id)])), "made from that artifact");
        Ok(seed.Art.Finalize(Me, second.Id, false), "finalize");
        NoteBlock block = NoteEditing.Paragraph(null, "text") with { ProvenanceRefs = ["source:" + LeafIds.Format(v1.Id)] };
        var note = Ok(s.Notes.Create(p.Id, "N", [block]), "a note that names version 1");
        Ok(s.Notes.Create(p.Id, "M", [NoteEditing.Paragraph(null, "x") with { ProvenanceRefs = ["artifact:" + LeafIds.Format(second.Id)] }]), "one that names the last artifact");
        Ok(s.Notes.Create(p.Id, "other"), "one that does not use it");
        Eq(new SourceUse(2, 2), Ok(s.FileOps.UseOf([v2.Id]), "use"), "both artifacts and both notes, through every version");
        Eq(1, Ok(s.Search.Find(p.Id, "zebra"), "search").Hits.Count(h => h.Kind == Leaf.Search.SearchKind.Source && h.ItemId == v2.Id.Value), "found before");
        Eq("P", string.Join(",", s.FileOps.SourceProjects(file)), "whose source it is");
        string sha = Sha(file);
        var time = File.GetLastWriteTimeUtc(file);

        True(Ok(s.FileOps.CancelSource(v1.Id), "cancel, by an old version's id").Cancelled, "cancelled");
        Ok(s.FileOps.CancelSource(v2.Id), "again: nothing more");
        Eq("1", seed.Reg.Connection.Scalar("SELECT count(*) FROM source_cancellations"), "one record for the file");
        Eq(sha, Sha(file), "the file is the same");
        Eq(time, File.GetLastWriteTimeUtc(file), "and its time");
        var c = Ok(s.Content(p.Id), "content");
        Eq(0, c.Sources.Count, "not listed");
        Eq(2, c.Cancelled.Count, "both versions can still be named");
        Eq(0, Ok(s.Search.Find(p.Id, "zebra"), "search").Hits.Count(h => h.Kind == Leaf.Search.SearchKind.Source), "no source found");
        Eq(2, c.Artifacts.Count, "the artifacts stay");
        True(c.Artifacts.All(a => !a.Stale), "and are not stale");
        True(Ok(s.Notes.Save(note.Id, note.Revision, [block, NoteEditing.Paragraph(null, "more")]), "the note is saved as before").Revision > note.Revision, "a new revision");
        Eq(0, s.FileOps.SourceProjects(file).Count, "nobody's source");
        True(!s.FileOps.IsSourceInUse(file) && !s.FileOps.IsSourceInUse(folder), "not locked, nor the folders above");
        Ok(s.FileOps.Rename(root.Id, Entry(s, root.Id, @"src\zebra.pdf"), "horse.pdf"), "it can be renamed");
        Code(LeafErrors.SourceCancelled, s.Snapshots.Snapshot(v2.Id), "no new work from it");
    }

    /// <summary>WS99: registered again at the same place the old record goes on: the same content is the same version,
    /// new content the next one, and only then is what was made from the old version stale. Elsewhere it is a new
    /// source. Cancelling and registering can go on and on, each cancellation is kept.</summary>
    private static void WS99CancelThenRegister()
    {
        var (s, p, root, folder) = FilesWorld();
        using var _s = s;
        string file = Path.Combine(folder, "a.pdf");
        Write(file, "%PDF-1.4 one");
        var first = Ok(s.RegisterSource(p.Id, root.Id, "a.pdf"), "register");
        var made = Ok(s.Snapshots.Snapshot(first.Id), "an artifact of it");
        Ok(s.FileOps.CancelSource(first.Id), "cancel");
        var again = Ok(s.RegisterSource(p.Id, root.Id, "A.PDF"), "again, same content");
        True(again.Id == first.Id && again is { Version: 1, Cancelled: false }, "the same version goes on");
        True(s.FileOps.IsSourceInUse(file), "locked again");
        Eq(made.Id, Ok(s.Snapshots.Snapshot(first.Id), "work goes on").Id, "with the same artifact");
        Ok(s.FileOps.CancelSource(first.Id), "cancel again");
        Write(file, "%PDF-1.4 two");
        True(!Ok(s.Content(p.Id), "content").Artifacts.Single().Stale, "changed while cancelled: not stale");
        var next = Ok(s.RegisterSource(p.Id, root.Id, "a.pdf"), "again, new content");
        True(next is { Version: 2, Cancelled: false } && next.Id != first.Id, "the next version");
        var c = Ok(s.Content(p.Id), "content");
        Eq(next.Id, c.Sources.Single().Source.Id, "listed once");
        Eq(0, c.Cancelled.Count, "nothing cancelled now");
        True(c.Artifacts.Single().Stale, "what came from version 1 is stale now");
        Ok(s.FileOps.CancelSource(next.Id), "cancel a third time");
        Ok(s.FileOps.Rename(root.Id, Entry(s, root.Id, "a.pdf"), "b.pdf"), "rename");
        Eq(1, Ok(s.RegisterSource(p.Id, root.Id, "b.pdf"), "under the new name").Version, "a new source");
        using var seed = new Seed(s);
        var db = seed.Reg.Connection;
        Eq("3|2", db.Scalar("SELECT count(*) || '|' || count(restored_at) FROM source_cancellations"), "three cancellations kept, two restored");
        foreach (string sql in new[] { "DELETE FROM source_cancellations", "UPDATE source_cancellations SET cancelled_by = 'x'", "UPDATE source_cancellations SET restored_by = NULL, restored_at = NULL" })
        {
            bool refused = false;
            try { db.Execute(sql); }
            catch (SqliteError) { refused = true; }
            True(refused, "refused: " + sql);
        }
    }

    /// <summary>WS100: refused while a task that has not ended names any version of it (which task is said), for an
    /// agent, for a stranger, and in an archived project or one below it. A cancelled source cannot be given to a task.</summary>
    private static void WS100CancelRefused()
    {
        var (s, p, root, folder) = FilesWorld();
        using var _s = s;
        string file = Path.Combine(folder, "a.txt");
        Write(file, "one");
        var v1 = Ok(s.RegisterSource(p.Id, root.Id, "a.txt"), "version 1");
        Write(file, "two");
        var v2 = Ok(s.RegisterSource(p.Id, root.Id, "a.txt"), "version 2");
        using var seed = new Seed(s);
        TaskRequest Uses(SourceId id) => new("read.it", [new StepRequest("test.extract", ["source:" + LeafIds.Format(id)])], Idempotency.Safe);
        var task = Ok(seed.Tasks.CreateTask(Me, p.Id, Uses(v1.Id)), "a task on version 1");
        var busy = s.FileOps.CancelSource(v2.Id);
        Code(LeafErrors.SourceBusy, busy, "a task uses it");
        Eq("read.it " + LeafIds.Format(task.Id)[..8], busy.Failure!.Detail, "which task");
        True(s.FileOps.IsSourceInUse(file), "still locked");
        Ok(s.CancelTask(task.Id), "the task is cancelled");
        Ok(seed.Reg.Grant(Me, p.Id, AgentA, GrantAccess.Edit, TheClock.GetUtcNow().AddYears(1)), "an agent that may edit");
        Code(LeafErrors.RegistryAccessDenied, seed.Art.CancelSource(AgentA, v2.Id), "an agent does not cancel");
        Code(LeafErrors.RegistryNotFound, seed.Art.CancelSource(ActorContext.Create("bob", ActorType.User).Value, v2.Id), "nor a stranger");

        var w = Ok(s.Tree(false), "tree")[0].Workspace;
        var top = Ok(s.CreateProject(w.Id, null, "Top"), "a project above");
        var moved = Ok(s.Move(p.Id, top.Id, p.Revision), "move P below it");
        var old = Ok(s.Archive(top.Id, top.Revision), "archive the one above");
        Code(LeafErrors.ProjectArchived, s.FileOps.CancelSource(v2.Id), "below an archived project");
        True(Ok(s.FileOps.AllSources(), "sources") is [{ Open: false, Project: "P" }], "listed, but not to cancel");
        Ok(s.Unarchive(top.Id, old.Revision), "unarchive");
        var arch = Ok(s.Archive(p.Id, moved.Revision), "archive P itself");
        Code(LeafErrors.ProjectArchived, s.FileOps.CancelSource(v2.Id), "an archived project");
        Ok(s.Unarchive(p.Id, arch.Revision), "unarchive P");
        Ok(s.FileOps.CancelSource(v2.Id), "now it works");
        Code(LeafErrors.SourceCancelled, seed.Tasks.CreateTask(Me, p.Id, Uses(v2.Id)), "not given to a new task");
    }

    /// <summary>WS101: a file that is a source of two projects stays locked until both cancelled it; a source whose file
    /// is gone can be cancelled too.</summary>
    private static void WS101CancelTwoProjects()
    {
        var (s, p, root, folder) = FilesWorld();
        using var _s = s;
        string file = Path.Combine(folder, "sub", "a.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        Write(file, "a");
        var w = Ok(s.Tree(false), "tree")[0].Workspace;
        var q = Ok(s.CreateProject(w.Id, null, "Q"), "Q");
        var qRoot = Ok(s.AddFolder(q.Id, Path.GetDirectoryName(file)!), "Q has the folder inside");
        var ofP = Ok(s.RegisterSource(p.Id, root.Id, @"sub\a.txt"), "P's source");
        var ofQ = Ok(s.RegisterSource(q.Id, qRoot.Id, "a.txt"), "Q's source");
        Eq("P,Q", string.Join(",", s.FileOps.SourceProjects(file).Order(StringComparer.Ordinal)), "both");
        Ok(s.FileOps.CancelSource(ofP.Id), "P cancels");
        Eq("Q", string.Join(",", s.FileOps.SourceProjects(file)), "Q's still");
        True(s.FileOps.IsSourceInUse(file), "so it stays locked");
        File.Move(file, file + ".away");
        Ok(s.FileOps.CancelSource(ofQ.Id), "Q cancels, though the file is gone");
        True(!s.FileOps.IsSourceInUse(file), "free");
    }
}
