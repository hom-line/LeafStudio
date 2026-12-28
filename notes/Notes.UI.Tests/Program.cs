// NC N1 tests (PLAN_NOTES_CENTER 5, N1 acceptance): the real "所有筆記" screen and the read-only detail page in
// Avalonia's headless platform. Prints one line per test and a summary; with --evidence <dir> also writes
// results.txt, measurements.json and screenshots there (CLAUDE.md rule 5). Everything here is automated, so the
// screen itself still needs the user's own look: at most AUTOMATED_PASS_ONLY (CLAUDE.md section 2).
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Threading;
using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Links;
using DuplexScanPDF.Notes.UI;
using DuplexScanPDF.Notes.UI.Controls;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Notes.UI.Views;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.UI.Tests;

internal static partial class Program
{
    private static readonly List<(string Name, string Result, string Detail)> Results = [];
    private static readonly Dictionary<string, object> Measurements = [];
    private static string _temp = "", _repo = "";
    private static string? _evidence, _only;
    /// <summary>Longest single stretch of UI-thread work (dispatcher jobs, layout, render) seen while pumping.</summary>
    private static double _maxUiSlice;

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        if (Arg(args, "--make-corpus") is { } corpusDir)   // for notes\tools\smoke_desktop.ps1
        {
            int n = int.Parse(Arg(args, "--count") ?? "216", System.Globalization.CultureInfo.InvariantCulture);
            Directory.CreateDirectory(corpusDir);
            if (args.Contains("--hub")) MakeHubCorpus(corpusDir, n); else MakeCorpus(corpusDir, n);
            Console.WriteLine($"corpus: {n} notes in {corpusDir}");
            return 0;
        }
        if (Arg(args, "--make-board") is { } boardDir)   // for smoke_desktop.ps1 -Scenario canvas (after --make-corpus)
        {
            string? fixture = Arg(args, "--pdf");
            string? pdf = Path.Combine(boardDir, "講義.pdf");
            if (fixture is not null) File.Copy(fixture, pdf, overwrite: false);
            else if (args.Contains("--test-pdf")) TestPdfs.Write("gen-a5-pages-33.pdf", pdf);          // S6.83i (I1 A): written here
            else pdf = null;
            Console.WriteLine("board: " + MakeBigBoard(boardDir, pdf));
            return 0;
        }
        if (Arg(args, "--make-pdfs") is { } pdfDir)   // for smoke_desktop.ps1 -Scenario pdf-import
        {
            int n = int.Parse(Arg(args, "--count") ?? "200", System.Globalization.CultureInfo.InvariantCulture);
            string? fixtures = Arg(args, "--fixtures");          // S6.83i (I1 A): without it the PDFs are written here
            Directory.CreateDirectory(pdfDir);
            MakePdfFolder(pdfDir, fixtures, n);
            Console.WriteLine($"pdfs: {n} files in {pdfDir}");
            return 0;
        }
        _evidence = Arg(args, "--evidence");
        _only = Arg(args, "--only");   // development: run only the tests whose name starts with this
        _repo = FindRepo();
        _temp = Path.Combine(Path.GetTempPath(), "LeafStudio-test-notes-n1-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_temp);
        // App.Environment is read once at start-up; tests make their own environments afterwards.
        App.Environment = NewEnv([], out _);
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .LogToTrace()
            .SetupWithoutStarting();
        try
        {
            Run("no-avalonia-telemetry", NoTelemetry);
            Run("packages-pinned-12.1.4", PackagesPinned);
            Run("columns-phone-and-desktop", Columns);
            Run("count-filter-sort", CountFilterSort);
            Run("search-parity-localnotesearch", SearchParity);
            Run("invalid-card-and-detail", InvalidCard);
            Run("detail-refuses-changed-file", DetailRefusesChanged);
            Run("backlinks-and-outgoing", Backlinks);
            Run("ui-thread-216-notes", () => UiTiming(216));
            Run("ui-thread-2000-notes", () => UiTiming(2000));
            Run("screenshots", Screenshots);
            Run("pdf-import-flow", PdfImportFlow);
            Run("pdf-import-no-engine", PdfImportNoEngine);
            Run("pdf-import-source-folders", PdfImportFolders);
            Run("pdf-import-200-pdfs-timing", PdfImportTiming);
            Run("pdf-import-screenshots", PdfImportScreenshots);
            Run("graph-open-select-filter", GraphOpenSelectFilter);
            Run("graph-over-limit", GraphOverLimit);
            Run("graph-2000-notes-timing", GraphTiming);
            Run("graph-screenshots", GraphScreenshots);
            Run("edit-link-suggest-save", EditLinkSuggestSave);
            Run("edit-ambiguous-id-and-create", EditAmbiguousAndCreate);
            Run("edit-refusals", EditRefusalsUi);
            Run("conflict-copy-ui-messages", ConflictCopyUiMessages);
            Run("restore-conflict-ui-messages", RestoreConflictUiMessages);
            Run("q18-hf3-restore-async-live-ui-flow", RestoreAsyncLiveUiFlowTest);
            Run("rename-dialog-apply-restore", RenameDialogFlow);
            Run("link-edit-2000-notes-timing", LinkEditTiming);
            Run("edit-screenshots", EditScreenshots);
            Run("canvas-board-list-new-open", CanvasBoardList);
            Run("canvas-edit-save-reopen", CanvasEditSaveReopen);
            Run("canvas-source-states", CanvasSourceStates);
            Run("canvas-export-readonly-preview", CanvasExportReadOnly);
            Run("canvas-leave-unsaved", CanvasLeaveUnsaved);
            Run("canvas-500-cards-timing", CanvasTiming);
            Run("canvas-screenshots", CanvasScreenshots);
            Run("canvas-pdf-list-errors", CanvasPdfListErrors);
        }
        finally
        {
            try { Directory.Delete(_temp, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        int pass = Results.Count(r => r.Result == "PASS"), fail = Results.Count(r => r.Result == "FAIL");
        string summary = $"NOTES UI N1+N2+N3+N4+N5: {pass} PASS, {fail} FAIL (automated only)";
        Console.WriteLine(summary);
        if (_evidence is not null)
        {
            Directory.CreateDirectory(_evidence);
            File.WriteAllLines(Path.Combine(_evidence, "results.txt"),
                Results.Select(r => $"{r.Result}\t{r.Name}\t{r.Detail}").Append(summary), Encoding.UTF8);
            File.WriteAllText(Path.Combine(_evidence, "measurements.json"),
                JsonSerializer.Serialize(Measurements, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
        }
        return fail == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ runner
    private static void Run(string name, Action test)
    {
        if (_only is not null && !name.StartsWith(_only, StringComparison.Ordinal)) return;
        var sw = Stopwatch.StartNew();
        try
        {
            test();
            Results.Add((name, "PASS", $"{sw.Elapsed.TotalSeconds:0.000}s"));
            Console.WriteLine($"PASS {name} ({sw.Elapsed.TotalSeconds:0.000}s)");
        }
        catch (Exception ex)
        {
            Results.Add((name, "FAIL", ex.GetType().Name + ": " + ex.Message.Replace('\n', ' ')));
            Console.WriteLine($"FAIL {name}: {ex}");
        }
    }

    private static void True(bool condition, string what)
    {
        if (!condition) throw new InvalidOperationException("Expected: " + what);
    }

    private static void Eq<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{what}: expected <{expected}>, got <{actual}>");
    }

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static string FindRepo()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "notes", "Directory.Build.props"))) return d.FullName;
        throw new DirectoryNotFoundException("DuplexScanPDF folder not found above the test program.");
    }

    private static string NewDir(string name)
    {
        string d = Path.Combine(_temp, name + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(d);
        return d;
    }

    /// <summary>Runs UI-thread work until <paramref name="done"/> or the time limit, and records the longest single
    /// slice of UI-thread work (jobs + layout + one render tick), which is what a user would feel as a pause.</summary>
    private static void Pump(Func<bool> done, double seconds = 20)
    {
        var limit = Stopwatch.StartNew();
        while (true)
        {
            var slice = Stopwatch.StartNew();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            _maxUiSlice = Math.Max(_maxUiSlice, slice.Elapsed.TotalSeconds);
            if (done()) return;
            if (limit.Elapsed.TotalSeconds > seconds) throw new TimeoutException("UI did not settle in time.");
            Thread.Sleep(5);
        }
    }

    /// <summary>Pumps for a short quiet period (background search hits arrive in batches).</summary>
    private static void Settle(double seconds)
    {
        var sw = Stopwatch.StartNew();
        Pump(() => sw.Elapsed.TotalSeconds >= seconds, seconds + 5);
    }

    private sealed class FakeRecordings(params Guid[] ids) : IRecordingProbe
    {
        public HashSet<Guid> Ids { get; } = [.. ids];
        public bool HasRecording(Guid documentId) => Ids.Contains(documentId);
    }

    private static NotesEnvironment NewEnv(IReadOnlyList<string> roots, out string data, IRecordingProbe? recordings = null)
    {
        data = NewDir("data");
        var env = new NotesEnvironment
        {
            DataDirectory = data,
            Engine = new EngineHost(null, null, null),   // no engine in UI tests: PDF pictures show their placeholder
            Recordings = recordings ?? new FakeRecordings(),
            LegacyRootsFile = null,
            DefaultRoot = Path.Combine(data, "no-default-root"),
        };
        env.SaveRoots(roots);
        return env;
    }

    private static NoteDocument Note(string title, string? flow = null, DateTimeOffset? modified = null, params string[] texts)
    {
        var layer = new NoteLayer();
        double y = 10;
        foreach (string t in texts) { layer.Elements.Add(new TextElement { Text = t, X = 10, Y = y }); y += 40; }
        return new NoteDocument
        {
            Title = title,
            ModifiedUtc = modified ?? DateTimeOffset.UtcNow,
            Pages = [new NotePage { Name = "1", FlowText = flow, Layers = [layer] }],
        };
    }

    private static string Save(string dir, NoteDocument doc, string? file = null)
    {
        string path = Path.Combine(dir, (file ?? doc.Title) + ".tnote");
        NoteArchive.Save(doc, path);
        return path;
    }

    private static Dictionary<string, string> Hashes(string root) =>
        Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => f, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))), StringComparer.OrdinalIgnoreCase);

    /// <summary>Generated notes with text, ink and [[ ]] links (same seed each run), for timing.</summary>
    private static void MakeCorpus(string root, int count)
    {
        var rnd = new Random(count);
        for (int i = 0; i < count; i++)
        {
            var doc = Note($"筆記 {i:0000}", $"第 {i} 篇。連到 [[筆記 {rnd.Next(count):0000}]]\n" + new string('字', 300),
                DateTimeOffset.UtcNow.AddMinutes(-i), $"文字 {i}");
            var ink = new InkElement();
            for (int k = 0; k < 200; k++) ink.Samples.Add(new InkSample { X = 20 + k, Y = 40 + k % 60, Pressure = 0.5 });
            doc.Pages[0].Layers[0].Elements.Add(ink);
            Save(root, doc);
        }
    }

    /// <summary>N3 rename-sync smoke: "中心筆記" plus <paramref name="count"/> notes that each link to it (page text and a
    /// text box), with some ink, so renaming it rewrites <paramref name="count"/> files.</summary>
    private static void MakeHubCorpus(string root, int count)
    {
        Save(root, Note("中心筆記", "大家都連到這篇。"));
        for (int i = 0; i < count; i++)
        {
            var doc = Note($"週記 {i:000}", $"第 {i} 週，參考 [[中心筆記]]。\n" + new string('字', 200), DateTimeOffset.UtcNow.AddMinutes(-i), $"方塊 [[中心筆記|中心]] {i}");
            var ink = new InkElement();
            for (int k = 0; k < 100; k++) ink.Samples.Add(new InkSample { X = 20 + k, Y = 40 + k % 30, Pressure = 0.5 });
            doc.Pages[0].Layers[0].Elements.Add(ink);
            Save(root, doc);
        }
    }

    /// <summary>The small mixed folder most tests use. Returns the documents by title.</summary>
    private static Dictionary<string, NoteDocument> SmallCorpus(string root)
    {
        var now = DateTimeOffset.UtcNow;
        var meeting = Note("會議紀錄", "討論 [[專案計畫]] 和預算，還有 [[還沒寫的筆記]]。", now.AddDays(-1));
        meeting.Pages[0].Tags = ["工作"];
        var plan = Note("專案計畫", null, now.AddDays(-10), "里程碑 Alpha", "連回 [[會議紀錄]]");
        var shop = Note("購物清單", "牛奶、雞蛋", now.AddHours(-2));
        shop.Pages[0].Name = "週末";
        var hidden = new NoteLayer { IsVisible = false };
        hidden.Elements.Add(new TextElement { Text = "隱藏圖層的秘密字串", X = 5, Y = 5 });
        shop.Pages[0].Layers.Add(hidden);
        var memo = Note("English Memo", "Hello World from the notes centre", now.AddDays(-30));
        var docs = new[] { meeting, plan, shop, memo }.ToDictionary(d => d.Title);
        foreach (var d in docs.Values) Save(root, d);
        File.WriteAllBytes(Path.Combine(root, "壞掉.tnote"), Encoding.UTF8.GetBytes("this is not a zip"));
        return docs;
    }

    private static (Window Window, AllNotesViewModel Vm) Open(NotesEnvironment env, double width, double height)
    {
        var vm = new AllNotesViewModel(env);
        var window = new Window { Width = width, Height = height, Content = new MainView { DataContext = vm } };
        var show = Stopwatch.StartNew();
        window.Show();   // first layout of the whole screen happens here, on the UI thread
        _maxUiSlice = Math.Max(_maxUiSlice, show.Elapsed.TotalSeconds);
        Pump(() => !vm.IsLoading && vm.Entries.Count > 0 || !vm.IsLoading && vm.Roots.Count == 0);
        return (window, vm);
    }

    private static void Close(Window window, AllNotesViewModel vm)
    {
        window.Close();
        vm.Dispose();
        Pump(() => true);
    }

    // ------------------------------------------------------------------ tests
    /// <summary>CLAUDE.md rule 8: Avalonia.BuildServices' statistics target is replaced by an empty one.</summary>
    private static void NoTelemetry()
    {
        string targets = File.ReadAllText(Path.Combine(_repo, "notes", "Directory.Build.targets"));
        True(targets.Contains("<Target Name=\"AvaloniaStats\" />", StringComparison.Ordinal), "empty AvaloniaStats target");
        foreach (string bat in Directory.GetFiles(_repo, "run_notes_*.bat"))
            True(File.ReadAllText(bat).Contains("AVALONIA_TELEMETRY_OPTOUT=1", StringComparison.Ordinal), Path.GetFileName(bat) + " sets AVALONIA_TELEMETRY_OPTOUT=1");
        foreach (string cs in Directory.GetFiles(Path.Combine(_repo, "notes", "Notes.UI"), "*.cs", SearchOption.AllDirectories)
                     .Concat(Directory.GetFiles(Path.Combine(_repo, "notes", "Notes.Desktop"), "*.cs", SearchOption.AllDirectories)))
        {
            if (cs.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || cs.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal)) continue;
            string text = File.ReadAllText(cs);
            foreach (string bad in new[] { "HttpClient", "WebClient", "System.Net.Sockets", "WebRequest" })
                True(!text.Contains(bad, StringComparison.Ordinal), $"{Path.GetFileName(cs)} has no {bad}");
        }
    }

    /// <summary>Every Avalonia package in every lock file is the reviewed 12.1.4.</summary>
    private static void PackagesPinned()
    {
        var locks = Directory.GetFiles(Path.Combine(_repo, "notes"), "packages.lock.json", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)).ToList();
        True(locks.Count >= 3, "lock files for Notes.UI, Notes.Desktop and Notes.UI.Tests");
        int checkedCount = 0;
        foreach (string file in locks)
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(file));
            foreach (var tfm in doc.RootElement.GetProperty("dependencies").EnumerateObject())
                foreach (var pkg in tfm.Value.EnumerateObject())
                {
                    if (!pkg.Name.StartsWith("Avalonia", StringComparison.Ordinal) || pkg.Name == "Avalonia.BuildServices"
                        || pkg.Name.StartsWith("Avalonia.Angle", StringComparison.Ordinal)) continue;
                    if (pkg.Value.TryGetProperty("resolved", out var v))
                    {
                        // S6.83k (the user 2026-12-26): Avalonia.AvaloniaEdit has its own version numbers; it is the
                        // workbench's 12.0.0 (the code boxes notes share with it); every other Avalonia package stays 12.1.4
                        Eq(pkg.Name == "Avalonia.AvaloniaEdit" ? "12.0.0" : "12.1.4", v.GetString(), $"{Path.GetFileName(Path.GetDirectoryName(file))}: {pkg.Name}");
                        checkedCount++;
                    }
                }
        }
        Measurements["avalonia_packages_checked"] = checkedCount;
    }

    /// <summary>PLAN 3.1: two columns at phone width, more as the window widens; rows follow.</summary>
    private static void Columns()
    {
        Eq(2, AllNotesViewModel.ComputeColumns(360), "360 px");
        Eq(2, AllNotesViewModel.ComputeColumns(599), "599 px");
        Eq(2, AllNotesViewModel.ComputeColumns(600), "600 px");
        Eq(4, AllNotesViewModel.ComputeColumns(1100), "1100 px");
        Eq(8, AllNotesViewModel.ComputeColumns(3840), "3840 px");
        string root = NewDir("cols");
        for (int i = 0; i < 9; i++) Save(root, Note($"卡片 {i}", "內容"));
        var env = NewEnv([root], out _);
        var (window, vm) = Open(env, 375, 812);
        try
        {
            Eq(2, vm.Columns, "phone window columns");
            Eq(5, vm.Rows.Count, "9 cards in 2 columns");
            True(vm.Rows.All(r => r.Columns == 2), "each row knows its column count");
            window.Width = 1100;
            Pump(() => vm.Columns != 2);
            True(vm.Columns >= 3, $"desktop window has more than 2 columns (got {vm.Columns})");
            Eq((9 + vm.Columns - 1) / vm.Columns, vm.Rows.Count, "rows after widening");
            Measurements["columns_at_1100"] = vm.Columns;
            window.Width = 375;
            Pump(() => vm.Columns == 2);
        }
        finally { Close(window, vm); }
    }

    private static void CountFilterSort()
    {
        string root = NewDir("filters");
        var docs = SmallCorpus(root);
        var env = NewEnv([root], out _, new FakeRecordings(docs["會議紀錄"].Id));
        var (window, vm) = Open(env, 1100, 760);
        try
        {
            Eq(5, vm.Entries.Count, "entries (4 notes + 1 broken file)");
            Eq("5", vm.CountText, "count text with no filter");
            var count = window.GetVisualDescendantsOfType<TextBlock>().First(t => t.Name == "CountLabel");
            Eq("5", count.Text, "count label on screen");

            vm.SetFilterCommand.Execute("Recording");
            Pump(() => true);
            Eq("1 / 5", vm.CountText, "recording filter count");
            Eq("會議紀錄", vm.VisibleCards.Single().Title, "recording filter card");
            Eq("1 / 5", count.Text, "count label follows the filter");

            vm.SetFilterCommand.Execute("Recent");
            Pump(() => true);
            var now = DateTimeOffset.Now;
            var recent = vm.Entries.Where(e => e.ModifiedUtc is { } m && now - m <= TimeSpan.FromDays(7)).Select(e => e.Path).Order().ToList();
            True(recent.Count > 0 && recent.Count < vm.Entries.Count, $"corpus has recent and old notes ({recent.Count})");
            True(recent.SequenceEqual(vm.VisibleCards.Select(c => c.Entry.Path).Order()), "recent filter = notes changed in 7 days");

            vm.SetFilterCommand.Execute("All");
            vm.SetSortCommand.Execute("Modified");
            Pump(() => true);
            var mod = vm.VisibleCards.Select(c => c.Entry.ModifiedUtc ?? DateTimeOffset.MinValue).ToList();
            True(mod.Zip(mod.Skip(1)).All(p => p.First >= p.Second), "newest first");
            vm.SetSortCommand.Execute("Title");
            Pump(() => true);
            var titles = vm.VisibleCards.Select(c => c.Title).ToList();
            True(titles.SequenceEqual(titles.Order(StringComparer.CurrentCultureIgnoreCase)), "title order");
            Eq(titles[0], vm.Rows[0].Cards[0].Title, "first card on screen follows the sort");
            Eq("標題", vm.SortText, "sort label");
        }
        finally { Close(window, vm); }
    }

    /// <summary>The screen finds a note exactly when test_notes' own LocalNoteSearch has a hit in it
    /// (same fields: title, page name, flow text, tags, text on visible layers; case-insensitive).</summary>
    private static void SearchParity()
    {
        string root = NewDir("search");
        var docs = SmallCorpus(root);
        var env = NewEnv([root], out _);
        var (window, vm) = Open(env, 1100, 760);
        var box = window.GetVisualDescendantsOfType<TextBox>().First(t => t.Name == "SearchBox");
        try
        {
            string[] queries = ["會議", "預算", "工作", "週末", "alpha", "HELLO world", "秘密字串", "牛奶", "不存在的字", "專案計畫", "  記錄  "];
            int compared = 0;
            foreach (string q in queries)
            {
                vm.IsSearchOpen = true;
                box.Text = q;   // through the real text box binding
                Settle(0.6);
                var expected = docs.Values.Where(d => LocalNoteSearch.Find(d, q).Hits.Count > 0).Select(d => d.Title).Order().ToList();
                var actual = vm.VisibleCards.Where(c => c.IsNote).Select(c => c.Title).Order().ToList();
                True(expected.SequenceEqual(actual), $"query '{q}': expected [{string.Join(", ", expected)}], got [{string.Join(", ", actual)}]");
                compared++;
            }
            box.Text = "";
            Settle(0.3);
            Eq("5", vm.CountText, "clearing the search shows everything");
            Measurements["search_queries_compared"] = compared;
        }
        finally { Close(window, vm); }
    }

    private static void InvalidCard()
    {
        string root = NewDir("invalid");
        SmallCorpus(root);
        var before = Hashes(root);
        var env = NewEnv([root], out _);
        var (window, vm) = Open(env, 1100, 760);
        try
        {
            var bad = vm.VisibleCards.Single(c => c.Entry.Path.EndsWith("壞掉.tnote", StringComparison.Ordinal));
            True(bad.IsInvalid, "broken file shows as an invalid card");
            Eq("這個檔案無法讀取，點一下看原因。", bad.PreviewText, "invalid card text");
            Eq("無法讀取", bad.StatusLabel, "list view status in plain words");
            Eq("正常", vm.VisibleCards.First(c => c.IsNote).StatusLabel, "list view status of a good note");
            vm.OpenCardCommand.Execute(bad);
            Pump(() => vm.Detail is { Loading: false });
            True(vm.Detail!.HasProblem && vm.Detail.Problem!.Contains("檔案沒有被修改", StringComparison.Ordinal), "detail explains and says nothing was changed");
            Eq(0, vm.Detail.Pages.Count, "no pages for a broken file");
            True(vm.IsDetailOpen && !vm.IsGridOpen, "detail page shown over the grid");
            vm.Detail.BackCommand.Execute(null);
            Pump(() => true);
            True(!vm.IsDetailOpen, "back returns to the grid");
            var after = Hashes(root);
            True(before.Count == after.Count && before.All(kv => after[kv.Key] == kv.Value), "no file in the notes folder changed");
        }
        finally { Close(window, vm); }
    }

    /// <summary>A note changed after the scan is not shown from stale data: the detail page asks for a rescan.</summary>
    private static void DetailRefusesChanged()
    {
        string root = NewDir("changed");
        var docs = SmallCorpus(root);
        var env = NewEnv([root], out _);
        var (window, vm) = Open(env, 1100, 760);
        try
        {
            var card = vm.VisibleCards.Single(c => c.Title == "購物清單");
            var doc = docs["購物清單"];
            doc.Pages[0].FlowText = "改過的內容";
            Save(root, doc);   // changed behind the screen's back
            vm.OpenCardCommand.Execute(card);
            Pump(() => vm.Detail is { Loading: false });
            True(vm.Detail!.HasProblem && vm.Detail.Problem!.Contains("掃描後被改過", StringComparison.Ordinal), $"refused changed file (problem: {vm.Detail.Problem})");
            Eq(0, vm.Detail.Pages.Count, "no stale pages shown");
            vm.CloseDetailCommand.Execute(null);
            vm.RefreshCommand.Execute(null);
            Pump(() => !vm.IsLoading && vm.VisibleCards.Any(c => c.Title == "購物清單" && c.Entry.Sha256 != card.Entry.Sha256));
            vm.OpenCardCommand.Execute(vm.VisibleCards.Single(c => c.Title == "購物清單"));
            Pump(() => vm.Detail is { Loading: false });
            True(!vm.Detail!.HasProblem, "opens after rescanning");
            Eq("改過的內容", vm.Detail.Pages[0].FlowText, "shows the new text");
        }
        finally { Close(window, vm); }
    }

    private static void Backlinks()
    {
        string root = NewDir("links");
        SmallCorpus(root);
        var env = NewEnv([root], out _);
        var (window, vm) = Open(env, 1100, 760);
        try
        {
            vm.OpenCardCommand.Execute(vm.VisibleCards.Single(c => c.Title == "專案計畫"));
            Pump(() => vm.Detail is { Loading: false } d && d.Pages.All(p => p.Preview is not null));
            var plan = vm.Detail!;
            Eq("會議紀錄", plan.Backlinks.Single().Title, "backlink from 會議紀錄");
            True(plan.Backlinks[0].Context.Contains("[[專案計畫]]", StringComparison.Ordinal), "backlink shows its sentence");
            Eq("反向連結（1）", plan.BacklinksHeading, "backlinks heading");
            Eq("會議紀錄", plan.OutLinks.Single().Title, "outgoing link back");

            plan.OpenLinkCommand.Execute(plan.Backlinks[0]);   // follow the backlink
            Pump(() => vm.Detail is { Loading: false } d && d.Title == "會議紀錄");
            var meeting = vm.Detail!;
            Eq(2, meeting.OutLinks.Count, "two outgoing links");
            var missing = meeting.OutLinks.Single(l => !l.IsResolved);
            Eq("還沒寫的筆記（還沒有這篇筆記）", missing.Display, "unresolved link label");
            True(meeting.OutLinks.Single(l => l.IsResolved).Title == "專案計畫", "resolved link target");
            var detailView = window.GetVisualDescendantsOfType<NoteDetailView>().Single();
            True(detailView.IsVisible, "detail view on screen");
        }
        finally { Close(window, vm); }
    }

    /// <summary>CLAUDE.md rule 6: no UI-thread pause of 1.5 s or more while opening, rescanning, searching,
    /// filtering and resizing with <paramref name="count"/> notes.</summary>
    private static void UiTiming(int count)
    {
        string root = NewDir("timing" + count);
        MakeCorpus(root, count);
        var env = NewEnv([root], out _);
        _maxUiSlice = 0;
        var total = Stopwatch.StartNew();
        var (window, vm) = Open(env, 1100, 760);
        try
        {
            double firstOpen = total.Elapsed.TotalSeconds;
            Eq(count, vm.Entries.Count, "all notes listed");
            Pump(() => vm.VisibleCards.Take(8).All(c => c.Preview is not null || c.HasProblem), 60);
            double openMax = _maxUiSlice;

            _maxUiSlice = 0;
            var second = Stopwatch.StartNew();
            vm.RefreshCommand.Execute(null);
            Pump(() => !vm.IsLoading);
            double rescan = second.Elapsed.TotalSeconds;

            vm.IsSearchOpen = true;
            vm.SearchText = "文字 1";
            Settle(1.5);
            True(vm.VisibleCards.Count > 0, "search finds notes");
            vm.SearchText = "第 7 篇";   // only in flow text: full-text search in the background
            Settle(2.0);
            True(vm.VisibleCards.Any(c => c.Title == "筆記 0007"), "full-text hit arrives");
            vm.SearchText = "";
            vm.SetFilterCommand.Execute("Recent");
            vm.SetSortCommand.Execute("Title");
            vm.SetFilterCommand.Execute("All");
            vm.SetSortCommand.Execute("Modified");
            window.Width = 375; Pump(() => vm.Columns == 2);
            window.Width = 1600; Pump(() => vm.Columns > 2);
            vm.IsListMode = true; Pump(() => true);
            vm.IsListMode = false; Pump(() => true);
            double laterMax = _maxUiSlice;

            double worst = Math.Max(openMax, laterMax);
            Measurements[$"n{count}_first_open_s"] = Math.Round(firstOpen, 3);
            Measurements[$"n{count}_rescan_s"] = Math.Round(rescan, 3);
            Measurements[$"n{count}_max_ui_slice_open_s"] = Math.Round(openMax, 3);
            Measurements[$"n{count}_max_ui_slice_later_s"] = Math.Round(laterMax, 3);
            True(worst < 1.5, $"longest UI-thread slice {worst:0.000}s < 1.5s");
        }
        finally { Close(window, vm); }
    }

    // ------------------------------------------------------------------ N4: 關係圖
    private static Controls.GraphSurface SurfaceOf(Window w) =>
        w.GetVisualDescendantsOfType<Controls.GraphSurface>().First(s => s.IsEffectivelyVisible);

    private static void WaitLayout(GraphViewModel g, double seconds = 60) =>
        Pump(() => g.Scene is { Final: true } && !g.IsBusy, seconds);

    /// <summary>N4 ①②③: ☰ 關係圖 shows every note and link; click a node → its backlinks; local graph 1 layer;
    /// orphans filter; double click opens the note.</summary>
    private static void GraphOpenSelectFilter()
    {
        string root = NewDir("graph");
        var docs = SmallCorpus(root);
        var env = NewEnv([root], out _);
        var (window, vm) = Open(env, 1100, 760);
        try
        {
            True(vm.OpenGraphCommand.CanExecute(null), "☰ 關係圖 enabled");
            vm.OpenGraphCommand.Execute(null);
            var g = vm.Graph ?? throw new InvalidOperationException("graph did not open");
            True(vm.IsGraphOpen && !vm.IsGridOpen, "graph covers the grid");
            WaitLayout(g);
            var reference = Links.LinkGraph.Build(vm.Entries, int.MaxValue);
            Eq(4, g.Scene!.Nodes.Length, "all 4 readable notes drawn (broken file is not a note)");
            True(g.Scene.Nodes.Select(n => n.Id).ToHashSet().SetEquals(reference.Nodes.Select(n => n.Id)), "same notes as the link index");
            Eq(reference.Edges.Select(e => e.From.CompareTo(e.To) < 0 ? (e.From, e.To) : (e.To, e.From)).Distinct().Count(),
               g.Scene.Edges.Length, "one line per linked pair");
            True(g.CountText.Contains("4 篇", StringComparison.Ordinal), "count shown: " + g.CountText);
            Settle(0.2);
            var surface = SurfaceOf(window);
            Eq(4, surface.LastDrawnNodes, "all nodes on screen after fitting");
            // click the "專案計畫" node where it is drawn
            var plan = docs["專案計畫"].Id;
            var at = surface.ScreenPointOf(plan) ?? throw new InvalidOperationException("node not drawn");
            Eq<Guid?>(plan, surface.HitTest(at), "hit test finds the node under its centre");
            g.Select(surface.HitTest(at));
            Pump(() => true);
            Eq("專案計畫", g.SelectedTitle, "selected title");
            True(g.SelectedBacklinks.Select(b => b.Title).SequenceEqual(reference.Backlinks(plan).Select(b => b.Source.Title)), "backlinks = link index");
            True(g.SelectedBacklinks.Any(b => b.Title == "會議紀錄"), "會議紀錄 links to 專案計畫");
            g.Select(surface.HitTest(new Avalonia.Point(2, 2)));
            True(!g.HasSelection, "click on empty space clears the selection");
            g.Select(plan);
            g.ShowLocalCommand.Execute("1");
            WaitLayout(g);
            True(g.IsDepth1, "local mode, 1 layer");
            True(g.Scene!.Nodes.Select(n => n.Id).ToHashSet().SetEquals(reference.Neighborhood(plan, 1).Nodes.Select(n => n.Id)), "local graph = neighbourhood");
            g.ShowAllCommand.Execute(null);
            g.OrphansOnly = true;
            WaitLayout(g);
            True(g.Scene!.Nodes.Select(n => n.Title).ToHashSet().SetEquals(["English Memo", "購物清單"]), "orphans: " + string.Join(",", g.Scene.Nodes.Select(n => n.Title)));
            g.OrphansOnly = false;
            g.RecordingOnly = true;
            WaitLayout(g);
            True(g.Scene!.Nodes.Length == 0 && g.StatusText.Length > 0, "no recordings: empty picture with a message");
            g.RecordingOnly = false;
            WaitLayout(g);
            g.Activate(docs["會議紀錄"].Id);
            Pump(() => vm.Detail is { Loading: false });
            True(!vm.IsGraphOpen && vm.Detail!.Title == "會議紀錄", "double click opens the note");
            // note page → "在關係圖中查看" → the area around that note
            vm.Detail!.ShowInGraphCommand.Execute(null);
            g = vm.Graph ?? throw new InvalidOperationException("graph from note page did not open");
            WaitLayout(g);
            True(g.IsLocal && g.SelectedTitle == "會議紀錄", "opened around the note");
            True(g.Scene!.Nodes.Select(n => n.Id).ToHashSet().SetEquals(reference.Neighborhood(docs["會議紀錄"].Id, 1).Nodes.Select(n => n.Id)), "neighbourhood of the note");
            g.BackCommand.Execute(null);
            Pump(() => !vm.IsGraphOpen);
            True(vm.IsGridOpen, "back to the grid");
        }
        finally { Close(window, vm); }
    }

    /// <summary>NC-D7: over the limit → only the area around one note, with the reason (limit lowered for the test).</summary>
    private static void GraphOverLimit()
    {
        string root = NewDir("graph-limit");
        MakeCorpus(root, 30);
        var env = NewEnv([root], out _);
        var (window, vm) = Open(env, 1100, 760);
        try
        {
            var g = vm.OpenGraph(maxNodes: 5);
            WaitLayout(g);
            True(g.HasLimit && g.LimitText.Contains("超過 5 篇的上限", StringComparison.Ordinal), "reason shown: " + g.LimitText);
            True(g.Scene!.Nodes.Length is > 0 and <= 5, $"at most 5 drawn ({g.Scene.Nodes.Length})");
            True(g.CountText.Contains("/ 30 篇", StringComparison.Ordinal), "count says part of 30: " + g.CountText);
            vm.CloseGraph();
            g = vm.OpenGraph();
            WaitLayout(g);
            True(!g.HasLimit && g.Scene!.Nodes.Length == 30, "default limit (2,000): all 30 drawn");
        }
        finally { Close(window, vm); }
    }

    /// <summary>N4 ④ + rule 6: 2,000 notes (NC-D7): open the whole graph and zoom / move while the layout settles,
    /// switch to a local graph, filter orphans — no UI-thread slice of 1.5 s or more.</summary>
    private static void GraphTiming()
    {
        string root = NewDir("graph2000");
        MakeCorpus(root, 2000);
        var env = NewEnv([root], out _);
        var (window, vm) = Open(env, 1100, 760);
        try
        {
            _maxUiSlice = 0;
            var sw = Stopwatch.StartNew();
            var g = vm.OpenGraph();
            Pump(() => g.Scene is not null, 30);
            double firstPicture = sw.Elapsed.TotalSeconds;
            var surface = SurfaceOf(window);
            int moves = 0;
            Pump(() =>
            {
                surface.ZoomBy(moves % 2 == 0 ? 1.15 : 1 / 1.1);
                surface.PanBy(7, -5);
                moves++;
                return g.Scene is { Final: true } && !g.IsBusy;
            }, 60);
            double settled = sw.Elapsed.TotalSeconds;
            Eq(2000, g.Scene!.Nodes.Length, "all 2,000 drawn (limit 2,000)");
            True(!g.HasLimit, "no limit message at exactly 2,000");
            g.Select(g.Scene.Nodes[0].Id);
            g.ShowLocalCommand.Execute("2");
            WaitLayout(g);
            True(g.Scene!.Nodes.Length < 2000, "local graph smaller");
            g.ShowAllCommand.Execute(null);
            g.OrphansOnly = true;
            WaitLayout(g);
            g.OrphansOnly = false;
            WaitLayout(g);
            Measurements["n4_2000_first_picture_s"] = Math.Round(firstPicture, 3);
            Measurements["n4_2000_layout_settled_s"] = Math.Round(settled, 3);
            Measurements["n4_2000_moves_while_settling"] = moves;
            Measurements["n4_2000_max_ui_slice_s"] = Math.Round(_maxUiSlice, 3);
            True(_maxUiSlice < 1.5, $"longest UI-thread slice {_maxUiSlice:0.000}s < 1.5s");
        }
        finally { Close(window, vm); }
    }

    /// <summary>Pictures of the graph (desktop with a selected note, phone) for the user's own look.</summary>
    private static void GraphScreenshots()
    {
        string root = NewDir("graph-shots");
        var docs = SmallCorpus(root);
        var now = DateTimeOffset.UtcNow;
        for (int i = 0; i < 14; i++)
            Save(root, Note($"課堂筆記 第 {i + 1} 週", $"參考 [[專案計畫]]，上週見 [[課堂筆記 第 {Math.Max(1, i)} 週]]。", now.AddDays(-i)));
        var env = NewEnv([root], out _);
        string dir = _evidence ?? NewDir("shots-out");
        var shots = new List<string>();
        foreach (var (w, h, name) in new[] { (1100.0, 760.0, "n4_graph_desktop_1100x760"), (390.0, 844.0, "n4_graph_phone_390x844") })
        {
            var (window, vm) = Open(env, w, h);
            try
            {
                var g = vm.OpenGraph();
                WaitLayout(g);
                g.Select(docs["專案計畫"].Id);
                Settle(0.3);
                using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
                string path = Path.Combine(dir, name + ".png");
                frame.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                True(new FileInfo(path).Length > 2000, name + " picture is not empty");
                shots.Add(Path.GetFileName(path));
            }
            finally { Close(window, vm); }
        }
        Measurements["n4_screenshots"] = shots;
    }

    // ------------------------------------------------------------------ N3: edit text, [[ suggestions, rename
    private static NoteDetailViewModel OpenDetail(AllNotesViewModel vm, string title)
    {
        vm.OpenCardCommand.Execute(vm.VisibleCards.First(c => c.Title == title));
        Pump(() => vm.Detail is { Loading: false, CanEdit: true } d && d.Title == title);
        return vm.Detail!;
    }

    private static void BeginEdit(NoteDetailViewModel d)
    {
        d.EditCommand.Execute(null);
        Pump(() => d.IsEditing && !d.IsEditLoading && d.EditPages.Count > 0);
    }

    /// <summary>Type into the page's text box like a user: put the caret at the end, so the box itself
    /// (WikiLinkTextBox) decides whether the [[ list opens.</summary>
    private static WikiLinkTextBox TypeAtEnd(Window window, int page, string add)
    {
        Pump(() => window.GetVisualDescendants().OfType<WikiLinkTextBox>().Count() > page);
        var box = window.GetVisualDescendants().OfType<WikiLinkTextBox>().ElementAt(page);
        box.Text = (box.Text ?? "") + add;
        box.CaretIndex = box.Text.Length;
        Pump(() => true);
        return box;
    }

    private static void PressKey(WikiLinkTextBox box, Key key)
    {
        box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, Source = box });
        Pump(() => true);
    }

    private static NoteWriteResultWait WaitSave(AllNotesViewModel vm) => new(vm);

    private sealed class NoteWriteResultWait
    {
        public Notes.Edit.NoteWriteResult? Result;
        public NoteWriteResultWait(AllNotesViewModel vm) => vm.SaveFinished += r => Result = r;
    }

    /// <summary>N3 ①②: edit a page's text, type [[ → suggestions in the box's list, ↓ + Enter inserts the link, save:
    /// only that note changes (title and other content kept, restore point made), the page reopens with the new
    /// text and the link shows up as a backlink of the target.</summary>
    private static void EditLinkSuggestSave()
    {
        string root = NewDir("edit");
        var docs = SmallCorpus(root);
        var env = NewEnv([root], out string data);
        var before = Hashes(root);
        var (window, vm) = Open(env, 1100, 760);
        try
        {
            var d = OpenDetail(vm, "購物清單");
            BeginEdit(d);
            Eq("購物清單", d.EditTitle, "title in the edit box");
            Eq("牛奶、雞蛋", d.EditPages[0].Text, "page text in the edit box");
            var box = TypeAtEnd(window, 0, "\n記得看 [[專");
            var page = d.EditPages[0];
            True(page.IsCompletionOpen, "list opens after [[");
            True(page.Suggestions.Any(x => x.Label == "專案計畫"), "專案計畫 suggested");
            True(page.Suggestions.All(x => x.Label != "購物清單"), "the note itself is not suggested");
            int target = page.Suggestions.ToList().FindIndex(x => x.Label == "專案計畫");
            for (int i = 0; i < target; i++) PressKey(box, Avalonia.Input.Key.Down);
            PressKey(box, Avalonia.Input.Key.Enter);
            Eq("牛奶、雞蛋\n記得看 [[專案計畫]]", page.Text, "link inserted");
            True(!page.IsCompletionOpen, "list closed after choosing");
            Eq(box.Text!.Length, box.CaretIndex, "caret after the link");
            PressKey(box, Avalonia.Input.Key.Escape);
            var wait = WaitSave(vm);
            d.SaveCommand.Execute(null);
            Pump(() => wait.Result is not null && vm.Detail is { Loading: false } r && r.Title == "購物清單");
            True(wait.Result!.Completed && wait.Result.Written == 1, "saved one file");
            var after = NoteArchive.Load(Path.Combine(root, "購物清單.tnote")).Document;
            Eq("牛奶、雞蛋\n記得看 [[專案計畫]]", after.Pages[0].FlowText, "file has the new text");
            Eq(docs["購物清單"].Id, after.Id, "same note");
            Eq("週末", after.Pages[0].Name, "page name kept");
            True(after.Pages[0].Layers.Any(l => !l.IsVisible && l.Elements.OfType<TextElement>().Any(t => t.Text == "隱藏圖層的秘密字串")), "hidden layer kept");
            var now = Hashes(root);
            foreach (var kv in before.Where(kv => !kv.Key.EndsWith("購物清單.tnote", StringComparison.Ordinal)))
                Eq(kv.Value, now[kv.Key], "untouched: " + Path.GetFileName(kv.Key));
            True(Directory.GetDirectories(Path.Combine(data, "restore")).Length == 1, "one restore point");
            True(vm.Detail!.HasNotice && vm.Detail.Notice.StartsWith("已存檔", StringComparison.Ordinal), "notice after save");
            var plan = OpenDetail(vm, "專案計畫");
            True(plan.Backlinks.Any(b => b.Title == "購物清單"), "new backlink on the target");
        }
        finally { Close(window, vm); }
    }

    /// <summary>NC-D3: a shared title inserts [[標題|#id=…]] and links to that one note; "建立新筆記「…」" and clicking an
    /// unresolved link create a new empty note (never overwriting).</summary>
    private static void EditAmbiguousAndCreate()
    {
        string root = NewDir("ambiguous");
        SmallCorpus(root);
        var a = Note("同名", "甲"); var b = Note("同名", "乙");
        Save(root, a, "同名-甲"); Save(root, b, "同名-乙");
        var env = NewEnv([root], out _);
        var (window, vm) = Open(env, 1100, 760);
        try
        {
            var d = OpenDetail(vm, "English Memo");
            BeginEdit(d);
            var box = TypeAtEnd(window, 0, " [[同");
            var page = d.EditPages[0];
            var items = page.Suggestions.Where(x => x.Label == "同名").ToList();
            Eq(2, items.Count, "both notes listed");
            True(items.All(x => x.Insert.Contains("#id=", StringComparison.Ordinal) && x.Hint.StartsWith("同名", StringComparison.Ordinal)), "ids offered for a shared title");
            var pick = items.Single(x => x.Insert.Contains(WikiLinks.ShortId(b.Id), StringComparison.Ordinal));
            page.ChooseCommand.Execute(pick);   // click on the list item
            Pump(() => true);
            True(page.Text.EndsWith($"[[同名|#id={WikiLinks.ShortId(b.Id)}]]", StringComparison.Ordinal), "id link inserted: " + page.Text);
            TypeAtEnd(window, 0, " [[全新的主題");
            var create = page.Suggestions.Last();
            Eq("全新的主題", create.CreateTitle, "create item last");
            Notes.Edit.NewNoteResult? created = null;
            vm.NoteCreated += r => created = r;
            page.ChooseCommand.Execute(create);
            Pump(() => created is not null && !vm.IsLoading);
            True(created!.Ok && File.Exists(Path.Combine(root, "全新的主題.tnote")), "new note file");
            True(vm.Entries.Any(e => e.Title == "全新的主題" && e.IsVerifiedNote), "new note in the index");
            var wait = WaitSave(vm);
            d.SaveCommand.Execute(null);
            Pump(() => wait.Result is not null && vm.Detail is { Loading: false } r && r.Title == "English Memo");
            var memo = vm.Detail!;
            Eq(b.Id, memo.OutLinks.Single(l => l.Title == "同名").Target!.DocumentId, "id link goes to the chosen one");
            True(memo.OutLinks.Any(l => l.Title == "全新的主題" && l.IsResolved), "link to the created note resolves");
            // unresolved link → create on click; a second note with the same name gets " (2)"
            var meeting = OpenDetail(vm, "會議紀錄");
            var missing = meeting.OutLinks.Single(l => l.IsUnresolved);
            meeting.OpenLinkCommand.Execute(missing);
            True(meeting.HasPendingCreate && meeting.PendingCreateText.Contains("還沒寫的筆記", StringComparison.Ordinal), "asks before creating");
            File.WriteAllBytes(Path.Combine(root, "還沒寫的筆記.tnote"), [1, 2, 3]);   // name taken by a broken file
            created = null;
            meeting.CreatePendingCommand.Execute(null);
            Pump(() => created is not null && !vm.IsLoading);
            True(created!.Ok && created.Path!.EndsWith("還沒寫的筆記 (2).tnote", StringComparison.Ordinal), "no overwrite: " + created.Path);
            Eq(3, File.ReadAllBytes(Path.Combine(root, "還沒寫的筆記.tnote")).Length, "existing file untouched");
            // ambiguous plain link is explained on the note page
            var x = Note("連到同名", "[[同名]]");
            Save(root, x);
            vm.RefreshCommand.Execute(null);
            Pump(() => !vm.IsLoading && vm.Entries.Any(e => e.Title == "連到同名"));
            var amb = OpenDetail(vm, "連到同名");
            True(amb.OutLinks.Single().Ambiguous && amb.OutLinks.Single().Display.Contains("#id=", StringComparison.Ordinal), "ambiguous link explained");
        }
        finally { Close(window, vm); }
    }

    /// <summary>The editor refuses invalid titles, and saves a changed-since-scan edit as a conflict copy.</summary>
    private static void EditRefusalsUi()
    {
        string root = NewDir("edit-refuse");
        SmallCorpus(root);
        var env = NewEnv([root], out string data);
        var (window, vm) = Open(env, 1100, 760);
        try
        {
            var d = OpenDetail(vm, "購物清單");
            BeginEdit(d);
            d.EditTitle = "專案計畫";
            d.SaveCommand.Execute(null);
            True(d.EditMessage.Contains("已經有一篇", StringComparison.Ordinal), "taken title refused");
            d.EditTitle = "a|b";
            d.SaveCommand.Execute(null);
            True(d.EditMessage.Contains("不能有", StringComparison.Ordinal), "unlinkable title refused");
            d.EditTitle = "購物清單";
            string path = Path.Combine(root, "購物清單.tnote");
            var doc = NoteArchive.Load(path).Document;   // another program changes the file meanwhile
            doc.Pages[0].FlowText = "外面改的";
            NoteArchive.Save(doc, path);
            string sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
            TypeAtEnd(window, 0, "!");
            var wait = WaitSave(vm);
            d.SaveCommand.Execute(null);
            Pump(() => wait.Result is not null);
            var result = wait.Result!;
            Eq("SAVED_AS_CONFLICT_COPY", result.Items.Single().Status, "changed file saved as conflict copy");
            True(d.EditMessage.Contains("另存為", StringComparison.Ordinal), "conflict copy message shown: " + d.EditMessage);
            Eq(sha, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), "external file not overwritten");
            True(result.Items.Single().ConflictCopyPath is not null && File.Exists(result.Items.Single().ConflictCopyPath),
                "conflict copy exists");
            True(!Directory.Exists(Path.Combine(data, "restore")) || Directory.GetDirectories(Path.Combine(data, "restore")).Length == 0, "no restore point");
            d.CancelEditCommand.Execute(null);
            True(!d.IsEditing, "cancel leaves edit mode");
        }
        finally { Close(window, vm); }
    }

    /// <summary>Q18: verifies UI conflict copy and skipped messages contain only filename, no full path.</summary>
    private static void ConflictCopyUiMessages()
    {
        string notePath = @"C:\Fake\Dir\MyNote.tnote";
        string copyPath = @"C:\Fake\Dir\MyNote（衝突副本 20261115-120000）.tnote";

        // Case A message check
        var resA = new NoteWriteResult(null,
            [new NoteWriteItem(notePath, "MyNote", "SAVED_AS_CONFLICT_COPY", null, copyPath)], []);
        var linesA = RenameDialogViewModel.Describe(resA).ToList();
        Eq(1, linesA.Count, "one line for Case A");
        Eq("這篇筆記在別的程式被改過，原檔沒有動。你的修改已另存為「MyNote（衝突副本 20261115-120000）.tnote」。", linesA[0], "Case A message format");
        True(!linesA[0].Contains(@"C:\", StringComparison.Ordinal) && !linesA[0].Contains('/', StringComparison.Ordinal), "Case A contains no path");

        // Case B message check
        var resB = new NoteWriteResult(null,
            [new NoteWriteItem(notePath, "MyNote", "SAVED_OTHER_VERSION_AS_COPY", null, copyPath)], []);
        var linesB = RenameDialogViewModel.Describe(resB).ToList();
        Eq(1, linesB.Count, "one line for Case B");
        Eq("另一個程式剛好也存了這篇筆記。目前檔案是你的版本；另一個版本已另存為「MyNote（衝突副本 20261115-120000）.tnote」，請比較後刪掉其中一份。", linesB[0], "Case B message format");
        True(!linesB[0].Contains(@"C:\", StringComparison.Ordinal) && !linesB[0].Contains('/', StringComparison.Ordinal), "Case B contains no path");

        // Skipped conflict message check
        var resSkip = new NoteWriteResult(null,
            [new NoteWriteItem(notePath, "MyNote", "SKIPPED_CONFLICT", "在別的程式被改過，已跳過；請重新掃描後再試一次")], []);
        var linesSkip = RenameDialogViewModel.Describe(resSkip).ToList();
        Eq(1, linesSkip.Count, "one line for skip");
        True(linesSkip[0].Contains("在別的程式被改過，已跳過；請重新掃描後再試一次", StringComparison.Ordinal), "skip message contains spec text");
        True(!linesSkip[0].Contains(@"C:\", StringComparison.Ordinal), "skip message contains no path");
    }

    private static void RestoreConflictUiMessages()
    {
        string notePath = @"C:\Fake\Dir\MyNote.tnote";
        string copyName = "MyNote（衝突副本 20261115-120000）.tnote";

        string normal = NoteDetailViewModel.DescribeRestoreResults(
            [new RestoreResult(notePath, "RESTORED", null)]);
        Eq("還原：1 篇放回原樣", normal, "normal restore message");

        // Structured result: Why is null, UI formats exclusively using ConflictCopyPath without parsing Why
        string conflict = NoteDetailViewModel.DescribeRestoreResults(
            [new RestoreResult(notePath, "RESTORED_WITH_CONFLICT", null,
                System.IO.Path.Combine(@"C:\Fake\Dir", copyName))]);
        True(conflict.Contains("還原：1 篇放回原樣", StringComparison.Ordinal), "conflict restore counts as restored");
        True(conflict.Contains(copyName, StringComparison.Ordinal), "restore conflict shows copy filename without parsing Why");
        True(!conflict.Contains(@"C:\", StringComparison.Ordinal) && !conflict.Contains('/', StringComparison.Ordinal),
            "restore conflict contains no full path");

        string failed = NoteDetailViewModel.DescribeRestoreResults(
            [new RestoreResult(notePath, "FAILED", "衝突副本改名失敗，備份檔保留在「MyNote.tmp.bak」: disk full")]);
        True(failed.Contains("還原失敗", StringComparison.Ordinal), "restore failure is visible");
        True(failed.Contains("MyNote.tmp.bak", StringComparison.Ordinal), "preserves backup filename");
        True(!failed.Contains("還原：1 篇放回原樣", StringComparison.Ordinal), "restore failure is not reported as success");
        True(failed.StartsWith("還原：0 篇放回原樣", StringComparison.Ordinal), "counts 0 restored on failure");
        True(!failed.Contains(@"C:\", StringComparison.Ordinal), "restore failure contains no full path");

        string refused = NoteDetailViewModel.DescribeRestoreResults(
            [new RestoreResult(notePath, "REFUSED", "檔案在寫入後又被改過，沒有還原。")]);
        True(refused.Contains("沒還原", StringComparison.Ordinal), "refusal is visible");
        True(refused.StartsWith("還原：0 篇放回原樣", StringComparison.Ordinal), "counts 0 restored on refusal");

        // Mixed batch regression: 1 normal restored, 1 conflict restored, 1 refused, 1 failed
        var mixed = NoteDetailViewModel.DescribeRestoreResults([
            new RestoreResult(@"C:\Fake\Dir\Note1.tnote", "RESTORED", null),
            new RestoreResult(@"C:\Fake\Dir\Note2.tnote", "RESTORED_WITH_CONFLICT", null, @"C:\Fake\Dir\Note2（衝突副本 20261115-120000）.tnote"),
            new RestoreResult(@"C:\Fake\Dir\Note3.tnote", "REFUSED", "掃描後被改過"),
            new RestoreResult(@"C:\Fake\Dir\Note4.tnote", "FAILED", "磁碟已滿"),
        ]);
        True(mixed.StartsWith("還原：2 篇放回原樣", StringComparison.Ordinal), "counts exactly 2 restored in mixed batch");
        True(mixed.Contains("Note2（衝突副本 20261115-120000）.tnote", StringComparison.Ordinal), "contains conflict copy name");
        True(mixed.Contains("沒還原：Note3.tnote（掃描後被改過）", StringComparison.Ordinal), "contains refused item");
        True(mixed.Contains("還原失敗：Note4.tnote（磁碟已滿）", StringComparison.Ordinal), "contains failed item");
        True(!mixed.Contains(@"C:\", StringComparison.Ordinal) && !mixed.Contains('/', StringComparison.Ordinal), "no paths in mixed batch");
    }

    /// <summary>HF3: Real Headless UI test verifying live NoteDetailViewModel.RestoreAsync and dialog.RestoreCommand flow:
    /// covers normal restore, Case B conflict copy, UI message file name without full path, comparison prompt,
    /// REFUSED and FAILED non-misreporting, and RESTORED_WITH_CONFLICT counted as success.</summary>
    private static void RestoreAsyncLiveUiFlowTest()
    {
        // --- Scenario 1: Rename, save, then live Case B conflict restore via dialog.RestoreCommand ---
        string root1 = NewDir("restore-live-case-b");
        Save(root1, Note("OriginalNote", "content of original note"));
        Save(root1, Note("ReferencerNote", "referencing [[OriginalNote]]"));
        var env1 = NewEnv([root1], out _);
        var (window1, vm1) = Open(env1, 1100, 760);
        try
        {
            var d1 = OpenDetail(vm1, "OriginalNote");
            BeginEdit(d1);
            d1.EditTitle = "RenamedNote";
            d1.SaveCommand.Execute(null);
            Pump(() => d1.IsRenameOpen);
            var dialog1 = d1.Rename!;
            Eq("其他 1 篇也一起改？", dialog1.Heading, "heading");

            var waitSave = WaitSave(vm1);
            dialog1.AllCommand.Execute(null);
            Pump(() => waitSave.Result is not null && dialog1.IsDone);
            True(dialog1.CanRestore, "dialog1.CanRestore is true after save");

            // Inject external write right before File.Replace during restore to trigger Case B conflict
            string conflictTarget = Path.Combine(root1, "OriginalNote.tnote");
            string externalDocTitle = "External Writer During Live Restore";
            RestorePointStore.GlobalBeforeReplace = target =>
            {
                if (string.Equals(Path.GetFullPath(target), Path.GetFullPath(conflictTarget), StringComparison.OrdinalIgnoreCase))
                {
                    var doc = NoteArchive.Load(target).Document;
                    doc.Title = externalDocTitle;
                    NoteArchive.Save(doc, target, NoteArchive.Load(target).Assets);
                }
            };

            List<Notes.Edit.RestoreResult>? liveRestored = null;
            vm1.RestoreFinished += r => liveRestored = r.ToList();

            try
            {
                dialog1.RestoreCommand.Execute(null);
                Pump(() => liveRestored is not null && !vm1.IsLoading);

                // Verify live results
                True(liveRestored != null && liveRestored.Count == 2, "2 items in restore result");
                var conflictItem = liveRestored?.FirstOrDefault(r => r.Status == "RESTORED_WITH_CONFLICT");
                True(conflictItem != null, "conflict item has RESTORED_WITH_CONFLICT status");
                True(!string.IsNullOrEmpty(conflictItem?.ConflictCopyPath), "conflict copy path is provided");
                string copyFileName = Path.GetFileName(conflictItem!.ConflictCopyPath!);

                // Verify dialog UI message
                string uiMessage = dialog1.Message;
                True(uiMessage.StartsWith("還原：2 篇放回原樣", StringComparison.Ordinal),
                    "RESTORED_WITH_CONFLICT counted in restored total: " + uiMessage);
                True(uiMessage.Contains(copyFileName, StringComparison.Ordinal),
                    "UI message contains conflict copy filename: " + uiMessage);
                True(uiMessage.Contains("請比較後刪掉其中一份", StringComparison.Ordinal),
                    "UI message reminds user to compare: " + uiMessage);
                True(!uiMessage.Contains(@"C:\", StringComparison.Ordinal) && !uiMessage.Contains('/', StringComparison.Ordinal),
                    "UI message contains no full path: " + uiMessage);
                True(!dialog1.CanRestore, "dialog1.CanRestore reset to false after restore");

                // Verify disk state
                var copyOnDisk = NoteArchive.Load(conflictItem.ConflictCopyPath!);
                Eq(externalDocTitle, copyOnDisk.Document.Title, "external title preserved in conflict copy");
                var restoredTarget = NoteArchive.Load(Path.Combine(root1, "OriginalNote.tnote"));
                Eq("OriginalNote", restoredTarget.Document.Title, "target restored to original title");
            }
            finally
            {
                RestorePointStore.GlobalBeforeReplace = null;
            }
        }
        finally
        {
            Close(window1, vm1);
        }

        // --- Scenario 2: Live normal restore via dialog.RestoreCommand ---
        string root2 = NewDir("restore-live-normal");
        Save(root2, Note("NormalNote", "normal text"));
        Save(root2, Note("NormalRef", "ref [[NormalNote]]"));
        var env2 = NewEnv([root2], out _);
        var (window2, vm2) = Open(env2, 1100, 760);
        try
        {
            var d2 = OpenDetail(vm2, "NormalNote");
            BeginEdit(d2);
            d2.EditTitle = "NormalRenamed";
            d2.SaveCommand.Execute(null);
            Pump(() => d2.IsRenameOpen);
            var dialog2 = d2.Rename!;
            var waitSave2 = WaitSave(vm2);
            dialog2.AllCommand.Execute(null);
            Pump(() => waitSave2.Result is not null && dialog2.IsDone);

            List<Notes.Edit.RestoreResult>? liveRestored2 = null;
            vm2.RestoreFinished += r => liveRestored2 = r.ToList();
            dialog2.RestoreCommand.Execute(null);
            Pump(() => liveRestored2 is not null && !vm2.IsLoading);

            True(liveRestored2 != null && liveRestored2.Count == 2, "2 items restored normally");
            True(liveRestored2 != null && liveRestored2.All(r => r.Status == "RESTORED"), "all normal RESTORED");
            Eq("還原：2 篇放回原樣", dialog2.Message, "normal restore live UI message");
        }
        finally
        {
            Close(window2, vm2);
        }

        // --- Scenario 3: Live REFUSED restore (file changed externally before restore is triggered) ---
        string root3 = NewDir("restore-live-refused");
        Save(root3, Note("RefusedNote", "refused text"));
        Save(root3, Note("RefusedRef", "ref [[RefusedNote]]"));
        var env3 = NewEnv([root3], out _);
        var (window3, vm3) = Open(env3, 1100, 760);
        try
        {
            var d3 = OpenDetail(vm3, "RefusedNote");
            BeginEdit(d3);
            d3.EditTitle = "RefusedRenamed";
            d3.SaveCommand.Execute(null);
            Pump(() => d3.IsRenameOpen);
            var dialog3 = d3.Rename!;
            var waitSave3 = WaitSave(vm3);
            dialog3.AllCommand.Execute(null);
            Pump(() => waitSave3.Result is not null && dialog3.IsDone);

            // Modify file on disk externally BEFORE clicking restore
            string target3 = Path.Combine(root3, "RefusedNote.tnote");
            var extBeforeDoc = NoteArchive.Load(target3).Document;
            extBeforeDoc.Title = "External Change Before Restore";
            NoteArchive.Save(extBeforeDoc, target3, NoteArchive.Load(target3).Assets);

            List<Notes.Edit.RestoreResult>? liveRestored3 = null;
            vm3.RestoreFinished += r => liveRestored3 = r.ToList();
            dialog3.RestoreCommand.Execute(null);
            Pump(() => liveRestored3 is not null && !vm3.IsLoading);

            True(liveRestored3 != null, "got live restore results for refused case");
            var refusedItem = liveRestored3?.FirstOrDefault(r => r.Status == "REFUSED");
            True(refusedItem != null, "contains REFUSED item");
            True(dialog3.Message.Contains("沒還原：", StringComparison.Ordinal), "UI indicates refusal: " + dialog3.Message);
            True(!dialog3.Message.Contains("還原：2 篇放回原樣", StringComparison.Ordinal), "refused is not reported as full success");
        }
        finally
        {
            Close(window3, vm3);
        }

        // --- Scenario 4: FAILED restore UI verification ---
        string simNotePath = @"C:\Fake\Dir\FailedNote.tnote";
        var failedResult = new RestoreResult(simNotePath, "FAILED", "衝突副本改名失敗，備份檔保留在「FailedNote.tmp.bak」: disk error");
        string failMsg = NoteDetailViewModel.DescribeRestoreResults([failedResult]);
        True(failMsg.Contains("還原失敗：", StringComparison.Ordinal), "indicates restore failure");
        True(failMsg.Contains("FailedNote.tmp.bak", StringComparison.Ordinal), "mentions backup filename");
        True(!failMsg.Contains("還原：1 篇放回原樣", StringComparison.Ordinal), "failure not reported as success");
        True(failMsg.StartsWith("還原：0 篇放回原樣", StringComparison.Ordinal), "counts 0 restored");
        True(!failMsg.Contains(@"C:\", StringComparison.Ordinal) && !failMsg.Contains('/', StringComparison.Ordinal), "no full path in failure message");
    }

    /// <summary>NC-D4: a new title asks "其他 n 篇也一起改？" with the list; 一起改 writes them with a progress bar and lists the
    /// result; 從恢復點還原 puts every file back byte for byte.</summary>
    private static void RenameDialogFlow()
    {
        string root = NewDir("rename");
        SmallCorpus(root);
        for (int i = 0; i < 3; i++) Save(root, Note($"週記 {i}", $"這週看了 [[專案計畫]] 第 {i} 次", null, "方塊 [[專案計畫|計畫]]"));
        var env = NewEnv([root], out _);
        var before = Hashes(root);
        var (window, vm) = Open(env, 1100, 760);
        try
        {
            var d = OpenDetail(vm, "專案計畫");
            BeginEdit(d);
            d.EditTitle = "專案計畫 第二版";
            d.SaveCommand.Execute(null);
            Pump(() => d.IsRenameOpen);
            var dialog = d.Rename!;
            Eq("其他 4 篇也一起改？", dialog.Heading, "heading");
            True(dialog.Rows.Select(r => r.Title).Order().SequenceEqual(new[] { "會議紀錄", "週記 0", "週記 1", "週記 2" }.Order()), "list of notes");
            True(window.GetVisualDescendants().OfType<Border>().Any(x => x.Name == "RenameDialog" && x.IsEffectivelyVisible), "dialog on screen");
            var wait = WaitSave(vm);
            dialog.AllCommand.Execute(null);
            Pump(() => wait.Result is not null && dialog.IsDone);
            True(wait.Result!.Completed && wait.Result.Written == 5, "5 files written");
            Eq(dialog.ProgressMax, dialog.Progress, "progress reached the end");
            True(dialog.ResultLines.Count(l => l.StartsWith("已改", StringComparison.Ordinal)) == 5, "result lines");
            var w0 = NoteArchive.Load(Path.Combine(root, "週記 0.tnote")).Document;
            Eq("這週看了 [[專案計畫 第二版]] 第 0 次", w0.Pages[0].FlowText, "flow rewritten");
            Eq("方塊 [[專案計畫 第二版|計畫]]", w0.Pages[0].Layers[0].Elements.OfType<TextElement>().Single().Text, "text box rewritten, alias kept");
            Eq("專案計畫 第二版", NoteArchive.Load(Path.Combine(root, "專案計畫.tnote")).Document.Title, "renamed");
            List<Notes.Edit.RestoreResult>? restored = null;
            vm.RestoreFinished += r => restored = r.ToList();
            dialog.RestoreCommand.Execute(null);
            Pump(() => restored is not null && !vm.IsLoading);
            Eq(5, restored!.Count(r => r.Status == "RESTORED"), "5 restored");
            var now = Hashes(root).Where(kv => !kv.Key.EndsWith(".bak", StringComparison.Ordinal)).ToDictionary();
            foreach (var kv in before) Eq(kv.Value, now[kv.Key], "back to original: " + Path.GetFileName(kv.Key));
            dialog.CloseCommand.Execute(null);
            Pump(() => !d.IsRenameOpen || vm.Detail != d);
        }
        finally { Close(window, vm); }
    }

    /// <summary>Plan N3 link-edit: with 2,000 notes indexed, typing [[ shows suggestions within 0.3 s (5 times, median)
    /// and no UI-thread slice reaches 1.5 s while editing and saving.</summary>
    private static void LinkEditTiming()
    {
        string root = NewDir("link-timing");
        MakeCorpus(root, 2000);
        var env = NewEnv([root], out _);
        _maxUiSlice = 0;
        var (window, vm) = Open(env, 1100, 760);
        try
        {
            var d = OpenDetail(vm, "筆記 0005");
            BeginEdit(d);
            var page = d.EditPages[0];
            var times = new List<double>();
            for (int run = 0; run < 5; run++)
            {
                Pump(() => window.GetVisualDescendants().OfType<WikiLinkTextBox>().Any());
                var box = window.GetVisualDescendants().OfType<WikiLinkTextBox>().First();
                var sw = Stopwatch.StartNew();
                box.Text = (box.Text ?? "") + $"\n第 {run} 次 [[";
                box.CaretIndex = box.Text.Length;
                Pump(() => page.IsCompletionOpen && page.Suggestions.Count > 0, 5);
                times.Add(sw.Elapsed.TotalSeconds);
                box.Text += "筆記 00";
                box.CaretIndex = box.Text.Length;
                Pump(() => page.Suggestions.All(x => x.CreateTitle is not null || x.Label.Contains("筆記 00", StringComparison.Ordinal)), 5);
                PressKey(box, Avalonia.Input.Key.Enter);
            }
            times.Sort();
            double median = times[2];
            Measurements["n3_bracket_to_suggestions_s"] = times.Select(t => Math.Round(t, 4)).ToList();
            Measurements["n3_bracket_to_suggestions_median_s"] = Math.Round(median, 4);
            True(median < 0.3, $"[[ → suggestions median {median:0.000}s < 0.3s");
            var wait = WaitSave(vm);
            d.SaveCommand.Execute(null);
            Pump(() => wait.Result is not null && vm.Detail is { Loading: false } r && r.Title == "筆記 0005", 60);
            True(wait.Result!.Completed, "saved");
            Measurements["n3_link_edit_2000_max_ui_slice_s"] = Math.Round(_maxUiSlice, 3);
            True(_maxUiSlice < 1.5, $"longest UI-thread slice {_maxUiSlice:0.000}s < 1.5s");
        }
        finally { Close(window, vm); }
    }

    private static void EditScreenshots()
    {
        string root = NewDir("edit-shots");
        SmallCorpus(root);
        Save(root, Note("專案計畫", "另一篇同名的", null), "專案計畫-2");
        var env = NewEnv([root], out _);
        string dir = _evidence ?? NewDir("shots-out");
        var shots = new List<string>();
        void Shot(Window w, string name)
        {
            Settle(0.2);
            using var frame = w.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
            string path = Path.Combine(dir, name + ".png");
            frame.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            True(new FileInfo(path).Length > 2000, name + " picture is not empty");
            shots.Add(Path.GetFileName(path));
        }
        foreach (var (w, h, tag) in new[] { (1100.0, 760.0, "desktop_1100x760"), (390.0, 844.0, "phone_390x844") })
        {
            var (window, vm) = Open(env, w, h);
            try
            {
                var d = OpenDetail(vm, "會議紀錄");
                BeginEdit(d);
                TypeAtEnd(window, 0, "\n另見 [[專");
                True(d.EditPages[0].IsCompletionOpen, "list open for the picture");
                Shot(window, "n3_edit_suggest_" + tag);
                d.CancelEditCommand.Execute(null);
                var g = OpenDetail(vm, "購物清單");
                BeginEdit(g);
                g.EditTitle = "購物清單（週末）";
                Pump(() => true);
                // a rename with links in other notes shows the dialog
                var m = OpenDetail(vm, "會議紀錄");
                BeginEdit(m);
                m.EditTitle = "會議紀錄 11 月";
                m.SaveCommand.Execute(null);
                Pump(() => m.IsRenameOpen);
                Shot(window, "n3_rename_dialog_" + tag);
                m.Rename!.CancelCommand.Execute(null);
            }
            finally { Close(window, vm); }
        }
        Measurements["n3_screenshots"] = shots;
    }

    // ------------------------------------------------------------------ N2: 匯入 PDF -> new note
    /// <summary>Real PDFs for the desktop smoke (copies of the engine's own test files): one 33-page PDF named
    /// "講義33頁.pdf", and in every 20: one over 100 pages, one encrypted, one broken; one file over 16 MiB.</summary>
    private static void MakePdfFolder(string dir, string? fixtures, int count)
    {
        string[] normal = ["gen-a3-pages.pdf", "gen-a4-source.pdf", "gen-a5-source.pdf", "pages-12.pdf", "gen-a5d-helvetica.pdf", "decor-rich.pdf"];
        for (int i = 0; i < count; i++)
        {
            string src = (i % 20) switch { 3 => "high-pages.pdf", 7 => "decor-encrypted.pdf", 11 => "decor-broken.pdf", _ => normal[i % normal.Length] };
            string name = i == 5 ? "講義33頁.pdf" : $"掃描-{(char)('A' + i / 26 % 26)}{(char)('a' + i % 26)}-{Path.GetFileNameWithoutExtension(src)}.pdf";
            if (i == 5) src = "gen-a5-pages-33.pdf";
            if (i == 9)
            {
                using var fs = File.Create(Path.Combine(dir, "掃描-太大.pdf"));
                fs.SetLength(DuplexScanPDF.Notes.Pdf.PdfImportPreflight.MaxBytes + 1);
                continue;
            }
            if (fixtures is null) TestPdfs.Write(src, Path.Combine(dir, name));
            else File.Copy(Path.Combine(fixtures, src), Path.Combine(dir, name));
        }
    }

    /// <summary>Stands in for the DuplexScanPDF engine: the answer depends on the file name ("p101-…" = 101 pages,
    /// "pw-…" = needs a password, "broken-…" = cannot open); the SHA-256 is the real one of the bytes, so the
    /// builder's "changed during import" check runs for real.</summary>
    internal sealed class FakePdfEngine : DuplexScanPDF.Notes.Engine.IPdfEngine
    {
        public int Inspects, Renders;
        public DuplexScanPDF.Notes.Engine.PdfFacts Inspect(string pdfPath)
        {
            Interlocked.Increment(ref Inspects);
            string name = Path.GetFileName(pdfPath);
            if (name.StartsWith("broken-", StringComparison.Ordinal)) throw new DuplexScanPDF.Notes.Engine.EngineException("PDF_OPEN_FAILED");
            string sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(pdfPath)));
            bool pw = name.StartsWith("pw-", StringComparison.Ordinal);
            int pages = pw ? 0 : name.StartsWith("p101-", StringComparison.Ordinal) ? 101 : name.StartsWith("p33-", StringComparison.Ordinal) ? 33 : 2;
            var crop = new DuplexScanPDF.Notes.Engine.PdfCropBox(0, 0, 595, 842);
            return new(sha, pw, pw, pages, Enumerable.Range(0, pages).Select(_ => new DuplexScanPDF.Notes.Engine.PdfPageSize(595, 842, 0, crop)).ToList());
        }

        public DuplexScanPDF.Notes.Engine.RenderedPage Render(string pdfPath, int page, int width, int height)
        {
            Interlocked.Increment(ref Renders);
            var px = new byte[width * height * 4];
            for (int i = 0; i < px.Length; i += 4) { px[i] = 230; px[i + 1] = 200; px[i + 2] = 160; px[i + 3] = 255; }
            return new(width, height, width * 4, px);
        }
    }

    private static NotesEnvironment PdfEnv(string notesRoot, DuplexScanPDF.Notes.Engine.IPdfEngine? engine, IReadOnlyList<string> pdfFolders)
    {
        if (Directory.GetFiles(notesRoot, "*.tnote").Length == 0) Save(notesRoot, Note("已有的筆記", "這篇本來就在。"));   // the grid needs one note to settle
        var env = NewEnv([notesRoot], out string data);
        env = new NotesEnvironment
        {
            DataDirectory = data,
            Engine = engine is null ? new EngineHost(null, null, null) : EngineHost.FromEngine(engine),
            Recordings = new FakeRecordings(),
            LegacyRootsFile = null,
            DefaultRoot = Path.Combine(data, "no-default-root"),
        };
        DuplexScanPDF.Notes.Pdf.PdfSourceFolders.Save(env.PdfSourcesPath, pdfFolders);
        return env;
    }

    private static string FakePdf(string dir, string name, int size = 2000)
    {
        string path = Path.Combine(dir, name);
        var bytes = new byte[size];
        byte[] head = Encoding.UTF8.GetBytes("%PDF-1.4\n% fake " + name + "\n");
        Array.Copy(head, bytes, Math.Min(head.Length, size));
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static PdfImportViewModel OpenImportAndWait(AllNotesViewModel vm)
    {
        vm.ImportPdfCommand.Execute(null);
        var import = vm.Import ?? throw new InvalidOperationException("import screen did not open");
        Pump(() => !import.IsListing && import.Rows.All(r => !r.IsChecking), 60);
        return import;
    }

    /// <summary>N2 ①②⑦: the list shows name/date/size, over-limit PDFs are listed but cannot be chosen (reason shown),
    /// "變成新筆記" writes a NEW note into the first notes folder, named after the PDF; the second time gets "(2)";
    /// the source PDF is unchanged; the grid rescans and opens the new note.</summary>
    private static void PdfImportFlow()
    {
        string notes = NewDir("pdf-notes"), pdfs = NewDir("pdf-src");
        string ok = FakePdf(pdfs, "講義 第一章.pdf"), many = FakePdf(pdfs, "p101-太多頁.pdf"), pw = FakePdf(pdfs, "pw-有密碼.pdf"),
               broken = FakePdf(pdfs, "broken-壞檔.pdf"), empty = FakePdf(pdfs, "空的.pdf", 4);
        string big = Path.Combine(pdfs, "太大.pdf");
        using (var fs = File.Create(big)) fs.SetLength(DuplexScanPDF.Notes.Pdf.PdfImportPreflight.MaxBytes + 1);
        File.WriteAllText(Path.Combine(pdfs, "readme.txt"), "not a pdf");
        string before = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(ok)));
        var engine = new FakePdfEngine();
        var env = PdfEnv(notes, engine, [pdfs]);
        var (window, vm) = Open(env, 1100, 760);
        try
        {
            True(vm.ImportPdfCommand.CanExecute(null), "匯入 PDF button enabled");
            var import = OpenImportAndWait(vm);
            True(vm.IsImportOpen && !vm.IsGridOpen, "import screen covers the grid");
            Eq(6, import.Rows.Count, "6 PDFs listed (the .txt is not)");
            var byName = import.Rows.ToDictionary(r => r.Name);
            True(byName["講義 第一章.pdf"].CanSelect, "normal PDF selectable");
            Eq("2 頁", byName["講義 第一章.pdf"].PagesText, "pages shown");
            True(byName["講義 第一章.pdf"].SizeText.EndsWith("KB", StringComparison.Ordinal), "size shown");
            foreach (var (name, word) in new[] { ("p101-太多頁.pdf", "100 頁"), ("pw-有密碼.pdf", "密碼"), ("broken-壞檔.pdf", "損壞"), ("空的.pdf", "太小"), ("太大.pdf", "16 MiB") })
            {
                var r = byName[name];
                True(!r.CanSelect && r.HasReason && r.ReasonText.Contains(word, StringComparison.Ordinal), $"{name} listed, not selectable, reason has '{word}': {r.ReasonText}");
            }
            True(byName["講義 第一章.pdf"].HasThumbnail, "thumbnail for the first page");
            True(!import.ImportCommand.CanExecute(null), "nothing selected: button disabled");
            import.SelectCommand.Execute(byName["p101-太多頁.pdf"]);
            True(import.Selected is null, "over-limit row cannot be selected");
            import.Selected = byName["太大.pdf"];
            True(import.Selected is null, "over-limit row cannot be selected (property)");
            import.SelectCommand.Execute(byName["講義 第一章.pdf"]);
            True(import.ImportCommand.CanExecute(null), "selected: button enabled");
            Eq(notes, import.TargetFolder, "target = first notes folder (NC-D9)");

            DuplexScanPDF.Notes.Pdf.PdfNoteResult? done = null;
            vm.ImportCompleted += r => done = r;
            import.ImportCommand.Execute(null);
            Pump(() => done is not null, 30);
            True(done!.Ok, "created: " + done.Message);
            string expected = Path.Combine(notes, "講義 第一章.tnote");
            Eq(expected, done.NotePath, "named after the PDF");
            True(!vm.IsImportOpen, "import screen closed");
            True(vm.Entries.Any(e => string.Equals(e.Path, expected, StringComparison.OrdinalIgnoreCase)), "grid rescanned and lists the new note");
            Pump(() => vm.Detail is { Loading: false }, 30);
            Eq("講義 第一章", vm.Detail!.Title, "new note opened");
            True(vm.StatusText.Contains("原 PDF 沒有改動", StringComparison.Ordinal), "status says the PDF is untouched");
            var loaded = NoteArchive.Load(expected);
            Eq(2, loaded.Document.Pages.Count, "pages in the note");
            Eq(before, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(ok))), "source PDF unchanged");

            vm.Detail = null;
            done = null;
            import = OpenImportAndWait(vm);
            import.SelectCommand.Execute(import.Rows.First(r => r.Name == "講義 第一章.pdf"));
            import.ImportCommand.Execute(null);
            Pump(() => done is not null, 30);
            Eq(Path.Combine(notes, "講義 第一章 (2).tnote"), done!.NotePath, "second import gets (2), never overwrites");
            Eq(3, Directory.GetFiles(notes, "*.tnote").Length, "existing note + two new ones, the first one kept");
            True(Directory.GetFiles(pdfs).Length == 7, "nothing added to or removed from the PDF folder");
        }
        finally { Close(window, vm); }
    }

    /// <summary>N2 ⑧: no engine -> the list still appears, each row says why, nothing crashes, nothing is written.</summary>
    private static void PdfImportNoEngine()
    {
        string notes = NewDir("pdf-noeng-notes"), pdfs = NewDir("pdf-noeng-src");
        FakePdf(pdfs, "a.pdf"); FakePdf(pdfs, "b.pdf");
        var env = PdfEnv(notes, null, [pdfs]);
        var (window, vm) = Open(env, 1100, 760);
        try
        {
            var import = OpenImportAndWait(vm);
            Eq(2, import.Rows.Count, "list still shown");
            True(import.Rows.All(r => !r.CanSelect && r.ReasonText.Contains("引擎無法使用", StringComparison.Ordinal)), "each row says the engine is unusable");
            True(!import.ImportCommand.CanExecute(null), "button disabled");
            import.CancelCommand.Execute(null);
            Pump(() => !vm.IsImportOpen);
            True(vm.IsGridOpen, "back to the grid");
            Eq(1, Directory.GetFiles(notes).Length, "nothing written (only the existing note)");
        }
        finally { Close(window, vm); }
    }

    /// <summary>NC-D6: source folders persist; empty state explains what to do; a broken settings file = no folders.</summary>
    private static void PdfImportFolders()
    {
        string notes = NewDir("pdf-fold-notes"), a = NewDir("pdf-fold-a"), b = NewDir("pdf-fold-b");
        FakePdf(a, "a1.pdf"); FakePdf(b, "b1.pdf"); FakePdf(b, "b2.pdf");
        var env = PdfEnv(notes, new FakePdfEngine(), []);
        var (window, vm) = Open(env, 390, 844);
        try
        {
            var import = OpenImportAndWait(vm);
            True(import.IsEmpty && import.EmptyText.Contains("加入資料夾", StringComparison.Ordinal), "empty state explains");
            Eq<string?>(null, import.AddFolder(a), "add folder a");
            Pump(() => !import.IsListing && import.Rows.Count == 1 && import.Rows.All(r => !r.IsChecking));
            True(import.AddFolder(a) is not null, "duplicate folder refused with a reason");
            Eq<string?>(null, import.AddFolder(b), "add folder b");
            Pump(() => !import.IsListing && import.Rows.Count == 3 && import.Rows.All(r => !r.IsChecking));
            True(DuplexScanPDF.Notes.Pdf.PdfSourceFolders.Load(env.PdfSourcesPath).SequenceEqual([a, b]), "saved to pdf_sources.json");
            import.RemoveFolderCommand.Execute(a);
            Pump(() => !import.IsListing && import.Rows.Count == 2);
            True(Directory.Exists(a) && File.Exists(Path.Combine(a, "a1.pdf")), "removing a folder deletes nothing");
            vm.CloseImport();
            import = OpenImportAndWait(vm);
            True(import.Folders.SequenceEqual([b]), "folders remembered");
            vm.CloseImport();
            File.WriteAllText(env.PdfSourcesPath, "{broken");
            import = OpenImportAndWait(vm);
            Eq(0, import.Folders.Count, "broken file = no folders");
            // 瀏覽…: a single PDF from anywhere goes to the top and is selected once checked
            string elsewhere = FakePdf(NewDir("pdf-browse"), "單獨一份.pdf");
            _ = import.AddFileAsync(elsewhere);
            Pump(() => import.Selected is not null, 30);
            Eq("單獨一份.pdf", import.Selected!.Name, "browsed PDF selected");
        }
        finally { Close(window, vm); }
    }

    /// <summary>N2 ⑤ + rule 6: 200 PDFs (some over a limit, some with a password, some broken): the list text is on
    /// screen within 1 s, thumbnails fill in, a 33-page PDF becomes a note, the grid rescans — no UI-thread slice
    /// of 1.5 s or more.</summary>
    private static void PdfImportTiming()
    {
        string notes = NewDir("pdf-200-notes"), pdfs = NewDir("pdf-200-src");
        MakeCorpus(notes, 216);
        for (int i = 0; i < 200; i++)
        {
            string prefix = (i % 20) switch { 3 => "p101-", 7 => "pw-", 11 => "broken-", _ => i == 5 ? "p33-" : "" };
            FakePdf(pdfs, $"{prefix}掃描 {i:000}.pdf", 1500 + i);
        }
        var engine = new FakePdfEngine();
        var env = PdfEnv(notes, engine, [pdfs]);
        var (window, vm) = Open(env, 1100, 760);
        try
        {
            _maxUiSlice = 0;
            var sw = Stopwatch.StartNew();
            double listShown = -1;
            vm.ImportPdfCommand.Execute(null);
            var import = vm.Import!;
            import.ListShown += () => listShown = sw.Elapsed.TotalSeconds;
            Pump(() => listShown >= 0, 10);
            Eq(200, import.Rows.Count, "200 PDFs listed");
            Pump(() => import.Rows.All(r => !r.IsChecking), 120);
            double checksDone = sw.Elapsed.TotalSeconds;
            True(import.Rows.Count(r => !r.CanSelect) == 30, "30 rows refused (10 over 100 pages, 10 password, 10 broken)");
            DuplexScanPDF.Notes.Pdf.PdfNoteResult? done = null;
            vm.ImportCompleted += r => done = r;
            import.SelectCommand.Execute(import.Rows.First(r => r.Name.StartsWith("p33-", StringComparison.Ordinal)));
            import.ImportCommand.Execute(null);
            Pump(() => done is not null, 60);
            True(done!.Ok && done.Pages == 33, "33-page note created: " + done.Message);
            Eq(217, vm.Entries.Count, "grid rescanned (216 + 1)");
            Measurements["n2_list_text_shown_s"] = Math.Round(listShown, 3);
            Measurements["n2_checks_and_thumbnails_200_s"] = Math.Round(checksDone, 3);
            Measurements["n2_max_ui_slice_s"] = Math.Round(_maxUiSlice, 3);
            True(listShown < 1.0, $"list text within 1 s ({listShown:0.000}s)");
            True(_maxUiSlice < 1.5, $"longest UI-thread slice {_maxUiSlice:0.000}s < 1.5s");
        }
        finally { Close(window, vm); }
    }

    /// <summary>Picture of the import screen (phone and desktop) for the user's own look.</summary>
    private static void PdfImportScreenshots()
    {
        string notes = NewDir("pdf-shot-notes"), pdfs = NewDir("pdf-shot-src");
        FakePdf(pdfs, "微積分 講義 第三章.pdf"); FakePdf(pdfs, "p101-整本課本.pdf"); FakePdf(pdfs, "pw-成績單.pdf"); FakePdf(pdfs, "會議資料.pdf");
        var env = PdfEnv(notes, new FakePdfEngine(), [pdfs]);
        string dir = _evidence ?? NewDir("shots-out");
        var shots = new List<string>();
        foreach (var (w, h, name) in new[] { (390.0, 844.0, "n2_import_phone_390x844"), (1100.0, 760.0, "n2_import_desktop_1100x760") })
        {
            var (window, vm) = Open(env, w, h);
            try
            {
                var import = OpenImportAndWait(vm);
                import.SelectCommand.Execute(import.Rows.First(r => r.CanSelect));
                Settle(0.3);
                using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
                string path = Path.Combine(dir, name + ".png");
                frame.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                True(new FileInfo(path).Length > 2000, name + " picture is not empty");
                shots.Add(Path.GetFileName(path));
            }
            finally { Close(window, vm); }
        }
        Measurements["n2_screenshots"] = shots;
    }

    /// <summary>Pictures of the phone-width grid, the desktop grid, list mode and a detail page, for the user's own look.</summary>
    private static void Screenshots()
    {
        string root = NewDir("shots");
        var docs = SmallCorpus(root);
        var now = DateTimeOffset.UtcNow;
        for (int i = 0; i < 6; i++)
        {
            var d = Note($"課堂筆記 第 {i + 1} 週", $"本週重點：第 {i + 1} 章。參考 [[專案計畫]]。", now.AddDays(-i * 3), "重點一", "重點二");
            var ink = new InkElement();
            for (int k = 0; k < 120; k++) ink.Samples.Add(new InkSample { X = 60 + k * 3, Y = 300 + 40 * Math.Sin(k / 8.0 + i), Pressure = 0.6 });
            d.Pages[0].Layers[0].Elements.Add(ink);
            Save(root, d);
        }
        string dir = _evidence ?? NewDir("shots-out");
        var env = NewEnv([root], out _, new FakeRecordings(docs["會議紀錄"].Id));
        var shots = new List<string>();
        void Shot(Window w, AllNotesViewModel vm, string name)
        {
            Pump(() => vm.VisibleCards.All(c => !c.IsNote || c.Preview is not null || c.HasProblem), 30);
            Settle(0.3);
            using var frame = w.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame for " + name);
            string path = Path.Combine(dir, name + ".png");
            frame.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            True(new FileInfo(path).Length > 2000, name + " picture is not empty");
            shots.Add(Path.GetFileName(path));
        }
        var (phone, vm1) = Open(env, 390, 844);
        try { Shot(phone, vm1, "n1_phone_390x844"); }
        finally { Close(phone, vm1); }
        var (desk, vm2) = Open(env, 1100, 760);
        try
        {
            Shot(desk, vm2, "n1_desktop_1100x760");
            vm2.IsListMode = true;
            Shot(desk, vm2, "n1_desktop_list");
            vm2.IsListMode = false;
            vm2.OpenCardCommand.Execute(vm2.VisibleCards.First(c => c.Title == "專案計畫"));
            Pump(() => vm2.Detail is { Loading: false } d && d.Pages.All(p => p.Preview is not null));
            Shot(desk, vm2, "n1_detail_backlinks");
        }
        finally { Close(desk, vm2); }
        Measurements["screenshots"] = shots;
    }
}

internal static class VisualQuery
{
    public static IEnumerable<T> GetVisualDescendantsOfType<T>(this Avalonia.Visual root) where T : Avalonia.Visual =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<T>();
}
