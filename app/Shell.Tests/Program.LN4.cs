using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DuplexScanPDF.Notes.History;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Notes.UI.Views;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>LN4 (spec _handoff/LN4_HISTORY_DOCTOR_BACKUP_SPEC_zh_TW.md, H1-H13 all A, the user 2026-12-29): 版本歷史,
/// 筆記健檢 and 備份成 ZIP. Only the tests' own temp folders are written.</summary>
internal static partial class Program
{
    private static void Ln4Click(Ln1World w, string name)
    {
        var b = Ln3Shown<Button>(w, name);
        Pump(() => b.IsEffectivelyEnabled, 5);
        True(b.IsEffectivelyEnabled, name + " is enabled");
        // a button bound to a command: what a click runs (RaiseEvent(ClickEvent) alone does not run the command)
        if (b.Command is { } c) { True(c.CanExecute(b.CommandParameter), name + " can run"); c.Execute(b.CommandParameter); }
        else b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(() => true);
    }

    /// <summary>Edit the open Markdown note to <paramref name="text"/> and save; returns the page opened again.</summary>
    private static NoteDetailViewModel Ln4Save(Ln1World w, NoteDetailViewModel d, string text)
    {
        Ln2Edit(w, d);
        d.MdEditText = text;
        d.SaveCommand.Execute(null);
        Ln2Pump(() => w.Notes.Detail is { IsEditing: false, Loading: false, IsMdReading: true } n && !ReferenceEquals(n, d), 20, () => Ln2State(w));
        return w.Notes.Detail!;
    }

    private static HistoryViewModel Ln4OpenHistory(Ln1World w, NoteDetailViewModel d, int rows)
    {
        Ln4Click(w, ToolsNames.HistoryOpen);
        Ln2Pump(() => d.History is { IsLoading: false } h && h.Rows.Count == rows, 20, () =>
            $"history open {d.IsHistoryOpen} vm {d.History is not null} loading {d.History?.IsLoading} rows {d.History?.Rows.Count} status {d.History?.StatusText} files " +
            (Directory.Exists(w.Notes.HistoryDirectoryForTests) ? string.Join(",", Directory.EnumerateFiles(w.Notes.HistoryDirectoryForTests, "*", SearchOption.AllDirectories).Select(Path.GetFileName)) : "none") +
            " restore " + string.Join(",", Directory.EnumerateDirectories(Path.GetDirectoryName(w.Notes.HistoryDirectoryForTests)!).Select(Path.GetFileName)));
        Ln3Shown<HistoryPanel>(w, ToolsNames.History);
        return d.History!;
    }

    private static string Ln4Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    /// <summary>T1235 (H1, H3～H5 A): two saves keep two versions in Leaf's own data (none in the notes folder); 版本歷史
    /// lists them newest first with what each save changed; a version against now shows − and + lines with unchanged
    /// ones folded (3 each side); 還原 writes the whole version back (a restore point) and keeps the text before it as a
    /// version; 復原 puts it back.</summary>
    private static void T1235HistoryPanel()
    {
        string lines = string.Join("\n", Enumerable.Range(1, 20).Select(i => "第 " + i + " 行")) + "\n";
        var w = OpenLn1("t1235", root => Ln1Md(root, "甲.md", lines), 1);
        try
        {
            string path = Path.Combine(w.Root, "甲.md");
            var d = Ln2OpenMd(w, "甲");
            d = Ln4Save(w, d, lines.Replace("第 10 行", "第十行", StringComparison.Ordinal));
            d = Ln4Save(w, d, lines.Replace("第 10 行", "第十行", StringComparison.Ordinal) + "最後一行\n");
            var h = Ln4OpenHistory(w, d, 2);
            True(!h.HistoryRoot.StartsWith(w.Root, StringComparison.OrdinalIgnoreCase), "history is in Leaf's own data: " + h.HistoryRoot);
            True(Directory.EnumerateFiles(w.Root, "*", SearchOption.AllDirectories).All(f => Path.GetFileName(f).StartsWith("甲.md", StringComparison.Ordinal)),
                "nothing new in the notes folder");
            True(h.Rows[0].Added == 1 && h.Rows[0].Removed == 0, "newest first: the last save added a line: " + h.Rows[0].ChangeText);
            Eq("之後 +1 −0 行", h.Rows[0].ChangeText, "the change shown");
            True(h.Rows[1].Added == 1 && h.Rows[1].Removed == 1, "the first save changed a line");
            var list = Ln3Shown<ListBox>(w, ToolsNames.HistoryList);
            Pump(() => list.GetVisualDescendants().OfType<WrapPanel>().Count(p => p.Name == ToolsNames.HistoryRow) == 2, 10);
            // the oldest version against now
            list.SelectedItem = h.Rows[1];
            Pump(() => h.Chunks.Count > 0, 10);
            var shown = h.Chunks.Where(c => !c.IsFoldable).SelectMany(c => c.Lines).ToList();
            True(shown.Any(l => l.IsRemoved && l.Sign == "−" && l.Line.Text == "第 10 行") && shown.Any(l => l.IsAdded && l.Sign == "+" && l.Line.Text == "第十行"), "− and + lines");
            True(shown.Any(l => l.IsAdded && l.Line.Text == "最後一行"), "the added last line");
            True(h.Chunks.Any(c => c.IsFoldable && !c.IsOpen), "unchanged lines folded");
            var fold = h.Chunks.First(c => c.IsFoldable);
            fold.ToggleCommand.Execute(null);
            True(fold.IsOpen, "a folded run opens");
            Ln3Shown<ItemsControl>(w, ToolsNames.HistoryDiff);
            // 還原
            Ln4Click(w, ToolsNames.HistoryRestore);
            Ln2Pump(() => w.Notes.Detail is { Loading: false, HasHistoryUndo: true, IsHistoryOpen: true } n && !ReferenceEquals(n, d), 20, () => Ln2State(w));
            Eq(lines, File.ReadAllText(path), "the oldest version is back");
            True(w.Notes.LastSave is { Completed: true, Written: 1, Point: not null }, "with a restore point");
            var d2 = w.Notes.Detail!;
            Pump(() => d2.History is { IsLoading: false } h2 && h2.Rows.Count == 3, 20);
            MdParserText(NoteHistory.Read(d2.History!.Rows[0].Snapshot), out string before);
            Eq(lines.Replace("第 10 行", "第十行", StringComparison.Ordinal) + "最後一行\n", before, "the text before the restore is a version");
            // 復原
            Ln4Click(w, ToolsNames.HistoryUndo);
            Ln2Pump(() => w.Notes.Detail is { Loading: false, HasHistoryUndo: false } n && !ReferenceEquals(n, d2) && File.ReadAllText(path).EndsWith("最後一行\n", StringComparison.Ordinal), 20, () => Ln2State(w));
            Eq(lines.Replace("第 10 行", "第十行", StringComparison.Ordinal) + "最後一行\n", File.ReadAllText(path), "undone");
            Ln4Click(w, ToolsNames.HistoryOpen);
            Pump(() => w.Notes.Detail!.IsHistoryOpen, 5);
            Ln4Click(w, ToolsNames.HistoryClose);
            Pump(() => !w.Notes.Detail!.IsHistoryOpen, 5);
        }
        finally { w.Window.Close(); }
    }

    private static void MdParserText(byte[]? bytes, out string text)
    {
        text = "";
        if (bytes is not null) DuplexScanPDF.Notes.Markdown.MdParser.TryDecode(bytes, out text, out _);
    }

    /// <summary>T1236 (H5 A): 還原 while the editor has typed text not saved asks 儲存／不儲存／取消 first; 取消 changes
    /// nothing; 不儲存 drops the typed text and puts the version back.</summary>
    private static void T1236HistoryUnsaved()
    {
        var w = OpenLn1("t1236", root => Ln1Md(root, "甲.md", "一\n"), 1);
        try
        {
            string path = Path.Combine(w.Root, "甲.md");
            var d = Ln2OpenMd(w, "甲");
            d = Ln4Save(w, d, "二\n");
            Ln2Edit(w, d);
            d.MdEditText = "打了沒存\n";
            Pump(() => d.HasUnsavedMd);
            var h = Ln4OpenHistory(w, d, 1);
            h.SelectCommand.Execute(h.Rows[0]);
            Pump(() => h.Chunks.Count > 0, 10);
            True(h.Chunks.SelectMany(c => c.Lines).Any(l => l.IsAdded && l.Line.Text == "打了沒存"), "compared with the typed text");
            Ln4Click(w, ToolsNames.HistoryRestore);
            Pump(() => d.IsLeaveAsking, 5);
            d.LeaveCancelCommand.Execute(null);
            Pump(() => !d.IsLeaveAsking);
            Eq("二\n", File.ReadAllText(path), "取消: nothing written");
            True(d.IsEditing && d.MdEditText == "打了沒存\n", "the typed text stays");
            Ln4Click(w, ToolsNames.HistoryRestore);
            Pump(() => d.IsLeaveAsking, 5);
            d.LeaveDiscardCommand.Execute(null);
            Ln2Pump(() => w.Notes.Detail is { Loading: false, HasHistoryUndo: true } n && !ReferenceEquals(n, d), 20, () => Ln2State(w));
            Eq("一\n", File.ReadAllText(path), "不儲存: the version is back");
            // a note changed elsewhere is not written over: notes-core history-restore checks it (here Leaf's own watcher may read it first)
            var d2 = w.Notes.Detail!;
            Pump(() => d2.History is { IsLoading: false } x && x.Rows.Count == 2, 20);
            MdParserText(NoteHistory.Read(d2.History!.Rows[0].Snapshot), out string kept);
            Eq("二\n", kept, "the text before the restore is a version");
        }
        finally { w.Window.Close(); }
    }

    /// <summary>T1237 (H8～H10, H13 A): 工具 → 筆記健檢 scans without writing: an unused picture in Attachments (not a PDF
    /// note elsewhere), a broken link with its line, a short note, a note without YAML, the score. 移到 _to_delete and
    /// 加上基本屬性 list first and act on 確定. The three are in 指令 too.</summary>
    private static void T1237Doctor()
    {
        var w = OpenLn1("t1237", root =>
        {
            Ln1Md(root, "甲.md", "---\ntitle: 甲\n---\n這是一篇夠長的筆記，有很多字。這是一篇夠長的筆記。\n![[用了.png]]\n看 [[沒有這篇]]\n");
            Ln1Md(root, "乙.md", "短\n");
            Directory.CreateDirectory(Path.Combine(root, "Attachments"));
            File.WriteAllBytes(Path.Combine(root, "Attachments", "用了.png"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(root, "Attachments", "沒用.png"), [1, 2, 3]);
        }, 2);
        try
        {
            var ids = w.View.DataContext is DuplexScanPDF.Shell.UI.ShellViewModel svm ? svm.Actions.All.Select(a => a.Id).ToHashSet() : [];
            True(ids.Contains("notes.doctor") && ids.Contains("notes.backup") && ids.Contains("notes.history"), "the three are in 指令");
            var menu = Ln3Shown<Button>(w, ToolsNames.Menu);
            True(menu.Flyout is MenuFlyout { Items.Count: 2 } f && f.Items.OfType<MenuItem>().Select(m => m.Name).SequenceEqual([ToolsNames.MenuDoctor, ToolsNames.MenuBackup]), "工具 has 筆記健檢 and 備份成 ZIP");
            var before = Directory.EnumerateFiles(w.Root, "*", SearchOption.AllDirectories).ToDictionary(f => f, Ln4Sha);
            ((MenuFlyout)menu.Flyout!).Items.OfType<MenuItem>().First().Command!.Execute(null);
            Pump(() => w.Notes is { IsDoctorOpen: true, Doctor: { HasReport: true, IsScanning: false } }, 20);
            var doc = w.Notes.Doctor!;
            Ln3Shown<DoctorView>(w, ToolsNames.Doctor);
            Eq("Attachments" + Path.DirectorySeparatorChar + "沒用.png", doc.Groups.Single(g => g.Kind == "attachment").Items.Single().Text, "unused attachment");
            var link = doc.Groups.Single(g => g.Kind == "link").Items.Single();
            True(link.Text == "[[沒有這篇]]" && link.Line == 5, "broken link and its line");
            Eq("乙", doc.Groups.Single(g => g.Kind == "short").Items.Single().Text, "short");
            Eq("乙", doc.Groups.Single(g => g.Kind == "yaml").Items.Single().Text, "no YAML");
            Eq(90, doc.Score, "score");
            var after = Directory.EnumerateFiles(w.Root, "*", SearchOption.AllDirectories).ToDictionary(f => f, Ln4Sha);
            True(before.Count == after.Count && before.All(kv => after[kv.Key] == kv.Value), "the scan wrote nothing");
            // 移到 _to_delete: first the list
            doc.Groups.Single(g => g.Kind == "attachment").Items.Single().IsChecked = true;
            Ln4Click(w, ToolsNames.DoctorMove);
            True(doc.IsAsking && doc.AskText.Contains("沒用.png", StringComparison.Ordinal), "the list first: " + doc.AskText);
            True(File.Exists(Path.Combine(w.Root, "Attachments", "沒用.png")), "nothing moved yet");
            Ln4Click(w, ToolsNames.DoctorAskOk);
            Pump(() => doc.LastWork.IsCompleted && doc.ScanTask.IsCompleted && !doc.IsScanning && doc.Groups.Single(g => g.Kind == "attachment").IsEmpty, 20);
            True(!File.Exists(Path.Combine(w.Root, "Attachments", "沒用.png")) &&
                 Directory.EnumerateFiles(Path.Combine(w.Root, "_to_delete"), "沒用.png", SearchOption.AllDirectories).Count() == 1, "moved under _to_delete");
            // 加上基本屬性
            doc.Groups.Single(g => g.Kind == "yaml").Items.Single().IsChecked = true;
            Ln4Click(w, ToolsNames.DoctorAddYaml);
            True(doc.IsAsking, "asks first");
            Ln4Click(w, ToolsNames.DoctorAskOk);
            Pump(() => doc.LastWork.IsCompleted && !doc.IsScanning && doc.Groups.Single(g => g.Kind == "yaml").IsEmpty, 20);
            string b = File.ReadAllText(Path.Combine(w.Root, "乙.md"));
            True(b.StartsWith("---\ncreated: ", StringComparison.Ordinal) && b.EndsWith("\n---\n短\n", StringComparison.Ordinal), "created added at the top: " + b);
            True(w.Notes.LastSave is { Completed: true, Written: 1, Point: not null }, "with a restore point");
            // a broken link opens the note at its line
            var link2 = doc.Groups.Single(g => g.Kind == "link").Items.Single();
            doc.OpenCommand.Execute(link2);
            Pump(() => w.Notes.Detail is { IsEditing: true, IsEditLoading: false, IsMdSource: true } dd && dd.Entry.Title == "甲", 20);
            var editor = Ln2Editor(w);
            Pump(() => editor.Editor.TextArea.Caret.Line == 6, 10);
            w.Notes.Detail!.CancelEditCommand.Execute(null);
            Pump(() => w.Notes.Detail is { IsEditing: false });
            w.Notes.CloseDetail();
            Pump(() => w.Notes.IsDoctorOpen, 10);
            Ln4Click(w, ToolsNames.DoctorBack);
            Pump(() => w.Notes.IsGridOpen && w.Notes.Doctor is null, 10);
        }
        finally { w.Window.Close(); }
    }

    /// <summary>T1238 (H11, H12 A): 備份成 ZIP — the folder of the open note first; the save dialog's place; skipped folders
    /// left out; every file's SHA-256 the same after unzipping; the same name again is not replaced; inside the folder is refused.</summary>
    private static void T1238Backup()
    {
        string other = NewDir("t1238-other");
        var w = OpenLn1("t1238", root =>
        {
            Ln1Md(root, "甲.md", "甲\n");
            Directory.CreateDirectory(Path.Combine(root, "子"));
            Ln1Md(Path.Combine(root, "子"), "乙.md", "乙\n");
            Directory.CreateDirectory(Path.Combine(root, ".git"));
            File.WriteAllText(Path.Combine(root, ".git", "HEAD"), "x");
            Directory.CreateDirectory(Path.Combine(root, "_to_delete"));
            File.WriteAllText(Path.Combine(root, "_to_delete", "丟.bin"), "x");          // a .md or .txt there is listed as a note (found, not LN4)
        }, 2);
        try
        {
            string outDir = NewDir("t1238-out");
            string? suggested = null;
            w.Main.PickZip = name => { suggested = name; return Task.FromResult<string?>(Path.Combine(outDir, name)); };
            Ln2OpenMd(w, "甲");
            w.Notes.OpenBackupCommand.Execute(null);
            Pump(() => w.Notes.IsBackupOpen, 5);
            var b = w.Notes.Backup!;
            Ln3Shown<BackupDialog>(w, ToolsNames.Backup);
            Eq(w.Root, b.Folder, "the open note's folder first");
            True(!Ln3Shown<Button>(w, ToolsNames.BackupStart).IsEffectivelyEnabled, "no place yet: cannot start");
            Ln4Click(w, ToolsNames.BackupPick);
            Pump(() => b.HasTarget, 5);
            True(suggested is not null && suggested.EndsWith("-Backup-" + DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + ".zip", StringComparison.Ordinal), "Leafnote's name: " + suggested);
            Ln4Click(w, ToolsNames.BackupStart);
            Pump(() => b.LastWork.IsCompleted && !b.IsRunning, 30);
            True(b.Succeeded && b.Result is { Ok: true, Files: 2 }, "backed up: " + b.StatusText);
            using (var zip = ZipFile.OpenRead(b.Target))
            {
                Eq("子/乙.md|甲.md", string.Join("|", zip.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal)), ".git and _to_delete left out");
                foreach (var e in zip.Entries)
                {
                    using var s = e.Open();
                    Eq(Ln4Sha(Path.Combine(w.Root, e.FullName.Replace('/', Path.DirectorySeparatorChar))), Convert.ToHexString(SHA256.HashData(s)), "same bytes: " + e.FullName);
                }
            }
            byte[] first = File.ReadAllBytes(b.Target);
            Ln4Click(w, ToolsNames.BackupStart);
            Pump(() => b.LastWork.IsCompleted && !b.IsRunning, 30);
            True(!b.Succeeded && b.Result?.Code == "EXISTS" && File.ReadAllBytes(b.Target).AsSpan().SequenceEqual(first), "not replaced");
            w.Main.PickZip = name => Task.FromResult<string?>(Path.Combine(w.Root, name));
            string before = b.Target;
            Ln4Click(w, ToolsNames.BackupPick);
            Pump(() => b.HasStatus, 5);
            True(b.Target == before && !Directory.EnumerateFiles(w.Root, "*.zip", SearchOption.AllDirectories).Any(), "inside the folder: refused");
            Ln4Click(w, ToolsNames.BackupCancel);
            Pump(() => !w.Notes.IsBackupOpen, 5);
        }
        finally { w.Window.Close(); }
    }

    /// <summary>T1239: 1,000 notes and one of 2 MB with 30 versions: 版本歷史 opens, a version's diff, 筆記健檢 and a ZIP —
    /// the longest UI slice of that work stays under 1.5 s.</summary>
    private static void T1239ToolsSpeed()
    {
        double old = _maxUiSlice;
        _maxUiSlice = 0;
        string big = string.Concat(Enumerable.Range(0, 20000).Select(i => "第 " + i + " 行" + new string('字', 30) + "\n"));          // about 2 MB
        var w = OpenLn1("t1239", root =>
        {
            for (int i = 0; i < 1000; i++) Ln1Md(root, $"n{i:000}.md", $"# 第 {i} 篇\n連到 [[n{(i + 1) % 1000:000}]] [[沒有{i % 50}]]\n" + new string('字', 100));
            Ln1Md(root, "大.md", big);
        }, 1001);
        try
        {
            var d = Ln2OpenMd(w, "大");
            True(new FileInfo(Path.Combine(w.Root, "大.md")).Length > 1_900_000, "about 2 MB");
            _maxUiSlice = 0;          // LN4's own work is measured from here (opening the note is LN2's, T882)
            var hist = new NoteHistory(w.Notes.HistoryDirectoryForTests);
            string path = Path.Combine(w.Root, "大.md");
            for (int v = 0; v < 30; v++)
                hist.Record(path, System.Text.Encoding.UTF8.GetBytes(big.Replace("第 " + (v * 600) + " 行", "改過 " + v, StringComparison.Ordinal)), DateTimeOffset.Now.AddMinutes(-v));
            var sw = Stopwatch.StartNew();
            var h = Ln4OpenHistory(w, d, 30);
            double open = sw.Elapsed.TotalSeconds;
            Measurements["t1239_slice_history_open_s"] = Math.Round(_maxUiSlice, 3);
            h.SelectCommand.Execute(h.Rows[^1]);
            Pump(() => h.Chunks.Count > 0, 20);
            Pump(() => true);
            Measurements["t1239_slice_diff_s"] = Math.Round(_maxUiSlice, 3);
            w.Notes.CloseDetail();
            Pump(() => w.Notes.IsGridOpen, 10);
            Measurements["t1239_slice_close_s"] = Math.Round(_maxUiSlice, 3);
            var doc = w.Notes.OpenDoctor();
            Pump(() => doc is { HasReport: true, IsScanning: false }, 60);
            Eq(1000, doc.Report!.BrokenLinks.Count, "1,000 broken links");
            var links = doc.Groups.Single(g => g.Kind == "link");
            True(links.Shown.Count == DoctorGroupViewModel.Page && links.HasMore, "100 shown at first");
            links.ShowMoreCommand.Execute(null);
            Pump(() => true);
            Eq(2 * DoctorGroupViewModel.Page, links.Shown.Count, "100 more");
            Pump(() => true);
            Measurements["t1239_slice_doctor_s"] = Math.Round(_maxUiSlice, 3);
            w.Notes.CloseDoctor();
            var b = w.Notes.OpenBackup();
            b.Target = Path.Combine(NewDir("t1239-out"), "b.zip");
            b.StartCommand.Execute(null);
            Pump(() => b.LastWork.IsCompleted && !b.IsRunning, 60);
            True(b.Succeeded, "backed up: " + b.StatusText);
            w.Notes.CloseBackup();
            Pump(() => true);
            double slice = _maxUiSlice;
            Measurements["t1239_history_open_s"] = Math.Round(open, 3);
            Measurements["t1239_max_ui_slice_s"] = Math.Round(slice, 3);
            True(slice < 1.5, $"longest UI slice {slice:0.000} s (< 1.5 s)");
            _maxUiSlice = Math.Max(old, slice);
        }
        finally { w.Window.Close(); _maxUiSlice = Math.Max(old, _maxUiSlice); }
    }
}
