using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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

/// <summary>S6.9 WS1-WS12 (spec 4.3), S6.10 WS13-WS24, S6.11 WS25-WS34, S6.12 WS35-WS44, S6.14 WS45-WS56, S6.15 WS57-WS62, S6.16 WS63-WS70, S6.17 WS71-WS80, S6.18 WS81-WS86, S6.19 WS87-WS94, S6.38 WS108-WS109, S6.39 WS110, S6.40 WS111, S6.83w WS112-WS117. Usage: Leaf.Workspace.Tests [--repo &lt;root&gt;] [--evidence &lt;folder&gt;]
/// [--only &lt;prefix&gt;]. Prints "WORKSPACE TESTS: n passed, m failed, t total"; exit 0 only when nothing failed.
/// Everything is in one new temporary folder, removed at the end. Error codes are compared as
/// <see cref="LeafErrors"/> objects, never as text.</summary>
internal static partial class Program
{
    private sealed class Failed(string why) : Exception(why);

    private sealed class Clock(DateTimeOffset start) : TimeProvider
    {
        private readonly object _gate = new();
        private DateTimeOffset _now = start;
        public DateTimeOffset Now { get { lock (_gate) return _now; } set { lock (_gate) _now = value; } }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static readonly List<(string Name, bool Pass, string Detail, double Seconds)> Results = [];
    private static readonly JsonObject Timings = [];
    private static string _repo = "", _temp = "";
    private static int _n;

    private static readonly ActorContext Me = WorkspaceService.LocalUser;
    private static readonly ActorContext Bob = ActorContext.Create("bob", ActorType.User).Value;
    private static readonly ActorContext Worker = ActorContext.Create("worker-1", ActorType.ServiceWorker).Value;

    private static int Main(string[] args)
    {
        _repo = Arg(args, "--repo") ?? FindRepo();
        string? evidence = Arg(args, "--evidence"), only = Arg(args, "--only");
        _temp = Path.Combine(Path.GetTempPath(), "LeafStudio-test-projects-workspace-" + Guid.NewGuid().ToString("N")[..10]);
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
            Run("WS1-open", WS1Open);
            Run("WS2-project-tree", WS2Tree);
            Run("WS3-isolation", WS3Isolation);
            Run("WS4-file-list", WS4Files);
            Run("WS5-register-source", WS5Source);
            Run("WS6-open-artifact", WS6OpenArtifact);
            Run("WS7-task-list", WS7Tasks);
            Run("WS8-task-actions", WS8Actions);
            Run("WS9-workflow-handoff", WS9Workflow);
            Run("WS10-read-only-lists", WS10Lists);
            Run("WS11-timings", WS11Timings);
            Run("WS12-source-scan", WS12Source);
            Run("WS13-folder-access", WS13Access);
            Run("WS14-new-folder-and-names", WS14Folder);
            Run("WS15-rename", WS15Rename);
            Run("WS16-copy", WS16Copy);
            Run("WS17-move", WS17Move);
            Run("WS18-links", WS18Links);
            Run("WS19-batch", WS19Batch);
            Run("WS20-changed-outside", WS20External);
            Run("WS21-preview", WS21Preview);
            Run("WS22-search", WS22Search);
            Run("WS23-record", WS23Record);
            Run("WS24-no-delete-no-overwrite", WS24Source);
            Run("WS25-note-open-create", WS25Create);
            Run("WS26-note-save-reopen", WS26Save);
            Run("WS27-note-conflict", WS27Conflict);
            Run("WS28-note-kept-blocks", WS28Kept);
            Run("WS29-note-blocks", WS29Blocks);
            Run("WS30-note-pin", WS30Pin);
            Run("WS31-note-history", WS31History);
            Run("WS32-note-proposals", WS32Proposals);
            Run("WS33-note-images", WS33Images);
            Run("WS34-note-source-scan", WS34Source);
            Run("WS35-workflow-detail", WS35Detail);
            Run("WS36-workflow-trace", WS36Trace);
            Run("WS37-handoff-preview", WS37Preview);
            Run("WS38-handoff-accept", WS38Accept);
            Run("WS39-handoff-refused", WS39Refused);
            Run("WS40-run-cancel", WS40CancelRun);
            Run("WS41-run-restart", WS41Restart);
            Run("WS42-run-advance", WS42Advance);
            Run("WS43-roles", WS43Roles);
            Run("WS44-workflow-source-scan", WS44Source);
            Run("WS45-snapshot-made", WS45Snapshot);
            Run("WS46-snapshot-reused", WS46Snapshot);
            Run("WS47-snapshot-source-changed", WS47Snapshot);
            Run("WS48-snapshot-refused", WS48Snapshot);
            Run("WS49-snapshot-unreadable-and-cleanup", WS49Snapshot);
            Run("WS50-snapshot-source-scan", WS50Snapshot);
            Run("WS51-extract-start", WS51ExtractStart);
            Run("WS52-extract-review", WS52ExtractReview);
            Run("WS53-extract-ocr", WS53ExtractOcr);
            Run("WS54-insert-note", WS54InsertNote);
            Run("WS55-export-note", WS55ExportNote);
            Run("WS56-review-qa-and-role", WS56ReviewAndRole);
            Run("WS57-link-editor-helpers", WS57LinkHelpers);
            Run("WS58-link-save-and-backlinks", WS58LinkSave);
            Run("WS59-link-rename-archived-missing", WS59LinkTargets);
            Run("WS60-link-export", WS60LinkExport);
            Run("WS61-extract-restart", WS61ExtractRestart);
            Run("WS62-extract-handoff-and-evidence", WS62ExtractHandoff);
            Run("WS63-import-decode", WS63ImportDecode);
            Run("WS64-import-text", WS64ImportText);
            Run("WS65-import-markdown", WS65ImportMarkdown);
            Run("WS66-import-csv", WS66ImportCsv);
            Run("WS67-import-limits-and-scan", WS67ImportLimitsAndScan);
            Run("WS68-import-text-into-note", WS68ImportText);
            Run("WS69-import-svg-and-webp", WS69ImportSvgWebp);
            Run("WS70-import-limits-and-source", WS70ImportLimitsAndSource);
            Run("WS71-office-docx-sample", WS71OfficeDocxSample);
            Run("WS72-office-xlsx-sample", WS72OfficeXlsxSample);
            Run("WS73-office-pptx-sample", WS73OfficePptxSample);
            Run("WS74-office-docx-edge", WS74OfficeDocxEdge);
            Run("WS75-office-refused", WS75OfficeRefused);
            Run("WS76-office-limits", WS76OfficeLimits);
            Run("WS77-office-source-scan", WS77OfficeSourceScan);
            Run("WS78-office-word-into-note", WS78OfficeWordIntoNote);
            Run("WS79-office-excel-and-powerpoint", WS79OfficeExcelAndPowerPoint);
            Run("WS80-office-refused", WS80OfficeRefused);
            Run("WS81-export-docx-roundtrip", WS81ExportDocxRoundtrip);
            Run("WS82-export-docx-links-and-text", WS82ExportDocxLinksAndText);
            Run("WS83-export-xlsx-roundtrip", WS83ExportXlsxRoundtrip);
            Run("WS84-export-source-scan", WS84ExportSourceScan);
            Run("WS85-export-word", WS85ExportWord);
            Run("WS86-export-excel", WS86ExportExcel);
            Run("WS87-audio-wav", WS87AudioWav);
            Run("WS88-audio-mp3", WS88AudioMp3);
            Run("WS89-audio-m4a-flac", WS89AudioM4aFlac);
            Run("WS90-audio-refused", WS90AudioRefused);
            Run("WS91-audio-commit", WS91AudioCommit);
            Run("WS92-audio-clip", WS92AudioClip);
            Run("WS93-audio-export-text", WS93AudioExportText);
            Run("WS94-audio-export-office", WS94AudioExportOffice);
            // S6.21 (E2, E4, E10 A): what the 檔案總管 reads from the project catalog
            Run("WS95-explorer-folders", WS95ExplorerFolders);
            Run("WS96-explorer-in-use", WS96ExplorerInUse);
            Run("WS97-explorer-record", WS97ExplorerRecord);
            Run("WS130-vw0a-canvas-record", WS130CanvasRecord);          // VW0a (W7 A)
            Run("WS131-vw0a-build-assets", WS131BuildAssets);          // VW0a part 2 (W1 A)
            Run("WS132-vw0a-leaf-changes", WS132LeafChanges);          // (W2 step 1)
            Run("WS133-vw0a-watcher-changes", WS133WatcherChanges);          // (W2 steps 2, 3, 5)
            Run("WS134-vw0a-no-file-number", WS134NoFileNumber);          // (W2 step 4)
            Run("WS135-vw0a-not-this", WS135NotThis);          // (W2 A)
            Run("WS136-vw0a-references", WS136References);          // (W4, W5 A)
            Run("WS137-vw0a-records-more", WS137RecordsMore);          // (W8 A)
            Run("WS138-vw0b-locate", WS138Locate);          // VW0b (W12 A)
            Run("WS139-vw0b-preview-path", WS139PreviewPath);          // (W9 A)
            Run("WS140-vw2b-find-by-number", WS140FindByNumber);          // VW2b (D14 A)
            // S6.24 (N6 A): cancelling a source registration
            Run("WS98-cancel-source", WS98CancelSource);
            Run("WS99-cancel-then-register", WS99CancelThenRegister);
            Run("WS100-cancel-refused", WS100CancelRefused);
            Run("WS101-cancel-two-projects", WS101CancelTwoProjects);
            Run("WS102-archived-read-only", WS102ArchivedReadOnly);
            Run("WS103-running-task-finishes", WS103RunningTaskFinishes);
            Run("WS104-archived-cancel", WS104ArchivedCancel);
            Run("WS105-chat-plan", WS105ChatPlan);
            Run("WS106-chat-carry", WS106ChatCarry);
            Run("WS107-chat-export", WS107ChatExport);
            Run("WS108-upload-kinds", WS108UploadKinds);
            Run("WS109-upload-store", WS109UploadStore);
            Run("WS110-chat-skills", WS110ChatSkills);
            Run("WS111-chat-workdir", WS111ChatWorkdir);
            // S6.83w (P1-P7, Q1-Q6 A): the project sync between two catalogs
            Run("WS112-transfer-travels", WS112TransferTravels);
            Run("WS113-transfer-folder", WS113TransferFolder);
            Run("WS114-transfer-both-changed", WS114TransferBothChanged);
            Run("WS115-transfer-file-versions", WS115TransferFileVersions);
            Run("WS116-transfer-never-goes", WS116TransferNeverGoes);
            Run("WS117-transfer-busy", WS117TransferBusy);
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
                ["schema"] = "leaf.workspace-tests/1",
                ["results"] = new JsonArray([.. Results.Select(r => (JsonNode)new JsonObject
                    { ["name"] = r.Name, ["pass"] = r.Pass, ["detail"] = r.Detail, ["seconds"] = Math.Round(r.Seconds, 3) })]),
                ["timings_ms"] = Timings.DeepClone(),
            };
            File.WriteAllText(Path.Combine(evidence, "workspace_tests.json"), json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        Console.WriteLine($"WORKSPACE TESTS: {pass} passed, {fail} failed, {Results.Count} total");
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

    private static void Code<T>(LeafError expected, Result<T> r, string what, string? detail = null)
    {
        if (r.Ok) throw new Failed($"{what}: expected {expected.Code}, got OK");
        if (!ReferenceEquals(r.Failure!.Error, expected)) throw new Failed($"{what}: expected {expected.Code}, got {r.Failure}");
        if (detail is not null && r.Failure.Detail != detail) throw new Failed($"{what}: expected detail {detail}, got {r.Failure.Detail}");
    }

    private static string NewDir(string name)
    {
        string dir = Path.Combine(_temp, name + "-" + ++_n);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string Sha(string file) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));

    /// <summary>A directory junction made with cmd's mklink /J (no administrator rights needed), inside the test folder.</summary>
    private static void Junction(string link, string target)
    {
        var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string a in new[] { "/c", "mklink", "/J", link, target }) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        p.WaitForExit(30_000);
        True(p.ExitCode == 0 && Directory.Exists(link), "mklink /J made " + Path.GetFileName(link));
    }

    private static readonly Clock TheClock = new(new DateTimeOffset(2026, 11, 30, 3, 0, 0, TimeSpan.Zero));

    /// <summary>The service on a new base folder (and its temporary folder for opened artifacts).</summary>
    private static (WorkspaceService Service, string Base, string Temp) Open()
    {
        string b = NewDir("base"), t = NewDir("temp");
        return (Ok(WorkspaceService.Open(b, t, TheClock), "open the service"), b, t);
    }

    // ------------------------------------------------------------------ a second connection that makes the data

    private sealed class Fake(Func<ToolRun, ToolOutcome> run) : IToolAdapter
    {
        public ToolOutcome Run(ToolRun r) => run(r);
    }

    /// <summary>The same database through its own stores, as the local person (and a granted worker): it makes what
    /// the page only shows (tasks in each state, a run, a handoff). The page's service never makes these.</summary>
    private sealed class Seed : IDisposable
    {
        public readonly ProjectRegistry Reg;
        public readonly ArtifactStore Art;
        public readonly TaskStore Tasks;
        public readonly NoteStore Notes;
        public readonly Orchestrator Orch;

        public Seed(WorkspaceService service)
        {
            Reg = Ok(ProjectRegistry.Open(service.DatabasePath, TheClock), "seed registry");
            Art = Ok(ArtifactStore.Create(Reg, service.BaseFolder), "seed artifacts");
            Tasks = Ok(TaskStore.Create(Reg, Art), "seed tasks");
            Notes = Ok(NoteStore.Create(Reg, Art, Tasks), "seed notes");
            var search = Ok(SearchIndex.Create(Reg), "seed search");
            var catalog = StandardTools.Catalog();
            var d = Ok(ToolDescriptor.Create("test.extract", "1.0.0", RiskTier.Low, [ToolPermission.Read, ToolPermission.Create], "cpu", Idempotency.Safe, 60), "descriptor");
            var m = new ToolManifest(d, new InputSchema(1, 1, null, []), new OutputSchema(1, ["text/plain"], 1 << 20, false), new DataHandling(), "test tool");
            Ok(catalog.Register(m, new Fake(r => ToolOutcome.Done(new ToolOutput("out.txt", "text/plain",
                Encoding.UTF8.GetBytes("extract(" + Encoding.UTF8.GetString(r.Artifacts[0].Content) + ")"))))), "fake tool");
            var bus = Ok(ToolBus.Create(Reg, Art, Tasks, Notes, search, catalog, Path.Combine(service.BaseFolder, "seed-work")), "seed bus");
            Orch = Ok(Orchestrator.Create(Reg, Art, Tasks, bus), "seed orchestrator");
        }

        public ArtifactInfo Text(ProjectId project, string name, string text)
        {
            var staged = Ok(Art.Stage(Me, project, new StageRequest(name, "text/plain", new MemoryStream(Encoding.UTF8.GetBytes(text)))), "stage " + name);
            return Ok(Art.Finalize(Me, staged.Id, false), "finalize " + name);
        }

        public void GrantWorker(ProjectId project) =>
            Ok(Reg.Grant(Me, project, Worker, GrantAccess.Edit, TheClock.GetUtcNow().AddYears(1)), "grant the worker");

        public TaskInfo NewTask(ProjectId project, string type, Idempotency idem = Idempotency.Safe, int maxAttempts = 3)
        {
            var t = Ok(Tasks.CreateTask(Me, project, new TaskRequest(type, [new StepRequest("test.extract")], idem, MaxAttempts: maxAttempts)), "task " + type);
            return Ok(Tasks.MakeReady(Me, t.Id, t.Revision), "ready " + type);
        }

        public Lease Claim(TaskInfo t) => Ok(Tasks.Claim(Worker, t.Id, Ok(Tasks.GetTask(Me, t.Id), "get").Revision), "claim " + t.TaskType);

        public void Dispose() => Reg.Dispose();
    }
}
