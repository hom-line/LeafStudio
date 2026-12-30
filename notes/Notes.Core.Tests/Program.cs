// NC N0 tests (PLAN_NOTES_CENTER 5, N0 acceptance ①-⑤ plus the PDF pre-check, plugins and engine bridge).
// No test framework package: a small runner, as DspEngine.Tests. Prints one line per test and a summary;
// with --evidence <dir> also writes results.txt and measurements.json there (CLAUDE.md rule 5).
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DuplexScanPDF.Notes.Audio;
using DuplexScanPDF.Notes.Canvas;
using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Links;
using DuplexScanPDF.Notes.Pdf;
using DuplexScanPDF.Notes.Plugins;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.Tests;

internal static partial class Program
{
    private static readonly List<(string Name, string Result, string Detail)> Results = [];
    private static readonly Dictionary<string, object> Measurements = [];
    private static string _temp = "";

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        string? evidence = Arg(args, "--evidence");
        string repo = FindRepo();
        string worker = Arg(args, "--engine") ?? Path.Combine(repo, "engine", "bin", EngineLock.WorkerExe);
        string lockPath = Arg(args, "--lock") ?? Path.Combine(repo, "engine", "engine.lock.json");
        string fixtures = Arg(args, "--fixtures") ?? Path.GetFullPath(Path.Combine(repo, "..", "DspEngine", "tests", "fixtures"));
        _temp = Path.Combine(Path.GetTempPath(), "LeafStudio-test-notes-n0-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_temp);
        try
        {
            Run("vendor-hashes", () => VendorHashes(repo));
            Run("no-network-code", () => NoNetworkCode(repo));
            Run("links-parse", LinksParse);
            Run("links-rewrite", LinksRewrite);
            Run("index-statuses-preview-links", IndexBasics);
            Run("index-incremental", IndexIncremental);
            Run("index-store-rebuildable", IndexStore);
            Run("index-216-second-open", Index216);
            Run("graph-rules", GraphRules);
            Run("graph-parity-r5j", GraphParity);
            Run("graph-layout-deterministic", GraphLayoutDeterministic);
            Run("graph-layout-quality", GraphLayoutQuality);
            Run("graph-limit-2000", GraphLimit2000);
            Run("suggestions-rename-plan", SuggestionsAndRename);
            Run("links-short-id", LinksShortId);
            Run("edit-keeps-structure", EditKeepsStructure);
            Run("edit-refusals", EditRefusals);
            Run("precheck-conflict-copy-preserves-snapshot", PrecheckConflictCopyPreservesSnapshot);
            Run("rename-apply-and-restore", RenameApplyAndRestore);
            Run("rename-fault-third-file", RenameFaultThirdFile);
            Run("restore-points-keep-20", RestoreKeep20);
            Run("concurrent-external-edit-after-check", ConcurrentExternalEditAfterCheck);
            Run("conflict-copy-case-a-single", ConflictCopyCaseASingle);
            Run("conflict-copy-case-a-multi-skip", ConflictCopyCaseAMultiSkip);
            Run("q18-claude-rename-own-edit-conflict-precheck", RenameOwnEditConflictPrecheck);
            Run("q18-claude-rename-own-edit-conflict-no-snapshot", RenameOwnEditConflictNoSnapshot);
            Run("q18-claude-rename-own-edit-conflict-during-write", RenameOwnEditConflictDuringWrite);
            Run("conflict-copy-name-collision-numbering", ConflictCopyNameCollisionNumbering);
            Run("no-conflict-leaves-bak-removes-guid-bak", NoConflictLeavesBakRemovesGuidBak);
            Run("restore-case-b-conflict-copy", RestoreCaseBConflictCopy);
            Run("failure-path-conflict-copy-move-leaves-backup", FailurePathConflictCopyMoveLeavesBackup);
            Run("file-replace-failure-keeps-original", FileReplaceFailureKeepsOriginal);
            Run("q18-hf2-atomic-concurrent-writers", ConcurrentWritersSameConflictCopyName);
            Run("q18-hf2-atomic-target-exists-increments", ConflictCopyTargetExistsIncrementsNumberWithoutOverwrite);
            Run("q18-hf2-atomic-error-leaves-files-untouched", ConflictCopyErrorLeavesExistingFilesUntouched);
            Run("q18-hf2-atomic-failure-preserves-temp-edits", ConflictCopyFailurePreservesTemporaryFileWithUserEdits);
            Run("q18-hf2-atomic-unique-document-id", ConflictCopyHasNewUniqueDocumentId);
            Run("q18-hf2-atomic-preserves-assets-and-zip", ConflictCopyPreservesAllAssetsAndZipIntegrity);
            Run("q18-hf2-restore-failure-preserves-backup", RestoreCaseBFailureLeavesBackupAndReportsFailure);
            Run("q18-hf3-restore-result-api-compatibility", RestoreResultApiCompatibility);
            Run("canvas-roundtrip", CanvasRoundTrip);
            Run("canvas-refuses-bad-files", CanvasRefusals);
            Run("canvas-resolver", CanvasResolverTest);
            Run("canvas-session-edit-undo", CanvasSessionEdit);
            Run("canvas-save-reopen-identical", CanvasSaveReopen);
            Run("canvas-create-race-keeps-existing", CanvasCreateCollision);
            Run("canvas-sources-never-written", CanvasSourcesUntouched);
            Run("canvas-save-failure-keeps-original", CanvasSaveFailure);
            Run("json-canvas-export-preview", JsonCanvasExportPreview);
            Run("json-canvas-export-race-keeps-existing", JsonCanvasExportCollision);
            Run("plugins", PluginsTest);
            Run("pdf-preflight-fake-engine", PdfFake);
            Run("pdf-list-and-name", PdfListAndName);
            Run("pdf-list-topk-truncation", PdfListTopKAndTruncation);
            Run("pdf-list-boundaries-order-unreadable", PdfListBoundariesOrderUnreadable);
            Run("pdf-note-builder-fake-engine", PdfNoteFake);
            Run("pdf-source-folders", PdfSources);
            Run("thumbnail-cache", ThumbCache);
            Run("audio-mci-short-path", MciShortPath);
            Run("engine-lock-check", EngineLockCheck);
            RunMarkdown();          // LN1
            RunMarkdownEdit();          // LN2
            RunKnowledge();          // LN3
            RunHistory();          // LN4
            var check = File.Exists(worker) && File.Exists(lockPath) ? EngineLock.Check(worker, lockPath) : null;
            if (check is null || !check.Verified || !Directory.Exists(fixtures))
            {
                string why = check is null ? "engine not installed" : !check.Verified ? check.Code : "fixtures missing";
                Results.Add(("engine-preflight-real", "NOT_RUN", why));
                Results.Add(("engine-thumbnail-real", "NOT_RUN", why));
                Results.Add(("engine-pdf-to-new-note-real", "NOT_RUN", why));
                Console.WriteLine($"NOT_RUN engine-preflight-real / engine-thumbnail-real / engine-pdf-to-new-note-real: {why}");
            }
            else
            {
                Run("engine-preflight-real", () => EnginePreflight(worker, lockPath, fixtures));
                Run("engine-thumbnail-real", () => EngineThumbnail(worker, lockPath, fixtures));
                Run("engine-pdf-to-new-note-real", () => EnginePdfToNote(worker, lockPath, fixtures));
            }
        }
        finally
        {
            try { Directory.Delete(_temp, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        int pass = Results.Count(r => r.Result == "PASS"), fail = Results.Count(r => r.Result == "FAIL"), notRun = Results.Count(r => r.Result == "NOT_RUN");
        string summary = $"NOTES CORE N0: {pass} PASS, {fail} FAIL, {notRun} NOT_RUN";
        Console.WriteLine(summary);
        if (evidence is not null)
        {
            Directory.CreateDirectory(evidence);
            File.WriteAllLines(Path.Combine(evidence, "results.txt"),
                Results.Select(r => $"{r.Result}\t{r.Name}\t{r.Detail}").Append(summary), Encoding.UTF8);
            File.WriteAllText(Path.Combine(evidence, "measurements.json"),
                JsonSerializer.Serialize(Measurements, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
        }
        return fail == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ runner
    private static void Run(string name, Action test)
    {
        try
        {
            test();
            Results.Add((name, "PASS", ""));
            Console.WriteLine("PASS " + name);
        }
        catch (Exception ex)
        {
            string detail = ex.GetType().Name + ": " + ex.Message.Replace('\n', ' ');
            Results.Add((name, "FAIL", detail));
            Console.WriteLine("FAIL " + name + " -- " + detail);
        }
    }

    private static void True(bool condition, string what)
    {
        if (!condition) throw new InvalidOperationException("expected: " + what);
    }

    private static void Eq<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{what}: expected <{expected}>, got <{actual}>");
    }

    private static void Throws<TEx>(Action action, string what) where TEx : Exception
    {
        try { action(); }
        catch (TEx) { return; }
        catch (Exception ex) { throw new InvalidOperationException($"{what}: expected {typeof(TEx).Name}, got {ex.GetType().Name}: {ex.Message}"); }
        throw new InvalidOperationException($"{what}: expected {typeof(TEx).Name}, nothing thrown");
    }

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static string FindRepo()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "engine", "engine.lock.json")) && Directory.Exists(Path.Combine(d.FullName, "notes")))
                return d.FullName;
        throw new DirectoryNotFoundException("DuplexScanPDF repo root not found.");
    }

    private static string NewDir(string name)
    {
        string d = Path.Combine(_temp, name + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(d);
        return d;
    }

    private static NoteDocument Note(string title, string? flow = null, params string[] texts)
    {
        var layer = new NoteLayer();
        double y = 10;
        foreach (string t in texts) { layer.Elements.Add(new TextElement { Text = t, X = 10, Y = y }); y += 40; }
        return new NoteDocument
        {
            Title = title,
            Pages = [new NotePage { Name = "1", FlowText = flow, Layers = [layer] }],
        };
    }

    private static string Save(string dir, NoteDocument doc, string? file = null)
    {
        string path = Path.Combine(dir, (file ?? doc.Title) + ".tnote");
        NoteArchive.Save(doc, path);
        return path;
    }

    // ------------------------------------------------------------------ vendor / policy
    private static void VendorHashes(string repo)
    {
        string dir = Path.Combine(repo, "notes", "Notes.Core", "Vendor", "TestNotes");
        var rows = File.ReadAllLines(Path.Combine(dir, "PROVENANCE.md"))
            .Where(l => l.StartsWith("| ", StringComparison.Ordinal) && l.Contains(".cs |", StringComparison.Ordinal))
            .Select(l => l.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)).ToList();
        Eq(54, rows.Count, "vendored file rows (S4.6 adds InkEditingOperations.cs; S4.6b NotePageOperations, SmartAlignment, GeometryPrecisionEditing; S4.6c the PDF export plans and PdfAdapterContracts; S4.6e import/export/portable/review and their audio dependencies; S4.6d1 recording, timeline and playback; S4.6d2 session management, recycle, quarantine, advanced audio)");
        foreach (var r in rows) Eq(r[1], SafeHash(Path.Combine(dir, r[0])), "SHA-256 of " + r[0]);
        Eq(54, Directory.GetFiles(dir, "*.cs").Length, "vendored .cs files (no extra file)");
        string refDir = Path.Combine(repo, "notes", "Notes.Core.Tests", "Reference");
        foreach (var r in File.ReadAllLines(Path.Combine(refDir, "README.md")).Where(l => l.Contains(".cs |", StringComparison.Ordinal))
                     .Select(l => l.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)))
            Eq(r[1], SafeHash(Path.Combine(refDir, r[0])), "SHA-256 of reference " + r[0]);
    }

    private static string SafeHash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static string SafeHashBytes(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    /// <summary>CLAUDE.md rule 8 / PLAN 6: no network code in the notes core (the engine is a local child process).</summary>
    private static void NoNetworkCode(string repo)
    {
        string[] banned = ["System.Net.Http", "HttpClient", "WebClient", "WebRequest", "System.Net.Sockets", "TcpClient", "UdpClient", "Dns.", "ClientWebSocket"];
        var hits = Directory.GetFiles(Path.Combine(repo, "notes", "Notes.Core"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(f => banned.Where(b => File.ReadAllText(f).Contains(b, StringComparison.Ordinal)).Select(b => Path.GetFileName(f) + ":" + b))
            .ToList();
        Eq(0, hits.Count, "network APIs found: " + string.Join(", ", hits));
    }

    // ------------------------------------------------------------------ links
    private static void LinksParse()
    {
        var m = WikiLinks.Parse("見 [[ 數學 ]] 與 [[物理|力學]]、[[]]、[[a\nb]]、[[x[y]]、[[" + new string('長', 101) + "]]");
        Eq(2, m.Count, "matches");
        Eq("數學", m[0].Target, "trimmed target");
        Eq(null, m[0].Alias, "no alias");
        Eq("物理", m[1].Target, "target before |");
        Eq("力學", m[1].Alias, "alias");
        Eq("Café", WikiLinks.NormalizeTitle("Cafe\u0301"), "NFC");
        Eq(200, WikiLinks.Parse(string.Concat(Enumerable.Repeat("[[t]]", 250))).Count, "200 per text");
        True(WikiLinks.IsLinkableTitle("筆記 A") && !WikiLinks.IsLinkableTitle("a|b") && !WikiLinks.IsLinkableTitle(" ") &&
             !WikiLinks.IsLinkableTitle(new string('x', 101)), "linkable titles");
        string text = "第一行\n這一行提到 [[目標]] 喔\n第三行";
        Eq("這一行提到 [[目標]] 喔", WikiLinks.Context(text, WikiLinks.Parse(text)[0]), "context line");
        string longLine = new string('甲', 100) + "[[目標]]" + new string('乙', 100);
        string ctx = WikiLinks.Context(longLine, WikiLinks.Parse(longLine)[0]);
        True(ctx.Length <= 82 && ctx.Contains("[[目標]]", StringComparison.Ordinal), "long context cut around the link: " + ctx);
    }

    private static void LinksRewrite()
    {
        var (text, n) = WikiLinks.RewriteTarget("[[舊]] [[舊|別名]] [[ 舊 ]] [[舊的]] [[OLD]]", "舊", "新標題");
        Eq("[[新標題]] [[新標題|別名]] [[新標題]] [[舊的]] [[OLD]]", text, "rewritten text");
        Eq(3, n, "count");
        Eq(1, WikiLinks.RewriteTarget("[[old]]", "OLD", "New").Count, "case-insensitive");
        Throws<ArgumentException>(() => WikiLinks.RewriteTarget("[[a]]", "a", "b|c"), "bad new title");
    }

    // ------------------------------------------------------------------ index
    private sealed class FakeRecordings(params Guid[] ids) : IRecordingProbe
    {
        public HashSet<Guid> Ids { get; } = [.. ids];
        public bool HasRecording(Guid documentId) => Ids.Contains(documentId);
    }

    private static void IndexBasics()
    {
        string root = NewDir("basics");
        var a = Note("甲筆記", "第一行\n連到 [[乙筆記]] 和 [[不存在]]\n第三行\n第四行");
        var b = Note("乙筆記", null, "手寫旁的文字 [[甲筆記|回去]]");
        Save(root, a); Save(root, b);
        File.WriteAllText(Path.Combine(root, "外部.md"), "# md");
        File.WriteAllBytes(Path.Combine(root, "壞掉.tnote"), [1, 2, 3, 4]);
        File.WriteAllText(Path.Combine(root, "不認得.docx"), "x");
        var probe = new FakeRecordings(b.Id);
        var r = NotesIndexer.Refresh([root], null, probe);
        Eq(4, r.Entries.Count, "entries (.docx ignored)");
        var ea = r.Entries.Single(e => e.Title == "甲筆記");
        Eq(NotesIndexer.Verified, ea.Status, "status");
        Eq(a.Id, ea.DocumentId, "id");
        Eq("第一行\n連到 [[乙筆記]] 和 [[不存在]]\n第三行", ea.PreviewText, "preview = first 3 lines");
        Eq(2, ea.Links.Count, "links of 甲");
        Eq(false, ea.HasRecording, "甲 has no recording");
        var eb = r.Entries.Single(e => e.Title == "乙筆記");
        Eq(true, eb.HasRecording, "乙 has recording");
        Eq("回去", eb.Links[0].Alias, "alias kept");
        Eq(SafeHash(Path.Combine(root, "乙筆記.tnote")), eb.Sha256, "sha");
        // LN1 (user 2026-12-26, M2 A): a strict UTF-8 .md is a Markdown note now; other .md files stay preview only
        Eq(NotesIndexer.MdOk, r.Entries.Single(e => e.Kind == ".md").Status, "md is a Markdown note");
        string other = NewDir("basics-md-preview");
        File.WriteAllBytes(Path.Combine(other, "big5.md"), [0xA4, 0xA4, 0xA4, 0xE5, 0x0A]);
        using (var big = File.Create(Path.Combine(other, "big.md"))) big.SetLength(5L * 1024 * 1024 + 1);
        var pr = NotesIndexer.Refresh([other], null);
        Eq(NotesIndexer.ExternalPreviewOnly, pr.Entries.Single(e => e.Title == "big5").Status, "non-UTF-8 md preview only");
        Eq(NotesIndexer.ExternalPreviewOnly, pr.Entries.Single(e => e.Title == "big").Status, "md over 5 MB preview only");
        True(r.Entries.Single(e => e.Title == "壞掉").Status.StartsWith("INVALID: ", StringComparison.Ordinal), "broken note listed as INVALID");
        // recording probe on a real folder layout (test_notes audio sidecar names)
        string audio = NewDir("audio");
        var probeDir = new TestNotesRecordingProbe(_ => audio);
        Eq(false, probeDir.HasRecording(a.Id), "empty audio folder");
        string stem = Guid.NewGuid().ToString("N");
        File.WriteAllText(Path.Combine(audio, stem + ".json"), "{}");
        Eq(false, probeDir.HasRecording(a.Id), "json without wav");
        File.WriteAllBytes(Path.Combine(audio, stem + ".wav"), [0]);
        Eq(true, probeDir.HasRecording(a.Id), "json + wav");
    }

    private static void IndexIncremental()
    {
        string root = NewDir("incr");
        var docs = Enumerable.Range(1, 5).Select(i => Note("筆記" + i, "內容 " + i)).ToList();
        foreach (var d in docs) Save(root, d);
        var probe = new FakeRecordings();
        var first = NotesIndexer.Refresh([root], null, probe);
        Eq(5, first.Reloaded, "first reload");
        var second = NotesIndexer.Refresh([root], first.Entries, probe);
        Eq(0, second.Reloaded, "second: nothing re-read");
        Eq(5, second.Reused, "second: all reused");
        probe.Ids.Add(docs[0].Id);
        var withRec = NotesIndexer.Refresh([root], second.Entries, probe);
        Eq(true, withRec.Entries.Single(e => e.DocumentId == docs[0].Id).HasRecording, "recording flag re-checked on reuse");
        docs[1].Title = "改過的標題";
        Save(root, docs[1], "筆記2");
        File.SetLastWriteTimeUtc(Path.Combine(root, "筆記2.tnote"), DateTime.UtcNow.AddSeconds(5));
        var third = NotesIndexer.Refresh([root], withRec.Entries, probe);
        Eq(1, third.Reloaded, "only the changed note re-read");
        Eq("改過的標題", third.Entries.Single(e => e.DocumentId == docs[1].Id).Title, "new title");
        File.Delete(Path.Combine(root, "筆記3.tnote"));
        File.Delete(Path.Combine(root, "筆記2.tnote.bak"));
        var fourth = NotesIndexer.Refresh([root], third.Entries, probe);
        Eq(1, fourth.Removed, "deleted note removed");
        Eq(4, fourth.Entries.Count(e => e.Kind == ".tnote"), "4 notes left");
    }

    private static void IndexStore()
    {
        string root = NewDir("store");
        Save(root, Note("A", "[[B]]")); Save(root, Note("B", "x"));
        string cache = Path.Combine(NewDir("cache"), "index.json");
        var r = NotesIndexer.Refresh([root], null);
        NotesIndexStore.Save(cache, r.Entries);
        var back = NotesIndexStore.LoadOrEmpty(cache, out string? problem);
        Eq(null, problem, "no problem");
        Eq(JsonSerializer.Serialize(r.Entries), JsonSerializer.Serialize(back), "round trip identical");
        // delete the cache: rebuilding gives the same entries (cache is only a cache, acceptance ⑤)
        File.Delete(cache);
        var empty = NotesIndexStore.LoadOrEmpty(cache, out problem);
        Eq(0, empty.Count, "missing cache = empty");
        var rebuilt = NotesIndexer.Refresh([root], empty);
        Eq(JsonSerializer.Serialize(r.Entries), JsonSerializer.Serialize(rebuilt.Entries), "rebuilt identical");
        File.WriteAllText(cache, "{not json");
        empty = NotesIndexStore.LoadOrEmpty(cache, out problem);
        True(empty.Count == 0 && problem is not null, "bad cache = empty + problem");
        File.WriteAllText(cache, "{\"Format\":\"other/9\",\"Entries\":[]}");
        NotesIndexStore.LoadOrEmpty(cache, out problem);
        True(problem is not null, "wrong format refused");
    }

    private static void Index216()
    {
        string root = NewDir("n216");
        var rnd = new Random(216);
        for (int i = 0; i < 216; i++)
        {
            var doc = Note($"筆記 {i:000}", $"第 {i} 篇。連到 [[筆記 {rnd.Next(216):000}]]\n" + new string('字', 400));
            var ink = new InkElement();
            for (int k = 0; k < 400; k++) ink.Samples.Add(new InkSample { X = k, Y = k % 50, Pressure = 0.5 });
            doc.Pages[0].Layers[0].Elements.Add(ink);
            Save(root, doc);
        }
        var probe = new FakeRecordings();
        var sw = Stopwatch.StartNew();
        var first = NotesIndexer.Refresh([root], null, probe);
        double t1 = sw.Elapsed.TotalSeconds;
        var times = new List<double>();
        for (int run = 0; run < 5; run++)
        {
            sw.Restart();
            var again = NotesIndexer.Refresh([root], first.Entries, probe);
            times.Add(sw.Elapsed.TotalSeconds);
            Eq(0, again.Reloaded, "second open re-reads nothing");
        }
        times.Sort();
        double t2 = times[2];
        Measurements["index216_first_s"] = Math.Round(t1, 4);
        Measurements["index216_second_median_s"] = Math.Round(t2, 4);
        Measurements["index216_ratio"] = Math.Round(t2 / t1, 4);
        Console.WriteLine($"     216 notes: first {t1:0.000} s, second (median of 5) {t2:0.000} s");
        Eq(216, first.Entries.Count, "216 entries");
        True(t2 < t1 * 0.2, $"second open < 20% of first ({t2:0.000} vs {t1:0.000})");
    }

    // ------------------------------------------------------------------ graph
    private static List<NoteIndexEntry> Corpus(out Dictionary<string, Guid> ids)
    {
        string root = NewDir("graph");
        var notes = new[]
        {
            Note("A", "[[B]] [[C]] [[A]] [[B|again]] [[無]]"),
            Note("B", null, "[[C]]"),
            Note("C", "[[同名]]"),
            Note("同名", "x"), Note("同名", "y"),
            Note("孤單", "沒有連結"),
            Note("D", "[[b]]"),
        };
        for (int i = 0; i < notes.Length; i++) Save(root, notes[i], "n" + i);
        var dup = Note("A 的複本", "[[C]]");
        dup.Id = notes[0].Id;
        Save(root, dup, "zz-dup");
        ids = notes.GroupBy(n => n.Title).ToDictionary(g => g.Key, g => g.First().Id);
        return NotesIndexer.Refresh([root], null).Entries.ToList();
    }

    private static void GraphRules()
    {
        var entries = Corpus(out var id);
        var g = LinkGraph.Build(entries);
        Eq(7, g.Nodes.Count, "nodes (duplicate identity excluded)");
        True(g.Issues.Any(i => i.StartsWith("Duplicate document identity", StringComparison.Ordinal)), "duplicate reported");
        True(g.Issues.Any(i => i == "Ambiguous WikiLink target: 同名"), "ambiguous reported");
        var edges = g.Edges.Select(e => (e.From, e.To)).ToHashSet();
        True(edges.SetEquals(new[] { (id["A"], id["B"]), (id["A"], id["C"]), (id["B"], id["C"]), (id["D"], id["B"]) }), "edges: " + edges.Count);
        Eq("[[B]] [[C]] [[A]] [[B|again]] [[無]]", g.Edges.First(e => e.From == id["A"] && e.To == id["B"]).Context, "edge context");
        Eq(1, g.Unresolved.Count(u => u.Target == "無"), "unresolved link");
        var back = g.Backlinks(id["B"]).Select(b => b.Source.Title).ToList();
        True(back.SequenceEqual(["A", "D"]), "backlinks of B: " + string.Join(",", back));
        True(g.Orphans().Select(o => o.Title).Order().SequenceEqual(["同名", "同名", "孤單"]), "orphans");
        Eq(2, g.Neighborhood(id["D"], 1).Nodes.Count, "D depth 1");
        Eq(4, g.Neighborhood(id["D"], 2).Nodes.Count, "D depth 2");
        Throws<InvalidDataException>(() => LinkGraph.Build(entries, maxDocuments: 3), "over the limit refused (no silent cut)");
    }

    // ------------------------------------------------------------------ N4: graph layout
    private static (List<Guid> Nodes, List<(Guid, Guid)> Edges) RandomGraph(int n, int edgesPerNode, int seed)
    {
        var rnd = new Random(seed);
        var nodes = Enumerable.Range(0, n).Select(i => new Guid(i + 1, 0, 0, new byte[8])).ToList();
        var edges = new List<(Guid, Guid)>();
        for (int i = 0; i < n; i++)
            for (int k = 0; k < edgesPerNode; k++) edges.Add((nodes[i], nodes[rnd.Next(n)]));
        return (nodes, edges);
    }

    /// <summary>N4 ⑤: same notes and links → same positions, whatever order they come in; cancel works; no NaN.</summary>
    private static void GraphLayoutDeterministic()
    {
        foreach (int n in new[] { 60, 700 })   // 700 uses Barnes–Hut
        {
            var (nodes, edges) = RandomGraph(n, 1, n);
            var a = new GraphLayout(nodes, edges).Run(iterations: 120);
            var shuffled = nodes.OrderBy(g => g.GetHashCode()).Reverse().ToList();
            var b = new GraphLayout(shuffled, Enumerable.Reverse(edges).Select(e => (e.Item2, e.Item1))).Run(iterations: 120);
            True(a.Ids.SequenceEqual(b.Ids), $"n={n}: same node order");
            True(a.X.SequenceEqual(b.X) && a.Y.SequenceEqual(b.Y), $"n={n}: identical positions");
            True(a.X.Concat(a.Y).All(double.IsFinite), $"n={n}: all finite");
        }
        var (bn, be) = RandomGraph(800, 1, 3);
        using var cts = new CancellationTokenSource();
        int reports = 0;
        Throws<OperationCanceledException>(() => new GraphLayout(bn, be).Run(cts.Token, p => { if (++reports == 2) cts.Cancel(); }, iterations: 300, reportEvery: 10),
            "cancel stops the layout");
        Eq(2, reports, "cancelled right after the second report");
        var empty = new GraphLayout([], []).Run();
        True(empty.Final && empty.X.Length == 0, "empty graph");
        var one = new GraphLayout([Guid.NewGuid()], []).Run();
        True(one.X.All(double.IsFinite), "single node");
    }

    /// <summary>The picture is usable: linked notes end up closer than unlinked ones, notes do not sit on top of
    /// each other, and 2,000 notes (NC-D7) lay out in a few seconds on a background thread.</summary>
    private static void GraphLayoutQuality()
    {
        foreach (int n in new[] { 200, 2000 })
        {
            var (nodes, edges) = RandomGraph(n, 1, 7);
            var sw = Stopwatch.StartNew();
            var layout = new GraphLayout(nodes, edges);
            var p = layout.Run();
            double seconds = sw.Elapsed.TotalSeconds;
            Measurements[$"n4_layout_{n}_nodes_s"] = Math.Round(seconds, 3);
            var at = p.Ids.Select((id, i) => (id, i)).ToDictionary(t => t.id, t => t.i);
            double D(int i, int j) => Math.Sqrt((p.X[i] - p.X[j]) * (p.X[i] - p.X[j]) + (p.Y[i] - p.Y[j]) * (p.Y[i] - p.Y[j]));
            var linked = edges.Where(e => e.Item1 != e.Item2).Select(e => D(at[e.Item1], at[e.Item2])).ToList();
            var rnd = new Random(1);
            var random = Enumerable.Range(0, 2000).Select(_ => D(rnd.Next(n), rnd.Next(n))).Where(d => d > 0).ToList();
            double ml = linked.Order().ElementAt(linked.Count / 2), mr = random.Order().ElementAt(random.Count / 2);
            True(ml < mr * 0.6, $"n={n}: linked median {ml:0.0} < 0.6 × random median {mr:0.0}");
            int close = 0;
            var grid = new Dictionary<(long, long), List<int>>();
            for (int i = 0; i < n; i++)
            {
                var key = ((long)Math.Floor(p.X[i] / 5), (long)Math.Floor(p.Y[i] / 5));
                if (!grid.TryGetValue(key, out var l)) grid[key] = l = [];
                l.Add(i);
            }
            foreach (var cell in grid.Values) close += cell.Count * (cell.Count - 1) / 2;
            True(close <= n / 100 + 1, $"n={n}: {close} pairs within the same 5-unit cell (overlap)");
            True(seconds < 10, $"n={n}: layout {seconds:0.00}s");
        }
    }

    /// <summary>NC-D7: the limit is 2,000; 2,001 is refused (the screen then shows a local graph), 2,000 builds.</summary>
    private static void GraphLimit2000()
    {
        Eq(2000, LinkGraph.DefaultMaxDocuments, "NC-D7 limit");
        var entries = Enumerable.Range(0, 2001).Select(i => new NoteIndexEntry
        {
            Path = $@"C:\x\n{i:0000}.tnote", Kind = ".tnote", Root = @"C:\x", Status = NotesIndexer.Verified,
            DocumentId = new Guid(i + 1, 0, 0, new byte[8]), Title = $"筆記 {i:0000}",
            Links = [new NoteLink($"筆記 {(i + 1) % 2001:0000}", null, "")],
        }).ToList();
        Throws<InvalidDataException>(() => LinkGraph.Build(entries), "2,001 notes refused with the default limit");
        var sw = Stopwatch.StartNew();
        var g = LinkGraph.Build(entries.Take(2000));
        Eq(2000, g.Nodes.Count, "2,000 notes build");
        var local = g.Neighborhood(g.Nodes[1000].Id, 2);
        Eq(5, local.Nodes.Count, "chain: depth 2 around the middle = 5 notes");
        Eq(0, g.Orphans().Count, "chain: no orphans");
        Measurements["n4_graph_build_2000_s"] = Math.Round(sw.Elapsed.TotalSeconds, 3);
    }

    private static void GraphParity()
    {
        var entries = Corpus(out _);
        var mine = LinkGraph.Build(entries.Where(e => Path.GetFileName(e.Path) != "zz-dup.tnote"));
        var root = Path.GetDirectoryName(entries[0].Path)!;
        var refEntries = NotesCenterIndex.Scan(new NotesCenterSettings { Roots = [root] })
            .Where(e => Path.GetFileName(e.Path) != "zz-dup.tnote");
        var reference = KnowledgeGraphIndex.Build(refEntries);
        var a = mine.Edges.Select(e => $"{e.From}>{e.To}:{e.Label}").Order().ToList();
        var b = reference.Edges.Select(e => $"{e.From}>{e.To}:{e.Label}").Order().ToList();
        True(a.SequenceEqual(b), $"edges differ from test_notes R5-J: {a.Count} vs {b.Count}");
        foreach (var n in mine.Nodes)
            True(mine.Backlinks(n.Id).Select(x => x.Source.Id).Order().SequenceEqual(reference.Backlinks(n.Id).Select(x => x.DocumentId).Order()), "backlinks of " + n.Title);
    }

    private static void SuggestionsAndRename()
    {
        var entries = Corpus(out var id);
        var s = TitleSuggestions.Find(entries, "同");
        True(s.Count == 2 && s.All(x => x.Ambiguous), "ambiguous suggestions marked");
        var all = TitleSuggestions.Find(entries, "", max: 3);
        Eq(3, all.Count, "max");
        var plan = RenamePlanner.Plan(entries, id["B"], "B2");
        True(plan.CanApply, "plan ok: " + string.Join(",", plan.Problems));
        True(plan.Notes.Select(n => n.Title).Order().SequenceEqual(["A", "D"]), "notes to change");
        Eq(2, plan.Notes.Single(n => n.Title == "A").Links, "A has two [[B]]");
        True(RenamePlanner.Plan(entries, id["B"], "C").Problems.Contains("NEW_TITLE_TAKEN"), "taken");
        True(RenamePlanner.Plan(entries, id["B"], "x|y").Problems.Contains("NEW_TITLE_NOT_LINKABLE"), "not linkable");
        True(RenamePlanner.Plan(entries, id["同名"], "新").Problems.Contains("OLD_TITLE_AMBIGUOUS"), "old ambiguous");
        var before = entries.Where(e => e.IsVerifiedNote).Select(e => SafeHash(e.Path)).ToList();
        _ = RenamePlanner.Plan(entries, id["B"], "B2");
        True(before.SequenceEqual(entries.Where(e => e.IsVerifiedNote).Select(e => SafeHash(e.Path))), "planning writes nothing");
    }

    // ------------------------------------------------------------------ N3: short ID, editor, rename
    /// <summary>NC-D3: [[標題|顯示#id=前8碼]] picks one of several notes with the same title; without it the
    /// title stays ambiguous (not linked), exactly as before.</summary>
    private static void LinksShortId()
    {
        var m = WikiLinks.Parse("[[同名|看這篇#id=ABCDEF12]] [[同名|#id=abcdef12]] [[x|y#id=123]] [[同名]]");
        Eq(4, m.Count, "matches");
        Eq("同名", m[0].Target, "target");
        Eq("看這篇", m[0].Alias, "alias without the id");
        Eq("abcdef12", m[0].IdPrefix, "id (lower case)");
        Eq(null, m[1].Alias, "id only: no alias");
        Eq("abcdef12", m[1].IdPrefix, "id only");
        Eq("y#id=123", m[2].Alias, "7 digits is not an id");
        Eq(null, m[2].IdPrefix, "no id");
        Eq(null, m[3].IdPrefix, "plain link");
        var g = new Guid("abcdef12-0000-0000-0000-000000000001");
        Eq("abcdef12", WikiLinks.ShortId(g), "short id");
        Eq("[[標題|#id=abcdef12]]", WikiLinks.Format("標題", null, g), "format with id");
        Eq("[[標題|看#id=abcdef12]]", WikiLinks.Format(" 標題 ", "看", g), "format alias + id");
        Eq("[[標題]]", WikiLinks.Format("標題"), "format plain");
        Eq(null, WikiLinks.Format("a|b"), "not linkable");
        Eq(null, WikiLinks.Format(new string('長', 95), null, g), "too long with id");
        var back = WikiLinks.Parse(WikiLinks.Format("標題", "看", g)!).Single();
        True(back.Target == "標題" && back.Alias == "看" && back.IdPrefix == "abcdef12", "format → parse round trip");

        string root = NewDir("shortid");
        var x = Note("同名", "x"); var y = Note("同名", "y");
        var from = Note("來源", $"[[同名]] [[同名|第二篇#id={WikiLinks.ShortId(y.Id)}]]");
        Save(root, x, "x"); Save(root, y, "y"); Save(root, from, "from");
        var entries = NotesIndexer.Refresh([root], null).Entries.ToList();
        var linkOf = entries.Single(e => e.DocumentId == from.Id).Links;
        Eq(WikiLinks.ShortId(y.Id), linkOf[1].IdPrefix, "index keeps the short id");
        var graph = LinkGraph.Build(entries);
        var edges = graph.Edges.Where(e => e.From == from.Id).ToList();
        Eq(1, edges.Count, "only the id link is linked");
        Eq(y.Id, edges[0].To, "id link goes to the right note");
        True(graph.Issues.Contains("Ambiguous WikiLink target: 同名"), "plain [[同名]] still ambiguous");
        Eq(0, graph.Backlinks(x.Id).Count, "the other note gets no backlink");
        // the cache format changed with the short id: an old /1 cache is refused and rebuilt
        string cache = Path.Combine(NewDir("cache1"), "index.json");
        File.WriteAllText(cache, "{\"Format\":\"dsp.notes-index/1\",\"Entries\":[]}");
        _ = NotesIndexStore.LoadOrEmpty(cache, out string? problem);
        True(problem is not null, "old /1 cache refused");
        NotesIndexStore.Save(cache, entries);
        var reread = NotesIndexStore.LoadOrEmpty(cache, out problem);
        True(problem is null && reread.Single(e => e.DocumentId == from.Id).Links[1].IdPrefix == WikiLinks.ShortId(y.Id), "/2 cache keeps the id");
    }

    /// <summary>A note with ink, an image asset, a text box and two pages, as test_notes saves it.</summary>
    private static (string Path, NoteDocument Doc) RichNote(string dir, string title)
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 9, 9, 9];
        string asset = Convert.ToHexString(SHA256.HashData(png)).ToLowerInvariant();
        var doc = Note(title, "第一頁 [[乙]]", "方塊 [[乙|別名]]");
        doc.Pages[0].Layers[0].Elements.Add(new InkElement { Samples = [new InkSample { X = 1, Y = 2 }, new InkSample { X = 30, Y = 40 }] });
        doc.Pages[0].Layers[0].Elements.Add(new ImageElement { AssetId = asset, X = 50, Y = 50 });
        doc.Pages.Add(new NotePage { Name = "2", FlowText = null, Layers = [new NoteLayer()] });
        string path = Path.Combine(dir, title + ".tnote");
        NoteArchive.Save(doc, path, new Dictionary<string, byte[]> { [asset] = png });
        return (path, doc);
    }

    private static NoteIndexEntry EntryOf(string root, string path) =>
        NotesIndexer.Refresh([root], null).Entries.Single(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));

    /// <summary>N3 ⑤⑥: the simple editor changes only title and FlowText; ZIP entries, SchemaVersion, element kinds,
    /// assets stay; the vendored test_notes R5-K NoteArchive.Load + DocumentValidator and the R5-J reference index read it.</summary>
    private static void EditKeepsStructure()
    {
        string root = NewDir("edit");
        var (path, _) = RichNote(root, "甲");
        var store = new RestorePointStore(NewDir("restore"));
        var entry = EntryOf(root, path);
        var before = NoteArchive.Load(path);
        var zipBefore = NoteTextWriter.ZipNames(path);
        string oldSha = entry.Sha256;
        var (title, flows) = FlowTextEditor.Read(entry);
        Eq("甲", title, "read title");
        True(flows.SequenceEqual(["第一頁 [[乙]]", ""]), "read flow texts");
        var r = FlowTextEditor.Save(store, entry, "甲（改）", ["第一頁改了 [[乙]]", "第二頁新文字"]);
        True(r.Completed && r.Written == 1, "saved: " + string.Join(",", r.Refused.Concat(r.Items.Select(i => i.Status + i.Error))));
        var after = NoteArchive.Load(path);
        DocumentValidator.Validate(after.Document);
        Eq("甲（改）", after.Document.Title, "title");
        Eq("第一頁改了 [[乙]]", after.Document.Pages[0].FlowText, "flow 1");
        Eq("第二頁新文字", after.Document.Pages[1].FlowText, "flow 2");
        Eq(before.Document.Id, after.Document.Id, "same document id");
        Eq(before.Document.SchemaVersion, after.Document.SchemaVersion, "schema");
        True(zipBefore.SequenceEqual(NoteTextWriter.ZipNames(path)), "ZIP entries");
        True(before.Assets.Keys.Order().SequenceEqual(after.Assets.Keys.Order()), "assets");
        Eq(NoteTextWriter.Shape(before.Document), NoteTextWriter.Shape(after.Document), "everything but text unchanged");
        True(after.Document.Pages.SelectMany(p => p.Layers).SelectMany(l => l.Elements).Select(e => e.GetType().Name)
             .SequenceEqual(before.Document.Pages.SelectMany(p => p.Layers).SelectMany(l => l.Elements).Select(e => e.GetType().Name)), "element kinds");
        True(File.Exists(path + ".bak"), "NoteArchive kept a .bak");
        var point = RestorePointStore.Open(store.List().Single());
        Eq(oldSha, point.Manifest.Items[0].OldSha256, "restore point: old sha");
        Eq(SafeHash(path), point.Manifest.Items[0].NewSha256, "restore point: new sha");
        Eq(oldSha, SafeHash(Path.Combine(point.Directory, point.Manifest.Items[0].Copy)), "restore point copy = original");
        var reference = NotesCenterIndex.Scan(new NotesCenterSettings { Roots = [root] }).Single(e => e.DocumentId == entry.DocumentId);
        Eq("甲（改）", reference.Title, "test_notes R5-J reference index reads the edited note");
        // a change that touches anything else is refused by the structure check
        var entry2 = EntryOf(root, path);
        var bad = NoteTextWriter.Apply(store, "bad", [new NoteTextJob(entry2, d => { d.Title = "x"; d.Pages[0].Width = 10; return true; })]);
        Eq("FAILED", bad.Items.Single().Status, "structure change refused");
        Eq(SafeHash(path), entry2.Sha256, "file untouched after refused change");
    }

    /// <summary>The editor refuses a file changed since the scan, and a file another program holds open.</summary>
    private static void EditRefusals()
    {
        string root = NewDir("refuse");
        var (path, _) = RichNote(root, "乙");
        var store = new RestorePointStore(NewDir("restore"));
        var entry = EntryOf(root, path);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var locked = FlowTextEditor.Save(store, entry, "乙", ["x", ""]);
            True(locked.Refused.Count == 1 && locked.Refused[0].Contains("使用", StringComparison.Ordinal), "open elsewhere refused");
        }
        var doc = NoteArchive.Load(path).Document;
        doc.Title = "外面改的";
        NoteArchive.Save(doc, path, NoteArchive.Load(path).Assets);
        string sha = SafeHash(path);
        var changed = FlowTextEditor.Save(store, entry, "乙", ["x", ""]);
        True(changed.Refused.Count == 1 && changed.Refused[0].Contains("掃描後", StringComparison.Ordinal), "changed since scan refused");
        Eq(sha, SafeHash(path), "nothing written");
        Eq(0, store.List().Count, "no restore point when refused");
    }

    /// <summary>Precheck SHA conflict saves the user's edit from its original snapshot without mixing external content.</summary>
    private static void PrecheckConflictCopyPreservesSnapshot()
    {
        string root = NewDir("precheck-conflict");
        var (path, _) = RichNote(root, "快照筆記");
        var entry = EntryOf(root, path);
        var snapshot = FlowTextEditor.ReadSnapshot(entry);
        var original = NoteArchive.Load(path);
        var originalZip = NoteTextWriter.ZipNames(path);
        var originalAssetHashes = original.Assets.ToDictionary(kv => kv.Key, kv => SafeHashBytes(kv.Value));

        var external = NoteArchive.Load(path).Document;
        external.Title = "外部版本";
        external.Pages[0].FlowText = "外部內容";
        NoteArchive.Save(external, path, original.Assets);
        string externalSha = SafeHash(path);

        var store = new RestorePointStore(NewDir("restore"));
        var job = FlowTextEditor.Job(entry, "使用者版本", ["使用者內容", "第二頁"], snapshot);
        var result = NoteTextWriter.Apply(store, "precheck conflict", [job]);

        Eq(1, result.Items.Count, "one precheck conflict result");
        Eq("SAVED_AS_CONFLICT_COPY", result.Items[0].Status, "precheck conflict status");
        True(result.Items[0].ConflictCopyPath is not null, "precheck conflict path");
        Eq(externalSha, SafeHash(path), "external original remains byte-for-byte");
        True(result.Items[0].ConflictCopyPath is not null && File.Exists(result.Items[0].ConflictCopyPath), "precheck copy exists");

        string copy = result.Items[0].ConflictCopyPath!;
        var copied = NoteArchive.Load(copy);
        Measurements["q18_precheck_external_sha256"] = externalSha;
        Measurements["q18_precheck_conflict_copy_sha256"] = SafeHash(copy);
        Measurements["q18_precheck_asset_sha256"] = originalAssetHashes;
        True(copied.Document.Id != entry.DocumentId, "precheck copy has a new document id");
        Eq("使用者版本（衝突副本）", copied.Document.Title, "precheck copy title");
        Eq("使用者內容", copied.Document.Pages[0].FlowText, "precheck copy user content");
        Eq("第二頁", copied.Document.Pages[1].FlowText, "precheck copy second page");
        True(originalZip.SequenceEqual(NoteTextWriter.ZipNames(copy)), "precheck copy ZIP entries");
        True(copied.Assets.Keys.Order().SequenceEqual(original.Assets.Keys.Order()), "precheck copy asset names");
        foreach (var asset in originalAssetHashes)
            Eq(asset.Value, SafeHashBytes(copied.Assets[asset.Key]), "precheck copy asset bytes " + asset.Key);
    }

    /// <summary>A replace failure leaves the existing target intact and does not report a successful write.</summary>
    private static void FileReplaceFailureKeepsOriginal()
    {
        string root = NewDir("replace-failure");
        string path = Path.Combine(root, "note.tnote");
        File.WriteAllText(path, "original");
        string before = SafeHash(path);
        SafeFiles.BeforeReplace = (_, _, _) => throw new IOException("simulated replace failure");
        try
        {
            Throws<IOException>(() => SafeFiles.WriteAtomic(path, s =>
            {
                s.Write("replacement"u8);
            }), "replace failure is surfaced");
            Eq(before, SafeHash(path), "replace failure keeps original");
            True(!Directory.GetFiles(root, "*.tmp").Any(), "replace failure cleans temporary file");
        }
        finally { SafeFiles.BeforeReplace = null; }
    }

    private static (string Root, List<NoteIndexEntry> Entries, Dictionary<string, string> Paths) RenameCorpus(int linking)
    {
        string root = NewDir("rename");
        var paths = new Dictionary<string, string> { ["B"] = Save(root, Note("B", "我是 B")) };
        for (int i = 0; i < linking; i++)
            paths["L" + i] = Save(root, Note($"L{i}", $"看 [[B]] 和 [[b|別名]]", $"方塊 [[B]] {i}"), $"L{i:00}");
        paths["X"] = Save(root, Note("X", "沒有連到", "[[Bee]]"));
        return (root, NotesIndexer.Refresh([root], null).Entries.ToList(), paths);
    }

    /// <summary>NC-D4: rename B → B2 with the list confirmed: all links in FlowText and text boxes change, alias kept,
    /// other notes untouched; then restore puts every file back byte for byte.</summary>
    private static void RenameApplyAndRestore()
    {
        var (_, entries, paths) = RenameCorpus(3);
        var store = new RestorePointStore(NewDir("restore"));
        var originals = paths.ToDictionary(kv => kv.Key, kv => SafeHash(kv.Value));
        var b = entries.Single(e => e.Title == "B");
        var plan = RenamePlanner.Plan(entries, b.DocumentId, "B2");
        Eq(3, plan.Notes.Count, "3 notes to change");
        var (title, flows) = FlowTextEditor.Read(b);
        var r = RenameApplier.Apply(store, plan, entries, FlowTextEditor.Job(b, "B2", flows));
        True(r.Completed && r.Written == 4, "4 files written: " + string.Join(",", r.Items.Select(i => i.Status)));
        var l0 = NoteArchive.Load(paths["L0"]).Document;
        Eq("看 [[B2]] 和 [[B2|別名]]", l0.Pages[0].FlowText, "flow rewritten, alias kept");
        Eq("方塊 [[B2]] 0", l0.Pages[0].Layers[0].Elements.OfType<TextElement>().Single().Text, "text box rewritten");
        Eq("B2", NoteArchive.Load(paths["B"]).Document.Title, "renamed");
        Eq(originals["X"], SafeHash(paths["X"]), "unrelated note untouched");
        var g = LinkGraph.Build(NotesIndexer.Refresh([Path.GetDirectoryName(paths["B"])!], null).Entries);
        Eq(3, g.Backlinks(b.DocumentId).Count, "backlinks survive the rename");
        var point = RestorePointStore.Open(store.List().Single());
        Eq(4, point.Manifest.Items.Count, "one restore point with 4 files");
        var restored = store.Restore(point);
        True(restored.All(x => x.Status == "RESTORED"), "all restored");
        foreach (var kv in paths) Eq(originals[kv.Key], SafeHash(kv.Value), "restored " + kv.Key);
    }

    /// <summary>N3 ⑦: a write failure at the 3rd file stops there: 2 files changed, 1 FAILED, the rest NOT_WRITTEN,
    /// restore point complete; restoring brings every hash back.</summary>
    private static void RenameFaultThirdFile()
    {
        var (_, entries, paths) = RenameCorpus(5);
        var store = new RestorePointStore(NewDir("restore"));
        var originals = paths.ToDictionary(kv => kv.Key, kv => SafeHash(kv.Value));
        var b = entries.Single(e => e.Title == "B");
        var plan = RenamePlanner.Plan(entries, b.DocumentId, "B2");
        var r = RenameApplier.Apply(store, plan, entries, beforeFile: i => { if (i == 2) throw new IOException("simulated disk failure"); });
        True(!r.Completed, "not completed");
        True(r.Items.Select(i => i.Status).SequenceEqual(["WRITTEN", "WRITTEN", "FAILED", "NOT_WRITTEN", "NOT_WRITTEN"]),
             "statuses: " + string.Join(",", r.Items.Select(i => i.Status)));
        Eq(originals["L2"], SafeHash(paths["L2"]), "3rd file not changed");
        True(SafeHash(paths["L0"]) != originals["L0"] && SafeHash(paths["L1"]) != originals["L1"], "first two changed");
        var point = RestorePointStore.Open(store.List().Single());
        Eq(5, point.Manifest.Items.Count, "restore point has all 5 copies");
        True(point.Manifest.Items.Select(i => i.Status).SequenceEqual(["WRITTEN", "WRITTEN", "FAILED", "NOT_WRITTEN", "NOT_WRITTEN"]), "manifest statuses");
        foreach (var it in point.Manifest.Items) True(File.Exists(Path.Combine(point.Directory, it.Copy)), "copy " + it.Copy);
        store.Restore(point);
        foreach (var kv in paths) Eq(originals[kv.Key], SafeHash(kv.Value), "after restore " + kv.Key);
        var again = RestorePointStore.Open(point.Directory);
        True(again.Manifest.Items.Take(2).All(i => i.Status == "RESTORED"), "manifest records the restore");
    }

    /// <summary>NC-D4: keep the newest 20; older ones are only listed (to move to _to_delete), never deleted.</summary>
    private static void RestoreKeep20()
    {
        string root = NewDir("keep");
        string file = Path.Combine(root, "a.txt");
        File.WriteAllText(file, "a");
        var store = new RestorePointStore(Path.Combine(root, "restore"));
        for (int i = 0; i < 22; i++) store.Create("t" + i, [(file, SafeHash(file))]);
        Eq(22, store.List().Count, "22 points kept on disk");
        Eq(2, store.Excess().Count, "2 beyond the newest 20");
        Throws<InvalidDataException>(() => store.Create("bad", [(file, new string('0', 64))]), "copy must match the expected hash");
    }

    /// <summary>Case B: the other writer commits after our final BeforeCommit check but before File.Replace.</summary>
    private static void ConcurrentExternalEditAfterCheck()
    {
        string root = NewDir("concurrent-note");
        var store = new RestorePointStore(NewDir("restore"));
        string path = Save(root, Note("Original", "text"));
        var entry = EntryOf(root, path);

        var otherDoc = NoteArchive.Load(path).Document;
        otherDoc.Title = "Other writer B";
        string otherExpectedSha = "";

        NoteTextWriter.AfterFinalCheckBeforeReplace = p =>
        {
            if (p == path)
            {
                NoteArchive.Save(otherDoc, path, NoteArchive.Load(path).Assets);
                otherExpectedSha = SafeHash(path);
            }
        };

        try
        {
            var res = FlowTextEditor.Save(store, entry, "First writer A", ["edited text"]);
            Eq(1, res.Items.Count, "one item written");
            var item = res.Items[0];
            Eq("SAVED_OTHER_VERSION_AS_COPY", item.Status, "status must be SAVED_OTHER_VERSION_AS_COPY");
            True(!string.IsNullOrEmpty(item.ConflictCopyPath), "conflict copy path provided");
            True(File.Exists(item.ConflictCopyPath), "conflict copy file exists");

            // B's content byte-for-byte in conflict copy
            Eq(otherExpectedSha, SafeHash(item.ConflictCopyPath!), "B's content byte-for-byte in conflict copy");
            var copyDoc = NoteArchive.Load(item.ConflictCopyPath!).Document;
            Eq("Other writer B", copyDoc.Title, "B's title in conflict copy");

            // Destination target is A's version
            var targetDoc = NoteArchive.Load(path).Document;
            Eq("First writer A", targetDoc.Title, "target file is A's version");
            Eq("edited text", targetDoc.Pages[0].FlowText, "target file flow text is A's");
        }
        finally
        {
            NoteTextWriter.AfterFinalCheckBeforeReplace = null;
        }
    }

    /// <summary>Case A single: external edit before BeforeCommit keeps original, saves new conflict copy.</summary>
    private static void ConflictCopyCaseASingle()
    {
        string root = NewDir("case-a-single");
        var store = new RestorePointStore(NewDir("restore"));
        string path = Save(root, Note("Original", "text"));
        var entry = EntryOf(root, path);

        // Before BeforeCommit check, external program modifies file
        bool externalModified = false;
        string originalSha = "";

        var res = NoteTextWriter.Apply(store, "test", [FlowTextEditor.Job(entry, "My Edit A", ["flow A"])],
            beforeFile: _ =>
            {
                var doc = NoteArchive.Load(path).Document;
                doc.Title = "Modified by External";
                NoteArchive.Save(doc, path, NoteArchive.Load(path).Assets);
                originalSha = SafeHash(path);
                externalModified = true;
            });

        True(externalModified, "external modification occurred before write");
        Eq(1, res.Items.Count, "one item");
        var item = res.Items[0];
        Eq("SAVED_AS_CONFLICT_COPY", item.Status, "item status SAVED_AS_CONFLICT_COPY");
        True(!string.IsNullOrEmpty(item.ConflictCopyPath), "has conflict copy path");
        True(File.Exists(item.ConflictCopyPath), "conflict copy exists on disk");

        // Original file must be untouched by us (remains at external version byte-for-byte)
        Eq(originalSha, SafeHash(path), "original file bytes untouched");
        Eq("Modified by External", NoteArchive.Load(path).Document.Title, "original file title untouched");

        // Conflict copy has new DocumentId, marked title, other content matches A's intended edit
        var copyLoaded = NoteArchive.Load(item.ConflictCopyPath!);
        True(copyLoaded.Document.Id != entry.DocumentId, "conflict copy has a NEW DocumentId");
        Eq("My Edit A（衝突副本）", copyLoaded.Document.Title, "conflict copy title has （衝突副本）");
        Eq("flow A", copyLoaded.Document.Pages[0].FlowText, "conflict copy flow matches A's edit");
    }

    /// <summary>Case A multi: 3 notes rename, 2nd is modified externally. 2nd SKIPPED_CONFLICT, 1st and 3rd WRITTEN, no copy.</summary>
    private static void ConflictCopyCaseAMultiSkip()
    {
        var (root, entries, paths) = RenameCorpus(3);
        var store = new RestorePointStore(NewDir("restore"));
        var b = entries.Single(e => e.Title == "B");
        var plan = RenamePlanner.Plan(entries, b.DocumentId, "B2");
        Eq(3, plan.Notes.Count, "3 notes to rename");

        // Modify 2nd file (L1) externally before apply
        var l1Doc = NoteArchive.Load(paths["L1"]).Document;
        l1Doc.Title = "L1-External";
        NoteArchive.Save(l1Doc, paths["L1"], NoteArchive.Load(paths["L1"]).Assets);
        string l1ExpectedSha = SafeHash(paths["L1"]);

        var r = RenameApplier.Apply(store, plan, entries);
        Eq(3, r.Items.Count, "3 items");
        Eq("WRITTEN", r.Items[0].Status, "1st file written");
        Eq("SKIPPED_CONFLICT", r.Items[1].Status, "2nd file skipped conflict");
        Eq("WRITTEN", r.Items[2].Status, "3rd file written");

        // 2nd file untouched bytes
        Eq(l1ExpectedSha, SafeHash(paths["L1"]), "2nd file untouched");
        True(r.Items[1].ConflictCopyPath == null, "no conflict copy generated for skipped rename");

        // Verify no conflict copy files created in root
        var copies = Directory.GetFiles(root, "*（衝突副本*.tnote");
        Eq(0, copies.Length, "no conflict copies created for mechanical link rewrite");
    }

    /// <summary>Claude integration: in a rename, the renamed note itself was changed elsewhere after the scan.
    /// Its edit (new title) goes to a conflict copy; no other note is rewritten (links would point to a title
    /// that was never saved); every original file keeps its bytes.</summary>
    private static void RenameOwnEditConflictPrecheck()
    {
        var (root, entries, paths) = RenameCorpus(3);
        var store = new RestorePointStore(NewDir("restore"));
        var b = entries.Single(e => e.Title == "B");
        var snapshot = FlowTextEditor.ReadSnapshot(b);
        var flows = snapshot.Document.Pages.Select(pg => pg.FlowText ?? "").ToList();
        var plan = RenamePlanner.Plan(entries, b.DocumentId, "B2");
        var bDoc = NoteArchive.Load(paths["B"]);
        bDoc.Document.Pages[0].FlowText = "外部程式改過";
        NoteArchive.Save(bDoc.Document, paths["B"], bDoc.Assets);
        var before = paths.ToDictionary(kv => kv.Key, kv => SafeHash(kv.Value));

        var r = RenameApplier.Apply(store, plan, entries, FlowTextEditor.Job(b, "B2", flows, snapshot));
        Eq(4, r.Items.Count, "4 items");
        Eq("SAVED_AS_CONFLICT_COPY", r.Items[0].Status, "own edit kept as conflict copy");
        True(r.Items.Skip(1).All(i => i.Status == "NOT_WRITTEN"), "link rewrites not written: " + string.Join(",", r.Items.Select(i => i.Status)));
        True(!r.Completed, "not completed");
        foreach (var kv in paths) Eq(before[kv.Key], SafeHash(kv.Value), "untouched " + kv.Key);
        var copy = NoteArchive.Load(r.Items[0].ConflictCopyPath!).Document;
        Eq("B2（衝突副本）", copy.Title, "copy has the new title, marked");
        True(copy.Id != b.DocumentId, "copy has a new id");
        True(store.List().Count == 0, "no restore point (nothing written)");
        Eq(1, Directory.GetFiles(root, "*（衝突副本*.tnote").Length, "exactly one conflict copy");
    }

    /// <summary>Same, but the caller has no snapshot: refused as before Q18, nothing written, no copy.</summary>
    private static void RenameOwnEditConflictNoSnapshot()
    {
        var (root, entries, paths) = RenameCorpus(2);
        var store = new RestorePointStore(NewDir("restore"));
        var b = entries.Single(e => e.Title == "B");
        var (_, flows) = FlowTextEditor.Read(b);
        var plan = RenamePlanner.Plan(entries, b.DocumentId, "B2");
        var bDoc = NoteArchive.Load(paths["B"]);
        bDoc.Document.Pages[0].FlowText = "外部程式改過";
        NoteArchive.Save(bDoc.Document, paths["B"], bDoc.Assets);
        var before = paths.ToDictionary(kv => kv.Key, kv => SafeHash(kv.Value));

        var r = RenameApplier.Apply(store, plan, entries, FlowTextEditor.Job(b, "B2", flows));
        Eq(1, r.Refused.Count, "refused");
        Eq(0, r.Items.Count, "nothing attempted");
        foreach (var kv in paths) Eq(before[kv.Key], SafeHash(kv.Value), "untouched " + kv.Key);
        Eq(0, Directory.GetFiles(root, "*（衝突副本*.tnote").Length, "no conflict copy");
    }

    /// <summary>The renamed note changes after the restore point is made, before it is written: its edit goes to
    /// a conflict copy and the batch stops (the other notes are NOT_WRITTEN and keep their bytes).</summary>
    private static void RenameOwnEditConflictDuringWrite()
    {
        var (root, entries, paths) = RenameCorpus(3);
        var store = new RestorePointStore(NewDir("restore"));
        var b = entries.Single(e => e.Title == "B");
        var snapshot = FlowTextEditor.ReadSnapshot(b);
        var flows = snapshot.Document.Pages.Select(pg => pg.FlowText ?? "").ToList();
        var plan = RenamePlanner.Plan(entries, b.DocumentId, "B2");
        var before = paths.ToDictionary(kv => kv.Key, kv => SafeHash(kv.Value));
        string externalSha = "";

        var r = RenameApplier.Apply(store, plan, entries, FlowTextEditor.Job(b, "B2", flows, snapshot), beforeFile: i =>
        {
            if (i != 0) return;
            var bDoc = NoteArchive.Load(paths["B"]);
            bDoc.Document.Pages[0].FlowText = "寫入前一刻外部程式改過";
            NoteArchive.Save(bDoc.Document, paths["B"], bDoc.Assets);
            externalSha = SafeHash(paths["B"]);
        });
        Eq("SAVED_AS_CONFLICT_COPY", r.Items[0].Status, "own edit kept as conflict copy: " + string.Join(",", r.Items.Select(i => i.Status)));
        True(r.Items.Skip(1).All(i => i.Status == "NOT_WRITTEN"), "batch stopped");
        Eq(externalSha, SafeHash(paths["B"]), "external version stays in the file");
        foreach (var k in paths.Keys.Where(k => k != "B")) Eq(before[k], SafeHash(paths[k]), "untouched " + k);
        Eq("B2（衝突副本）", NoteArchive.Load(r.Items[0].ConflictCopyPath!).Document.Title, "copy has the edit");
        Eq(0, Directory.GetFiles(root, "*.bak").Count(f => System.Text.RegularExpressions.Regex.IsMatch(f, @"\.[0-9a-f]{32}\.bak$")), "no GUID backup left");
    }

    /// <summary>Conflict copy name collision increments with (2), (3)... without overwriting.</summary>
    private static void ConflictCopyNameCollisionNumbering()
    {
        string root = NewDir("collision-num");
        string path = Save(root, Note("OriginalNote", "text"));
        var now = new DateTime(2026, 11, 15, 12, 0, 0);

        string firstCandidate = NoteTextWriter.ConflictCopyPath(path, now);
        File.WriteAllText(firstCandidate, "first existing conflict");

        string secondCandidate = NoteTextWriter.ConflictCopyPath(path, now);
        True(secondCandidate.EndsWith(" (2).tnote", StringComparison.Ordinal), "second candidate ends with (2).tnote: " + secondCandidate);
        File.WriteAllText(secondCandidate, "second existing conflict");

        string thirdCandidate = NoteTextWriter.ConflictCopyPath(path, now);
        True(thirdCandidate.EndsWith(" (3).tnote", StringComparison.Ordinal), "third candidate ends with (3).tnote: " + thirdCandidate);

        // Test MoveToConflictCopy non-overwriting behavior
        string backupFile = Path.Combine(root, "temp.bak");
        File.WriteAllText(backupFile, "my backup content");
        string actualMoved = NoteTextWriter.MoveToConflictCopy(backupFile, path, now);
        Eq(thirdCandidate, actualMoved, "moved to third candidate without overwriting 1 or 2");
        Eq("first existing conflict", File.ReadAllText(firstCandidate), "first file untouched");
        Eq("second existing conflict", File.ReadAllText(secondCandidate), "second file untouched");
        Eq("my backup content", File.ReadAllText(thirdCandidate), "third file contains backup");
    }

    /// <summary>No conflict: cleans up *.<GUID>.bak, leaves <target>.bak with prior version.</summary>
    private static void NoConflictLeavesBakRemovesGuidBak()
    {
        string root = NewDir("no-conflict-bak");
        var store = new RestorePointStore(NewDir("restore"));
        string path = Save(root, Note("Original", "version 1"));
        var entry = EntryOf(root, path);
        string v1Sha = SafeHash(path);

        var res = FlowTextEditor.Save(store, entry, "Original", ["version 2"]);
        True(res.Completed, "save completed");
        Eq("WRITTEN", res.Items[0].Status, "status WRITTEN");

        // Target file is version 2
        var loaded = NoteArchive.Load(path);
        Eq("version 2", loaded.Document.Pages[0].FlowText, "target is version 2");

        // Target.bak exists and matches version 1
        string bakPath = path + ".bak";
        True(File.Exists(bakPath), "target.bak exists");
        Eq(v1Sha, SafeHash(bakPath), "target.bak is byte-for-byte version 1");

        // No *.bak temp files left in directory other than target.bak
        var guidBaks = Directory.GetFiles(root, "*.bak").Where(f => !f.Equals(bakPath, StringComparison.OrdinalIgnoreCase)).ToList();
        Eq(0, guidBaks.Count, "no temp guid backup files remain: " + string.Join(",", guidBaks));
    }

    /// <summary>Restore Case B: external edit right before atomic replace moves external version to conflict copy.</summary>
    private static void RestoreCaseBConflictCopy()
    {
        string root = NewDir("restore-case-b");
        var store = new RestorePointStore(NewDir("restore"));
        string path = Save(root, Note("Original", "v1"));
        var entry = EntryOf(root, path);
        string v1Sha = SafeHash(path);

        // Edit note to v2 (creates restore point with v1)
        var saveRes = FlowTextEditor.Save(store, entry, "Original", ["v2"]);
        True(saveRes.Completed, "saved v2");

        var point = RestorePointStore.Open(store.List().Single());
        string externalSha = "";

        // Restore point back to v1, but inject external write right before replace
        var restoreResults = store.Restore(point, beforeReplace: target =>
        {
            var extDoc = NoteArchive.Load(target).Document;
            extDoc.Title = "External Writer During Restore";
            NoteArchive.Save(extDoc, target, NoteArchive.Load(target).Assets);
            externalSha = SafeHash(target);
        });

        Eq(1, restoreResults.Count, "one restore result");
        Eq("RESTORED_WITH_CONFLICT", restoreResults[0].Status, "status RESTORED_WITH_CONFLICT");
        True(!string.IsNullOrEmpty(restoreResults[0].ConflictCopyPath), "structured conflict copy path returned");
        True(restoreResults[0].Why != null && (restoreResults[0].Why!.Contains("衝突副本") || restoreResults[0].Why!.Contains("另存為")), "mentions conflict copy: " + restoreResults[0].Why);

        // Target file restored to v1
        Eq(v1Sha, SafeHash(path), "target file restored to v1");

        // Conflict copy has external content
        var copies = Directory.GetFiles(root, "*（衝突副本*.tnote");
        Eq(1, copies.Length, "one conflict copy produced");
        Eq(externalSha, SafeHash(copies[0]), "external version preserved byte-for-byte in conflict copy");
        Measurements["q18_restore_target_sha256"] = SafeHash(path);
        Measurements["q18_restore_external_copy_sha256"] = SafeHash(copies[0]);
    }

    /// <summary>Failure path: if conflict copy move throws, backup file is NOT deleted, error mentions its name.</summary>
    private static void FailurePathConflictCopyMoveLeavesBackup()
    {
        string root = NewDir("failure-backup");
        var store = new RestorePointStore(NewDir("restore"));
        string path = Save(root, Note("Original", "text"));
        var entry = EntryOf(root, path);

        // Cause Case B conflict
        NoteTextWriter.AfterFinalCheckBeforeReplace = p =>
        {
            var otherDoc = NoteArchive.Load(path).Document;
            otherDoc.Title = "Concurrent Writer";
            NoteArchive.Save(otherDoc, path, NoteArchive.Load(path).Assets);
        };

        // Inject simulated fault in MoveToConflictCopy
        NoteTextWriter.FaultOnConflictCopyMove = () => throw new IOException("simulated disk full during conflict copy move");

        try
        {
            var res = FlowTextEditor.Save(store, entry, "My Edit", ["flow"]);
            True(!res.Completed, "save not completed");
            var item = res.Items[0];
            Eq("FAILED", item.Status, "status FAILED");
            True(item.Error != null && item.Error.Contains(".bak"), "error mentions .bak file: " + item.Error);

            // Verify the backup file was preserved and NOT deleted
            var baks = Directory.GetFiles(root, "*.bak");
            True(baks.Length > 0, "backup file was preserved on disk");
            string? bakFile = baks.FirstOrDefault(b => item.Error!.Contains(Path.GetFileName(b)));
            True(bakFile != null && File.Exists(bakFile), "error message contains filename of an existing preserved backup");
        }
        finally
        {
            NoteTextWriter.AfterFinalCheckBeforeReplace = null;
            NoteTextWriter.FaultOnConflictCopyMove = null;
        }
    }

    /// <summary>P0: Two concurrent writers competing for the exact same conflict copy name get distinct numbered copies without overwriting.</summary>
    private static void ConcurrentWritersSameConflictCopyName()
    {
        string root = NewDir("concurrent-conflict");
        string path = Save(root, Note("OriginalNote", "text"));
        var fixedTime = new DateTime(2026, 11, 15, 14, 0, 0);

        var doc1 = NoteArchive.Load(path).Document;
        doc1.Title = "Writer 1 Title";
        doc1.Pages[0].FlowText = "Writer 1 Flow";

        var doc2 = NoteArchive.Load(path).Document;
        doc2.Title = "Writer 2 Title";
        doc2.Pages[0].FlowText = "Writer 2 Flow";

        using var startGate = new ManualResetEventSlim(false);
        var task1 = Task.Run(() =>
        {
            startGate.Wait();
            return NoteTextWriter.SaveConflictCopyAtomic(doc1, path, timestamp: fixedTime);
        });
        var task2 = Task.Run(() =>
        {
            startGate.Wait();
            return NoteTextWriter.SaveConflictCopyAtomic(doc2, path, timestamp: fixedTime);
        });

        startGate.Set();
        Task.WaitAll([task1, task2]);

        string path1 = task1.Result;
        string path2 = task2.Result;

        True(!string.Equals(path1, path2, StringComparison.OrdinalIgnoreCase), "both writers get distinct paths");
        True(File.Exists(path1), "path1 exists");
        True(File.Exists(path2), "path2 exists");

        var loaded1 = NoteArchive.Load(path1);
        var loaded2 = NoteArchive.Load(path2);

        True(loaded1.Document.Title.Contains("Writer 1 Title"), "loaded1 contains writer 1 title");
        True(loaded2.Document.Title.Contains("Writer 2 Title"), "loaded2 contains writer 2 title");
        True(loaded1.Document.Id != loaded2.Document.Id, "distinct document ids");
    }

    /// <summary>P0: Target conflict copy name already exists: increments number without overwriting existing copy.</summary>
    private static void ConflictCopyTargetExistsIncrementsNumberWithoutOverwrite()
    {
        string root = NewDir("target-exists-inc");
        string path = Save(root, Note("OriginalNote", "text"));
        var fixedTime = new DateTime(2026, 11, 15, 15, 0, 0);

        string candidate1 = Path.Combine(root, $"OriginalNote（衝突副本 {fixedTime:yyyyMMdd-HHmmss}）.tnote");
        string sentinelDoc = Save(root, Note("PreExistingConflictCopy", "sentinel text"));
        File.Copy(sentinelDoc, candidate1, overwrite: false);
        string candidate1ShaBefore = SafeHash(candidate1);

        var newDoc = NoteArchive.Load(path).Document;
        newDoc.Title = "SecondConflict";
        newDoc.Pages[0].FlowText = "second conflict text";

        string created = NoteTextWriter.SaveConflictCopyAtomic(newDoc, path, timestamp: fixedTime);
        string expectedCandidate2 = Path.Combine(root, $"OriginalNote（衝突副本 {fixedTime:yyyyMMdd-HHmmss}） (2).tnote");

        Eq(expectedCandidate2, created, "created candidate 2 with incremented index");
        Eq(candidate1ShaBefore, SafeHash(candidate1), "candidate 1 was completely untouched and not overwritten");
        True(File.Exists(expectedCandidate2), "candidate 2 exists");

        var loaded2 = NoteArchive.Load(expectedCandidate2);
        Eq("SecondConflict（衝突副本）", loaded2.Document.Title, "candidate 2 has expected title");
        Eq("second conflict text", loaded2.Document.Pages[0].FlowText, "candidate 2 has expected flow");
    }

    /// <summary>P0: Error during conflict copy creation leaves original and existing conflict copy bytes completely unchanged.</summary>
    private static void ConflictCopyErrorLeavesExistingFilesUntouched()
    {
        string root = NewDir("error-untouched");
        string path = Save(root, Note("OriginalNote", "text"));
        string origSha = SafeHash(path);

        var fixedTime = new DateTime(2026, 11, 15, 16, 0, 0);
        string candidate1 = Path.Combine(root, $"OriginalNote（衝突副本 {fixedTime:yyyyMMdd-HHmmss}）.tnote");
        string sentinelDoc = Save(root, Note("ExistingCandidate", "existing"));
        File.Copy(sentinelDoc, candidate1, overwrite: false);
        string candidate1Sha = SafeHash(candidate1);

        var newDoc = NoteArchive.Load(path).Document;
        newDoc.Title = "WillFail";

        NoteTextWriter.FaultOnConflictCopyMove = () => throw new IOException("simulated failure during move");
        try
        {
            Throws<IOException>(() => NoteTextWriter.SaveConflictCopyAtomic(newDoc, path, timestamp: fixedTime), "throws on fault");
            Eq(origSha, SafeHash(path), "original note bytes completely unchanged");
            Eq(candidate1Sha, SafeHash(candidate1), "existing conflict copy candidate bytes completely unchanged");
        }
        finally
        {
            NoteTextWriter.FaultOnConflictCopyMove = null;
        }
    }

    /// <summary>P0: Failure during publishing preserves temporary file containing user's edits, does not delete it.</summary>
    private static void ConflictCopyFailurePreservesTemporaryFileWithUserEdits()
    {
        string root = NewDir("preserve-temp");
        string path = Save(root, Note("OriginalNote", "text"));
        var fixedTime = new DateTime(2026, 11, 15, 17, 0, 0);

        var doc = NoteArchive.Load(path).Document;
        doc.Title = "Precious User Edit";
        doc.Pages[0].FlowText = "important unsaved draft";

        NoteTextWriter.FaultOnConflictCopyMove = () => throw new IOException("simulated disk error");
        try
        {
            string? thrownMessage = null;
            try
            {
                NoteTextWriter.SaveConflictCopyAtomic(doc, path, timestamp: fixedTime);
                True(false, "move fault must throw");
            }
            catch (IOException ex)
            {
                thrownMessage = ex.Message;
            }

            True(thrownMessage != null && thrownMessage.Contains("衝突副本建立失敗，暫存檔保留在"), "error message mentions preserved temp file");

            var tempFiles = Directory.GetFiles(root, "*.conflict.*.tnote");
            True(tempFiles.Length == 1, "exactly one preserved temp file exists");
            True(thrownMessage!.Contains(Path.GetFileName(tempFiles[0])), "error message contains the exact temp filename");

            // Load the temp file and verify user's edits are intact
            var loaded = NoteArchive.Load(tempFiles[0]);
            True(loaded.Document.Title.Contains("Precious User Edit"), "temp file contains user edit title");
            Eq("important unsaved draft", loaded.Document.Pages[0].FlowText, "temp file contains user flow text");
        }
        finally
        {
            NoteTextWriter.FaultOnConflictCopyMove = null;
        }
    }

    /// <summary>P0: Every conflict copy is assigned a fresh unique DocumentId.</summary>
    private static void ConflictCopyHasNewUniqueDocumentId()
    {
        string root = NewDir("unique-docid");
        string path = Save(root, Note("OriginalNote", "text"));
        var originalLoaded = NoteArchive.Load(path);
        Guid origId = originalLoaded.Document.Id;

        var doc1 = NoteArchive.Load(path).Document;
        string copy1 = NoteTextWriter.SaveConflictCopyAtomic(doc1, path);
        var loaded1 = NoteArchive.Load(copy1);

        var doc2 = NoteArchive.Load(path).Document;
        string copy2 = NoteTextWriter.SaveConflictCopyAtomic(doc2, path);
        var loaded2 = NoteArchive.Load(copy2);

        True(loaded1.Document.Id != origId, "copy 1 has different ID from original");
        True(loaded2.Document.Id != origId, "copy 2 has different ID from original");
        True(loaded1.Document.Id != loaded2.Document.Id, "copy 1 and copy 2 have distinct IDs");
        True(loaded1.Document.Id != Guid.Empty, "copy 1 ID is non-empty");
        True(loaded2.Document.Id != Guid.Empty, "copy 2 ID is non-empty");
    }

    /// <summary>P0: Conflict copy preserves all assets and valid ZIP archive structure.</summary>
    private static void ConflictCopyPreservesAllAssetsAndZipIntegrity()
    {
        string root = NewDir("preserve-assets");
        var (path, _) = RichNote(root, "資產豐富筆記");
        var originalLoaded = NoteArchive.Load(path);
        var origZipEntries = NoteTextWriter.ZipNames(path);
        var origAssetHashes = originalLoaded.Assets.ToDictionary(kv => kv.Key, kv => SafeHashBytes(kv.Value));
        True(origAssetHashes.Count > 0, "has original assets");

        var doc = NoteArchive.Load(path).Document;
        doc.Pages[0].FlowText = "修改後的文字";

        string copyPath = NoteTextWriter.SaveConflictCopyAtomic(doc, path, originalLoaded.Assets);
        var copyLoaded = NoteArchive.Load(copyPath);
        var copyZipEntries = NoteTextWriter.ZipNames(copyPath);

        True(origZipEntries.SequenceEqual(copyZipEntries), "all ZIP entries preserved in exact order");
        Eq(origAssetHashes.Count, copyLoaded.Assets.Count, "same number of assets");
        foreach (var kv in origAssetHashes)
        {
            True(copyLoaded.Assets.ContainsKey(kv.Key), "has asset " + kv.Key);
            Eq(kv.Value, SafeHashBytes(copyLoaded.Assets[kv.Key]), "asset bytes match for " + kv.Key);
        }
    }

    /// <summary>Restore Case B failure: fault in conflict copy move leaves backup and returns FAILED result.</summary>
    private static void RestoreCaseBFailureLeavesBackupAndReportsFailure()
    {
        string root = NewDir("restore-fail-backup");
        var store = new RestorePointStore(NewDir("restore"));
        string path = Save(root, Note("Original", "v1"));
        var entry = EntryOf(root, path);

        // Edit to v2
        var saveRes = FlowTextEditor.Save(store, entry, "Original", ["v2"]);
        True(saveRes.Completed, "saved v2");

        var point = RestorePointStore.Open(store.List().Single());
        string externalSha = "";

        NoteTextWriter.FaultOnConflictCopyMove = () => throw new IOException("simulated failure moving backup during restore");
        try
        {
            var restoreResults = store.Restore(point, beforeReplace: target =>
            {
                var extDoc = NoteArchive.Load(target).Document;
                extDoc.Title = "External Writer";
                NoteArchive.Save(extDoc, target, NoteArchive.Load(target).Assets);
                externalSha = SafeHash(target);
            });

            Eq(1, restoreResults.Count, "one restore result");
            Eq("FAILED", restoreResults[0].Status, "status is FAILED");
            True(restoreResults[0].Why != null && restoreResults[0].Why!.Contains("備份檔保留在"), "mentions backup preserved");

            var baks = Directory.GetFiles(root, "*.bak");
            True(baks.Length > 0, "backup file was preserved");
            // The folder also has the ordinary <note>.bak; pick the unique GUID backup (directory order is not fixed).
            string bakFile = baks.Single(b => System.Text.RegularExpressions.Regex.IsMatch(b, @"\.[0-9a-f]{32}\.bak$"));
            True(restoreResults[0].Why!.Contains(Path.GetFileName(bakFile)), "mentions backup filename");
            Eq(externalSha, SafeHash(bakFile), "backup contains external writer's content byte-for-byte");
        }
        finally
        {
            NoteTextWriter.FaultOnConflictCopyMove = null;
        }
    }

    /// <summary>HF3: RestoreResult provides backward source and binary compatibility for both 3-param and 4-param signatures.</summary>
    private static void RestoreResultApiCompatibility()
    {
        // 1. Source compatibility: 3-parameter constructor
        var r3 = new RestoreResult(@"C:\dir\note.tnote", "RESTORED", null);
        Eq(@"C:\dir\note.tnote", r3.Path, "r3.Path");
        Eq("RESTORED", r3.Status, "r3.Status");
        Eq(null, r3.Why, "r3.Why");
        Eq(null, r3.ConflictCopyPath, "r3.ConflictCopyPath defaults to null");

        // 2. Source compatibility: 4-parameter constructor
        var r4 = new RestoreResult(@"C:\dir\note.tnote", "RESTORED_WITH_CONFLICT", "why", @"C:\dir\note (copy).tnote");
        Eq(@"C:\dir\note (copy).tnote", r4.ConflictCopyPath, "r4.ConflictCopyPath set");

        // 3. Deconstruction compatibility: 3-tuple
        var (p3, s3, w3) = r3;
        Eq(@"C:\dir\note.tnote", p3, "deconstructed 3-tuple path");
        Eq("RESTORED", s3, "deconstructed 3-tuple status");
        Eq(null, w3, "deconstructed 3-tuple why");

        // 4. Deconstruction compatibility: 4-tuple
        var (p4, s4, w4, c4) = r4;
        Eq(@"C:\dir\note.tnote", p4, "deconstructed 4-tuple path");
        Eq("RESTORED_WITH_CONFLICT", s4, "deconstructed 4-tuple status");
        Eq("why", w4, "deconstructed 4-tuple why");
        Eq(@"C:\dir\note (copy).tnote", c4, "deconstructed 4-tuple conflict path");

        // 5. Equality contracts
        var r3Clone = new RestoreResult(@"C:\dir\note.tnote", "RESTORED", null, null);
        True(r3 == r3Clone, "r3 equals 4-param with null conflict path");
        True(r3.Equals(r3Clone), "Equals method matches");
        Eq(r3.GetHashCode(), r3Clone.GetHashCode(), "GetHashCode matches");
        True(r3 != r4, "r3 does not equal r4");

        // 6. Binary metadata compatibility: reflection check
        var t = typeof(RestoreResult);
        var ctor3 = t.GetConstructor([typeof(string), typeof(string), typeof(string)]);
        True(ctor3 != null, "binary compatibility: .ctor(string, string, string) exists in metadata");
        var ctor4 = t.GetConstructor([typeof(string), typeof(string), typeof(string), typeof(string)]);
        True(ctor4 != null, "binary compatibility: .ctor(string, string, string, string) exists in metadata");

        var invoked3 = (RestoreResult)ctor3!.Invoke([@"C:\a.tnote", "RESTORED", "ok"]);
        Eq(@"C:\a.tnote", invoked3.Path, "invoked3.Path");
        Eq(null, invoked3.ConflictCopyPath, "invoked3.ConflictCopyPath is null");

        var deconstruct3 = t.GetMethod("Deconstruct", [typeof(string).MakeByRefType(), typeof(string).MakeByRefType(), typeof(string).MakeByRefType()]);
        True(deconstruct3 != null, "binary compatibility: Deconstruct(out string, out string, out string) exists in metadata");

        var deconstruct4 = t.GetMethod("Deconstruct", [typeof(string).MakeByRefType(), typeof(string).MakeByRefType(), typeof(string).MakeByRefType(), typeof(string).MakeByRefType()]);
        True(deconstruct4 != null, "binary compatibility: Deconstruct(out string, out string, out string, out string) exists in metadata");
    }

    // ------------------------------------------------------------------ canvas
    private static (CanvasDocument Doc, Dictionary<string, byte[]> Assets) SampleCanvas(Guid noteId, string pdfSha)
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];
        string asset = Convert.ToHexString(SHA256.HashData(png)).ToLowerInvariant();
        var doc = new CanvasDocument
        {
            Title = "第一講",
            Nodes =
            [
                new() { Id = "n1", Kind = "note", X = 0, Y = 0, DocumentId = noteId, PathHint = "甲.tnote" },
                new() { Id = "n2", Kind = "pdfPage", X = 400, Y = 0, W = 300, H = 400, PathHint = "src.pdf", Sha256 = pdfSha, Page = 0 },
                new() { Id = "n3", Kind = "image", X = 0, Y = 300, AssetId = asset, MediaType = "image/png" },
                new() { Id = "n4", Kind = "text", X = 800, Y = 0, Text = "純文字卡" },
                new() { Id = "g1", Kind = "group", X = -20, Y = -20, W = 1200, H = 800, Label = "群組", Color = "#3366AA" },
            ],
            Edges = [new() { Id = "e1", From = "n1", To = "n2", Label = "引用" }, new() { Id = "e2", From = "n3", To = "n4", Arrow = "both" }],
        };
        return (doc, new Dictionary<string, byte[]> { [asset] = png });
    }

    private static void CanvasRoundTrip()
    {
        string dir = NewDir("canvas");
        var (doc, assets) = SampleCanvas(Guid.NewGuid(), new string('A', 64));
        string path = Path.Combine(dir, "白板.tncanvas");
        CanvasArchive.Save(doc, path, assets);
        var back = CanvasArchive.Load(path);
        Eq(JsonSerializer.Serialize(doc, CanvasArchive.Json), JsonSerializer.Serialize(back.Document, CanvasArchive.Json), "same document");
        Eq(1, back.Assets.Count, "asset kept");
        // save again over the old file: atomic replace keeps a .bak
        back.Document.Nodes.Add(new CanvasNode { Id = "n5", Kind = "text", Text = "新卡" });
        CanvasArchive.Save(back.Document, path, back.Assets);
        Eq(6, CanvasArchive.Load(path).Document.Nodes.Count, "updated");
        True(File.Exists(path + ".bak"), ".bak kept");
        // the notes index lists the whiteboard
        var e = NotesIndexer.Refresh([dir], null).Entries.Single(x => x.Kind == ".tncanvas");
        Eq(NotesIndexer.Verified, e.Status, "indexed canvas status");
        Eq("6 張卡片、2 條連線", e.PreviewText, "indexed canvas preview");
    }

    private static string WriteZip(string dir, string name, params (string Entry, byte[] Data)[] entries)
    {
        string path = Path.Combine(dir, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, data) in entries)
        {
            using var s = zip.CreateEntry(entry).Open();
            s.Write(data);
        }
        return path;
    }

    private static void CanvasRefusals()
    {
        string dir = NewDir("canvas-bad");
        var (doc, assets) = SampleCanvas(Guid.NewGuid(), new string('B', 64));
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(doc, CanvasArchive.Json);
        var (asset, png) = assets.First();
        Throws<InvalidDataException>(() => CanvasArchive.Load(WriteZip(dir, "extra.tncanvas", ("canvas.json", json), ("assets/" + asset, png), ("run.exe", [1]))), "extra entry");
        Throws<InvalidDataException>(() => CanvasArchive.Load(WriteZip(dir, "slip.tncanvas", ("canvas.json", json), ("assets/../" + asset, png))), "path traversal entry");
        Throws<InvalidDataException>(() => CanvasArchive.Load(WriteZip(dir, "hash.tncanvas", ("canvas.json", json), ("assets/" + asset, [9, 9])) ), "hash mismatch");
        Throws<InvalidDataException>(() => CanvasArchive.Load(WriteZip(dir, "missing.tncanvas", ("canvas.json", json))), "missing asset");
        string withUnknown = Encoding.UTF8.GetString(json).Replace("\"title\":", "\"script\":\"x\",\"title\":", StringComparison.Ordinal);
        Throws<InvalidDataException>(() => CanvasArchive.Load(WriteZip(dir, "unknown.tncanvas", ("canvas.json", Encoding.UTF8.GetBytes(withUnknown)), ("assets/" + asset, png))), "unknown JSON member");
        Throws<InvalidDataException>(() => CanvasArchive.Load(WriteZip(dir, "nojson.tncanvas", ("assets/" + asset, png))), "no canvas.json");
        Throws<InvalidDataException>(() => CanvasArchive.Load(WriteZip(dir, "big.tncanvas", ("canvas.json", new byte[CanvasArchive.MaxJsonBytes + 1]))), "oversized json");
        void Bad(Action<CanvasDocument> change, string what)
        {
            var (d, a) = SampleCanvas(Guid.NewGuid(), new string('C', 64));
            change(d);
            Throws<InvalidDataException>(() => CanvasArchive.Save(d, Path.Combine(dir, "x.tncanvas"), a), what);
        }
        Bad(d => d.Edges.Add(new CanvasEdge { Id = "e9", From = "n1", To = "nope" }), "edge to missing node");
        Bad(d => d.Edges.Add(new CanvasEdge { Id = "e9", From = "n1", To = "n1" }), "self edge");
        Bad(d => d.Nodes[1].PathHint = @"..\..\secret.pdf", "path hint leaving root");
        Bad(d => d.Nodes[1].PathHint = @"\\server\share\a.pdf", "UNC path hint");
        Bad(d => d.Nodes[0].Text = "note card with text", "field not allowed on kind");
        Bad(d => d.Nodes.Add(new CanvasNode { Id = "n1", Kind = "text", Text = "dup" }), "duplicate node id");
        Bad(d => d.Nodes.Add(new CanvasNode { Id = "z", Kind = "script" }), "unknown kind");
        Bad(d => d.Nodes[3].X = double.NaN, "NaN");
        Bad(d => d.Format = "dsp.canvas/3", "format version");          // VW1 (C7 A, the user 2026-12-29): /2 is a real format now, so an unknown one
        Throws<ArgumentException>(() => CanvasArchive.Save(doc, Path.Combine(dir, "x.canvas"), assets), "wrong extension");
        Eq(0, Directory.GetFiles(dir, "*.tmp", SearchOption.AllDirectories).Length + Directory.GetFiles(dir, ".*").Length, "no temp files left");
    }

    // ------------------------------------------------------------------ N5: whiteboard editing
    private static readonly byte[] TinyPng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    /// <summary>Every edit is one undo step; a group moves its members; align; delete removes touching lines;
    /// a change that would make the board invalid is refused and leaves it as it was.</summary>
    private static void CanvasSessionEdit()
    {
        var s = CanvasSession.New("第一講");
        var a = s.AddText("甲", 0, 0);
        var b = s.AddText("乙", 400, 50);
        var c = s.AddNote(Guid.NewGuid(), "甲.tnote", 100, 400);
        var img = s.AddImage(TinyPng, 800, 0);
        Eq("image/png", img.MediaType, "png detected");
        Throws<InvalidDataException>(() => s.AddImage([1, 2, 3], 0, 0), "not an image refused");
        var e = s.Connect(a.Id, b.Id, "因為", "both");
        var g = s.AddGroup("一組", "#FFAA00", [a.Id, b.Id]);
        Eq("group", s.Document.Nodes[0].Kind, "group drawn first");
        True(s.Members(g.Id).Order().SequenceEqual(new[] { a.Id, b.Id }.Order()), "members of the group");
        s.Move([g.Id], 10, 20);
        Eq(10.0, s.Node(a.Id)!.X, "member moved with group");
        Eq(100.0, s.Node(c.Id)!.X, "outsider not moved");
        s.Align([a.Id, b.Id, c.Id], CanvasAlign.Left);
        True(new[] { a.Id, b.Id, c.Id }.All(id => s.Node(id)!.X == 10), "aligned left");
        int v = s.Version;
        Throws<InvalidDataException>(() => s.Connect(a.Id, a.Id), "self line refused");
        Eq(v, s.Version, "refused change is not a step");
        Eq(2, s.Delete([a.Id]), "card and its line removed");
        Eq(0, s.Document.Edges.Count, "line gone");
        True(s.Undo() && s.Node(a.Id) is not null && s.Document.Edges.Single().Id == e.Id, "undo delete");
        True(s.Undo() && s.Node(a.Id)!.X == 10 && s.Node(b.Id)!.X != 10, "undo align");
        True(s.Redo() && s.Node(b.Id)!.X == 10, "redo align");
        for (int i = 0; i < CanvasSession.MaxUndo + 20; i++) s.Move([c.Id], 1, 0);
        int undos = 0;
        while (s.Undo()) undos++;
        Eq(CanvasSession.MaxUndo, undos, "undo depth limited");
        var ro = CanvasSession.ReadOnlyFrom(s.Document);
        Throws<InvalidOperationException>(() => ro.AddText("x", 0, 0), "read-only preview refuses edits");
    }

    private static (CanvasSession Session, string NoteId, string Pdf) RichBoard(string dir)
    {
        var note = Note("甲", "x");
        Save(dir, note);
        string pdf = Path.Combine(dir, "講義.pdf");
        File.WriteAllBytes(pdf, Encoding.ASCII.GetBytes("%PDF-1.4 fake for hashing"));
        var s = CanvasSession.New("白板一");
        var n = s.AddNote(note.Id, "甲.tnote", 0, 0);
        var pg = s.AddPdfPage("講義.pdf", SafeHash(pdf), 2, 400, 0);
        var im = s.AddImage(TinyPng, 800, 0);
        var t = s.AddText("重點：\n第二行", 0, 400);
        s.AddGroup("第一講", "#3366CC", [n.Id, pg.Id]);
        s.Connect(n.Id, t.Id, "說明");
        s.Connect(pg.Id, im.Id, null, "none");
        return (s, note.Id.ToString(), pdf);
    }

    /// <summary>N5 ①: notes, PDF pages, a picture, text, a group and lines; saved and reopened, the board is identical.</summary>
    private static void CanvasSaveReopen()
    {
        string dir = NewDir("board");
        var (s, _, _) = RichBoard(dir);
        var (path, sha) = CanvasFiles.CreateNew(dir, "白板一");
        Eq(Path.Combine(dir, "白板一.tncanvas"), path, "new board path");
        Eq(Path.Combine(dir, "白板一 (2).tncanvas"), CanvasFiles.NewPath(dir, "白板一"), "next name gets (2)");
        string newSha = CanvasFiles.Save(s, path, sha);
        True(!s.IsDirty, "clean after save");
        var back = CanvasArchive.Load(path);
        Eq(JsonSerializer.Serialize(s.Document, CanvasArchive.Json), JsonSerializer.Serialize(back.Document, CanvasArchive.Json), "same board after reopen");
        Eq(1, back.Assets.Count, "picture packed");
        Eq(newSha, SafeHash(path), "returned hash");
        // a deleted picture is not kept in the file
        var s2 = CanvasSession.From(back);
        s2.Delete(s2.Document.Nodes.Where(x => x.Kind == "image").Select(x => x.Id).ToList());
        CanvasFiles.Save(s2, path, newSha);
        Eq(0, CanvasArchive.Load(path).Assets.Count, "unused picture dropped");
        var entry = NotesIndexer.Refresh([dir], null).Entries.Single(x => x.Kind == ".tncanvas" && x.Path == path);
        Eq("白板一", entry.Title, "index lists the board");
    }

    private static void CanvasCreateCollision()
    {
        string dir = NewDir("board-create-race");
        byte[] occupied = Encoding.UTF8.GetBytes("another creator's board");
        bool inject = true;
        var (created, _) = CanvasFiles.CreateNew(dir, "同名", path =>
        {
            if (!inject) return;
            inject = false;
            File.WriteAllBytes(path, occupied); // appears after NewPath, before the atomic commit
        });
        Eq(Path.Combine(dir, "同名 (2).tncanvas"), created, "collision chooses a new name");
        string first = Path.Combine(dir, "同名.tncanvas");
        True(occupied.AsSpan().SequenceEqual(File.ReadAllBytes(first)), "other creator's bytes untouched");
        True(!File.Exists(first + ".bak"), "no backup from replacing the other file");
        _ = CanvasArchive.Load(created);
    }

    /// <summary>N5 ②⑤: the board only points at notes and PDFs; saving it never writes them, and renaming, moving or
    /// deleting a note only changes what the board shows, never the board file.</summary>
    private static void CanvasSourcesUntouched()
    {
        string dir = NewDir("board-src");
        var (s, noteId, pdf) = RichBoard(dir);
        string notePath = Path.Combine(dir, "甲.tnote");
        string noteSha = SafeHash(notePath), pdfSha = SafeHash(pdf);
        var (path, sha) = CanvasFiles.CreateNew(dir, "白板");
        sha = CanvasFiles.Save(s, path, sha);
        s.Move([s.Document.Nodes.First(x => x.Kind == "note").Id], 50, 50);
        sha = CanvasFiles.Save(s, path, sha);
        Eq(noteSha, SafeHash(notePath), "note not written");
        Eq(pdfSha, SafeHash(pdf), "PDF not written");
        byte[] board = File.ReadAllBytes(path);
        var doc = NoteArchive.Load(notePath).Document;   // the note is renamed elsewhere (test_notes)
        doc.Title = "甲（改名）";
        NoteArchive.Save(doc, notePath);
        var index = NotesIndexer.Refresh([dir], null).Entries;
        var states = CanvasResolver.Resolve(s.Document, index, path);
        True(states.All(r => r.State is CanvasRefState.Ok or CanvasRefState.NotApplicable), "renamed note still found by its ID");
        Eq("甲（改名）", index.Single(e => e.DocumentId.ToString() == noteId).Title, "current title comes from the index");
        File.Delete(notePath);
        index = NotesIndexer.Refresh([dir], index).Entries;
        Eq(CanvasRefState.NoteMissing, CanvasResolver.Resolve(s.Document, index, path).Single(r => s.Node(r.NodeId)!.Kind == "note").State, "deleted note shown missing");
        True(board.AsSpan().SequenceEqual(File.ReadAllBytes(path)), "board file unchanged by what happened to its sources");
    }

    /// <summary>N5 ⑥: a failure while saving (after the temp file, before replacing) leaves the old board exactly as it
    /// was; a board changed on disk since it was opened is not overwritten.</summary>
    private static void CanvasSaveFailure()
    {
        string dir = NewDir("board-fail");
        var (s, _, _) = RichBoard(dir);
        var (path, sha) = CanvasFiles.CreateNew(dir, "白板");
        sha = CanvasFiles.Save(s, path, sha);
        byte[] before = File.ReadAllBytes(path);
        s.AddText("沒存到的卡", 0, 900);
        Throws<IOException>(() => CanvasFiles.Save(s, path, sha, () => throw new IOException("simulated disk failure")), "failure surfaces");
        True(before.AsSpan().SequenceEqual(File.ReadAllBytes(path)), "old board untouched");
        True(s.IsDirty, "still unsaved");
        Eq(0, Directory.GetFiles(dir, "*.tmp").Length + Directory.GetFiles(dir, ".*").Length, "no temp file left");
        var other = CanvasSession.From(CanvasArchive.Load(path));   // someone else saves the same board meanwhile
        other.AddText("別人加的", 0, 0);
        CanvasFiles.Save(other, path, sha);
        byte[] theirs = File.ReadAllBytes(path);
        var ex = Throws2<InvalidDataException>(() => CanvasFiles.Save(s, path, sha));
        Eq("CANVAS_CHANGED_SINCE_OPEN", ex.Message, "changed board refused");
        True(theirs.AsSpan().SequenceEqual(File.ReadAllBytes(path)), "their version kept");
    }

    private static TEx Throws2<TEx>(Action action) where TEx : Exception
    {
        try { action(); }
        catch (TEx ex) { return ex; }
        throw new InvalidOperationException("expected " + typeof(TEx).Name);
    }

    /// <summary>N5 ⑦ / NC-D5: export as JSON Canvas (new files only), and our read-only preview reads it back.</summary>
    private static void JsonCanvasExportPreview()
    {
        string dir = NewDir("jsoncanvas");
        var (s, _, _) = RichBoard(dir);
        var index = NotesIndexer.Refresh([dir], null).Entries;
        string outDir = Path.Combine(dir, "export");
        var r = JsonCanvas.Export(s.Document, s.Assets, outDir, index, Path.Combine(dir, "白板一.tncanvas"));
        Eq(Path.Combine(outDir, "白板一.canvas"), r.CanvasPath, "export path");
        Eq(2, r.FilesWritten.Count, ".canvas + one picture");
        using (var json = JsonDocument.Parse(File.ReadAllBytes(r.CanvasPath)))
        {
            var nodes = json.RootElement.GetProperty("nodes").EnumerateArray().ToList();
            Eq(5, nodes.Count, "cards");
            var pdfCard = nodes.Single(n => n.TryGetProperty("subpath", out _));
            Eq("../講義.pdf", pdfCard.GetProperty("file").GetString(), "PDF card points at the PDF");
            Eq("#page=3", pdfCard.GetProperty("subpath").GetString(), "page number (1-based)");
            True(nodes.Any(n => n.GetProperty("type").GetString() == "file" && n.GetProperty("file").GetString() == "../甲.tnote"), "note card as file");
            True(nodes.Any(n => n.GetProperty("type").GetString() == "group" && n.GetProperty("label").GetString() == "第一講"), "group");
            var edges = json.RootElement.GetProperty("edges").EnumerateArray().ToList();
            Eq(2, edges.Count, "lines");
            True(edges.Any(e => e.GetProperty("toEnd").GetString() == "none" && e.GetProperty("fromEnd").GetString() == "none"), "line without arrow");
        }
        var preview = JsonCanvas.ReadPreview(r.CanvasPath);
        Eq(5, preview.Nodes.Count, "preview cards");
        Eq(2, preview.Edges.Count, "preview lines");
        True(preview.Nodes.Any(n => n.Kind == "text" && n.Text!.Contains("講義.pdf#page=3", StringComparison.Ordinal)), "file card shown as text");
        True(preview.Nodes.Any(n => n.Kind == "text" && n.Text == "重點：\n第二行"), "text card kept");
        var again = JsonCanvas.Export(s.Document, s.Assets, outDir, index);
        Eq(Path.Combine(outDir, "白板一 (2).canvas"), again.CanvasPath, "second export does not overwrite");
        File.WriteAllText(Path.Combine(dir, "bad.canvas"), "{\"nodes\": 5}");
        _ = JsonCanvas.ReadPreview(Path.Combine(dir, "bad.canvas"));   // wrong shapes are ignored, not executed
        File.WriteAllText(Path.Combine(dir, "bad2.canvas"), "not json");
        Throws<InvalidDataException>(() => JsonCanvas.ReadPreview(Path.Combine(dir, "bad2.canvas")), "not JSON refused");
        File.WriteAllText(Path.Combine(dir, "dup.canvas"), "{\"nodes\":[{\"id\":\"a\",\"type\":\"text\",\"text\":\"1\"},{\"id\":\"a\",\"type\":\"text\",\"text\":\"2\"}]}");
        Throws<InvalidDataException>(() => JsonCanvas.ReadPreview(Path.Combine(dir, "dup.canvas")), "duplicate IDs refused");
    }

    private static void JsonCanvasExportCollision()
    {
        string dir = NewDir("jsoncanvas-race");
        var (board, _, _) = RichBoard(dir); // includes an image, so cleanup of staged assets is exercised
        string outDir = Path.Combine(dir, "export");
        byte[] occupied = Encoding.UTF8.GetBytes("another creator's canvas");
        bool inject = true;
        var result = JsonCanvas.Export(board.Document, board.Assets, outDir,
            NotesIndexer.Refresh([dir], null).Entries, Path.Combine(dir, "白板一.tncanvas"), target =>
            {
                if (!inject) return;
                inject = false;
                File.WriteAllBytes(target, occupied); // appears after name selection, before the atomic commit
            });
        string first = Path.Combine(outDir, "白板一.canvas");
        Eq(Path.Combine(outDir, "白板一 (2).canvas"), result.CanvasPath, "export collision chooses a new name");
        True(occupied.AsSpan().SequenceEqual(File.ReadAllBytes(first)), "other canvas untouched");
        True(!File.Exists(first + ".bak"), "no backup from replacing the other canvas");
        True(!Directory.Exists(Path.Combine(outDir, "白板一_files")), "staged images from failed attempt cleaned");
        Eq(2, result.FilesWritten.Count, "canvas and image committed under the new name");
        _ = JsonCanvas.ReadPreview(result.CanvasPath);
    }

    private static void CanvasResolverTest()
    {
        string dir = NewDir("resolve");
        var note = Note("甲", "x");
        Save(dir, note);
        string pdf = Path.Combine(dir, "src.pdf");
        File.WriteAllBytes(pdf, Encoding.ASCII.GetBytes("%PDF-1.4 fake"));
        var (doc, assets) = SampleCanvas(note.Id, SafeHash(pdf));
        string canvasPath = Path.Combine(dir, "w.tncanvas");
        CanvasArchive.Save(doc, canvasPath, assets);
        byte[] canvasBytes = File.ReadAllBytes(canvasPath);
        var index = NotesIndexer.Refresh([dir], null).Entries;
        var r = CanvasResolver.Resolve(doc, index, canvasPath).ToDictionary(x => x.NodeId, x => x.State);
        Eq(CanvasRefState.Ok, r["n1"], "note ok");
        Eq(CanvasRefState.Ok, r["n2"], "pdf ok");
        Directory.CreateDirectory(Path.Combine(dir, "moved"));
        File.Move(Path.Combine(dir, "甲.tnote"), Path.Combine(dir, "moved", "甲.tnote"));
        File.AppendAllText(pdf, " changed");
        index = NotesIndexer.Refresh([dir], index).Entries;
        r = CanvasResolver.Resolve(doc, index, canvasPath).ToDictionary(x => x.NodeId, x => x.State);
        Eq(CanvasRefState.NoteMoved, r["n1"], "note moved");
        Eq(CanvasRefState.PdfChanged, r["n2"], "pdf changed");
        File.Delete(Path.Combine(dir, "moved", "甲.tnote"));
        File.Delete(pdf);
        index = NotesIndexer.Refresh([dir], index).Entries;
        r = CanvasResolver.Resolve(doc, index, canvasPath).ToDictionary(x => x.NodeId, x => x.State);
        Eq(CanvasRefState.NoteMissing, r["n1"], "note missing");
        Eq(CanvasRefState.PdfMissing, r["n2"], "pdf missing");
        True(canvasBytes.AsSpan().SequenceEqual(File.ReadAllBytes(canvasPath)), "whiteboard file never edited");
    }

    // ------------------------------------------------------------------ plugins
    private static void PluginsTest()
    {
        string dir = NewDir("plugins");
        string path = Path.Combine(dir, "enabled.json");
        var fresh = PluginSettingsStore.Load(path);
        True(BuiltInPlugins.All.All(p => !fresh.Settings.IsEnabled(p.Id)), "all off by default");
        Eq(5, BuiltInPlugins.All.Count, "five built-in plugins");
        True(BuiltInPlugins.All.All(p => p.BuiltIn), "built-in only");
        var s = new PluginSettings();
        s.Enabled["calendar"] = true;
        s.Settings["calendar"] = JsonDocument.Parse("{\"weekStart\":1}").RootElement.Clone();
        PluginSettingsStore.Save(path, s);
        var back = PluginSettingsStore.Load(path);
        True(back.Settings.IsEnabled("calendar") && !back.Settings.IsEnabled("kanban") && back.Warnings.Count == 0, "saved switch kept");
        Eq(1, back.Settings.Settings["calendar"].GetProperty("weekStart").GetInt32(), "settings kept");
        File.WriteAllText(path, "{broken");
        var broken = PluginSettingsStore.Load(path);
        True(!broken.Settings.IsEnabled("calendar") && broken.Warnings.Single().StartsWith("SETTINGS_UNREADABLE_ALL_OFF", StringComparison.Ordinal), "bad file = all off + warning");
        File.WriteAllText(path, "{\"Version\":1,\"Enabled\":{\"calendar\":true,\"evil-net\":true},\"Settings\":{}}");
        var unknown = PluginSettingsStore.Load(path);
        True(unknown.Settings.IsEnabled("calendar") && !unknown.Settings.Enabled.ContainsKey("evil-net") && unknown.Warnings.Count == 1, "unknown plugin dropped");
        var bad = new PluginSettings();
        bad.Enabled["evil-net"] = true;
        Throws<InvalidDataException>(() => PluginSettingsStore.Save(path, bad), "unknown plugin not saved");
        Eq(Path.Combine(dir, "data", "kanban", "board.json"), PluginSettingsStore.PluginFile(dir, "kanban", "board.json"), "own folder ok");
        Throws<UnauthorizedAccessException>(() => PluginSettingsStore.PluginFile(dir, "kanban", @"..\calendar\x.json"), "other plugin's folder");
        Throws<UnauthorizedAccessException>(() => PluginSettingsStore.PluginFile(dir, "kanban", @"..\..\enabled.json"), "settings file");
        Throws<UnauthorizedAccessException>(() => PluginSettingsStore.PluginFile(dir, "kanban", @"C:\Windows\x"), "absolute path");
        Throws<ArgumentException>(() => PluginSettingsStore.DataFolder(dir, "../x"), "bad id");
        True(!Enum.GetNames<PluginPermission>().Any(n => n.Contains("Net", StringComparison.OrdinalIgnoreCase) || n.Contains("Web", StringComparison.OrdinalIgnoreCase)), "no network permission exists");
    }

    // ------------------------------------------------------------------ PDF pre-check
    private sealed class FakeEngine(PdfFacts? facts, string? error = null) : IPdfEngine
    {
        public int Calls { get; private set; }
        public PdfFacts Inspect(string pdfPath) { Calls++; return error is null ? facts! : throw new EngineException(error); }
        public RenderedPage Render(string pdfPath, int page, int width, int height) => throw new NotSupportedException();
    }

    private static void PdfFake()
    {
        string dir = NewDir("pdf-fake");
        string small = Path.Combine(dir, "a.pdf");
        File.WriteAllBytes(small, new byte[1000]);
        PdfFacts F(int pages, double w = 595, double h = 842, bool pw = false) =>
            new("X", pw, pw, pages, Enumerable.Range(0, pages).Select(_ => new PdfPageSize(w, h, 0)).ToList());
        Eq("OK", PdfImportPreflight.Check(small, new FakeEngine(F(1))).Code, "1 page A4");
        Eq("OK", PdfImportPreflight.Check(small, new FakeEngine(F(100))).Code, "exactly 100 pages");
        Eq("E_PAGE_LIMIT", PdfImportPreflight.Check(small, new FakeEngine(F(101))).Code, "101 pages");
        Eq("E_PAGE_LIMIT", PdfImportPreflight.Check(small, new FakeEngine(F(0))).Code, "0 pages");
        Eq("OK", PdfImportPreflight.Check(small, new FakeEngine(F(1, 3072, 3072))).Code, "3072 pt = 4096 units (edge)");
        Eq("E_PAGE_GEOMETRY", PdfImportPreflight.Check(small, new FakeEngine(F(1, 3072.1, 100))).Code, "just over 4096 units");
        Eq("E_PASSWORD", PdfImportPreflight.Check(small, new FakeEngine(F(0, pw: true))).Code, "needs password");
        Eq("E_OPEN_FAILED", PdfImportPreflight.Check(small, new FakeEngine(null, "PDF_OPEN_FAILED")).Code, "broken");
        Eq("E_ENGINE", PdfImportPreflight.Check(small, new FakeEngine(null, "ENGINE_HASH_MISMATCH")).Code, "engine unusable");
        string big = Path.Combine(dir, "big.pdf");
        using (var fs = File.Create(big)) fs.SetLength(PdfImportPreflight.MaxBytes + 1);
        var eng = new FakeEngine(F(1));
        var v = PdfImportPreflight.Check(big, eng);
        True(v.Code == "E_SIZE_LIMIT" && eng.Calls == 0, "16 MiB + 1 refused before the engine");
        Eq("E_PATH", PdfImportPreflight.Check(Path.Combine(dir, "none.pdf"), eng).Code, "missing file");
    }

    // ------------------------------------------------------------------ N2: PDF -> new note
    private static void PdfNoteFake()
    {
        string dir = NewDir("pdf-note-fake"), target = NewDir("pdf-note-fake-target");
        string pdf = Path.Combine(dir, "講義.pdf");
        File.WriteAllBytes(pdf, Encoding.ASCII.GetBytes("%PDF-1.4 fake bytes for the builder"));
        string sha = SafeHash(pdf);
        PdfFacts F(int pages, PdfCropBox? crop, int rot = 0, string? hash = null) =>
            new(hash ?? sha, false, false, pages, Enumerable.Range(0, pages).Select(_ => new PdfPageSize(595, 842, rot, crop)).ToList());
        // engine older than 0.9.2 (no CropBox): refused, nothing written
        var old = PdfNoteBuilder.Create(pdf, target, new FakeEngine(F(2, null)));
        True(!old.Ok && old.Code == "E_ENGINE" && old.Message.Contains("0.9.2", StringComparison.Ordinal), "old engine refused: " + old.Code);
        Eq(0, Directory.GetFiles(target).Length, "nothing written for old engine");
        // file changed between the engine's check and reading: refused
        var changed = PdfNoteBuilder.Create(pdf, target, new FakeEngine(F(1, new(0, 0, 595, 842), hash: new string('0', 64))));
        Eq("E_HASH_MISMATCH", changed.Code, "changed during import");
        Eq(0, Directory.GetFiles(target).Length, "nothing written when changed");
        // limits come from the same preflight (D3): 101 pages refused, nothing written
        Eq("E_PAGE_LIMIT", PdfNoteBuilder.Create(pdf, target, new FakeEngine(F(101, new(0, 0, 595, 842)))).Code, "101 pages");
        Eq(0, Directory.GetFiles(target).Length, "nothing written over the limit");
        // rotated 90 with a CropBox: page size = displayed CropBox in WPF units; geometry kept as given
        var ok = PdfNoteBuilder.Create(pdf, target, new FakeEngine(F(3, new(10, 20, 300, 600), 90)), () => new DateTimeOffset(2026, 11, 11, 8, 0, 0, TimeSpan.Zero));
        True(ok.Ok, "created: " + ok.Message);
        Eq(Path.Combine(target, "講義.tnote"), ok.NotePath, "named after the PDF (NC-D9)");
        var loaded = NoteArchive.Load(ok.NotePath!);
        Eq("講義", loaded.Document.Title, "title");
        Eq(1, loaded.Document.SchemaVersion, "schema");
        Eq(3, loaded.Document.Pages.Count, "pages");
        var p0 = loaded.Document.Pages[0];
        Eq("PDF 1", p0.Name, "page name as test_notes");
        Eq(600 * 96.0 / 72, p0.Width, "rotated: width = crop height");
        Eq(300 * 96.0 / 72, p0.Height, "rotated: height = crop width");
        Eq(new PdfPageGeometry(10, 20, 300, 600, 90), p0.PdfBackground!.Geometry, "geometry");
        Eq(sha.ToLowerInvariant(), p0.PdfBackground!.AssetId, "asset id = lower-case SHA-256");
        Eq(1, p0.Layers.Count, "one layer");
        Eq(0, p0.Layers[0].Elements.Count, "empty layer");
        True(loaded.Assets.Keys.SequenceEqual([sha.ToLowerInvariant()]), "only the PDF as asset");
        using (var zip = System.IO.Compression.ZipFile.OpenRead(ok.NotePath!))
            True(zip.Entries.Select(e => e.FullName).OrderBy(x => x, StringComparer.Ordinal)
                .SequenceEqual(new[] { "assets/" + sha.ToLowerInvariant(), "document.json" }), "zip holds document.json + one asset");
        var again = PdfNoteBuilder.Create(pdf, target, new FakeEngine(F(1, new(0, 0, 595, 842))));
        Eq(Path.Combine(target, "講義 (2).tnote"), again.NotePath, "second import gets (2)");
        Eq(sha, SafeHash(pdf), "source PDF unchanged");
        Eq("E_TARGET", PdfNoteBuilder.Create(pdf, "relative", new FakeEngine(F(1, new(0, 0, 595, 842)))).Code, "relative target refused");
    }

    private static void PdfSources()
    {
        string dir = NewDir("pdf-sources");
        string file = Path.Combine(dir, "pdf_sources.json");
        Eq(0, PdfSourceFolders.Load(file).Count, "missing file = empty");
        PdfSourceFolders.Save(file, [@"C:\掃描\", @"D:\講義"]);
        True(PdfSourceFolders.Load(file).SequenceEqual([@"C:\掃描", @"D:\講義"]), "round trip, trailing slash removed");
        Throws<InvalidDataException>(() => PdfSourceFolders.Save(file, [@"C:\a", @"c:\A\"]), "duplicate refused");
        Throws<InvalidDataException>(() => PdfSourceFolders.Save(file, ["relative"]), "relative refused");
        Throws<InvalidDataException>(() => PdfSourceFolders.Save(file, Enumerable.Range(0, 17).Select(i => $@"C:\f{i}")), "17 folders refused");
        PdfSourceFolders.Save(file, Enumerable.Range(0, 16).Select(i => $@"C:\f{i}"));
        Eq(16, PdfSourceFolders.Load(file).Count, "16 folders ok");
        File.WriteAllText(file, "{broken");
        Eq(0, PdfSourceFolders.Load(file).Count, "broken file = empty");
        File.WriteAllText(file, """{"Version":2,"Folders":["C:\\x"]}""");
        Eq(0, PdfSourceFolders.Load(file).Count, "unknown version = empty");
        using (var fs = File.Create(file)) fs.SetLength(PdfSourceFolders.MaxBytes + 1);
        Eq(0, PdfSourceFolders.Load(file).Count, "oversize = empty");
    }

    /// <summary>Real engine (0.9.2): gen-a3-pages.pdf has an explicit CropBox, none (MediaBox), a MediaBox off the
    /// origin and /Rotate 90/0/270/180/0. Expected values read independently (PyMuPDF, 2026-11-11).</summary>
    private static void EnginePdfToNote(string worker, string lockPath, string fixtures)
    {
        string ws = NewDir("ws-note"), work = NewDir("pdf-note-real"), target = NewDir("pdf-note-real-target");
        string pdf = Path.Combine(work, "gen-a3-pages.pdf");
        File.Copy(Path.Combine(fixtures, "gen-a3-pages.pdf"), pdf);
        string before = SafeHash(pdf);
        var want = new[] { new PdfPageGeometry(50, 100, 500, 670, 90), new(40, 10, 460, 690, 0), new(0, 0, 600, 800, 270),
                           new(0, 0, 600, 800, 180), new(100, 200, 600, 800, 0) };
        var sw = Stopwatch.StartNew();
        using (var engine = new DspEngineWorker(worker, lockPath, ws))
        {
            var r = PdfNoteBuilder.Create(pdf, target, engine);
            Measurements["n2_pdf_to_note_5_pages_s"] = Math.Round(sw.Elapsed.TotalSeconds, 3);
            True(r.Ok, "created: " + r.Message);
            var note = NoteArchive.Load(r.NotePath!);
            Eq(5, note.Document.Pages.Count, "pages");
            for (int i = 0; i < 5; i++)
            {
                var g = note.Document.Pages[i].PdfBackground!.Geometry!.Value;
                True(Math.Abs(g.Left - want[i].Left) < 0.01 && Math.Abs(g.Bottom - want[i].Bottom) < 0.01 && Math.Abs(g.Width - want[i].Width) < 0.01
                     && Math.Abs(g.Height - want[i].Height) < 0.01 && g.RotationDegrees == want[i].RotationDegrees, $"page {i + 1} geometry {g} want {want[i]}");
                Eq(i, note.Document.Pages[i].PdfBackground!.PageIndex, "page index");
                True(Math.Abs(note.Document.Pages[i].Width - want[i].DisplayWidth * 96 / 72) < 0.01, $"page {i + 1} width");
            }
            Eq(before, SafeHash(pdf), "source PDF unchanged (hash)");
            True(note.Assets.Single().Value.AsSpan().SequenceEqual(File.ReadAllBytes(pdf)), "embedded PDF = source bytes");
            // refused cases leave no file behind
            int files = Directory.GetFiles(target).Length;
            string high = Path.Combine(work, "high-pages.pdf"), broken = Path.Combine(work, "decor-broken.pdf");
            File.Copy(Path.Combine(fixtures, "high-pages.pdf"), high);
            File.Copy(Path.Combine(fixtures, "decor-broken.pdf"), broken);
            Eq("E_PAGE_LIMIT", PdfNoteBuilder.Create(high, target, engine).Code, "over 100 pages");
            Eq("E_OPEN_FAILED", PdfNoteBuilder.Create(broken, target, engine).Code, "broken PDF");
            Eq(files, Directory.GetFiles(target).Length, "no file for refused PDFs");
            True(engine.SentCommands.All(DspEngineWorker.Commands.Contains), "only allowed commands sent");
        }
    }

    private static void PdfListAndName()
    {
        string dir = NewDir("pdf-list");
        File.WriteAllBytes(Path.Combine(dir, "舊.pdf"), new byte[100]);
        File.SetLastWriteTimeUtc(Path.Combine(dir, "舊.pdf"), DateTime.UtcNow.AddDays(-2));
        File.WriteAllBytes(Path.Combine(dir, "新.PDF"), new byte[200]);
        File.WriteAllBytes(Path.Combine(dir, "空.pdf"), new byte[3]);
        File.SetLastWriteTimeUtc(Path.Combine(dir, "空.pdf"), DateTime.UtcNow.AddDays(-1));
        File.WriteAllText(Path.Combine(dir, "not.txt"), "x");
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        File.WriteAllBytes(Path.Combine(dir, "sub", "深.pdf"), new byte[100]);
        string big = Path.Combine(dir, "大.pdf");
        using (var fs = File.Create(big)) fs.SetLength(20L * 1024 * 1024);
        File.SetLastWriteTimeUtc(big, DateTime.UtcNow.AddDays(-5));
        var rows = PdfImportPreflight.List([dir, dir, "relative"]);
        True(rows.Select(r => r.Name).SequenceEqual(["新.PDF", "空.pdf", "舊.pdf", "大.pdf"]), "newest first, top level only: " + string.Join(",", rows.Select(r => r.Name)));
        Eq("E_SIZE_LIMIT", rows.Single(r => r.Name == "大.pdf").QuickVerdict?.Code, "20 MiB listed but refused");
        True(rows.Single(r => r.Name == "大.pdf").QuickVerdict!.Message.Contains("16 MiB", StringComparison.Ordinal), "reason shown");
        Eq("E_SCHEMA", rows.Single(r => r.Name == "空.pdf").QuickVerdict?.Code, "tiny file");
        Eq(null, rows.Single(r => r.Name == "新.PDF").QuickVerdict, "normal file needs the engine");
        Eq(200, rows.Single(r => r.Name == "新.PDF").Size, "size");
        string target = NewDir("target");
        Eq(Path.Combine(target, "報告.tnote"), PdfImportPreflight.NewNotePath(target, @"C:\x\報告.pdf"), "name from PDF");
        File.WriteAllText(Path.Combine(target, "報告.tnote"), "");
        File.WriteAllText(Path.Combine(target, "報告 (2).tnote"), "");
        Eq(Path.Combine(target, "報告 (3).tnote"), PdfImportPreflight.NewNotePath(target, @"C:\x\報告.pdf"), "never overwrites");
    }

    /// <summary>Round 3 integration: 1999/2000/2001 limits, a fixed order for equal names in two folders, a total
    /// that only counts readable files, and a folder that cannot be listed is reported (not shown as "no PDFs").</summary>
    private static void PdfListBoundariesOrderUnreadable()
    {
        string dir = NewDir("pdf-boundaries");
        DateTime t0 = DateTime.UtcNow.AddDays(-3);
        void Add(int i)
        {
            string f = Path.Combine(dir, $"b_{i:D4}.pdf");
            File.WriteAllBytes(f, [1, 2, 3, 4, 5, 6, 7, 8]);
            File.SetLastWriteTimeUtc(f, t0.AddSeconds(i));
        }
        for (int i = 0; i < 1999; i++) Add(i);
        var r1999 = PdfImportPreflight.ListWithDetails([dir]);
        Eq(1999, r1999.Candidates.Count, "1999 listed"); True(!r1999.IsTruncated, "1999 not truncated"); Eq(1999, r1999.TotalFound, "1999 total");
        Add(1999);
        var r2000 = PdfImportPreflight.ListWithDetails([dir]);
        Eq(2000, r2000.Candidates.Count, "2000 listed"); True(!r2000.IsTruncated, "2000 not truncated"); Eq(2000, r2000.TotalFound, "2000 total");
        Add(2000);
        var r2001 = PdfImportPreflight.ListWithDetails([dir]);
        Eq(2000, r2001.Candidates.Count, "2001 -> 2000 listed"); True(r2001.IsTruncated, "2001 truncated"); Eq(2001, r2001.TotalFound, "2001 total");
        Eq("b_2000.pdf", r2001.Candidates[0].Name, "newest first");
        True(r2001.Candidates.All(c => c.Name != "b_0000.pdf"), "oldest dropped");
        Eq(2000, PdfImportPreflight.List([dir]).Count, "old List API still capped at 2000");

        // Equal name and time in two folders: same order every time (by full path), also when the heap must choose.
        string a = NewDir("pdf-tie-a"), b = NewDir("pdf-tie-b");
        DateTime tie = DateTime.UtcNow.AddHours(-1);
        foreach (string d in new[] { a, b })
        {
            string f = Path.Combine(d, "same.pdf");
            File.WriteAllBytes(f, [1, 2, 3, 4, 5, 6, 7, 8]);
            File.SetLastWriteTimeUtc(f, tie);
        }
        string first = string.CompareOrdinal(Path.Combine(a, "same.pdf"), Path.Combine(b, "same.pdf")) < 0 ? a : b;
        foreach (var order in new[] { new[] { a, b }, new[] { b, a } })
        {
            var all = PdfImportPreflight.ListWithDetails(order);
            Eq(Path.Combine(first, "same.pdf"), all.Candidates[0].Path, "equal name+time ordered by path");
            var one = PdfImportPreflight.ListWithDetails(order, limit: 1);
            Eq(Path.Combine(first, "same.pdf"), one.Candidates[0].Path, "heap keeps the same item as the display order");
            True(one.IsTruncated && one.TotalFound == 2, "tie truncation counted");
        }

        // A folder that exists but cannot be listed is counted; the readable folder's files are still returned.
        string locked = NewDir("pdf-locked");
        File.WriteAllBytes(Path.Combine(locked, "hidden.pdf"), [1, 2, 3, 4, 5, 6, 7, 8]);
        static int Icacls(params string[] args)
        {
            var psi = new ProcessStartInfo("icacls.exe") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (string s in args) psi.ArgumentList.Add(s);
            using var proc = Process.Start(psi)!;
            proc.StandardOutput.ReadToEnd(); proc.StandardError.ReadToEnd();
            proc.WaitForExit();
            return proc.ExitCode;
        }
        Eq(0, Icacls(locked, "/deny", "*S-1-1-0:(RD)"), "deny list permission on test folder");
        try
        {
            var mixed = PdfImportPreflight.ListWithDetails([locked, a]);
            Eq(1, mixed.UnreadableFolders, "locked folder reported");
            Eq(1, mixed.Candidates.Count, "readable folder still listed");
            True(mixed.Candidates.All(c => c.Name != "hidden.pdf"), "nothing invented from the locked folder");
            Eq(0, PdfImportPreflight.ListWithDetails([a]).UnreadableFolders, "readable folder not reported");
        }
        finally { Icacls(locked, "/remove:d", "*S-1-1-0"); }
    }

    private static void PdfListTopKAndTruncation()
    {
        string dir = NewDir("pdf-topk");
        DateTime baseTime = DateTime.UtcNow.AddDays(-10);

        // 1. 測試自訂 limit = 5，共有 10 個檔案
        for (int i = 1; i <= 10; i++)
        {
            string f = Path.Combine(dir, $"file_{i:D2}.pdf");
            File.WriteAllBytes(f, [1, 2, 3, 4, 5, 6, 7, 8]);
            File.SetLastWriteTimeUtc(f, baseTime.AddHours(i));
        }

        var res5 = PdfImportPreflight.ListWithDetails([dir], limit: 5);
        Eq(5, res5.Candidates.Count, "limit 5 count");
        True(res5.IsTruncated, "truncated when 10 files with limit 5");
        Eq(10, res5.TotalFound, "total found 10");
        // 最新 5 筆應為 file_10, file_09, file_08, file_07, file_06
        var names5 = res5.Candidates.Select(c => c.Name).ToList();
        True(names5.SequenceEqual(["file_10.pdf", "file_09.pdf", "file_08.pdf", "file_07.pdf", "file_06.pdf"]),
            "top 5 newest files: " + string.Join(",", names5));

        // 2. 測試同時間戳記穩定性（Tie-breaking by Name）
        string tieDir = NewDir("pdf-tie");
        DateTime tieTime = DateTime.UtcNow.AddDays(-1);
        foreach (string name in new[] { "Charlie.pdf", "Alice.pdf", "Bob.pdf" })
        {
            string f = Path.Combine(tieDir, name);
            File.WriteAllBytes(f, [1, 2, 3, 4, 5, 6, 7, 8]);
            File.SetLastWriteTimeUtc(f, tieTime);
        }
        var tieRes = PdfImportPreflight.ListWithDetails([tieDir]);
        var tieNames = tieRes.Candidates.Select(c => c.Name).ToList();
        True(tieNames.SequenceEqual(["Alice.pdf", "Bob.pdf", "Charlie.pdf"]),
            "same timestamp sorts by name: " + string.Join(",", tieNames));

        // 3. 無效/不存在資料夾不崩潰
        var emptyRes = PdfImportPreflight.ListWithDetails([Path.Combine(dir, "nonexistent"), ""]);
        Eq(0, emptyRes.Candidates.Count, "nonexistent folder returns empty");
        True(!emptyRes.IsTruncated, "empty not truncated");

        // 4. 大量檔案（2005 筆），驗證預設 limit 2000 下保留最新且不遺漏
        string bigDir = NewDir("pdf-2005");
        for (int i = 0; i < 2000; i++)
        {
            string f = Path.Combine(bigDir, $"doc_{i:D4}.pdf");
            File.WriteAllBytes(f, [1, 2, 3, 4, 5, 6, 7, 8]);
            File.SetLastWriteTimeUtc(f, baseTime.AddMinutes(i));
        }
        // 新增 5 個最新檔案（時間顯著比前面的 2000 個檔案更新）
        for (int i = 1; i <= 5; i++)
        {
            string f = Path.Combine(bigDir, $"newest_{i:D2}.pdf");
            File.WriteAllBytes(f, [1, 2, 3, 4, 5, 6, 7, 8]);
            File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddMinutes(i));
        }

        var bigRes = PdfImportPreflight.ListWithDetails([bigDir]);
        Eq(2000, bigRes.Candidates.Count, "exact 2000 count");
        True(bigRes.IsTruncated, "truncated when 2005 files");
        Eq(2005, bigRes.TotalFound, "total found 2005");
        // 最新 5 筆必須位居最前列
        var bigNames = bigRes.Candidates.Take(5).Select(c => c.Name).ToList();
        True(bigNames.SequenceEqual(["newest_05.pdf", "newest_04.pdf", "newest_03.pdf", "newest_02.pdf", "newest_01.pdf"]),
            "newest 5 files must be present at head: " + string.Join(",", bigNames));
    }

    // ------------------------------------------------------------------ thumbnails / engine
    // S4.6d1 M32 run 2: MCI refused the kit's 179-character path (error 304). Only the path choice is tested
    // (no audio device is opened, D232 A).
    private static void MciShortPath()
    {
        string longDir = @"C:\DSPDF\DuplexScanPDF\evidence\V0.10.0\S4_6D_GUI\20261123_022102\data\audio\2f2eeca28f95470f9135f3087bf1f399";
        string dest = Path.Combine(longDir, ".capture-89f664b1943942b4893fcf8177cedd89.wav");
        True(dest.Length > MciPath.Limit, "the failing path is too long");
        string temp = @"C:\Users\USER\AppData\Local\Temp\";
        Eq(@"C:\a\b\x.wav", MciPath.SaveTarget(@"C:\a\b\x.wav", _ => throw new InvalidOperationException(), temp, "lf1"), "short path kept");
        string shortDir = @"C:\DSPDF\DUPLEX~1\EVIDEN~1\V010~1.0\S4_6D_~1\202611~1\data\audio\2F2EEC~1";
        string viaShort = MciPath.SaveTarget(dest, d => d == longDir ? shortDir : null, temp, "lf0123456789");
        Eq(shortDir + @"\lf0123456789.wav", viaShort, "short folder form");
        Eq(temp + "lf0123456789.wav", MciPath.SaveTarget(dest, _ => null, temp, "lf0123456789"), "falls back to TEMP");
        True(MciPath.Fits(viaShort) && !Path.GetFileName(viaShort).StartsWith('.'), "MCI never sees a long or dot-leading name");
        string longTemp = @"C:\" + new string('t', 130) + @"\";
        Throws<IOException>(() => MciPath.SaveTarget(dest, _ => null, longTemp, "lf0123456789"), "no short path");
        Eq(@"C:\a\x.wav", MciPath.OpenName(@"C:\a\x.wav", _ => null), "short wave opened directly");
        string wave = Path.Combine(longDir, "11111111222233334444555555555555.wav");
        Eq(@"C:\S\X.WAV", MciPath.OpenName(wave, w => w == wave ? @"C:\S\X.WAV" : null), "long wave via its short name");
        Eq<string?>(null, MciPath.OpenName(wave, _ => null), "long wave without short name needs a copy");
    }

    private static void ThumbCache()
    {
        string dir = NewDir("thumbs");
        var cache = new ThumbnailCache(dir, capBytes: 3 * (12 + 100 * 100 * 4));
        string sha = new('A', 64);
        var page = new RenderedPage(100, 100, 400, Enumerable.Range(0, 40000).Select(i => (byte)i).ToArray());
        string key = ThumbnailCache.MakeKey(sha, 0, 100, 100);
        Eq(null, cache.TryGet(key), "miss");
        cache.Put(key, page);
        var hit = cache.TryGet(key);
        True(hit is not null && hit.Bgra.AsSpan().SequenceEqual(page.Bgra), "hit identical");
        for (int p = 1; p <= 4; p++) { cache.Put(ThumbnailCache.MakeKey(sha, p, 100, 100), page); Thread.Sleep(20); }
        Eq(3, Directory.GetFiles(dir, "*.bgra").Length, "capped (oldest removed)");
        Throws<ArgumentException>(() => ThumbnailCache.MakeKey("../x", 0, 10, 10), "bad key");
        string page999 = ThumbnailCache.MakeKey(sha, 999, 100, 100);
        string page1000 = ThumbnailCache.MakeKey(sha, 1000, 100, 100);
        True(page999 != page1000, "page 999 and 1000 have different keys");
        True(ThumbnailCache.MakeKey(sha, 999999, 100, 100).Contains("-p999999-", StringComparison.Ordinal), "last allowed page");
        Throws<ArgumentException>(() => ThumbnailCache.MakeKey(sha, 1000000, 100, 100), "page too large");
        Throws<ArgumentException>(() => ThumbnailCache.MakeKey(sha, -1, 100, 100), "negative page");
        cache.Put(page999, page);
        True(cache.TryGet(page999) is not null, "old three-digit key remains readable");
        Eq((75, 100), ThumbnailCache.Fit(595, 793.3, 100), "fit portrait");
        Eq(null, cache.TryGet("..\\..\\x"), "path-like key ignored");
    }

    private static void EngineLockCheck()
    {
        string dir = NewDir("fake-engine");
        string worker = Path.Combine(dir, EngineLock.WorkerExe);
        File.WriteAllBytes(worker, [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(dir, "pdfium.dll"), [4, 5, 6]);
        string Lock(string pdfiumSha, long workerSize = 3) => JsonSerializer.Serialize(new
        {
            schema = "dsp.engine-lock/1", engineVersion = "9.9.9", protocol = 2, selfContained = true, pdfiumSha256 = pdfiumSha,
            files = new object[]
            {
                new { path = EngineLock.WorkerExe, size = workerSize, sha256 = SafeHash(worker) },
                new { path = "pdfium.dll", size = 3, sha256 = SafeHash(Path.Combine(dir, "pdfium.dll")) },
            },
        });
        string lockPath = Path.Combine(dir, "lock.json");
        string pdfium = SafeHash(Path.Combine(dir, "pdfium.dll"));
        File.WriteAllText(lockPath, Lock(pdfium));
        Eq("ENGINE_PDFIUM_NOT_REVIEWED", EngineLock.Check(worker, lockPath).Code, "unreviewed PDFium refused");
        File.WriteAllText(lockPath, Lock(pdfium, workerSize: 4));
        Eq("ENGINE_HASH_MISMATCH", EngineLock.Check(worker, lockPath).Code, "size mismatch");
        File.WriteAllText(lockPath, Lock(pdfium));
        File.WriteAllBytes(Path.Combine(dir, "extra.dll"), [7]);
        Eq("ENGINE_FILES_MISSING", EngineLock.Check(worker, lockPath).Code, "unlisted dll refused");
        Eq("ENGINE_NOT_FOUND", EngineLock.Check(Path.Combine(dir, "other.exe"), lockPath).Code, "wrong exe name");
        Throws<EngineException>(() => new DspEngineWorker(worker, lockPath, NewDir("ws")).Dispose(), "worker refuses an unverified engine");
    }

    private static void EnginePreflight(string worker, string lockPath, string fixtures)
    {
        string ws = NewDir("ws");
        string work = NewDir("pdf-real");
        string Copy(string name) { string p = Path.Combine(work, name); File.Copy(Path.Combine(fixtures, name), p); return p; }
        var cases = new (string File, string Code, int Pages)[]
        {
            ("gen-a5-pages-33.pdf", "OK", 33),
            ("high-pages.pdf", "E_PAGE_LIMIT", -1),
            ("gen-large-page.pdf", "OK", 1),          // 1800 x 2400 pt = 2400 x 3200 units: inside 4096
            ("decor-broken.pdf", "E_OPEN_FAILED", -1),
        };
        var originals = cases.Select(c => (Path.Combine(fixtures, c.File), SafeHash(Path.Combine(fixtures, c.File)))).ToList();
        var sw = Stopwatch.StartNew();
        using (var engine = new DspEngineWorker(worker, lockPath, ws))
        {
            foreach (var c in cases)
            {
                string p = Copy(c.File);
                string before = SafeHash(p);
                var v = PdfImportPreflight.Check(p, engine);
                Eq(c.Code, v.Code, c.File + " (" + v.Message + ")");
                if (c.Pages > 0) Eq(c.Pages, v.Pages, c.File + " pages");
                Eq(before, SafeHash(p), c.File + " unchanged");
            }
            // page geometry at the edge: 3072 pt = 4096 units (OK), 3073 pt (refused), via real engine facts
            string edge = Path.Combine(work, "edge.pdf"), over = Path.Combine(work, "over.pdf");
            File.WriteAllBytes(edge, MinimalPdf(3072, 600));
            File.WriteAllBytes(over, MinimalPdf(3073, 600));
            Eq("OK", PdfImportPreflight.Check(edge, engine).Code, "3072 pt page (4096 units)");
            Eq("E_PAGE_GEOMETRY", PdfImportPreflight.Check(over, engine).Code, "3073 pt page");
            var enc = PdfImportPreflight.Check(Copy("decor-encrypted.pdf"), engine);
            Console.WriteLine($"     decor-encrypted.pdf -> {enc.Code}");
            True(enc.Code is "E_PASSWORD" or "OK", "encrypted: password refused or opens without one (" + enc.Code + ")");
            // exactly 16 MiB: a valid PDF padded with a PDF comment after %%EOF
            string padded = Path.Combine(work, "exact16.pdf");
            byte[] baseBytes = File.ReadAllBytes(Path.Combine(fixtures, "gen-a5-pages-33.pdf"));
            using (var fs = File.Create(padded))
            {
                fs.Write(baseBytes);
                byte[] pad = Encoding.ASCII.GetBytes("\n%" + new string(' ', 1022) + "\n");
                long left = PdfImportPreflight.MaxBytes - baseBytes.Length;
                while (left > 0) { int n = (int)Math.Min(pad.Length, left); fs.Write(pad, 0, n); left -= n; }
            }
            Eq(PdfImportPreflight.MaxBytes, new FileInfo(padded).Length, "exactly 16 MiB");
            var v16 = PdfImportPreflight.Check(padded, engine);
            Console.WriteLine($"     exact 16 MiB -> {v16.Code} ({v16.Message})");
            Eq("OK", v16.Code, "exactly 16 MiB accepted");
            True(engine.SentCommands.All(DspEngineWorker.Commands.Contains), "only allowed commands sent");
            True(engine.Handshake is not null && (string?)engine.Handshake["engineVersion"] == engine.Check.EngineVersion, "handshake engine version = lock");
        }
        Measurements["engine_preflight_6_files_s"] = Math.Round(sw.Elapsed.TotalSeconds, 3);
        foreach (var (path, hash) in originals) Eq(hash, SafeHash(path), "fixture untouched " + Path.GetFileName(path));
        Eq(0, Directory.GetDirectories(ws).Length, "session folder removed after Dispose");
    }

    /// <summary>One blank page of <paramref name="w"/> x <paramref name="h"/> pt, with a correct xref table.</summary>
    private static byte[] MinimalPdf(int w, int h)
    {
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {w} {h}] /Resources << >> >>",
        ];
        var sb = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (int i = 0; i < objects.Length; i++)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(sb.ToString()));
            sb.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        int xref = Encoding.ASCII.GetByteCount(sb.ToString());
        sb.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (int o in offsets) sb.Append($"{o:D10} 00000 n \n");
        sb.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    private static void EngineThumbnail(string worker, string lockPath, string fixtures)
    {
        string ws = NewDir("ws-thumb");
        string pdf = Path.Combine(NewDir("thumb-src"), "src.pdf");
        File.Copy(Path.Combine(fixtures, "gen-a5-pages-33.pdf"), pdf);
        var cache = new ThumbnailCache(NewDir("thumb-cache"));
        using var engine = new DspEngineWorker(worker, lockPath, ws);
        var facts = engine.Inspect(pdf);
        var (w, h) = ThumbnailCache.Fit(facts.PageSizes[0].Width, facts.PageSizes[0].Height, 256);
        var sw = Stopwatch.StartNew();
        var page = engine.Render(pdf, 0, w, h);
        Measurements["engine_thumbnail_256_s"] = Math.Round(sw.Elapsed.TotalSeconds, 3);
        Eq(w * h * 4, page.Bgra.Length, "BGRA size");
        True(page.Bgra.Any(b => b != 0xFF), "not blank white");
        string key = ThumbnailCache.MakeKey(facts.Sha256, 0, w, h);
        cache.Put(key, page);
        True(cache.TryGet(key)!.Bgra.AsSpan().SequenceEqual(page.Bgra), "cached thumbnail identical");
        var big = engine.Render(pdf, 0, 2400, 2000);   // > 4 M pixels: tiled
        Eq(2400 * 2000 * 4, big.Bgra.Length, "tiled render size");
    }
}
