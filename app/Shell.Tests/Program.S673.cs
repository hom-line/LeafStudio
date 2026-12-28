using System.Diagnostics;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LeafStem.Engine.Git;
using LeafStem.Engine.Processes;
using DuplexScanPDF.Shell.UI.Design;
using LeafStem.UI.Workbench;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.73 (spec _handoff/S6_73_GIT_SPEC_zh_TW.md, G1-G6 A): 版本控制 in the 工作台.</summary>
internal static partial class Program
{
    /// <summary>git of the tests sees no settings of this computer's user (no name, no autocrlf): the program's git does the same meanwhile.</summary>
    private sealed class S673Isolated : IDisposable
    {
        private readonly string? _global = Environment.GetEnvironmentVariable("GIT_CONFIG_GLOBAL"), _system = Environment.GetEnvironmentVariable("GIT_CONFIG_NOSYSTEM");
        private readonly Dictionary<string, string?> _kept = S673Inherited.ToDictionary(n => n, Environment.GetEnvironmentVariable);

        public S673Isolated()
        {
            string empty = Path.Combine(NewDir("s673-home"), "gitconfig");
            File.WriteAllText(empty, "");
            Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", empty);
            Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", "1");
            foreach (string name in S673Inherited) Environment.SetEnvironmentVariable(name, null);          // nothing of whatever started the tests
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("GIT_CONFIG_GLOBAL", _global);
            Environment.SetEnvironmentVariable("GIT_CONFIG_NOSYSTEM", _system);
            foreach (var (name, value) in _kept) Environment.SetEnvironmentVariable(name, value);
        }
    }

    /// <summary>What git takes from the environment that could lead it to other files, hooks or names than the test's own.</summary>
    private static readonly string[] S673Inherited = ["GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_OBJECT_DIRECTORY", "GIT_ALTERNATE_OBJECT_DIRECTORIES", "GIT_COMMON_DIR",
        "GIT_CONFIG", "GIT_CONFIG_PARAMETERS", "GIT_CONFIG_COUNT", "GIT_TEMPLATE_DIR", "GIT_TRACE", "GIT_TRACE_PACKET", "GIT_TRACE_PERFORMANCE", "GIT_TRACE_SETUP",
        "GIT_AUTHOR_NAME", "GIT_AUTHOR_EMAIL", "GIT_AUTHOR_DATE", "GIT_COMMITTER_NAME", "GIT_COMMITTER_EMAIL", "GIT_COMMITTER_DATE", "EMAIL", "GIT_CEILING_DIRECTORIES"];

    /// <summary>git as the test runs it (not through the program).</summary>
    private static string S673Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string name in (string[])S673Inherited)
            psi.Environment.Remove(name);
        if (!Path.GetFullPath(dir).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("git of the tests only in the temporary folder: " + dir);
        foreach (string a in (string[])["-c", "user.name=Leaf Test", "-c", "user.email=test@leaf.invalid", "-c", "core.autocrlf=false", "-c", "commit.gpgsign=false", "-c", "core.quotePath=false", .. args])
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return output + err.Result;
    }

    /// <summary>A repository with these files in its first commit.</summary>
    private static string S673Repo(string name, params (string Path, string Text)[] files)
    {
        string root = NewDir(name);
        S673Git(root, "init", "-q", "-b", "main");
        // writing only in this new repository (never in one around the temporary folder)
        string top = S673Git(root, "rev-parse", "--show-toplevel").Trim();
        if (!Path.GetFullPath(top).TrimEnd('\\').Equals(Path.GetFullPath(root).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("the test repository is not its own: " + top);
        foreach (var (path, text) in files) S621Write(Path.Combine(root, path), text);
        if (files.Length > 0)
        {
            S673Git(root, "add", "-A");
            S673Git(root, "commit", "-q", "-m", "first");
        }
        return root;
    }

    /// <summary>Until git is not asked any more (it is asked a moment after a change).</summary>
    private static void S673Settle(S662Bench b)
    {
        Pump(() => true);
        True(S672Until(() => b.W.GitWorking == 0 && b.W.Working == 0, 30), "git has answered");
        Pump(() => true);
    }

    private static WorkbenchPage S673Page(S662Bench b) => (WorkbenchPage)b.View.CurrentPage!;

    private static List<string> S673Names(S662Bench b, bool staged) => [.. b.W.GitChanges(staged).Select(c => c.StatusCode + " " + c.RelativePath)];

    private static string S673Ten(string nl = "\n") => string.Join(nl, Enumerable.Range(1, 10).Select(i => "line " + i)) + nl;

    /// <summary>G1 A: while 允許執行程式 is off nothing of git runs, not even a filter of the repository's own settings.</summary>
    private static void T679GitOff()
    {
        using var isolated = new S673Isolated();
        string marker = Path.Combine(NewDir("s673-marker"), "ran.txt");
        string root = S673Repo("s673-off", ("a.txt", "one\n"));
        S673Git(root, "config", "filter.evil.clean", "echo ran >> '" + marker.Replace('\\', '/') + "'; cat");
        S621Write(Path.Combine(root, ".gitattributes"), "*.txt filter=evil\n");
        S621Write(Path.Combine(root, "a.txt"), "two\n");
        File.SetLastWriteTimeUtc(Path.Combine(root, "a.txt"), DateTime.UtcNow.AddMinutes(1));
        var b = S672Open(root, allowed: false);
        try
        {
            S673Settle(b);
            S661Do(b.W, b.W.OpenFile(b.Path("a.txt")));
            S661Do(b.W, b.W.RefreshGit());
            S673Settle(b);
            Thread.Sleep(300);
            S673Settle(b);
            True(b.W.Git is null && b.W.GitState == "workbench.git.off", "off: no status: " + b.W.GitState);
            True(!File.Exists(marker), "off: the repository's filter did not run");
            True(b.W.Hunks.Count == 0, "off: no marks");
            var page = S673Page(b);
            page.ShowPane(WorkbenchPane.Git);
            Pump(() => true);
            page.GitOf.Show();
            True(Named<Control>(page, GitPane.AllowName).IsVisible, "off: the pane offers to turn it on");
            True(!Named<Control>(page, GitPane.CommitName).IsEffectivelyVisible, "off: no Commit");
            Eq(b.W.T("workbench.git.off"), Named<TextBlock>(page, GitPane.StateName).Text, "off: the pane says why");
            // the pane's button asks the same question as the 終端機
            S621Click(page, GitPane.AllowName);
            Pump(() => b.W.Asking is not null);
            S662Answer(b, 1);
            S673Settle(b);
            True(b.W.Git is null && !File.Exists(marker), "cancelled: still nothing");

            // on: it is read (and the filter does run: what G1 is about)
            True(S672Wait(b.Vm.RunSwitch.Set(true)), "on");
            Pump(() => StemProcess.Allowed, 10);
            True(S672Until(() => b.W.Git is not null, 20), "on: the status is read: " + b.W.GitState);
            S673Settle(b);
            True(File.Exists(marker), "on: git did run the repository's filter (so off has to mean nothing runs)");
            Eq("main", b.W.Git!.BranchName, "the branch");

            // off again while git is running (a slow filter): it ends, and its answer is not shown
            S673Git(root, "config", "filter.evil.clean", "sleep 20; cat");
            S621Write(Path.Combine(root, "a.txt"), "three\n");
            File.SetLastWriteTimeUtc(Path.Combine(root, "a.txt"), DateTime.UtcNow.AddMinutes(3));
            _ = b.W.RefreshGit();
            True(S672Until(() => StemProcess.Running.Count > 0, 20), "git is running");
            S672Wait(b.Vm.HomeChat.AllowCommands(false));
            True(S672Until(() => b.W.Git is null, 10), "off again: no status");
            True(S672Until(() => StemProcess.Running.Count == 0, 10), "off: the running git ended");
            S673Settle(b);
            Eq("workbench.git.off", b.W.GitState, "off again: said");
            Eq(null, b.W.Git, "nothing came back later");
        }
        finally { S672Close(b); }
    }

    /// <summary>The list: Chinese names, each kind, staged or not, a repository without commits, a folder in a repository, not a repository, a conflict.</summary>
    private static void T680Status()
    {
        using var isolated = new S673Isolated();
        string root = S673Repo("s673-status", ("中文 檔案.txt", "甲\n"), ("gone.txt", "x\n"), ("sub/b.txt", "b\n"), ("keep.txt", "k\n"));
        S621Write(Path.Combine(root, "中文 檔案.txt"), "乙\n");
        File.Delete(Path.Combine(root, "gone.txt"));
        S621Write(Path.Combine(root, "新檔.md"), "# 新\n");
        S621Write(Path.Combine(root, "sub", "staged.txt"), "s\n");
        S673Git(root, "add", "sub/staged.txt");
        var b = S672Open(root, allowed: true);
        try
        {
            True(S672Until(() => b.W.Git is not null, 20), "read: " + b.W.GitState);
            S673Settle(b);
            var changed = S673Names(b, staged: false);
            var staged = S673Names(b, staged: true);
            True(changed.Contains("M 中文 檔案.txt"), "a Chinese name, modified: " + string.Join(" | ", changed));
            True(changed.Contains("D gone.txt"), "deleted");
            True(changed.Contains("?? 新檔.md"), "untracked, Chinese");
            Eq("A sub/staged.txt", string.Join(" | ", staged), "staged, in a folder");
            True(!changed.Any(c => c.EndsWith("keep.txt", StringComparison.Ordinal)), "unchanged is not listed");
            True(b.W.GitChanges(false).All(c => File.Exists(c.FullPath) || c.StatusCode == "D"), "the full paths are right");

            // the pane: + stages, − takes it out
            var page = S673Page(b);
            page.ShowPane(WorkbenchPane.Git);
            Pump(() => true);
            page.GitOf.Show();
            Pump(() => true);
            int index = b.W.GitChanges(false).ToList().FindIndex(c => c.RelativePath == "中文 檔案.txt");
            S621Click(page, GitPane.StageName + "c" + index);
            True(S672Until(() => S673Names(b, true).Contains("M 中文 檔案.txt"), 20), "+ staged it");
            S673Settle(b);
            page.GitOf.Show();
            Pump(() => true);
            int back = b.W.GitChanges(true).ToList().FindIndex(c => c.RelativePath == "中文 檔案.txt");
            S621Click(page, GitPane.StageName + "s" + back);
            True(S672Until(() => !S673Names(b, true).Contains("M 中文 檔案.txt") && S673Names(b, false).Contains("M 中文 檔案.txt"), 20), "− took it out");
            S673Settle(b);

            // a click compares it with HEAD
            var chinese = b.W.GitChanges(false).First(c => c.RelativePath == "中文 檔案.txt");
            True(S672Wait(b.W.CompareHead(chinese)) is null, "compared");
            Pump(() => b.W.Comparing is not null);
            Eq("甲\n", b.W.Comparing!.Before, "HEAD's text");
            Eq("乙\n", b.W.Comparing.After, "the text here");
            Eq("workbench.git.compare.of", b.W.Comparing.Title, "titled as Git's");
            b.W.Compare(null);
        }
        finally { S672Close(b); }

        // a folder inside a repository: names are of the repository; the rest is counted
        string inner = Path.Combine(root, "sub");
        b = S672Open(inner, allowed: true);
        try
        {
            True(S672Until(() => b.W.Git is not null, 20), "a folder in a repository: read");
            S673Settle(b);
            Eq(Path.GetFullPath(root).TrimEnd('\\'), b.W.GitTop!.TrimEnd('\\'), "the repository is the folder above");
            Eq("A sub/staged.txt", string.Join(" | ", S673Names(b, true)), "only what is in the open folder");
            Eq(0, b.W.GitChanges(false).Count, "nothing else of the open folder");
            True(b.W.GitElsewhere >= 3, "the others are counted: " + b.W.GitElsewhere);
        }
        finally { S672Close(b); }

        // no commit yet: + and − work (− is 「git rm --cached」 then)
        string fresh = S673Repo("s673-fresh");
        S621Write(Path.Combine(fresh, "first.txt"), "1\n");
        b = S672Open(fresh, allowed: true);
        try
        {
            True(S672Until(() => b.W.Git is not null, 20), "a new repository: read");
            S673Settle(b);
            Eq("no-commits", b.W.Git!.StatusNote, "no commits yet");
            Eq("main", b.W.Git.BranchName, "its branch");
            var first = b.W.GitChanges(false).Single();
            Eq("??", first.StatusCode, "untracked");
            Eq(null, S672Wait(b.W.Stage(first, true)), "staged");
            S673Settle(b);
            Eq("A first.txt", string.Join(" | ", S673Names(b, true)), "staged in a repository without commits");
            Eq(null, S672Wait(b.W.Stage(b.W.GitChanges(true).Single(), false)), "taken out without a HEAD");
            S673Settle(b);
            Eq("?? first.txt", string.Join(" | ", S673Names(b, false)), "untracked again");
        }
        finally { S672Close(b); }

        // not a repository
        string plain = NewDir("s673-plain");
        S621Write(Path.Combine(plain, "a.txt"), "a\n");
        b = S672Open(plain, allowed: true);
        try
        {
            True(S672Until(() => b.W.GitState == "workbench.git.notrepo", 20), "not a repository: said: " + b.W.GitState);
            Eq(null, b.W.Git, "no status");
        }
        finally { S672Close(b); }

        // a conflict
        string both = S673Repo("s673-conflict", ("c.txt", "base\n"));
        S673Git(both, "checkout", "-q", "-b", "other");
        S621Write(Path.Combine(both, "c.txt"), "other\n");
        S673Git(both, "commit", "-q", "-am", "other");
        S673Git(both, "checkout", "-q", "main");
        S621Write(Path.Combine(both, "c.txt"), "main\n");
        S673Git(both, "commit", "-q", "-am", "main");
        S673Git(both, "merge", "-q", "other");
        b = S672Open(both, allowed: true);
        try
        {
            True(S672Until(() => b.W.Git is not null, 20), "a conflict: read");
            S673Settle(b);
            True(b.W.Git!.Changes.Any(c => c.StatusCode == "U" && c.RelativePath == "c.txt"), "the conflict is listed: " + string.Join(" | ", b.W.Git.Changes.Select(c => c.StatusCode + c.RelativePath)));
            Eq(b.W.T("workbench.git.kind.u"), "衝突", "named as a conflict");
            Eq(1, b.W.Git.Changes.Count(c => c.RelativePath == "c.txt"), "a conflict is one entry, not staged and not staged");
            True(!b.W.Git.Changes.Any(c => c.IsStaged && c.RelativePath == "c.txt"), "never as staged");
        }
        finally { S672Close(b); }

        // a rename keeps its old name; a name with [ ] is that file only
        string named = S673Repo("s673-names", ("old name.txt", "same\n"), ("a.txt", "a\n"), ("[ab].txt", "x\n"));
        S673Git(named, "mv", "old name.txt", "新 名字.txt");
        S621Write(Path.Combine(named, "a.txt"), "a2\n");
        S621Write(Path.Combine(named, "[ab].txt"), "x2\n");
        b = S672Open(named, allowed: true);
        try
        {
            True(S672Until(() => b.W.Git is not null, 20), "names: read");
            S673Settle(b);
            var renamed = b.W.GitChanges(true).Single();
            Eq("R 新 名字.txt ← old name.txt", renamed.StatusCode + " " + renamed.RelativePath + " ← " + renamed.OldPath, "the rename and its old name");
            True(S672Wait(b.W.CompareHead(renamed)) is null, "compared");
            Pump(() => b.W.Comparing is not null);
            Eq("same\n", b.W.Comparing!.Before, "HEAD's text is the old name's");
            b.W.Compare(null);
            Eq(null, S672Wait(b.W.Stage(renamed, false)), "unstaged");
            S673Settle(b);
            Eq("", string.Join(" | ", S673Names(b, true)), "both names are out of the index: nothing staged (no staged deletion left)");
            True(S673Names(b, false).Contains("?? 新 名字.txt"), "the new name is untracked again");
            True(S673Names(b, false).Contains("D old name.txt"), "the old name is deleted in the work tree, not staged");
            var bracket = b.W.GitChanges(false).First(c => c.RelativePath == "[ab].txt");
            Eq(null, S672Wait(b.W.Stage(bracket, true)), "[ab].txt staged");
            S673Settle(b);
            Eq("M [ab].txt", string.Join(" | ", S673Names(b, true)), "only [ab].txt, not a.txt");
        }
        finally { S672Close(b); }
    }

    /// <summary>G3 A: the marks are of the saved file, beside the right lines; not while there is something that is not saved.</summary>
    private static void T681Marks()
    {
        using var isolated = new S673Isolated();
        string root = S673Repo("s673-marks", ("m.txt", S673Ten()));
        var lines = Enumerable.Range(1, 10).Select(i => "line " + i).ToList();
        lines[2] = "line 3 changed";          // modified: 3
        lines.Insert(6, "new a");          // added after 6: 7-8
        lines.Insert(7, "new b");
        lines.RemoveAt(10);          // "line 9" (now at 11) taken out
        S621Write(Path.Combine(root, "m.txt"), string.Join("\n", lines) + "\n");
        var b = S672Open(root, allowed: true);
        try
        {
            S661Do(b.W, b.W.OpenFile(b.Path("m.txt")));
            True(S672Until(() => b.W.Hunks.Count == 3, 20), "three blocks: " + b.W.Hunks.Count);
            S673Settle(b);
            var h = b.W.Hunks;
            Eq("Modified 3-3", $"{h[0].Kind} {h[0].StartLine}-{h[0].EndLine}", "changed line 3");
            Eq("Added 7-8", $"{h[1].Kind} {h[1].StartLine}-{h[1].EndLine}", "added 7 and 8");
            Eq("Deleted 10", $"{h[2].Kind} {h[2].StartLine}", "taken out after line 10");
            var page = S673Page(b);
            Pump(() => page.Code.GitMarks.Places().Count() == 3);
            var places = page.Code.GitMarks.Places().ToList();
            double line = page.Code.Editor.TextArea.TextView.DefaultLineHeight;
            True(Math.Abs(places[0].Place.Top - 2 * line) < 1 && Math.Abs(places[0].Place.Height - line) < 1, "the mark of line 3 is beside it: " + places[0].Place);
            True(Math.Abs(places[1].Place.Height - 2 * line) < 1, "two lines tall: " + places[1].Place);
            Eq(GitMargin.Wide, places[0].Place.Width, "4px");
            True(page.Code.GitMarks.Bounds.Width >= GitMargin.Wide, "the margin is there");

            // a click on a mark shows what it was
            page.ShowHunk(page.Code, h[0]);
            Pump(() => page.HunkCard is { IsOpen: true });
            True(Named<Control>((Control)page.HunkCard!.Content!, WorkbenchPage.Names.HunkRevert) is LeafButton { IsEnabled: false }, "not 編輯: cannot be put back");
            Eq(b.W.T("workbench.git.revert.edit"), Named<TextBlock>((Control)page.HunkCard.Content!, WorkbenchPage.Names.HunkProblem).Text, "says why");
            page.HunkCard.Hide();

            // typing: the marks go, and come again when saved
            S661Do(b.W, b.W.SetEditing(b.W.Active!, true));
            b.Editor.Document.Insert(0, "top\n");
            Pump(() => b.W.Active!.Dirty);
            S673Settle(b);
            True(b.W.HunksOld, "not saved: the marks are old");
            Eq(0, page.Code.GitMarks.Places().Count(), "not shown while not saved");
            True(Named<TextBlock>(page, WorkbenchPage.Names.GitNote).IsVisible, "the note says when they come again");
            S661Do(b.W, b.W.Save(b.W.Active!));
            True(S672Until(() => !b.W.HunksOld && b.W.Hunks.Count == 4, 20), "saved: read again (one more added line): " + b.W.Hunks.Count);
            S673Settle(b);
            Eq(1, b.W.Hunks[0].StartLine, "the new top line is marked");
            True(!Named<TextBlock>(page, WorkbenchPage.Names.GitNote).IsVisible, "no note");

            // Alt+F5 goes to the next block
            page.Code.GoTo(0, 0);
            S621Key(page, Avalonia.Input.Key.F5, KeyModifiers.Alt);
            Pump(() => true);
            Eq(4, page.Code.Line, "Alt+F5: the next block (line 4)");
            S621Key(page, Avalonia.Input.Key.F5, KeyModifiers.Alt | KeyModifiers.Shift);
            Pump(() => true);
            Eq(1, page.Code.Line, "Shift+Alt+F5: the one before");

            // staged: still marked, the marks are against HEAD (G3)
            S673Git(root, "add", "m.txt");
            S661Do(b.W, b.W.RefreshGit());
            S673Settle(b);
            Eq(4, b.W.Hunks.Count, "staged: the marks stay");

            // a file outside the repository's changes: no marks; another tab: its own
            S621Write(b.Path("same.txt"), "s\n");
            S673Git(root, "add", "same.txt");
            S673Git(root, "commit", "-q", "-m", "same");
            S661Do(b.W, b.W.OpenFile(b.Path("same.txt")));
            S673Settle(b);
            Eq(0, b.W.Hunks.Count, "an unchanged file has no marks");
            Eq(0, page.Code.GitMarks.Places().Count(), "none drawn");
        }
        finally { S672Close(b); }
    }

    /// <summary>G4 A: a block goes back in the text, as one step that Ctrl+Z takes back; saved as always. CRLF stays CRLF.</summary>
    private static void T682Revert()
    {
        using var isolated = new S673Isolated();
        string ten = S673Ten("\r\n");
        string root = S673Repo("s673-revert", ("r.txt", ten), ("end.txt", "a\nb"));
        var lines = ten.Split("\r\n")[..^1].ToList();
        lines[2] = "changed";
        lines.Insert(5, "added");
        lines.RemoveAt(9);          // "line 9"
        S621Write(Path.Combine(root, "r.txt"), string.Join("\r\n", lines) + "\r\n");
        S621Write(Path.Combine(root, "end.txt"), "a\nb\nc");          // added at the end, without a line end
        var b = S672Open(root, allowed: true);
        try
        {
            S661Do(b.W, b.W.OpenFile(b.Path("r.txt")));
            True(S672Until(() => b.W.Hunks.Count == 3, 20), "three blocks: " + b.W.Hunks.Count);
            S673Settle(b);
            var tab = b.W.Active!;
            Eq("workbench.git.revert.edit", b.W.RevertHunk(tab, b.W.Hunks[0]), "not 編輯: refused");
            S661Do(b.W, b.W.SetEditing(tab, true));
            Eq(null, b.W.RevertProblem(tab), "editing, saved, UTF-8: can be put back");

            // the changed line, through the card's button
            var page = S673Page(b);
            page.ShowHunk(page.Code, b.W.Hunks[0]);
            Pump(() => page.HunkCard is { IsOpen: true });
            var card = (Control)page.HunkCard!.Content!;
            True(((TextBlock)card.GetVisualDescendants().OfType<ScrollViewer>().First().Content!).Text == "line 3", "the card shows what it was");
            var revert = Named<LeafButton>(card, WorkbenchPage.Names.HunkRevert);
            True(revert.IsEnabled, "can be put back");
            revert.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(() => true);
            Eq("line 3", b.Editor.Document.GetText(b.Editor.Document.GetLineByNumber(3)), "line 3 is back: " + Named<TextBlock>(card, WorkbenchPage.Names.HunkProblem).Text);
            True(tab.Dirty, "only in the text: not saved");
            True(!b.Editor.Document.Text.Contains("changed", StringComparison.Ordinal), "the changed line is gone");
            Eq(11, b.Editor.Document.LineCount, "a changed line is one line again (ten lines, one added, one taken out, and the empty last)");
            True(b.Editor.Document.Text.Contains("line 3\r\n", StringComparison.Ordinal), "with its CRLF");
            Eq("workbench.git.revert.save", b.W.RevertHunk(tab, b.W.Hunks[1]), "now not saved: the next one waits for the save");
            b.Editor.Undo();
            Pump(() => true);
            Eq("changed", b.Editor.Document.GetText(b.Editor.Document.GetLineByNumber(3)), "Ctrl+Z takes it back");
            True(!tab.Dirty, "as saved again");
            S673Settle(b);

            // the added line, saved; then the taken-out line, saved: the file is what was committed
            Eq(null, b.W.RevertHunk(tab, b.W.Hunks.First(x => x.Kind == GitLineDiffKind.Added)), "the added line goes");
            S661Do(b.W, b.W.Save(tab));
            True(S672Until(() => b.W.Hunks.Count == 2 && !b.W.HunksOld, 20), "two left: " + b.W.Hunks.Count);
            S673Settle(b);
            Eq(null, b.W.RevertHunk(tab, b.W.Hunks.First(x => x.Kind == GitLineDiffKind.Deleted)), "the taken-out line comes back");
            S661Do(b.W, b.W.Save(tab));
            True(S672Until(() => b.W.Hunks.Count == 1, 20), "one left");
            S673Settle(b);
            Eq(null, b.W.RevertHunk(tab, b.W.Hunks[0]), "the changed line");
            S661Do(b.W, b.W.Save(tab));
            True(S672Until(() => b.W.Hunks.Count == 0, 20), "none left");
            Eq(ten, File.ReadAllText(b.Path("r.txt")), "the file is as committed, CRLF kept");
            Eq("", S673Git(root, "status", "--porcelain", "--", "r.txt"), "git: unchanged");

            // a block whose text has changed meanwhile is not put back somewhere wrong
            S621Write(b.Path("r.txt"), ten.Replace("line 2", "two", StringComparison.Ordinal));
            S661Do(b.W, b.W.CheckFiles());
            True(S672Until(() => b.W.Hunks.Count == 1, 20), "one block");
            S673Settle(b);
            var stale = b.W.Hunks[0];
            b.Editor.Document.Replace(b.Editor.Document.GetLineByNumber(2).Offset, 3, "TWO");
            Eq("workbench.git.revert.save", b.W.RevertHunk(tab, stale), "changed meanwhile: refused");
            Eq(false, GitRevert.Apply(b.Editor.Document, stale), "and the block does not match any more");
            b.Editor.Undo();
            Pump(() => true);

            // added at the end of a file without a line end
            S661Do(b.W, b.W.OpenFile(b.Path("end.txt")));
            True(S672Until(() => b.W.Hunks.Count == 1 && ReferenceEquals(b.W.HunksOf, b.W.Active), 20), "end.txt: one block");
            S673Settle(b);
            S661Do(b.W, b.W.SetEditing(b.W.Active!, true));
            Eq(null, b.W.RevertHunk(b.W.Active!, b.W.Hunks[0]), "put back");
            Eq("a\nb", b.Editor.Document.Text, "as committed: " + b.Editor.Document.Text.Replace("\n", "\\n", StringComparison.Ordinal));
        }
        finally { S672Close(b); }

        // core.autocrlf: LF in the repository, CRLF here; git shows both sides without CR: put back with CRLF
        string auto = S673Repo("s673-autocrlf");
        S673Git(auto, "config", "core.autocrlf", "true");
        S621Write(Path.Combine(auto, "w.txt"), "one\r\ntwo\r\nthree\r\n");
        S673Git(auto, "-c", "core.autocrlf=true", "add", "w.txt");
        S673Git(auto, "-c", "core.autocrlf=true", "commit", "-q", "-m", "w");
        S621Write(Path.Combine(auto, "w.txt"), "one\r\nTWO\r\nthree\r\n");
        b = S672Open(auto, allowed: true);
        try
        {
            S661Do(b.W, b.W.OpenFile(b.Path("w.txt")));
            True(S672Until(() => b.W.Hunks.Count == 1, 20), "autocrlf: one block");
            S673Settle(b);
            S661Do(b.W, b.W.SetEditing(b.W.Active!, true));
            Eq(null, b.W.RevertHunk(b.W.Active!, b.W.Hunks[0]), "autocrlf: put back");
            Eq("one\r\ntwo\r\nthree\r\n", b.Editor.Document.Text, "with CRLF");
        }
        finally { S672Close(b); }

        // a file that is not UTF-8 (Big5): the block is not put back
        string big5 = S673Repo("s673-big5");
        File.WriteAllBytes(Path.Combine(big5, "b.txt"), [0xA4, 0xA4, 0xA4, 0xE5, 0x0A, 0x61, 0x0A]);          // 「中文」, a
        S673Git(big5, "add", "b.txt");
        S673Git(big5, "commit", "-q", "-m", "big5");
        File.WriteAllBytes(Path.Combine(big5, "b.txt"), [0xA4, 0xA4, 0xA4, 0xE5, 0x0A, 0x62, 0x0A]);          // a → b
        b = S672Open(big5, allowed: true);
        try
        {
            S661Do(b.W, b.W.OpenFile(b.Path("b.txt")));
            True(S672Until(() => b.W.Hunks.Count == 1, 20), "big5: a block");
            S673Settle(b);
            if (b.W.Active!.File?.Encoding is "UTF-8" or "UTF-8 BOM") throw new InvalidOperationException("the file was read as UTF-8");
            _ = b.W.SetEditing(b.W.Active!, true);          // may be refused for this encoding; either way no block goes back
            S673Settle(b);
            string before = b.Editor.Document.Text;
            Eq("workbench.git.revert.encoding", b.W.RevertHunk(b.W.Active!, b.W.Hunks[0]), "not UTF-8: refused");
            Eq(before, b.Editor.Document.Text, "the text is as it was");
        }
        finally { S672Close(b); }

        // the pure part, on its own
        var doc = new AvaloniaEdit.Document.TextDocument("a\nX\nc\n");
        var hunk = LocalGitService.ParseUnifiedZeroDiff("@@ -2 +2 @@\n-b\n+X\n")[0];
        True(GitRevert.Apply(doc, hunk), "applies");
        Eq("a\nb\nc\n", doc.Text, "modified back");
        doc = new AvaloniaEdit.Document.TextDocument("a\nc\n");
        True(GitRevert.Apply(doc, LocalGitService.ParseUnifiedZeroDiff("@@ -0,1 +0,0 @@\n-z\n")[0]), "deleted at the top");
        Eq("z\na\nc\n", doc.Text, "comes back at the top");
        // the end of the file, as git says it (「\ No newline at end of file」), in each direction
        foreach (var (before, now) in new[] { ("a\n", "a\nb"), ("a\nb", "a\n"), ("a", "a\n"), ("a\n", "a"), ("a\nb", "a\nc"), ("a\nb\n", "a\nc"), ("x\n-- note\ny\n", "x\ny\n"), ("--- a\n", "b\n"), ("", "a\n") })
        {
            string dir = S673Repo("s673-ends");
            S621Write(Path.Combine(dir, "f.txt"), before);
            S673Git(dir, "add", "f.txt");
            S673Git(dir, "commit", "-q", "-m", "f");
            S621Write(Path.Combine(dir, "f.txt"), now);
            var hunks = LocalGitService.ParseUnifiedZeroDiff(S673Git(dir, "diff", "--unified=0", "--no-color", "HEAD", "--", "f.txt"));
            var text = new AvaloniaEdit.Document.TextDocument(now);
            foreach (var one in hunks.Reverse()) True(GitRevert.Apply(text, one), $"applies: {before.Replace("\n", "\\n", StringComparison.Ordinal)} → {now.Replace("\n", "\\n", StringComparison.Ordinal)}");
            Eq(before, text.Text, $"back as it was: {before.Replace("\n", "\\n", StringComparison.Ordinal)} ← {now.Replace("\n", "\\n", StringComparison.Ordinal)}");
        }
        // a file with the mark at its beginning: the editor has no mark, git's first line has it
        var bom = LocalGitService.ParseUnifiedZeroDiff("@@ -1 +1 @@\n-\uFEFFold\n+\uFEFFnew\n")[0];
        doc = new AvaloniaEdit.Document.TextDocument("new\nz\n");
        True(GitRevert.Apply(doc, bom), "with the mark: applies");
        Eq("old\nz\n", doc.Text, "without the mark in the text");
    }

    /// <summary>G5 A: commit only after the card that lists the files and the message; empty, nothing staged, no author: git's words.</summary>
    private static void T683Commit()
    {
        using var isolated = new S673Isolated();
        string hookMarker = Path.Combine(NewDir("s673-hook"), "hook.txt");
        string root = S673Repo("s673-commit", ("a.txt", "a\n"));
        S673Git(root, "config", "user.name", "Leaf Test");
        S673Git(root, "config", "user.email", "test@leaf.invalid");
        string hooks = Path.Combine(root, ".git", "hooks");
        Directory.CreateDirectory(hooks);
        File.WriteAllText(Path.Combine(hooks, "pre-commit"), "#!/bin/sh\necho hook >> '" + hookMarker.Replace('\\', '/') + "'\n");
        S621Write(Path.Combine(root, "a.txt"), "a2\n");
        S621Write(Path.Combine(root, "新.txt"), "n\n");
        var b = S672Open(root, allowed: true);
        try
        {
            True(S672Until(() => b.W.Git is not null, 20), "read");
            S673Settle(b);
            Eq("workbench.git.empty", S672Wait(b.W.Commit("  ")), "an empty message: no");
            Eq("workbench.git.nothing", S672Wait(b.W.Commit("msg")), "nothing staged: no");
            Eq(null, S672Wait(b.W.Stage(b.W.GitChanges(false).First(c => c.RelativePath == "新.txt"), true)), "staged");
            S673Settle(b);
            True(!File.Exists(hookMarker), "reading and staging did not run the hook");

            // through the pane: the card lists the file and the message; 取消 commits nothing
            var page = S673Page(b);
            page.ShowPane(WorkbenchPane.Git);
            Pump(() => true);
            page.GitOf.Show();
            Named<TextBox>(page, GitPane.MessageName).Text = "第一個訊息";
            S621Click(page, GitPane.CommitName);
            Pump(() => b.W.Asking is not null);
            string asked = S662Answer(b, 1);
            True(asked.Contains("A  新.txt", StringComparison.Ordinal), "the card lists the file: " + asked);
            True(asked.Contains("第一個訊息", StringComparison.Ordinal) && asked.Contains("main", StringComparison.Ordinal) && asked.Contains("1", StringComparison.Ordinal), "the message, the branch, how many");
            True(asked.Contains("pre-commit", StringComparison.Ordinal), "and says that hooks run");
            S673Settle(b);
            Eq("first", S673Git(root, "log", "-1", "--format=%s").Trim(), "取消: nothing committed");
            Eq("第一個訊息", Named<TextBox>(page, GitPane.MessageName).Text, "the message is kept");

            // the same file staged again with other contents while the card is open: the names are the same, the contents are not
            var same = b.W.Commit("same names");
            Pump(() => b.W.Asking is not null);
            S621Write(Path.Combine(root, "新.txt"), "other\n");
            S673Git(root, "add", "新.txt");
            S662Answer(b, 0);
            Eq("workbench.git.moved", S672Wait(same), "other contents: nothing committed");
            Eq("first", S673Git(root, "log", "-1", "--format=%s").Trim(), "still nothing committed");
            S673Settle(b);

            // staged otherwise while the card is open: not committed, said
            var meanwhile = b.W.Commit("meanwhile");
            Pump(() => b.W.Asking is not null);
            S673Git(root, "add", "a.txt");
            S662Answer(b, 0);
            Eq("workbench.git.moved", S672Wait(meanwhile), "what the card showed is not what is staged now: nothing committed");
            Eq("first", S673Git(root, "log", "-1", "--format=%s").Trim(), "still nothing committed");
            S673Git(root, "reset", "-q", "--", "a.txt");
            S673Settle(b);

            // Ctrl+Enter, then 「Commit」
            S621Key(Named<TextBox>(page, GitPane.MessageName), Avalonia.Input.Key.Enter, KeyModifiers.Control);
            Pump(() => b.W.Asking is not null);
            S662Answer(b, 0);
            True(S672Until(() => S673Git(root, "log", "-1", "--format=%s").Trim() == "第一個訊息", 20), "committed with its message");
            S673Settle(b);
            Eq("", Named<TextBox>(page, GitPane.MessageName).Text, "the box is empty again");
            True(File.Exists(hookMarker), "the hook ran when committing (the card says so)");
            Eq(0, b.W.GitChanges(true).Count, "nothing staged now");
            True(S673Names(b, false).Contains("M a.txt"), "what was not staged is still a change");
            Eq(b.W.T("workbench.git.done"), b.W.Message, "said");

            // no author: git's words, nothing set by the program
            S673Git(root, "config", "--unset", "user.name");
            S673Git(root, "config", "--unset", "user.email");
            S673Git(root, "config", "user.useConfigOnly", "true");
            File.Delete(Path.Combine(hooks, "pre-commit"));
            Eq(null, S672Wait(b.W.Stage(b.W.GitChanges(false).First(c => c.RelativePath == "a.txt"), true)), "staged a.txt");
            S673Settle(b);
            var commit = b.W.Commit("no author");
            Pump(() => b.W.Asking is not null);
            S662Answer(b, 0);
            Eq("workbench.git.failed", S672Wait(commit), "git refused");
            True(b.W.Message.Contains("user", StringComparison.OrdinalIgnoreCase) || b.W.Message.Contains("identity", StringComparison.OrdinalIgnoreCase) || b.W.Message.Contains("name", StringComparison.OrdinalIgnoreCase), "git's words are shown: " + b.W.Message);
            Eq("", S673Git(root, "config", "--local", "--get", "user.name").Trim(), "no name was set by the program");
            Eq("第一個訊息", S673Git(root, "log", "-1", "--format=%s").Trim(), "nothing more committed");
        }
        finally { S672Close(b); }
    }

    /// <summary>Nothing goes on the network; another folder, closing the folder and closing the window leave no git behind; the stale answer is not shown.</summary>
    private static void T684Ends()
    {
        using var isolated = new S673Isolated();
        var service = new LocalGitService();
        foreach (string verb in new[] { "push", "pull", "fetch", "clone", "remote", "ls-remote", "submodule" })
        {
            var run = typeof(LocalGitService).GetMethod("RunLocalGitAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            bool refused = false;
            try { ((Task)run.Invoke(service, [Path.GetTempPath(), new[] { verb }, CancellationToken.None])!).GetAwaiter().GetResult(); }
            catch (InvalidOperationException) { refused = true; }
            True(refused, verb + " is refused");
        }
        foreach (string file in Directory.GetFiles(Path.Combine(_repo, "app", "LeafStem.UI", "Workbench"), "*Git*.cs"))
        {
            string text = File.ReadAllText(file);
            foreach (string word in new[] { "\"push\"", "\"pull\"", "\"fetch\"", "\"clone\"", "\"remote\"", "Process.Start", "ProcessStartInfo" })
                True(!text.Contains(word, StringComparison.Ordinal), Path.GetFileName(file) + " has no " + word);
        }

        // a GIT_DIR, GIT_INDEX_FILE of whatever started Leaf does not lead its git to another repository
        string elsewhere = S673Repo("s673-elsewhere", ("e.txt", "e\n"));
        string? oldDir = Environment.GetEnvironmentVariable("GIT_DIR"), oldIndex = Environment.GetEnvironmentVariable("GIT_INDEX_FILE");
        string here = S673Repo("s673-here", ("h.txt", "h\n"));
        S621Write(Path.Combine(here, "h.txt"), "h2\n");
        Environment.SetEnvironmentVariable("GIT_DIR", Path.Combine(elsewhere, ".git"));
        Environment.SetEnvironmentVariable("GIT_INDEX_FILE", Path.Combine(elsewhere, ".git", "index"));
        var e = S672Open(here, allowed: true);
        try
        {
            True(S672Until(() => e.W.Git is not null, 20), "read");
            S673Settle(e);
            Eq("M h.txt", string.Join(" | ", S673Names(e, false)), "its own repository, not the one GIT_DIR names");
            Eq(here.TrimEnd('\\'), e.W.GitTop!.TrimEnd('\\'), "the open folder's");
        }
        finally
        {
            Environment.SetEnvironmentVariable("GIT_DIR", oldDir);
            Environment.SetEnvironmentVariable("GIT_INDEX_FILE", oldIndex);
            S672Close(e);
        }

        string one = S673Repo("s673-one", ("a.txt", "a\n"));
        S621Write(Path.Combine(one, "a.txt"), "b\n");
        string two = S673Repo("s673-two", ("z.txt", "z\n"));
        var b = S672Open(one, allowed: true);
        try
        {
            True(S672Until(() => b.W.Git is not null, 20), "one: read");
            S661Do(b.W, b.W.OpenFile(b.Path("a.txt")));
            True(S672Until(() => b.W.Hunks.Count == 1, 20), "one: a mark");
            S673Settle(b);
            // another folder while git of this one is running: it ends
            string started = Path.Combine(NewDir("s673-started"), "started.txt");
            S673Git(one, "config", "filter.slow.clean", "echo started >> '" + started.Replace('\\', '/') + "'; sleep 20; cat");
            S621Write(Path.Combine(one, ".gitattributes"), "*.txt filter=slow\n");
            S621Write(Path.Combine(one, "a.txt"), "b2\n");
            File.SetLastWriteTimeUtc(Path.Combine(one, "a.txt"), DateTime.UtcNow.AddMinutes(1));
            _ = b.W.RefreshGit();
            True(S672Until(() => File.Exists(started), 20), "the slow filter of one has begun");
            S661Do(b.W, b.W.OpenFolder(two));
            True(S672Until(() => StemProcess.Running.Count == 0, 10), "another folder: the old git ended");
            True(S672Until(() => b.W.Git is not null && b.W.GitTop!.TrimEnd('\\').Equals(two.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase), 20), "another folder: its own repository");
            S673Settle(b);
            Eq(0, b.W.GitChanges(false).Count, "two has no changes");
            Eq(0, b.W.Hunks.Count, "the old marks are gone");
            S661Do(b.W, b.W.CloseFolder());
            S673Settle(b);
            Eq(null, b.W.Git, "closed: no status");
            Eq("workbench.git.nofolder", b.W.GitState, "closed: said");
            True(StemProcess.Running.Count == 0, "no git left");
            // a git that is really running (a slow filter of the repository): closing the window ends it
            S673Git(one, "config", "filter.slow.clean", "sleep 20; cat");
            S621Write(Path.Combine(one, ".gitattributes"), "*.txt filter=slow\n");
            S621Write(Path.Combine(one, "a.txt"), "c\n");
            File.SetLastWriteTimeUtc(Path.Combine(one, "a.txt"), DateTime.UtcNow.AddMinutes(2));
            S661Do(b.W, b.W.OpenFolder(one));
            True(S672Until(() => StemProcess.Running.Count > 0, 20), "git is running");
            var clock = Stopwatch.StartNew();
            b.Window.Close();
            Pump(() => true);
            // fix-tests F2 A (user 2026-12-27): closing Leaf Studio's window ends the program, and Shell.Desktop then disposes the
            // shell (ShellApp.Shell.Dispose), which ends the 工作台 and its git; the test does the same (it only closed the window before)
            b.Vm.Dispose();
            True(S672Until(() => StemProcess.Running.Count == 0, 10), "the window is closed: no git left");
            True(clock.Elapsed.TotalSeconds < 10, "ended, not waited for: " + clock.Elapsed.TotalSeconds);
        }
        finally { S672Close(b); }
    }

    /// <summary>--git-shots: the pane, the marks and a block's card, light and dark, 中文, English and from right to left.</summary>
    private static void S673Shots(string dir)
    {
        using var isolated = new S673Isolated();
        string root = S673Repo("s673-shots", ("main.py", "def run(name):\n    print(\"你好\", name)\n    return name\n\n\nrun(\"葉\")\n"), ("說明.md", "# 葉\n"), ("old.txt", "x\n"));
        S621Write(Path.Combine(root, "main.py"), "def run(name):\n    print(\"你好，\", name)\n    print(\"再見\")\n    return name\n\nrun(\"葉\")\n");
        S621Write(Path.Combine(root, "新檔.py"), "x = 1\n");
        File.Delete(Path.Combine(root, "old.txt"));
        S621Write(Path.Combine(root, "說明.md"), "# 葉子\n");
        S673Git(root, "add", "說明.md");
        var b = S672Open(root, allowed: true);
        try
        {
            void Shot(string name)
            {
                for (int i = 0; i < 6; i++)
                {
                    Pump(() => true);
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                }
                using var frame = b.Window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
                frame.Save(Path.Combine(dir, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            (b.Window.Width, b.Window.Height) = (1280, 800);
            S661Do(b.W, b.W.OpenFile(b.Path("main.py")));
            True(S672Until(() => b.W.Hunks.Count > 0, 20), "marks");
            S673Settle(b);
            foreach (var (theme, variant) in new[] { ("light", Avalonia.Styling.ThemeVariant.Light), ("dark", Avalonia.Styling.ThemeVariant.Dark) })
            {
                b.Window.RequestedThemeVariant = variant;
                foreach (string language in new[] { DuplexScanPDF.Dsp.ShellText.Zh, "en", "ar" })
                {
                    b.Vm.SetLanguage(language);
                    Pump(() => b.View.CurrentPage is WorkbenchPage { IsArrangeValid: true });
                    var page = S673Page(b);
                    page.ShowPane(WorkbenchPane.Git);
                    S673Settle(b);
                    page.GitOf.Show();
                    Shot($"{theme}-{(language == DuplexScanPDF.Dsp.ShellText.Zh ? "zh" : language)}");
                }
            }
            b.Vm.SetLanguage(DuplexScanPDF.Dsp.ShellText.Zh);
            b.Window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
            Pump(() => b.View.CurrentPage is WorkbenchPage { IsArrangeValid: true });
            var shown = S673Page(b);
            S661Do(b.W, b.W.SetEditing(b.W.Active!, true));
            S673Settle(b);
            shown.ShowHunk(shown.Code, b.W.Hunks[0]);
            Pump(() => shown.HunkCard is { IsOpen: true });
            Shot("light-zh-hunk");
            shown.HunkCard!.Hide();
            S672Wait(b.Vm.HomeChat.AllowCommands(false));
            Pump(() => b.W.Git is null);
            S673Settle(b);
            shown.GitOf.Show();
            Shot("light-zh-off");
        }
        finally { S672Close(b); }
    }
}
