using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using DuplexScanPDF.Shell.UI;
using LeafStem.Engine.History;
using LeafStem.Orchestrator.Workspace;
using LeafStem.UI.Controls;
using LeafStem.UI.Workbench;
using WN = LeafStem.UI.Workbench.WorkbenchPage.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.62 T624-T626: what the review (Codex, 2026-12-20) found.</summary>
internal static partial class Program
{
    /// <summary>T624: something is typed, or another program writes, just while the workbench asks, saves, reads or restores: it is never lost.</summary>
    private static void T624JustThen()
    {
        string root = NewDir("s662-then"), second = NewDir("s662-then2");
        foreach (string f in new[] { "a.txt", "b.txt", "c.txt", "d.txt", "e.txt" }) S621Write(Path.Combine(root, f), "old\n");
        var b = S662Open(root);
        try
        {
            // 存檔 and another folder: meanwhile something is typed in another file
            var two = S662Edit(b, "b.txt");
            var one = S662Edit(b, "a.txt");
            S662Type(b, "1", 0);
            _ = b.W.OpenFolder(second);
            Pump(() => b.W.Asking is not null);
            b.W.Asking!.Answer(0);
            two.Document!.Insert(0, "2");
            True(S662Answer(b, 2).Contains("b.txt", StringComparison.Ordinal), "asks again, for the other file");
            S662Idle(b);
            Eq((root, "2old\n", true, "1old\n"), (b.W.Root, two.Document!.Text, two.Dirty, File.ReadAllText(b.Path("a.txt"))), "nothing is closed");

            // 放棄, then typed before it is done
            _ = b.W.SetEditing(two, false);
            Pump(() => b.W.Asking is not null);
            var ask = b.W.Asking!;
            ask.Answer(1);
            two.Document!.Insert(0, "3");
            Pump(() => !ReferenceEquals(b.W.Asking, ask));
            S662Idle(b);
            Eq(("32old\n", true, true), (two.Document!.Text, two.Dirty, two.Editing), "typed after the answer: stays");
            b.W.Select(two);
            S661Do(b.W, b.W.Save(two));

            // 放棄 closes a tab that 全部存檔 still waits to save: it is not written
            b.W.Select(one);
            one.Document!.Insert(0, "first ");
            two.Document!.Insert(0, "GIVEN UP ");
            var all = b.W.SaveAll();
            var closing = b.W.Close(two);
            while (!closing.IsCompleted)
            {
                if (b.W.Asking is { } q) q.Answer(1);
                Pump(() => true);
            }
            S661Do(b.W, all);
            True(!b.W.Tabs.Contains(two) && File.ReadAllText(b.Path("b.txt")) is "32old\n" or "GIVEN UP 32old\n", "given up, or saved before it was asked");
            one.Document!.Remove(0, 6);
            S661Do(b.W, b.W.Save(one));

            // the window asks, and the person goes to another page: it stays open
            b.W.Select(one);
            one.Document!.Insert(0, "y");
            b.Window.Close();
            Pump(() => b.W.Asking is not null);
            b.Vm.Navigate(ShellViewModel.Home);
            S662Idle(b);
            Pump(() => true);
            True(b.Window.IsVisible && one.Dirty && Named<ListBox>(b.View, "Nav").IsEnabled, "the window stays, and the pages can be used");
            b.Vm.Navigate(ShellViewModel.WorkbenchKey);
            Pump(() => true);
            one.Document!.Remove(0, 1);
            S661Do(b.W, b.W.Save(one));

            // closing a tab while it is being saved: the saving ends first
            b.W.Select(one);
            Pump(() => true);
            S662Type(b, "x", 0);
            var saving = b.W.Save(one);
            S661Do(b.W, b.W.Close(one));
            True(saving.IsCompleted && b.W.Asking is null && !b.W.Tabs.Contains(one) && File.ReadAllText(b.Path("a.txt")) == "x1old\n", "saved, then closed");

            // 還原: while it asks another program writes
            var tab = S662Edit(b, "c.txt");
            S662Type(b, "v1 ", 0);
            S661Do(b.W, b.W.Save(tab));
            S621Click(b.Page, WN.History);
            Pump(() => !b.Page.Versions.Busy);
            S621Click(b.Page, VersionsPanel.RestoreName);
            Pump(() => b.W.Asking is not null);
            File.WriteAllText(b.Path("c.txt"), "THEIRS\n");
            Pump(() => tab.Document!.Text == "THEIRS\n");
            S662Answer(b, 0);
            S662Idle(b);
            Eq(("THEIRS\n", b.Vm.T("workbench.restore.changed")), (File.ReadAllText(b.Path("c.txt")), b.W.Message), "not written over");
            Pump(() => !b.Page.Versions.Busy && b.Page.Versions.DiffText.Contains("+ THEIRS", StringComparison.Ordinal));
            b.W.Compare(null);

            // a name under which a deleted file is still open
            var gone = S662Edit(b, "d.txt");
            S662Type(b, "MINE ", 0);
            File.Delete(b.Path("d.txt"));
            S661Do(b.W, b.W.CheckFiles());
            Pump(() => b.W.Rows.All(r => r.Entry.Name != "d.txt"));
            _ = b.W.Rename(b.W.Rows.Single(r => r.Entry.Name == "e.txt"));
            S662Answer(b, 0, "d.txt");
            True(S662Answer(b, 1).Contains(b.Vm.T("workbench.name.taken"), StringComparison.Ordinal) && gone.Document!.Text == "MINE old\n" && File.Exists(b.Path("e.txt")), "refused");

            // closing the tab of a deleted file, and 另存新檔 under another name: done, asked no more
            b.W.Select(gone);
            _ = b.W.Close(gone);
            S662Answer(b, 0);
            S662Answer(b, 0);
            S662Answer(b, 0, "saved.txt");
            S662Idle(b);
            Eq(("MINE old\n", false), (File.ReadAllText(b.Path("saved.txt")), b.W.Tabs.Contains(gone)), "saved under the other name");

            // a name that says it holds secrets: said before the first older version; and it leaves the recovery file
            var plain = S662Edit(b, "e.txt");
            S662Type(b, "TOKEN-77 ", 0);
            string recovery = Path.Combine(b.Stem, "recovery");
            bool Kept() => Directory.Exists(recovery) && Directory.GetFiles(recovery).Any(f =>
            {
                try
                {
                    using var read = new StreamReader(new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                    return read.ReadToEnd().Contains("TOKEN-77", StringComparison.Ordinal);
                }
                catch (FileNotFoundException) { return false; }          // just deleted
            });
            Pump(Kept);
            _ = b.W.Rename(b.W.Rows.Single(r => r.Entry.Name == "e.txt"));
            S662Answer(b, 0, ".env");
            S662Idle(b);
            Pump(() => !Kept());
            _ = b.W.Save(plain);
            S662Answer(b, 1);
            S662Idle(b);
            True(plain.Dirty && File.ReadAllText(b.Path(".env")) == "old\n", "not without a yes");
            _ = b.W.Save(plain);
            S662Answer(b, 0);
            S662Idle(b);
            Eq("TOKEN-77 old\n", File.ReadAllText(b.Path(".env")), "after it was read");
        }
        finally { S662Close(b); }
    }

    /// <summary>T625: a byte order mark stays in every case; a text taken back can be saved as a new file, whatever the old one is now.</summary>
    private static void T625Marks()
    {
        string root = NewDir("s662-marks"), stem = Path.Combine(NewDir("s662-marks-data"), "stem"), recovery = Path.Combine(stem, "recovery");
        byte[] bom = [0xEF, 0xBB, 0xBF];
        File.WriteAllBytes(Path.Combine(root, "two.txt"), [.. bom, .. bom, .. "a\n"u8]);
        File.WriteAllBytes(Path.Combine(root, "lost.txt"), [.. bom, .. "a\r\n"u8]);
        var b = S662Open(root, stem);
        byte[] crashed;
        try
        {
            var tab = S662Edit(b, "two.txt");
            S662Type(b, "b", b.Editor.Document.TextLength);
            S661Do(b.W, b.W.Save(tab));
            Eq(Convert.ToHexString([.. bom, .. bom, .. "a\nb"u8]), Convert.ToHexString(File.ReadAllBytes(b.Path("two.txt"))), "a mark, and a text that begins with one");
            S662Edit(b, "lost.txt");
            S662Type(b, "b", 0);
            Pump(() => Directory.Exists(recovery) && Directory.GetFiles(recovery).Length == 1);
            crashed = File.ReadAllBytes(Directory.GetFiles(recovery)[0]);
            S661Do(b.W, b.W.Save(b.W.Active!));
        }
        finally { S662Close(b); }
        File.WriteAllBytes(Path.Combine(recovery, "session_7-dead.json"), crashed);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        byte[] theirs = Encoding.GetEncoding(950).GetBytes("繁體中文，別的程式寫的");
        File.WriteAllBytes(Path.Combine(root, "lost.txt"), theirs);
        var (window, vm, view) = S661Shell(stem);
        b = new(window, vm, view, S661Page(vm, view), vm.Workbench!, root, stem);
        try
        {
            S662Answer(b, 0);
            S662Idle(b);
            var tab = b.W.Active!;
            Eq("ba\r\n", tab.Document!.Text, "taken back");
            _ = b.W.Save(tab);
            S662Answer(b, 2);
            S662Answer(b, 0, "new.txt");
            S662Idle(b);
            Eq(Convert.ToHexString([.. bom, .. "ba\r\n"u8]), Convert.ToHexString(File.ReadAllBytes(b.Path("new.txt"))), "另存新檔, with its mark");
            Eq(Convert.ToHexString(theirs), Convert.ToHexString(File.ReadAllBytes(b.Path("lost.txt"))), "the other program's file stays");
        }
        finally { S662Close(b); }
    }

    /// <summary>T626: the services under it: a damaged older version is not taken for a good one; .git cannot be opened as the folder; two
    /// programs write the same history; what a crash left half written can be deleted; a replacement without an end.</summary>
    private static void T626Services()
    {
        string root = NewDir("s662-services"), store = Path.Combine(NewDir("s662-services-data"), "local-history"), file = Path.Combine(root, "a.txt");
        File.WriteAllText(file, "one");
        var history = new LocalHistoryService(store);
        var first = history.RecordSnapshot(file, "one"u8.ToArray(), "x", prune: false);
        Eq(first.SnapshotId, history.RecordSnapshot(file, "one"u8.ToArray(), "x", prune: false).SnapshotId, "the same is not kept twice");
        File.WriteAllText(first.SnapshotFilePath, "two");
        var again = history.RecordSnapshot(file, "one"u8.ToArray(), "x", prune: false);
        True(again.SnapshotId != first.SnapshotId && history.ReadSnapshotContent(again) == "one", "a damaged one is made again");

        var other = new LocalHistoryService(store);
        string many = Path.Combine(root, "many.txt");
        Task.WaitAll(Enumerable.Range(0, 20).Select(i => Task.Run(() => (i % 2 == 0 ? history : other).RecordSnapshot(many, "v" + i))).ToArray());
        Eq(20, history.GetSnapshots(many).Count, "none is missing from the list");

        File.WriteAllText(Path.Combine(history.GetBucketDirectory(file), "manifest.json"), "{ broken");
        bool said = false;
        try { history.Renamed(file, Path.Combine(root, "b.txt")); }
        catch (InvalidDataException) { said = true; }
        True(said && Directory.GetFiles(history.GetBucketDirectory(file), "*.snap").Length == 2, "a list that cannot be read: said, and nothing is deleted");

        string left = Path.Combine(history.GetBucketDirectory(many), "x.snap.0a1b2c3d.tmp"), recovery = Path.Combine(Path.GetDirectoryName(store)!, "recovery");
        File.WriteAllText(left, "half");
        Directory.CreateDirectory(recovery);
        File.WriteAllText(Path.Combine(recovery, "session_5-dead.json.0a1b2c3d.tmp"), "half");
        var kept = new WorkbenchStorage(Path.GetDirectoryName(store)!);
        True(kept.Size() > 0, "something is there");
        kept.Clear();
        Eq(0L, kept.Size(), "all of it goes, also what is half written");

        // the folders are links to somewhere else now: nothing is deleted there
        string away = NewDir("s662-away"), data = NewDir("s662-linked");
        Directory.CreateDirectory(Path.Combine(away, "bucket"));
        foreach (string f in new[] { @"bucket\x.snap", "session_1.json" }) File.WriteAllText(Path.Combine(away, f), "theirs");
        Junction258(away, Path.Combine(data, "local-history"));
        Junction258(away, Path.Combine(data, "recovery"));
        new WorkbenchStorage(data).Clear();
        True(File.Exists(Path.Combine(away, @"bucket\x.snap")) && File.Exists(Path.Combine(away, "session_1.json")), "nothing behind a link");
        foreach (string f in new[] { "local-history", "recovery" }) Directory.Delete(Path.Combine(data, f));

        string git = Path.Combine(root, ".git");
        S621Write(Path.Combine(git, "config"), "x");
        bool stopped = false;
        try { HumanWorkspaceFileService.AssertInsideWorkspaceRoot(git, Path.Combine(git, "config")); }
        catch (UnauthorizedAccessException) { stopped = true; }
        True(stopped, ".git as the folder");

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var endless = LeafStem.Orchestrator.Search.DocumentFindReplaceEngine.ReplaceAll(new string('a', 1_000_000), "a", "$_", new(false, false, UseRegex: true));
        True(endless.ErrorMessage is not null && endless.ReplacedCount == 0 && watch.Elapsed.TotalSeconds < 10, "it stops");

        // the colours: many parts are deleted at once, then those after them are still found
        string text = string.Concat(Enumerable.Range(0, 300).Select(i => "\"s" + i + "\" "));
        var spans = LightweightSyntaxHighlighter.Spans(text, "a.cs");
        int cut = text.IndexOf("\"s250\"", StringComparison.Ordinal);
        spans.Edited(10, cut - 10, 0);
        string now = text.Remove(10, cut - 10);
        True(spans.In(0, now.Length).Any(s => now[s.Start..s.End].Contains("s250", StringComparison.Ordinal)) && spans.In(9, 11).All(s => s.End > s.Start), "the colours after a large deletion");
    }
}
