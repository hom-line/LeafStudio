using DuplexScanPDF.Dsp;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Shell.UI.Translate;
using DuplexScanPDF.Translate;
using System.Diagnostics;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    // S5.2c2a: test_app_store_v0912.History.test_never_stores_content.
    private static void T255HistoryContentPrivacy()
    {
        string dir = NewDir("t255-history-content");
        string source = Path.Combine(dir, "secret.pdf");
        const string content = "%PDF-1.4\nsecret words\n%%EOF\n";
        File.WriteAllText(source, content);

        var history = new History(Path.Combine(dir, "history.json"));
        True(history.Add("export", source) is not null, "history records the test PDF");
        string saved = File.ReadAllText(history.FilePath);
        True(!saved.Contains("secret words", StringComparison.Ordinal),
            "history.json does not store PDF contents");
    }

    // S5.2c2a: test_app_store_v0912.History.test_refresh_shows_new_modified_date_and_missing_files.
    private static void T256HistoryRefresh()
    {
        string dir = NewDir("t256-history-refresh");
        string source = Path.Combine(dir, "a.pdf");
        File.WriteAllText(source, "x");
        File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddMinutes(-5));
        var history = new History(Path.Combine(dir, "history.json"));
        var item = history.Add("export", source) ?? throw new InvalidOperationException("history did not record PDF");

        File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddMinutes(5));
        True(history.Refresh(item).Modified > item.Modified, "refresh sees the new modification time");
        File.Move(source, source + ".gone");
        True(history.Refresh(item).Exists == false, "refresh reports a missing source");
    }

    // S5.2c2a: test_app_store_v0912.History.test_limit_and_merge.
    private static void T257HistoryLimitAndMerge()
    {
        string dir = NewDir("t257-history-merge");
        var history = new History(Path.Combine(dir, "history.json"));
        for (int i = 0; i < AppStore.MaxHistory + 5; i++)
            True(history.Add("export", Path.Combine(dir, $"f{i}.pdf"), now: i) is not null,
                "history accepts item " + i);
        Eq(AppStore.MaxHistory, history.Items.Count, "history keeps at most 500 items");

        var newer = (JsonObject)history.RawItems()[0]!.DeepClone();
        newer["recorded_at"] = 1_000_000_000;
        newer["pages"] = 99;
        var added = new JsonObject
        {
            ["id"] = "zz", ["path"] = @"C:\x.pdf", ["name"] = "x.pdf", ["folder"] = @"C:\",
            ["kind"] = "export", ["recorded_at"] = 1_000_000_001,
        };
        history.Merge(new JsonArray(newer, added, new JsonObject { ["bad"] = 1 }));
        Eq("zz", history.Items[0].Id, "new remote item moves to the top");
        Eq(99, history.Items[1].Pages, "newer remote version replaces the same id");
        True(history.Items.Count <= AppStore.MaxHistory, "merge still keeps at most 500 items");
    }

    private static (string Inbox, string Request, string Pdf) Request258(string root)
    {
        string inbox = NotesHandoff.ToDir(root);
        Directory.CreateDirectory(inbox);
        string pdf = Path.Combine(inbox, "paper.pdf");
        File.Copy(Path.Combine(_repo, "app", "Shell.Tests", "Samples", "s413b", "s413b-plain.pdf"), pdf);
        var now = DateTimeOffset.UtcNow;
        string id = Guid.NewGuid().ToString("N");
        string request = NotesHandoff.RequestPath(inbox, id);
        NotesHandoff.WriteJsonAtomic(request, NotesHandoff.MakeRequest("import_pdf", "paper.pdf", new FileInfo(pdf).Length,
            Sha(pdf), 1, "paper.pdf", "test", now, id));
        return (inbox, request, pdf);
    }

    private static HandoffCheck Validate258(string inbox, string request) =>
        NotesHandoff.ValidateRequest(inbox, request, new HashSet<string> { "import_pdf" }, null, DateTimeOffset.UtcNow);

    private static void Junction258(string target, string link)
    {
        var start = new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{target}\"")
        { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("mklink did not start");
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        True(process.WaitForExit(10000) && process.ExitCode == 0, "created a real junction: " + output);
        True((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0, "junction has the reparse attribute");
    }

    // S5.2c2a: HB03Reparse.test_junction_folder.
    private static void T258HandoffJunctionFolder()
    {
        string root = NewDir("t258-junction-folder");
        var staged = Request258(Path.Combine(root, "real"));
        Eq("SUCCESS", Validate258(staged.Inbox, staged.Request).Status, "ordinary inbox is valid");
        string linked = NotesHandoff.ToDir(Path.Combine(root, "linked"));
        Directory.CreateDirectory(Path.GetDirectoryName(linked)!);
        Junction258(staged.Inbox, linked);
        string request = Path.Combine(linked, Path.GetFileName(staged.Request));
        var rejected = Validate258(linked, request);
        Eq("REJECTED", rejected.Status, "junction inbox is rejected");
        Eq("E_REPARSE", rejected.Code, "junction inbox code");
    }

    // S5.2c2a: HB03Reparse.test_pdf_reparse_point.
    private static void T259HandoffPdfReparse()
    {
        string root = NewDir("t259-pdf-junction");
        var staged = Request258(root);
        Eq("SUCCESS", Validate258(staged.Inbox, staged.Request).Status, "ordinary PDF is valid");
        File.Move(staged.Pdf, Path.Combine(root, "original.pdf"));
        // A junction named paper.pdf is a real reparse point at the requested PDF path.
        string target = Path.Combine(root, "junction-target");
        Directory.CreateDirectory(target);
        Junction258(target, staged.Pdf);
        var rejected = Validate258(staged.Inbox, staged.Request);
        Eq("REJECTED", rejected.Status, "PDF reparse point is rejected");
        Eq("E_REPARSE", rejected.Code, "PDF reparse code");
    }

    // S5.2c2a: HB08Atomic.test_interrupted_write_leaves_nothing.
    private static void T260HandoffAtomicRenameFailure()
    {
        string dir = NewDir("t260-atomic-rename");
        string target = Path.Combine(dir, "x.json");
        Directory.CreateDirectory(target); // File.Exists is false; the real File.Move fails after the temp write.
        Throws<IOException>(() => NotesHandoff.WriteJsonAtomic(target, new JsonObject { ["a"] = 1 }), "rename onto a directory fails");
        True(Directory.Exists(target), "pre-existing target directory is untouched");
        Eq(0, Directory.GetFiles(dir, "x.json*", SearchOption.TopDirectoryOnly).Length, "no final file or temporary file remains");
    }

    // S5.2c2a: Stage.test_changed_source_leaves_no_copy.
    private static void T261BridgeChangedSourceNoCopy()
    {
        string root = NewDir("t261-stage-change");
        string original = Path.Combine(root, "original"), replacement = Path.Combine(root, "replacement");
        Directory.CreateDirectory(original);
        Directory.CreateDirectory(replacement);
        string first = Path.Combine(original, "large.pdf"), second = Path.Combine(replacement, "large.pdf");
        using (var file = new FileStream(first, FileMode.CreateNew)) file.SetLength(256L * 1024 * 1024);
        using (var file = new FileStream(second, FileMode.CreateNew))
        {
            file.SetLength(256L * 1024 * 1024);
            file.WriteByte(1);
        }
        string link = Path.Combine(root, "source-link");
        Junction258(original, link);
        string source = Path.Combine(link, "large.pdf"), folder = Path.Combine(root, "out");
        var bridge = new NotesBridge(Path.Combine(root, "data"));
        Directory.CreateDirectory(folder);
        var task = Task.Run(() =>
        {
            try { bridge.StagePdf(source, folder, DateTimeOffset.Now); return "SUCCESS"; }
            catch (NotesHandoffException ex) { return ex.Code; }
        });
        var timer = Stopwatch.StartNew();
        while (!Directory.EnumerateFiles(folder, "*.pdf").Any() && !task.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(30))
            Thread.Sleep(1);
        True(Directory.EnumerateFiles(folder, "*.pdf").Any(), "copy started before changing the source");
        Directory.Delete(link);
        Junction258(replacement, link);
        Eq(Sha(second), Sha(source), "source path now reads different real bytes");
        True(task.Wait(TimeSpan.FromSeconds(40)), "staging finished");
        Eq("SOURCE_CHANGED", task.Result, "changed source refused");
        Eq(0, Directory.GetFiles(folder, "*.pdf").Length, "no hand-off PDF remains");
    }

    // S5.2c2a: Translate.test_work_file_cannot_replace_a_source.
    private static void T262TranslationOutputCannotReplaceSource()
    {
        string dir = NewDir("t262-translate-source");
        string source = Path.Combine(dir, "a.pdf");
        File.WriteAllText(source, "source bytes");
        var work = new TranslationWork { Title = "test" };
        work.Sources.Add(new(source, Translator.Sha256File(source)));
        string before = Sha(source);
        var engine = new FakePdfEngine411();
        string saved = Path.Combine(dir, "work.dsptr.json");
        File.WriteAllText(saved, work.ToJson(DateTimeOffset.Now));
        using var vm = new TranslateViewModel(new TranslateServices
        {
            Text = key => key, DataDirectory = Path.Combine(dir, "settings"), Engine = () => engine,
        });
        Pump(() => !vm.Busy);
        Wait(vm.OpenWork(saved));
        True(vm.Work is not null, "work opened: " + vm.Status);
        Wait(vm.Export(TranslateOutput.Work, source));
        Eq("translate.export.source", vm.Status, "work draft may not replace its source");
        Eq(before, Sha(source), "source remains unchanged after refused work export");
        string draft = Path.Combine(dir, "a_翻譯工作稿.md");
        Wait(vm.Export(TranslateOutput.Markdown, draft));
        True(File.Exists(draft), "separate work draft is written");
        Eq(before, Sha(source), "separate draft did not change source");
    }

    // S5.2c2a: SessionTests.test_changed_source_is_detected.
    private static void T263TranslationDetectsChangedSource()
    {
        string dir = NewDir("t263-source-hash");
        string source = Path.Combine(dir, "a.pdf"), output = Path.Combine(dir, "out.pdf");
        File.WriteAllText(source, "one");
        var work = new TranslationWork { Title = "test" };
        work.Sources.Add(new(source, Translator.Sha256File(source)));
        Eq(0, work.ChangedSources(Translator.Sha256File).Count, "unchanged source is accepted");
        File.WriteAllText(source, "two");
        Eq(source, work.ChangedSources(Translator.Sha256File).Single(), "real change detected by SHA-256");
        var engine = new FakePdfEngine411();
        Eq("SOURCES_CHANGED", Throws<TranslatePdfException>(() => TranslatedPdf.Export(work, output, engine,
            PageLayout.Translated, null, false, null), "changed source export").Code, "export refuses changed source");
        True(!File.Exists(output) && engine.Builds.Count == 0, "changed source produced no output");
    }

    // S5.2c2a: RealPdfGateTests.test_expand_sources_refuses_password_pdf.
    private static void T264PasswordPdfRefused()
    {
        string dir = NewDir("t264-password-pdf");
        string plain = Sample413b("s413b-plain.pdf", dir);
        string locked = Sample413b("s413b-locked.pdf", dir);
        using var host = RealEngine();
        var engine = host.Get() ?? throw new InvalidOperationException("real PDF engine unavailable: " + host.Problem);
        var plainFacts = engine.Inspect(plain);
        True(plainFacts.Pages > 0 && !plainFacts.NeedsPassword, "ordinary PDF is readable for preview");
        var cache = new DocInfoCache(() => engine, () => new TrustStore(NewDir("t264-trust")));
        var info = cache.Summary(locked);
        True(info.Security.NeedsPassword, "real encrypted PDF requires a password");
        var gate = SecurityGate.Check("import", [info.Security]);
        True(!gate.Allow, "password PDF import is refused");
        Eq("ENCRYPTED_NEEDS_PASSWORD", gate.Code, "password refusal code");
        var preflight = NotesHandoff.Preflight(locked, null, path =>
        {
            var facts = engine.Inspect(path);
            return new HandoffPdf(facts.NeedsPassword, facts.Pages, facts.PageSizes.Select(p => (p.Width, p.Height)).ToArray());
        });
        Eq("E_PDF_INVALID", preflight.Code, "password PDF hand-off is refused");
    }
}
