extern alias leafcore;

using Avalonia.Controls;
using DuplexScanPDF.Shell.UI.Explorer;
using DuplexScanPDF.Shell.UI.Projects;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.25 T438-T441 (spec _handoff/S6_25_REPLACE_ARCHIVE_SPEC_zh_TW.md C1-C4 A, ADR-0042): 取代 that never loses
/// the old one, folder copies that are whole or not there, and the archived project in the 專案 page.</summary>
internal static partial class Program
{
    /// <summary>A 資源回收筒 that does what the test says (a folder of the test's own behind it).</summary>
    private sealed class S625Bin(string folder) : IRecycleBin
    {
        private readonly S621Bin _real = new(folder);
        public Func<string, Func<string, string?>, string?> On { get; set; } = (path, real) => real(path);
        public List<string> Recycled => _real.Recycled;
        public bool Available(string fullPath) => true;
        public string? Recycle(string fullPath) => On(fullPath, _real.Recycle);
    }

    private static string S625Tree(string folder) => string.Join(",", Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(folder, f) + "=" + File.ReadAllText(f)).Order(StringComparer.Ordinal));

    /// <summary>T438 (C1 A): 取代 by copying, by moving and by moving from another drive, for a file and for a folder. The
    /// new one is whole before the old one is touched. Each step that fails leaves the old one in its place (and the new
    /// one where it was), or the old one in the 資源回收筒 and the new one there as 「名稱 (2)」, and the message says it.</summary>
    private static void T438ReplaceSafely()
    {
        var w = S621Make("s625-replace");
        var policy = new ExplorerPolicy(w.Places, new GrantStore(w.Data));
        policy.Grant(w.Free);
        using var vm = S621Vm(w);
        int n = 0;
        foreach (bool folder in new[] { false, true })
            foreach (string how in new[] { "copy", "move", "drive" })
            {
                string label = how + (folder ? " a folder" : " a file");
                (string From, string To, S625Bin Bin, Func<ExplorerOpResult> Go) Make(Func<string, bool>? inUse = null)
                {
                    string at = Path.Combine(w.Free, "case" + n++), from = Path.Combine(at, "from"), to = Path.Combine(at, "to");
                    S621Write(folder ? Path.Combine(from, "x", "new.txt") : Path.Combine(from, "x"), "new");
                    S621Write(folder ? Path.Combine(to, "x", "old.txt") : Path.Combine(to, "x"), "old");
                    var bin = new S625Bin(Path.Combine(w.Root, "bin" + n));
                    var ops = new ExplorerOps(policy, bin, w.Data, inUse) { SameDrive = (_, _) => how != "drive" };
                    var item = S621Item(Path.Combine(from, "x"));
                    return (from, to, bin, () => (how == "copy" ? ops.Copy([item], to, ExplorerConflict.Replace) : ops.Move([item], to, ExplorerConflict.Replace))[0]);
                }
                string oldTree = folder ? @"x\old.txt=old" : "x=old", newTree = folder ? @"x\new.txt=new" : "x=new";
                string aside = folder ? @"x (2)\new.txt=new" : "x (2)=new";

                var ok = Make();
                string? seen = null;
                ok.Bin.On = (path, real) => { seen ??= S625Tree(ok.To); return real(path); };
                True(ok.Go().Ok, label + ": works");
                Eq(newTree, S625Tree(ok.To), label + ": the new one is in its place, nothing else");
                Eq(how == "copy" ? newTree : "", S625Tree(ok.From), label + ": the original stays or goes");
                Eq(Path.Combine(ok.To, "x"), ok.Bin.Recycled[0], label + ": the old one went to the 資源回收筒");
                True(seen!.Contains("=new", StringComparison.Ordinal) && seen.Contains(oldTree, StringComparison.Ordinal), label + ": the new one was ready first: " + seen);

                foreach (string why in new[] { "cancelled", "recycle_failed" })
                {
                    var no = Make();
                    no.Bin.On = (_, _) => why;
                    Eq(why == "cancelled" ? "CANCELLED" : "RECYCLE_FAILED", no.Go().Code, label + ": the old one cannot go");
                    Eq(oldTree, S625Tree(no.To), label + ": it is still there, alone");
                    Eq(newTree, S625Tree(no.From), label + ": the new one is where it was");
                }

                var locked = Make();
                using (new FileStream(folder ? Path.Combine(locked.From, "x", "new.txt") : Path.Combine(locked.From, "x"), FileMode.Open, FileAccess.Read, FileShare.None))
                    Eq("CANNOT_WRITE", locked.Go().Code, label + ": the new one is locked");
                True(S625Tree(locked.To) == oldTree && locked.Bin.Recycled.Count == 0 && S625Tree(locked.From) == newTree, label + ": nothing happened");

                var taken = Make();
                taken.Bin.On = (path, real) =>
                {
                    string? r = real(path);
                    if (path == Path.Combine(taken.To, "x")) File.WriteAllText(path, "other");   // another program takes the name
                    return r;
                };
                var kept = taken.Go();
                Eq("REPLACED_OTHER_NAME:x (2)", kept.Code, label + ": the name was taken meanwhile");
                Eq(aside + ",x=other", S625Tree(taken.To), label + ": kept as x (2)");
                True(taken.Bin.Recycled.Count == 1 && (how == "move" || S625Tree(taken.From) == newTree), label + ": only the old one is in the 資源回收筒");
                True(vm.Error(kept.Code).Contains("「x (2)」", StringComparison.Ordinal) && vm.Error(kept.Code).Contains("資源回收筒", StringComparison.Ordinal), vm.Error(kept.Code));

                var gone = Make();
                gone.Bin.On = (path, real) => { real(path); return "cancelled"; };   // Windows says cancelled, but it is gone
                gone.Go();
                Eq(newTree, S625Tree(gone.To), label + ": gone whatever Windows says: the new one takes its place");

                // registered as a source while the copy ran: not recycled
                int asked = 0;
                var later = Make(path => path.EndsWith(@"\to\x", StringComparison.Ordinal) && ++asked > 1);
                Eq(ExplorerCodes.SourceInUse, later.Go().Code, label + ": checked again before it goes");
                True(S625Tree(later.To) == oldTree && S625Tree(later.From) == newTree && later.Bin.Recycled.Count == 0, label + ": and all is as before");

                if (how != "move") continue;
                var back = Make();
                back.Bin.On = (_, _) => { File.WriteAllText(Path.Combine(back.From, "x"), "other"); return "recycle_failed"; };
                var r2 = back.Go();
                Eq("NOT_PUT_BACK:x (2)", r2.Code, label + ": its old place was taken meanwhile");
                True(S625Tree(back.To).Contains(oldTree, StringComparison.Ordinal) && S625Tree(back.To).Contains(aside, StringComparison.Ordinal), label + ": both are there: " + S625Tree(back.To));
                True(vm.Error(r2.Code).Contains("「x (2)」", StringComparison.Ordinal), vm.Error(r2.Code));
            }
        Eq("NO_SPACE", ExplorerOps.Why(new IOException("full", unchecked((int)0x80070070))), "a full disk is said");
        Eq("CANNOT_WRITE", ExplorerOps.Why(new IOException("locked", unchecked((int)0x80070020))), "a locked file is not");
        True(vm.Error("NO_SPACE").Contains("空間", StringComparison.Ordinal), "in words");
    }

    /// <summary>T439 (C2 A): a folder copy that fails or is cancelled leaves nothing under the real name and nothing of its
    /// own; what another program put there stays. A whole copy has everything, the empty folder and the read-only file
    /// too. The code that removes an unfinished folder copy only removes what it made, never a folder with its content.</summary>
    private static void T439FolderCopyWhole()
    {
        var w = S621Make("s625-copy");
        var policy = new ExplorerPolicy(w.Places, new GrantStore(w.Data));
        policy.Grant(w.Free);
        string from = Path.Combine(w.Free, "book"), to = Path.Combine(w.Free, "to");
        S621Write(Path.Combine(from, "a.txt"), "a");
        S621Write(Path.Combine(from, "sub", "b.txt"), "b");
        File.SetAttributes(Path.Combine(from, "a.txt"), FileAttributes.ReadOnly);
        Directory.CreateDirectory(Path.Combine(from, "empty"));
        Directory.CreateDirectory(to);
        var ops = new ExplorerOps(policy, w.Bin, w.Data);
        using (new FileStream(Path.Combine(from, "sub", "b.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
            Eq("CANNOT_WRITE", ops.Copy([S621Item(from)], to, ExplorerConflict.Ask)[0].Code, "a file inside is locked");
        Eq(0, Directory.GetFileSystemEntries(to).Length, "nothing is left");

        var stop = new CancellationTokenSource();
        Directory.CreateDirectory(Path.Combine(to, "book"));
        var cancelling = new ExplorerOps(policy, w.Bin, w.Data, _ => { stop.Cancel(); return false; });   // cancelled after the checks, before the copy
        Eq("CANCELLED", cancelling.Copy([S621Item(from)], to, ExplorerConflict.Replace, stop.Token)[0].Code, "cancelled");
        True(Directory.GetFileSystemEntries(to).Length == 1 && w.Bin.Recycled.Count == 0, "the old one is still there, nothing else");
        Directory.Delete(Path.Combine(to, "book"));

        var done = ops.Copy([S621Item(from)], to, ExplorerConflict.Ask)[0];
        True(done.Ok && done.Target == Path.Combine(to, "book"), "a whole copy has the real name");
        Eq(@"a.txt=a,sub\b.txt=b", S625Tree(done.Target!), "with everything");
        True(Directory.Exists(Path.Combine(done.Target!, "empty")) && Directory.GetFileSystemEntries(to).Length == 1, "the empty folder too, and no temporary one");
        True((File.GetAttributes(Path.Combine(done.Target!, "a.txt")) & FileAttributes.ReadOnly) == 0, "the copy is not read-only");
        File.SetAttributes(Path.Combine(from, "a.txt"), FileAttributes.Normal);

        string temp = Path.Combine(w.Free, "half");
        var copy = new ExplorerFolderCopy(temp);
        copy.Copy(from, default);
        S621Write(Path.Combine(temp, "sub", "theirs.txt"), "theirs");
        True(!copy.Remove(), "not all gone");
        Eq(@"sub\theirs.txt=theirs", S625Tree(temp), "only what is another program's stays");
        bool refused = false;
        try { new ExplorerFolderCopy(temp).Copy(from, default); }
        catch (IOException) { refused = true; }
        True(refused, "never into a folder that is there already");

        string source = File.ReadAllText(Path.Combine(_repo, "app", "Dsp.UI", "Explorer", "ExplorerFolderCopy.cs"));
        Eq(1, System.Text.RegularExpressions.Regex.Matches(source, @"Directory\.Delete\(").Count, "one Directory.Delete");
        True(source.Contains("Directory.Delete(folder, recursive: false)", StringComparison.Ordinal), "only an empty folder");
        Eq(1, System.Text.RegularExpressions.Regex.Matches(source, @"File\.Delete\(").Count, "one File.Delete");
        True(source.Contains("foreach (string f in _files) Try(() => File.Delete(f))", StringComparison.Ordinal) && !source.Contains("overwrite: true", StringComparison.Ordinal), "only files it made");
    }

    /// <summary>T440 (C3, C4 A): 封存 with tasks that have not ended asks once, with how many; 先不要 changes nothing.
    /// Archived, the page says so and greys out every change; cancelling a task and 取消封存 stay.</summary>
    private static void T440ArchiveAsks()
    {
        var w = S612Open();
        try
        {
            var (page, pvm) = (w.Page, w.Pvm);
            Named<CheckBox>(page, ProjectsPage.Names.ShowArchived).IsChecked = true;
            Pump(() => !pvm.Busy);
            Pump(() => !pvm.Busy);
            S69Click(page, ProjectsPage.Names.Archive);
            Pump(() => pvm.AskingArchive is not null && !pvm.Busy);
            True(Named<Control>(page, ProjectsPage.Names.ArchivePanel).IsEffectivelyVisible
                 && S69Text(page, ProjectsPage.Names.ArchiveText).Contains("還有 1 個任務沒結束", StringComparison.Ordinal), "asked: " + pvm.ArchiveText);
            S69Click(page, ProjectsPage.Names.ArchiveNo);
            True(!pvm.Project!.Archived && !Named<Control>(page, ProjectsPage.Names.ArchivePanel).IsVisible, "先不要: not archived");
            string[] changes = [ProjectsPage.Names.NewSub, ProjectsPage.Names.Rename, ProjectsPage.Names.Move, ProjectsPage.Names.AddFolder, ProjectsPage.Names.NewNote];
            foreach (string b in changes) True(Named<Button>(page, b).IsEnabled, b + " before");

            S69Click(page, ProjectsPage.Names.Archive);
            Pump(() => pvm.AskingArchive is not null && !pvm.Busy);
            S69Click(page, ProjectsPage.Names.ArchiveYes);
            Pump(() => pvm.ProjectArchived && !pvm.Busy);
            True(Named<Control>(page, ProjectsPage.Names.ArchivedNote).IsEffectivelyVisible, "the page says it can only be viewed");
            foreach (string b in changes) True(!Named<Button>(page, b).IsEnabled, b + " is grey");
            foreach (string b in new[] { WorkflowView.Names.Handoff, WorkflowView.Names.Restart, WorkflowView.Names.Advance, WorkflowView.Names.NewRole })
                True(!Named<Button>(page, b).IsEnabled, b + " is grey");
            True(!Named<Control>(page, ProjectsPage.Names.WorkerSwitch).IsEnabled, "the worker's switch is grey");
            True(Named<Button>(page, WorkflowView.Names.CancelRun).IsEnabled && Named<Button>(page, ProjectsPage.Names.Unarchive).IsEnabled, "cancelling and 取消封存 stay");

            int open = pvm.Work!.Tasks.Select((t, i) => (t, i)).First(x => x.t.State == TaskState.Ready).i;
            S69Select(page, ProjectsPage.Names.Tasks, open);
            S69Click(page, ProjectsPage.Names.Cancel);
            True(pvm.Work!.Tasks.All(t => t.State != TaskState.Ready), "the task is cancelled: " + pvm.Message);
            S624Await(pvm, pvm.Rename("other"));
            Eq(w.Vm.T("projects.error.project_archived"), pvm.Message, "a change that still comes through is refused in words");

            S69Click(page, ProjectsPage.Names.Unarchive);
            Pump(() => !pvm.ProjectArchived && !pvm.Busy);
            foreach (string b in changes) True(Named<Button>(page, b).IsEnabled, b + " again");
            True(!Named<Control>(page, ProjectsPage.Names.ArchivedNote).IsVisible, "and no longer says so");
            S69Click(page, ProjectsPage.Names.Archive);
            Pump(() => pvm.ProjectArchived && !pvm.Busy);
            True(pvm.AskingArchive is null, "nothing open any more: no question");
        }
        finally { S612Close(w); }
    }

    /// <summary>T441 (C3 A): an open note. Unsaved changes are asked about before 封存; archived, files and notes open but
    /// cannot be changed; the open note can be edited again after 取消封存. A project below an archived one counts too.</summary>
    private static void T441ArchivedNoteAndFiles()
    {
        string leaf = NewDir("s625-leaf"), files = NewDir("s625-files");
        S621Write(Path.Combine(files, "a.txt"), "a");
        var opened = new List<string>();
        var (window, vm, page, pvm, seed, p) = S610Open(leaf, files, writable: true, openInSystem: opened.Add);
        try
        {
            using (var s = WorkspaceService.Open(leaf, NewDir("s625-temp")).Value)
                True(s.Notes.Create(p.Id, "kiwi", [NoteEditing.Paragraph(null, "x")]).Ok, "a note");
            Named<CheckBox>(page, ProjectsPage.Names.ShowArchived).IsChecked = true;
            Pump(() => !pvm.Busy);
            S624Await(pvm, pvm.Refresh());
            S624Await(pvm, pvm.OpenNoteAsync(pvm.Content!.Notes.Single()));
            pvm.AddBlock(0, "paragraph");
            True(pvm.NoteDirty, "changed");
            S624Await(pvm, pvm.ToggleArchive());
            True(pvm.Ask == NoteAsk.Unsaved && pvm.Tab == 2 && !pvm.ProjectArchived, "asked first");
            S624Await(pvm, pvm.AnswerUnsaved(0));
            Pump(() => pvm.ProjectArchived && !pvm.Busy);
            True(!pvm.NoteDirty && pvm.Content!.Notes.Single().Revision == 2, "saved, then archived");
            True(!pvm.NoteEditable && page.GetText().Contains(vm.T("projects.archived.note"), StringComparison.Ordinal), "the open note can only be read");

            S624Tab(page, ProjectsPage.Names.TabFiles);
            Eq("pin_here,ReadOnly", S628Rail(page), "the folder can only be looked at");
            S610SelectFiles(page, "a.txt");
            foreach (string b in new[] { "new_folder", "rename", "cut", "paste", "delete", "source", "grant" })
                True(!S621Has(page, ExplorerPage.Names.Action(b)), b + " is not there");
            True(!Named<Button>(page, ProjectsPage.Names.MakeReadOnly).IsEnabled, "改回唯讀 is grey");
            S628Act(page, "open");
            S683eInBench(vm, Path.Combine(files, "a.txt"), opened, DuplexScanPDF.Shell.UI.ShellViewModel.ProjectsKey);          // S6.83e (Q1 A): it still opens, in the 工作台
            S624Await(pvm, pvm.Search("kiwi"));
            True(pvm.SearchResults!.Total > 0, "and is searched");

            S624Await(pvm, pvm.ToggleArchive());
            True(!pvm.ProjectArchived && pvm.NoteEditable, "取消封存: the open note can be edited again");
            var project = pvm.Project!;
            True(seed.Reg.CreateProject(S69Me, project.WorkspaceId, project.Id, "下層").Ok, "a project below");
            S624Await(pvm, pvm.ToggleArchive());
            S69Select(page, ProjectsPage.Names.Tree, S69TreeIndex(pvm, "下層"));
            True(!pvm.Project!.Archived && pvm.ProjectArchived, "the one below counts as archived");
            True(!Named<Button>(page, ProjectsPage.Names.NewNote).IsEnabled && Named<Control>(page, ProjectsPage.Names.ArchivedNote).IsEffectivelyVisible, "and looks so");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }
}
