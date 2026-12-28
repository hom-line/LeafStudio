using System.Text;
using System.Text.Json.Nodes;
using Leaf.Agents;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Search;
using Leaf.Tasks;
using Leaf.Tools;

namespace Leaf.Workspace.Tests;

/// <summary>S6.14 WS51-WS56 (spec J9 A): 擷取文字 → 全部核准 → 插入筆記 → 匯出, with a fake engine and a fake OCR
/// driven like the local worker (claim, then the orchestrator runs the node under the worker's newest role).</summary>
internal static partial class Program
{
    /// <summary>A 1x1 PNG (the artifact store checks the first bytes against the media type).</summary>
    private static readonly byte[] TinyPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    /// <summary>The fake engine's text: page 1 two paragraphs, page 2 empty, page 3 one line.</summary>
    private const string EngineText = "--- page 1 ---\nHello Leaf\n\nSecond paragraph\n--- page 2 ---\n\n--- page 3 ---\nThird page";

    /// <summary>leaf.ocr's manifest as Leaf.Tools.Ocr has it (this test project does not reference the older code).</summary>
    private static ToolManifest OcrManifest()
    {
        var d = Ok(ToolDescriptor.Create("leaf.ocr", "1.0.0", RiskTier.Low, [ToolPermission.Read, ToolPermission.Create], "cpu", Idempotency.Safe, 300), "ocr descriptor");
        return new ToolManifest(d, new InputSchema(1, 1, ["image/png", "image/jpeg"],
            [
                new ParamField("languages", ParamType.Enum, MaxLength: 16, Values: ["eng", "chi_tra", "chi_tra+eng"]),
                new ParamField("layout", ParamType.Enum, MaxLength: 8, Values: ["auto", "column"]),
            ]),
            new OutputSchema(1, ["text/plain"], 16L << 20, ReviewRequired: true), new DataHandling(KeepsLog: true, Cacheable: true), "ocr (test)");
    }

    /// <summary>The page's catalog gets leaf.ocr (never run there).</summary>
    private static void AddOcr(ToolCatalog c) => Ok(c.Register(OcrManifest(), new Fake(_ => ToolOutcome.Fail(LeafErrors.ToolUnavailable, "page"))), "page ocr");

    /// <summary>The page's service with leaf.ocr known (as the shell opens it).</summary>
    private static (WorkspaceService Service, string Base) OpenWithOcr()
    {
        string b = NewDir("base"), t = NewDir("temp");
        return (Ok(WorkspaceService.Open(b, t, TheClock, AddOcr), "open"), b);
    }

    /// <summary>The worker side: its own stores and bus with the fake engine and OCR.</summary>
    private sealed class Driver : IDisposable
    {
        public readonly ProjectRegistry Reg;
        public readonly TaskStore Tasks;
        public readonly Orchestrator Orch;
        public int Runs;

        public Driver(WorkspaceService service)
        {
            Reg = Ok(ProjectRegistry.Open(service.DatabasePath, TheClock), "driver registry");
            var art = Ok(ArtifactStore.Create(Reg, service.BaseFolder), "driver artifacts");
            Tasks = Ok(TaskStore.Create(Reg, art), "driver tasks");
            var notes = Ok(NoteStore.Create(Reg, art, Tasks), "driver notes");
            var search = Ok(SearchIndex.Create(Reg), "driver search");
            var catalog = StandardTools.Catalog(new Fake(r =>
            {
                string op = (string)r.Parameters["operation"]!;
                return op switch
                {
                    "text" => ToolOutcome.Done(new ToolOutput("text.txt", "text/plain", Encoding.UTF8.GetBytes(EngineText))),
                    "render" => ToolOutcome.Done(new ToolOutput("page" + (int)r.Parameters["page"]! + ".png", "image/png", TinyPng)),
                    _ => ToolOutcome.Fail(LeafErrors.ToolInputInvalid, "operation"),
                };
            }));
            Ok(catalog.Register(OcrManifest(), new Fake(r => ToolOutcome.Done(new ToolOutput("ocr.txt", "text/plain",
                Encoding.UTF8.GetBytes("OCR line " + r.Artifacts[0].Info.Id.Value.ToString("N")[..4] + "\n\nOCR second"))))), "driver ocr");
            var bus = Ok(ToolBus.Create(Reg, art, Tasks, notes, search, catalog, Path.Combine(service.BaseFolder, "driver-work")), "driver bus");
            Orch = Ok(Orchestrator.Create(Reg, art, Tasks, bus), "driver orchestrator");
        }

        /// <summary>Claims and runs nodes until none is left (as LocalWorker.Tick does for workflow tasks).</summary>
        public void RunAll(ProjectId project)
        {
            for (int i = 0; i < 200; i++)
            {
                var lease = Ok(Tasks.ClaimNext(WorkerSwitch.Identity, ["cpu", "io"]), "claim");
                if (lease is null) return;
                var role = Ok(Orch.ListProfiles(WorkerSwitch.Identity, project), "roles")
                    .Where(p => WorkerSwitch.IsRoleName(p.Name) && !p.Disabled).OrderByDescending(p => p.CreatedAt).Select(p => (Guid?)p.Id).FirstOrDefault();
                var run = Ok(Orch.RunNode(WorkerSwitch.Identity, lease, role), "run node");
                True(run.Failure is null, "node " + run.NodeId + " ran: " + run.Failure);
                Runs++;
            }
            throw new Failed("the driver did not stop");
        }

        public void Dispose() => Reg.Dispose();
    }

    /// <summary>A project with a read-only folder holding a PDF (registered as a source), and the worker on.</summary>
    private static (ProjectId Project, RootInfo Root, SourceInfo Source, string Pdf) E2EProject(WorkspaceService s)
    {
        var w = Ok(s.CreateWorkspace("E2E"), "workspace");
        var p = Ok(s.CreateProject(w.Id, null, "P"), "project");
        string folder = NewDir("e2e-source");
        string pdf = Path.Combine(folder, "report.pdf");
        File.WriteAllText(pdf, "%PDF-1.4\n% test pdf\n");
        var root = Ok(s.AddFolder(p.Id, folder), "read-only folder");
        var source = Ok(s.RegisterSource(p.Id, root.Id, "report.pdf"), "source");
        Ok(s.Worker.Enable(p.Id), "worker on");
        return (p.Id, root, source, pdf);
    }

    private static void WS51ExtractStart()
    {
        var (s, _) = OpenWithOcr();
        using var service = s;
        var (project, root, source, pdf) = E2EProject(s);
        string sha = Sha(pdf);

        var run = Ok(s.Extraction.Start(new ExtractRequest(source.Id, ExtractMode.Auto)), "start a text run");
        Eq("local-user", run.Owner, "the person owns the run");
        Eq(1, run.Nodes.Count, "text: one node");
        Eq("x-text", run.Nodes[0].NodeId, "the text node");
        True(run.Nodes[0].Task is not null, "its task was submitted");
        var plan = Ok(s.Workflows.Detail(run.Id), "detail").Nodes[0];
        Eq(StandardTools.DspEngine, plan.ToolId, "the engine");

        var again = Ok(s.Extraction.Start(new ExtractRequest(source.Id, ExtractMode.TextLayer)), "a second run");
        var first = Ok(s.Workflows.Detail(run.Id), "first").Nodes[0].Inputs.Single();
        Eq(first, Ok(s.Workflows.Detail(again.Id), "second").Nodes[0].Inputs.Single(), "the snapshot is reused");

        var ocr = Ok(s.Extraction.Start(new ExtractRequest(source.Id, ExtractMode.Ocr, 1, Extraction.MaxOcrPages, "eng")), "OCR of 20 pages");
        Eq(2 * Extraction.MaxOcrPages, ocr.Nodes.Count, "two nodes a page: 40 (Plan.MaxNodes)");
        Eq(40, Plan.MaxNodes, "the plan limit is 40 (J4 A)");
        Code(LeafErrors.FieldType, s.Extraction.Start(new ExtractRequest(source.Id, ExtractMode.Ocr, 1, Extraction.MaxOcrPages + 1)), "21 pages", "pages");
        Code(LeafErrors.FieldType, s.Extraction.Start(new ExtractRequest(source.Id, ExtractMode.Ocr, 3, 2)), "pages backwards", "pages");
        Code(LeafErrors.FieldType, s.Extraction.Start(new ExtractRequest(source.Id, ExtractMode.Ocr, 1, 1, "fra")), "a language not offered", "languages");

        string txt = Path.Combine(root.Path, "notes.txt");
        File.WriteAllText(txt, "plain text");
        var notPdf = Ok(s.RegisterSource(project, root.Id, "notes.txt"), "a text source");
        Code(LeafErrors.ArtifactFormat, s.Extraction.Start(new ExtractRequest(notPdf.Id, ExtractMode.Auto)), "not a PDF", "not_a_pdf");

        File.AppendAllText(pdf, "changed");
        Code(LeafErrors.FileChanged, s.Extraction.Start(new ExtractRequest(source.Id, ExtractMode.Auto)), "the PDF changed since it was registered", "source_changed");
        True(Sha(pdf) != sha, "(the test changed it)");
    }

    private static void WS52ExtractReview()
    {
        var (s, _) = OpenWithOcr();
        using var service = s;
        var (project, _, source, _) = E2EProject(s);
        var run = Ok(s.Extraction.Start(new ExtractRequest(source.Id, ExtractMode.Auto)), "start");
        using var driver = new Driver(s);
        driver.RunAll(project);

        var x = Ok(s.Extraction.Results(run.Id), "results");
        Eq(3, x.Pages.Count, "three pages");
        Eq("Hello Leaf\n\nSecond paragraph", x.Pages[0].Text, "page 1");
        Eq("Third page", x.Pages[2].Text, "page 3");
        Eq("2", string.Join(",", x.EmptyPages), "page 2 has no text: OCR is suggested for it");
        True(!x.AllApproved, "not approved yet");
        Eq(1, x.WaitingReview, "one node waits for a review");
        Eq(source.Id, x.Source!.Id, "the source is known from the snapshot");
        Code(LeafErrors.EvidenceRequired, s.Extraction.InsertIntoNote(run.Id, null, 0, null), "nothing goes into a note before approval", "not_approved");

        var after = Ok(s.Extraction.ApproveAll(run.Id), "全部核准");
        Eq("completed", after.State, "the run is completed");
        Eq("done", after.Nodes[0].Status, "the node is done (its QA report is evidence), not qa_missing");
        True(Ok(s.Extraction.Results(run.Id), "again").AllApproved, "all approved");
    }

    private static void WS53ExtractOcr()
    {
        var (s, _) = OpenWithOcr();
        using var service = s;
        var (project, _, source, _) = E2EProject(s);
        var run = Ok(s.Extraction.Start(new ExtractRequest(source.Id, ExtractMode.Ocr, 2, 3, "chi_tra+eng")), "OCR pages 2-3");
        Eq("x-render-2,x-ocr-2,x-render-3,x-ocr-3", string.Join(",", run.Nodes.Select(n => n.NodeId)), "render and OCR per page");
        using var driver = new Driver(s);
        driver.RunAll(project);
        Eq(2, driver.Runs, "the two pictures were made");
        var first = Ok(s.Extraction.Results(run.Id), "pictures made");
        Eq(2, first.WaitingReview, "both pictures wait for a review");
        True(first.Pages.All(p => p.Text is null), "no text yet");

        Ok(s.Extraction.ApproveAll(run.Id), "approve the pictures");
        var mid = Ok(s.Workflows.Detail(run.Id), "detail").Run;
        True(mid.Nodes.Where(n => n.NodeId.StartsWith("x-ocr-", StringComparison.Ordinal)).All(n => n.Task is not null), "OCR nodes submitted after approval");
        driver.RunAll(project);
        Eq(4, driver.Runs, "the OCR nodes ran");
        Ok(s.Extraction.ApproveAll(run.Id), "approve the text");
        var x = Ok(s.Extraction.Results(run.Id), "results");
        True(x.AllApproved, "all approved");
        Eq("2,3", string.Join(",", x.Pages.Select(p => p.Page)), "pages 2 and 3");
        True(x.Pages.All(p => p.Text!.StartsWith("OCR line", StringComparison.Ordinal)), "the OCR text");
    }

    private static void WS54InsertNote()
    {
        var (s, _) = OpenWithOcr();
        using var service = s;
        var (project, _, source, pdf) = E2EProject(s);
        string sha = Sha(pdf);
        var run = Ok(s.Extraction.Start(new ExtractRequest(source.Id, ExtractMode.Auto)), "start");
        using var driver = new Driver(s);
        driver.RunAll(project);
        Ok(s.Extraction.ApproveAll(run.Id), "approve");
        var x = Ok(s.Extraction.Results(run.Id), "results");

        var note = Ok(s.Extraction.InsertIntoNote(run.Id, null, 0, null), "into a new note");
        Eq("report", note.Title, "titled after the PDF");
        Eq(Lifecycle.Temp, note.Lifecycle, "a new note is temp (J6 A)");
        Eq(1, note.Revision, "one version");
        var kinds = note.Document.Blocks.Select(b => b.Kind + ":" + NoteEditing.Text(b, "text")).ToList();
        Eq("heading:第 1 頁|paragraph:Hello Leaf|paragraph:Second paragraph|heading:第 2 頁|heading:第 3 頁|paragraph:Third page", string.Join("|", kinds), "blocks");
        string src = "source:" + source.Id.Value.ToString("D"), art = "artifact:" + x.Pages[0].Artifact!.Value.Value.ToString("D");
        True(note.Document.Blocks.All(b => b.ProvenanceRefs is { } r && r.Contains(src) && r.Contains(art)), "every block names its source and artifact");

        var other = Ok(s.Notes.Create(project, "Existing", [NoteEditing.Paragraph(null, "mine")]), "an existing note");
        Code(LeafErrors.RevisionConflict, s.Extraction.InsertIntoNote(run.Id, other.Id, other.Revision + 1, null), "an old version is refused");
        var into = Ok(s.Extraction.InsertIntoNote(run.Id, other.Id, other.Revision, null, "Page {0}"), "into the existing note");
        Eq(other.Revision + 1, into.Revision, "one new version");
        Eq("mine", NoteEditing.Text(into.Document.Blocks[0], "text"), "its blocks stay first");
        Eq("Page 1", NoteEditing.Text(into.Document.Blocks[1], "text"), "then the pages");
        Eq(2, Ok(s.Notes.History(other.Id), "history").Count, "the insert can be undone from the history");
        Eq(sha, Sha(pdf), "the PDF was never changed (ART-03)");
    }

    private static void WS55ExportNote()
    {
        var (s, _) = OpenWithOcr();
        using var service = s;
        var (project, readOnly, _, _) = E2EProject(s);
        var note = Ok(s.Notes.Create(project, "My: note", [NoteEditing.Heading(null, "Title", 1), NoteEditing.Paragraph(null, "Body text")]), "a note");
        Eq(0, Ok(s.Extraction.ExportFolders(project), "folders").Count, "no read_write folder yet");
        Code(LeafErrors.RootReadOnly, s.Extraction.ExportNote(note.Id, "markdown", readOnly.Id), "a read-only folder", "root_read_only");
        Code(LeafErrors.FieldType, s.Extraction.ExportNote(note.Id, "rtf", readOnly.Id), "a format not offered (S6.18: docx is offered now)", "format");

        string outDir = NewDir("e2e-out");
        var rw = Ok(s.AddFolder(project, outDir, RootAccess.ReadWrite), "a read_write folder");
        Eq(rw.Id, Ok(s.Extraction.ExportFolders(project), "folders").Single().Id, "offered");
        using var driver = new Driver(s);

        string Export()
        {
            var run = Ok(s.Extraction.ExportNote(note.Id, "markdown", rw.Id), "export");
            for (int i = 0; i < 3; i++)
            {
                driver.RunAll(project);
                Ok(s.Extraction.Continue(run.Id), "continue");
            }
            var r = Ok(s.Extraction.ExportResult(run.Id), "result");
            Eq("completed", r.Run.State, "the export run completed");
            True(r.FullPath is not null && File.Exists(r.FullPath), "the file is there");
            Eq(r.Sha256, Sha(r.FullPath!), "its SHA-256 is the artifact's");
            return r.FullPath!;
        }

        string first = Export();
        Eq("My_ note.md", Path.GetFileName(first), "named after the note");
        Eq("# Title\n\nBody text", File.ReadAllText(first), "the note as Markdown");
        string firstSha = Sha(first);
        string second = Export();
        Eq("My_ note (2).md", Path.GetFileName(second), "a new file, never over the first");
        Eq(firstSha, Sha(first), "the first file is unchanged");
    }

    private static void WS56ReviewAndRole()
    {
        // the QA fix: approving a workflow node on the page gives its QA report as evidence
        var (s, _) = OpenWithOcr();
        using var service = s;
        var (project, _, source, _) = E2EProject(s);
        var run = Ok(s.Extraction.Start(new ExtractRequest(source.Id, ExtractMode.Auto)), "start");
        using (var driver = new Driver(s)) driver.RunAll(project);
        var node = Ok(s.Workflows.Detail(run.Id), "detail").Run.Nodes.Single();
        True(Ok(s.ReviewEvidence(node.Task!.Value), "evidence").Contains(node.Qa!.Value), "the QA report is part of the evidence");
        Ok(s.Review(node.Task!.Value, approve: true), "approve one node on the page");
        Eq("done", Ok(s.Workflows.Detail(run.Id), "after").Run.Nodes.Single().Status, "done, not qa_missing");

        // the role made before leaf.ocr was known is replaced when an extraction starts
        string b = NewDir("base"), t = NewDir("temp");
        ProjectId p2;
        SourceInfo src2;
        using (var plain = Ok(WorkspaceService.Open(b, t, TheClock), "without OCR"))
        {
            (p2, _, src2, _) = E2EProject(plain);
            True(!Ok(plain.Worker.Get(p2), "role").Tools.Contains("leaf.ocr"), "the first role has no OCR");
        }
        using var withOcr = Ok(WorkspaceService.Open(b, t, TheClock, AddOcr), "with OCR");
        Ok(withOcr.Extraction.Start(new ExtractRequest(src2.Id, ExtractMode.Ocr, 1, 1, "eng")), "an OCR run");
        True(Ok(withOcr.Worker.Get(p2), "role").Tools.Contains("leaf.ocr"), "the role now lists OCR");
        Eq(1, Ok(withOcr.Workflows.Profiles(p2), "roles").Count(r => WorkerSwitch.IsRoleName(r.Name) && !r.Disabled), "one enabled role");
        Ok(withOcr.Worker.Disable(p2), "off");
        True(!Ok(withOcr.Worker.Refresh(p2), "refresh when off").Enabled, "refresh changes nothing when off");
        // S6.13's switch could not be turned on again (a disabled role keeps its name): now it makes local-worker-N
        True(Ok(withOcr.Worker.Enable(p2), "on again").Enabled, "the switch turns on again");
        var names = Ok(withOcr.Workflows.Profiles(p2), "roles").Where(r => !r.Disabled).Select(r => r.Name).ToList();
        Eq(1, names.Count, "one enabled role");
        True(WorkerSwitch.IsRoleName(names[0]) && names[0] != WorkerSwitch.RoleName, "a numbered name: " + names[0]);
    }
}
