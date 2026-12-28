extern alias leafcore;

using System.Text;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Projects;
using leafcore::Leaf.Agents;
using leafcore::Leaf.Artifacts;
using leafcore::Leaf.Blocks;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Registry;
using leafcore::Leaf.Tasks;
using leafcore::Leaf.Tools;
using leafcore::Leaf.Tools.Engine;
using leafcore::Leaf.Tools.Ocr;
using leafcore::Leaf.Worker;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.14 T361-T370 (spec _handoff/S6_14_FIRST_E2E_SPEC_zh_TW.md J5-J9): the first end-to-end path on the 專案
/// page in the real shell (headless): 擷取文字… on a PDF source, the run done by the page's local worker, 全部核准,
/// 插入筆記…, 來源, 匯出…. The worker gets a fake engine and a fake OCR (T369: the real engine).</summary>
internal static partial class Program
{
    private sealed record S614World(Window Window, ShellViewModel Vm, ProjectsPage Page, ProjectsViewModel Pvm, S69Seed Seed, ProjectInfo P,
        string Pdf, RootInfo Root, List<string> Opened);

    private const string S614Text = "--- page 1 ---\nLeaf page one\n\nSecond paragraph\n--- page 2 ---\n\n--- page 3 ---\nLeaf page three";

    private static readonly byte[] S614Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private sealed class S614Fake(Func<ToolRun, ToolOutcome> run) : IToolAdapter
    {
        public ToolOutcome Run(ToolRun r) => run(r);
    }

    /// <summary>The page's worker: the standard tools with a fake engine (text, render) and a fake OCR; or the real
    /// engine (T369).</summary>
    private static Func<string, LocalWorker?> S614Worker(bool realEngine) => leaf =>
    {
        IToolAdapter engine = realEngine
            ? new EngineTool(Path.Combine(_repo, "engine", "bin", EngineLock.WorkerExe), Path.Combine(_repo, "engine", "engine.lock.json"), NewDir("s614-engine-ws"))
            : new S614Fake(r => (string)r.Parameters["operation"]! switch
            {
                "text" => ToolOutcome.Done(new ToolOutput("text.txt", "text/plain", Encoding.UTF8.GetBytes(S614Text))),
                "render" => ToolOutcome.Done(new ToolOutput("page.png", "image/png", S614Png)),
                _ => ToolOutcome.Fail(LeafErrors.ToolInputInvalid, "operation"),
            });
        var catalog = StandardTools.Catalog(engine);
        if (!catalog.Register(OcrTool.Manifest, new S614Fake(r => ToolOutcome.Done(new ToolOutput("ocr.txt", "text/plain", Encoding.UTF8.GetBytes("OCR words"))))).Ok)
            throw new InvalidOperationException("worker ocr");
        return LocalWorker.Create(leaf, catalog, new WorkerOptions { Poll = TimeSpan.FromMilliseconds(100) }).Value;
    };

    /// <summary>A small valid PDF of three pages (Helvetica text on pages 1 and 3, page 2 empty), made here.</summary>
    private static byte[] S614Pdf()
    {
        string[] texts = ["Leaf page one", "", "Leaf page three"];
        var objects = new List<string> { "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R 5 0 R 7 0 R] /Count 3 >>" };
        for (int i = 0; i < 3; i++)
        {
            int page = 3 + i * 2;
            string stream = texts[i].Length == 0 ? "\n" : "BT /F1 18 Tf 30 100 Td (" + texts[i] + ") Tj ET\n";
            objects.Add("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 160] /Resources << /Font << /F1 9 0 R >> >> /Contents " + (page + 1) + " 0 R >>");
            objects.Add("<< /Length " + Encoding.ASCII.GetByteCount(stream) + " >>\nstream\n" + stream + "endstream");
        }
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        using var memory = new MemoryStream();
        void Write(string s) => memory.Write(Encoding.ASCII.GetBytes(s));
        Write("%PDF-1.4\n");
        var offsets = new List<long>();
        for (int i = 0; i < objects.Count; i++)
        {
            offsets.Add(memory.Position);
            Write((i + 1) + " 0 obj\n" + objects[i] + "\nendobj\n");
        }
        long xref = memory.Position;
        Write("xref\n0 " + (objects.Count + 1) + "\n0000000000 65535 f \n");
        foreach (long offset in offsets) Write(offset.ToString("D10", System.Globalization.CultureInfo.InvariantCulture) + " 00000 n \n");
        Write("trailer\n<< /Size " + (objects.Count + 1) + " /Root 1 0 R >>\nstartxref\n" + xref + "\n%%EOF\n");
        return memory.ToArray();
    }

    /// <summary>The page with project P, a read-only folder with report.pdf registered as a source, and the 來源 tab shown.</summary>
    private static S614World S614Open(bool realEngine = false, bool workerOn = true, string? leafFolder = null)
    {
        string leaf = leafFolder ?? NewDir("s614-leaf");
        var opened = new List<string>();
        var (window, vm, view) = OpenS69(leaf, openInSystem: opened.Add, worker: S614Worker(realEngine));
        var (page, pvm) = ShowProjects(vm, view);
        var seed = new S69Seed(leaf);
        var p = S69Project(page, pvm, seed);
        S69Select(page, ProjectsPage.Names.Tree, S69TreeIndex(pvm, "P"));
        string folder = NewDir("s614-pdf");
        string pdf = Path.Combine(folder, "report.pdf");
        File.WriteAllBytes(pdf, S614Pdf());
        var root = seed.Reg.RegisterRoot(S69Me, p.Id, folder, RootAccess.Read).Value;
        seed.Art.RegisterSource(S69Me, p.Id, root.Id, "report.pdf", "application/pdf");
        Pump(() => pvm.WorkerHere is not null && pvm.Worker?.Status.State == WorkerState.Idle);
        var w = new S614World(window, vm, page, pvm, seed, p, pdf, root, opened);
        if (workerOn) S613On(new S613World(window, vm, page, pvm, seed, p));
        Named<RadioButton>(page, ProjectsPage.Names.TabSources).IsChecked = true;
        pvm.SetTab(1);
        _ = pvm.Refresh();
        Pump(() => !pvm.Busy && pvm.Content?.Sources.Count == 1);
        return w;
    }

    private static void S614Close(S614World w)
    {
        Close(w.Window, w.Vm);
        w.Seed.Dispose();
    }

    private static string S614Zh(string key) => ShellText.Get(ShellText.Zh, key);

    /// <summary>Selects the PDF in the sources list and opens 擷取文字….</summary>
    private static void S614AskExtract(S614World w)
    {
        int row = w.Pvm.Content!.Sources.Select((s, i) => (s, i)).First(x => x.s.Source.RelativePath == "report.pdf").i;
        S69Select(w.Page, ProjectsPage.Names.Sources, row);
        S69Click(w.Page, ExtractPanels.Names.Extract);
        Pump(() => w.Pvm.ExtractAsking == ExtractAsk.Extract);
    }

    /// <summary>擷取文字… → 開始擷取 with the mode chosen (OCR: pages and language).</summary>
    private static RunInfo S614Extract(S614World w, ExtractMode mode = ExtractMode.Auto, int first = 1, int last = 1)
    {
        S614AskExtract(w);
        Named<ComboBox>(w.Page, ExtractPanels.Names.ExtractMode).SelectedIndex = mode switch { ExtractMode.Auto => 0, ExtractMode.TextLayer => 1, _ => 2 };
        Named<NumericUpDown>(w.Page, ExtractPanels.Names.ExtractFirst).Value = first;
        Named<NumericUpDown>(w.Page, ExtractPanels.Names.ExtractLast).Value = last;
        S69Click(w.Page, ExtractPanels.Names.ExtractGo);
        Pump(() => w.Pvm.Flow is not null && w.Pvm.Tab == ProjectsViewModel.FlowsTab && !w.Pvm.Busy);
        return w.Pvm.Flow!.Run;
    }

    /// <summary>Waits until the run's pages wait for a review (the worker did them).</summary>
    private static void S614WaitReview(S614World w, int count, double seconds = 30) =>
        Pump(() => w.Pvm.Extract is { } x && x.WaitingReview == count && !w.Pvm.Busy, seconds);

    // ------------------------------------------------------------------ T361 擷取文字… and its dialog (J5 A)

    private static void T361ExtractDialog()
    {
        var w = S614Open();
        try
        {
            True(Named<Control>(w.Page, ExtractPanels.Names.Extract).IsVisible, "擷取文字… under the sources");
            True(!Named<Control>(w.Page, ExtractPanels.Names.ExtractPanel).IsVisible, "no dialog yet");
            Named<ListBox>(w.Page, ProjectsPage.Names.Sources).SelectedIndex = -1;
            S69Click(w.Page, ExtractPanels.Names.Extract);
            Eq(S614Zh("projects.extract.need_pdf"), w.Pvm.Message, "nothing chosen: asks for a PDF");
            S614AskExtract(w);
            True(Named<Control>(w.Page, ExtractPanels.Names.ExtractPanel).IsVisible, "the dialog is shown");
            True(S69Text(w.Page, ExtractPanels.Names.ExtractTitle).Contains("report.pdf", StringComparison.Ordinal), "names the PDF");
            Eq(0, Named<ComboBox>(w.Page, ExtractPanels.Names.ExtractMode).SelectedIndex, "自動 by default");
            True(!Named<Control>(w.Page, ExtractPanels.Names.ExtractFirst).IsVisible, "no pages for the text layer");
            Named<ComboBox>(w.Page, ExtractPanels.Names.ExtractMode).SelectedIndex = 2;
            Pump(() => true);
            True(Named<Control>(w.Page, ExtractPanels.Names.ExtractFirst).IsVisible && Named<Control>(w.Page, ExtractPanels.Names.ExtractLanguages).IsVisible,
                "OCR: pages and languages");
            Eq("chi_tra+eng", Named<ComboBox>(w.Page, ExtractPanels.Names.ExtractLanguages).SelectedItem as string, "繁中+英 by default");
            True(!Named<Control>(w.Page, ExtractPanels.Names.ExtractWorker).IsVisible, "the worker is on: no warning");
            S69Click(w.Page, ExtractPanels.Names.ExtractCancel);
            True(!Named<Control>(w.Page, ExtractPanels.Names.ExtractPanel).IsVisible, "取消 closes it");
            Eq(0, w.Seed.Orch.ListRuns(S69Me, w.P.Id).Value.Count, "nothing started");
        }
        finally { S614Close(w); }
    }

    // ------------------------------------------------------------------ T362 the worker is off: the run waits (J5 A)

    private static void T362ExtractQueued()
    {
        var w = S614Open(workerOn: false);
        try
        {
            S614AskExtract(w);
            True(Named<Control>(w.Page, ExtractPanels.Names.ExtractWorker).IsVisible, "says the worker is off");
            Eq(S614Zh("projects.extract.worker_off"), S69Text(w.Page, ExtractPanels.Names.ExtractWorker), "the words");
            S69Click(w.Page, ExtractPanels.Names.ExtractGo);
            Pump(() => w.Pvm.Flow is not null && !w.Pvm.Busy);
            Eq(S614Zh("projects.extract.done.queued"), w.Pvm.Message, "queued");
            Eq(ProjectsViewModel.FlowsTab, w.Pvm.Tab, "the 工作流程 tab opened");
            var task = w.Pvm.Flow!.Run.Nodes.Single().Task!.Value;
            Thread.Sleep(600);
            Pump(() => true);
            Eq(TaskState.Ready, w.Seed.Tasks.GetTask(S69Me, task).Value.State, "waits: the worker is off here");
            Eq(WorkspaceService.LocalUser.ActorId, w.Pvm.Flow!.Run.Owner, "the person owns the run");
        }
        finally { S614Close(w); }
    }

    // ------------------------------------------------------------------ T363 看結果 and 全部核准 (J6 A)

    private static void T363ExtractReview()
    {
        var w = S614Open();
        try
        {
            S614Extract(w);
            Eq(S614Zh("projects.extract.done.started"), w.Pvm.Message, "started");
            S614WaitReview(w, 1);
            True(Named<Control>(w.Page, ExtractPanels.Names.Results).IsVisible, "the pages above the run");
            string head = S69Text(w.Page, ExtractPanels.Names.ResultsHead);
            True(head.Contains("report.pdf", StringComparison.Ordinal) && head.Contains("3 頁", StringComparison.Ordinal), "the PDF and its pages: " + head);
            True(head.Contains("第 2 頁沒有文字層", StringComparison.Ordinal), "OCR is suggested for page 2: " + head);
            True(S69Text(w.Page, ExtractPanels.Names.ResultsText).Contains("Leaf page one", StringComparison.Ordinal), "the text shown");
            True(!Named<Control>(w.Page, ExtractPanels.Names.Insert).IsVisible, "no 插入筆記 before approval");
            S69Click(w.Page, ExtractPanels.Names.ApproveAll);
            Pump(() => w.Pvm.Extract is { AllApproved: true } && !w.Pvm.Busy);
            Eq(S614Zh("projects.extract.done.approved"), w.Pvm.Message, "approved");
            Eq("completed", w.Pvm.Flow!.Run.State, "the run is completed");
            True(Named<Control>(w.Page, ExtractPanels.Names.Insert).IsVisible, "插入筆記… now");
            True(!Named<Control>(w.Page, ExtractPanels.Names.ApproveAll).IsVisible, "nothing left to approve");
        }
        finally { S614Close(w); }
    }

    /// <summary>An approved extraction, ready for 插入筆記….</summary>
    private static void S614Approved(S614World w)
    {
        S614Extract(w);
        S614WaitReview(w, 1);
        S69Click(w.Page, ExtractPanels.Names.ApproveAll);
        Pump(() => w.Pvm.Extract is { AllApproved: true } && !w.Pvm.Busy);
    }

    /// <summary>插入筆記… into a new note (its default title), and waits for it to open.</summary>
    private static NoteInfo S614Insert(S614World w)
    {
        S69Click(w.Page, ExtractPanels.Names.Insert);
        Pump(() => w.Pvm.ExtractAsking == ExtractAsk.Insert);
        S69Click(w.Page, ExtractPanels.Names.InsertGo);
        Pump(() => w.Pvm.OpenNote is not null && w.Pvm.Tab == 2 && !w.Pvm.Busy);
        return w.Pvm.OpenNote!;
    }

    // ------------------------------------------------------------------ T364 插入筆記… (J6 A)

    private static void T364InsertNote()
    {
        var w = S614Open();
        try
        {
            S614Approved(w);
            S69Click(w.Page, ExtractPanels.Names.Insert);
            Pump(() => w.Pvm.ExtractAsking == ExtractAsk.Insert);
            True(Named<Control>(w.Page, ExtractPanels.Names.InsertPanel).IsVisible, "asks where");
            Eq(S614Zh("projects.extract.insert.new"), (Named<ComboBox>(w.Page, ExtractPanels.Names.InsertNotes).SelectedItem as InsertChoice)?.Text, "a new note first");
            Eq("report", Named<TextBox>(w.Page, ExtractPanels.Names.InsertTitle).Text, "titled after the PDF");
            S69Click(w.Page, ExtractPanels.Names.InsertGo);
            Pump(() => w.Pvm.OpenNote is not null && w.Pvm.Tab == 2 && !w.Pvm.Busy);
            var note = w.Pvm.OpenNote!;
            Eq("report", note.Title, "the new note");
            Eq(S614Zh("projects.extract.done.inserted"), w.Pvm.Message, "inserted");
            var texts = w.Pvm.NoteBlocks.Select(b => b.Kind + ":" + b.Text).ToList();
            Eq("heading:第 1 頁|paragraph:Leaf page one|paragraph:Second paragraph|heading:第 2 頁|heading:第 3 頁|paragraph:Leaf page three",
                string.Join("|", texts), "the pages as blocks");
            True(note.Lifecycle == leafcore::Leaf.Blocks.Lifecycle.Temp, "a new note is temp until 固定");
            True(w.Pvm.Content!.Notes.Any(n => n.Id == note.Id), "listed with the project's notes");
        }
        finally { S614Close(w); }
    }

    // ------------------------------------------------------------------ T365 來源 (J7 A)

    private static void T365Provenance()
    {
        var w = S614Open();
        try
        {
            S614Approved(w);
            S614Insert(w);
            w.Page.Editor.ShowAll();
            Pump(() => true);
            string button = NoteEditorView.Names.Block(0) + "Source";
            True(Named<Control>(w.Page, button).IsVisible, "the block shows 來源");
            True(w.Page.Editor.GetVisualDescendants().OfType<Control>().Any(c => c.Name == NoteEditorView.Names.Block(0) + "Copy"), "its other commands are still made");
            S69Click(w.Page, button);
            Pump(() => w.Pvm.ProvenanceText is not null);
            True(Named<Control>(w.Page, ExtractPanels.Names.Provenance).IsVisible, "the source is shown");
            string text = S69Text(w.Page, ExtractPanels.Names.ProvenanceText);
            True(text.Contains("report.pdf", StringComparison.Ordinal) && text.Contains("第 1 版", StringComparison.Ordinal), "file and version: " + text);
            True(text.Contains("text.txt", StringComparison.Ordinal), "and the artifact: " + text);
            S69Click(w.Page, ExtractPanels.Names.ProvenanceSource);
            Pump(() => w.Opened.Count > 0);
            Eq(Path.GetFullPath(w.Pdf), Path.GetFullPath(w.Opened[^1]), "打開來源 opens the PDF itself");
            S69Click(w.Page, ExtractPanels.Names.ProvenanceClose);
            True(!Named<Control>(w.Page, ExtractPanels.Names.Provenance).IsVisible, "關閉");
        }
        finally { S614Close(w); }
    }

    // ------------------------------------------------------------------ T366 匯出 needs a writable folder (J8 A)

    private static void T366ExportNoFolder()
    {
        var w = S614Open();
        try
        {
            S614Approved(w);
            S614Insert(w);
            True(Named<Control>(w.Page, ExtractPanels.Names.Export).IsVisible, "匯出… under the editor");
            S69Click(w.Page, ExtractPanels.Names.Export);
            Eq(S614Zh("projects.export.no_folder"), w.Pvm.Message, "says why");
            True(!Named<Control>(w.Page, ExtractPanels.Names.ExportPanel).IsVisible, "no export dialog");
            Eq(1, w.Seed.Orch.ListRuns(S69Me, w.P.Id).Value.Count, "no export run");
        }
        finally { S614Close(w); }
    }

    // ------------------------------------------------------------------ T367 匯出… (J8 A, ART-03)

    private static void T367Export()
    {
        var w = S614Open();
        try
        {
            S614Approved(w);
            S614Insert(w);
            string outDir = NewDir("s614-out");
            File.WriteAllText(Path.Combine(outDir, "report.md"), "already here");
            w.Seed.Reg.RegisterRoot(S69Me, w.P.Id, outDir, RootAccess.ReadWrite);
            S69Click(w.Page, ExtractPanels.Names.Export);
            Pump(() => w.Pvm.ExtractAsking == ExtractAsk.Export);
            True(Named<Control>(w.Page, ExtractPanels.Names.ExportPanel).IsVisible, "the export dialog");
            Eq(outDir, (Named<ComboBox>(w.Page, ExtractPanels.Names.ExportRoots).SelectedItem as RootInfo)?.Path, "the writable folder");
            S69Click(w.Page, ExtractPanels.Names.ExportGo);
            Eq(S614Zh("projects.export.done.started"), w.Pvm.Message, "started");
            Pump(() => w.Pvm.Exported is not null, 40);
            string file = w.Pvm.Exported!.FullPath!;
            Eq("report (2).md", Path.GetFileName(file), "a new file next to the old one");
            Eq("already here", File.ReadAllText(Path.Combine(outDir, "report.md")), "the old file is untouched");
            string md = File.ReadAllText(file);
            True(md.StartsWith("## 第 1 頁\n\nLeaf page one", StringComparison.Ordinal), "the note as Markdown: " + md);
            Eq(w.Pvm.Exported.Sha256, Sha(file).ToLowerInvariant(), "the file is the artifact (ART-03)");
            True(w.Pvm.Message.Contains(file, StringComparison.Ordinal), "says where");
            S69Click(w.Page, ExtractPanels.Names.ExportOpen);
            Eq(outDir, w.Opened[^1], "打開資料夾");
        }
        finally { S614Close(w); }
    }

    // ------------------------------------------------------------------ T368 OCR: pictures, then text (J3, J4 A)

    private static void T368ExtractOcr()
    {
        var w = S614Open();
        try
        {
            var run = S614Extract(w, ExtractMode.Ocr, 1, 2);
            Eq("x-render-1,x-ocr-1,x-render-2,x-ocr-2", string.Join(",", run.Nodes.Select(n => n.NodeId)), "a picture and OCR per page");
            S614WaitReview(w, 2);
            True(S69Text(w.Page, ExtractPanels.Names.ResultsText).Contains(S614Zh("projects.extract.page_waiting"), StringComparison.Ordinal), "no text yet");
            S69Click(w.Page, ExtractPanels.Names.ApproveAll);
            S614WaitReview(w, 2);
            S69Click(w.Page, ExtractPanels.Names.ApproveAll);
            Pump(() => w.Pvm.Extract is { AllApproved: true } && !w.Pvm.Busy);
            True(w.Pvm.Extract!.Pages.All(p => p.Text == "OCR words"), "the OCR text");
            var role = w.Seed.Orch.ListProfiles(S69Me, w.P.Id).Value.Where(r => WorkerSwitch.IsRoleName(r.Name) && !r.Disabled).Single();
            True(role.Tools.Contains(OcrTool.Id), "the worker's role lists OCR");
        }
        finally { S614Close(w); }
    }

    // ------------------------------------------------------------------ T369 the whole path with the real engine (J9 A)

    private static void T369EndToEnd()
    {
        var w = S614Open(realEngine: true);
        try
        {
            string before = Sha(w.Pdf);
            S614Extract(w);
            S614WaitReview(w, 1, 120);
            var x = w.Pvm.Extract!;
            Eq(3, x.Pages.Count, "the engine read three pages");
            True(x.Pages[0].Text!.Contains("Leaf page one", StringComparison.Ordinal), "page 1 by the engine: " + x.Pages[0].Text);
            True(x.Pages[2].Text!.Contains("Leaf page three", StringComparison.Ordinal), "page 3 by the engine");
            Eq("2", string.Join(",", x.EmptyPages), "page 2 has no text");
            S69Click(w.Page, ExtractPanels.Names.ApproveAll);
            Pump(() => w.Pvm.Extract is { AllApproved: true } && !w.Pvm.Busy);
            var note = S614Insert(w);
            S69Click(w.Page, NoteEditorView.Names.Pin);
            Pump(() => w.Pvm.OpenNote?.Lifecycle == leafcore::Leaf.Blocks.Lifecycle.Pinned && !w.Pvm.Busy);
            string outDir = NewDir("s614-e2e-out");
            w.Seed.Reg.RegisterRoot(S69Me, w.P.Id, outDir, RootAccess.ReadWrite);
            S69Click(w.Page, ExtractPanels.Names.Export);
            Pump(() => w.Pvm.ExtractAsking == ExtractAsk.Export);
            S69Click(w.Page, ExtractPanels.Names.ExportGo);
            Pump(() => w.Pvm.Exported is not null, 60);
            string md = File.ReadAllText(w.Pvm.Exported!.FullPath!);
            True(md.Contains("Leaf page one", StringComparison.Ordinal) && md.Contains("Leaf page three", StringComparison.Ordinal), "exported: " + md);
            Eq(before, Sha(w.Pdf), "the PDF was never changed (ART-03)");
            var calls = w.Seed.Bus.ListCalls(S69Me, w.P.Id).Value;
            True(calls.Any(c => c.ToolId == StandardTools.DspEngine && c.WorkerId == LocalWorker.Identity.ActorId && c.Outcome == "succeeded"), "the engine call is recorded");
            True(calls.Any(c => c.ToolId == StandardTools.ArtifactExport && c.Outcome == "succeeded"), "the export call is recorded");
            _ = note;
        }
        finally { S614Close(w); }
    }

    // ------------------------------------------------------------------ T370 English, and the source scan

    private static void T370EnglishAndSource()
    {
        foreach (string key in new[] { "projects.extract", "projects.extract.approve_all", "projects.extract.insert", "projects.export", "projects.prov.button",
                     "projects.extract.worker_off", "projects.export.no_folder", "projects.error.field_type" })
        {
            string zh = ShellText.Get(ShellText.Zh, key), en = ShellText.Get(ShellText.En, key);
            True(zh != key && en != key && zh != en, "both languages: " + key);
        }
        string ui = string.Join("\n", new[] { "ProjectsViewModel.Extract.cs", "ExtractPanels.cs" }
            .Select(f => File.ReadAllText(Path.Combine(_repo, "app", "Dsp.UI", "Projects", f))));
        foreach (string word in new[] { ".Submit(", ".RunNode(", ".RunStep(", ".ClaimNext(", "Http" + "Client", "Process" + ".Start", "File.Delete", "File.Write" })
            True(!ui.Contains(word, StringComparison.Ordinal), "the page makes and runs nothing itself (" + word + ")");
        True(ui.Contains("Task.Run(() => s.Extraction.ContinueAll(id))", StringComparison.Ordinal), "the database is read off the UI thread");
    }

    // ------------------------------------------------------------------ --seed-e2e <folder> (J9 A)

    /// <summary>A demo folder for the user's own check: as <see cref="SeedWorkflow"/>, its <c>leaf</c> folder gets
    /// project 端到端示範 with a read-only folder <c>pdf</c> (report.pdf, three pages, registered as a source) and a
    /// read_write folder <c>out</c>. Open it with <c>DSP_SHELL_DATA=&lt;folder&gt;</c>.</summary>
    private static int SeedE2E(string folder)
    {
        if (!Path.IsPathFullyQualified(folder))
        {
            Console.Error.WriteLine("--seed-e2e needs a full path.");
            return 2;
        }
        string full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar);
        foreach (string guarded in new[]
                 {
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Leaf"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DuplexScanPDF"),
                     // S6.20 (R5 A): the Leaf Studio folders
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Leaf Studio"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Leaf Studio"),
                 })
        {
            string g = Path.GetFullPath(guarded).TrimEnd(Path.DirectorySeparatorChar);
            if (full.Equals(g, StringComparison.OrdinalIgnoreCase) || full.StartsWith(g + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || g.StartsWith(full + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine("--seed-e2e refuses the real user data folder: " + guarded);
                return 2;
            }
        }
        if (File.Exists(full) || (Directory.Exists(full) && Directory.EnumerateFileSystemEntries(full).Any()))
        {
            Console.Error.WriteLine("--seed-e2e needs a new or empty folder: " + full);
            return 2;
        }
        string leaf = Path.Combine(full, "leaf"), temp = Path.Combine(full, "temp"), pdfDir = Path.Combine(full, "pdf"), outDir = Path.Combine(full, "out");
        foreach (string d in new[] { leaf, temp, pdfDir, outDir }) Directory.CreateDirectory(d);
        File.WriteAllBytes(Path.Combine(pdfDir, "report.pdf"), S614Pdf());
        // S6.16 (U10 A): one file of each first-round kind for 插入檔案…
        File.WriteAllText(Path.Combine(pdfDir, "說明.md"), "# 示範\n\n這是一段文字。\n\n- 第一項\n- 第二項\n\n| 欄 A | 欄 B |\n|---|---|\n| 1 | 2 |\n");
        File.WriteAllText(Path.Combine(pdfDir, "清單.csv"), "品名,數量\n筆,2\n\"紙, A4\",500\n");
        File.WriteAllText(Path.Combine(pdfDir, "圖.svg"),
            "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"120\" height=\"60\"><rect width=\"120\" height=\"60\" fill=\"#3a3\"/></svg>");
        // S6.17 (O9 A): the Word, Excel and PowerPoint files Office 16 made for the tests
        string office = Path.Combine(FindRepo(), "tests", "fixtures", "office");
        foreach (var (from, to) in new[] { ("sample.docx", "報告.docx"), ("sample.xlsx", "表格.xlsx"), ("sample.pptx", "簡報.pptx") })
            if (File.Exists(Path.Combine(office, from))) File.Copy(Path.Combine(office, from), Path.Combine(pdfDir, to));
        using (var service = WorkspaceService.Open(leaf, temp).Value)
        {
            var ws = service.CreateWorkspace("示範").Value;
            var project = service.CreateProject(ws.Id, null, "端到端示範").Value.Id;
            var root = service.AddFolder(project, pdfDir).Value;
            service.RegisterSource(project, root.Id, "report.pdf");
            service.AddFolder(project, outDir, RootAccess.ReadWrite);
            // S6.15 (K9 A): two notes that link to each other
            var first = service.Notes.Create(project, "連結示範一", [NoteEditing.Paragraph(null, "請看連結示範二。")]).Value;
            var second = service.Notes.Create(project, "連結示範二", [NoteEditing.Paragraph(null, "回到連結示範一。")]).Value;
            foreach (var (note, target) in new[] { (first, second), (second, first) })
            {
                var block = note.Document.Blocks[0];
                string text = NoteEditing.Text(block, "text");
                int at = text.IndexOf(target.Title, StringComparison.Ordinal);
                service.Notes.Save(note.Id, note.Revision, [NoteEditing.WithLinks(block, text, [new TextLink(at, at + target.Title.Length, target.Id)])]);
            }
        }
        Console.WriteLine("Made the demo Leaf folder: " + leaf);
        Console.WriteLine("Open the app with DSP_SHELL_DATA set to: " + full);
        return 0;
    }
}
