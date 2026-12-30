extern alias leafcore;

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Explorer;
using DuplexScanPDF.Shell.UI.Projects;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Registry;
using leafcore::Leaf.Workspace;
using EN = DuplexScanPDF.Shell.UI.Explorer.ExplorerPage.Names;
using PN = DuplexScanPDF.Shell.UI.Projects.ProjectsPage.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.28 T451-T459 (spec _handoff/S6_28_FILES_ONE_PAGE_SPEC_zh_TW.md P1-P6 A): 檔案總管 and 專案 as one page.</summary>
internal static partial class Program
{
    private static (ExplorerPage Page, ExplorerViewModel Vm) S628Files(ShellViewModel vm, ShellView view)
    {
        vm.Navigate(ShellViewModel.ExplorerKey);
        var ex = vm.Explorer!;
        for (int i = 0; i < 3; i++) Pump(() => ex is { Loading: false, Working: 0 }, 60);
        return ((ExplorerPage)view.CurrentPage!, ex);
    }

    private static ShellView S628View(Window w) => w.GetVisualDescendants().OfType<ShellView>().Single();

    /// <summary>The project view again, when it has settled.</summary>
    private static ProjectsPage S628Project(ShellViewModel vm, ShellView view)
    {
        vm.Navigate(ShellViewModel.ProjectsKey);
        Pump(() => vm.Projects is { IsOpen: true, Busy: false });
        var page = (ProjectsPage)view.CurrentPage!;
        S628Settle(page);
        return page;
    }

    private static string S628Nav(Control page) => string.Join(",", Named<StackPanel>(page, EN.Nav).GetVisualDescendants().OfType<Button>()
        .Where(b => b.IsEffectivelyVisible && b.Name?.StartsWith("ExplorerNav", StringComparison.Ordinal) == true).Select(b => b.Name!["ExplorerNav".Length..]));

    /// <summary>The project rows of the files view, as shown, with their names.</summary>
    private static List<(string Name, Button Row)> S628Tree(ExplorerPage page) => Named<StackPanel>(page, EN.Nav).GetVisualDescendants().OfType<Button>()
        .Where(b => b.IsEffectivelyVisible && b.Name?.StartsWith(EN.NavRow("project", 0)[..^1], StringComparison.Ordinal) == true)
        .Select(b => (page.ViewModel.ProjectTree[int.Parse(b.Name!.Split('_')[^1], System.Globalization.CultureInfo.InvariantCulture)].Name, b)).ToList();

    /// <summary>T451 (P2 A): the left pane has 快速存取, 專案, 本機 (常用資料夾 when there are any), which fold by a click and
    /// by Enter, in both views, also after a restart. Looking at files makes no project database.</summary>
    private static void T451LeftSections()
    {
        string leaf = Path.Combine(NewDir("s628-leaf"), "Leaf"), data = NewDir("s628-shell");
        var (window, vm, view) = OpenS69(leaf, shellData: data);
        try
        {
            var (page, ex) = S628Files(vm, view);
            Eq("Quick,Projects,Pc", S628Nav(page), "the sections");
            True(S621Has(page, EN.NewProject) && !S621Has(page, EN.ShowArchived) && S621Has(page, EN.NavRow("drive", 0)), "no project yet: only 新增…");
            MouseClick(window, Named<Button>(page, EN.NavPc));
            Pump(() => !S621Has(page, EN.NavRow("drive", 0)));
            True((AutomationProperties.GetName(Named<Button>(page, EN.NavPc)) ?? "").EndsWith("已收起", StringComparison.Ordinal), "its state is in its name");
            Pump(() => Named<Button>(page, EN.NavPc).IsFocused);
            ex.Select(ex.Items.Take(1));          // Enter is for the heading, not for the selected item
            Press(window, Avalonia.Input.Key.Enter, PhysicalKey.Enter);
            Pump(() => S621Has(page, EN.NavRow("drive", 0)));
            MouseClick(window, Named<Button>(page, EN.NavPc));
            S621Go(ex, data);
            Pump(() => S628Nav(page) == "Quick,Frequent,Projects,Pc");
            True(vm.Projects is null && !Directory.Exists(leaf), "no database from looking at files");
        }
        finally { Close(window, vm); }

        (window, vm, view) = OpenS69(leaf, shellData: data);
        try
        {
            var (files, _) = S628Files(vm, view);
            True(!S621Has(files, EN.NavRow("drive", 0)) && S621Has(files, EN.NewProject), "kept after a restart");
            S621Click(files, EN.NewProject);
            var page = S628Project(vm, view);
            True(S627Seen(page, PN.NewWorkspace) && !S621Has(page, EN.NavRow("drive", 0)), "新增… opens the project view's commands; the same sections are folded");
            S628Click(page, EN.NavProjects);
            True(!S627Seen(page, PN.New), "the project tree folds too");
            S628Click(page, EN.NavProjects);
            True(S627Seen(page, PN.New), "and opens");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T452 (P2 A): the files view's 專案 section is the tree: groups, projects indented, the archived ones only with
    /// 顯示封存的, which both views share. Pressing a project opens it.</summary>
    private static void T452ProjectTree()
    {
        string leaf = NewDir("s628-leaf"), folder = NewDir("s628-files");
        var (w0, vm0, _, _, seed, p) = S610Open(leaf, folder, writable: false);
        True(seed.Reg.CreateProject(S69Me, p.WorkspaceId, p.Id, "下層").Ok, "below");
        var old = seed.Reg.CreateProject(S69Me, p.WorkspaceId, null, "舊的").Value;
        True(seed.Reg.Archive(S69Me, old.Id, old.Revision).Ok, "archived");
        Close(w0, vm0);
        var (window, vm, view) = OpenS69(leaf);
        try
        {
            var (page, ex) = S628Files(vm, view);
            Eq("W,P,下層", string.Join(",", ex.ProjectTree.Select(r => r.Name)), "the tree");
            var rows = S628Tree(page);
            Eq("P,下層", string.Join(",", rows.Select(r => r.Name)), "a group is only a heading");
            True(rows[1].Row.Padding.Left > rows[0].Row.Padding.Left, "indented");
            True(vm.Projects is null, "the project view is not opened by looking");
            Named<CheckBox>(page, EN.ShowArchived).IsChecked = true;
            Pump(() => S628Tree(page).Any(r => r.Name == "舊的"));
            S628Tree(page).Single(r => r.Name == "舊的").Row.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump(() => vm.Projects is { Busy: false, Project.Name: "舊的" });
            var pp = S628Project(vm, view);
            True(vm.Projects!.ShowArchived && vm.Projects.ProjectArchived && S627Seen(pp, PN.ArchivedNote), "an archived project opens, and can only be looked at");
            Named<CheckBox>(pp, PN.ShowArchived).IsChecked = false;
            S628Settle(pp);
            (page, ex) = S628Files(vm, view);
            Pump(() => ex.ProjectTree.Count == 3);
            Pump(() => true);
            True(Named<CheckBox>(page, EN.ShowArchived).IsChecked == false, "turned off in the project view: off here too");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T453 (P1, P3 A): walking into a project's folder only offers 「打開專案：名稱」, which opens it there; going
    /// outside the project's folders shows the ordinary files view; the tab shows the view used last. A changed note that
    /// is not saved stays through all of it, and another project asks first.</summary>
    private static void T453InAndOut()
    {
        string leaf = NewDir("s628-leaf"), folder = NewDir("s628-files"), other = NewDir("s628-other");
        S621Write(Path.Combine(folder, "sub", "a.txt"), "a");
        S621Write(Path.Combine(other, "x.txt"), "x");
        var (window, vm, page, pvm, seed, p) = S610Open(leaf, folder, writable: true);
        try
        {
            var view = S628View(window);
            page.PickFolder = () => Task.FromResult<string?>(other);
            True(!S627Seen(page, PN.Roots), "one folder: no chooser");
            S69Click(page, PN.AddFolder);
            S628Settle(page);
            True(S627Seen(page, PN.Roots), "several: a chooser");
            foreach (string at in new[] { folder, other })
            {
                Named<ComboBox>(page, PN.Roots).SelectedIndex = pvm.Content!.Roots.ToList().FindIndex(r => r.Path == at);
                S628Settle(page);
                Eq((at, at), (pvm.Files.Folder, pvm.Root!.Path), "the chosen folder");
            }
            Eq("x.txt", S610Names(pvm), "its files");
            True(S627Seen(page, PN.MakeWritable) && S628Rail(page) == "pin_here,ReadOnly", "read-only, beside a writable one");

            using (var s = WorkspaceService.Open(leaf, NewDir("s628-temp")).Value) True(s.Notes.Create(p.Id, "筆記", [NoteEditing.Paragraph(null, "x")]).Ok, "a note");
            S624Await(pvm, pvm.Refresh());
            S624Await(pvm, pvm.OpenNoteAsync(pvm.Content!.Notes.Single()));
            pvm.AddBlock(0, "paragraph");
            True(pvm.NoteDirty, "a change that is not saved");
            S624Tab(page, PN.TabFiles);
            True(!S627Seen(page, PN.SearchBox) && S621Has(page, EN.SearchBox), "the 檔案 tab has the files' search box");
            S624Tab(page, PN.TabSources);
            True(S627Seen(page, PN.SearchBox) && !S621Has(page, EN.SearchBox), "the others the project's");
            S624Tab(page, PN.TabFiles);

            var go = pvm.Files.Go(Path.GetDirectoryName(leaf));
            Pump(() => go.IsCompleted && vm.Explorer is { Loading: false, Working: 0 });
            Eq(ShellViewModel.ExplorerKey, vm.CurrentKey, "outside is the ordinary files view");
            var (files, ex) = S628Files(vm, view);
            Eq((Path.GetDirectoryName(leaf), other), (ex.Folder, pvm.Files.Folder), "there; the project view stays where it was");
            Eq("explorer", S626Checked(view), "the same tab");
            True(!S621Has(files, EN.OpenProject), "no project here");
            S621Go(ex, Path.Combine(folder, "sub"));
            Pump(() => S621Has(files, EN.OpenProject));
            Eq(("打開專案：P", ShellViewModel.ExplorerKey), (Named<LeafButton>(files, EN.OpenProject).Text, vm.CurrentKey), "walking in only offers it");
            S621Click(files, EN.OpenProject);
            page = S628Project(vm, view);
            Eq((0, Path.Combine(folder, "sub"), "a.txt"), (pvm.Tab, pvm.Files.Folder, S610Names(pvm)), "the project, in that folder");
            True(pvm.NoteDirty && pvm.Ask == NoteAsk.None, "the note's change is still there, nothing to ask");

            vm.Navigate(ShellViewModel.HistoryKey);
            Pump(() => true);
            MouseClick(window, S626Tabs(view)[0]);
            Eq(ShellViewModel.ProjectsKey, vm.CurrentKey, "the tab shows the view used last");
            page = S628Project(vm, view);
            True(seed.Reg.CreateProject(S69Me, p.WorkspaceId, null, "Q").Ok, "another project");
            S624Await(pvm, pvm.Refresh());
            S69Select(page, PN.Tree, S69TreeIndex(pvm, "Q"));
            True(pvm.Ask == NoteAsk.Unsaved && pvm.Project!.Name == "P" && pvm.NoteDirty, "another project asks first");
            S624Await(pvm, pvm.AnswerUnsaved(0));
            Pump(() => pvm.Project?.Name == "Q" && !pvm.Busy);
            S628Settle(page);
            True(pvm.Files.Folder is null && !page.Explorer.IsVisible, "a project without a folder lists nothing");
            using var after = WorkspaceService.Open(leaf, NewDir("s628-temp")).Value;
            Eq(2, (int)after.Content(p.Id).Value.Notes.Single().Revision, "saved");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T454 (P4 A): in the project view only the project's own setting counts. A read-only or archived project's
    /// folder cannot be changed by buttons, keys, 貼上, dragging or files from Windows, also when it was allowed by itself;
    /// and not when the setting was changed meanwhile by another program. From 本機 the same folder keeps its rules.</summary>
    private static void T454LookOnly()
    {
        string leaf = NewDir("s628-leaf"), root = NewDir("s628-world"), folder = Path.Combine(root, "files"), outside = Path.Combine(root, "outside");
        S621Write(Path.Combine(folder, "a.txt"), "a");
        S621Write(Path.Combine(folder, "in", "b.txt"), "b");
        S621Write(Path.Combine(outside, "new.txt"), "new");
        var bin = new S621Bin(NewDir("s628-bin"));
        var (window, vm, page, pvm, seed, p) = S610Open(leaf, folder, writable: false, bin: bin);
        try
        {
            var view = S628View(window);
            var files = pvm.Files;
            string before = S625Tree(folder);
            var (_, ex) = S628Files(vm, view);
            foreach (string f in new[] { outside, folder })
            {
                S621Go(ex, f);
                ex.AskGrant();
                ex.ConfirmGrant(true);
                True(ex.CanChange, "from 本機 it can be changed once allowed, as before: " + f);
            }
            void Try(string what, string why)
            {
                page = S628Project(vm, view);
                Eq((folder, FolderAccess.ReadOnly), (files.Folder, files.Access), what + ": only to look at");
                S610SelectFiles(page, "a.txt");
                foreach (string a in new[] { "new_folder", "rename", "cut", "paste", "delete", "grant", "revoke" }) True(!S621Has(page, EN.Action(a)), what + ": no " + a);
                var list = Named<ListBox>(page, EN.List);
                foreach (var (key, mods) in new[] { (Avalonia.Input.Key.Delete, KeyModifiers.None), (Avalonia.Input.Key.F2, KeyModifiers.None), (Avalonia.Input.Key.X, KeyModifiers.Control),
                             (Avalonia.Input.Key.V, KeyModifiers.Control), (Avalonia.Input.Key.N, KeyModifiers.Control | KeyModifiers.Shift) })
                {
                    S621Key(list, key, mods);
                    S628Settle(page);
                    True(files.AskingDelete is null && files.Renaming is null && !files.ClipboardIsCut, what + ": " + key);
                    True(files.Message.Contains(why, StringComparison.Ordinal), what + ", " + key + " says why: " + files.Message);
                }
                S623Do(files, files.Drop([S621Item(Path.Combine(outside, "new.txt"))], folder, copy: false));
                S623Do(files, files.Drop([S621Item(Path.Combine(folder, "a.txt"))], Path.Combine(folder, "in"), copy: false));
                S623Do(files, files.Drop([S621Item(Path.Combine(folder, "a.txt"))], outside, copy: false));
                S623Do(files, files.DropFromWindows([Path.Combine(outside, "new.txt")], folder));
                Eq((before, "new.txt=new", 0), (S625Tree(folder), S625Tree(outside), bin.Recycled.Count), what + ": nothing changed");
                files.AskGrant();
                True(files.AskingGrant is null, what + ": 允許在這裡修改 is not for a project");
            }
            S621Go(ex, outside);          // something to paste, held for both views
            S623Pick(ex, "new.txt");
            ex.Copy();
            Try("read-only", "唯讀");

            // writable on the page, changed by another program meanwhile: read again before each change
            void Writable()
            {
                S69Click(page, PN.MakeWritable);
                S69Click(page, PN.ConfirmWritable);
                S628Settle(page);
                S610SelectFiles(page, "a.txt");
            }
            Writable();
            S628Act(page, "delete");
            True(seed.Reg.SetRootAccess(S69Me, pvm.Root!.Id, RootAccess.Read).Ok, "read-only again, elsewhere");
            S628Act(page, "delete_yes");
            Eq((before, 0), (S625Tree(folder), bin.Recycled.Count), "not deleted");
            True(files.Message.Contains("只能看", StringComparison.Ordinal), files.Message);
            Writable();
            S628Act(page, "rename");
            var now = seed.Reg.ListProjectTree(S69Me, p.WorkspaceId).Value.Single(x => x.Id == p.Id);
            True(seed.Reg.Archive(S69Me, p.Id, now.Revision).Ok, "archived elsewhere");
            S628Name(page, "z.txt");
            Eq(before, S625Tree(folder), "not renamed");

            S624Await(pvm, pvm.SetShowArchived(true));
            S624Await(pvm, pvm.Refresh());
            S69Select(page, PN.Tree, pvm.Rows.Select((r, i) => (r, i)).First(x => x.r.Project?.Id == p.Id).i);
            Try("archived", "封存");
            True(!S621Has(page, EN.Action("source")), "nor registered");

            S628Files(vm, view);
            S621Go(ex, folder);
            S623Pick(ex, "a.txt");
            ex.AskDelete();
            S623Do(ex, ex.ConfirmDelete(true));
            Eq(1, bin.Recycled.Count, "from 本機 the separately allowed folder keeps today's rules");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T455 (P4 A): a copy into a project folder (also by 取代, of a folder, and a move from another drive) is compared
    /// with the original; a different one is taken away and said, and the old one and the original stay.</summary>
    private static void T455CompareCopies()
    {
        var w = S621Make("s628-compare");
        string project = Path.Combine(w.Free, "project"), plain = Path.Combine(w.Free, "plain");
        var policy = new ExplorerPolicy(w.Places, new GrantStore(w.Data), () => [(project, true)]);
        Directory.CreateDirectory(project);
        Directory.CreateDirectory(Path.Combine(plain, "to"));
        policy.Grant(plain);
        using var vm = S621Vm(w);
        int n = 0;
        foreach (bool folder in new[] { false, true })
            foreach (bool move in new[] { false, true })
                foreach (bool replace in new[] { false, true })
                {
                    string label = $"folder {folder}, move {move}, replace {replace}", at = "case" + n++;
                    string from = Path.Combine(plain, at), to = Path.Combine(project, at);
                    S621Write(folder ? Path.Combine(from, "x", "deep", "f.txt") : Path.Combine(from, "x"), "right");
                    Directory.CreateDirectory(to);
                    if (replace) S621Write(folder ? Path.Combine(to, "x", "old.txt") : Path.Combine(to, "x"), "old");
                    string source = S625Tree(from), target = S625Tree(to);
                    var bin = new S621Bin(Path.Combine(w.Root, "bin" + n));
                    var rows = new List<(string Action, string Result, string? Sha)>();
                    ExplorerOpResult Go(bool spoil)
                    {
                        var ops = new ExplorerOps(policy, bin, w.Data)
                        {
                            SameDrive = (_, _) => false,
                            Copied = temp => { if (spoil) File.WriteAllText(folder ? Path.Combine(temp, "deep", "f.txt") : temp, "wrong"); },
                            ProjectRecord = (action, _, _, result, sha, _) => rows.Add((action, result, sha)),
                        };
                        var item = S621Item(Path.Combine(from, "x"));
                        var how = replace ? ExplorerConflict.Replace : ExplorerConflict.Ask;
                        return (move ? ops.Move([item], to, how) : ops.Copy([item], to, how))[0];
                    }
                    string? sum = folder ? null : Sha(Path.Combine(from, "x")).ToLowerInvariant();
                    var bad = Go(spoil: true);
                    Eq(ExplorerCodes.HashMismatch, bad.Code, label + ": stopped");
                    Eq((source, target, 0), (S625Tree(from), S625Tree(to), bin.Recycled.Count), label + ": all as before, no copy left");
                    True(vm.Error(bad.Code).Contains("不一樣", StringComparison.Ordinal), vm.Error(bad.Code));
                    True(Go(spoil: false).Ok, label + ": the same one is taken");
                    Eq(source, S625Tree(to), label + ": and is there");
                    Eq((2, sum), (rows.Count, rows[1].Sha), label + ": recorded, a file with its SHA-256");
                }
        S621Write(Path.Combine(plain, "y"), "right");
        var outside = new ExplorerOps(policy, w.Bin, w.Data).Copy([S621Item(Path.Combine(plain, "y"))], Path.Combine(plain, "to"), ExplorerConflict.Ask)[0];
        True(outside.Ok && outside.Sha256 is null, "outside a project nothing is compared");
    }

    /// <summary>T456 (P5 A): 最近的檔案操作 also has the deletes inside this project's folders, from the 檔案總管's own record,
    /// wherever they were made; the project's database gets nothing; broken lines are left out.</summary>
    private static void T456Deletes()
    {
        string leaf = NewDir("s628-leaf"), root = NewDir("s628-world"), folder = Path.Combine(root, "files"), beside = Path.Combine(root, "files2");
        foreach (string n in new[] { "a.txt", "b.txt" }) S621Write(Path.Combine(folder, "sub", n), n);
        S621Write(Path.Combine(beside, "c.txt"), "c");
        var bin = new S621Bin(NewDir("s628-bin"));
        var (window, vm, page, pvm, seed, p) = S610Open(leaf, folder, writable: true, bin: bin);
        try
        {
            S628Open(page, "sub");
            S610SelectFiles(page, "a.txt");
            S628Act(page, "delete");
            S628Act(page, "delete_no");
            Eq(0, bin.Recycled.Count, "取消: nothing happens");
            S628Act(page, "delete");
            S628Act(page, "delete_yes");
            Eq(("delete", @"sub\a.txt", "ok"), (pvm.Operations[0].Action, pvm.Operations[0].Path, pvm.Operations[0].Result), "listed at once");
            Eq(Path.Combine(folder, "sub", "a.txt"), bin.Recycled.Single(), "it is in the 資源回收筒");
            File.AppendAllText(pvm.DeleteLog!, "{\"op\":\"delete\", broken\n[1,\"delete\"]\n");
            var view = S628View(window);
            var (_, ex) = S628Files(vm, view);
            S621Go(ex, beside);
            ex.AskGrant();
            ex.ConfirmGrant(true);
            foreach (var (at, name) in new[] { (beside, "c.txt"), (Path.Combine(folder, "sub"), "b.txt") })
            {
                S621Go(ex, at);
                S623Pick(ex, name);
                ex.AskDelete();
                S623Do(ex, ex.ConfirmDelete(true));
            }
            Eq(3, bin.Recycled.Count, "two more deleted in the files view");
            page = S628Project(vm, view);
            Eq(@"sub\b.txt,sub\a.txt", string.Join(",", pvm.Operations.Where(o => o.Action == "delete").Select(o => o.Path)), "only this project's, newest first");
            var ops = S627Section(page, PN.SectionOps);
            True(ops.Summary.StartsWith("刪除", StringComparison.Ordinal), ops.Summary);
            using var s = WorkspaceService.Open(leaf, NewDir("s628-temp")).Value;
            // VW0a (W8 A, the user 2026-12-28: 「Yes, change T456」): since version 13 the project's record has its deletes (was 0)
            Eq(@"sub\b.txt,sub\a.txt", string.Join(",", s.FileOps.Recent(p.Id, 100).Value.Where(o => o.Action == "delete").Select(o => o.Path)), "the database has the 2 deletes");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T457 (P6 A): 加成專案來源 in the project view registers to that project without asking, says what was left
    /// out, and takes at most 50; a source cannot be deleted; the files view still asks.</summary>
    private static void T457SourceAtOnce()
    {
        string leaf = NewDir("s628-leaf"), folder = NewDir("s628-files");
        S621Write(Path.Combine(folder, "a.txt"), "a");
        S621Write(Path.Combine(folder, "b.txt"), "b");
        S621Write(Path.Combine(folder, "run.exe"), "MZ");
        for (int i = 0; i < 51; i++) S621Write(Path.Combine(folder, "many", i + ".txt"));
        var bin = new S621Bin(NewDir("s628-bin"));
        var (window, vm, page, pvm, seed, p) = S610Open(leaf, folder, writable: true, bin: bin);
        try
        {
            // the folder belongs to another project too: still only this one is meant
            var q = seed.Reg.CreateProject(S69Me, p.WorkspaceId, null, "Q").Value;
            using (var s = WorkspaceService.Open(leaf, NewDir("s628-temp")).Value) True(s.AddFolder(q.Id, folder).Ok, "Q has the folder too");
            S610SelectFiles(page, "a.txt", "run.exe");
            S628Act(page, "source");
            True(pvm.Files.AskingSource is null && S628Said(page).Contains("已登記 1", StringComparison.Ordinal) && S628Said(page).Contains("另外 1 個", StringComparison.Ordinal), S628Said(page));
            Eq((1, 0), (S623Sources(leaf, p.Id).Count, S623Sources(leaf, q.Id).Count), "only in the open project");
            Eq(1, pvm.Content!.Sources.Count, "listed at once");
            S610SelectFiles(page, "a.txt");
            S628Act(page, "delete");
            S628Act(page, "delete_yes");
            True(bin.Recycled.Count == 0 && File.Exists(Path.Combine(folder, "a.txt")) && S628Said(page).Contains("來源", StringComparison.Ordinal), "a source stays: " + S628Said(page));
            S628Act(page, "unsource");
            Pump(() => pvm.Files.AskingUnsource is not null);
            S628Act(page, "unsource_yes");
            Eq(0, S623Sources(leaf, p.Id).Count, "取消來源登記 works here too");
            S628Open(page, "many");
            pvm.Files.SelectAll();
            S628Settle(page);
            S628Act(page, "source");
            True(S628Said(page).Contains("50", StringComparison.Ordinal) && S623Sources(leaf, p.Id).Count == 0, "more than 50 are refused");

            var (files, ex) = S628Files(vm, S628View(window));
            S621Go(ex, folder);
            S623Pick(ex, "b.txt");
            S621Click(files, EN.Action("source"));
            Pump(() => ex.AskingSource is not null);
            Eq((2, 0), (ex.AskingSource!.Projects.Count, S623Sources(leaf, p.Id).Count), "the files view asks which project");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T458 (P3, P4 A): what is cut in one view is moved by 貼上 in the other, both ways; the preview is a section
    /// that folds, and 內容 opens it.</summary>
    private static void T458AcrossViews()
    {
        string leaf = NewDir("s628-leaf"), root = NewDir("s628-world"), folder = Path.Combine(root, "files"), outside = Path.Combine(root, "outside");
        S621Write(Path.Combine(folder, "a.txt"), "a");
        S621Write(Path.Combine(outside, "b.txt"), "b");
        var (window, vm, page, pvm, seed, _) = S610Open(leaf, folder, writable: true);
        try
        {
            var view = S628View(window);
            S610SelectFiles(page, "a.txt");
            S628Act(page, "cut");
            var (files, ex) = S628Files(vm, view);
            S621Go(ex, outside);
            ex.AskGrant();
            ex.ConfirmGrant(true);
            Pump(() => true);
            S621Click(files, EN.Action("paste"));
            Pump(() => ex is { Loading: false, Working: 0 } && File.Exists(Path.Combine(outside, "a.txt")));
            Eq("", S623Names(folder), "cut in the project, moved out");
            S623Pick(ex, "b.txt");
            S621Click(files, EN.Action("cut"));
            page = S628Project(vm, view);
            S628Act(page, "paste");
            Eq(("b.txt", "a.txt"), (S623Names(folder), S623Names(outside)), "cut outside, moved in");
            Eq(("move", "ok"), (pvm.Operations[0].Action, pvm.Operations[0].Result), "recorded");

            S610SelectFiles(page, "b.txt");
            var preview = S627Section(page, PN.SectionPreview);
            True(preview.IsOpen && S69Text(page, EN.PreviewText) == "b", "the preview");
            MouseClick(window, preview.Header);
            Pump(() => !preview.IsOpen);
            Eq("b.txt", preview.Summary, "folded: the name");
            S628Act(page, "properties");
            True(preview.IsOpen && S69Text(page, EN.PreviewInfo).Contains(Path.Combine(folder, "b.txt"), StringComparison.Ordinal), "內容 opens it");
            S610SelectFiles(page);
            True(!preview.IsOpen, "and then it is folded again");
            pvm.SetTab(1);
            Pump(() => true);
            True(!preview.IsVisible, "only on the 檔案 tab");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }

    /// <summary>T459: both views in light and dark (contrast), in English and in a smaller window: the left pane is in the
    /// same place, and the address, the list and the rail are inside.</summary>
    private static void T459OnePageLook()
    {
        string leaf = NewDir("s628-leaf"), folder = NewDir("s628-files");
        S621Write(Path.Combine(folder, "a.txt"), "a");
        var (w0, vm0, _, _, seed, _) = S610Open(leaf, folder, writable: false);
        seed.Dispose();
        Close(w0, vm0);
        foreach (string theme in new[] { ShellSettings.ThemeLight, ShellSettings.ThemeDark })
        {
            var (window, vm, view) = OpenS69(leaf);
            try
            {
                vm.Prefs.Theme = theme;
                vm.SetLanguage(ShellText.En);
                foreach (int width in new[] { 1280, 900 })
                {
                    window.Width = width;
                    window.Height = width == 900 ? 620 : 820;
                    var (files, ex) = S628Files(vm, view);
                    S621Go(ex, folder);
                    Pump(() => S621Has(files, EN.OpenProject) && Math.Abs(view.Bounds.Width - width) < 2);
                    Eq("Open project: P", Named<LeafButton>(files, EN.OpenProject).Text, "English");
                    Look(files, EN.Commands);          // S6.83f (Q7 A, the user's OK 2026-12-25): the command bar took the rail's place
                    double left = Named<Control>(files, EN.Nav).TranslatePoint(default, view)!.Value.X;
                    S621Click(files, EN.OpenProject);
                    Pump(() => vm.Projects is { Busy: false, Project: not null });
                    var page = S628Project(vm, view);
                    S610SelectFiles(page, "a.txt");
                    Look(page, EN.Rail);
                    Eq(left, Named<Control>(page, EN.Nav).TranslatePoint(default, view)!.Value.X, "the left pane stays in place");
                    Inside(Named<Control>(page, PN.MakeWritable));
                }
                void Look(Control page, string bar)
                {
                    foreach (string part in new[] { EN.Nav, bar })
                    {
                        var bad = ContrastFailures(Named<Control>(page, part), theme + "/" + part, out int n, out _);
                        True(n > 0 && bad.Count == 0, part + ": " + string.Join("; ", bad));
                    }
                    // S6.83h (H1 A, the user's OK 2026-12-25): the files view has 檢視選項 ▾ where the box of hidden items was; the 專案 page keeps the box
                    foreach (string part in new[] { EN.Back, EN.Address, EN.SearchBox, EN.List, bar, EN.Filter(ExplorerFilter.All), bar == EN.Commands ? EN.Action("options") : EN.ShowHidden })
                    {
                        if (part != bar) Named<Control>(page, part).BringIntoView();
                        Pump(() => true);
                        Inside(Named<Control>(page, part));
                    }
                    True(Named<ListBox>(page, EN.List).Bounds.Height >= 80, "room for two rows of the list, also at 900 x 620: " + Named<ListBox>(page, EN.List).Bounds);
                    var crumbs = Named<StackPanel>(page, EN.Crumbs);
                    var box = (Control)crumbs.Parent!;
                    double end = crumbs.TranslatePoint(new Point(crumbs.Children.Last().Bounds.Right, 0), box)!.Value.X;
                    True(box.ClipToBounds && end <= box.Bounds.Width + 1, $"the open folder can be read in the address, not over the search box: {end} {box.Bounds}");
                    True(Named<Control>(page, EN.Address).Bounds.Width >= 60, "room for the address: " + Named<Control>(page, EN.Address).Bounds);
                }
                void Inside(Control c)
                {
                    var at = c.TranslatePoint(default, view)!.Value;
                    var parent = c.GetVisualAncestors().OfType<Control>().First(x => x is ExplorerPage or ProjectsPage);
                    double right = parent.TranslatePoint(default, view)!.Value.X + parent.Bounds.Width;
                    True(at.X >= 0 && at.X + c.Bounds.Width <= right + 1 && at.Y + c.Bounds.Height <= view.Bounds.Height, $"{c.Name} is inside at {view.Bounds.Width}: {at} {c.Bounds} {right}");
                }
            }
            finally { Close(window, vm); }
        }
    }

    /// <summary>T460 (P4 A, agy's check): what was cut in a project is not moved away once that project can only be looked at,
    /// also when its folder was allowed by itself, and the cut is kept; the files view follows a project folder added
    /// meanwhile; opening projects quickly never mixes two; a note that is not saved is asked about before a new project,
    /// and stays when its project was archived by another program.</summary>
    private static void T460ChangedMeanwhile()
    {
        string leaf = NewDir("s628-leaf"), root = NewDir("s628-world"), folder = Path.Combine(root, "files"), second = Path.Combine(root, "second"), late = Path.Combine(root, "late");
        S621Write(Path.Combine(folder, "a.txt"), "a");
        S621Write(Path.Combine(late, "c.txt"), "c");
        Directory.CreateDirectory(second);
        var (window, vm, page, pvm, seed, p) = S610Open(leaf, folder, writable: true, bin: new S621Bin(NewDir("s628-bin")));
        try
        {
            var view = S628View(window);
            var q = seed.Reg.CreateProject(S69Me, p.WorkspaceId, null, "Q").Value;
            using var s = WorkspaceService.Open(leaf, NewDir("s628-temp")).Value;
            True(s.AddFolder(q.Id, second).Ok && s.FileOps.SetRootAccess(s.Content(q.Id).Value.Roots.Single().Id, RootAccess.ReadWrite).Ok, "Q can be written");
            S624Await(pvm, pvm.Refresh());
            var (_, ex) = S628Files(vm, view);
            S621Go(ex, folder);
            ex.AskGrant();
            ex.ConfirmGrant(true);
            page = S628Project(vm, view);
            S610SelectFiles(page, "a.txt");
            S628Act(page, "cut");
            var mine = pvm.Root!.Id;
            True(seed.Reg.SetRootAccess(S69Me, mine, RootAccess.Read).Ok, "read-only, elsewhere");
            S69Select(page, PN.Tree, S69TreeIndex(pvm, "Q"));
            S628Settle(page);
            Eq(second, pvm.Files.Folder, "Q is open");
            S628Act(page, "paste");
            Eq(("a.txt", ""), (S623Names(folder), S623Names(second)), "not moved away: " + pvm.Files.Message);
            True(pvm.Files.ClipboardIsCut && pvm.Files.MessageIsError, "the cut is kept, and it is said");
            True(seed.Reg.SetRootAccess(S69Me, mine, RootAccess.ReadWrite).Ok, "writable again, elsewhere");
            S628Act(page, "paste");
            Eq(("", "a.txt"), (S623Names(folder), S623Names(second)), "now it is moved");
            True(!pvm.Files.ClipboardIsCut, "and used up");

            (_, ex) = S628Files(vm, view);
            S621Go(ex, late);
            True(!ex.CanChange, "not a project's yet");
            True(s.AddFolder(q.Id, late).Ok && s.FileOps.SetRootAccess(s.Content(q.Id).Value.Roots.Single(r => r.Path == late).Id, RootAccess.ReadWrite).Ok, "added meanwhile");
            S623Do(ex, ex.Drop([S621Item(Path.Combine(late, "c.txt"))], folder, copy: true));
            Eq("c.txt", S623Names(folder), "copied out");
            True(ex.CanChange, "the change read the project folders again");

            page = S628Project(vm, view);
            TreeRow Row(string name) => pvm.Rows.Single(r => r.Project?.Name == name);
            for (int i = 0; i < 5; i++)
            {
                var both = Task.WhenAll(pvm.Select(Row("P")), pvm.Select(Row("Q")), pvm.Select(Row("P")));
                Pump(() => both.IsCompleted && !pvm.Busy);
                Eq((p.Id, p.Id.Value, folder), (pvm.Content!.Overview.Project.Id, pvm.Files.Scope!.Project, pvm.Files.Scope.Roots.Single().Path), "one project, whole");
            }

            True(s.Notes.Create(p.Id, "筆記", [NoteEditing.Paragraph(null, "x")]).Ok, "a note");
            S624Await(pvm, pvm.Refresh());
            S624Await(pvm, pvm.OpenNoteAsync(pvm.Content!.Notes.Single()));
            pvm.AddBlock(0, "paragraph");
            foreach (var make in new Func<Task>[] { () => pvm.CreateProject("新的", sub: false), () => pvm.CreateWorkspace("新的") })
            {
                S624Await(pvm, make());
                True(pvm.Ask == NoteAsk.Unsaved && pvm.Project?.Id == p.Id && pvm.NoteDirty && pvm.Tab == 2, "asks before a new one is opened");
                S624Await(pvm, pvm.AnswerUnsaved(2));
                True(pvm.NoteDirty && pvm.Rows.All(r => (r.Project?.Name ?? r.Workspace.Name) != "新的"), "取消: nothing made, nothing lost");
            }
            var now = seed.Reg.ListProjectTree(S69Me, p.WorkspaceId).Value.Single(x => x.Id == p.Id);
            True(seed.Reg.Archive(S69Me, p.Id, now.Revision).Ok, "archived elsewhere");
            S624Await(pvm, pvm.Refresh());
            True(pvm.Project?.Id == p.Id && pvm.ProjectArchived && pvm.ShowArchived && pvm.NoteDirty && pvm.Files.Scope!.Archived, "the note stays open, the project only to look at");
            S624Await(pvm, pvm.SetShowArchived(false));
            True(pvm.Ask == NoteAsk.Unsaved && pvm.ShowArchived && pvm.NoteDirty, "hiding it asks first");
            S624Await(pvm, pvm.AnswerUnsaved(1));
            Pump(() => !pvm.Busy);
            True(pvm.Project is null && !pvm.ShowArchived && pvm.OpenNote is null, "放棄: closed");
        }
        finally { Close(window, vm); seed.Dispose(); }
    }
}
