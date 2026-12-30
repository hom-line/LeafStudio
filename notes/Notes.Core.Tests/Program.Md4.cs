// LN4 tests: 版本歷史、筆記健檢、ZIP 備份 (spec _handoff/LN4_HISTORY_DOCTOR_BACKUP_SPEC_zh_TW.md, H1-H13 all A).
// Every file is made here, in the test's own temp folder.
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Exchange;
using DuplexScanPDF.Notes.History;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Knowledge;
using DuplexScanPDF.Notes.Markdown;

namespace DuplexScanPDF.Notes.Tests;

internal static partial class Program
{
    private static void RunHistory()
    {
        Run("history-save", HistorySave);
        Run("history-restore", HistoryRestore);
        Run("history-leafnote", HistoryLeafnote);
        Run("line-diff", LineDiffTest);
        Run("doctor-scan", DoctorScan);
        Run("notes-zip", NotesZipTest);
    }

    private static NoteIndexEntry MdAt(string root, string path) =>
        NotesIndexer.Refresh([root], null).Entries.Single(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));

    private static Dictionary<string, string> TreeHashes(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f), f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))), StringComparer.OrdinalIgnoreCase);

    /// <summary>H1, H2 A: every write that changed the note keeps the text before it, beside the restore points; the same
    /// text is not kept twice; past 50 nothing is deleted, only listed, and moving goes to history\_to_delete.</summary>
    private static void HistorySave()
    {
        string data = NewDir("history-data");
        string root = NewDir("history-notes");
        var store = new RestorePointStore(Path.Combine(data, "restore"));
        var history = NoteHistory.ForRestoreStore(store);
        Eq(Path.Combine(data, "history"), history.Root, "history sits beside restore");
        string path = WriteMd(root, "甲.md", "第一版\n");
        var r = MdNoteFiles.SaveText(store, MdAt(root, path), "第二版\n");
        True(r.Completed && r.Written == 1, "saved");
        var list = history.ListLeaf(path);
        Eq(1, list.Count, "one version");
        Eq("第一版\n", Encoding.UTF8.GetString(NoteHistory.Read(list[0])!), "the text before the save");
        True(!history.Root.StartsWith(root, StringComparison.OrdinalIgnoreCase), "history is not under the notes folder");
        True(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).All(f => Path.GetFileName(f).StartsWith("甲.md", StringComparison.Ordinal)), "nothing new in the notes folder: "
            + string.Join(",", Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(Path.GetFileName)));
        // unchanged text: no write, no version
        MdNoteFiles.SaveText(store, MdAt(root, path), "第二版\n");
        Eq(1, history.ListLeaf(path).Count, "nothing new when nothing changed");
        // other writers (a task toggle) keep versions too
        MdNoteFiles.SaveText(store, MdAt(root, path), "- [ ] 事\n");
        MdNoteWriter.Apply(store, "t", [MdEdits.ToggleTaskJob(MdAt(root, path), 0)]);
        Eq(3, history.ListLeaf(path).Count, "save and toggle both kept");
        Eq("- [ ] 事\n", Encoding.UTF8.GetString(NoteHistory.Read(history.ListLeaf(path)[0])!), "newest first");
        // the same bytes twice in a row are kept once
        Eq<HistorySnapshot?>(null, history.Record(path, Encoding.UTF8.GetBytes("- [ ] 事\n"), DateTimeOffset.Now), "same as newest: not kept");
        // a broken version is not readable
        var newest = history.ListLeaf(path)[0];
        File.WriteAllText(newest.FilePath, "壞掉");
        Eq<byte[]?>(null, NoteHistory.Read(newest), "SHA-256 differs: unreadable");
        // past Keep: listed, never deleted
        for (int i = 0; i < NoteHistory.Keep + 2; i++) history.Record(path, Encoding.UTF8.GetBytes("v" + i), DateTimeOffset.Now.AddSeconds(i));
        int count = history.ListLeaf(path).Count;
        True(count > NoteHistory.Keep, "more than Keep kept: " + count);
        Eq(count - NoteHistory.Keep, history.Excess(path).Count, "the extra ones listed");
        int filesBefore = Directory.GetFiles(history.FolderOf(path), "*.md").Length;
        Eq(count, filesBefore, "no file deleted");
        var (moved, folder) = history.MoveExcessToDeleted(path, DateTime.Now);
        Eq(count - NoteHistory.Keep, moved, "moved the extra ones");
        True(folder is not null && folder.StartsWith(Path.Combine(history.Root, "_to_delete"), StringComparison.OrdinalIgnoreCase), "into history\\_to_delete");
        Eq(moved, Directory.GetFiles(folder!).Length, "the files are there");
        Eq(NoteHistory.Keep, history.ListLeaf(path).Count, "Keep left");
        True(history.TotalBytes() > 0, "size shown");
        // a rename takes the versions along
        string renamed = Path.Combine(root, "乙.md");
        history.Move(path, renamed);
        Eq(0, history.ListLeaf(path).Count, "old name empty");
        Eq(NoteHistory.Keep, history.ListLeaf(renamed).Count, "new name has them");
    }

    /// <summary>H5 A: a restore is a whole-text write through MdNoteWriter (restore point, SHA-256, in use); the text
    /// before the restore is kept as a version, so the restore can be undone.</summary>
    private static void HistoryRestore()
    {
        string data = NewDir("history-restore-data");
        string root = NewDir("history-restore-notes");
        var store = new RestorePointStore(Path.Combine(data, "restore"));
        var history = NoteHistory.ForRestoreStore(store);
        string path = WriteMd(root, "甲.md", "舊\r\n第二行\r\n", bom: true);
        MdNoteFiles.SaveText(store, MdAt(root, path), "新\r\n第二行\r\n");
        var old = history.ListLeaf(path).Single();
        MdParser.TryDecode(NoteHistory.Read(old)!, out string oldText, out _);
        var r = MdNoteWriter.Apply(store, "history: restore", [MdEdits.WholeTextJob(MdAt(root, path), oldText)]);
        True(r.Completed && r.Written == 1 && r.Point is not null, "restored with a restore point");
        byte[] now = File.ReadAllBytes(path);
        True(now[0] == 0xEF && now[1] == 0xBB && now[2] == 0xBF, "BOM kept");
        Eq("舊\r\n第二行\r\n", Encoding.UTF8.GetString(now, 3, now.Length - 3), "the old text, CRLF kept");
        var list = history.ListLeaf(path);
        Eq(2, list.Count, "the text before the restore kept");
        MdParser.TryDecode(NoteHistory.Read(list[0])!, out string before, out _);
        Eq("新\r\n第二行\r\n", before, "so the restore can be undone");
        // changed elsewhere since the scan: not written
        var stale = MdAt(root, path);
        File.WriteAllText(path, "外面改的\n");
        var r2 = MdNoteWriter.Apply(store, "history: restore", [MdEdits.WholeTextJob(stale, oldText)]);
        True(r2.Written == 0 && r2.Items.Single().Status == "SKIPPED_CONFLICT", "changed elsewhere: skipped");
        Eq("外面改的\n", File.ReadAllText(path), "left as it was");
        // open in another program: not written
        var fresh = MdAt(root, path);
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var r3 = MdNoteWriter.Apply(store, "history: restore", [MdEdits.WholeTextJob(fresh, oldText)]);
            True(r3.Written == 0, "in use: not written");
        }
        Eq("外面改的\n", File.ReadAllText(path), "still as it was");
    }

    /// <summary>H6 A: Leafnote's .leafnote\history\ is listed and read, never changed.</summary>
    private static void HistoryLeafnote()
    {
        string root = NewDir("history-leafnote");
        string path = WriteMd(Path.Combine(root, "子"), "Note.md", "現在\n");
        string folder = NoteHistory.LeafnoteFolderOf(path, root);
        string rel = "子/note.md";
        string hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(rel))).ToLowerInvariant()[..16];
        Eq(Path.Combine(root, ".leafnote", "history", hash), folder, "Leafnote's folder: SHA-1 of the lower-case path with /");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "1735430400000.snap"), "以前\n");
        File.WriteAllText(Path.Combine(folder, "1735430500000.snap"), "後來\n");
        var before = TreeHashes(root);
        var history = new NoteHistory(NewDir("history-leafnote-data"));
        var list = history.List(path, root);
        Eq(2, list.Count, "both listed");
        True(list.All(s => s.IsLeafnote), "marked Leafnote");
        Eq(DateTimeOffset.FromUnixTimeMilliseconds(1735430500000).ToLocalTime(), list[0].Time, "time from the name, newest first");
        Eq("後來\n", Encoding.UTF8.GetString(NoteHistory.Read(list[0])!), "readable");
        Eq(0, history.Excess(path).Count, "Leafnote's never count as extra");
        var after = TreeHashes(root);
        True(before.Count == after.Count && before.All(kv => after.TryGetValue(kv.Key, out var v) && v == kv.Value), "the notes folder is unchanged");
    }

    private static void LineDiffTest()
    {
        var empty = LineDiff.Compare("", "");
        True(empty.Same && empty.Lines.Count == 0, "two empty texts");
        var add = LineDiff.Compare("", "a\nb\n");
        Eq(2, add.Added, "all added");
        var del = LineDiff.Compare("a\nb\n", "");
        Eq(2, del.Removed, "all removed");
        var one = LineDiff.Compare("a\nb\nc\n", "a\nB\nc\n");
        Eq(1, one.Added, "one added");
        Eq(1, one.Removed, "one removed");
        Eq("a|-b|+B|c", string.Join("|", one.Lines.Select(l => (l.Kind == DiffKind.Added ? "+" : l.Kind == DiffKind.Removed ? "-" : "") + l.Text)), "order");
        var removed = one.Lines.Single(l => l.Kind == DiffKind.Removed);
        Eq(2, removed.OldLine, "old line number");
        Eq(0, removed.NewLine, "not on the new side");
        True(LineDiff.Compare("a\r\nb\r\n", "a\nb\n").Same, "CRLF and LF are the same lines");
        True(LineDiff.Compare("a\nb", "a\nb\n").Same, "a last line break does not count");
        var mix = LineDiff.Compare("x\na\nb\nc\ny\n", "a\nz\nb\nc\n");
        Eq("-x|a|+z|b|c|-y", string.Join("|", mix.Lines.Select(l => (l.Kind == DiffKind.Added ? "+" : l.Kind == DiffKind.Removed ? "-" : "") + l.Text)), "shortest edit");
        // a long text with one change: folded, 3 lines each side
        var a = Enumerable.Range(1, 5000).Select(i => "line " + i).ToArray();
        var b = (string[])a.Clone();
        b[2500] = "changed";
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var big = LineDiff.Compare(a, b);
        True(sw.ElapsedMilliseconds < 2000, "fast: " + sw.ElapsedMilliseconds + " ms");
        var chunks = LineDiff.Fold(big.Lines);
        Eq(3, chunks.Count, "folded, shown, folded");
        True(chunks[0].Folded && !chunks[1].Folded && chunks[2].Folded, "the middle is shown");
        Eq(3 + 2 + 3, chunks[1].Lines.Count, "3 lines each side");
        Eq(5000 + 1, chunks.Sum(c => c.Lines.Count), "every line in some chunk");
        // all different and long: stops and shows all removed / all added
        var c1 = Enumerable.Range(0, 3000).Select(i => "a" + i).ToArray();
        var c2 = Enumerable.Range(0, 3000).Select(i => "b" + i).ToArray();
        var all = LineDiff.Compare(c1, c2);
        True(all.TooDifferent && all.Added == 3000 && all.Removed == 3000, "too different: whole texts");
    }

    /// <summary>H8～H10 A: the four checks and the score; PDFs outside Attachments\ are not attachments; _to_delete is
    /// skipped; the scan changes nothing. H9 A: the fixes.</summary>
    private static void DoctorScan()
    {
        string root = NewDir("doctor");
        WriteMd(root, "甲.md", "---\ntitle: 甲\n---\n" + string.Concat(Enumerable.Repeat("這是一篇夠長的筆記。", 3)) + "\n![[用了.png]]\n![說明](Attachments/也用了.jpg)\n[[乙]] [[沒有這篇]]\n[[報告.pdf]]\n");
        string b = WriteMd(root, "乙.md", "短\n");
        WriteMd(Path.Combine(root, "_to_delete"), "丟掉.md", "[[也沒有]]\n");
        string att = Path.Combine(root, "Attachments");
        Directory.CreateDirectory(Path.Combine(att, "子"));
        File.WriteAllBytes(Path.Combine(att, "用了.png"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(att, "也用了.jpg"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(att, "子", "沒用.png"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(att, "白板用.webp"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(att, "readme.txt"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(root, "報告.pdf"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(root, "沒用但不是附件.pdf"), [1, 2, 3]);
        File.WriteAllText(Path.Combine(root, "板.canvas"), "{\"nodes\":[{\"id\":\"1\",\"type\":\"file\",\"file\":\"Attachments/白板用.webp\"}],\"edges\":[]}");
        var before = TreeHashes(root);
        var entries = NotesIndexer.Refresh([root], null).Entries;
        var report = NoteDoctor.Scan(entries, [root]);
        Eq("沒用.png", string.Join(",", report.UnusedAttachments.Select(a => Path.GetFileName(a.Path))), "only the unused picture in Attachments");
        Eq("沒有這篇", string.Join(",", report.BrokenLinks.Select(l => l.Target)), "one broken link, not in _to_delete, not the PDF");
        Eq(6, report.BrokenLinks.Single().Line, "the line of the link");
        Eq("乙", string.Join(",", report.ShortNotes.Select(e => e.Title)), "short note");
        Eq("乙", string.Join(",", report.NoFrontmatter.Select(e => e.Title)), "no YAML");
        Eq(100 - 4 - 3 - 2 - 1, report.Score, "Leafnote's score");
        Eq(20, NoteDoctor.ScoreOf(30, 0, 0, 0), "never below 20");
        Eq(100 - 15, NoteDoctor.ScoreOf(0, 0, 0, 40), "no YAML at most 15");
        var after = TreeHashes(root);
        True(before.Count == after.Count && before.All(kv => after[kv.Key] == kv.Value), "the scan changed nothing");
        // fix: move the attachment
        var (moved, problem) = NoteDoctor.MoveAttachmentToDeleted(report.UnusedAttachments[0], new DateTime(2026, 12, 29, 10, 0, 0));
        True(problem is null && moved == Path.Combine(root, "_to_delete", "20261229-100000", "Attachments", "子", "沒用.png"), "moved under _to_delete: " + moved);
        True(!File.Exists(Path.Combine(att, "子", "沒用.png")), "not in Attachments any more");
        var outside = new DoctorAttachment(Path.Combine(root, "Attachments"), Path.Combine(root, "報告.pdf"), 3);
        True(NoteDoctor.MoveAttachmentToDeleted(outside, DateTime.Now).Problem is not null, "outside its folder: refused");
        // fix: add created:
        var store = new RestorePointStore(NewDir("doctor-restore"));
        var r = MdNoteWriter.Apply(store, "doctor", [NoteDoctor.AddCreatedJob(MdAt(root, b), new DateOnly(2026, 12, 1))]);
        True(r.Written == 1 && r.Point is not null, "written with a restore point");
        Eq("---\ncreated: 2026-12-01\n---\n短\n", File.ReadAllText(b), "a YAML block at the top only");
        var r2 = MdNoteWriter.Apply(store, "doctor", [NoteDoctor.AddCreatedJob(MdAt(root, b), new DateOnly(2026, 12, 1))]);
        True(r2.Written == 0, "has YAML now: nothing to do");
    }

    /// <summary>H11, H12 A: skipped folders, never replacing, checked after writing, refused inside the folder, nothing
    /// left after a cancel.</summary>
    private static void NotesZipTest()
    {
        string root = NewDir("zip-notes");
        WriteMd(root, "甲.md", "甲\n");
        WriteMd(Path.Combine(root, "子"), "乙.md", "乙\n");
        Directory.CreateDirectory(Path.Combine(root, ".leafnote"));
        File.WriteAllText(Path.Combine(root, ".leafnote", "x.json"), "");
        File.WriteAllText(Path.Combine(root, ".leafnote", "flashcards.json"), "{}");
        foreach (string skip in new[] { ".git", "_to_delete", ".trash", "node_modules", Path.Combine("子", "node_modules") })
        {
            Directory.CreateDirectory(Path.Combine(root, skip));
            File.WriteAllText(Path.Combine(root, skip, "skip.txt"), "x");
        }
        string outDir = NewDir("zip-out");
        string zip = Path.Combine(outDir, NotesZip.DefaultName(root, new DateTime(2026, 12, 29)));
        True(Path.GetFileName(zip).EndsWith("-Backup-2026-12-29.zip", StringComparison.Ordinal), "Leafnote's name");
        var r = NotesZip.Write(root, zip);
        True(r.Ok && File.Exists(zip), "written: " + r.Code + r.Error);
        using (var z = ZipFile.OpenRead(zip))
        {
            var names = z.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal).ToList();
            Eq(".leafnote/flashcards.json|.leafnote/x.json|子/乙.md|甲.md", string.Join("|", names), "skipped folders left out, .leafnote in");
            using var s = z.GetEntry("子/乙.md")!.Open();
            using var reader = new StreamReader(s);
            Eq("乙\n", reader.ReadToEnd(), "content");
        }
        Eq(4, r.Files, "file count");
        byte[] first = File.ReadAllBytes(zip);
        var again = NotesZip.Write(root, zip);
        Eq("EXISTS", again.Code, "never replaces");
        True(File.ReadAllBytes(zip).AsSpan().SequenceEqual(first), "the first ZIP is untouched");
        Eq("INSIDE_FOLDER", NotesZip.Write(root, Path.Combine(root, "b.zip")).Code, "inside the folder: refused");
        True(!File.Exists(Path.Combine(root, "b.zip")), "nothing written inside");
        Eq("NO_FOLDER", NotesZip.Write(Path.Combine(root, "沒有"), Path.Combine(outDir, "c.zip")).Code, "no folder");
        // cancel half way: no file left
        using var cts = new CancellationTokenSource();
        NotesZip.AfterFile = i => { if (i == 1) cts.Cancel(); };
        try
        {
            var c = NotesZip.Write(root, Path.Combine(outDir, "d.zip"), null, cts.Token);
            Eq("CANCELLED", c.Code, "cancelled");
        }
        finally { NotesZip.AfterFile = null; }
        Eq(1, Directory.GetFiles(outDir).Length, "only the first ZIP; no partial file");
        // a file open elsewhere is skipped and listed
        string locked = Path.Combine(root, "鎖住.md");
        File.WriteAllText(locked, "x");
        using (new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var l = NotesZip.Write(root, Path.Combine(outDir, "e.zip"));
            True(l.Ok && l.Skipped.SequenceEqual(["鎖住.md"]), "skipped and listed: " + l.Code + string.Join(",", l.Skipped));
        }
    }
}
