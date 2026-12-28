using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Exchange;
using DuplexScanPDF.Notes.UI.Views;
using DuplexScanPDF.Shell.UI;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.6e (spec _handoff/S4_6E_NOTES_EXCHANGE_SPEC_zh_TW.md, D222-D227 A): 匯入中心, 匯出與備份, 批量匯出 and
/// 文字核對. The work is test_notes' own code (vendored byte for byte); these tests check that Leaf's screens call it
/// the way test_notes' windows do (outputs byte for byte against calling the code directly), that every refusal
/// reaches the screen, that nothing is replaced, and that test_notes' folders are only read.</summary>
internal static partial class Program
{
    private static readonly UTF8Encoding Utf8NoBom46e = new(false);

    private static Dictionary<string, string> Hashes46e(string dir) =>
        Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(dir, f).Replace('\\', '/'), Sha, StringComparer.Ordinal);

    private static void SameTree46e(string expected, string actual, string what)
    {
        var a = Hashes46e(expected);
        var b = Hashes46e(actual);
        Eq(string.Join(",", a.Keys.Order(StringComparer.Ordinal)), string.Join(",", b.Keys.Order(StringComparer.Ordinal)), what + ": the same files");
        foreach (var (k, v) in a) Eq(v, b[k], what + ": " + k + " byte for byte");
    }

    /// <summary>A 16-kHz mono 16-bit PCM WAV of <paramref name="ms"/> milliseconds (test_notes' recording format).</summary>
    private static void Wav46e(string path, int ms)
    {
        int data = ms * 32;
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8); w.Write(36 + data); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(16000); w.Write(32000); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(data);
        for (int i = 0; i < data / 2; i++) w.Write((short)(Math.Sin(i / 20.0) * 3000));
    }

    /// <summary>One recording of <paramref name="documentId"/> published into <paramref name="audioDir"/> the way test_notes does.</summary>
    private static Guid Recording46e(Guid documentId, string audioDir)
    {
        string wav = Path.Combine(NewDir("rec46e"), "take.wav");
        Wav46e(wav, 1000);
        var session = new AudioTimelineRecording { DocumentId = documentId, StartedUtc = DateTimeOffset.UtcNow, DurationMilliseconds = 1000 };
        AudioTimelineSidecarStore.Publish(session, wav, audioDir);
        return session.RecordingId;
    }

    private static (Window Window, ShellViewModel Vm, ShellView View, DuplexScanPDF.Notes.UI.ViewModels.AllNotesViewModel Notes, DuplexScanPDF.Notes.UI.NotesEnvironment Env)
        OpenNotes46e(string tag, string language, Action<string> fill, int count)
    {
        string root = NewDir(tag);
        fill(root);
        string shell = NewDir(tag + "-shell");
        new ShellSettings { DataDirectory = shell }.SaveLanguageChoice(language);
        var env = NotesEnv([root], out _);
        var (window, vm, view) = Open(Services(env, shell));
        vm.Prefs.Animations = ShellSettings.AnimationsOff;
        vm.Navigate("notes");
        var notes = vm.Notes!;
        Pump(() => !notes.IsLoading && notes.Entries.Count == count, 15);
        return (window, vm, view, notes, env);
    }

    private static void Refused46e(string status, string prefix, string contains, string what)
    {
        True(status.StartsWith(prefix, StringComparison.Ordinal) && status.Contains(contains, StringComparison.Ordinal), what + ": " + status);
        Console.WriteLine("  " + what + ": " + status.Replace('\n', ' '));
    }

    /// <summary>A copy of <paramref name="pack"/> changed by <paramref name="change"/> (ZIP update mode).</summary>
    private static string Tampered46e(string pack, string dir, string name, Action<ZipArchive> change)
    {
        string copy = Path.Combine(dir, name);
        File.Copy(pack, copy);
        using (var zip = ZipFile.Open(copy, ZipArchiveMode.Update)) change(zip);
        return copy;
    }

    // ------------------------------------------------------------------ T146 匯入中心
    private static void T146Import()
    {
        string src = NewDir("imp146-src");
        string notePath = InkNote46(src, "Import note");
        string md = Path.Combine(src, "plain.md");
        File.WriteAllText(md, "# Title\n\nHello [[Other]]\n", Utf8NoBom46e);
        string txt = Path.Combine(src, "plain.txt");
        File.WriteAllText(txt, "第一行\n第二行\n", new UTF8Encoding(true));
        string vault = Path.Combine(src, "vault");
        Directory.CreateDirectory(Path.Combine(vault, "sub"));
        File.WriteAllText(Path.Combine(vault, "a.md"), "A page", Utf8NoBom46e);
        File.WriteAllText(Path.Combine(vault, "sub", "b.md"), "B page", Utf8NoBom46e);
        File.WriteAllText(Path.Combine(vault, "sub", "skip.png"), "not markdown", Utf8NoBom46e);
        string pack = Path.Combine(src, "pack.tnpack");
        _ = PortableNotebookPackage.Export(notePath, pack, Path.Combine(src, "no-audio"));
        var before = Hashes46e(src);

        var (window, _, view, notes, _) = OpenNotes46e("imp146", ShellText.Zh, root => SaveNote(root, "Existing", "x"), 1);
        string root = notes.Roots[0];
        _maxUiSlice = 0;
        Click46(window, view, ExchangeNames.Open);
        Pump(() => notes.Exchange is not null && window.GetVisualDescendants().OfType<NoteExchangeView>().Any(v => v.IsEffectivelyVisible), 5);
        var x = notes.Exchange!;
        Eq(root, x.Target, "D227 A: imports go to the notes centre's first folder");
        True(!notes.IsGridOpen, "the import centre covers the notes grid");
        foreach (string k in DuplexScanPDF.Notes.UI.ViewModels.NoteExchangeViewModel.Kinds) Named<Button>(window, ExchangeNames.Kind(k));

        var outputs = new Dictionary<string, string>();
        foreach (var (kind, source) in new[] { ("tnote", notePath), ("text", md), ("text", txt), ("vault", vault), ("tnpack", pack) })
        {
            Wait(x.ChooseAsync(kind, source));
            True(x.HasPreview, kind + " preview: " + x.Status);
            var direct = SafeNoteImport.Preview(source);
            Eq(direct.Kind, x.Preview!.Kind, kind + " kind as test_notes");
            Eq(direct.SourceSha256, x.Preview.SourceSha256, kind + " fingerprint as test_notes");
            Eq(direct.PageCount, x.Preview.PageCount, kind + " pages as test_notes");
            True(x.Status.Contains(direct.Limitation, StringComparison.Ordinal), kind + " shows test_notes' limitation");
            Click46(window, window.GetVisualDescendants().OfType<NoteExchangeView>().First(), ExchangeNames.Import);
            Pump(() => !x.IsBusy && x.LastImport is not null && !x.HasPreview, 20);
            outputs[Path.GetFileName(source)] = x.LastImport!;
            True(x.Status.StartsWith("匯入成功：", StringComparison.Ordinal), kind + " imported: " + x.Status);
        }
        Eq(Sha(notePath), Sha(outputs["Import note.tnote"]), ".tnote import is a byte-for-byte copy");
        var mdNote = NoteArchive.Load(outputs["plain.md"]).Document;
        Eq(1, mdNote.Pages.Count, ".md becomes one page");
        Eq("# Title\n\nHello [[Other]]\n", mdNote.Pages[0].Layers[0].Elements.OfType<TextElement>().Single().Text, ".md text kept as text");
        Eq("第一行\n第二行\n", NoteArchive.Load(outputs["plain.txt"]).Document.Pages[0].Layers[0].Elements.OfType<TextElement>().Single().Text, ".txt text without the BOM");
        var vaultNote = NoteArchive.Load(outputs["vault"]).Document;
        Eq("a.md|sub/b.md", string.Join("|", vaultNote.Pages.Select(p => p.Name)), "vault: one page per .md in order");
        Eq(Sha(notePath), Sha(Path.Combine(outputs["pack.tnpack"], "document.tnote")), ".tnpack restored to a new folder");
        True(outputs.Values.All(o => o.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)), "everything went into the first folder");
        Pump(() => !notes.IsLoading && notes.Entries.Any(e => string.Equals(e.Path, outputs["plain.md"], StringComparison.OrdinalIgnoreCase)), 10);
        True(notes.Entries.Any(e => string.Equals(e.Path, Path.Combine(outputs["pack.tnpack"], "document.tnote"), StringComparison.OrdinalIgnoreCase)),
            "the notes centre lists the imported notes");
        True(x.Notes.Any(n => string.Equals(n.Path, outputs["plain.md"], StringComparison.OrdinalIgnoreCase)),
            "the batch export list shows the imported notes too");

        // refusals reach the screen
        Wait(x.ChooseAsync("tnote", md));
        True(!x.HasPreview, "an .md chosen as .tnote is not previewed");
        Refused46e(x.Status, "預覽失敗／拒絕：", "選擇的來源格式與匯入模式不符。", "kind mismatch");
        Eq("", x.Source, "a refused choice leaves no old source on screen");
        Wait(x.ChooseAsync("tnote", notePath));
        Wait(x.ImportAsync());
        Refused46e(x.Status, "匯入失敗／拒絕：", "不允許覆寫", "the same import again");
        string bad = Path.Combine(NewDir("imp146-bad"), "latin1.txt");
        File.WriteAllBytes(bad, [0x63, 0x61, 0x66, 0xE9, 0x0A]);
        Wait(x.ChooseAsync("text", bad));
        Refused46e(x.Status, "預覽失敗／拒絕：", "Unable to translate", "not UTF-8");
        string big = NewDir("imp146-vault101");
        for (int i = 0; i < 101; i++) File.WriteAllText(Path.Combine(big, $"p{i:000}.md"), "x", Utf8NoBom46e);
        Wait(x.ChooseAsync("vault", big));
        Refused46e(x.Status, "預覽失敗／拒絕：", "1–100", "101 Markdown files");
        string later = Path.Combine(NewDir("imp146-later"), "later.md");
        File.WriteAllText(later, "before", Utf8NoBom46e);
        Wait(x.ChooseAsync("text", later));
        True(x.HasPreview, "later.md previewed");
        File.WriteAllText(later, "after", Utf8NoBom46e);
        Wait(x.ImportAsync());
        Refused46e(x.Status, "匯入失敗／拒絕：", "匯入來源在預覽後已變更", "changed after preview");
        string tamperDir = NewDir("imp146-tamper");
        foreach (var (name, change, why) in new (string, Action<ZipArchive>, string)[]
                 {
                     ("changed.tnpack", z =>
                     {
                         var e = z.GetEntry("note/document.tnote")!;
                         byte[] bytes;
                         using (var s = e.Open()) { using var m = new MemoryStream(); s.CopyTo(m); bytes = m.ToArray(); }
                         e.Delete();
                         bytes[^1] ^= 0x01;
                         using var w = z.CreateEntry("note/document.tnote").Open();
                         w.Write(bytes);
                     }, "SHA-256 雜湊值不符"),
                     ("extra.tnpack", z => { using var w = z.CreateEntry("extra.txt").Open(); w.Write("x"u8); }, "封存檔含有不明或過大的項目"),
                     ("dotdot.tnpack", z =>
                     {
                         z.GetEntry("manifest.json")!.Delete();
                         using var w = z.CreateEntry("../manifest.json").Open(); w.Write("{}"u8);
                     }, "ZIP 路徑或目錄不受信任"),
                 })
        {
            Wait(x.ChooseAsync("tnpack", Tampered46e(pack, tamperDir, name, change)));
            True(!x.HasPreview, name + " not previewed");
            Refused46e(x.Status, "預覽失敗／拒絕：", why, name);
        }

        var after = Hashes46e(src);
        Eq(before.Count, after.Count, "no file added to the sources");
        foreach (var (k, v) in before) Eq(v, after[k], "source unchanged: " + k);
        Measurements["s46e_import_max_pause_s"] = Math.Round(_maxUiSlice, 3);
        True(_maxUiSlice < 1.5, $"import centre UI pause {_maxUiSlice:0.000} s < 1.5 s");

        // English: the button and the panel follow the language
        x.CloseCommand.Execute(null);
        Pump(() => notes.Exchange is null && notes.IsGridOpen, 5);
        window.Close();
        var (w2, _, view2, notes2, _) = OpenNotes46e("imp146-en", ShellText.En, root2 => SaveNote(root2, "Existing", "x"), 1);
        Eq("Import & batch export", Named<DuplexScanPDF.Shell.UI.Design.LeafButton>(w2, ExchangeNames.Open).Text, "English button");
        Click46(w2, view2, ExchangeNames.Open);
        Pump(() => notes2.Exchange is not null, 5);
        Eq("Import to a new place (nothing replaced)", notes2.Exchange!.T["xchg.import"], "English panel");
        w2.Close();
    }

    // ------------------------------------------------------------------ T147 匯出格式中心 and 批量匯出
    private static void T147Export()
    {
        var (window, _, _, view, ink) = OpenInk46("ink147", ShellText.Zh, 1280, root => { InkNote46(root, "Ink 147"); return "Ink 147"; });
        var env = _env46!;
        string note = ink.Entry.Path;
        string noteSha = Sha(note);
        var loaded = NoteArchive.Load(note);
        string outDir = NewDir("x147-out"), refDir = NewDir("x147-ref");
        _maxUiSlice = 0;
        Click46(window, view, InkExchangeNames.Open);
        Pump(() => ink.ExchangeOpen && Named<Border>(view, InkExchangeNames.Panel).IsEffectivelyVisible, 5);
        foreach (string f in InkExchangeNames.Formats) True(Named<Button>(view, InkExchangeNames.Format(f)).IsEffectivelyEnabled, f + " button");
        foreach (string a in InkExchangeNames.Portable) True(Named<Button>(view, InkExchangeNames.PortableAction(a)).IsEffectivelyEnabled, a + " button");

        string copy = Path.Combine(outDir, "copy.tnote");
        Wait(ink.ExportFormatAsync("tnote", copy));
        Eq(noteSha, Sha(copy), ".tnote copy byte for byte");
        True(ink.ExchangeReport.StartsWith("新檔已產生：", StringComparison.Ordinal), "report: " + ink.ExchangeReport);
        string a1 = Path.Combine(outDir, "a.txt"), r1 = Path.Combine(refDir, "a.txt");
        Wait(ink.ExportFormatAsync("txt", a1));
        PlainTextNoteExport.Save(loaded.Document, r1);
        Eq(Sha(r1), Sha(a1), ".txt as test_notes' PlainTextNoteExport");
        string a2 = Path.Combine(outDir, "a.md"), r2 = Path.Combine(refDir, "a.md");
        Wait(ink.ExportFormatAsync("md", a2));
        SingleMarkdownExport.Save(note, r2);
        Eq(Sha(r2), Sha(a2), ".md as test_notes' SingleMarkdownExport");
        Wait(ink.ExportFormatAsync("vault", outDir));
        string vaultName = "test_notes_Vault_" + loaded.Document.Id.ToString("N");
        True(ink.ExchangeReport.StartsWith("新 Vault：", StringComparison.Ordinal), "vault report: " + ink.ExchangeReport);
        MarkdownKnowledgeExport.ExportVault(note, Path.Combine(refDir, vaultName), true, NoteExchange.ReviewPathForRead(loaded.Document.Id, env.ExchangePaths));
        SameTree46e(Path.Combine(refDir, vaultName), Path.Combine(outDir, vaultName), "Markdown Vault as test_notes' ExportVault");
        string pack = Path.Combine(outDir, "p.tnpack");
        Wait(ink.ExportFormatAsync("tnpack", pack));
        var info = PortableNotebookPackage.Inspect(pack);
        Eq(loaded.Document.Id, info.Manifest.DocumentId, ".tnpack DocumentId");
        Eq(noteSha.ToLowerInvariant(), info.Manifest.NoteSha256, ".tnpack holds the saved note");
        Eq(0, info.Manifest.Recordings.Count, "no recordings for this note");
        True(ink.ExchangeReport.StartsWith("匯出並驗證：", StringComparison.Ordinal), "tnpack report: " + ink.ExchangeReport);

        string aSha = Sha(a1);
        Wait(ink.ExportFormatAsync("txt", a1));
        Refused46e(ink.ExchangeReport, "操作拒絕／失敗：", "不允許覆寫", "existing target");
        Eq(aSha, Sha(a1), "the existing file was not replaced");
        Wait(ink.ExportFormatAsync("vault", outDir));
        Refused46e(ink.ExchangeReport, "操作拒絕／失敗：", "目的地必須是尚未存在的新資料夾，不允許覆寫。", "existing vault folder");
        string wrong = Path.Combine(outDir, "wrong.md");
        Wait(ink.ExportFormatAsync("txt", wrong));
        Refused46e(ink.ExchangeReport, "操作拒絕／失敗：", "僅支援匯出為 .txt 檔案。", "a failing export");
        True(!File.Exists(wrong), "a failing export leaves no target");
        True(!Directory.EnumerateFiles(outDir, ".leaf-export-*").Any(), "no temporary export file is left behind");

        // unsaved changes: test_notes refuses
        ink.ExchangeCloseCommand.Execute(null);
        Pump(() => !ink.ExchangeOpen, 5);
        ink.AddPageCommand.Execute(null);
        Pump(() => ink.HasUnsaved, 5);
        Click46(window, view, InkExchangeNames.Open);
        string b1 = Path.Combine(outDir, "b.txt");
        Wait(ink.ExportFormatAsync("txt", b1));
        Eq("請先儲存筆記、結束錄音，再匯出已驗證的磁碟資料。無法匯出未儲存修改。", ink.ExchangeReport, "unsaved changes refused with test_notes' words");
        True(!File.Exists(b1), "nothing written while unsaved");
        Wait(ink.PortableAsync("inspect", package: pack));
        Eq("請先儲存筆記、結束錄音，再匯出已驗證的磁碟資料。無法匯出未儲存修改。", ink.ExchangeReport, "portable actions refused while unsaved");
        Eq(noteSha, Sha(note), "the note file is unchanged");
        Measurements["s46e_export_max_pause_s"] = Math.Round(_maxUiSlice, 3);
        True(_maxUiSlice < 1.5, $"export UI pause {_maxUiSlice:0.000} s < 1.5 s");
        ink.ExchangeCloseCommand.Execute(null);
        ink.UndoCommand.Execute(null);
        Pump(() => true);
        window.Close();

        // 批量匯出 from the notes centre
        var (w2, _, view2, notes, _) = OpenNotes46e("batch147", ShellText.Zh, root =>
        {
            SaveNote(root, "Batch A", "alpha");
            SaveNote(root, "Batch B", "beta");
            File.WriteAllText(Path.Combine(root, "loose.md"), "not a note", Utf8NoBom46e);
        }, 3);
        Click46(w2, view2, ExchangeNames.Open);
        Pump(() => notes.Exchange is not null, 5);
        var x = notes.Exchange!;
        Eq(2, x.Notes.Count, "only verified .tnote notes are listed for batch export");
        string parent = NewDir("batch147-out");
        Wait(x.BatchAsync(parent));
        Refused46e(x.BatchStatus, "批量匯出拒絕／失敗：", "尚未選取筆記。", "nothing ticked");
        foreach (var n in x.Notes) n.IsChecked = true;
        foreach (string format in new[] { "md", "tnote", "txt" })
        {
            x.BatchFormat = format;
            Wait(x.BatchAsync(parent));
            True(x.BatchStatus.StartsWith("批量匯出成功：", StringComparison.Ordinal), format + " batch: " + x.BatchStatus);
            string dest = x.LastBatch!;
            var manifest = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(dest, "batch_manifest.json")))!;
            Eq(2, (int)manifest["noteCount"]!, format + " manifest note count");
            Eq(format, (string)manifest["format"]!, format + " manifest format");
            var chosen = x.Notes.Select(n => n.Entry).ToList();
            for (int i = 0; i < chosen.Count; i++)
            {
                var doc = NoteArchive.Load(chosen[i].Path).Document;
                string made = Path.Combine(dest, $"{i + 1:000}_{doc.Id:N}.{format}");
                string expected = Path.Combine(NewDir("batch147-ref"), "e." + format);
                switch (format)
                {
                    case "tnote": File.Copy(chosen[i].Path, expected); break;
                    case "md": SingleMarkdownExport.Save(chosen[i].Path, expected); break;
                    default: PlainTextNoteExport.Save(doc, expected); break;
                }
                Eq(Sha(expected), Sha(made), format + " batch file " + (i + 1) + " as test_notes");
            }
        }
        // a note changed after the scan: refused, the folder is marked INCOMPLETE
        SaveNote(Path.GetDirectoryName(x.Notes[1].Path)!, Path.GetFileNameWithoutExtension(x.Notes[1].Path), "changed");
        Wait(x.BatchAsync(parent));
        Refused46e(x.BatchStatus, "批量匯出拒絕／失敗：", "來源筆記在掃描後已變更。", "note changed after the scan");
        True(Directory.EnumerateDirectories(parent, "test_notes_batch_*").Any(d => File.Exists(Path.Combine(d, "INCOMPLETE.txt"))),
            "the interrupted folder says INCOMPLETE.txt");
        w2.Close();
    }

    // ------------------------------------------------------------------ T148 可攜備份 and 文字核對
    private static void T148PortableReview()
    {
        var (window, _, _, view, ink) = OpenInk46("ink148", ShellText.Zh, 1280, root => { InkNote46(root, "Ink 148"); return "Ink 148"; });
        var env = _env46!;
        string note = ink.Entry.Path;
        var doc = NoteArchive.Load(note).Document;
        string audio = env.AudioDirectory(doc.Id);
        Guid recording = Recording46e(doc.Id, audio);
        var audioBefore = Hashes46e(audio);
        string work = NewDir("p148");
        _maxUiSlice = 0;
        Click46(window, view, InkExchangeNames.Open);
        Pump(() => ink.ExchangeOpen, 5);

        // D224 A: the recording is packed (read from test_notes' folder, which is not changed)
        string p1 = Path.Combine(work, "one.tnpack");
        Wait(ink.ExportFormatAsync("tnpack", p1));
        var info = PortableNotebookPackage.Inspect(p1);
        Eq(1, info.Manifest.Recordings.Count, "the note's recording is packed");
        Eq(recording, info.Manifest.Recordings[0].RecordingId, "the packed recording");
        True(ink.ExchangeReport.Contains(" · 1 錄音。", StringComparison.Ordinal), "report counts the recording: " + ink.ExchangeReport);
        var audioAfter = Hashes46e(audio);
        Eq(audioBefore.Count, audioAfter.Count, "test_notes' recording folder: no file added");
        foreach (var (k, v) in audioBefore) Eq(v, audioAfter[k], "test_notes' recording unchanged: " + k);

        Wait(ink.PortableAsync("inspect", package: p1));
        True(ink.ExchangeReport.StartsWith("已驗證：", StringComparison.Ordinal) && ink.ExchangeReport.Contains(info.PackageSha256, StringComparison.Ordinal)
             && ink.ExchangeReport.Contains(doc.Id.ToString(), StringComparison.Ordinal), "inspect report: " + ink.ExchangeReport);

        // restore: asks first; 否 writes nothing
        string rest = NewDir("p148-restore");
        Wait(ink.PortableAsync("restore", p1, rest));
        True(ink.AskingRestore && Named<Border>(view, InkExchangeNames.RestoreAsk).IsEffectivelyVisible, "restore asks first");
        Eq("只建立隔離還原副本，不覆寫目前筆記，也不自動匯入錄音到應用程式。繼續？", ink.RestoreQuestion, "test_notes' question");
        Click46(window, view, InkExchangeNames.RestoreNo);
        Pump(() => !ink.AskingRestore, 5);
        Eq(0, Directory.EnumerateFileSystemEntries(rest).Count(), "否: nothing restored");
        Wait(ink.PortableAsync("restore", p1, rest));
        Click46(window, view, InkExchangeNames.RestoreYes);
        Pump(() => !ink.ExchangeBusy && ink.ExchangeReport.StartsWith("已驗證還原至：", StringComparison.Ordinal), 20);
        string restored = Path.Combine(rest, "test_notes_" + doc.Id.ToString("N") + "_" + info.PackageSha256[..12]);
        Eq(Sha(note), Sha(Path.Combine(restored, "document.tnote")), "restored note");
        Eq(Sha(Path.Combine(audio, recording.ToString("N") + ".wav")), Sha(Path.Combine(restored, "audio", recording.ToString("N") + ".wav")), "restored recording");
        Wait(ink.PortableAsync("restore", p1, rest));
        Wait(ink.AnswerRestoreAsync(true));
        Refused46e(ink.ExchangeReport, "操作拒絕／失敗：", "還原版本已存在。", "restoring the same version again");

        // publish: content-addressed, never rewritten
        string storeA = NewDir("p148-storeA"), storeB = NewDir("p148-storeB");
        Wait(ink.PortableAsync("publish", p1, storeA));
        string published = Path.Combine(storeA, doc.Id.ToString("N"), info.PackageSha256 + ".tnpack");
        True(File.Exists(published) && ink.ExchangeReport.StartsWith("不可覆寫快照已保存：", StringComparison.Ordinal), "published: " + ink.ExchangeReport);
        var written = File.GetLastWriteTimeUtc(published);
        Thread.Sleep(30);
        Wait(ink.PortableAsync("publish", p1, storeA));
        Eq(written, File.GetLastWriteTimeUtc(published), "publishing the same version again does not rewrite it");
        Wait(ink.PortableAsync("list", folder: storeA));
        True(ink.ExchangeReport.StartsWith("已驗證版本數：1", StringComparison.Ordinal), "list: " + ink.ExchangeReport);
        Wait(ink.PortableAsync("list", folder: storeB));
        Eq("沒有找到本文件快照。", ink.ExchangeReport, "an empty folder");

        // two-folder exchange: preview, a list that changed is refused, 否 only previews, 是 exchanges
        Thread.Sleep(20);
        string p2 = Path.Combine(work, "two.tnpack");
        Wait(ink.ExportFormatAsync("tnpack", p2));
        Wait(ink.PortableAsync("publish", p2, storeB));
        Wait(ink.PortableAsync("swap", folder: storeA, second: storeB));
        True(ink.AskingSwap && Named<Border>(view, InkExchangeNames.SwapAsk).IsEffectivelyVisible, "swap previews first");
        True(ink.SwapQuestion.Contains("第一個資料夾缺少：1 版本", StringComparison.Ordinal) && ink.SwapQuestion.Contains("第二個資料夾缺少：1 版本", StringComparison.Ordinal),
            "preview counts: " + ink.SwapQuestion);
        Thread.Sleep(20);
        string p3 = Path.Combine(work, "three.tnpack");
        _ = PortableNotebookPackage.Export(note, p3, audio);
        _ = PortableNotebookPackage.PublishImmutableSnapshot(p3, storeB);
        Click46(window, view, InkExchangeNames.SwapYes);
        Pump(() => !ink.ExchangeBusy && !ink.AskingSwap && ink.ExchangeReport.Length > 0 && ink.ExchangeReport != "處理中…", 20);
        Refused46e(ink.ExchangeReport, "操作拒絕／失敗：", "快照清單在預覽後已變更", "a list that changed after the preview");
        Wait(ink.PortableAsync("swap", folder: storeA, second: storeB));
        Click46(window, view, InkExchangeNames.SwapNo);
        Pump(() => !ink.AskingSwap, 5);
        True(ink.ExchangeReport.StartsWith("僅預覽，未寫入：", StringComparison.Ordinal), "否 only previews: " + ink.ExchangeReport);
        Eq(1, Directory.GetFiles(Path.Combine(storeA, doc.Id.ToString("N")), "*.tnpack").Length, "否: nothing copied");
        Wait(ink.PortableAsync("swap", folder: storeA, second: storeB));
        Wait(ink.AnswerSwapAsync(true));
        True(ink.ExchangeReport.StartsWith("交換完成：第一資料夾新增 2 個版本，第二資料夾新增 1 個版本。", StringComparison.Ordinal), "exchange: " + ink.ExchangeReport);
        Eq(string.Join(",", Directory.GetFiles(Path.Combine(storeA, doc.Id.ToString("N"))).Select(Path.GetFileName).Order()),
            string.Join(",", Directory.GetFiles(Path.Combine(storeB, doc.Id.ToString("N"))).Select(Path.GetFileName).Order()), "both folders hold every version");
        Measurements["s46e_portable_max_pause_s"] = Math.Round(_maxUiSlice, 3);
        True(_maxUiSlice < 1.5, $"portable UI pause {_maxUiSlice:0.000} s < 1.5 s");
        ink.ExchangeCloseCommand.Execute(null);
        Pump(() => !ink.ExchangeOpen, 5);

        // 文字核對 (D225 A): test_notes' file is the starting point and is never written
        string legacy = env.LegacyReviewPath(doc.Id);
        var picture = doc.Pages[0].Layers.SelectMany(l => l.Elements).OfType<ImageElement>().Single();
        var start = NoteEnrichmentStore.Load(legacy, doc);
        var old = NoteEnrichmentStore.AddText(start, doc, doc.Pages[0].Id, picture.AssetId, "image", "legacy words");
        NoteEnrichmentStore.VerifyText(start, doc, old.Id);
        NoteEnrichmentStore.Save(legacy, doc, start);
        string legacySha = Sha(legacy);
        ink.NextCommand.Execute(null);
        Pump(() => ink.PageIndex == 1, 5);
        Click46(window, view, InkExchangeNames.Review);
        Pump(() => ink.ReviewOpen && Named<Border>(view, InkExchangeNames.ReviewPanel).IsEffectivelyVisible, 5);
        Eq(1, ink.ReviewChoices.Count, "one source: the picture");
        Eq("圖片 · 1 · " + picture.AssetId[..8], ink.ReviewChoices[0], "test_notes' source label");
        True(ink.ReviewStatus.Contains("已讀入 test_notes 的核對資料", StringComparison.Ordinal), "says test_notes' data was read: " + ink.ReviewStatus);
        ink.ReviewInput = "candidate words";
        ink.ReviewChecked = false;
        Click46(window, view, InkExchangeNames.ReviewSave);
        Eq("候選文字已儲存，但尚未核對，不可搜尋。", ink.ReviewStatus, "candidate saved");
        ink.ReviewQuery = "candidate";
        Click46(window, view, InkExchangeNames.ReviewSearch);
        Eq(0, ink.ReviewHits.Count, "an unchecked candidate is not searched");
        ink.ReviewInput = "checked words";
        ink.ReviewChecked = true;
        Click46(window, view, InkExchangeNames.ReviewSave);
        Eq("人工核對文字已保存並可搜尋。", ink.ReviewStatus, "checked text saved");
        ink.ReviewQuery = "checked";
        Click46(window, view, InkExchangeNames.ReviewSearch);
        Eq(1, ink.ReviewHits.Count, "checked text is searched");
        ink.ReviewQuery = "legacy";
        Click46(window, view, InkExchangeNames.ReviewSearch);
        Eq(1, ink.ReviewHits.Count, "test_notes' checked text came along");
        Eq(legacySha, Sha(legacy), "test_notes' 文字核對 file was not written");
        string own = env.ExchangePaths.ReviewPath(doc.Id);
        True(File.Exists(own), "Leaf's own 文字核對 file");
        Eq(3, NoteEnrichmentStore.Load(own, doc).TextReviews.Count, "Leaf's file holds the three entries");
        ink.ReviewHit = 0;
        Click46(window, view, InkExchangeNames.ReviewGo);
        Pump(() => !ink.ReviewOpen && ink.PageIndex == 0, 5);

        // the vault carries the checked text, not the candidate
        string vaultDir = NewDir("p148-vault");
        Click46(window, view, InkExchangeNames.Open);
        Wait(ink.ExportFormatAsync("vault", vaultDir));
        string page1 = Directory.GetFiles(Path.Combine(vaultDir, "test_notes_Vault_" + doc.Id.ToString("N"), "Pages"), "P001_*.md").Single();
        string text = File.ReadAllText(page1);
        True(text.Contains("## 人工核對的來源文字", StringComparison.Ordinal) && text.Contains("checked words", StringComparison.Ordinal)
             && text.Contains("legacy words", StringComparison.Ordinal) && !text.Contains("candidate words", StringComparison.Ordinal), "vault page 1 carries checked text only");
        ink.ExchangeCloseCommand.Execute(null);
        window.Close();

        // a note without a PDF page or picture: 文字核對 says so
        var (w2, _, _, view2, ink2) = OpenInk46("ink148-none", ShellText.Zh);
        Click46(w2, view2, InkExchangeNames.Review);
        True(!ink2.ReviewOpen && ink2.Message.Contains("此筆記沒有可核對的 PDF 底圖或圖片來源。", StringComparison.Ordinal), "no source: " + ink2.Message);
        w2.Close();
    }
}
