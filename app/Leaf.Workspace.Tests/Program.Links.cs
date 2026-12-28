using System.Text.Json.Nodes;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Tasks;

namespace Leaf.Workspace.Tests;

/// <summary>S6.15 WS57-WS62 (spec K9 A): links between notes on the page (the editor's helpers, saving, 反向連結,
/// renaming, archived and missing targets, exports that link to each other), and V5.5 section 0's stop, restart and
/// handoff of an extraction run with its evidence opened from the note (K8 A).</summary>
internal static partial class Program
{
    private static NoteBlock Linked(NoteBlock block, string text, params TextLink[] links) => NoteEditing.WithLinks(block, text, links);

    private static string MarksJson(NoteBlock b) => b.Data["marks"]?.ToJsonString() ?? "";

    private static void WS57LinkHelpers()
    {
        var note = LeafIds.New<NoteId>();
        var p = NoteEditing.Paragraph(null, "see Alpha here");
        var linked = Linked(p, "see Alpha here", new TextLink(4, 9, note));
        Eq("[{\"start\":4,\"end\":9,\"kind\":\"note\",\"note_id\":\"" + LeafIds.Format(note) + "\"}]", MarksJson(linked), "a link is a note mark");
        Eq(new TextLink(4, 9, note), NoteEditing.Links(linked).Single(), "read back");
        True(ReferenceEquals(linked, Linked(linked, "see Alpha here", new TextLink(4, 9, note))), "the same links give the block back unchanged");
        True(!NoteEditing.WithLinks(linked, "see Alpha here", []).Data.ContainsKey("marks"), "no link, no marks");
        Eq("", MarksJson(Linked(p, "see Alpha here", new TextLink(4, 99, note))), "a link outside the text is left out");
        Eq(1, NoteEditing.Links(Linked(p, "see Alpha here", new TextLink(0, 5, note), new TextLink(4, 9, note))).Count, "an overlapping link is left out");

        IReadOnlyList<TextLink> one = [new TextLink(4, 9, note)];
        Eq(new TextLink(6, 11, note), NoteEditing.Shift("see Alpha here", "I see Alpha here", one).Single(), "typing before moves it");
        Eq(new TextLink(4, 9, note), NoteEditing.Shift("see Alpha here", "see Alpha!! here", one).Single(), "typing after keeps it");
        Eq(new TextLink(4, 10, note), NoteEditing.Shift("see Alpha here", "see Alpxha here", one).Single(), "typing inside grows it");
        Eq(new TextLink(4, 6, note), NoteEditing.Shift("see Alpha here", "see Al here", one).Single(), "deleting inside shrinks it");
        Eq(new TextLink(0, 5, note), NoteEditing.Shift("see Alpha here", "Alpha here", one).Single(), "deleting before moves it");
        Eq(0, NoteEditing.Shift("see Alpha here", "sXpha here", one).Count, "a change across its edge drops it");

        string lines = "one\r\n\r\ntwo Beta\r\nthree";
        int at = lines.IndexOf("Beta", StringComparison.Ordinal);
        var list = Linked(NoteEditing.List(null, false, lines), lines, new TextLink(at, at + 4, note), new TextLink(1, 8, note));
        Eq("[\"one\",\"two Beta\",\"three\"]", list.Data["items"]!.ToJsonString(), "blank lines are not items");
        Eq("[{\"item\":1,\"start\":4,\"end\":8,\"kind\":\"note\",\"note_id\":\"" + LeafIds.Format(note) + "\"}]", MarksJson(list), "placed on its item; one across lines is left out");
        Eq(new TextLink(8, 12, note), NoteEditing.Links(list).Single(), "read back in the editor's text (items one per line)");

        var bold = p with { Data = new JsonObject { ["text"] = "see Alpha here", ["marks"] = new JsonArray(new JsonObject { ["start"] = 0L, ["end"] = 3L, ["kind"] = "bold" }) } };
        True(NoteEditing.LosesMarks(bold, "see Alpha!"), "bold is lost when the text changes (S6.11)");
        True(!NoteEditing.LosesMarks(linked, "see Alpha!"), "a link is not lost: it moves with the text");
        Eq(2, ((JsonArray)Linked(bold, "see Alpha here", new TextLink(4, 9, note)).Data["marks"]!).Count, "other formatting is kept");
    }

    /// <summary>Three notes in a new project: Alpha says "see Beta", Beta, Gamma.</summary>
    private static (ProjectId Project, NoteInfo A, NoteInfo B, NoteInfo C) LinkNotes(WorkspaceService s)
    {
        var w = Ok(s.CreateWorkspace("Links"), "workspace");
        var p = Ok(s.CreateProject(w.Id, null, "P"), "project");
        var a = Ok(s.Notes.Create(p.Id, "Alpha", [NoteEditing.Paragraph(null, "see Beta")]), "Alpha");
        var b = Ok(s.Notes.Create(p.Id, "Beta", [NoteEditing.Paragraph(null, "beta")]), "Beta");
        var c = Ok(s.Notes.Create(p.Id, "Gamma", [NoteEditing.Paragraph(null, "gamma")]), "Gamma");
        return (p.Id, a, b, c);
    }

    private static NoteInfo SaveLinked(WorkspaceService s, NoteInfo note, string text, params TextLink[] links)
    {
        var now = Ok(s.Notes.Open(note.Id), "open");
        var block = NoteEditing.Paragraph(now.Document.Blocks[0], text);
        return Ok(s.Notes.Save(note.Id, now.Revision, [Linked(block, text, links)]), "save " + note.Title);
    }

    private static void WS58LinkSave()
    {
        var (s, _, _) = Open();
        using var service = s;
        var (project, a, b, c) = LinkNotes(s);
        var saved = SaveLinked(s, a, "see Beta", new TextLink(4, 8, b.Id));
        Eq(2, saved.Revision, "a new version");
        Eq(new TextLink(4, 8, b.Id), NoteEditing.Links(Ok(s.Notes.Open(a.Id), "reopen").Document.Blocks[0]).Single(), "the link is stored");
        Eq("Alpha", string.Join(",", Ok(s.Notes.Backlinks(b.Id), "backlinks").Select(x => x.Title)), "反向連結 of Beta");
        Eq(0, Ok(s.Notes.Backlinks(a.Id), "none").Count, "nothing links to Alpha");
        Eq("Beta,Gamma", string.Join(",", Ok(s.Notes.LinkTargets(project, a.Id, null), "targets").Select(n => n.Title)), "the other notes, by title");
        Eq("Gamma", string.Join(",", Ok(s.Notes.LinkTargets(project, a.Id, "gam"), "query").Select(n => n.Title)), "found by title");
        var state = s.Notes.LinkStates([b.Id, c.Id]);
        Eq(LinkState.Ok, state[b.Id].State, "Beta is there");
        Eq("Beta", state[b.Id].Title, "its title");

        var w2 = Ok(s.CreateWorkspace("Other"), "another workspace");
        var p2 = Ok(s.CreateProject(w2.Id, null, "Q"), "another project");
        var far = Ok(s.Notes.Create(p2.Id, "Far", [NoteEditing.Paragraph(null, "x")]), "a note elsewhere");
        var now = Ok(s.Notes.Open(a.Id), "open");
        Code(LeafErrors.BlockInvalid, s.Notes.Save(a.Id, now.Revision, [Linked(now.Document.Blocks[0], "see Beta", new TextLink(4, 8, far.Id))]),
            "a link to another project (K4 A)", "paragraph.note_ref");
        Code(LeafErrors.BlockInvalid, s.Notes.Save(a.Id, now.Revision, [Linked(now.Document.Blocks[0], "see Beta", new TextLink(4, 8, a.Id))]),
            "a link to itself", "paragraph.note_ref");
        Code(LeafErrors.BlockInvalid, s.Notes.Save(a.Id, now.Revision, [Linked(now.Document.Blocks[0], "see Beta", new TextLink(4, 8, LeafIds.New<NoteId>()))]),
            "a link to no note", "paragraph.note_ref");
        Eq(now.Revision, Ok(s.Notes.Open(a.Id), "after").Revision, "nothing was saved");
    }

    private static void WS59LinkTargets()
    {
        var (s, _, _) = Open();
        using var service = s;
        var (project, a, b, _) = LinkNotes(s);
        Ok(s.Notes.Pin(a.Id), "Alpha is pinned (it is not archived with the temp notes)");
        SaveLinked(s, a, "see Beta", new TextLink(4, 8, b.Id));
        int rev = Ok(s.Notes.Open(b.Id), "Beta").Revision;
        Eq("Beta 2", Ok(s.Notes.Rename(b.Id, "  Beta 2 "), "rename").Title, "renamed (trimmed)");
        Eq(rev, Ok(s.Notes.Open(b.Id), "after").Revision, "renaming makes no version");
        Eq("Beta 2", s.Notes.LinkStates([b.Id])[b.Id].Title, "the link shows the new title (K5 A)");
        Code(LeafErrors.NameInvalid, s.Notes.Rename(b.Id, "  "), "an empty title", "title");

        using var seed = new Seed(s);
        var cache = Ok(seed.Notes.CreateNote(Me, project, "Delta", Lifecycle.Cache, new BlockDocument([NoteEditing.Paragraph(null, "d")])), "a cache note");
        SaveLinked(s, a, "see Beta and Delta", new TextLink(4, 8, b.Id), new TextLink(13, 18, cache.Id));
        Ok(seed.Notes.PurgeCache(Me), "the cache is cleared");
        Eq(LinkState.Missing, s.Notes.LinkStates([cache.Id])[cache.Id].State, "the link to it points at nothing");
        var kept = SaveLinked(s, a, "see Beta and Delta!", new TextLink(4, 8, b.Id), new TextLink(13, 18, cache.Id));
        Eq(2, NoteEditing.Links(kept.Document.Blocks[0]).Count, "a save keeps a link to a note that is gone (K5 A)");

        var was = TheClock.Now;
        try
        {
            TheClock.Now = was.AddDays(NoteEditing.TempDays + 1);
            Ok(seed.Notes.ArchiveExpired(Me), "temp notes past their end are archived");
            Eq(LinkState.Archived, s.Notes.LinkStates([b.Id])[b.Id].State, "Beta is archived");
            Eq("Beta 2", s.Notes.LinkStates([b.Id])[b.Id].Title, "still with its title (it can still be opened)");
            SaveLinked(s, a, "see Beta and Delta!!", new TextLink(4, 8, b.Id), new TextLink(13, 18, cache.Id));
            Code(LeafErrors.NoteLifecycleDenied, s.Notes.Rename(b.Id, "Beta 3"), "an archived note is not renamed", "archived");
            Eq(0, Ok(s.Notes.Backlinks(a.Id), "Alpha").Count, "nothing links to Alpha");
        }
        finally { TheClock.Now = was; }
    }

    private static void WS60LinkExport()
    {
        var (s, _) = OpenWithOcr();
        using var service = s;
        var (project, _, _, _) = E2EProject(s);
        var rw = Ok(s.AddFolder(project, NewDir("links-out"), RootAccess.ReadWrite), "a read_write folder");
        var b = Ok(s.Notes.Create(project, "Beta/One", [NoteEditing.Paragraph(null, "beta")]), "Beta/One");
        var a = Ok(s.Notes.Create(project, "Alpha", [NoteEditing.Paragraph(null, "see [Beta] and nothing")]), "Alpha");
        SaveLinked(s, a, "see [Beta] and nothing", new TextLink(4, 10, b.Id));
        using var driver = new Driver(s);

        string Export(NoteId note, string format)
        {
            var run = Ok(s.Extraction.ExportNote(note, format, rw.Id), "export");
            for (int i = 0; i < 3; i++)
            {
                driver.RunAll(project);
                Ok(s.Extraction.Continue(run.Id), "continue");
            }
            var r = Ok(s.Extraction.ExportResult(run.Id), "result");
            Eq("completed", r.Run.State, "the export completed");
            return r.FullPath!;
        }

        string md = Export(a.Id, "markdown");
        Eq("see [\\[Beta\\]](<Beta_One.md>) and nothing", File.ReadAllText(md), "Markdown: a link to the other note's export (K7 A)");
        Eq("Beta_One.md", Path.GetFileName(Export(b.Id, "markdown")), "the other note exports under that name");
        Eq("<p>see <a href=\"Beta_One.html\">[Beta]</a> and nothing</p>", File.ReadAllText(Export(a.Id, "html")), "HTML: a link");
        Eq("see [Beta] and nothing", File.ReadAllText(Export(a.Id, "plain")), "plain text: the text only");

        Ok(s.Notes.Rename(b.Id, "Beta Two"), "rename Beta");
        Eq("see [\\[Beta\\]](<Beta Two.md>) and nothing", File.ReadAllText(Export(a.Id, "markdown")), "a rename is a new export, not the old one from the cache");
    }

    private static void WS61ExtractRestart()
    {
        string b = NewDir("base"), t = NewDir("temp");
        ProjectId project;
        RunId run;
        using (var first = Ok(WorkspaceService.Open(b, t, TheClock, AddOcr), "open"))
        {
            SourceInfo source;
            (project, _, source, _) = E2EProject(first);
            run = Ok(first.Extraction.Start(new ExtractRequest(source.Id, ExtractMode.Auto)), "start").Id;
        }   // Leaf is closed before the worker did anything

        using var s = Ok(WorkspaceService.Open(b, t, TheClock, AddOcr), "open again");
        True(Ok(s.Workflows.Runs(project), "runs").Any(r => r.Id == run), "the run is still there after a restart");
        Ok(s.Worker.Disable(project), "the worker is turned off");
        True(Ok(s.Worker.Enable(project), "and on again").Enabled, "on");
        using var driver = new Driver(s);
        driver.RunAll(project);
        Eq(1, driver.Runs, "the node ran once");
        var done = Ok(s.Extraction.ApproveAll(run), "全部核准");
        Eq("completed", done.State, "the run completed after the restart");
        Eq(3, Ok(s.Extraction.Results(run), "results").Pages.Count, "its three pages");
    }

    private static void WS62ExtractHandoff()
    {
        var (s, _) = OpenWithOcr();
        using var service = s;
        var (project, _, source, _) = E2EProject(s);
        var run = Ok(s.Extraction.Start(new ExtractRequest(source.Id, ExtractMode.Ocr, 1, 2, "eng")), "OCR pages 1-2");
        using var driver = new Driver(s);
        driver.RunAll(project);
        Ok(s.Extraction.ApproveAll(run.Id), "approve the pictures (the OCR nodes are submitted)");
        var before = Ok(s.Workflows.Detail(run.Id), "before").Run.Nodes.ToDictionary(n => n.NodeId, n => n.Task);

        var handoff = Ok(s.Workflows.Handoff(run.Id), "交出 the run");
        var packet = JsonNode.Parse(handoff.PacketJson)!;
        True(LeafJson.SecretField(packet, "") is null, "the packet has no secret field");
        string lower = handoff.PacketJson.ToLowerInvariant();
        True(!lower.Contains("password", StringComparison.Ordinal) && !lower.Contains("token", StringComparison.Ordinal), "no password or token in it");
        Ok(s.Workflows.Accept(handoff.Id), "接手");
        var after = Ok(s.Workflows.Detail(run.Id), "after").Run.Nodes.ToDictionary(n => n.NodeId, n => n.Task);
        Eq(before["x-render-1"], after["x-render-1"], "a done node is kept (AGENT-04)");
        True(before["x-ocr-1"] != after["x-ocr-1"], "an unfinished node is submitted again");

        driver.RunAll(project);
        Ok(s.Extraction.ApproveAll(run.Id), "approve the text");
        var x = Ok(s.Extraction.Results(run.Id), "results");
        True(x.AllApproved && x.Run.State == "completed", "the run completed after the handoff");

        // 開啟證據: from the note's block to the task that made its text and that node's QA report
        var note = Ok(s.Extraction.InsertIntoNote(run.Id, null, 0, null), "into a note");
        var block = note.Document.Blocks.First(bl => bl.Kind == "paragraph");
        var art = block.ProvenanceRefs!.Single(r => r.StartsWith("artifact:", StringComparison.Ordinal));
        var origin = Ok(s.Extraction.MadeBy(new ArtifactId(Guid.Parse(art["artifact:".Length..]))), "made by")!;
        Eq("x-ocr-1", origin.Node, "the OCR node of page 1");
        Eq(TaskState.Completed, origin.State, "its task completed");
        Eq(run.Id, origin.Run, "in the run");
        True(origin.Qa is not null && File.Exists(Ok(s.OpenArtifact(origin.Qa.Value), "open the QA report")), "its QA report opens");
        Eq(null, Ok(s.Extraction.MadeBy(x.Snapshot), "the snapshot"), "no task made the snapshot");
    }
}
